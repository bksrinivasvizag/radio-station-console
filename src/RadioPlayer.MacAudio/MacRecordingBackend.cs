using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Recording;

namespace RadioPlayer.MacAudio;

/// <summary>
/// The Recorder's macOS part: every sound input CoreAudio has (built-in microphone, line inputs, USB mixers, and virtual devices such
/// as BlackHole or Loopback, which appear as ordinary inputs), captured with an AudioToolbox input AudioQueue as 32-bit float at the
/// card's own rate. Files: WAV is written by Core; FLAC by AudioToolbox's ExtAudioFile (macOS has a FLAC encoder); MP3 by
/// Core's own encoder — macOS has an MP3 decoder but no MP3 encoder. The Mac front end registers it at start-up:
/// <c>RecordingBackend.Current = new MacRecordingBackend();</c>.
///
/// What a sound card plays, from every program, is recorded with a process tap (<see cref="MacOutputTap"/>, macOS 14.2 and later);
/// "What the player plays" (Core's <see cref="PlayerTapCapture"/>) is the player's own mix and needs neither.
/// </summary>
public sealed class MacRecordingBackend : IRecordingBackend
{
    private readonly ConcurrentDictionary<string, bool> _can = new();

    public string DefaultInputName => "Mac default input";

    public string? DefaultInputDevice()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            uint d = CoreAudioDevices.DefaultInput();
            return d != K.kAudioObjectUnknown && CoreAudioDevices.HasStreams(d, K.kAudioObjectPropertyScopeInput) ? CoreAudioDevices.Name(d) : null;
        }
        catch { return null; }
    }

    public IReadOnlyList<AudioDevice> GetInputDevices()
    {
        if (!OperatingSystem.IsMacOS()) return Array.Empty<AudioDevice>();
        try { return CoreAudioDevices.List(output: false); }
        catch { return Array.Empty<AudioDevice>(); }      // no audio server: no inputs
    }

    // ---- what a sound card plays

    private static bool CanTap => OperatingSystem.IsMacOSVersionAtLeast(14, 2);

    public string DefaultOutputName => CanTap ? "Everything this Mac plays" : "";

    public IReadOnlyList<AudioDevice> GetOutputDevices()
    {
        if (!CanTap || !OperatingSystem.IsMacOS()) return Array.Empty<AudioDevice>();
        try { return CoreAudioDevices.List(output: true); }
        catch { return Array.Empty<AudioDevice>(); }
    }

    public IAudioCapture OpenOutput(string? deviceId)
        => OperatingSystem.IsMacOSVersionAtLeast(14, 2)
            ? new MacOutputTap(string.IsNullOrEmpty(deviceId) ? null : deviceId)
            : throw new AudioDeviceUnavailableException("Recording what a sound card plays needs macOS 14.2 or later");

    public string OutputPermission => "macOS must allow it: System Settings › Privacy & Security › Screen & System Audio Recording";

    /// <summary>macOS asks when a tap starts. A second of it, thrown away, brings the question up.</summary>
    public void AskForOutput()
    {
        if (!OperatingSystem.IsMacOSVersionAtLeast(14, 2) || Interlocked.Exchange(ref _asking, 1) != 0) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                using var tap = OpenOutput(null);
                tap.Start();
                Thread.Sleep(1000);
            }
            catch { /* the recording itself says what is wrong */ }
            finally { Volatile.Write(ref _asking, 0); }
        });
    }

    private int _asking;

    public IAudioCapture OpenInput(string? deviceId)
    {
        if (!OperatingSystem.IsMacOS())
            throw new AudioDeviceUnavailableException("This build can't record from sound inputs on this operating system.");

        uint device;
        string? uid;
        try
        {
            if (!string.IsNullOrEmpty(deviceId))
            {
                device = CoreAudioDevices.FindUsable(deviceId, K.kAudioObjectPropertyScopeInput);
                uid = deviceId;
                if (device == K.kAudioObjectUnknown) throw new AudioDeviceUnavailableException("That sound input is not connected");
            }
            else
            {
                device = CoreAudioDevices.DefaultInput();
                uid = device == K.kAudioObjectUnknown ? null : CoreAudioDevices.Uid(device);
                if (uid == null || !CoreAudioDevices.HasStreams(device, K.kAudioObjectPropertyScopeInput))
                    throw new AudioDeviceUnavailableException("No sound input is connected (a microphone, a line input or a USB mixer)");
            }
        }
        catch (AudioDeviceUnavailableException) { throw; }
        catch (Exception ex)
        {
            throw new AudioDeviceUnavailableException(string.IsNullOrEmpty(deviceId)
                ? "No sound input is connected (a microphone, a line input or a USB mixer)"
                : "That sound input is not connected", ex);
        }
        return new MacAudioInput(device, uid);
    }

    public bool CanEncode(string format)
    {
        if (format is "wav" or "mp3") return true;                            // (both are written by Core)
        if (format != "flac" || !OperatingSystem.IsMacOS()) return false;
        if (_can.TryGetValue(format, out bool ok)) return ok;
        ok = ExtAudioFileEncoder.CanWriteFlac();
        _can[format] = ok;
        return ok;
    }

    public IRecordingEncoder CreateEncoder(string format, string path, int sampleRate, int channels, int kbps)
    {
        if (format == "wav") return new WavRecordingWriter(path, sampleRate, channels);
        if (format == "mp3") return new Mp3RecordingWriter(path, sampleRate, channels, kbps);
        if (format != "flac") throw new NotSupportedException($"Unknown format “{format}”");
        if (!OperatingSystem.IsMacOS())
            throw new NotSupportedException("FLAC files can't be written on this computer — choose WAV in Settings › Recording.");
        return ExtAudioFileEncoder.CreateFlac(path, sampleRate, channels);
    }

    /// <summary>Why macOS refused an input, in words the user can act on.</summary>
    internal static string Why(Exception ex)
    {
        int status = ex is CoreAudioException c ? c.Status : ex.InnerException is CoreAudioException ic ? ic.Status : 0;
        return status switch
        {
            K.kAudioQueueErr_Permissions
                => "macOS does not let this app use the microphone (System Settings › Privacy & Security › Microphone)",
            K.kAudioDevicePermissionsError => "The sound input is in use by another program",
            K.kAudioQueueErr_InvalidDevice or K.kAudioHardwareBadDeviceError or K.kAudioHardwareBadObjectError => "That sound input is not connected",
            _ => ex.Message.Trim(),
        };
    }
}

/// <summary>
/// An open input: an AudioToolbox input AudioQueue on one card (kAudioQueueProperty_CurrentDevice = its UID), 32-bit float at the card's
/// nominal rate, one channel for a mono card (copied to both sides here) or the first two. Three buffers of 100 ms circulate, as the
/// Windows input's 100 ms. When the card goes away <see cref="Stopped"/> is raised once (on a thread-pool thread).
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe class MacAudioInput : IAudioCapture
{
    private const int BufferCount = 3;
    private const int BufferMilliseconds = 100;

    private static readonly IntPtr BufferProc = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, uint, IntPtr, void>)&OnBuffer;
    private static readonly IntPtr RunningProc = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&OnRunningChanged;

    private readonly object _gate = new();
    private readonly object _fill = new();
    private readonly int _rate, _channels, _frameBytes;
    private readonly nint _id;
    private IntPtr _queue, _deviceUid;
    private DeviceWatch? _watch;
    private float[] _buf = new float[8192];
    private volatile bool _closing;
    private bool _started, _disposed;
    private int _stoppedRaised;

    public MacAudioInput(uint device, string uid)
    {
        double nominal = CoreAudioDevices.NominalRate(device);
        _rate = nominal >= 8000 && nominal <= 768000 ? (int)Math.Round(nominal) : 48000;
        _channels = CoreAudioDevices.Channels(device, K.kAudioObjectPropertyScopeInput) == 1 ? 1 : 2;
        _frameBytes = sizeof(float) * _channels;
        _id = NativeCallbacks.Add(this);
        try { Open(device, uid); }
        catch (AudioDeviceUnavailableException)
        {
            Dispose();
            throw;
        }
        catch (Exception ex)
        {
            Dispose();
            throw new AudioDeviceUnavailableException(MacRecordingBackend.Why(ex), ex);
        }
    }

    private void Open(uint device, string uid)
    {
        var format = AudioFormats.Float32(_rate, _channels);
        IntPtr q;
        Native.Check(Native.AudioQueueNewInput(&format, BufferProc, _id, IntPtr.Zero, IntPtr.Zero, 0, &q), "AudioQueueNewInput");
        lock (_gate) _queue = q;

        IntPtr cf = Native.CFStringFrom(uid);
        lock (_gate) _deviceUid = cf;
        Native.Check(Native.AudioQueueSetProperty(q, K.kAudioQueueProperty_CurrentDevice, &cf, (uint)IntPtr.Size),
            "AudioQueueSetProperty(kAudioQueueProperty_CurrentDevice)");
        Native.AudioQueueAddPropertyListener(q, K.kAudioQueueProperty_IsRunning, RunningProc, _id);

        uint bytes = (uint)(Math.Max(256, _rate * BufferMilliseconds / 1000) * _frameBytes);
        for (int i = 0; i < BufferCount; i++)
        {
            IntPtr b;
            Native.Check(Native.AudioQueueAllocateBuffer(q, bytes, &b), "AudioQueueAllocateBuffer");
            Native.Check(Native.AudioQueueEnqueueBuffer(q, b, 0, IntPtr.Zero), "AudioQueueEnqueueBuffer");     // (empty: the queue fills it)
        }
        var watch = new DeviceWatch(device, uid, () => RaiseStopped(new IOException("That sound input is not connected")));
        lock (_gate) _watch = watch;
    }

    public int SampleRate => _rate;
    public event Action<float[], int, int>? Samples;
    public event Action<Exception?>? Stopped;

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MacAudioInput));
            if (_started) return;
            try { Native.Check(Native.AudioQueueStart(_queue, IntPtr.Zero), "AudioQueueStart"); }
            catch (Exception ex) { throw new AudioDeviceUnavailableException(MacRecordingBackend.Why(ex), ex); }
            _started = true;
        }
    }

    /// <summary>AudioQueueInputCallback, on the queue's thread: a buffer of sound came in.</summary>
    [UnmanagedCallersOnly]
    private static void OnBuffer(IntPtr user, IntPtr queue, IntPtr buffer, IntPtr startTime, uint packetDescCount, IntPtr packetDescs)
    {
        try
        {
            if (NativeCallbacks.Get(user) is not MacAudioInput input) return;
            lock (input._fill)
            {
                if (input._closing) return;          // closing: the buffer is not given back
                input.Take(buffer);
                Native.AudioQueueEnqueueBuffer(queue, buffer, 0, IntPtr.Zero);
            }
        }
        catch { /* nothing may escape into the queue's thread */ }
    }

    /// <summary>The buffer as stereo float (left and right in turn) for the listeners; they copy what they need.</summary>
    private void Take(IntPtr bufferRef)
    {
        var b = (AudioQueueBuffer*)bufferRef;
        int frames = (int)(b->mAudioDataByteSize / (uint)_frameBytes);
        if (frames <= 0 || b->mAudioData == IntPtr.Zero) return;
        if (_buf.Length < frames * 2) _buf = new float[frames * 2];
        var src = (float*)b->mAudioData;
        if (_channels == 2)
        {
            new ReadOnlySpan<float>(src, frames * 2).CopyTo(_buf);
        }
        else
        {
            for (int i = 0; i < frames; i++)
            {
                float v = src[i];
                _buf[2 * i] = v;
                _buf[2 * i + 1] = v;
            }
        }
        try { Samples?.Invoke(_buf, 0, frames); }
        catch { /* a listener's problem must never stop the input */ }
    }

    [UnmanagedCallersOnly]
    private static void OnRunningChanged(IntPtr user, IntPtr queue, uint property)
    {
        try
        {
            if (NativeCallbacks.Get(user) is MacAudioInput input && !input._closing)
                ThreadPool.QueueUserWorkItem(static x => x.CheckRunning(), input, preferLocal: false);
        }
        catch { /* nothing may escape into the queue's thread */ }
    }

    private void CheckRunning()
    {
        bool stopped;
        lock (_gate)
        {
            if (_disposed || !_started || _closing || _queue == IntPtr.Zero) return;
            uint running = 1, size = sizeof(uint);
            stopped = Native.AudioQueueGetProperty(_queue, K.kAudioQueueProperty_IsRunning, &running, &size) == 0 && running == 0;
        }
        if (stopped) RaiseStopped(new IOException("macOS stopped the sound input"));
    }

    /// <summary>Once, on a thread-pool thread (the Recorder may dispose this input from its handler).</summary>
    private void RaiseStopped(Exception? reason)
    {
        if (_closing || Interlocked.Exchange(ref _stoppedRaised, 1) != 0) return;
        try { Stopped?.Invoke(reason); }
        catch { /* the listener's problem */ }
    }

    public void Dispose()
    {
        IntPtr q, cf;
        DeviceWatch? watch;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _closing = true;
            q = _queue;
            _queue = IntPtr.Zero;
            cf = _deviceUid;
            _deviceUid = IntPtr.Zero;
            watch = _watch;
            _watch = null;
        }
        watch?.Dispose();
        if (q != IntPtr.Zero)
        {
            Native.AudioQueueRemovePropertyListener(q, K.kAudioQueueProperty_IsRunning, RunningProc, _id);
            bool entered = false;
            try { Monitor.TryEnter(_fill, TimeSpan.FromSeconds(2), ref entered); }     // a buffer being handed on is finished first
            finally { if (entered) Monitor.Exit(_fill); }
            Native.AudioQueueStop(q, 1);
            Native.AudioQueueDispose(q, 1);
        }
        NativeCallbacks.Remove(_id);
        if (cf != IntPtr.Zero) Native.CFRelease(cf);
    }
}

/// <summary>
/// A recording file written by AudioToolbox's ExtAudioFile (ExtendedAudioFile.h): the Recorder's 16-bit samples go in as the client
/// format, the system's encoder writes the file. Write is synchronous (the Recorder calls it on its writer thread); the file is
/// finished by ExtAudioFileDispose.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe class ExtAudioFileEncoder : IRecordingEncoder
{
    private readonly object _lock = new();
    private readonly int _channels;
    private IntPtr _file;
    private bool _finished;

    private ExtAudioFileEncoder(IntPtr file, int channels)
    {
        _file = file;
        _channels = channels;
    }

    /// <summary>A FLAC file (kAudioFileFLACType, kAudioFormatFLAC from 16-bit source data). Throws when macOS can't write it.</summary>
    public static ExtAudioFileEncoder CreateFlac(string path, int sampleRate, int channels)
    {
        try { return Create(path, K.kAudioFileFLACType, K.kAudioFormatFLAC, K.kAppleLosslessFormatFlag_16BitSourceData, sampleRate, channels); }
        catch (CoreAudioException ex) when (ex.Status is K.kAudioFileUnsupportedDataFormatError or K.kAudioFileUnsupportedFileTypeError)
        {
            throw new NotSupportedException($"macOS can't write FLAC at {sampleRate} Hz on this computer — choose WAV in Settings › Recording", ex);
        }
    }

    private static ExtAudioFileEncoder Create(string path, uint fileType, uint formatId, uint formatFlags, int rate, int channels)
    {
        if (channels is < 1 or > 2) throw new ArgumentOutOfRangeException(nameof(channels));
        // the file's format: the encoder fills in the rest (kAudioFormatProperty_FormatInfo); if it can't, ExtAudioFile decides
        var fileFormat = new AudioStreamBasicDescription
        {
            mSampleRate = rate,
            mFormatID = formatId,
            mFormatFlags = formatFlags,
            mChannelsPerFrame = (uint)channels,
        };
        uint size = (uint)sizeof(AudioStreamBasicDescription);
        Native.AudioFormatGetProperty(K.kAudioFormatProperty_FormatInfo, 0, null, &size, &fileFormat);

        string full = Path.GetFullPath(path);
        IntPtr url = Native.FileUrl(full);
        IntPtr file = IntPtr.Zero;
        try
        {
            Native.Check(Native.ExtAudioFileCreateWithURL(url, fileType, &fileFormat, IntPtr.Zero, K.kAudioFileFlags_EraseFile, &file),
                "ExtAudioFileCreateWithURL");
        }
        finally { Native.CFRelease(url); }

        try
        {
            var client = AudioFormats.Pcm16(rate, channels);
            Native.Check(Native.ExtAudioFileSetProperty(file, K.kExtAudioFileProperty_ClientDataFormat, (uint)sizeof(AudioStreamBasicDescription), &client),
                "ExtAudioFileSetProperty(kExtAudioFileProperty_ClientDataFormat)");
        }
        catch
        {
            Native.ExtAudioFileDispose(file);
            try { if (File.Exists(full) && new FileInfo(full).Length < 4096) File.Delete(full); } catch { /* leave it */ }
            throw;
        }
        return new ExtAudioFileEncoder(file, channels);
    }

    public void Write(byte[] pcm16, int count)
    {
        ArgumentNullException.ThrowIfNull(pcm16);
        if (count <= 0) return;
        if (count > pcm16.Length) throw new ArgumentOutOfRangeException(nameof(count));
        lock (_lock)
        {
            if (_finished || _file == IntPtr.Zero) return;
            uint frames = (uint)(count / (2 * _channels));
            if (frames == 0) return;
            fixed (byte* p = pcm16)
            {
                var list = new AudioBufferList1
                {
                    mNumberBuffers = 1,
                    mBuffers = new AudioBuffer { mNumberChannels = (uint)_channels, mDataByteSize = frames * 2 * (uint)_channels, mData = (IntPtr)p },
                };
                int st = Native.ExtAudioFileWrite(_file, frames, &list);
                if (st != 0) throw new IOException($"The recording file could not be written ({CoreAudioException.Describe(st)})", new CoreAudioException(st, "ExtAudioFileWrite"));
            }
        }
    }

    public void Finish()
    {
        int st;
        lock (_lock)
        {
            if (_finished) return;
            _finished = true;
            st = _file == IntPtr.Zero ? 0 : Native.ExtAudioFileDispose(_file);
            _file = IntPtr.Zero;
        }
        if (st != 0) throw new IOException($"The recording file could not be finished ({CoreAudioException.Describe(st)})", new CoreAudioException(st, "ExtAudioFileDispose"));
    }

    public void Dispose()
    {
        try { Finish(); } catch { /* the file is as far as it got */ }
    }

    /// <summary>
    /// Can this Mac write FLAC? An encoder for kAudioFormatFLAC must exist (kAudioFormatProperty_Encoders), and a short file of silence
    /// is really written to the temp folder and deleted again (as the Windows backend asks Media Foundation for a media type).
    /// </summary>
    public static bool CanWriteFlac()
    {
        uint id = K.kAudioFormatFLAC, size = 0;
        if (Native.AudioFormatGetPropertyInfo(K.kAudioFormatProperty_Encoders, sizeof(uint), &id, &size) != 0 || size == 0) return false;
        string tmp = Path.Combine(Path.GetTempPath(), $"rsc-flac-check-{Guid.NewGuid():N}.flac");
        try
        {
            using var enc = CreateFlac(tmp, 44100, 2);
            var silence = new byte[4096 * 4];
            enc.Write(silence, silence.Length);
            enc.Finish();
            return new FileInfo(tmp).Length > 0;
        }
        catch { return false; }
        finally
        {
            try { File.Delete(tmp); } catch { /* temp folder */ }
        }
    }
}
