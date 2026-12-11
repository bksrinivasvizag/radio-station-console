using NAudio.Wave;

namespace RadioPlayer.Core.Audio;

/// <summary>
/// The audio backend of this process. A front end sets it once at start-up. Until then the "managed" backend is used: it decodes
/// the formats that need no operating system help (WAV, AIFF, MP3, OGG) and has no sound cards, which is what the unit tests need.
/// </summary>
public static class AudioBackend
{
    private static volatile IAudioBackend _current = new ManagedAudioBackend();

    public static IAudioBackend Current
    {
        get => _current;
        set => _current = value ?? new ManagedAudioBackend();
    }

    /// <summary>
    /// Opens a song that is not a file — a YouTube live stream (https://…): set by the front end, which has the YouTube tools.
    /// Returns null for an address it does not take. Null = files only.
    /// </summary>
    public static Func<string, IAudioFileReader?>? StreamOpener { get; set; }

    /// <summary>True for a song that is an internet address, not a file.</summary>
    public static bool IsStream(string? path) => path != null && path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens a file with <see cref="Current"/>, or an internet address with <see cref="StreamOpener"/>.</summary>
    public static IAudioFileReader Open(string path)
    {
        if (IsStream(path))
            return StreamOpener?.Invoke(path) ?? throw new NotSupportedException("This internet address cannot be played.");
        return Current.OpenFile(path);
    }
}

/// <summary>Decoders only, no sound output. The default backend, and the fallback inside the real ones.</summary>
public sealed class ManagedAudioBackend : IAudioBackend
{
    public string Name => "Managed decoders only (no sound output)";
    public string DefaultDeviceName => "System default output";

    public IReadOnlyList<AudioDevice> GetOutputDevices() => Array.Empty<AudioDevice>();

    public IAudioOutput OpenOutput(ISampleProvider source, string? deviceId, bool allowDefaultFallback)
        => throw new AudioDeviceUnavailableException("This build has no sound output for this operating system.");

    public IAudioFileReader OpenFile(string path) => ManagedAudioFiles.Open(path);
}
