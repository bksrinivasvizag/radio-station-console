using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Recording;
using Xunit;

namespace RadioPlayer.Core.Tests;

/// <summary>The player's own MP3 encoder (the Mac has none): what it writes is read again by a decoder that knows nothing of it.</summary>
[Collection("recording backend")]
public class Mp3RecordingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mp3-" + Guid.NewGuid().ToString("N"));
    public Mp3RecordingTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* left for the system */ } }

    /// <summary>Two tones that glide, a little louder on the left, with a soft hiss.</summary>
    private static byte[] Sound(int rate, int channels, double seconds)
    {
        var rnd = new Random(3);
        var b = new byte[(int)(rate * seconds) * channels * 2];
        for (int i = 0, at = 0; i < (int)(rate * seconds); i++)
            for (int c = 0; c < channels; c++, at += 2)
            {
                double t = i / (double)rate;
                double v = (c == 0 ? 0.4 : 0.3) * Math.Sin(2 * Math.PI * (200 * t + 300 * t * t)) + 0.2 * Math.Sin(2 * Math.PI * (2500 * t - 100 * t * t)) + 0.0005 * (rnd.NextDouble() - 0.5);
                short s = (short)Math.Round(v * 32767);
                b[at] = (byte)s; b[at + 1] = (byte)(s >> 8);
            }
        return b;
    }

    private static byte[] Encode(byte[] pcm, int rate, int channels, int kbps, Func<int, int>? piece = null)
    {
        var e = new Mp3Encoder(rate, channels, kbps);
        var all = new List<byte>();
        for (int at = 0; at < pcm.Length;)
        {
            int n = Math.Min(pcm.Length - at, (piece?.Invoke(at) ?? 4800) * channels * 2);
            e.Write(pcm.AsSpan(at, n));
            all.AddRange(e.Take());
            at += n;
        }
        e.Finish();
        all.AddRange(e.Take());
        return all.ToArray();
    }

    /// <summary>Goes from frame to frame; every one must say what was asked for and end where the next begins.</summary>
    private static int Frames(byte[] mp3, int rate, int channels, int kbps)
    {
        int[] bitrates = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 }, rates = { 44100, 48000, 32000 };
        int at = 0, n = 0, room = 0;
        while (at < mp3.Length)
        {
            Assert.True(at + 4 <= mp3.Length && mp3[at] == 0xFF && mp3[at + 1] == 0xFB, $"no frame at {at}");
            Assert.Equal(kbps, bitrates[mp3[at + 2] >> 4]);
            Assert.Equal(rate, rates[mp3[at + 2] >> 2 & 3]);
            Assert.Equal(channels == 1, mp3[at + 3] >> 6 == 3);
            int begin = mp3[at + 4] << 1 | mp3[at + 5] >> 7;
            Assert.True(begin <= room, $"frame {n} begins {begin} bytes back, only {room} are there");
            int size = 144000 * kbps / rate + (mp3[at + 2] >> 1 & 1);
            room = Math.Min(511, room + size - 4 - (channels == 1 ? 17 : 32));
            at += size;
            n++;
        }
        Assert.Equal(mp3.Length, at);
        return n;
    }

    private static float[] Decode(byte[] mp3)
    {
        using var m = new NLayer.MpegFile(new MemoryStream(mp3));
        var all = new List<float>();
        var b = new float[4608];
        int n;
        while ((n = m.ReadSamples(b, 0, b.Length)) > 0) all.AddRange(b.Take(n));
        return all.ToArray();
    }

    /// <summary>How far the difference is under the sound, in dB (the decoder's delay of 1057 samples is known).</summary>
    private static double Clean(byte[] pcm, float[] back, int channels, int delay = 1057)
    {
        double sound = 0, noise = 0;
        int n = pcm.Length / 2;
        Assert.True(back.Length - delay * channels >= n, "the end is missing");
        for (int i = 0; i < n; i++)
        {
            double x = (short)(pcm[i * 2] | pcm[i * 2 + 1] << 8) / 32768.0, d = x - back[i + delay * channels];
            sound += x * x; noise += d * d;
        }
        return 10 * Math.Log10(sound / Math.Max(noise, 1e-12));
    }

    [Theory]
    [InlineData(32000)]
    [InlineData(44100)]
    [InlineData(48000)]
    public void Every_bitrate_can_be_read_again(int rate)
    {
        foreach (int channels in new[] { 1, 2 })
        {
            var pcm = Sound(rate, channels, 1.5);
            double last = 0;
            foreach (int kbps in RecordingOptions.KbpsChoices)
            {
                var mp3 = Encode(pcm, rate, channels, kbps);
                int frames = Frames(mp3, rate, channels, kbps);
                Assert.InRange(frames * 1152, rate * 1.5, rate * 1.5 + 3 * 1152);
                double clean = Clean(pcm, Decode(mp3), channels);
                Assert.True(clean > (kbps >= 128 ? 30 : 15), $"{rate} Hz, {channels} ch, {kbps} kbps: {clean:0.0} dB");
                Assert.True(clean > last - 1.5, $"{kbps} kbps is worse than the bitrate below it ({clean:0.0} after {last:0.0} dB)");
                last = clean;
            }
        }
    }

    [Fact]
    public void The_pieces_it_gets_make_no_difference()
    {
        var pcm = Sound(44100, 2, 2);
        var rnd = new Random(9);
        Assert.Equal(Encode(pcm, 44100, 2, 128), Encode(pcm, 44100, 2, 128, _ => rnd.Next(1, 3000)));
    }

    [Fact]
    public void Silence_full_noise_and_sudden_sounds_make_whole_files()
    {
        var rnd = new Random(1);
        foreach (int kbps in new[] { 64, 128, 320 })
            foreach (int rate in new[] { 32000, 48000 })
            {
                var pcm = new byte[rate * 4 * 2];                                 // half a second of nothing, of noise at full scale, of nothing, of clicks
                for (int i = rate / 2; i < rate; i++) for (int c = 0; c < 2; c++) Put(i, c, rnd.Next(2) == 0 ? short.MinValue : short.MaxValue);
                for (int i = rate * 3 / 2; i < rate * 2; i++) if (i % (rate / 10) < 40) for (int c = 0; c < 2; c++) Put(i, c, (short)rnd.Next(-30000, 30000));
                var mp3 = Encode(pcm, rate, 2, kbps);
                Frames(mp3, rate, 2, kbps);
                var back = Decode(mp3);
                Assert.All(back.Take(rate / 2).ToArray(), x => Assert.True(Math.Abs(x) < 0.001));
                void Put(int i, int c, short v) { pcm[i * 4 + c * 2] = (byte)v; pcm[i * 4 + c * 2 + 1] = (byte)(v >> 8); }
            }
    }

    [Fact]
    public void One_side_stays_on_its_side()
    {
        var pcm = Sound(48000, 2, 1.5);
        for (int i = 2; i < pcm.Length; i += 4) pcm[i] = pcm[i + 1] = 0;              // nothing on the right
        var back = Decode(Encode(pcm, 48000, 2, 192));
        double right = 0;
        for (int i = 1; i < back.Length; i += 2) right = Math.Max(right, Math.Abs(back[i]));
        Assert.True(right < 0.003, $"{right} on the silent side");
    }

    [Fact]
    public void What_is_written_so_far_can_be_played_and_a_wrong_wish_leaves_no_file()
    {
        string file = Path.Combine(_dir, "a.mp3");
        var pcm = Sound(48000, 2, 3);
        using (var w = new Mp3RecordingWriter(file, 48000, 2, 192))
        {
            w.Write(pcm, pcm.Length);
            w.Finish();
            w.Finish();                                                             // (twice does no harm)
        }
        Assert.True(Clean(pcm, Decode(File.ReadAllBytes(file)), 2) > 35);
        using (var tag = TagLib.File.Create(file))
        {
            Assert.InRange(tag.Properties.Duration.TotalSeconds, 3, 3.1);
            Assert.Equal(192, tag.Properties.AudioBitrate);
        }
        Assert.ThrowsAny<IOException>(() => new Mp3RecordingWriter(file, 48000, 2, 192));             // (never over another file)
        Assert.Throws<NotSupportedException>(() => new Mp3RecordingWriter(Path.Combine(_dir, "b.mp3"), 22050, 2, 192));
        Assert.Throws<NotSupportedException>(() => new Mp3RecordingWriter(Path.Combine(_dir, "b.mp3"), 48000, 2, 100));
        Assert.False(File.Exists(Path.Combine(_dir, "b.mp3")));
    }

    // ---- a whole recording

    private sealed class Input : IRecordingBackend, IAudioCapture
    {
        public int Rate = 96000;
        public string DefaultInputName => "Default input";
        public string? DefaultInputDevice() => "Line";
        public IReadOnlyList<AudioDevice> GetInputDevices() => new[] { new AudioDevice("line", "Line") };
        public IAudioCapture OpenInput(string? id) => this;
        public bool CanEncode(string format) => format is "wav" or "mp3";
        public IRecordingEncoder CreateEncoder(string format, string path, int rate, int channels, int kbps) => new Mp3RecordingWriter(path, rate, channels, kbps);
        public int SampleRate => Rate;
        public event Action<float[], int, int>? Samples;
        public event Action<Exception?>? Stopped { add { } remove { } }
        public void Start() { }
        public void Dispose() { }
        public void Push(double seconds)
        {
            var b = new float[Rate / 10 * 2];
            for (int k = 0; k < seconds * 10; k++)
            {
                for (int i = 0; i < b.Length; i++) b[i] = 0.3f * MathF.Sin(2 * MathF.PI * 1000 * (i / 2) / Rate);
                Samples?.Invoke(b, 0, b.Length / 2);
            }
        }
    }

    [Fact]
    public async Task A_recording_in_mp3_has_its_length_its_bitrate_and_its_markers()
    {
        var before = RecordingBackend.Current;
        var input = new Input();
        RecordingBackend.Current = input;
        try
        {
            using var r = new Recorder(() => null);
            var o = new RecordingOptions { Source = "line", Format = "mp3", Kbps = 128, Folder = _dir };
            r.Listen("line");
            Assert.Null(r.Start("Talk", o));
            input.Push(2);
            Assert.True(r.Mark("Second part").Ok);
            input.Push(2);
            var result = await r.StopAsync();
            Assert.True(result.Ok, result.Error);
            Assert.EndsWith("Talk.mp3", result.File);
            Assert.Equal(1, result.Markers);
            using var tag = TagLib.File.Create(result.File);
            Assert.Equal(128, tag.Properties.AudioBitrate);
            Assert.Equal(48000, tag.Properties.AudioSampleRate);                  // (96 kHz can't be MP3)
            Assert.InRange(tag.Properties.Duration.TotalSeconds, 3.9, 4.2);
            Assert.Contains("Second part", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(result.File)));
        }
        finally { RecordingBackend.Current = before; }
    }
}
