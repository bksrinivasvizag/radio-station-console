using NAudio.Wave;

namespace RadioPlayer.Core.Audio;

/// <summary>
/// Adapts a NAudio <see cref="WaveStream"/> that also delivers float samples (AudioFileReader, VorbisWaveReader, ...)
/// to <see cref="IAudioFileReader"/>.
/// </summary>
public sealed class WaveStreamSampleSource : IAudioFileReader
{
    private readonly WaveStream _stream;
    private readonly ISampleProvider _samples;

    public WaveStreamSampleSource(WaveStream stream, ISampleProvider samples)
    {
        _stream = stream;
        _samples = samples;
    }

    /// <summary>For readers that are both a stream and a sample provider.</summary>
    public static WaveStreamSampleSource Of<T>(T reader) where T : WaveStream, ISampleProvider => new(reader, reader);

    public WaveFormat WaveFormat => _samples.WaveFormat;
    public TimeSpan TotalTime => _stream.TotalTime;

    public TimeSpan CurrentTime
    {
        get => _stream.CurrentTime;
        set => _stream.CurrentTime = value;
    }

    public int Read(float[] buffer, int offset, int count) => _samples.Read(buffer, offset, count);

    public void Dispose() => _stream.Dispose();
}
