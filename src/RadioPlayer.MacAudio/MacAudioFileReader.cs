using System.Runtime.Versioning;
using NAudio.Wave;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.MacAudio;

/// <summary>
/// A file decoded by AudioToolbox's ExtAudioFile (ExtendedAudioFile.h): MP3, AAC / M4A, ALAC, FLAC, WAV, AIFF, CAF and whatever else
/// the installed macOS decodes. It is read as 32-bit float, interleaved, at the file's own sample rate and channel count
/// (kExtAudioFileProperty_ClientDataFormat) — mono stays mono, as with the Windows reader; <see cref="TrackVoice"/> makes stereo at the
/// engine rate. Positions are counted here in frames; seeking is ExtAudioFileSeek (frame-exact, priming and padding handled by the system).
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe class MacAudioFileReader : IAudioFileReader
{
    private readonly object _lock = new();
    private IntPtr _file;
    private readonly int _rate, _channels;
    private readonly double _fileRate;
    private readonly long _length;          // in frames at _rate
    private long _pos;                      // in frames at _rate
    private bool _atEnd;

    public WaveFormat WaveFormat { get; }

    /// <summary>What the file holds, for the self-test ("'aac ' 44100 Hz, 2 channels").</summary>
    public string FileFormat { get; }

    /// <summary>The last error ExtAudioFileRead gave (the file then ends there), or 0.</summary>
    public int LastReadError { get; private set; }

    private MacAudioFileReader(IntPtr file, int rate, int channels, double fileRate, long length, string fileFormat)
    {
        _file = file;
        _rate = rate;
        _channels = channels;
        _fileRate = fileRate;
        _length = length;
        FileFormat = fileFormat;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, channels);
    }

    /// <summary>Opens the file. Throws <see cref="CoreAudioException"/> (or <see cref="InvalidDataException"/>) when macOS can't decode it.</summary>
    public static MacAudioFileReader Open(string path)
    {
        string full = Path.GetFullPath(path);
        IntPtr url = Native.FileUrl(full);
        IntPtr file = IntPtr.Zero;
        try { Native.Check(Native.ExtAudioFileOpenURL(url, &file), "ExtAudioFileOpenURL"); }
        finally { Native.CFRelease(url); }

        try
        {
            AudioStreamBasicDescription ff = default;
            uint size = (uint)sizeof(AudioStreamBasicDescription);
            Native.Check(Native.ExtAudioFileGetProperty(file, K.kExtAudioFileProperty_FileDataFormat, &size, &ff),
                "ExtAudioFileGetProperty(kExtAudioFileProperty_FileDataFormat)");
            int channels = (int)ff.mChannelsPerFrame;
            if (channels <= 0 || channels > 64 || !(ff.mSampleRate >= 1000 && ff.mSampleRate <= 1_000_000))
                throw new InvalidDataException($"macOS found no playable sound in this file ({AudioFormats.FourCC(ff.mFormatID)}, {ff.mSampleRate} Hz, {channels} channels).");

            // whole hertz, as NAudio's WaveFormat wants them (a rate like 44099.9 is converted by ExtAudioFile itself)
            int rate = (int)Math.Round(ff.mSampleRate);
            var client = AudioFormats.Float32(rate, channels);
            Native.Check(Native.ExtAudioFileSetProperty(file, K.kExtAudioFileProperty_ClientDataFormat, (uint)sizeof(AudioStreamBasicDescription), &client),
                "ExtAudioFileSetProperty(kExtAudioFileProperty_ClientDataFormat)");

            long frames = 0;
            size = sizeof(long);
            Native.Check(Native.ExtAudioFileGetProperty(file, K.kExtAudioFileProperty_FileLengthFrames, &size, &frames),
                "ExtAudioFileGetProperty(kExtAudioFileProperty_FileLengthFrames)");
            if (frames <= 0) throw new InvalidDataException("macOS could not tell how long this file is.");
            long length = rate == ff.mSampleRate ? frames : (long)Math.Round(frames * (rate / ff.mSampleRate));

            string desc = $"{AudioFormats.FourCC(ff.mFormatID)} {ff.mSampleRate:0.###} Hz, {channels} channel{(channels == 1 ? "" : "s")}";
            return new MacAudioFileReader(file, rate, channels, ff.mSampleRate, length, desc);
        }
        catch
        {
            Native.ExtAudioFileDispose(file);
            throw;
        }
    }

    public TimeSpan TotalTime => TimeSpan.FromSeconds((double)_length / _rate);

    public TimeSpan CurrentTime
    {
        get { lock (_lock) return TimeSpan.FromSeconds((double)_pos / _rate); }
        set
        {
            lock (_lock)
            {
                if (_file == IntPtr.Zero) throw new ObjectDisposedException(nameof(MacAudioFileReader));
                double sec = Math.Max(0, value.TotalSeconds);
                long frame = (long)Math.Round(sec * _rate);
                if (frame >= _length)
                {
                    // the end: nothing left to read (a codec may refuse a seek to the very last frame)
                    _pos = _length;
                    _atEnd = true;
                    return;
                }
                long fileFrame = _rate == _fileRate ? frame : (long)Math.Round(frame * (_fileRate / _rate));
                Native.Check(Native.ExtAudioFileSeek(_file, fileFrame), "ExtAudioFileSeek");
                _pos = frame;
                _atEnd = false;
                LastReadError = 0;
            }
        }
    }

    /// <summary>
    /// Fills <paramref name="count"/> samples (whole frames) unless the file ends: fewer means the end, as NAudio's mixers expect.
    /// A decoding error mid-file ends the file there (the track ends and the next one plays) instead of throwing on the sound card's thread.
    /// </summary>
    public int Read(float[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (offset < 0 || count < 0 || count > buffer.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
        lock (_lock)
        {
            if (_file == IntPtr.Zero || _atEnd) return 0;
            int ch = _channels;
            int frames = count / ch;
            if (frames <= 0) return 0;

            int done = 0;
            fixed (float* start = &buffer[offset])
            {
                while (done < frames)
                {
                    uint n = (uint)(frames - done);
                    var list = new AudioBufferList1
                    {
                        mNumberBuffers = 1,
                        mBuffers = new AudioBuffer
                        {
                            mNumberChannels = (uint)ch,
                            mDataByteSize = n * (uint)ch * sizeof(float),
                            mData = (IntPtr)(start + (long)done * ch),
                        },
                    };
                    int st = Native.ExtAudioFileRead(_file, &n, &list);
                    if (st != 0)
                    {
                        if (st != K.kAudioFileEndOfFileError) LastReadError = st;
                        _atEnd = true;
                        break;
                    }
                    if (n == 0)
                    {
                        _atEnd = true;
                        break;
                    }
                    done += (int)Math.Min(n, (uint)(frames - done));
                }
            }
            _pos += done;
            return done * ch;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_file == IntPtr.Zero) return;
            Native.ExtAudioFileDispose(_file);
            _file = IntPtr.Zero;
        }
        GC.SuppressFinalize(this);
    }

    ~MacAudioFileReader()
    {
        if (_file != IntPtr.Zero) Native.ExtAudioFileDispose(_file);
    }
}
