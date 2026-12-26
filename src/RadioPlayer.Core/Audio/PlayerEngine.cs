using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace RadioPlayer.Core.Audio;

/// <summary>
/// Playlist playback engine. Plays one "current" track, crossfades into a prepared "next" track
/// sample-accurately, and overlays one-shot carts (jingles) on top with optional ducking.
///
/// Event callbacks may fire on the audio thread: handlers must marshal to the UI thread themselves.
/// </summary>
public sealed class PlayerEngine : IDisposable
{
    public const int SampleRate = 44100;

    private readonly object _sync = new();
    private readonly MixingSampleProvider _playMixer;
    private readonly MixingSampleProvider _cartMixer;
    private readonly DuckGain _duck;
    private readonly MixingSampleProvider _master;
    private readonly VolumeSampleProvider _volume;
    private readonly MeteringSampleProvider _meter;
    private readonly EngineSource _top;

    private TrackVoice? _current;
    private TrackVoice? _next;
    private bool _nextRequested;
    private int _activeCarts;
    private IAudioOutput? _out;
    private float _peakL, _peakR;

    public double CrossfadeSeconds { get; set; } = 4;

    private double _speed = 1.0;
    /// <summary>
    /// Playback speed of the playlist tracks, 0.5 to 2 (the pitch stays the same). It applies to the playing track, the prepared
    /// next one and every track started later; jingles (carts) always play at normal speed.
    /// </summary>
    public double Speed
    {
        get { lock (_sync) return _speed; }
        set
        {
            lock (_sync)
            {
                _speed = Math.Clamp(value, 0.5, 2.0);
                _current?.SetSpeed(_speed);
                _next?.SetSpeed(_speed);
            }
        }
    }
    public double PrefetchSeconds { get; set; } = 15;
    public bool DuckForCarts { get; set; } = true;
    public float DuckLevel { get; set; } = 0.3f;

    public float MasterVolume
    {
        get => _volume.Volume;
        set => _volume.Volume = Math.Clamp(value, 0f, 1.5f);
    }

    /// <summary>The final mixed stereo float stream. Exposed so tests can pull audio without a sound card.</summary>
    public ISampleProvider Output => _top;

    public TrackVoice? Current { get { lock (_sync) return _current; } }
    public TrackVoice? Next { get { lock (_sync) return _next; } }
    public bool HasTrack { get { lock (_sync) return _current != null && !_current.Ended; } }
    public bool IsPaused { get { lock (_sync) return _current?.IsPaused ?? false; } }
    public bool IsPlaying { get { lock (_sync) return _current != null && !_current.Ended && !_current.IsPaused; } }
    public int ActiveCarts => Volatile.Read(ref _activeCarts);

    public (float Left, float Right) Peaks
    {
        get
        {
            var l = Volatile.Read(ref _peakL);
            var r = Volatile.Read(ref _peakR);
            return (l, r);
        }
    }

    /// <summary>A track became the current track (user action or automatic transition).</summary>
    public event Action<TrackVoice>? TrackStarted;
    /// <summary>A track left the "current" slot. <c>natural</c> is true if it ran to its end / was crossfaded out.</summary>
    public event Action<TrackVoice, bool>? TrackEnded;
    /// <summary>The current track is close to its end and no next track is prepared yet.</summary>
    public event Action<TrackVoice>? NextNeeded;
    /// <summary>The playlist has nothing left to play (current ended with no next).</summary>
    public event Action? PlaybackIdle;
    public event Action<TrackVoice>? CartStarted;
    public event Action<TrackVoice>? CartEnded;
    /// <summary>
    /// Every piece of the final mix as it goes to the on-air sound card: (buffer, offset, stereo frames), on the audio thread. The
    /// Recorder's "What this player plays" listens here. Handlers must copy what they need and return at once.
    /// </summary>
    public event Action<float[], int, int>? OutputRead;

    public PlayerEngine()
    {
        var fmt = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2);
        _playMixer = new MixingSampleProvider(fmt) { ReadFully = true };
        _cartMixer = new MixingSampleProvider(fmt) { ReadFully = true };
        _playMixer.MixerInputEnded += OnPlayInputEnded;
        _cartMixer.MixerInputEnded += OnCartInputEnded;
        _duck = new DuckGain(_playMixer);
        _master = new MixingSampleProvider(new ISampleProvider[] { _duck, _cartMixer }) { ReadFully = true };
        _volume = new VolumeSampleProvider(_master);
        _meter = new MeteringSampleProvider(_volume, SampleRate / 20);
        _meter.StreamVolume += (_, e) =>
        {
            Volatile.Write(ref _peakL, e.MaxSampleValues.Length > 0 ? e.MaxSampleValues[0] : 0f);
            Volatile.Write(ref _peakR, e.MaxSampleValues.Length > 1 ? e.MaxSampleValues[1] : 0f);
        };
        _top = new EngineSource(_meter, this);
    }

    // ------------------------------------------------------------------ devices

    /// <summary>The sound cards of the current <see cref="AudioBackend"/> (without the "default" entry).</summary>
    public static IReadOnlyList<AudioDevice> GetOutputDevices() => AudioBackend.Current.GetOutputDevices();

    /// <summary>
    /// Start (or restart) the sound card output. Pass null for the system default device.
    /// With <paramref name="allowDefaultFallback"/> false, a card that is not there is an error instead of the default card (used for the pre-listen card).
    /// </summary>
    public void StartOutput(string? deviceId, bool allowDefaultFallback = true)
    {
        StopOutput();
        var o = AudioBackend.Current.OpenOutput(_top, deviceId, allowDefaultFallback);
        _out = o;
        if (o is ILosableOutput l)
        {
            l.Lost += () => OnOutputLost(o);
            if (l.IsLost) OnOutputLost(o);          // (it went between opening it and listening)
        }
    }

    /// <summary>The sound card stopped by itself (unplugged, switched off, its driver restarted). Raised once per output, on a worker thread.</summary>
    public event Action? OutputLost;

    private IAudioOutput? _lostOut;

    private void OnOutputLost(IAudioOutput o)
    {
        if (!ReferenceEquals(_out, o) || ReferenceEquals(Interlocked.Exchange(ref _lostOut, o), o)) return;
        OutputLost?.Invoke();
    }

    public void StopOutput()
    {
        var o = _out;
        _out = null;
        if (o == null) return;
        try { o.Dispose(); } catch { /* ignore */ }
    }

    // ------------------------------------------------------------------ transport

    public TrackVoice OpenVoice(string path, object? tag = null)
        => new(path, SampleRate) { Tag = tag };

    /// <summary>
    /// Make <paramref name="voice"/> the current track now. Whatever is playing fades out over
    /// <paramref name="fadeOutSeconds"/> (0 = hard cut) while the new track fades in over the same time.
    /// </summary>
    public void Play(TrackVoice voice, double fadeOutSeconds = 0)
    {
        TrackVoice? old;
        lock (_sync)
        {
            old = _current;
            if (_next == voice) _next = null;
            voice.SetSpeed(_speed);
            _current = voice;
            _nextRequested = false;
            if (old is { IsPaused: true })
            {
                // a paused track gives no sound, so a fade would never get to its end: it is let go at once
                old.FadeTo(0f, TimeSpan.Zero, endWhenDone: true);
            }
            else if (old != null && !old.Ended && fadeOutSeconds > 0)
            {
                var d = TimeSpan.FromSeconds(fadeOutSeconds);
                old.FadeTo(0f, d, FadeShape.EqualPower, endWhenDone: true);
                // the new track fades in from silence
                voice.FadeTo(0f, TimeSpan.Zero);
                voice.FadeTo(1f, d, FadeShape.EqualPower);
            }
            else if (old != null)
            {
                old.FadeTo(0f, TimeSpan.Zero, endWhenDone: true);
            }
        }
        // Outside the lock: the sound card's thread holds the mixer's own lock when it asks for _sync (OnPlayInputEnded), so taking
        // them here in the other order could stop both threads for good.
        _playMixer.AddMixerInput((ISampleProvider)voice);
        if (old != null) TrackEnded?.Invoke(old, fadeOutSeconds > 0);
        TrackStarted?.Invoke(voice);
    }

    /// <summary>Prepare the track that follows the current one (opened and ready to mix in).</summary>
    public void SetNext(TrackVoice? voice)
    {
        TrackVoice? replaced;
        lock (_sync)
        {
            replaced = _next;
            voice?.SetSpeed(_speed);
            _next = voice;
        }
        if (replaced != null && replaced != voice) DisposeAsync(replaced);
    }

    public void Pause()
    {
        lock (_sync) _current?.PauseWithFade();
    }

    public void Resume()
    {
        lock (_sync) _current?.ResumeWithFade();
    }

    public void Stop(double fadeSeconds = 0.6)
    {
        TrackVoice? cur;
        TrackVoice? next;
        lock (_sync)
        {
            cur = _current;
            next = _next;
            _next = null;
            if (cur != null)
            {
                if (cur.IsPaused) cur.FadeTo(0f, TimeSpan.Zero, endWhenDone: true);
                else cur.FadeTo(0f, TimeSpan.FromSeconds(fadeSeconds), FadeShape.Linear, endWhenDone: true);
            }
            _current = null;
        }
        if (next != null) DisposeAsync(next);
        if (cur != null) TrackEnded?.Invoke(cur, false);
        PlaybackIdle?.Invoke();
    }

    public void Seek(TimeSpan position)
    {
        lock (_sync) _current?.Seek(position);
    }

    // ------------------------------------------------------------------ carts / jingles

    /// <summary>Play a one-shot over the playlist. Returns the voice so the caller can stop it.</summary>
    public TrackVoice PlayCart(string path, float level = 1f, object? tag = null)
    {
        var v = new TrackVoice(path, SampleRate) { Tag = tag };
        if (level != 1f) v.FadeTo(level, TimeSpan.Zero);
        if (Interlocked.Increment(ref _activeCarts) == 1 && DuckForCarts)
            _duck.Target = DuckLevel;
        _cartMixer.AddMixerInput((ISampleProvider)v);
        CartStarted?.Invoke(v);
        return v;
    }

    public void StopCart(TrackVoice voice) => voice.FadeTo(0f, TimeSpan.FromMilliseconds(250), FadeShape.Linear, endWhenDone: true);

    private void OnCartInputEnded(object? sender, SampleProviderEventArgs e)
    {
        if (Interlocked.Decrement(ref _activeCarts) <= 0)
        {
            Interlocked.Exchange(ref _activeCarts, 0);
            _duck.Target = 1f;
        }
        if (e.SampleProvider is TrackVoice v)
        {
            CartEnded?.Invoke(v);
            DisposeAsync(v);
        }
    }

    // ------------------------------------------------------------------ audio-thread logic

    /// <summary>Runs before every output read: starts the crossfade when the time comes.</summary>
    private void BeforeRead(int frames)
    {
        TrackVoice? started = null;
        TrackVoice? ended = null;
        TrackVoice? needNext = null;

        lock (_sync)
        {
            var cur = _current;
            if (cur == null || cur.Ended || cur.IsPaused) return;

            double remaining = cur.RealRemaining.TotalSeconds;     // (at another speed the time left is shorter or longer)
            double bufferSec = (double)frames / SampleRate;

            // Never crossfade for longer than a third of the shorter track.
            double xf = CrossfadeSeconds;
            if (_next != null) xf = Math.Min(xf, Math.Min(cur.PlayLength.TotalSeconds, _next.PlayLength.TotalSeconds) / 3.0);
            xf = cur.NoMix || _next is { NoMix: true } ? 0 : Math.Max(xf, 0);

            if (_next == null && !_nextRequested && remaining <= PrefetchSeconds)
            {
                _nextRequested = true;
                needNext = cur;
            }

            if (_next != null && remaining <= xf + bufferSec)
            {
                var n = _next;
                _next = null;
                if (xf > 0)
                {
                    var d = TimeSpan.FromSeconds(xf);
                    n.FadeTo(0f, TimeSpan.Zero);
                    n.FadeTo(1f, d, FadeShape.EqualPower);
                    cur.FadeTo(0f, d, FadeShape.EqualPower, endWhenDone: true);
                }
                ended = cur;
                started = n;
                _current = n;
                _nextRequested = false;
            }
        }

        if (started != null) _playMixer.AddMixerInput((ISampleProvider)started);     // (outside the lock: see Play)
        if (needNext != null) NextNeeded?.Invoke(needNext);
        if (ended != null) TrackEnded?.Invoke(ended, true);
        if (started != null) TrackStarted?.Invoke(started);
    }

    private void OnPlayInputEnded(object? sender, SampleProviderEventArgs e)
    {
        if (e.SampleProvider is not TrackVoice v) return;

        bool wasCurrent;
        TrackVoice? n = null;
        lock (_sync)
        {
            wasCurrent = ReferenceEquals(_current, v);
            if (wasCurrent)
            {
                // Current track ran out (e.g. unknown length / crossfade 0 edge case): continue with the next one.
                if (_next != null)
                {
                    n = _next;
                    _next = null;
                    _current = n;
                    _nextRequested = false;
                }
                else
                {
                    _current = null;
                }
            }
        }

        if (n != null) _playMixer.AddMixerInput((ISampleProvider)n);
        if (wasCurrent)
        {
            TrackEnded?.Invoke(v, true);
            if (n != null) TrackStarted?.Invoke(n);
            else PlaybackIdle?.Invoke();
        }
        DisposeAsync(v);
    }

    private static void DisposeAsync(TrackVoice v) => ThreadPool.QueueUserWorkItem(_ => { try { v.Dispose(); } catch { } });

    public void Dispose()
    {
        StopOutput();
        TrackVoice? c, n;
        lock (_sync) { c = _current; n = _next; _current = null; _next = null; }
        c?.Dispose();
        n?.Dispose();
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Top-level source: lets the engine run its transition logic right before each read.</summary>
    private sealed class EngineSource : ISampleProvider
    {
        private readonly ISampleProvider _inner;
        private readonly PlayerEngine _engine;
        public EngineSource(ISampleProvider inner, PlayerEngine engine) { _inner = inner; _engine = engine; }
        public WaveFormat WaveFormat => _inner.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            _engine.BeforeRead(count / 2);
            int n = _inner.Read(buffer, offset, count);
            if (_engine.OutputRead is { } tap && n > 0)
            {
                try { tap(buffer, offset, n / 2); }
                catch { /* a listener's problem must never stop the sound */ }
            }
            return n;
        }
    }

    /// <summary>Smoothed gain used to duck the playlist under carts.</summary>
    private sealed class DuckGain : ISampleProvider
    {
        private readonly ISampleProvider _src;
        private float _current = 1f;
        private volatile float _target = 1f;
        public DuckGain(ISampleProvider src) { _src = src; }
        public WaveFormat WaveFormat => _src.WaveFormat;
        public float Target { get => _target; set => _target = value; }

        public int Read(float[] buffer, int offset, int count)
        {
            int n = _src.Read(buffer, offset, count);
            float t = _target;
            if (_current == 1f && t == 1f) return n;

            // ~120 ms time constant
            float coef = 1f - MathF.Exp(-1f / (0.12f * SampleRate));
            for (int i = 0; i < n; i += 2)
            {
                _current += (t - _current) * coef;
                buffer[offset + i] *= _current;
                buffer[offset + i + 1] *= _current;
            }
            if (MathF.Abs(_current - t) < 0.0005f) _current = t;
            return n;
        }
    }
}
