using System.Globalization;
using System.Text.RegularExpressions;

namespace RadioPlayer.Core.Recording;

/// <summary>A scheduled time on a day: when it starts, when it stops by itself (null: it doesn't), and its key for "done".</summary>
public sealed record RecordingOccurrence(RecordingSchedule Schedule, RecordingTime Time, DateTime Start, DateTime? End, string Key);

/// <summary>
/// The rules of the recording schedules, as in BK Audio Player: which time is due now, when a schedule starts next, and the words
/// the Recorder and the Scheduler show for them. No clock of its own: "now" is always passed in, so it can be tested.
/// </summary>
public static partial class RecordingSchedules
{
    [GeneratedRegex(@"^([01]\d|2[0-3]):[0-5]\d$")]
    private static partial Regex HmRegex();
    [GeneratedRegex(@"^\d{4}-\d\d-\d\d$")]
    private static partial Regex YmdRegex();

    public static bool IsHm(string? s) => s != null && HmRegex().IsMatch(s);

    /// <summary>A time as people type it, as HH:mm: "7:05", "07.05", "705" and "0705" are 07:05, "7" is 07:00, "24:00" is 00:00. Null: not a time.</summary>
    public static string? TypedTime(string? s)
    {
        s = (s ?? "").Trim().Replace('.', ':');
        if (s.Length is 3 or 4 && s.All(char.IsAsciiDigit)) s = s[..^2] + ":" + s[^2..];
        else if (s.Length is 1 or 2 && s.All(char.IsAsciiDigit)) s += ":00";
        if (s.Length == 4) s = "0" + s;
        return s == "24:00" ? "00:00" : IsHm(s) ? s : null;
    }
    public static string Ymd(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string Hm(DateTime d) => d.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>A schedule read from the settings, put right (times sorted and once each, days 0–6, a name of one line); null if unusable.</summary>
    public static RecordingSchedule? Clean(RecordingSchedule? x)
    {
        if (x == null) return null;
        var seen = new HashSet<string>();
        var times = new List<RecordingTime>();
        foreach (var e in x.Times ?? new())
        {
            if (e == null || !IsHm(e.T) || !seen.Add(e.T)) continue;
            string stop = e.Stop == "time" && IsHm(e.Until) && e.Until != e.T ? "time" : e.Stop == "manual" ? "manual" : e.Stop == "time" ? "manual" : "minutes";
            times.Add(new RecordingTime { T = e.T, Stop = stop, Minutes = Math.Clamp(e.Minutes <= 0 ? 60 : e.Minutes, 1, 1440), Until = stop == "time" ? e.Until : "" });
        }
        times.Sort((a, b) => string.CompareOrdinal(a.T, b.T));
        string fileName = RecordingNames.CleanPart(x.FileName, 60);
        return new RecordingSchedule
        {
            Id = string.IsNullOrWhiteSpace(x.Id) ? NewId() : x.Id,
            Name = OneLine(x.Name, 60),
            Times = times,
            File = x.File == "name" && fileName.Length > 0 ? "name" : "auto",
            FileName = fileName,
            Repeat = x.Repeat is "daily" or "date" or "days" ? x.Repeat : "daily",
            Date = YmdRegex().IsMatch(x.Date ?? "") ? x.Date! : "",
            Days = (x.Days ?? new()).Where(d => d is >= 0 and <= 6).Distinct().OrderBy(d => d).ToList(),
            Enabled = x.Enabled,
        };
    }

    /// <summary>One line, single spaces, at most <paramref name="max"/> characters.</summary>
    public static string OneLine(string? s, int max)
    {
        string t = string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length > max ? t[..max].Trim() : t;
    }

    public static string NewId() => "rs" + DateTime.Now.Ticks.ToString("x") + Random.Shared.Next(0x1000, 0xFFFF).ToString("x");

    /// <summary>Does the schedule record on this day?</summary>
    public static bool OnDay(RecordingSchedule it, DateTime day)
        => it.Repeat switch
        {
            "date" => Ymd(day) == it.Date,
            "days" => it.Days.Contains((int)day.DayOfWeek),
            _ => true,
        };

    public static RecordingOccurrence Occurrence(RecordingSchedule it, RecordingTime e, DateTime day)
    {
        var start = day.Date + TimeSpan.ParseExact(e.T, @"hh\:mm", CultureInfo.InvariantCulture);
        DateTime? end = null;
        if (e.Stop == "minutes") end = start.AddMinutes(e.Minutes);
        else if (e.Stop == "time")
        {
            var u = day.Date + TimeSpan.ParseExact(e.Until, @"hh\:mm", CultureInfo.InvariantCulture);
            if (string.CompareOrdinal(e.Until, e.T) <= 0) u = u.AddDays(1);       // (07:00 until 01:00: the next night)
            end = u;
        }
        return new RecordingOccurrence(it, e, start, end, $"{it.Id}|{Ymd(day)}|{e.T}");
    }

    /// <summary>
    /// What should be recording at this moment: a time that has begun and not ended, and has not run yet. One that stops by itself
    /// may start late (the player was started after its time) and records what is left; one stopped by hand starts within two minutes.
    /// </summary>
    public static List<RecordingOccurrence> Due(IEnumerable<RecordingSchedule> list, DateTime now, IReadOnlyDictionary<string, RecordingScheduleRun> runs)
    {
        var due = new List<RecordingOccurrence>();
        foreach (var it in list)
        {
            if (!it.Enabled) continue;
            for (int back = 0; back <= 1; back++)                       // (today's times, and yesterday's that run past midnight)
            {
                var day = now.Date.AddDays(-back);
                if (!OnDay(it, day)) continue;
                foreach (var e in it.Times)
                {
                    var o = Occurrence(it, e, day);
                    if (now < o.Start || now >= (o.End ?? o.Start.AddMinutes(2))) continue;
                    if (runs.TryGetValue(o.Key, out var r) && r.Done) continue;
                    due.Add(o);
                }
            }
        }
        return due.OrderBy(o => o.Start).ToList();
    }

    /// <summary>Its next start after <paramref name="now"/>, or null (switched off, no times, or a date that has passed).</summary>
    public static RecordingOccurrence? Next(RecordingSchedule it, DateTime now)
    {
        if (!it.Enabled || it.Times.Count == 0) return null;
        for (int i = 0; i < 370; i++)
        {
            var day = now.Date.AddDays(i);
            if (it.Repeat == "date" && string.CompareOrdinal(it.Date, Ymd(day)) < 0) return null;
            if (!OnDay(it, day)) continue;
            foreach (var e in it.Times)
            {
                var o = Occurrence(it, e, day);
                if (o.Start > now) return o;
            }
        }
        return null;
    }

    /// <summary>"today 07:00" · "tomorrow 07:00" · "Mon 15 Dec 07:00".</summary>
    public static string WhenWords(RecordingOccurrence? o, DateTime now)
    {
        if (o == null) return "—";
        string t = Hm(o.Start);
        if (o.Start.Date == now.Date) return "today " + t;
        if (o.Start.Date == now.Date.AddDays(1)) return "tomorrow " + t;
        return o.Start.ToString("ddd d MMM ", CultureInfo.CurrentCulture) + t;
    }

    public static string StopWords(RecordingTime e)
        => e.Stop switch { "minutes" => $"for {e.Minutes} min", "time" => $"until {e.Until}", _ => "until it is stopped" };

    private static readonly string[] DayNames = { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };

    public static string DaysWords(RecordingSchedule it, DateTime now)
        => it.Repeat switch
        {
            "daily" => "every day",
            "date" => it.Date == Ymd(now) ? "today only" : "on " + (it.Date.Length > 0 ? it.Date : "—"),
            _ => it.Days.Count == 7 ? "every day"
               : it.Days.Count == 0 ? "no day chosen"
               : string.Join(", ", new[] { 1, 2, 3, 4, 5, 6, 0 }.Where(it.Days.Contains).Select(d => DayNames[d])),
        };

    public static string TimesWords(RecordingSchedule it)
        => it.Times.Count == 0 ? "no time yet" : string.Join(" · ", it.Times.Select(e => $"{e.T} {StopWords(e)}"));

    /// <summary>Notes what became of a time, and forgets the days before yesterday.</summary>
    public static void SetRun(IDictionary<string, RecordingScheduleRun> runs, string key, RecordingScheduleRun run, DateTime now)
    {
        runs[key] = run;
        var keep = new HashSet<string> { Ymd(now), Ymd(now.AddDays(-1)) };
        foreach (var k in runs.Keys.ToList())
        {
            var parts = k.Split('|');
            if (parts.Length < 2 || !keep.Contains(parts[1])) runs.Remove(k);
        }
    }

    /// <summary>The file name a schedule's recording gets: "Recording 2026-12-10 07-00-00" or "Murli class 2026-12-10 07-00-00".</summary>
    public static string FileBase(RecordingSchedule it, string prefix, DateTime at)
        => RecordingNames.FileName(it.File == "name" && it.FileName.Length > 0 ? it.FileName : prefix, at);
}

/// <summary>The names of recordings: "Recording 2026-12-09 19-50-12.mp3", and "Name (2).mp3" when that one is taken.</summary>
public static class RecordingNames
{
    /// <summary>Without what a file name can't hold, on one line, without dots or spaces at the end.</summary>
    public static string CleanPart(string? s, int max = 120)
    {
        var chars = (s ?? "").Select(c => c < 32 || "\\/:*?\"<>|".Contains(c) ? ' ' : c).ToArray();
        string t = string.Join(' ', new string(chars).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', ' ').Trim();
        return t.Length > max ? t[..max].TrimEnd('.', ' ') : t;
    }

    /// <summary>"Recording 2026-12-09 19-50-12", or what the name starts with instead of "Recording".</summary>
    public static string FileName(string? prefix, DateTime at)
    {
        string start = CleanPart(prefix, 60);
        return $"{(start.Length > 0 ? start : "Recording")} {at.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture)}";
    }

    /// <summary>A file name in <paramref name="dir"/> that isn't taken: "Name.mp3", "Name (2).mp3" …</summary>
    public static string FreeFile(string dir, string baseName, string ext)
    {
        for (int n = 1; n < 1000; n++)
        {
            string f = Path.Combine(dir, $"{baseName}{(n > 1 ? $" ({n})" : "")}.{ext}");
            if (!File.Exists(f)) return f;
        }
        return Path.Combine(dir, $"{baseName} {DateTime.Now.Ticks}.{ext}");
    }

    /// <summary>00:12:34 (hours always shown, as on BK Audio Player's Recorder).</summary>
    public static string Clock(double seconds)
    {
        long s = Math.Max(0, (long)Math.Floor(seconds));
        return $"{s / 3600:00}:{s % 3600 / 60:00}:{s % 60:00}";
    }

    /// <summary>12 KB · 3.4 MB · 1.25 GB.</summary>
    public static string Size(long bytes)
        => bytes >= 1L << 30 ? (bytes / (double)(1L << 30)).ToString("0.00", CultureInfo.CurrentCulture) + " GB"
         : bytes >= 1L << 20 ? (bytes / (double)(1L << 20)).ToString("0.0", CultureInfo.CurrentCulture) + " MB"
         : Math.Max(1, bytes / 1024) + " KB";
}
