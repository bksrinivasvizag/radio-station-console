using System.Globalization;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>One time of a schedule on the calendar. <paramref name="Length"/>: how long it plays (zero: not known yet, or the music stops); <paramref name="About"/>: a guess.</summary>
public sealed record CalendarTime(ScheduledEvent Event, ScheduleTime Time, DateTime At, string Key, bool Skipped, TimeSpan Length, bool About)
{
    public DateTime End => At + Length;
    public string Name => string.IsNullOrWhiteSpace(Event.Name) ? "Schedule" : Event.Name;
    /// <summary>It comes on more days than one (a schedule for one date does not).</summary>
    public bool Repeats => Event.Repeat != ScheduleRepeat.Date;
    public string Label => ScheduledEvent.Clock(Time.At);
    public bool IsOver(DateTime now) => End <= now;

    /// <summary>"07:00 – 08:01", "19:00 – 19:30"; under a minute, or with no length: "07:00".</summary>
    public string TimesText => Time.Until != null ? Time.Text
        : Length < TimeSpan.FromMinutes(1) ? Label
        : $"{Label} – {(About ? "about " : "")}{ScheduledEvent.Clock(TimeSpan.FromMinutes(Math.Floor(End.TimeOfDay.TotalMinutes)))}";

    /// <summary>"1:01:59", "4:05", "about 12:00"; nothing when there is no length.</summary>
    public string LengthText => Length <= TimeSpan.Zero ? "" : (About ? "about " : "") + ScheduleCalendar.LengthWords(Length);
}

/// <summary>
/// A block of the week view: minutes of the day, and its place beside the blocks it meets (<paramref name="Span"/>: as many columns wide,
/// up to the next block beside it). <paramref name="Continues"/>: it began the day before.
/// </summary>
public sealed record CalendarBlock(CalendarTime Item, double From, double To, int Column, int Columns, int Span, bool Continues);

/// <summary>A line of a day's box in the month view: one time, or all the times of a schedule that plays more than twice that day.</summary>
public sealed record CalendarLine(string When, string Name, IReadOnlyList<CalendarTime> Items)
{
    public ScheduledEvent Event => Items[0].Event;
    public bool Skipped => Items.All(i => i.Skipped);
    public bool Repeats => Items[0].Repeats;
    public bool IsOver(DateTime now) => Items.All(i => i.IsOver(now));
}

/// <summary>What plays in some days: how many times, on how many days, of how many schedules; and the times skipped beforehand.</summary>
public sealed record CalendarCount(int Schedules, int Times, int Days, int Skipped);

/// <summary>A place of the calendar where a new schedule is wanted: a day and, in the week view, a time.</summary>
public sealed record SchedulePreset(DateTime Day, TimeSpan? At)
{
    /// <summary>A new schedule for that date; a day that is over: for that day of every week. ("Selected days" has that day chosen, too.)</summary>
    public ScheduledEvent New(DateTime today)
    {
        var flag = (DayFlags)(1 << (((int)Day.DayOfWeek + 6) % 7));
        return Day.Date < today.Date ? new ScheduledEvent { Enabled = true, Repeat = ScheduleRepeat.Days, Days = flag }
                                     : new ScheduledEvent { Enabled = true, Repeat = ScheduleRepeat.Date, Date = Day.Date, Days = flag };
    }
}

/// <summary>
/// The schedules on a calendar, by week and by month: which times fall on which day, how the blocks of a day stand side by side,
/// the short lines of a day's box, and the counts. Weeks begin on Monday. The windows of both apps draw what is worked out here.
/// </summary>
public static class ScheduleCalendar
{
    private static readonly CultureInfo En = CultureInfo.InvariantCulture;

    /// <summary>The colours of the schedules' blocks (white letters are easy to read on each): one after another, in the order of the list.</summary>
    public static readonly string[] Colours = { "#2F6DB5", "#1B7A53", "#A85A17", "#8A4FB5", "#B23F56", "#237A86", "#6B7019", "#5B62C9", "#A2447A", "#5A6E80" };

    public static string ColourOf(int index) => Colours[(index < 0 ? 0 : index) % Colours.Length];

    // ---------------------------------------------------------------- days

    public static DateTime MondayOf(DateTime day) => day.Date.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>The Mondays of the weeks a month touches (4 to 6).</summary>
    public static IReadOnlyList<DateTime> WeeksOf(DateTime month)
    {
        var first = new DateTime(month.Year, month.Month, 1);
        var list = new List<DateTime>();
        for (var w = MondayOf(first); w < first.AddMonths(1); w = w.AddDays(7)) list.Add(w);
        return list;
    }

    /// <summary>"21 – 27 December 2026", "28 December 2026 – 3 January 2027".</summary>
    public static string WeekTitle(DateTime monday)
    {
        var last = monday.AddDays(6);
        string from = monday.Year != last.Year ? monday.ToString("d MMMM yyyy", En) : monday.Month != last.Month ? monday.ToString("d MMMM", En) : monday.Day.ToString(En);
        return $"{from} – {last.ToString("d MMMM yyyy", En)}";
    }

    public static string MonthTitle(DateTime month) => month.ToString("MMMM yyyy", En);

    /// <summary>"1:01:59", "4:05", "0:12".</summary>
    public static string LengthWords(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : $"{(int)t.TotalMinutes}:{t:ss}";

    // ---------------------------------------------------------------- what plays

    /// <summary>
    /// The times that touch the days from <paramref name="from"/> up to (not with) <paramref name="to"/>, in order; also those that began the
    /// day before and still play. Schedules that are off are left out. Days that have passed show the schedules as they are now.
    /// </summary>
    public static IReadOnlyList<CalendarTime> Items(IEnumerable<ScheduledEvent> events, DateTime from, DateTime to,
                                                    Func<ScheduledEvent, ScheduleTime, (TimeSpan Length, bool About)> length)
    {
        var list = new List<CalendarTime>();
        foreach (var ev in events)
        {
            if (!ev.Enabled) continue;
            var lengths = ev.Times.Select(t => (Time: t, Long: length(ev, t))).ToList();
            for (var day = from.Date.AddDays(-1); day < to; day = day.AddDays(1))
            {
                if (!ev.PlaysOn(day)) continue;
                foreach (var (t, (len, about)) in lengths)
                {
                    var at = day + t.At;
                    if (at >= to || (at < from && at + len <= from)) continue;
                    string key = ScheduledEvent.Key(day, t.At);
                    list.Add(new CalendarTime(ev, t, at, key, ev.Skips.Contains(key), len, about));
                }
            }
        }
        return list.OrderBy(i => i.At).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// The blocks of one day. Blocks that meet stand side by side; <paramref name="least"/>: a shorter one is drawn this many minutes high
    /// (so that its name can be read), and counts as that long here.
    /// </summary>
    public static IReadOnlyList<CalendarBlock> Blocks(IEnumerable<CalendarTime> items, DateTime day, double least)
    {
        const double Day = 1440;
        day = day.Date;
        var pieces = new List<(CalendarTime Item, double From, double To, bool Continues)>();
        foreach (var i in items)
        {
            if (i.At >= day.AddDays(1) || (i.At < day && i.End <= day)) continue;
            double from = Math.Max(0, (i.At - day).TotalMinutes), to = Math.Min(Day, (i.End - day).TotalMinutes);
            to = Math.Max(to, from + least);
            if (to > Day) (from, to) = (Math.Max(0, Day - Math.Max(least, Day - from)), Day);
            pieces.Add((i, from, to, i.At < day));
        }
        pieces = pieces.OrderBy(p => p.From).ThenByDescending(p => p.To).ToList();

        var result = new List<CalendarBlock>();
        for (int k = 0; k < pieces.Count;)
        {
            // a group: blocks that meet, directly or through others
            var columns = new List<double>();                   // (the end of the last block of each column)
            var group = new List<(int Piece, int Column)>();
            double end = pieces[k].To;
            for (; k < pieces.Count && (group.Count == 0 || pieces[k].From < end); k++)
            {
                int c = columns.FindIndex(e => e <= pieces[k].From);
                if (c < 0) { c = columns.Count; columns.Add(0); }
                columns[c] = pieces[k].To;
                end = Math.Max(end, pieces[k].To);
                group.Add((k, c));
            }
            foreach (var (p, c) in group)
            {
                int next = group.Where(g => g.Column > c && pieces[g.Piece].From < pieces[p].To && pieces[p].From < pieces[g.Piece].To).Select(g => g.Column).DefaultIfEmpty(columns.Count).Min();
                result.Add(new CalendarBlock(pieces[p].Item, pieces[p].From, pieces[p].To, c, columns.Count, next - c, pieces[p].Continues));
            }
        }
        return result;
    }

    /// <summary>The lines of a day's box: a line for each time ("07:00"); a schedule that plays more than twice that day has one line ("07:00 ×16").</summary>
    public static IReadOnlyList<CalendarLine> Lines(IEnumerable<CalendarTime> items, DateTime day)
        => items.Where(i => i.At.Date == day.Date).GroupBy(i => i.Event.Id)
                .SelectMany(g => g.Count() <= 2 ? g.Select(i => new CalendarLine(i.Label, i.Name, new[] { i }))
                                                : new[] { new CalendarLine($"{g.First().Label} ×{g.Count()}", g.First().Name, g.ToList()) })
                .OrderBy(l => l.Items[0].At).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    // ---------------------------------------------------------------- counts

    /// <summary>What starts from <paramref name="from"/> up to (not with) <paramref name="to"/>; skipped times are counted apart.</summary>
    public static CalendarCount Count(IEnumerable<CalendarTime> items, DateTime from, DateTime to)
    {
        var all = items.Where(i => i.At >= from && i.At < to).ToList();
        var play = all.Where(i => !i.Skipped).ToList();
        return new CalendarCount(play.Select(i => i.Event.Id).Distinct().Count(), play.Count, play.Select(i => i.At.Date).Distinct().Count(), all.Count - play.Count);
    }

    /// <summary>"3 schedules · 155 times on 31 days · 2 skipped"; for one schedule: "“News”: 62 times on 31 days".</summary>
    public static string CountWords(CalendarCount n, string? one, string where)
    {
        string skipped = n.Skipped > 0 ? $" · {n.Skipped} skipped" : "";
        if (n.Times == 0) return (one != null ? $"“{one}” does not play in this {where}" : $"No schedule plays in this {where}") + skipped;
        string times = $"{Many(n.Times, "time")} on {Many(n.Days, "day")}";
        return (one != null ? $"“{one}”: {times}" : $"{Many(n.Schedules, "schedule")} · {times}") + skipped;
    }

    private static string Many(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";
}

/// <summary>
/// How long each line of a schedule plays, for the calendar: a playlist file and a whole folder are added up song by song. Reading can take
/// a while (a network drive), so it is done away from the window; what was read is kept as long as the file is the same.
/// </summary>
public sealed class ScheduleLengths
{
    /// <summary>A song with no length (a YouTube link, a file that can't be read now) counts as this long.</summary>
    public const double UnknownSeconds = SchedulerService.UnknownSongSeconds;
    /// <summary>Of a longer list the first songs are read, and the rest counts as the same on average.</summary>
    private const int MostSongs = 400;

    private readonly Func<string, double> _measure;
    private readonly object _gate = new();
    private readonly Dictionary<string, (long Stamp, double Seconds)> _songs = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, (double Seconds, bool About)> _lines = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="measure">Seconds of a song file (0: not known); called from another thread.</param>
    public ScheduleLengths(Func<string, double> measure) => _measure = measure;

    /// <summary>The length of a time from what has been read; zero when its songs are not read yet.</summary>
    public (TimeSpan Length, bool About) Of(ScheduledEvent ev, ScheduleTime t)
    {
        if (t.Length is { } until) return (until, false);
        if (ev.Source == ScheduleSource.Stop || ev.Songs.Count == 0) return (TimeSpan.Zero, false);
        var lines = _lines;
        var each = new List<(double Seconds, bool About)>();
        foreach (var s in ev.Songs)
        {
            if (!lines.TryGetValue(KeyOf(s), out var line)) return (TimeSpan.Zero, false);
            each.Add(line);
        }
        // (one line each time: the longest)
        double seconds = ev.OnePerTime ? each.Max(l => l.Seconds) : each.Sum(l => l.Seconds);
        return (TimeSpan.FromSeconds(Math.Round(seconds)), each.Any(l => l.About) || (ev.OnePerTime && each.Count > 1));
    }

    /// <summary>Reads the lengths of all the lines (slow the first time). True when something is not as it was.</summary>
    public bool Read(IEnumerable<ScheduleSong> songs, CancellationToken stop = default)
    {
        var lines = new Dictionary<string, (double, bool)>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in songs)
        {
            string key = KeyOf(s);
            if (stop.IsCancellationRequested) return false;
            if (!lines.ContainsKey(key)) lines[key] = LineOf(s, stop);
        }
        if (stop.IsCancellationRequested) return false;
        lock (_gate)
        {
            bool same = lines.Count == _lines.Count && lines.All(l => _lines.TryGetValue(l.Key, out var was) && was == l.Value);
            _lines = lines;
            return !same;
        }
    }

    /// <summary>A line by its path and, for a folder that plays some songs, how many (its next songs change each time: the last length stands until they are read).</summary>
    private static string KeyOf(ScheduleSong s)
        => s.Turn is not { } t ? s.Path : t.ByTime ? $"{s.Path}|{t.Minutes} min" : $"{s.Path}|{t.PerRun}";

    private (double Seconds, bool About) LineOf(ScheduleSong s, CancellationToken stop)
    {
        try
        {
            if (s.Turn is { } turn)
            {
                if (turn.ByTime) return (turn.Minutes * 60, true);
                var next = turn.Rot?.Next.Take(turn.PerRun).Select(rel => SongOf(SchedulePlan.FullPath(s, rel))).Where(d => d > 0).ToList() ?? new();
                double one = next.Count > 0 ? next.Average() : UnknownSeconds;
                return (one * turn.PerRun, true);                                                            // (other songs come each time)
            }
            if (ScheduleCopies.IsYouTube(s.Path)) return (UnknownSeconds, true);
            if (IsPlaylist(s.Path) && File.Exists(s.Path))
                return ListOf(M3uPlaylist.Read(s.Path), stop);
            if (CategorySource.Is(s.Path) || Directory.Exists(s.Path))
                return ListOf((FolderQueue.Scan(s.Path, sub: true) ?? new()).Select(rel => SchedulePlan.FullPath(s, rel)).ToList(), stop);
            double song = SongOf(s.Path);
            return song > 0 ? (song, false) : (UnknownSeconds, true);
        }
        catch { return (UnknownSeconds, true); }
    }

    private static bool IsPlaylist(string path)
        => path.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);

    private (double, bool) ListOf(IReadOnlyList<string> songs, CancellationToken stop)
    {
        double sum = 0;
        int read = 0;
        bool about = songs.Count > MostSongs;
        foreach (var p in songs.Take(MostSongs))
        {
            if (stop.IsCancellationRequested) break;
            double d = FolderLine.IsLine(p) || ScheduleCopies.IsYouTube(p) ? 0 : SongOf(p);
            about |= d <= 0;
            sum += d > 0 ? d : UnknownSeconds;
            read++;
        }
        return (read > 0 && songs.Count > read ? sum / read * songs.Count : sum, about || songs.Count == 0);
    }

    private double SongOf(string path)
    {
        long stamp;
        try
        {
            var f = new FileInfo(path);
            if (!f.Exists) return 0;
            stamp = f.LastWriteTimeUtc.Ticks ^ f.Length;
        }
        catch { return 0; }
        lock (_gate) if (_songs.TryGetValue(path, out var known) && known.Stamp == stamp) return known.Seconds;
        double d;
        try { d = _measure(path); } catch { d = 0; }
        lock (_gate) _songs[path] = (stamp, d);
        return d;
    }
}
