using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.Wave;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.MacAudio;

/// <summary>
/// One sound card playing an <see cref="ISampleProvider"/> through an AudioToolbox output AudioQueue (AudioQueue.h): 32-bit float,
/// interleaved, at the source's rate and channel count (the queue converts to whatever the card runs at). Three buffers of 60 ms
/// circulate: the queue's own thread calls back with an empty one, it is filled from the source and given back.
///
/// Like the Windows output it plays until it is disposed: when the source returns fewer samples than asked the rest is silence.
/// With a card chosen by UID (kAudioQueueProperty_CurrentDevice) it stays on that card; when the card goes away the queue is
/// stopped (so the sound never moves to another card) and <c>onLost</c> is called. Without a UID the queue plays on the system
/// default output.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe class MacAudioOutput : ILosableOutput
{
    private const int BufferCount = 3;
    private const int BufferMilliseconds = 60;

    private static readonly IntPtr BufferProc = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&OnBuffer;
    private static readonly IntPtr RunningProc = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&OnRunningChanged;

    private readonly object _gate = new();     // the queue's life: start, stop, dispose
    private readonly object _fill = new();     // a buffer being filled (the queue's thread)
    private readonly ISampleProvider _source;
    private readonly int _rate, _channels, _frameBytes, _framesPerBuffer;
    private readonly float[] _scratch;
    private readonly nint _id;
    private readonly Action<MacAudioOutput>? _onLost;
    private IntPtr _queue;
    private IntPtr _deviceUid;                  // the CFString the queue was given; released after the queue is gone
    private DeviceWatch? _watch;
    private volatile bool _closing;
    private bool _started, _disposed;
    private int _lost;

    /// <summary>The card's UID, or null for the system default output.</summary>
    public string? DeviceId { get; }

    /// <summary>True once the card went away (the queue was stopped).</summary>
    public bool IsLost => Volatile.Read(ref _lost) != 0;

    /// <inheritdoc/>
    public event Action? Lost;

    /// <summary>About how long it takes a sample from the source to the card (the queued buffers; the card's own latency comes on top).</summary>
    public TimeSpan Latency => TimeSpan.FromSeconds((double)_framesPerBuffer * BufferCount / _rate);

    private MacAudioOutput(ISampleProvider source, string? deviceUid, Action<MacAudioOutput>? onLost)
    {
        _source = source;
        DeviceId = string.IsNullOrEmpty(deviceUid) ? null : deviceUid;
        _onLost = onLost;
        _rate = source.WaveFormat.SampleRate > 0 ? source.WaveFormat.SampleRate : PlayerEngine.SampleRate;
        _channels = Math.Max(1, source.WaveFormat.Channels);
        _frameBytes = sizeof(float) * _channels;
        _framesPerBuffer = Math.Max(256, _rate * BufferMilliseconds / 1000);
        _scratch = new float[_framesPerBuffer * _channels];
        _id = NativeCallbacks.Add(this);
    }

    /// <summary>Opens the queue on the card (null: the default output), fills its buffers and starts it. Throws when macOS refuses.</summary>
    public static MacAudioOutput Open(ISampleProvider source, string? deviceUid, Action<MacAudioOutput>? onLost)
    {
        var o = new MacAudioOutput(source, deviceUid, onLost);
        try { o.Start(); }
        catch
        {
            o.Dispose();
            throw;
        }
        return o;
    }

    private void Start()
    {
        var format = AudioFormats.Float32(_rate, _channels);
        IntPtr q;
        // NULL run loop: the callbacks come on a thread of the queue's own
        Native.Check(Native.AudioQueueNewOutput(&format, BufferProc, _id, IntPtr.Zero, IntPtr.Zero, 0, &q), "AudioQueueNewOutput");
        lock (_gate) _queue = q;

        if (DeviceId != null)
        {
            uint device = CoreAudioDevices.FindUsable(DeviceId, K.kAudioObjectPropertyScopeOutput);
            if (device == K.kAudioObjectUnknown) throw new AudioDeviceUnavailableException();
            IntPtr cf = Native.CFStringFrom(DeviceId);
            lock (_gate) _deviceUid = cf;
            Native.Check(Native.AudioQueueSetProperty(q, K.kAudioQueueProperty_CurrentDevice, &cf, (uint)IntPtr.Size),
                "AudioQueueSetProperty(kAudioQueueProperty_CurrentDevice)");
            var watch = new DeviceWatch(device, DeviceId, OnDeviceGone);
            lock (_gate) _watch = watch;
        }

        // only to notice a queue that stops by itself (its card went away, the audio server restarted)
        Native.AudioQueueAddPropertyListener(q, K.kAudioQueueProperty_IsRunning, RunningProc, _id);

        uint bytes = (uint)(_framesPerBuffer * _frameBytes);
        var buffers = new IntPtr[BufferCount];
        for (int i = 0; i < BufferCount; i++)
        {
            IntPtr b;
            Native.Check(Native.AudioQueueAllocateBuffer(q, bytes, &b), "AudioQueueAllocateBuffer");
            buffers[i] = b;
        }
        // primed with the first sound (on this thread: the queue is not running yet), so it starts at once
        lock (_fill)
        {
            foreach (var b in buffers) Native.Check(FillAndEnqueue(q, b), "AudioQueueEnqueueBuffer");
        }
        Native.Check(Native.AudioQueueStart(q, IntPtr.Zero), "AudioQueueStart");
        lock (_gate) _started = true;
    }

    /// <summary>Fills one queue buffer from the source (silence for what it does not give) and hands it back. Returns the OSStatus of the enqueue.</summary>
    private int FillAndEnqueue(IntPtr queue, IntPtr bufferRef)
    {
        var b = (AudioQueueBuffer*)bufferRef;
        int frames = Math.Min((int)(b->mAudioDataBytesCapacity / (uint)_frameBytes), _framesPerBuffer);
        int samples = frames * _channels;
        int got = 0;
        if (!_closing && samples > 0)
        {
            try { got = Math.Clamp(_source.Read(_scratch, 0, samples), 0, samples); }
            catch { got = 0; }        // a broken source must not take the card's thread down: this piece is silent
        }
        var dst = new Span<float>((void*)b->mAudioData, samples);
        _scratch.AsSpan(0, got).CopyTo(dst);
        dst.Slice(got).Clear();
        b->mAudioDataByteSize = (uint)(samples * sizeof(float));
        return Native.AudioQueueEnqueueBuffer(queue, bufferRef, 0, IntPtr.Zero);
    }

    /// <summary>AudioQueueOutputCallback, on the queue's thread: a buffer was played and is free again.</summary>
    [UnmanagedCallersOnly]
    private static void OnBuffer(IntPtr user, IntPtr queue, IntPtr buffer)
    {
        try
        {
            if (NativeCallbacks.Get(user) is not MacAudioOutput o) return;
            lock (o._fill)
            {
                if (o._closing) return;          // stopping: the buffer is not given back
                o.FillAndEnqueue(queue, buffer);
            }
        }
        catch { /* nothing may escape into the queue's thread */ }
    }

    /// <summary>AudioQueuePropertyListenerProc for kAudioQueueProperty_IsRunning: looked at on the thread pool.</summary>
    [UnmanagedCallersOnly]
    private static void OnRunningChanged(IntPtr user, IntPtr queue, uint property)
    {
        try
        {
            if (NativeCallbacks.Get(user) is MacAudioOutput o && !o._closing)
                ThreadPool.QueueUserWorkItem(static x => x.CheckRunning(), o, preferLocal: false);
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
        if (stopped) OnDeviceGone();
    }

    /// <summary>The card went away (thread pool): stop taking sound and stop the queue, so it never plays on another card.</summary>
    private void OnDeviceGone()
    {
        if (Interlocked.Exchange(ref _lost, 1) != 0) return;
        lock (_gate)
        {
            if (_disposed) return;
            _closing = true;
            if (_queue != IntPtr.Zero) Native.AudioQueueStop(_queue, 1);
        }
        try { _onLost?.Invoke(this); } catch { /* the listener's problem */ }
        try { Lost?.Invoke(); } catch { /* the listener's problem */ }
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
            // a buffer being filled right now is finished first (its memory belongs to the queue); a source stuck for longer is not waited for
            bool entered = false;
            try { Monitor.TryEnter(_fill, TimeSpan.FromSeconds(2), ref entered); }
            finally { if (entered) Monitor.Exit(_fill); }
            Native.AudioQueueStop(q, 1);           // immediate: synchronous, nothing more is played
            Native.AudioQueueDispose(q, 1);        // also frees the buffers
        }
        NativeCallbacks.Remove(_id);
        if (cf != IntPtr.Zero) Native.CFRelease(cf);
    }
}
