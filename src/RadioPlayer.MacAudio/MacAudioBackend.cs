using System.Runtime.Versioning;
using NAudio.Wave;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.MacAudio;

/// <summary>
/// The macOS sound backend, straight on the system frameworks: CoreAudio for the list of sound cards (found again by their UID),
/// an AudioToolbox AudioQueue per output, and AudioToolbox's ExtAudioFile for decoding (MP3, AAC / M4A, ALAC, FLAC, WAV, AIFF, CAF);
/// OGG and whatever ExtAudioFile refuses go to the managed decoders of Core. The Mac front end registers it at start-up:
/// <c>AudioBackend.Current = new MacAudioBackend();</c>. On another operating system it lists no cards, plays nothing and
/// decodes with the managed decoders only (it never loads a macOS library there).
/// </summary>
public sealed class MacAudioBackend : IAudioBackend
{
    public string Name => "macOS CoreAudio";
    public string DefaultDeviceName => "Mac default output";

    /// <summary>
    /// A card that was playing went away (unplugged, switched off): its id (UID; "" for the default output). Raised on a thread-pool
    /// thread. The output is stopped by then and stays silent until it is disposed and opened again — as on Windows, where the output
    /// simply stops. (<see cref="IAudioOutput"/> has no event of its own, so this is the only way to hear of it.)
    /// </summary>
    public event Action<string>? OutputDeviceLost;

    public IReadOnlyList<AudioDevice> GetOutputDevices()
    {
        if (!OperatingSystem.IsMacOS()) return Array.Empty<AudioDevice>();
        try { return CoreAudioDevices.List(output: true); }
        catch { return Array.Empty<AudioDevice>(); }      // (the audio server is not answering: no cards)
    }

    /// <summary>The name of the card macOS plays on now (for "Mac default output (MacBook Pro Speakers)"), or null.</summary>
    public string? DefaultOutputDevice()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            uint d = CoreAudioDevices.DefaultOutput();
            return d == K.kAudioObjectUnknown ? null : CoreAudioDevices.Name(d);
        }
        catch { return null; }
    }

    public IAudioOutput OpenOutput(ISampleProvider source, string? deviceId, bool allowDefaultFallback)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!OperatingSystem.IsMacOS()) throw new AudioDeviceUnavailableException("This sound output only works on macOS.");

        // The card with this id; when it is not there: the default card if allowed, otherwise an error, so that a card the user
        // picked on purpose (the pre-listen card) never silently becomes another one.
        string? uid = null;
        if (!string.IsNullOrEmpty(deviceId))
        {
            if (CoreAudioDevices.FindUsable(deviceId, K.kAudioObjectPropertyScopeOutput) != K.kAudioObjectUnknown) uid = deviceId;
            else if (!allowDefaultFallback) throw new AudioDeviceUnavailableException();
        }
        if (uid == null && CoreAudioDevices.DefaultOutput() == K.kAudioObjectUnknown) throw new AudioDeviceUnavailableException();

        try
        {
            return MacAudioOutput.Open(source, uid, OnOutputLost);
        }
        catch (Exception) when (uid != null && allowDefaultFallback)
        {
            // like the Windows WaveOut fallback: a card that refuses plays on the default card instead — never for the pre-listen card
            try { return MacAudioOutput.Open(source, null, OnOutputLost); }
            catch (Exception ex) { throw Unavailable(ex); }
        }
        catch (Exception ex)
        {
            throw Unavailable(ex);
        }
    }

    [SupportedOSPlatform("macos")]
    private void OnOutputLost(MacAudioOutput output) => OutputDeviceLost?.Invoke(output.DeviceId ?? "");

    /// <summary>Why macOS refused a card, as an <see cref="AudioDeviceUnavailableException"/> the user can act on.</summary>
    private static AudioDeviceUnavailableException Unavailable(Exception ex)
    {
        if (ex is AudioDeviceUnavailableException a) return a;
        int status = ex is CoreAudioException c ? c.Status : 0;
        return status switch
        {
            K.kAudioQueueErr_InvalidDevice or K.kAudioHardwareBadDeviceError or K.kAudioHardwareBadObjectError
                => new AudioDeviceUnavailableException(AudioDeviceUnavailableException.DefaultMessage, ex),
            K.kAudioDevicePermissionsError
                => new AudioDeviceUnavailableException("The sound card is in use by another program that keeps it to itself.", ex),
            _ => new AudioDeviceUnavailableException($"macOS could not start the sound card ({ex.Message.Trim()}).", ex),
        };
    }

    /// <summary>
    /// ExtAudioFile first (OGG: the managed decoder first, as on Windows); when macOS can't decode it, the managed decoders of Core
    /// (WAV, AIFF, MP3, OGG) are tried before giving up.
    /// </summary>
    public IAudioFileReader OpenFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!OperatingSystem.IsMacOS()) return ManagedAudioFiles.Open(path);
        return OpenOnMac(path);
    }

    [SupportedOSPlatform("macos")]
    private static IAudioFileReader OpenOnMac(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"Could not find file '{path}'.", path);

        string ext = Path.GetExtension(path);
        if (ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase))
        {
            try { return ManagedAudioFiles.Open(path); }
            catch
            {
                try { return MacAudioFileReader.Open(path); }    // (Opus in an .ogg, which newer macOS versions may decode)
                catch { /* not that either: the managed decoder's error counts */ }
                throw;
            }
        }

        try
        {
            return MacAudioFileReader.Open(path);
        }
        catch (Exception system)
        {
            if (ManagedAudioFiles.CanOpen(path))
            {
                try { return ManagedAudioFiles.Open(path); }
                catch (Exception managed) { throw new IOException($"This file cannot be decoded: {system.Message} / {managed.Message}", system); }
            }
            if (system is CoreAudioException { Status: K.kAudioFileUnsupportedFileTypeError or K.kAudioFileUnsupportedDataFormatError })
                throw new NotSupportedException(
                    $"This player cannot decode \"{ext.ToLowerInvariant()}\" files on this system. Convert the file to MP3, WAV or FLAC.", system);
            throw;
        }
    }
}
