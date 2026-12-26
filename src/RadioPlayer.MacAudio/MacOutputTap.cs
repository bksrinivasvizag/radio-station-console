using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.MacAudio;

/// <summary>
/// What a sound card plays, all of it, from every program: a CoreAudio process tap (CATapDescription, AudioHardwareCreateProcessTap,
/// macOS 14.2 and later), read through a private aggregate device whose clock is the card. The sound itself is not touched and
/// nothing is muted. macOS asks the user once whether the app may do this (NSAudioCaptureUsageDescription in the bundle's Info.plist);
/// until it is allowed the tap runs and gives silence, without an error.
///
/// The card's own thread only copies the sound into a ring; a thread here hands it on every 20 ms.
/// </summary>
[SupportedOSPlatform("macos14.2")]
internal sealed unsafe class MacOutputTap : IAudioCapture
{
    private static readonly IntPtr IoProc = (IntPtr)(delegate* unmanaged<uint, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, int>)&OnSound;

    private readonly object _gate = new();
    private readonly nint _id;
    private readonly int _rate;
    private readonly bool _split;                       // each channel in a buffer of its own
    private readonly float[] _ring;
    private long _written, _read;
    private uint _tap, _device;
    private IntPtr _proc;
    private DeviceWatch? _watch;
    private Thread? _thread;
    private volatile bool _closing;
    private bool _started, _disposed;
    private int _stoppedRaised;

    /// <param name="uid">The sound card, or null: everything the Mac plays, on whatever card.</param>
    /// <param name="onlyProcess">For the self-test: the sound of this one process object instead.</param>
    public MacOutputTap(string? uid, uint onlyProcess = K.kAudioObjectUnknown)
    {
        _id = NativeCallbacks.Add(this);
        try
        {
            uint card;
            if (uid != null)
            {
                card = CoreAudioDevices.FindUsable(uid, K.kAudioObjectPropertyScopeOutput);
                if (card == K.kAudioObjectUnknown) throw new AudioDeviceUnavailableException("That sound card is not connected");
            }
            else
            {
                card = CoreAudioDevices.DefaultOutput();
                if (card == K.kAudioObjectUnknown || !CoreAudioDevices.HasStreams(card, K.kAudioObjectPropertyScopeOutput))
                    throw new AudioDeviceUnavailableException("No sound card is connected");
            }
            // a "multi-output device" is made of other cards: it has no sound of its own to tap and can't be the clock
            bool made = IsAggregate(card);
            uint clock = made ? CardOf(card) : card;
            string clockUid = CoreAudioDevices.Uid(clock) ?? throw new AudioDeviceUnavailableException("That sound card is not connected");

            _tap = MakeTap(uid == null || made ? null : uid, onlyProcess);
            string tapUid = CoreAudioDevices.GetString(_tap, K.kAudioTapPropertyUID) ?? throw new CoreAudioException(K.kAudioHardwareBadObjectError, "kAudioTapPropertyUID");
            var format = TapFormat(_tap);
            _split = (format.mFormatFlags & K.kAudioFormatFlagIsNonInterleaved) != 0 && format.mChannelsPerFrame > 1;
            _device = MakeDevice(clockUid, tapUid);
            double nominal = CoreAudioDevices.NominalRate(_device);
            _rate = nominal >= 8000 && nominal <= 768000 ? (int)Math.Round(nominal) : (int)Math.Round(format.mSampleRate);
            int size = 1 << 15;
            while (size < _rate * 4) size <<= 1;                    // (two seconds of stereo)
            _ring = new float[size];

            IntPtr proc;
            Native.Check(Native.AudioDeviceCreateIOProcID(_device, IoProc, _id, &proc), "AudioDeviceCreateIOProcID");
            _proc = proc;
            OnlyTheTap();
            _watch = new DeviceWatch(clock, clockUid, () => RaiseStopped(new IOException("That sound card is not connected")));
        }
        catch (AudioDeviceUnavailableException) { Dispose(); throw; }
        catch (Exception ex)
        {
            Dispose();
            throw new AudioDeviceUnavailableException("macOS does not hand over what this sound card plays: " + ex.Message.Trim(), ex);
        }
    }

    public int SampleRate => _rate;
    public event Action<float[], int, int>? Samples;
    public event Action<Exception?>? Stopped;

    /// <summary>For the self-test: "48000 Hz, 1 stream(s) in the device".</summary>
    internal string Words => $"{_rate} Hz, {Streams(_device)} input stream(s) in the private device{(_split ? ", channels apart" : "")}";

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MacOutputTap));
            if (_started) return;
            try { Native.Check(Native.AudioDeviceStart(_device, _proc), "AudioDeviceStart"); }
            catch (Exception ex) { throw new AudioDeviceUnavailableException("macOS could not start the sound card: " + ex.Message.Trim(), ex); }
            _started = true;
            _thread = new Thread(HandOn) { IsBackground = true, Name = "Sound card recording", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
    }

    // ------------------------------------------------------------------ the sound

    /// <summary>AudioDeviceIOProc, on the card's real-time thread.</summary>
    [UnmanagedCallersOnly]
    private static int OnSound(uint device, IntPtr now, IntPtr input, IntPtr inputTime, IntPtr output, IntPtr outputTime, IntPtr client)
    {
        try
        {
            if (input != IntPtr.Zero && NativeCallbacks.Get(client) is MacOutputTap t && !t._closing) t.Take((AudioBufferList1*)input);
        }
        catch { /* nothing may escape into the card's thread */ }
        return 0;
    }

    /// <summary>The tap is the last stream of the private device (the card's own inputs, if it has any, come before it).</summary>
    private void Take(AudioBufferList1* list)
    {
        uint n = list->mNumberBuffers;
        if (n == 0) return;
        var all = &list->mBuffers;
        AudioBuffer* a = &all[n - 1], b = a;
        int step = (int)Math.Max(1, a->mNumberChannels), right = step > 1 ? 1 : 0;
        if (_split && n >= 2 && step == 1) { a = &all[n - 2]; b = &all[n - 1]; }
        if (a->mData == IntPtr.Zero || b->mData == IntPtr.Zero) return;
        int frames = (int)(a->mDataByteSize / (uint)(sizeof(float) * step));
        float* l = (float*)a->mData, r = (float*)b->mData + right;

        long w = _written;
        if (_ring.Length - (w - Volatile.Read(ref _read)) < frames * 2) return;      // (nobody listens: left out)
        int mask = _ring.Length - 1;
        for (int i = 0; i < frames; i++)
        {
            _ring[(int)(w++ & mask)] = l[i * step];
            _ring[(int)(w++ & mask)] = r[i * step];
        }
        Volatile.Write(ref _written, w);
    }

    private void HandOn()
    {
        var buf = new float[8192];
        int mask = _ring.Length - 1, turns = 0;
        while (!_closing)
        {
            Thread.Sleep(20);
            while (!_closing)
            {
                long r = _read;
                int n = (int)Math.Min(buf.Length, Volatile.Read(ref _written) - r);
                if (n < 2) break;
                for (int i = 0; i < n; i++) buf[i] = _ring[(int)((r + i) & mask)];
                Volatile.Write(ref _read, r + n);
                try { Samples?.Invoke(buf, 0, n / 2); }
                catch { /* a listener's problem must never stop the sound */ }
            }
            // the card was set to another rate (Audio MIDI Setup, another program): what comes now would play too fast or too slow
            if (++turns % 50 == 0 && CoreAudioDevices.NominalRate(_device) is var now && now >= 8000 && (int)Math.Round(now) != _rate)
            {
                RaiseStopped(new IOException("the sound card changed its sample rate"));
                return;
            }
        }
    }

    private void RaiseStopped(Exception? ex)
    {
        if (_closing || Interlocked.Exchange(ref _stoppedRaised, 1) != 0) return;
        ThreadPool.QueueUserWorkItem(_ => { if (!_closing) Stopped?.Invoke(ex); });
    }

    // ------------------------------------------------------------------ the tap and its private device

    private static IntPtr Sel(string name) => Native.sel_registerName(name);

    private static uint MakeTap(string? uid, uint onlyProcess)
    {
        NativeLibrary.TryLoad("/System/Library/Frameworks/Foundation.framework/Foundation", out _);      // (NSArray and NSNumber)
        IntPtr pool = Native.objc_autoreleasePoolPush(), cf = IntPtr.Zero, desc = IntPtr.Zero;
        try
        {
            IntPtr cls = Native.objc_getClass("CATapDescription"), arrays = Native.objc_getClass("NSArray");
            if (cls == IntPtr.Zero || arrays == IntPtr.Zero) throw new NotSupportedException("this macOS has no process taps");
            IntPtr none = Native.Send(arrays, Sel("array"));
            desc = Native.Send(cls, Sel("alloc"));
            if (onlyProcess != K.kAudioObjectUnknown)
            {
                IntPtr number = Native.Send(Native.objc_getClass("NSNumber"), Sel("numberWithUnsignedInt:"), onlyProcess);
                desc = Native.Send(desc, Sel("initStereoMixdownOfProcesses:"), Native.Send(arrays, Sel("arrayWithObject:"), number));
            }
            else if (uid == null) desc = Native.Send(desc, Sel("initStereoGlobalTapButExcludeProcesses:"), none);
            else
            {
                cf = Native.CFStringFrom(uid);
                desc = Native.Send(desc, Sel("initExcludingProcesses:andDeviceUID:withStream:"), none, cf, 0);
            }
            if (desc == IntPtr.Zero) throw new NotSupportedException("this macOS made no process tap");
            foreach (string set in new[] { "setPrivateTap:", "setPrivate:" })                             // only this app sees the tap
                if (Native.SendBool(desc, Sel("respondsToSelector:"), Sel(set)) != 0) { Native.SendSet(desc, Sel(set), 1); break; }
            uint tap = 0;
            Native.Check(Native.AudioHardwareCreateProcessTap(desc, &tap), "AudioHardwareCreateProcessTap");
            return tap != 0 ? tap : throw new CoreAudioException(K.kAudioHardwareBadObjectError, "AudioHardwareCreateProcessTap");
        }
        finally
        {
            if (desc != IntPtr.Zero) Native.Send(desc, Sel("release"));
            if (cf != IntPtr.Zero) Native.CFRelease(cf);
            Native.objc_autoreleasePoolPop(pool);
        }
    }

    private static AudioStreamBasicDescription TapFormat(uint tap)
    {
        var a = CoreAudioDevices.Address(K.kAudioTapPropertyFormat);
        AudioStreamBasicDescription f;
        uint size = (uint)sizeof(AudioStreamBasicDescription);
        Native.Check(Native.AudioObjectGetPropertyData(tap, &a, 0, null, &size, &f), "kAudioTapPropertyFormat");
        return f;
    }

    /// <summary>A device only this app sees: the card as its clock, the tap as its input. It is gone when the app closes, whatever happens.</summary>
    private static uint MakeDevice(string clockUid, string tapUid)
    {
        string plist = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict>
            <key>name</key><string>Radio Station Console recording</string>
            <key>uid</key><string>radiostationconsole.{Guid.NewGuid():N}</string>
            <key>private</key><integer>1</integer>
            <key>stacked</key><integer>0</integer>
            <key>master</key><string>{SecurityElement.Escape(clockUid)}</string>
            <key>tapautostart</key><integer>1</integer>
            <key>subdevices</key><array><dict><key>uid</key><string>{SecurityElement.Escape(clockUid)}</string></dict></array>
            <key>taps</key><array><dict><key>uid</key><string>{SecurityElement.Escape(tapUid)}</string><key>drift</key><integer>1</integer></dict></array>
            </dict></plist>
            """;
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(plist);
        IntPtr data, dict;
        fixed (byte* p = utf8) data = Native.CFDataCreate(Native.kCFAllocatorDefault, p, utf8.Length);
        try { dict = Native.CFPropertyListCreateWithData(Native.kCFAllocatorDefault, data, 0, IntPtr.Zero, IntPtr.Zero); }
        finally { Native.CFRelease(data); }
        if (dict == IntPtr.Zero) throw new InvalidOperationException("CFPropertyListCreateWithData returned NULL");
        uint device = 0;
        try { Native.Check(Native.AudioHardwareCreateAggregateDevice(dict, &device), "AudioHardwareCreateAggregateDevice"); }
        finally { Native.CFRelease(dict); }
        // (its streams can come a moment after the device)
        for (int i = 0; i < 50 && Streams(device) == 0; i++) Thread.Sleep(20);
        if (Streams(device) == 0)
        {
            Native.AudioHardwareDestroyAggregateDevice(device);
            throw new CoreAudioException(K.kAudioHardwareBadDeviceError, "AudioHardwareCreateAggregateDevice (no input)");
        }
        return device;
    }

    private static int Streams(uint device)
    {
        var a = CoreAudioDevices.Address(K.kAudioDevicePropertyStreams, K.kAudioObjectPropertyScopeInput);
        uint size = 0;
        return Native.AudioObjectGetPropertyDataSize(device, &a, 0, null, &size) == 0 ? (int)(size / sizeof(uint)) : 0;
    }

    /// <summary>
    /// Turns the card's own inputs off for us (AudioHardwareIOProcStreamUsage: the proc, the number of streams, on or off for each):
    /// they are not recorded, and macOS need not ask about a microphone.
    /// </summary>
    private void OnlyTheTap()
    {
        int n = Streams(_device);
        if (n < 2) return;
        int size = 12 + 4 * n;
        byte* mem = (byte*)NativeMemory.AllocZeroed((nuint)Math.Max(size, 16));
        try
        {
            *(IntPtr*)mem = _proc;
            *(uint*)(mem + 8) = (uint)n;
            *(uint*)(mem + 12 + 4 * (n - 1)) = 1;
            var a = CoreAudioDevices.Address(K.kAudioDevicePropertyIOProcStreamUsage, K.kAudioObjectPropertyScopeInput);
            Native.AudioObjectSetPropertyData(_device, &a, 0, null, (uint)size, mem);                   // (if it is refused, the last stream is still the tap)
        }
        finally { NativeMemory.Free(mem); }
    }

    private static bool IsAggregate(uint device)
        => CoreAudioDevices.TryGetUInt32(device, K.kAudioDevicePropertyTransportType, K.kAudioObjectPropertyScopeGlobal, out uint t) && t == K.kAudioDeviceTransportTypeAggregate;

    /// <summary>The real card in a multi-output device: its main one, else any real card that plays.</summary>
    private static uint CardOf(uint aggregate)
    {
        if (CoreAudioDevices.GetString(aggregate, K.kAudioAggregateDevicePropertyMainSubDevice) is { Length: > 0 } main
            && CoreAudioDevices.FindUsable(main, K.kAudioObjectPropertyScopeOutput) is var d && d != K.kAudioObjectUnknown && !IsAggregate(d)) return d;
        foreach (var c in CoreAudioDevices.All())
            if (c is { Alive: true, HasOutput: true, Hidden: false } && !IsAggregate(c.Id)) return c.Id;
        throw new AudioDeviceUnavailableException("No sound card is connected");
    }

    /// <summary>This program in CoreAudio's list of processes (for the self-test); 0 when it plays nothing.</summary>
    internal static uint ThisProcess()
    {
        var a = CoreAudioDevices.Address(K.kAudioHardwarePropertyTranslatePIDToProcessObject);
        int pid = Environment.ProcessId;
        uint obj = 0, size = sizeof(uint);
        return Native.AudioObjectGetPropertyData(K.kAudioObjectSystemObject, &a, sizeof(int), &pid, &size, &obj) == 0 ? obj : K.kAudioObjectUnknown;
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _closing = true;
            thread = _thread;
        }
        _watch?.Dispose();
        if (_device != 0)
        {
            if (_started) Native.AudioDeviceStop(_device, _proc);
            if (_proc != IntPtr.Zero) Native.AudioDeviceDestroyIOProcID(_device, _proc);
            Native.AudioHardwareDestroyAggregateDevice(_device);
        }
        if (_tap != 0) Native.AudioHardwareDestroyProcessTap(_tap);
        NativeCallbacks.Remove(_id);
        if (thread != null && thread != Thread.CurrentThread) thread.Join(500);
    }
}
