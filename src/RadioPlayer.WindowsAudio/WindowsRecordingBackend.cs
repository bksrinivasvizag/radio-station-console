using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.MediaFoundation;
using NAudio.Wave;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.WindowsAudio;

/// <summary>
/// The Recorder's Windows part: every sound input Windows has (WASAPI capture, shared mode — the sound as it comes in, nothing
/// "improved"), what every sound card plays (WASAPI loopback: all that goes to it, from every program), and Windows' own Media Foundation encoders for MP3 and FLAC (no program is downloaded). WAV is written by Core.
/// </summary>
public sealed class WindowsRecordingBackend : IRecordingBackend
{
    /// <summary>MFAudioFormat_FLAC (Windows 10 and later have its encoder).</summary>
    private static readonly Guid FlacSubtype = new("0000F1AC-0000-0010-8000-00AA00389B71");
    private readonly ConcurrentDictionary<string, bool> _can = new();

    public string DefaultInputName => "Windows default input";

    public string? DefaultInputDevice()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var d = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            return d.FriendlyName;
        }
        catch { return null; }
    }

    public IReadOnlyList<AudioDevice> GetInputDevices() => Devices(DataFlow.Capture);

    public string DefaultOutputName => "Windows default sound card";

    public string? DefaultOutputDevice()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var d = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
            return d.FriendlyName;
        }
        catch { return null; }
    }

    public IReadOnlyList<AudioDevice> GetOutputDevices() => Devices(DataFlow.Render);

    private static List<AudioDevice> Devices(DataFlow flow)
    {
        var list = new List<AudioDevice>();
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                list.Add(new AudioDevice(d.ID, d.FriendlyName));
                d.Dispose();
            }
        }
        catch { /* no audio service: no sound cards */ }
        return list;
    }

    public IAudioCapture OpenInput(string? deviceId)
        => Open(deviceId, DataFlow.Capture, "No sound input is connected (a microphone, a line input or a USB mixer)", "That sound input is not connected");

    public IAudioCapture OpenOutput(string? deviceId)
        => Open(deviceId, DataFlow.Render, "No sound card is connected", "That sound card is not connected");

    private static WasapiInput Open(string? deviceId, DataFlow flow, string none, string gone)
    {
        using var en = new MMDeviceEnumerator();
        MMDevice? dev = null;
        try
        {
            if (!string.IsNullOrEmpty(deviceId))
            {
                var d = en.GetDevice(deviceId);
                if (d.State == DeviceState.Active) dev = d; else d.Dispose();
                if (dev == null) throw new AudioDeviceUnavailableException(gone);
            }
            else dev = en.GetDefaultAudioEndpoint(flow, Role.Console);
        }
        catch (AudioDeviceUnavailableException) { throw; }
        catch (Exception ex)
        {
            throw new AudioDeviceUnavailableException(string.IsNullOrEmpty(deviceId) ? none : gone, ex);
        }
        return new WasapiInput(dev, plays: flow == DataFlow.Render);
    }

    public bool CanEncode(string format)
        => format is "wav" or "mp3" || _can.GetOrAdd(format, f =>                  // (MP3: Windows' encoder, else the player's own)
        {
            try
            {
                MediaFoundationApi.Startup();
                return f == "flac" && MediaFoundationEncoder.SelectMediaType(FlacSubtype, new WaveFormat(44100, 16, 2), 0) != null;
            }
            catch { return false; }
        });

    public IRecordingEncoder CreateEncoder(string format, string path, int sampleRate, int channels, int kbps)
    {
        if (format == "wav") return new Core.Recording.WavRecordingWriter(path, sampleRate, channels);
        var sub = format == "mp3" ? AudioSubtypes.MFAudioFormat_MP3 : format == "flac" ? FlacSubtype : Guid.Empty;
        if (sub == Guid.Empty) throw new NotSupportedException($"Unknown format “{format}”");
        if (format == "mp3" && !WindowsHasMp3(sampleRate, channels, kbps)) return new Core.Recording.Mp3RecordingWriter(path, sampleRate, channels, kbps);
        return new MediaFoundationRecordingEncoder(sub, format, path, sampleRate, channels, format == "mp3" ? kbps * 1000 : 0);
    }

    /// <summary>
    /// Has Windows' encoder exactly this bitrate? It has no mono above 128 kbps and no 64 kbps in stereo at 48 kHz, and would write
    /// another bitrate without a word; a Windows without the media parts has no MP3 encoder at all.
    /// </summary>
    internal static bool WindowsHasMp3(int sampleRate, int channels, int kbps)
    {
        try
        {
            MediaFoundationApi.Startup();
            var type = MediaFoundationEncoder.SelectMediaType(AudioSubtypes.MFAudioFormat_MP3, new WaveFormat(sampleRate, 16, channels), kbps * 1000);
            return type != null && type.SampleRate == sampleRate && type.ChannelCount == channels && type.AverageBytesPerSecond == kbps * 125;
        }
        catch { return false; }
    }

    /// <summary>Why Windows refused an input, in words the user can act on.</summary>
    internal static string Why(Exception ex)
    {
        int hr = ex is COMException c ? c.HResult : ex.InnerException is COMException ic ? ic.HResult : ex.HResult;
        return unchecked((uint)hr) switch
        {
            0x80070005 => "Windows does not let apps use the microphone (Settings › Privacy & security › Microphone)",
            0x8889000A => "The sound input is in use by another program",
            0x88890004 => "That sound input is not connected",
            _ => ex.Message.Trim(),
        };
    }

    // ------------------------------------------------------------------ an input

    private sealed class WasapiInput : IAudioCapture
    {
        private readonly MMDevice _device;
        private readonly WasapiCapture _capture;
        private readonly bool _float, _plays;
        private readonly int _channels, _bytes, _block;
        private float[] _buf = new float[4096];
        private volatile bool _closing;
        private WasapiOut? _silence;

        /// <param name="plays">What the card plays (loopback) instead of what comes in.</param>
        public WasapiInput(MMDevice device, bool plays)
        {
            _device = device;
            _plays = plays;
            try { _capture = plays ? new WasapiLoopbackCapture(device) : new WasapiCapture(device, true, 100); }
            catch (Exception ex) { device.Dispose(); throw new AudioDeviceUnavailableException(Why(ex), ex); }
            var f = _capture.WaveFormat;
            _channels = Math.Max(1, f.Channels);
            _bytes = Math.Max(1, f.BitsPerSample / 8);
            _block = f.BlockAlign > 0 ? f.BlockAlign : _channels * _bytes;
            _float = f.Encoding == WaveFormatEncoding.IeeeFloat
                     || (f is WaveFormatExtensible x && x.SubFormat == AudioSubtypes.MFAudioFormat_Float);
            _capture.DataAvailable += OnData;
            _capture.RecordingStopped += (_, e) =>
            {
                if (_closing) return;
                Stopped?.Invoke(e.Exception is { } ex ? new IOException(Why(ex), ex) : null);
            };
        }

        public int SampleRate => _capture.WaveFormat.SampleRate;
        public event Action<float[], int, int>? Samples;
        public event Action<Exception?>? Stopped;

        public void Start()
        {
            if (_plays) PlaySilence();
            try { _capture.StartRecording(); }
            catch (Exception ex) { throw new AudioDeviceUnavailableException(Why(ex), ex); }
        }

        /// <summary>
        /// Windows hands over nothing while nothing plays on the card, and the recording would leave the pauses out: silence played
        /// beside whatever plays keeps the sound coming.
        /// </summary>
        private void PlaySilence()
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                var out_ = new WasapiOut(en.GetDevice(_device.ID), AudioClientShareMode.Shared, true, 200);
                _silence = out_;
                out_.Init(new SilenceProvider(_capture.WaveFormat));
                out_.Play();
            }
            catch { /* the card's sound is recorded all the same */ }
        }

        /// <summary>Whatever Windows gives (float or 16/24/32-bit, one or more channels) as stereo float: the first two channels.</summary>
        private void OnData(object? sender, WaveInEventArgs e)
        {
            int frames = e.BytesRecorded / _block;
            if (frames <= 0) return;
            if (_buf.Length < frames * 2) _buf = new float[frames * 2];
            var b = e.Buffer;
            for (int i = 0; i < frames; i++)
            {
                int o = i * _block;
                float l = Sample(b, o), r = _channels > 1 ? Sample(b, o + _bytes) : l;
                _buf[2 * i] = l;
                _buf[2 * i + 1] = r;
            }
            Samples?.Invoke(_buf, 0, frames);
        }

        private float Sample(byte[] b, int o)
        {
            if (_float) return _bytes == 8 ? (float)BitConverter.ToDouble(b, o) : BitConverter.ToSingle(b, o);
            return _bytes switch
            {
                2 => BitConverter.ToInt16(b, o) / 32768f,
                3 => ((b[o] << 8 | b[o + 1] << 16 | b[o + 2] << 24) >> 8) / 8388608f,
                4 => BitConverter.ToInt32(b, o) / 2147483648f,
                _ => (b[o] - 128) / 128f,
            };
        }

        public void Dispose()
        {
            _closing = true;
            try { _capture.StopRecording(); } catch { /* gone */ }
            try { _capture.Dispose(); } catch { }
            try { _silence?.Dispose(); } catch { }
            try { _device.Dispose(); } catch { }
        }
    }

    // ------------------------------------------------------------------ MP3 / FLAC through Media Foundation

    /// <summary>
    /// Windows' encoder writes the file on a thread of its own, pulling the sound from a queue that the recording fills; the file is
    /// finished when the queue ends. Problems setting it up (no encoder, a folder it can't write to) show before the recording starts.
    /// </summary>
    private sealed class MediaFoundationRecordingEncoder : IRecordingEncoder
    {
        private readonly Feed _feed;
        private readonly Thread _thread;
        private volatile Exception? _error;
        private bool _finished;

        public MediaFoundationRecordingEncoder(Guid subtype, string format, string path, int rate, int channels, int bitrate)
        {
            MediaFoundationApi.Startup();
            var input = new WaveFormat(rate, 16, channels);
            var type = MediaFoundationEncoder.SelectMediaType(subtype, input, bitrate)
                       ?? throw new NotSupportedException(format == "flac"
                           ? $"Windows can't write FLAC at {rate} Hz on this computer — choose MP3 or WAV in Settings › Recording"
                           : $"Windows can't write MP3 at {rate} Hz on this computer — choose WAV in Settings › Recording");
            _feed = new Feed(input);
            _thread = new Thread(() =>
            {
                try
                {
                    using var enc = new MediaFoundationEncoder(type);
                    enc.Encode(path, _feed);
                }
                catch (Exception ex) { _error = ex; }
                finally { _feed.Ended(); }
            }) { IsBackground = true, Name = "Recorder encoder" };
            _thread.Start();
            // the encoder asks for sound once the file is set up — or it failed
            if (!_feed.Asked.Wait(TimeSpan.FromSeconds(10)) && _error == null) _error = new TimeoutException("Windows' encoder did not start");
            if (_error != null)
            {
                _feed.Complete();
                throw new IOException(_error.Message.Trim(), _error);
            }
        }

        public void Write(byte[] pcm16, int count)
        {
            if (_error is { } e) throw new IOException(e.Message.Trim(), e);
            _feed.Add(pcm16, count);
        }

        public void Finish()
        {
            if (_finished) return;
            _finished = true;
            _feed.Complete();
            _thread.Join(TimeSpan.FromSeconds(60));
            if (_error is { } e) throw new IOException(e.Message.Trim(), e);
        }

        public void Dispose()
        {
            if (_finished) return;
            try { Finish(); } catch { /* the file is as far as it got */ }
        }

        /// <summary>The sound for the encoder: it waits for more until the recording ends.</summary>
        private sealed class Feed : IWaveProvider
        {
            private readonly BlockingCollection<(byte[] Data, int Count)> _q = new(new ConcurrentQueue<(byte[], int)>());
            private byte[]? _cur;
            private int _pos, _len;

            public Feed(WaveFormat f) => WaveFormat = f;
            public WaveFormat WaveFormat { get; }
            public ManualResetEventSlim Asked { get; } = new();

            public void Add(byte[] data, int count)
            {
                try { _q.Add((data, count)); }
                catch (InvalidOperationException) { /* finished */ }
            }

            public void Complete() { try { _q.CompleteAdding(); } catch { } }
            public void Ended() { Asked.Set(); Complete(); }

            public int Read(byte[] buffer, int offset, int count)
            {
                Asked.Set();
                count -= count % WaveFormat.BlockAlign;
                int done = 0;
                while (done < count)
                {
                    if (_cur == null || _pos >= _len)
                    {
                        if (done > 0 && _q.Count == 0) break;                 // what there is now; the rest next time
                        if (!_q.TryTake(out var item, Timeout.Infinite)) break; // the end: 0 finishes the file
                        (_cur, _pos, _len) = (item.Data, 0, item.Count);
                    }
                    int take = Math.Min(count - done, _len - _pos);
                    Buffer.BlockCopy(_cur, _pos, buffer, offset + done, take);
                    _pos += take;
                    done += take;
                }
                return done;
            }
        }
    }
}
