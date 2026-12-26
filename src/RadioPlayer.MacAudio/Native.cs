using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace RadioPlayer.MacAudio;

// Every native call of the Mac sound backend, against the system frameworks only (no third-party libraries).
// Layouts and values are those of the macOS 14 SDK headers named in the comments; the targets are 64-bit (arm64, x86_64),
// so pointers are 8 bytes and structs follow the C natural alignment that LayoutKind.Sequential gives.
// Nothing here is loaded until it is called: every caller is behind an OperatingSystem.IsMacOS() check
// (the [SupportedOSPlatform("macos")] attributes make the compiler check that).

#pragma warning disable CS0649, CS0169   // the structs below are filled in by the system, not by this code

/// <summary>AudioObjectPropertyAddress (CoreAudio/AudioHardwareBase.h): selector, scope, element — 3 × UInt32 = 12 bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AudioObjectPropertyAddress
{
    public uint mSelector;
    public uint mScope;
    public uint mElement;
}

/// <summary>AudioStreamBasicDescription (CoreAudioTypes/CoreAudioBaseTypes.h): Float64 + 8 × UInt32 = 40 bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AudioStreamBasicDescription
{
    public double mSampleRate;
    public uint mFormatID;
    public uint mFormatFlags;
    public uint mBytesPerPacket;
    public uint mFramesPerPacket;
    public uint mBytesPerFrame;
    public uint mChannelsPerFrame;
    public uint mBitsPerChannel;
    public uint mReserved;
}

/// <summary>AudioBuffer (CoreAudioBaseTypes.h): UInt32 mNumberChannels, UInt32 mDataByteSize, void* mData = 16 bytes.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AudioBuffer
{
    public uint mNumberChannels;
    public uint mDataByteSize;
    public IntPtr mData;
}

/// <summary>
/// AudioBufferList with room for one buffer (CoreAudioBaseTypes.h): UInt32 mNumberBuffers, 4 bytes padding (AudioBuffer is 8-aligned),
/// AudioBuffer mBuffers[1] = 24 bytes. Interleaved audio always uses exactly one buffer.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AudioBufferList1
{
    public uint mNumberBuffers;
    public AudioBuffer mBuffers;
}

/// <summary>
/// AudioQueueBuffer (AudioToolbox/AudioQueue.h), 56 bytes on 64-bit:
/// 0 mAudioDataBytesCapacity (UInt32) · 8 mAudioData (void*) · 16 mAudioDataByteSize (UInt32) · 24 mUserData (void*) ·
/// 32 mPacketDescriptionCapacity (UInt32) · 40 mPacketDescriptions (AudioStreamPacketDescription*) · 48 mPacketDescriptionCount (UInt32).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AudioQueueBuffer
{
    public uint mAudioDataBytesCapacity;
    public IntPtr mAudioData;
    public uint mAudioDataByteSize;
    public IntPtr mUserData;
    public uint mPacketDescriptionCapacity;
    public IntPtr mPacketDescriptions;
    public uint mPacketDescriptionCount;
}

/// <summary>CFRange (CoreFoundation/CFBase.h): CFIndex location, CFIndex length (CFIndex = signed long = 8 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CFRange
{
    public nint location;
    public nint length;
}

#pragma warning restore CS0649, CS0169

/// <summary>The constants of the Apple headers. Four-char codes are written as the big-endian UInt32 the C compiler makes of 'abcd'.</summary>
internal static class K
{
    // ---- CoreAudio/AudioHardwareBase.h, AudioHardware.h
    public const uint kAudioObjectSystemObject = 1;
    public const uint kAudioObjectUnknown = 0;
    public const uint kAudioObjectPropertyElementMain = 0;                    // (was kAudioObjectPropertyElementMaster)
    public const uint kAudioObjectPropertyScopeGlobal = 0x676C6F62;           // 'glob'
    public const uint kAudioObjectPropertyScopeInput = 0x696E7074;            // 'inpt'
    public const uint kAudioObjectPropertyScopeOutput = 0x6F757470;           // 'outp'
    public const uint kAudioObjectPropertyName = 0x6C6E616D;                  // 'lnam' (= kAudioDevicePropertyDeviceNameCFString), CFStringRef, caller releases
    public const uint kAudioHardwarePropertyDevices = 0x64657623;             // 'dev#' AudioObjectID[]
    public const uint kAudioHardwarePropertyDefaultOutputDevice = 0x644F7574; // 'dOut' AudioObjectID
    public const uint kAudioHardwarePropertyDefaultInputDevice = 0x64496E20;  // 'dIn ' AudioObjectID
    public const uint kAudioDevicePropertyDeviceUID = 0x75696420;             // 'uid ' CFStringRef, caller releases
    public const uint kAudioDevicePropertyStreams = 0x73746D23;               // 'stm#' AudioStreamID[] (scope input / output)
    public const uint kAudioDevicePropertyStreamConfiguration = 0x736C6179;   // 'slay' AudioBufferList (scope input / output)
    public const uint kAudioDevicePropertyDeviceIsAlive = 0x6C69766E;         // 'livn' UInt32
    public const uint kAudioDevicePropertyIsHidden = 0x6869646E;              // 'hidn' UInt32
    public const uint kAudioDevicePropertyNominalSampleRate = 0x6E737274;     // 'nsrt' Float64

    public const uint kAudioHardwarePropertyTranslatePIDToProcessObject = 0x69643270;   // 'id2p' AudioObjectID, qualifier pid_t
    public const uint kAudioDevicePropertyTransportType = 0x7472616E;         // 'tran' UInt32
    public const uint kAudioDeviceTransportTypeAggregate = 0x67727570;        // 'grup'
    public const uint kAudioAggregateDevicePropertyMainSubDevice = 0x616D7374; // 'amst' CFStringRef (a UID), caller releases
    public const uint kAudioDevicePropertyIOProcStreamUsage = 0x73757365;     // 'suse' AudioHardwareIOProcStreamUsage
    public const uint kAudioTapPropertyUID = 0x74756964;                      // 'tuid' CFStringRef, caller releases
    public const uint kAudioTapPropertyFormat = 0x74666D74;                   // 'tfmt' AudioStreamBasicDescription

    // ---- CoreAudio/AudioHardwareBase.h errors (OSStatus)
    public const int kAudioHardwareNotRunningError = 0x73746F70;              // 'stop'
    public const int kAudioHardwareIllegalOperationError = 0x6E6F7065;        // 'nope'
    public const int kAudioHardwareBadObjectError = 0x216F626A;               // '!obj'
    public const int kAudioHardwareBadDeviceError = 0x21646576;               // '!dev'
    public const int kAudioDevicePermissionsError = 0x21686F67;               // '!hog' (another process has the device exclusively)

    // ---- CoreAudioTypes/CoreAudioBaseTypes.h
    public const uint kAudioFormatLinearPCM = 0x6C70636D;                     // 'lpcm'
    public const uint kAudioFormatFLAC = 0x666C6163;                          // 'flac'
    public const uint kAudioFormatFlagIsFloat = 1u << 0;
    public const uint kAudioFormatFlagIsBigEndian = 1u << 1;
    public const uint kAudioFormatFlagIsSignedInteger = 1u << 2;
    public const uint kAudioFormatFlagIsPacked = 1u << 3;
    public const uint kAudioFormatFlagIsNonInterleaved = 1u << 5;
    /// <summary>kAudioFormatFlagsNativeFloatPacked: float | packed (native endian = little on arm64 / x86_64: no big-endian flag).</summary>
    public const uint kAudioFormatFlagsNativeFloatPacked = kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked;
    /// <summary>kAppleLosslessFormatFlag_16BitSourceData: the source bit depth, used by ALAC and FLAC.</summary>
    public const uint kAppleLosslessFormatFlag_16BitSourceData = 1;

    // ---- AudioToolbox/AudioQueue.h
    public const uint kAudioQueueProperty_IsRunning = 0x6171726E;             // 'aqrn' UInt32 (read only)
    public const uint kAudioQueueProperty_CurrentDevice = 0x61716364;         // 'aqcd' CFStringRef (the device UID)
    public const int kAudioQueueErr_CannotStart = -66681;
    public const int kAudioQueueErr_InvalidDevice = -66680;
    public const int kAudioQueueErr_Permissions = -66676;
    public const int kAudioQueueErr_QueueInvalidated = -66671;

    // ---- AudioToolbox/AudioFile.h
    public const uint kAudioFileFLACType = 0x666C6163;                        // 'flac'
    public const uint kAudioFileFlags_EraseFile = 1;
    public const int kAudioFileUnspecifiedError = 0x7768743F;                 // 'wht?'
    public const int kAudioFileUnsupportedFileTypeError = 0x7479703F;         // 'typ?'
    public const int kAudioFileUnsupportedDataFormatError = 0x666D743F;       // 'fmt?' (also kAudioConverterErr_FormatNotSupported)
    public const int kAudioFileInvalidFileError = 0x6474613F;                 // 'dta?'
    public const int kAudioFilePermissionsError = 0x70726D3F;                 // 'prm?'
    public const int kAudioFileEndOfFileError = -39;
    public const int fnfErr = -43;                                            // (kAudioFileFileNotFoundError)

    // ---- AudioToolbox/ExtendedAudioFile.h
    public const uint kExtAudioFileProperty_FileDataFormat = 0x66666D74;      // 'ffmt' AudioStreamBasicDescription
    public const uint kExtAudioFileProperty_ClientDataFormat = 0x63666D74;    // 'cfmt' AudioStreamBasicDescription
    public const uint kExtAudioFileProperty_FileLengthFrames = 0x2366726D;    // '#frm' SInt64, in the file's sample frames

    // ---- AudioToolbox/AudioFormat.h
    public const uint kAudioFormatProperty_FormatInfo = 0x666D7469;           // 'fmti' fills in an AudioStreamBasicDescription
    public const uint kAudioFormatProperty_Encoders = 0x6176656E;             // 'aven' AudioClassDescription[] for an AudioFormatID

    // ---- CoreFoundation/CFURL.h
    public const nint kCFURLPOSIXPathStyle = 0;
}

[SupportedOSPlatform("macos")]
internal static unsafe class Native
{
    private const string CoreAudio = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    private const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    /// <summary>kCFAllocatorDefault is NULL ("NULL or kCFAllocatorDefault: the current default allocator", CFBase.h).</summary>
    public static readonly IntPtr kCFAllocatorDefault = IntPtr.Zero;

    // ------------------------------------------------------------------ CoreFoundation (CFBase.h, CFString.h, CFURL.h)

    [DllImport(CoreFoundation)] public static extern void CFRelease(IntPtr cf);

    /// <summary>CFStringRef CFStringCreateWithCharacters(CFAllocatorRef alloc, const UniChar *chars, CFIndex numChars)</summary>
    [DllImport(CoreFoundation)] public static extern IntPtr CFStringCreateWithCharacters(IntPtr alloc, char* chars, nint numChars);

    /// <summary>CFIndex CFStringGetLength(CFStringRef theString) — in UTF-16 units.</summary>
    [DllImport(CoreFoundation)] public static extern nint CFStringGetLength(IntPtr str);

    /// <summary>void CFStringGetCharacters(CFStringRef theString, CFRange range, UniChar *buffer)</summary>
    [DllImport(CoreFoundation)] public static extern void CFStringGetCharacters(IntPtr str, CFRange range, char* buffer);

    /// <summary>CFURLRef CFURLCreateWithFileSystemPath(CFAllocatorRef, CFStringRef filePath, CFURLPathStyle pathStyle, Boolean isDirectory)</summary>
    [DllImport(CoreFoundation)] public static extern IntPtr CFURLCreateWithFileSystemPath(IntPtr alloc, IntPtr filePath, nint pathStyle, byte isDirectory);

    // ------------------------------------------------------------------ CoreAudio (AudioHardware.h)

    /// <summary>OSStatus AudioObjectGetPropertyDataSize(AudioObjectID, const AudioObjectPropertyAddress*, UInt32 qualSize, const void* qual, UInt32* outDataSize)</summary>
    [DllImport(CoreAudio)]
    public static extern int AudioObjectGetPropertyDataSize(uint objectId, AudioObjectPropertyAddress* address, uint qualifierDataSize, void* qualifierData, uint* dataSize);

    /// <summary>OSStatus AudioObjectGetPropertyData(AudioObjectID, const AudioObjectPropertyAddress*, UInt32 qualSize, const void* qual, UInt32* ioDataSize, void* outData)</summary>
    [DllImport(CoreAudio)]
    public static extern int AudioObjectGetPropertyData(uint objectId, AudioObjectPropertyAddress* address, uint qualifierDataSize, void* qualifierData, uint* ioDataSize, void* data);

    /// <summary>
    /// OSStatus AudioObjectAddPropertyListener(AudioObjectID, const AudioObjectPropertyAddress*, AudioObjectPropertyListenerProc, void* clientData);
    /// the proc is OSStatus (*)(AudioObjectID, UInt32 inNumberAddresses, const AudioObjectPropertyAddress* inAddresses, void* inClientData).
    /// </summary>
    [DllImport(CoreAudio)]
    public static extern int AudioObjectAddPropertyListener(uint objectId, AudioObjectPropertyAddress* address, IntPtr listener, IntPtr clientData);

    [DllImport(CoreAudio)]
    public static extern int AudioObjectRemovePropertyListener(uint objectId, AudioObjectPropertyAddress* address, IntPtr listener, IntPtr clientData);

    [DllImport(CoreAudio)]
    public static extern int AudioObjectSetPropertyData(uint objectId, AudioObjectPropertyAddress* address, uint qualifierDataSize, void* qualifierData, uint dataSize, void* data);

    // ---- a tap on what the cards play (AudioHardwareTapping.h, macOS 14.2) and the private device it is read through (AudioHardware.h)

    /// <summary>OSStatus AudioHardwareCreateProcessTap(CATapDescription* inDescription, AudioObjectID* outTapID)</summary>
    [DllImport(CoreAudio)] public static extern int AudioHardwareCreateProcessTap(IntPtr description, uint* tap);
    [DllImport(CoreAudio)] public static extern int AudioHardwareDestroyProcessTap(uint tap);

    /// <summary>OSStatus AudioHardwareCreateAggregateDevice(CFDictionaryRef inDescription, AudioObjectID* outDeviceID)</summary>
    [DllImport(CoreAudio)] public static extern int AudioHardwareCreateAggregateDevice(IntPtr description, uint* device);
    [DllImport(CoreAudio)] public static extern int AudioHardwareDestroyAggregateDevice(uint device);

    /// <summary>
    /// OSStatus AudioDeviceCreateIOProcID(AudioObjectID, AudioDeviceIOProc, void* clientData, AudioDeviceIOProcID* out); the proc is
    /// OSStatus (*)(AudioObjectID, const AudioTimeStamp* now, const AudioBufferList* input, const AudioTimeStamp* inputTime,
    /// AudioBufferList* output, const AudioTimeStamp* outputTime, void* clientData).
    /// </summary>
    [DllImport(CoreAudio)] public static extern int AudioDeviceCreateIOProcID(uint device, IntPtr proc, IntPtr clientData, IntPtr* procId);
    [DllImport(CoreAudio)] public static extern int AudioDeviceDestroyIOProcID(uint device, IntPtr procId);
    [DllImport(CoreAudio)] public static extern int AudioDeviceStart(uint device, IntPtr procId);
    [DllImport(CoreAudio)] public static extern int AudioDeviceStop(uint device, IntPtr procId);

    /// <summary>CFDataRef CFDataCreate(CFAllocatorRef, const UInt8* bytes, CFIndex length)</summary>
    [DllImport(CoreFoundation)] public static extern IntPtr CFDataCreate(IntPtr alloc, byte* bytes, nint length);

    /// <summary>CFPropertyListRef CFPropertyListCreateWithData(CFAllocatorRef, CFDataRef, CFOptionFlags options, CFPropertyListFormat* (NULL), CFErrorRef* (NULL))</summary>
    [DllImport(CoreFoundation)] public static extern IntPtr CFPropertyListCreateWithData(IntPtr alloc, IntPtr data, nuint options, IntPtr format, IntPtr error);

    // ---- the Objective-C runtime (CATapDescription is a class): objc_msgSend with the arguments each message has

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] public static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] public static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] public static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(ObjC)] public static extern void objc_autoreleasePoolPop(IntPtr pool);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr obj, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr obj, IntPtr sel, IntPtr a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr obj, IntPtr sel, uint a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern IntPtr Send(IntPtr obj, IntPtr sel, IntPtr a, IntPtr b, nint c);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern byte SendBool(IntPtr obj, IntPtr sel, IntPtr a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] public static extern void SendSet(IntPtr obj, IntPtr sel, byte on);

    // ------------------------------------------------------------------ AudioToolbox: AudioQueue.h

    /// <summary>
    /// OSStatus AudioQueueNewOutput(const AudioStreamBasicDescription*, AudioQueueOutputCallback, void* userData, CFRunLoopRef (NULL: the queue's
    /// own thread), CFStringRef runLoopMode, UInt32 flags (0), AudioQueueRef* outAQ); the callback is void (*)(void* userData, AudioQueueRef, AudioQueueBufferRef).
    /// </summary>
    [DllImport(AudioToolbox)]
    public static extern int AudioQueueNewOutput(AudioStreamBasicDescription* format, IntPtr callback, IntPtr userData, IntPtr runLoop, IntPtr runLoopMode, uint flags, IntPtr* queue);

    /// <summary>
    /// OSStatus AudioQueueNewInput(same as above); the callback is void (*)(void* userData, AudioQueueRef, AudioQueueBufferRef,
    /// const AudioTimeStamp* startTime, UInt32 numPacketDescs, const AudioStreamPacketDescription* packetDescs).
    /// </summary>
    [DllImport(AudioToolbox)]
    public static extern int AudioQueueNewInput(AudioStreamBasicDescription* format, IntPtr callback, IntPtr userData, IntPtr runLoop, IntPtr runLoopMode, uint flags, IntPtr* queue);

    /// <summary>OSStatus AudioQueueAllocateBuffer(AudioQueueRef, UInt32 inBufferByteSize, AudioQueueBufferRef* outBuffer)</summary>
    [DllImport(AudioToolbox)] public static extern int AudioQueueAllocateBuffer(IntPtr queue, uint byteSize, IntPtr* buffer);

    /// <summary>OSStatus AudioQueueEnqueueBuffer(AudioQueueRef, AudioQueueBufferRef, UInt32 inNumPacketDescs, const AudioStreamPacketDescription*)</summary>
    [DllImport(AudioToolbox)] public static extern int AudioQueueEnqueueBuffer(IntPtr queue, IntPtr buffer, uint numPacketDescs, IntPtr packetDescs);

    /// <summary>OSStatus AudioQueueStart(AudioQueueRef, const AudioTimeStamp* inStartTime (NULL: as soon as possible))</summary>
    [DllImport(AudioToolbox)] public static extern int AudioQueueStart(IntPtr queue, IntPtr startTime);

    /// <summary>OSStatus AudioQueueStop(AudioQueueRef, Boolean inImmediate)</summary>
    [DllImport(AudioToolbox)] public static extern int AudioQueueStop(IntPtr queue, byte immediate);

    /// <summary>OSStatus AudioQueueDispose(AudioQueueRef, Boolean inImmediate) — also frees the queue's buffers.</summary>
    [DllImport(AudioToolbox)] public static extern int AudioQueueDispose(IntPtr queue, byte immediate);

    /// <summary>OSStatus AudioQueueGetProperty(AudioQueueRef, AudioQueuePropertyID, void* outData, UInt32* ioDataSize)</summary>
    [DllImport(AudioToolbox)] public static extern int AudioQueueGetProperty(IntPtr queue, uint propertyId, void* data, uint* ioDataSize);

    /// <summary>OSStatus AudioQueueSetProperty(AudioQueueRef, AudioQueuePropertyID, const void* inData, UInt32 inDataSize)</summary>
    [DllImport(AudioToolbox)] public static extern int AudioQueueSetProperty(IntPtr queue, uint propertyId, void* data, uint dataSize);

    /// <summary>
    /// OSStatus AudioQueueAddPropertyListener(AudioQueueRef, AudioQueuePropertyID, AudioQueuePropertyListenerProc, void* userData);
    /// the proc is void (*)(void* userData, AudioQueueRef, AudioQueuePropertyID).
    /// </summary>
    [DllImport(AudioToolbox)] public static extern int AudioQueueAddPropertyListener(IntPtr queue, uint propertyId, IntPtr proc, IntPtr userData);

    [DllImport(AudioToolbox)] public static extern int AudioQueueRemovePropertyListener(IntPtr queue, uint propertyId, IntPtr proc, IntPtr userData);

    // ------------------------------------------------------------------ AudioToolbox: ExtendedAudioFile.h

    /// <summary>OSStatus ExtAudioFileOpenURL(CFURLRef inURL, ExtAudioFileRef* outExtAudioFile)</summary>
    [DllImport(AudioToolbox)] public static extern int ExtAudioFileOpenURL(IntPtr url, IntPtr* file);

    /// <summary>
    /// OSStatus ExtAudioFileCreateWithURL(CFURLRef, AudioFileTypeID, const AudioStreamBasicDescription* inStreamDesc,
    /// const AudioChannelLayout* inChannelLayout (NULL), UInt32 inFlags, ExtAudioFileRef* outExtAudioFile)
    /// </summary>
    [DllImport(AudioToolbox)]
    public static extern int ExtAudioFileCreateWithURL(IntPtr url, uint fileType, AudioStreamBasicDescription* streamDesc, IntPtr channelLayout, uint flags, IntPtr* file);

    /// <summary>OSStatus ExtAudioFileDispose(ExtAudioFileRef) — closes the file (a file being written is finished here).</summary>
    [DllImport(AudioToolbox)] public static extern int ExtAudioFileDispose(IntPtr file);

    /// <summary>OSStatus ExtAudioFileRead(ExtAudioFileRef, UInt32* ioNumberFrames, AudioBufferList* ioData) — 0 frames back = end of file.</summary>
    [DllImport(AudioToolbox)] public static extern int ExtAudioFileRead(IntPtr file, uint* ioNumberFrames, AudioBufferList1* data);

    /// <summary>OSStatus ExtAudioFileWrite(ExtAudioFileRef, UInt32 inNumberFrames, const AudioBufferList* ioData) — synchronous.</summary>
    [DllImport(AudioToolbox)] public static extern int ExtAudioFileWrite(IntPtr file, uint frames, AudioBufferList1* data);

    /// <summary>OSStatus ExtAudioFileSeek(ExtAudioFileRef, SInt64 inFrameOffset) — in the file's sample frames.</summary>
    [DllImport(AudioToolbox)] public static extern int ExtAudioFileSeek(IntPtr file, long frameOffset);

    /// <summary>OSStatus ExtAudioFileGetProperty(ExtAudioFileRef, ExtAudioFilePropertyID, UInt32* ioPropertyDataSize, void* outPropertyData)</summary>
    [DllImport(AudioToolbox)] public static extern int ExtAudioFileGetProperty(IntPtr file, uint propertyId, uint* ioSize, void* data);

    /// <summary>OSStatus ExtAudioFileSetProperty(ExtAudioFileRef, ExtAudioFilePropertyID, UInt32 inPropertyDataSize, const void* inPropertyData)</summary>
    [DllImport(AudioToolbox)] public static extern int ExtAudioFileSetProperty(IntPtr file, uint propertyId, uint size, void* data);

    // ------------------------------------------------------------------ AudioToolbox: AudioFormat.h

    /// <summary>OSStatus AudioFormatGetPropertyInfo(AudioFormatPropertyID, UInt32 inSpecifierSize, const void* inSpecifier, UInt32* outPropertyDataSize)</summary>
    [DllImport(AudioToolbox)] public static extern int AudioFormatGetPropertyInfo(uint propertyId, uint specifierSize, void* specifier, uint* size);

    /// <summary>OSStatus AudioFormatGetProperty(AudioFormatPropertyID, UInt32 inSpecifierSize, const void* inSpecifier, UInt32* ioPropertyDataSize, void* outPropertyData)</summary>
    [DllImport(AudioToolbox)] public static extern int AudioFormatGetProperty(uint propertyId, uint specifierSize, void* specifier, uint* ioSize, void* data);

    // ------------------------------------------------------------------ helpers

    /// <summary>Throws <see cref="CoreAudioException"/> for any OSStatus other than noErr (0).</summary>
    public static void Check(int status, string call)
    {
        if (status != 0) throw new CoreAudioException(status, call);
    }

    /// <summary>A new CFString with the text (the caller releases it with <see cref="CFRelease"/>).</summary>
    public static IntPtr CFStringFrom(string text)
    {
        fixed (char* p = text)
        {
            IntPtr cf = CFStringCreateWithCharacters(kCFAllocatorDefault, p, text.Length);
            if (cf == IntPtr.Zero) throw new InvalidOperationException("CFStringCreateWithCharacters returned NULL");
            return cf;
        }
    }

    /// <summary>The text of a CFString (does not release it).</summary>
    public static string StringFrom(IntPtr cf)
    {
        if (cf == IntPtr.Zero) return "";
        nint len = CFStringGetLength(cf);
        if (len <= 0) return "";
        if (len > 1 << 20) len = 1 << 20;            // (a name or a UID; never this long)
        var chars = new char[(int)len];
        fixed (char* p = chars) CFStringGetCharacters(cf, new CFRange { location = 0, length = len }, p);
        return new string(chars);
    }

    /// <summary>A file URL for an absolute POSIX path (the caller releases it with <see cref="CFRelease"/>).</summary>
    public static IntPtr FileUrl(string fullPath)
    {
        IntPtr cfPath = CFStringFrom(fullPath);
        try
        {
            IntPtr url = CFURLCreateWithFileSystemPath(kCFAllocatorDefault, cfPath, K.kCFURLPOSIXPathStyle, 0);
            if (url == IntPtr.Zero) throw new IOException($"macOS could not make a file address of “{fullPath}”.");
            return url;
        }
        finally { CFRelease(cfPath); }
    }
}

/// <summary>Formats used on both sides of the AudioQueues and ExtAudioFiles.</summary>
internal static class AudioFormats
{
    /// <summary>32-bit float, interleaved, packed, native endian (kAudioFormatFlagsNativeFloatPacked).</summary>
    public static AudioStreamBasicDescription Float32(double rate, int channels) => new()
    {
        mSampleRate = rate,
        mFormatID = K.kAudioFormatLinearPCM,
        mFormatFlags = K.kAudioFormatFlagsNativeFloatPacked,
        mBytesPerPacket = (uint)(4 * channels),
        mFramesPerPacket = 1,
        mBytesPerFrame = (uint)(4 * channels),
        mChannelsPerFrame = (uint)channels,
        mBitsPerChannel = 32,
    };

    /// <summary>16-bit signed integer, interleaved, packed, little endian (what the Recorder hands to an encoder).</summary>
    public static AudioStreamBasicDescription Pcm16(double rate, int channels) => new()
    {
        mSampleRate = rate,
        mFormatID = K.kAudioFormatLinearPCM,
        mFormatFlags = K.kAudioFormatFlagIsSignedInteger | K.kAudioFormatFlagIsPacked,
        mBytesPerPacket = (uint)(2 * channels),
        mFramesPerPacket = 1,
        mBytesPerFrame = (uint)(2 * channels),
        mChannelsPerFrame = (uint)channels,
        mBitsPerChannel = 16,
    };

    /// <summary>"'lpcm'" for a four-char code, else the number.</summary>
    public static string FourCC(uint code)
    {
        Span<char> c = stackalloc char[4];
        for (int i = 0; i < 4; i++)
        {
            int b = (int)(code >> (24 - 8 * i)) & 0xFF;
            if (b < 0x20 || b > 0x7E) return code.ToString(System.Globalization.CultureInfo.InvariantCulture);
            c[i] = (char)b;
        }
        return "'" + new string(c) + "'";
    }
}

/// <summary>
/// The native callbacks get a number, not a GCHandle: the number is looked up here, so a callback that comes late (after the object
/// let its queue go) finds nothing and does nothing, instead of touching a freed handle.
/// </summary>
internal static class NativeCallbacks
{
    private static readonly ConcurrentDictionary<nint, object> Map = new();
    private static long _next;

    public static nint Add(object target)
    {
        nint id = (nint)Interlocked.Increment(ref _next);
        Map[id] = target;
        return id;
    }

    public static object? Get(IntPtr id) => Map.TryGetValue(id, out var o) ? o : null;

    public static void Remove(nint id) => Map.TryRemove(id, out _);
}

/// <summary>A macOS audio call failed. <see cref="Status"/> is its OSStatus (often a four-char code such as 'fmt?').</summary>
public sealed class CoreAudioException : IOException
{
    public CoreAudioException(int status, string call)
        : base($"{call} failed (macOS error {Describe(status)})")
    {
        Status = status;
        Call = call;
        HResult = status;
    }

    public int Status { get; }
    public string Call { get; }

    /// <summary>"'fmt?' (1718449215)" for a four-char code, else the number ("-66680").</summary>
    public static string Describe(int status)
    {
        string cc = AudioFormats.FourCC(unchecked((uint)status));
        string n = status.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return cc.StartsWith('\'') ? $"{cc} ({n})" : n;
    }
}
