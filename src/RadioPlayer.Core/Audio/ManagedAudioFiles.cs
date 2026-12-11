using NAudio.Vorbis;
using NAudio.Wave;

namespace RadioPlayer.Core.Audio;

/// <summary>
/// The decoders that are plain .NET code and run the same on every operating system: WAV and AIFF (NAudio), MP3 (NLayer) and OGG Vorbis (NVorbis).
/// The platform backends use the operating system's own decoders for the rest (AAC / M4A, FLAC, WMA, ...) and come here for these formats
/// when the system cannot, and the unit tests use them as they are.
/// </summary>
public static class ManagedAudioFiles
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".wav", ".wave", ".aif", ".aiff", ".mp3", ".ogg" };

    public static bool CanOpen(string path) => Extensions.Contains(Path.GetExtension(path));

    /// <summary>Opens the file with a managed decoder chosen by its extension. Throws <see cref="NotSupportedException"/> for other formats.</summary>
    public static IAudioFileReader Open(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        switch (ext)
        {
            case ".wav":
            case ".wave":
                return FromStream(new WaveFileReader(path));

            case ".aif":
            case ".aiff":
                return FromStream(new AiffFileReader(path));

            case ".mp3":
                return FromStream(new Mp3FileReaderBase(path, format => new NLayer.NAudioSupport.Mp3FrameDecompressor(format)));

            case ".ogg":
                return WaveStreamSampleSource.Of(new VorbisWaveReader(path));

            default:
                throw new NotSupportedException(
                    $"This player cannot decode \"{ext}\" files on this system. Convert the file to MP3, WAV or FLAC.");
        }
    }

    private static IAudioFileReader FromStream(WaveStream stream)
    {
        try { return new WaveStreamSampleSource(stream, stream.ToSampleProvider()); }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
