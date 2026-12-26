namespace RadioPlayer.Core.Audio;

/// <summary>
/// Where the sound of a file begins and ends, in seconds from its start; 0: there is nothing (worth it) to skip at that end.
/// </summary>
/// <param name="First">The first sound.</param>
/// <param name="Last">Where the last sound has ended.</param>
public readonly record struct SoundSpan(double First, double Last)
{
    /// <summary>A song starts this little before its first sound, and ends this long after its last one.</summary>
    public const double Before = 0.12, After = 0.3;
    /// <summary>Less silence than this is left alone.</summary>
    public const double MinFirst = 0.4, MinLast = 0.8;

    /// <summary>Where it starts to play (0: at its beginning).</summary>
    public double From => First > 0 ? Math.Max(0, First - Before) : 0;
    /// <summary>Where it stops (0: at the end of the file).</summary>
    public double To => Last > 0 ? Last + After : 0;
}

/// <summary>
/// Measures the silence at the start and the end of a file (Settings › Playback › "Skip silence…"), as BK Audio Player does: everything
/// quieter than -50 dB for at least 0.3 seconds is silence, and only the first and the last 40 seconds are listened to, so a long
/// recording on a network drive is measured as quickly as a short song. It decodes the file, so call it off the UI thread.
/// </summary>
public static class SilenceFinder
{
    /// <summary>Seconds looked at, at each end.</summary>
    public const double Look = 40;
    private const float Noise = 0.00316f;       // -50 dB
    private const double Least = 0.3;           // …when it lasts this long
    /// <summary>A file whose length is told wrong is heard whole to find its end, but not one longer than this.</summary>
    private const double WholeUpTo = 1800;

    /// <summary>Null: it could not be measured (try again another time).</summary>
    public static SoundSpan? Measure(string path, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(path) || AudioBackend.IsStream(path)) return null;
        try
        {
            using var file = AudioBackend.Open(path);
            double total = file.TotalTime.TotalSeconds;
            if (total <= 0) return null;
            if (total <= 2 * Look)
            {
                var all = Listen(file, double.MaxValue, ct);
                return Span(FirstSound(all.Quiet), all.Length - AfterLast(all.Quiet, all.Length), all.Length);
            }

            var head = Listen(file, Look, ct);
            file.CurrentTime = TimeSpan.FromSeconds(total - Look);
            var tail = Listen(file, double.MaxValue, ct);
            double after = AfterLast(tail.Quiet, tail.Length), end = total;
            if (Math.Abs(tail.Length - Look) > 0.5 && after >= SoundSpan.MinLast)
            {
                // (the file is really longer or shorter than it says: where its sound ends is counted from its start, as the player counts)
                if (total > WholeUpTo) after = 0;
                else
                {
                    using var again = AudioBackend.Open(path);
                    var whole = Listen(again, double.MaxValue, ct);
                    end = whole.Length;
                    after = AfterLast(whole.Quiet, whole.Length);
                }
            }
            return Span(FirstSound(head.Quiet), end - after, end);
        }
        catch { return null; }
    }

    private static SoundSpan Span(double first, double last, double length)
    {
        double after = length - last;
        if (first + after > length - 5) return default;           // (hardly any sound at all: it plays as it is)
        return new SoundSpan(first >= SoundSpan.MinFirst ? Math.Round(first, 2) : 0,
                             after >= SoundSpan.MinLast && length >= 8 ? Math.Round(last, 2) : 0);
    }

    /// <summary>Seconds of silence before the first sound (0: none, or nothing but silence in the part looked at).</summary>
    private static double FirstSound(List<(double From, double? To)> quiet)
        => quiet.Count > 0 && quiet[0] is { From: <= 0.08, To: { } to } && to < Look - 0.5 ? to : 0;

    /// <summary>Seconds of silence after the last sound, in a part that was <paramref name="length"/> seconds long.</summary>
    private static double AfterLast(List<(double From, double? To)> quiet, double length)
    {
        if (quiet.Count == 0) return 0;
        var (from, to) = quiet[^1];
        if (to is { } t && t < length - 0.35) return 0;           // (sound after the last silence; a click at the very end is let go)
        return from <= 0.08 ? 0 : Math.Max(0, length - from);     // (nothing but silence: left alone)
    }

    /// <summary>The silences in the next <paramref name="seconds"/> of the file (To null: silent to the end of what was heard), and how much it read.</summary>
    private static (List<(double From, double? To)> Quiet, double Length) Listen(IAudioFileReader file, double seconds, CancellationToken ct)
    {
        int ch = Math.Max(1, file.WaveFormat.Channels), rate = file.WaveFormat.SampleRate;
        var quiet = new List<(double, double?)>();
        var buf = new float[rate / 10 * ch];                       // a tenth of a second at a time
        long frame = 0, since = 0, most = seconds >= 1e9 ? long.MaxValue : (long)(seconds * rate);
        bool inQuiet = true;
        long least = (long)(Least * rate);
        void Close(long at, bool end)
        {
            if (inQuiet && at - since >= least) quiet.Add(((double)since / rate, end ? null : (double)at / rate));
        }
        int n;
        while (frame < most && (n = file.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            for (int i = 0; i + ch <= n && frame < most; i += ch, frame++)
            {
                bool sound = false;
                for (int c = 0; c < ch; c++) if (!(Math.Abs(buf[i + c]) < Noise)) { sound = true; break; }
                if (sound) { Close(frame, end: false); inQuiet = false; }
                else if (!inQuiet) { inQuiet = true; since = frame; }
            }
        }
        Close(frame, end: true);
        return (quiet, (double)frame / rate);
    }
}
