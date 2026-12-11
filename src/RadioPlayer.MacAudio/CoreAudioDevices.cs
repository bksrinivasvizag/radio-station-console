using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.MacAudio;

/// <summary>One CoreAudio device as the HAL describes it (for the lists and the self-test).</summary>
internal sealed record CoreAudioDevice(
    uint Id, string Uid, string Name, bool HasOutput, bool HasInput, int OutputChannels, int InputChannels,
    double SampleRate, bool Alive, bool Hidden);

/// <summary>
/// The sound cards, read from the HAL (CoreAudio/AudioHardware.h) on the system object (kAudioObjectSystemObject). A card is found
/// again by its UID (kAudioDevicePropertyDeviceUID), which stays the same across restarts and re-plugging; the AudioObjectID does not.
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe class CoreAudioDevices
{
    public static AudioObjectPropertyAddress Address(uint selector, uint scope = K.kAudioObjectPropertyScopeGlobal)
        => new() { mSelector = selector, mScope = scope, mElement = K.kAudioObjectPropertyElementMain };

    /// <summary>kAudioHardwarePropertyDevices: every device id (cards come and go between the two calls: then it asks again).</summary>
    public static uint[] DeviceIds()
    {
        var a = Address(K.kAudioHardwarePropertyDevices);
        for (int attempt = 0; ; attempt++)
        {
            uint size = 0;
            Native.Check(Native.AudioObjectGetPropertyDataSize(K.kAudioObjectSystemObject, &a, 0, null, &size),
                "AudioObjectGetPropertyDataSize(kAudioHardwarePropertyDevices)");
            if (size < sizeof(uint)) return Array.Empty<uint>();
            var ids = new uint[size / sizeof(uint)];
            int st;
            fixed (uint* p = ids) st = Native.AudioObjectGetPropertyData(K.kAudioObjectSystemObject, &a, 0, null, &size, p);
            if (st != 0 && attempt < 3) continue;      // (the list grew in between)
            Native.Check(st, "AudioObjectGetPropertyData(kAudioHardwarePropertyDevices)");
            int n = (int)Math.Min(size / sizeof(uint), (uint)ids.Length);
            return n == ids.Length ? ids : ids[..n];
        }
    }

    public static bool TryGetUInt32(uint obj, uint selector, uint scope, out uint value)
    {
        var a = Address(selector, scope);
        uint v = 0, size = sizeof(uint);
        int st = Native.AudioObjectGetPropertyData(obj, &a, 0, null, &size, &v);
        value = v;
        return st == 0 && size == sizeof(uint);
    }

    /// <summary>A CFString property (name, UID): the HAL hands over a reference that we must release.</summary>
    public static string? GetString(uint obj, uint selector)
    {
        var a = Address(selector);
        IntPtr cf = IntPtr.Zero;
        uint size = (uint)IntPtr.Size;
        if (Native.AudioObjectGetPropertyData(obj, &a, 0, null, &size, &cf) != 0 || cf == IntPtr.Zero) return null;
        try { return Native.StringFrom(cf); }
        finally { Native.CFRelease(cf); }
    }

    public static string? Uid(uint device) => GetString(device, K.kAudioDevicePropertyDeviceUID);

    public static string Name(uint device)
        => GetString(device, K.kAudioObjectPropertyName) is { Length: > 0 } n ? n : Uid(device) ?? $"Device {device}";

    /// <summary>kAudioDevicePropertyStreams in the input or output scope: does the card have streams that way at all?</summary>
    public static bool HasStreams(uint device, uint scope)
    {
        var a = Address(K.kAudioDevicePropertyStreams, scope);
        uint size = 0;
        return Native.AudioObjectGetPropertyDataSize(device, &a, 0, null, &size) == 0 && size >= sizeof(uint);
    }

    /// <summary>kAudioDevicePropertyStreamConfiguration (an AudioBufferList): the channels of all its streams that way.</summary>
    public static int Channels(uint device, uint scope)
    {
        var a = Address(K.kAudioDevicePropertyStreamConfiguration, scope);
        uint size = 0;
        if (Native.AudioObjectGetPropertyDataSize(device, &a, 0, null, &size) != 0 || size < sizeof(uint)) return 0;
        byte* mem = (byte*)NativeMemory.AllocZeroed(size);
        try
        {
            if (Native.AudioObjectGetPropertyData(device, &a, 0, null, &size, mem) != 0) return 0;
            var list = (AudioBufferList1*)mem;
            var buffers = &list->mBuffers;                              // (offset 8: the list's AudioBuffers start after 4 bytes of padding)
            long first = (byte*)buffers - mem;
            int total = 0;
            for (uint i = 0; i < list->mNumberBuffers && first + (i + 1) * sizeof(AudioBuffer) <= size; i++)
                total += (int)buffers[i].mNumberChannels;
            return total;
        }
        finally { NativeMemory.Free(mem); }
    }

    public static double NominalRate(uint device)
    {
        var a = Address(K.kAudioDevicePropertyNominalSampleRate);
        double rate = 0;
        uint size = sizeof(double);
        return Native.AudioObjectGetPropertyData(device, &a, 0, null, &size, &rate) == 0 ? rate : 0;
    }

    /// <summary>kAudioDevicePropertyDeviceIsAlive; a device that is gone answers with an error, which counts as not alive.</summary>
    public static bool IsAlive(uint device) => TryGetUInt32(device, K.kAudioDevicePropertyDeviceIsAlive, K.kAudioObjectPropertyScopeGlobal, out var v) && v != 0;

    public static bool IsHidden(uint device) => TryGetUInt32(device, K.kAudioDevicePropertyIsHidden, K.kAudioObjectPropertyScopeGlobal, out var v) && v != 0;

    public static uint DefaultOutput()
        => TryGetUInt32(K.kAudioObjectSystemObject, K.kAudioHardwarePropertyDefaultOutputDevice, K.kAudioObjectPropertyScopeGlobal, out var d) ? d : K.kAudioObjectUnknown;

    public static uint DefaultInput()
        => TryGetUInt32(K.kAudioObjectSystemObject, K.kAudioHardwarePropertyDefaultInputDevice, K.kAudioObjectPropertyScopeGlobal, out var d) ? d : K.kAudioObjectUnknown;

    /// <summary>The device with this UID now, or 0 (kAudioObjectUnknown).</summary>
    public static uint FindByUid(string uid)
    {
        foreach (var id in DeviceIds())
            if (string.Equals(Uid(id), uid, StringComparison.Ordinal)) return id;
        return K.kAudioObjectUnknown;
    }

    /// <summary>A card that can be opened that way now: there, alive, with streams in that scope.</summary>
    public static uint FindUsable(string uid, uint scope)
    {
        uint d = FindByUid(uid);
        return d != K.kAudioObjectUnknown && IsAlive(d) && HasStreams(d, scope) ? d : K.kAudioObjectUnknown;
    }

    public static CoreAudioDevice Describe(uint id)
    {
        bool hasOut = HasStreams(id, K.kAudioObjectPropertyScopeOutput), hasIn = HasStreams(id, K.kAudioObjectPropertyScopeInput);
        return new CoreAudioDevice(id, Uid(id) ?? "", Name(id), hasOut, hasIn,
            hasOut ? Channels(id, K.kAudioObjectPropertyScopeOutput) : 0, hasIn ? Channels(id, K.kAudioObjectPropertyScopeInput) : 0,
            NominalRate(id), IsAlive(id), IsHidden(id));
    }

    public static List<CoreAudioDevice> All()
    {
        var list = new List<CoreAudioDevice>();
        foreach (var id in DeviceIds())
        {
            try { list.Add(Describe(id)); }
            catch { /* went away while we asked */ }
        }
        return list;
    }

    /// <summary>
    /// The cards the user can choose, as <see cref="AudioDevice"/> (id = UID): alive, not hidden, with streams that way. Like the Windows
    /// list (active endpoints only) it does not include the "default" entry.
    /// </summary>
    public static List<AudioDevice> List(bool output)
    {
        var list = new List<AudioDevice>();
        foreach (var d in All())
        {
            if (!d.Alive || d.Hidden || d.Uid.Length == 0) continue;
            if (output ? !d.HasOutput : !d.HasInput) continue;
            list.Add(new AudioDevice(d.Uid, d.Name));
        }
        return list;
    }
}

/// <summary>
/// Notices that a card went away (unplugged, switched off, a Bluetooth device out of range): it listens to the card's
/// kAudioDevicePropertyDeviceIsAlive and to the system's device list (kAudioHardwarePropertyDevices), and calls <c>lost</c> once,
/// on a thread-pool thread (never on the HAL's notification thread, so the handler may stop and dispose queues).
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe class DeviceWatch : IDisposable
{
    private static readonly IntPtr ListenerProc = (IntPtr)(delegate* unmanaged<uint, uint, AudioObjectPropertyAddress*, IntPtr, int>)&OnProperty;

    private readonly uint _device;
    private readonly string _uid;
    private readonly Action _lost;
    private readonly nint _id;
    private readonly bool _onDevice, _onSystem;
    private int _fired, _disposed, _requests;

    public DeviceWatch(uint device, string uid, Action lost)
    {
        _device = device;
        _uid = uid;
        _lost = lost;
        _id = NativeCallbacks.Add(this);
        var alive = CoreAudioDevices.Address(K.kAudioDevicePropertyDeviceIsAlive);
        var devices = CoreAudioDevices.Address(K.kAudioHardwarePropertyDevices);
        _onDevice = Native.AudioObjectAddPropertyListener(device, &alive, ListenerProc, _id) == 0;
        _onSystem = Native.AudioObjectAddPropertyListener(K.kAudioObjectSystemObject, &devices, ListenerProc, _id) == 0;
        Schedule();      // (it may have gone between being found and being watched)
    }

    /// <summary>AudioObjectPropertyListenerProc: only hands the work to the thread pool.</summary>
    [UnmanagedCallersOnly]
    private static int OnProperty(uint objectId, uint count, AudioObjectPropertyAddress* addresses, IntPtr client)
    {
        try
        {
            if (NativeCallbacks.Get(client) is DeviceWatch w) w.Schedule();
        }
        catch { /* nothing may escape into the HAL's thread */ }
        return 0;
    }

    /// <summary>One check runs at a time; a change that comes while it runs makes it look once more (nothing is missed).</summary>
    private void Schedule()
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _fired) != 0) return;
        if (Interlocked.Increment(ref _requests) == 1)
            ThreadPool.QueueUserWorkItem(static w => w.CheckLoop(), this, preferLocal: false);
    }

    private void CheckLoop()
    {
        int seen;
        do
        {
            seen = Volatile.Read(ref _requests);
            Check();
        }
        while (Interlocked.Add(ref _requests, -seen) != 0);
    }

    private void Check()
    {
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _fired) != 0) return;
            bool there = CoreAudioDevices.IsAlive(_device) && CoreAudioDevices.FindByUid(_uid) == _device;
            if (there || Interlocked.Exchange(ref _fired, 1) != 0) return;
            try { _lost(); } catch { /* the owner's problem */ }
        }
        catch { /* a HAL question failed: look again at the next change */ }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var alive = CoreAudioDevices.Address(K.kAudioDevicePropertyDeviceIsAlive);
        var devices = CoreAudioDevices.Address(K.kAudioHardwarePropertyDevices);
        if (_onDevice) Native.AudioObjectRemovePropertyListener(_device, &alive, ListenerProc, _id);      // (an error if the device is gone: fine)
        if (_onSystem) Native.AudioObjectRemovePropertyListener(K.kAudioObjectSystemObject, &devices, ListenerProc, _id);
        NativeCallbacks.Remove(_id);
    }
}
