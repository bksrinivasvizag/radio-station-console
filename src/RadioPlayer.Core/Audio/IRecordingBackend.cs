using RadioPlayer.Core.Recording;

namespace RadioPlayer.Core.Audio;

/// <summary>
/// A sound input that is open: it hands on what comes in as stereo float samples (left and right in turn), on its own thread.
/// The buffer belongs to the input: whoever listens must copy what it needs before returning.
/// </summary>
public interface IAudioCapture : IDisposable
{
    int SampleRate { get; }

    /// <summary>(buffer, offset, frames): <c>frames</c> stereo frames starting at <c>offset</c>.</summary>
    event Action<float[], int, int>? Samples;

    /// <summary>The input stopped by itself (unplugged, taken by another program, refused by the system). Null: no reason given.</summary>
    event Action<Exception?>? Stopped;

    void Start();
}

/// <summary>Writes a recording file as the sound comes in: 16-bit samples (left and right in turn, or one channel for mono).</summary>
public interface IRecordingEncoder : IDisposable
{
    void Write(byte[] pcm16, int count);

    /// <summary>The file is finished and closed.</summary>
    void Finish();
}

/// <summary>
/// The operating system's part of the Recorder: the sound inputs, and the encoders the system has (MP3, FLAC). WAV is written by
/// Core itself (<see cref="WavRecordingWriter"/>). Each front end registers its backend at start-up (<see cref="RecordingBackend.Current"/>).
/// </summary>
public interface IRecordingBackend
{
    /// <summary>What the first entry of the input list is called, e.g. "Windows default input".</summary>
    string DefaultInputName { get; }

    /// <summary>The name of the input the system uses now as its default (for "Windows default input (Microphone …)"), or null.</summary>
    string? DefaultInputDevice();

    /// <summary>The sound inputs that are plugged in and on (microphones, line inputs, USB mixers…). Not the default entry.</summary>
    IReadOnlyList<AudioDevice> GetInputDevices();

    /// <summary>Opens an input (null or empty: the default one). Throws <see cref="AudioDeviceUnavailableException"/> with a reason the user can act on.</summary>
    IAudioCapture OpenInput(string? deviceId);

    // ---- what a sound card plays (all of it, from every program), where the system can hand that over

    /// <summary>What the first entry of the list of sound cards is called, e.g. "Windows default sound card"; "" when this computer can't record what a card plays.</summary>
    string DefaultOutputName => "";

    /// <summary>The name of the sound card the default entry means now, or null (it means no single card, or there is none).</summary>
    string? DefaultOutputDevice() => null;

    /// <summary>The sound cards whose sound can be recorded. Not the default entry.</summary>
    IReadOnlyList<AudioDevice> GetOutputDevices() => Array.Empty<AudioDevice>();

    /// <summary>Opens what a sound card plays (null or empty: the default entry). Throws like <see cref="OpenInput"/>.</summary>
    IAudioCapture OpenOutput(string? deviceId) => throw new AudioDeviceUnavailableException("This computer can't record what a sound card plays");

    /// <summary>What the user must allow so that a sound card can be recorded, in words; "" when nothing.</summary>
    string OutputPermission => "";

    /// <summary>Lets the system ask its question about that now, while someone is at the computer (not first when a planned recording starts).</summary>
    void AskForOutput() { }

    /// <summary>Can this computer write that format ("mp3", "flac"; "wav" is always possible)?</summary>
    bool CanEncode(string format);

    /// <summary>Makes the file and an encoder for it. Throws when the format can't be written here.</summary>
    IRecordingEncoder CreateEncoder(string format, string path, int sampleRate, int channels, int kbps);
}

public static class RecordingBackend
{
    private static volatile IRecordingBackend _current = new ManagedRecordingBackend();

    public static IRecordingBackend Current
    {
        get => _current;
        set => _current = value ?? new ManagedRecordingBackend();
    }
}

/// <summary>No sound inputs, WAV only: the default until a front end registers its own (and what the tests use).</summary>
public sealed class ManagedRecordingBackend : IRecordingBackend
{
    public string DefaultInputName => "System default input";
    public string? DefaultInputDevice() => null;
    public IReadOnlyList<AudioDevice> GetInputDevices() => Array.Empty<AudioDevice>();

    public IAudioCapture OpenInput(string? deviceId)
        => throw new AudioDeviceUnavailableException("This build can't record from sound inputs on this operating system.");

    public bool CanEncode(string format) => format == "wav";

    public IRecordingEncoder CreateEncoder(string format, string path, int sampleRate, int channels, int kbps)
        => format == "wav"
            ? new WavRecordingWriter(path, sampleRate, channels)
            : throw new NotSupportedException($"{format.ToUpperInvariant()} files can't be written on this computer — choose WAV in Settings › Recording.");
}
