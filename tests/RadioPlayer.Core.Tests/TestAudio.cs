using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using RadioPlayer.Core.Audio;

namespace RadioPlayer.Core.Tests;

/// <summary>Helpers for generating test audio and pulling audio out of the engine without a sound card.</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rp-tests-" + Guid.NewGuid().ToString("N")[..8]);
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
}

public static class TestAudio
{
    public static string Tone(TempDir dir, string name, double freq, double seconds, double amp = 0.5, int rate = 44100, int channels = 1)
        => Tone(dir.Path, name, freq, seconds, amp, rate, channels);

    public static string Tone(string folder, string name, double freq, double seconds, double amp = 0.5, int rate = 44100, int channels = 1)
    {
        var path = System.IO.Path.Combine(folder, name);
        var gen = new SignalGenerator(rate, channels) { Frequency = freq, Gain = amp, Type = SignalGeneratorType.Sin };
        WaveFileWriter.CreateWaveFile16(path, gen.Take(TimeSpan.FromSeconds(seconds)));
        return path;
    }

    /// <summary>Answer the first NextNeeded request with <paramref name="path"/>, then stay quiet (like a one-track playlist).</summary>
    public static void SupplyNextOnce(PlayerEngine e, string path)
    {
        bool supplied = false;
        e.NextNeeded += _ =>
        {
            if (supplied) return;
            supplied = true;
            e.SetNext(e.OpenVoice(path));
        };
    }

    public const int Chunk = 1024; // frames per read, like a real sound card buffer

    /// <summary>Pull one chunk of stereo audio; returns peak amplitude.</summary>
    public static float PullChunk(PlayerEngine e, out float[] data)
    {
        data = new float[Chunk * 2];
        int n = e.Output.Read(data, 0, data.Length);
        float peak = 0;
        for (int i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(data[i]));
        return peak;
    }

    /// <summary>Pull audio until the predicate is true or the limit is reached; returns frames pulled.</summary>
    public static long Pump(PlayerEngine e, Func<bool> until, double maxSeconds, Action<long, float>? perChunk = null)
    {
        long frames = 0;
        long limit = (long)(maxSeconds * PlayerEngine.SampleRate);
        while (frames < limit && !until())
        {
            float peak = PullChunk(e, out _);
            frames += Chunk;
            perChunk?.Invoke(frames, peak);
        }
        return frames;
    }
}

