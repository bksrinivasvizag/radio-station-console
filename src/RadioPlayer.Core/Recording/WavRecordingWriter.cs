using System.Buffers.Binary;
using System.Text;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.Core.Recording;

/// <summary>
/// A WAV file written as the recording goes on (16-bit). Its head is put right every few seconds, so a power cut or a crash loses
/// seconds, not the recording. Room is kept at the start (a "JUNK" part) so that a file over 4 GB — more than about six hours
/// in stereo — becomes an RF64 file when it is finished, as editors expect, instead of a broken WAV.
/// </summary>
public sealed class WavRecordingWriter : IRecordingEncoder
{
    // RIFF(0) size(4) WAVE(8) | JUNK(12) 28(16) room(20..47) | "fmt "(48) 16(52) format(56..71) | "data"(72) size(76) | sound(80…)
    private const int DataStart = 80;
    private static readonly TimeSpan HeadEvery = TimeSpan.FromSeconds(5);

    private readonly FileStream _fs;
    private readonly int _rate, _channels;
    private long _data;
    private DateTime _headAt = DateTime.UtcNow;
    private bool _finished;

    public WavRecordingWriter(string path, int sampleRate, int channels)
    {
        _rate = sampleRate;
        _channels = channels;
        _fs = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
        var h = new byte[DataStart];
        Ascii(h, 0, "RIFF"); Ascii(h, 8, "WAVE");
        Ascii(h, 12, "JUNK"); BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(16), 28);
        Ascii(h, 48, "fmt "); BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(52), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(56), 1);                         // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(58), (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(60), (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(64), (uint)(sampleRate * channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(68), (ushort)(channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(70), 16);
        Ascii(h, 72, "data");
        _fs.Write(h);
        WriteSizes(final: false);
        _fs.Flush(true);
    }

    public void Write(byte[] pcm16, int count)
    {
        if (_finished || count <= 0) return;
        _fs.Write(pcm16, 0, count);
        _data += count;
        if (DateTime.UtcNow - _headAt >= HeadEvery)
        {
            _headAt = DateTime.UtcNow;
            WriteSizes(final: false);
            _fs.Flush(true);
        }
    }

    public void Finish()
    {
        if (_finished) return;
        _finished = true;
        try
        {
            if ((_data & 1) == 1) { _fs.Position = DataStart + _data; _fs.WriteByte(0); }
            WriteSizes(final: true);
            _fs.Flush(true);
        }
        finally { _fs.Dispose(); }           // (also when the disk is full: the file must not stay locked)
    }

    public void Dispose()
    {
        if (!_finished)
        {
            try { Finish(); }
            catch { _fs.Dispose(); }
        }
    }

    private void WriteSizes(bool final)
    {
        long end = DataStart + _data + (_data & 1);
        long riff = end - 8;
        long keep = _fs.Position;
        var b = new byte[8];
        if (final && (riff > uint.MaxValue || _data > uint.MaxValue))
        {
            // RF64: the 32-bit sizes say "see ds64", and the JUNK room becomes the ds64 part with the real sizes
            _fs.Position = 0; _fs.Write(Encoding.ASCII.GetBytes("RF64"));
            BinaryPrimitives.WriteUInt32LittleEndian(b, uint.MaxValue); _fs.Write(b, 0, 4);
            _fs.Position = 12; _fs.Write(Encoding.ASCII.GetBytes("ds64"));
            var ds = new byte[32];
            BinaryPrimitives.WriteUInt32LittleEndian(ds, 28);
            BinaryPrimitives.WriteUInt64LittleEndian(ds.AsSpan(4), (ulong)riff);
            BinaryPrimitives.WriteUInt64LittleEndian(ds.AsSpan(12), (ulong)_data);
            BinaryPrimitives.WriteUInt64LittleEndian(ds.AsSpan(20), (ulong)(_data / (_channels * 2)));
            _fs.Position = 16; _fs.Write(ds, 0, 32);                                    // (size, riff, data, samples, table length 0)
            _fs.Position = 76; _fs.Write(b, 0, 4);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)Math.Min(riff, uint.MaxValue));
            _fs.Position = 4; _fs.Write(b, 0, 4);
            BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)Math.Min(_data, uint.MaxValue));
            _fs.Position = 76; _fs.Write(b, 0, 4);
        }
        _fs.Position = keep;
    }

    private static void Ascii(byte[] b, int at, string s) => Encoding.ASCII.GetBytes(s).CopyTo(b, at);
}
