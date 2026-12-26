using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace RadioPlayer.Core.Audio;

public enum FadeShape
{
    Linear,
    EqualPower
}

/// <summary>
/// One decoded track (or jingle) as a stereo float stream at the engine sample rate.
/// Supports sample-accurate gain ramps (fades), pause with a short fade, and seeking.
/// </summary>
public sealed class TrackVoice : ISampleProvider, IDisposable
{
    private const int Channels = 2;
    private readonly object _sync = new();
    private readonly int _rate;
    private readonly IAudioFileReader _file;
    private ISampleProvider _src;

    private long _frames;              // frames emitted since the last (re)start of the chain
    private double _startOffsetSec;    // position the chain was started from

    private float _gain = 1f;
    private bool _fading;
    private float _fadeFrom, _fadeTo;
    private long _fadeLen, _fadePos;
    private FadeShape _shape;
    private bool _endAfterFade;

    private bool _pauseRequested;
    private bool _paused;

    private double _endAt;             // where it stops (seconds into the file; 0 = at its end)
    private double _endFade;           // the fade-out before that point (seconds as heard)
    private bool _endFading;

    private double _speed = 1.0;       // playback speed asked for (0.5–2)
    private double _effSpeed = 1.0;    // the speed the chain really plays at (sample rates are whole numbers)

    public string Path { get; }
    public object? Tag { get; set; }
    /// <summary>It plays whole: nothing is mixed into its start or its end (ads).</summary>
    public bool NoMix { get; set; }
    /// <summary>How loud it plays against its file (1: as it is).</summary>
    public float Level { get; set; } = 1f;
    public TimeSpan Length { get; }
    public WaveFormat WaveFormat { get; }

    /// <summary>True once the source is exhausted or a fade-out-and-end has completed.</summary>
    public bool Ended { get; private set; }

    /// <summary>Opens <paramref name="path"/> with the decoders of the current <see cref="AudioBackend"/>.</summary>
    public TrackVoice(string path, int sampleRate) : this(path, sampleRate, AudioBackend.Open(path))
    {
    }

    /// <summary>Plays an already opened file (the voice owns it from now on and disposes it).</summary>
    public TrackVoice(string path, int sampleRate, IAudioFileReader file)
    {
        Path = path;
        _rate = sampleRate;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, Channels);
        _file = file;
        try
        {
            _src = BuildChain(file);
            Length = file.TotalTime;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private ISampleProvider BuildChain(ISampleProvider sp)
    {
        if (sp.WaveFormat.Channels == 1)
        {
            sp = new MonoToStereoSampleProvider(sp);
        }
        else if (sp.WaveFormat.Channels > 2)
        {
            var mux = new MultiplexingSampleProvider(new[] { sp }, 2);
            mux.ConnectInputToOutput(0, 0);
            mux.ConnectInputToOutput(1, 1);
            sp = mux;
        }
        // Another speed: the samples are read as if they had a higher (or lower) sample rate, so the resampler plays
        // them faster (or slower); the pitch shifter then brings the pitch back to where it was.
        _effSpeed = 1.0;
        if (Math.Abs(_speed - 1.0) > 0.001)
        {
            int srcRate = sp.WaveFormat.SampleRate;
            int claimed = (int)Math.Round(srcRate * _speed);
            _effSpeed = (double)claimed / srcRate;
            sp = new RateRelabel(sp, claimed);
        }
        if (sp.WaveFormat.SampleRate != _rate)
        {
            sp = new WdlResamplingSampleProvider(sp, _rate);
        }
        if (_effSpeed != 1.0)
        {
            sp = new SmbPitchShiftingSampleProvider(sp, 4096, 4L, (float)(1.0 / _effSpeed));
        }
        return sp;
    }

    /// <summary>The same samples, labelled with another sample rate (used to change the speed).</summary>
    private sealed class RateRelabel : ISampleProvider
    {
        private readonly ISampleProvider _src;
        public RateRelabel(ISampleProvider src, int rate)
        {
            _src = src;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, src.WaveFormat.Channels);
        }
        public WaveFormat WaveFormat { get; }
        public int Read(float[] buffer, int offset, int count) => _src.Read(buffer, offset, count);
    }

    /// <summary>Playback speed, 0.5 to 2 (1 = normal). The pitch stays the same.</summary>
    public double Speed { get { lock (_sync) return _speed; } }

    /// <summary>Changes the speed from the current position on.</summary>
    public void SetSpeed(double speed)
    {
        speed = Math.Clamp(speed, 0.5, 2.0);
        lock (_sync)
        {
            if (Math.Abs(speed - _speed) < 0.001) return;
            double pos = Math.Clamp(_startOffsetSec + _frames * _effSpeed / _rate, 0, Length.TotalSeconds);
            _speed = speed;
            _file.CurrentTime = TimeSpan.FromSeconds(pos);
            _src = BuildChain(_file);
            _startOffsetSec = pos;
            _frames = 0;
        }
    }

    /// <summary>Current playback position (derived from frames emitted, so it follows what you hear).</summary>
    public TimeSpan Position
    {
        get { lock (_sync) return TimeSpan.FromSeconds(_startOffsetSec + _frames * _effSpeed / _rate); }
    }

    /// <summary>Where it ends: the file's end, or the point set with <see cref="SetEnd"/>.</summary>
    public TimeSpan PlayLength
    {
        get { lock (_sync) return _endAt > 0 && _endAt < Length.TotalSeconds ? TimeSpan.FromSeconds(_endAt) : Length; }
    }

    public TimeSpan Remaining
    {
        get { var r = PlayLength - Position; return r < TimeSpan.Zero ? TimeSpan.Zero : r; }
    }

    /// <summary>
    /// Plays only up to <paramref name="end"/> (null: to the end of the file), fading out over <paramref name="fadeSeconds"/> before it.
    /// The track then ends as if the file had ended there (so the next song follows as usual).
    /// </summary>
    public void SetEnd(TimeSpan? end, double fadeSeconds)
    {
        lock (_sync)
        {
            if (_endFading)
            {
                // a cut fade-out already runs: it is undone (the new point decides)
                _fading = false;
                _endAfterFade = false;
                _gain = 1f;
                _endFading = false;
            }
            _endAt = end is { } e && e > TimeSpan.Zero ? e.TotalSeconds : 0;
            _endFade = Math.Max(0, fadeSeconds);
        }
    }

    /// <summary>How long the rest of the track takes to play at its speed (the same as <see cref="Remaining"/> at normal speed).</summary>
    public TimeSpan RealRemaining
    {
        get { double sp; lock (_sync) sp = _effSpeed; return sp == 1.0 ? Remaining : TimeSpan.FromSeconds(Remaining.TotalSeconds / sp); }
    }

    public bool IsPaused { get { lock (_sync) return _paused || _pauseRequested; } }

    /// <summary>Ramp the gain to <paramref name="target"/> over <paramref name="duration"/>.</summary>
    public void FadeTo(float target, TimeSpan duration, FadeShape shape = FadeShape.EqualPower, bool endWhenDone = false)
    {
        lock (_sync)
        {
            long len = (long)(duration.TotalSeconds * _rate);
            if (len <= 0)
            {
                _gain = target;
                _fading = false;
                if (endWhenDone) Ended = true;
                return;
            }
            _fadeFrom = _gain;
            _fadeTo = target;
            _fadeLen = len;
            _fadePos = 0;
            _shape = shape;
            _fading = true;
            _endAfterFade = endWhenDone;
        }
    }

    public void PauseWithFade()
    {
        lock (_sync)
        {
            if (_paused || _pauseRequested) return;
            _pauseRequested = true;
        }
        FadeTo(0f, TimeSpan.FromMilliseconds(80), FadeShape.Linear);
    }

    public void ResumeWithFade()
    {
        lock (_sync)
        {
            _pauseRequested = false;
            _paused = false;
        }
        FadeTo(1f, TimeSpan.FromMilliseconds(80), FadeShape.Linear);
    }

    /// <summary>A live stream from the internet: it plays what is on now, so there is nowhere to move to in it.</summary>
    public bool IsLive => AudioBackend.IsStream(Path);

    /// <summary>Moves to <paramref name="position"/> (a live stream stays where it is).</summary>
    public void Seek(TimeSpan position)
    {
        if (IsLive) return;
        lock (_sync)
        {
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;
            if (position > Length) position = Length;
            _file.CurrentTime = position;
            // Rebuild the chain so resampler buffers don't hold stale audio.
            _src = BuildChain(_file);
            _startOffsetSec = position.TotalSeconds;
            _frames = 0;
            Ended = false;
            if (_endFading)
            {
                _fading = false;
                _endAfterFade = false;
                _gain = 1f;
                _endFading = false;
            }
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (_sync)
        {
            if (Ended) return 0;

            if (_paused)
            {
                Array.Clear(buffer, offset, count);
                return count;
            }

            if (_endAt > 0)
            {
                // a part of the song only: fade out before the point, and read nothing past it
                double pos = _startOffsetSec + _frames * _effSpeed / _rate;
                double heardLeft = (_endAt - pos) / _effSpeed;
                if (heardLeft <= 0.0005)
                {
                    Ended = true;
                    return 0;
                }
                if (!_endFading && _endFade > 0 && heardLeft <= _endFade + 0.001)
                {
                    _endFading = true;
                    _fadeFrom = _gain;
                    _fadeTo = 0f;
                    _fadeLen = Math.Max(1, (long)(heardLeft * _rate));
                    _fadePos = 0;
                    _shape = FadeShape.EqualPower;
                    _fading = true;
                    _endAfterFade = false;
                }
                long maxFrames = Math.Max(1, (long)Math.Ceiling(heardLeft * _rate));
                if (count / Channels > maxFrames) count = (int)maxFrames * Channels;
            }

            int n = _src.Read(buffer, offset, count);
            int frames = n / Channels;
            float level = Level;
            if (level != 1f) for (int i = offset; i < offset + n; i++) buffer[i] = Math.Clamp(buffer[i] * level, -1f, 1f);

            if (_fading || _gain != 1f)
            {
                for (int i = 0; i < frames; i++)
                {
                    float g = _gain;
                    if (_fading)
                    {
                        _fadePos++;
                        double p = (double)_fadePos / _fadeLen;
                        if (p >= 1.0)
                        {
                            g = _fadeTo;
                            _gain = g;
                            _fading = false;
                        }
                        else
                        {
                            double f = _shape == FadeShape.Linear
                                ? p
                                : (_fadeTo >= _fadeFrom ? Math.Sin(p * Math.PI / 2) : 1.0 - Math.Cos(p * Math.PI / 2));
                            g = _fadeFrom + (_fadeTo - _fadeFrom) * (float)f;
                            _gain = g;
                        }
                    }
                    int idx = offset + i * Channels;
                    buffer[idx] *= g;
                    buffer[idx + 1] *= g;

                    if (!_fading && _endAfterFade)
                    {
                        // Fade finished mid-buffer: silence the remainder and end.
                        int rest = (frames - i - 1) * Channels;
                        if (rest > 0) Array.Clear(buffer, idx + Channels, rest);
                        _frames += i + 1;
                        Ended = true;
                        return (i + 1) * Channels;
                    }
                }
            }

            _frames += frames;

            if (n == 0)
            {
                Ended = true;
                return 0;
            }

            if (_pauseRequested && !_fading && _gain <= 0f)
            {
                _paused = true;
                _pauseRequested = false;
            }
            return n;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            Ended = true;
            _file.Dispose();
        }
    }
}
