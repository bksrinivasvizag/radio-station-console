using RadioPlayer.Core.Audio;

namespace RadioPlayer.Core.Recording;

/// <summary>
/// An MP3 file written as the recording goes on, by the player's own <see cref="Mp3Encoder"/>: on the Mac always (macOS has no MP3
/// encoder), on Windows for the bitrates its own encoder does not have. Everything written so far can be played after a power cut.
/// </summary>
public sealed class Mp3RecordingWriter : IRecordingEncoder
{
    private static readonly TimeSpan FlushEvery = TimeSpan.FromSeconds(5);

    private readonly Mp3Encoder _encoder;
    private readonly FileStream _fs;
    private DateTime _flushedAt = DateTime.UtcNow;
    private bool _finished;

    public Mp3RecordingWriter(string path, int sampleRate, int channels, int kbps)
    {
        _encoder = new Mp3Encoder(sampleRate, channels, kbps);              // (first: what it can't write must not leave an empty file)
        _fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);
    }

    public void Write(byte[] pcm16, int count)
    {
        if (_finished || count <= 0) return;
        _encoder.Write(pcm16.AsSpan(0, count));
        _fs.Write(_encoder.Take());
        if (DateTime.UtcNow - _flushedAt < FlushEvery) return;
        _flushedAt = DateTime.UtcNow;
        _fs.Flush(true);
    }

    public void Finish()
    {
        if (_finished) return;
        _finished = true;
        try
        {
            _encoder.Finish();
            _fs.Write(_encoder.Take());
            _fs.Flush(true);
        }
        finally { _fs.Dispose(); }           // (also when the disk is full: the file must not stay locked)
    }

    public void Dispose()
    {
        if (_finished) return;
        try { Finish(); }
        catch { _fs.Dispose(); }
    }
}
