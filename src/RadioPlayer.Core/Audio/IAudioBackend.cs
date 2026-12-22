using NAudio.Wave;

namespace RadioPlayer.Core.Audio;

/// <summary>A sound card as the user sees it. <see cref="Id"/> is whatever the backend needs to find the card again (empty = the system default).</summary>
public sealed record AudioDevice(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>The chosen sound card is not plugged in, or the system refused to open it.</summary>
public sealed class AudioDeviceUnavailableException : InvalidOperationException
{
    public const string DefaultMessage = "The sound card is not available. Plug it in or choose another one.";

    public AudioDeviceUnavailableException() : base(DefaultMessage) { }
    public AudioDeviceUnavailableException(string message) : base(message) { }
    public AudioDeviceUnavailableException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>A running connection from an audio source to one sound card. Disposing it stops the sound and releases the card.</summary>
public interface IAudioOutput : IDisposable
{
}

/// <summary>An output that notices when its sound card goes away. It is silent from then on, until it is disposed and opened again.</summary>
public interface ILosableOutput : IAudioOutput
{
    bool IsLost { get; }
    /// <summary>The card went away (never because the output was disposed). On a worker thread, at most once.</summary>
    event Action? Lost;
}

/// <summary>
/// A decoded audio file as a stream of float samples (any sample rate and channel count; <see cref="TrackVoice"/> converts to stereo
/// at the engine rate). Positions are in time so that every decoder, whatever it is built on, can be used the same way.
/// </summary>
public interface IAudioFileReader : ISampleProvider, IDisposable
{
    TimeSpan TotalTime { get; }

    /// <summary>The playback position. Setting it seeks; the next <see cref="ISampleProvider.Read"/> continues from there.</summary>
    TimeSpan CurrentTime { get; set; }
}

/// <summary>
/// Everything in the player that is specific to an operating system's audio: listing sound cards, opening one for output,
/// and decoding the file formats that the system can decode. Core itself never touches an OS audio API; each front end
/// registers the backend for its platform once at start-up (<see cref="AudioBackend.Current"/>).
/// </summary>
public interface IAudioBackend
{
    /// <summary>Short description for the About / diagnostics text, e.g. "Windows WASAPI".</summary>
    string Name { get; }

    /// <summary>What the first entry of the sound-card list is called, e.g. "Windows default output".</summary>
    string DefaultDeviceName { get; }

    /// <summary>The active sound cards that can play audio. Does not include the "default" entry.</summary>
    IReadOnlyList<AudioDevice> GetOutputDevices();

    /// <summary>
    /// Starts playing <paramref name="source"/> (stereo float, <see cref="PlayerEngine.SampleRate"/>) on the card with this id.
    /// A null or empty id means the system default card. When the card is not there: the default card if
    /// <paramref name="allowDefaultFallback"/>, otherwise <see cref="AudioDeviceUnavailableException"/> (the pre-listen card must never
    /// silently move to the on-air card). The output pulls samples on its own thread; when the source returns fewer samples than asked
    /// the rest is silence and the output stays open until it is disposed.
    /// </summary>
    IAudioOutput OpenOutput(ISampleProvider source, string? deviceId, bool allowDefaultFallback);

    /// <summary>Opens a file for decoding. Throws when the format is not supported or the file cannot be read.</summary>
    IAudioFileReader OpenFile(string path);
}
