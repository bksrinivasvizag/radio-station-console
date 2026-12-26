namespace RadioPlayer.Core.Audio;

/// <summary>
/// The shape of a song for the On-air card: the loudest sample in each of <c>bars</c> equal slices, 0..1.
/// Decodes the whole file, so call it off the UI thread; it gives up (null) when the file cannot be decoded or it is cancelled.
/// </summary>
public static class WavePeaks
{
    public static float[]? Read(string path, int bars, CancellationToken ct = default)
    {
        if (bars <= 0 || string.IsNullOrEmpty(path) || AudioBackend.IsStream(path)) return null;      // (a live stream has no shape)
        try
        {
            using var reader = AudioBackend.Current.OpenFile(path);
            var fmt = reader.WaveFormat;
            int ch = Math.Max(1, fmt.Channels);
            double frames = reader.TotalTime.TotalSeconds * fmt.SampleRate;
            if (frames < bars) return null;
            double perBar = frames / bars;

            var peaks = new float[bars];
            var buf = new float[fmt.SampleRate / 10 * ch];     // a tenth of a second at a time
            long frame = 0;
            int n;
            while ((n = reader.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                for (int i = 0; i + ch <= n; i += ch, frame++)
                {
                    int bar = (int)(frame / perBar);
                    if (bar >= bars) bar = bars - 1;
                    for (int c = 0; c < ch; c++)
                    {
                        float v = Math.Abs(buf[i + c]);
                        if (v > peaks[bar]) peaks[bar] = v;
                    }
                }
            }

            float max = peaks.Max();
            if (max <= 0.0001f) return peaks;
            // relative to the loudest moment, slightly lifted so quiet parts still show
            for (int i = 0; i < bars; i++) peaks[i] = (float)Math.Sqrt(peaks[i] / max);
            return peaks;
        }
        catch (OperationCanceledException) { return null; }
        catch { return null; }
    }

    /// <summary>The first <paramref name="part"/> (0..1) of the shape: what is drawn when a song stops before the end of its file.</summary>
    public static float[]? Part(float[]? peaks, double part)
        => peaks == null || peaks.Length == 0 || !(part < 0.998) ? peaks : peaks[..Math.Clamp((int)Math.Round(peaks.Length * part), 1, peaks.Length)];
}
