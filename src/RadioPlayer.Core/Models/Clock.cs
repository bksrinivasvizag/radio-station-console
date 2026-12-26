using System.Text.Json.Serialization;

namespace RadioPlayer.Core.Models;

public enum SlotType
{
    /// <summary>A track of the given kind from one category (category 0 = any category of that kind).</summary>
    FromCategory,
    /// <summary>A track by one artist.</summary>
    FromArtist,
    /// <summary>Any enabled track of the given kind, no filter.</summary>
    AnyTrack,
    /// <summary>One chosen file, always.</summary>
    SpecificTrack,
    /// <summary>All tracks of an M3U playlist file.</summary>
    Playlist,
    /// <summary>A track of the given kind that matches <see cref="ClockSlot.Match"/> (one condition per category list, and one for the folder).</summary>
    Matching
}

/// <summary>What a clock line does when no track fits.</summary>
public enum WhenNoneFits
{
    /// <summary>Relax the rules step by step, then try the backup.</summary>
    RelaxThenBackup,
    /// <summary>Try the backup first, then relax the rules.</summary>
    BackupThenRelax,
    /// <summary>Try the backup, never relax; otherwise the line stays empty.</summary>
    NeverRelax
}

/// <summary>One position in a clock: "a song from Gold", "a jingle from Station IDs", "this news bulletin"…</summary>
public sealed class ClockSlot
{
    public SlotType Type { get; set; } = SlotType.FromCategory;
    public TrackKind Kind { get; set; } = TrackKind.Song;
    public int CategoryId { get; set; }
    public string Artist { get; set; } = "";
    /// <summary>File (SpecificTrack) or playlist (Playlist).</summary>
    public string Path { get; set; } = "";
    /// <summary>Used when the main filter finds nothing playable. 0 = none.</summary>
    public int BackupCategoryId { get; set; }
    /// <summary>The lists a <see cref="SlotType.Matching"/> line asks for.</summary>
    public CategoryMatch? Match { get; set; }
    /// <summary>The backup of a <see cref="SlotType.Matching"/> line (null = none; an empty match = any track of the kind).</summary>
    public CategoryMatch? BackupMatch { get; set; }
    /// <summary>Lines saved before this choice existed keep the old order: the backup first. New lines get <see cref="WhenNoneFits.RelaxThenBackup"/>.</summary>
    public WhenNoneFits WhenNoneFits { get; set; } = WhenNoneFits.BackupThenRelax;

    /// <summary>The same line once more, with all its options.</summary>
    public ClockSlot Duplicate()
        => System.Text.Json.JsonSerializer.Deserialize<ClockSlot>(System.Text.Json.JsonSerializer.Serialize(this))!;
}

public enum RuleType
{
    /// <summary>Never more than <see cref="ClockRule.Count"/> songs of the category in a row.</summary>
    MaxSameInARow,
    /// <summary>Songs of <see cref="ClockRule.CategoryId"/> may not directly follow a song of <see cref="ClockRule.OtherCategoryId"/>.</summary>
    NeverAfter
}

public sealed class ClockRule
{
    public RuleType Type { get; set; } = RuleType.MaxSameInARow;
    /// <summary>0 = every category of the first list (MaxSameInARow only).</summary>
    public int CategoryId { get; set; }
    public int OtherCategoryId { get; set; }
    public int Count { get; set; } = 1;
    /// <summary>A jingle, sweeper or voice track between two songs breaks the run.</summary>
    public bool JingleCancels { get; set; }
    /// <summary>Never relaxed: when no track can keep it, the line's backup plays instead (or nothing).</summary>
    public bool Unbreakable { get; set; }
    /// <summary>The clock it applies to (rules of the program only); null = every clock.</summary>
    public Guid? ClockId { get; set; }
}

/// <summary>A programming template for an hour or a program: an ordered list of slots plus selection rules.</summary>
public sealed class Clock
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "New clock";
    public string Color { get; set; } = "#3A4A63";
    /// <summary>Repeat the slot list until its time is full (the hour, or the program's own time). Off = play the slot list once.</summary>
    public bool FillHour { get; set; } = true;
    public List<ClockSlot> Slots { get; set; } = new();
    public List<ClockRule> Rules { get; set; } = new();

    public Clock Duplicate()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(this);
        var copy = System.Text.Json.JsonSerializer.Deserialize<Clock>(json)!;
        copy.Id = Guid.NewGuid();
        copy.Name = Name + " (copy)";
        return copy;
    }
}

/// <summary>Replaces the weekly clock for a range of time on one date ("specific dates override weekdays").</summary>
public sealed class DateOverride
{
    public DateTime Date { get; set; } = DateTime.Today;
    public int FromHour { get; set; }
    /// <summary>Exclusive end hour, 1–24.</summary>
    public int ToHour { get; set; } = 24;
    /// <summary>Minutes after <see cref="FromHour"/> and <see cref="ToHour"/> (0 in older files: whole hours).</summary>
    public int FromMinute { get; set; }
    public int ToMinute { get; set; }
    /// <summary>null = no programming at all in this range.</summary>
    public Guid? ClockId { get; set; }
    /// <summary>At its start the song on air fades out. Off (older files): it starts when that song ends.</summary>
    public bool OnTime { get; set; }

    /// <summary>Start and end in minutes after midnight.</summary>
    [JsonIgnore] public int From => FromHour * 60 + FromMinute;
    [JsonIgnore] public int To => ToHour * 60 + ToMinute;
    /// <summary>Whole hours: the clock starts its lines again at every hour, as in the weekly grid.</summary>
    [JsonIgnore] public bool WholeHours => FromMinute == 0 && ToMinute == 0;
}

/// <summary>A program with its own start and end (08:00 to 08:30, 08:05 to 08:25…) on some days of the week. It lies over the hours of the grid.</summary>
public sealed class TimedProgram
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DayFlags Days { get; set; } = DayFlags.All;
    /// <summary>Start in minutes after midnight, 0–1439.</summary>
    public int From { get; set; }
    /// <summary>End in minutes after midnight, 1–1440. At or before <see cref="From"/>: on the next day.</summary>
    public int To { get; set; }
    /// <summary>null = no programming in this time.</summary>
    public Guid? ClockId { get; set; }
    /// <summary>At its start the song on air fades out. Off: it starts when that song ends.</summary>
    public bool OnTime { get; set; } = true;

    /// <summary>The end counted from the midnight before its start (more than 1440: past midnight).</summary>
    [JsonIgnore] public int End => To > From ? To : To + DayTime.Day;

    public bool IsOn(int dayIndex) => Days.HasFlag(DayTime.Flag(dayIndex));
    public TimedProgram Copy() => new() { Days = Days, From = From, To = To, ClockId = ClockId, OnTime = OnTime };

    /// <summary>"08:05 to 08:25"; past midnight "23:30 to 00:45 (next day)".</summary>
    [JsonIgnore] public string Times => $"{DayTime.Text(From)} to {DayTime.Text(To)}{(To <= From ? " (next day)" : "")}";
}

/// <summary>Times of day in minutes, and the days of a week, as the user writes and reads them.</summary>
public static class DayTime
{
    public const int Day = 24 * 60;
    private static readonly string[] Names = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

    /// <summary>"08:05"; the end of the day is "24:00".</summary>
    public static string Text(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    /// <summary>"8", "8:05", "8.05", "805", "0805" or "24:00" → minutes after midnight; null when it is no time.</summary>
    public static int? Parse(string? text)
    {
        var t = (text ?? "").Trim().Replace('.', ':');
        int h, m = 0;
        if (t.Contains(':'))
        {
            var p = t.Split(':');
            if (p.Length != 2 || p[1].Length != 2 || !Number(p[0], out h) || !Number(p[1], out m)) return null;
        }
        else
        {
            if (!Number(t, out int n)) return null;
            if (t.Length <= 2) h = n;
            else (h, m) = (n / 100, n % 100);
        }
        return m > 59 || h > 24 || (h == 24 && m > 0) ? null : h * 60 + m;

        static bool Number(string s, out int n) { n = 0; return s.Length is > 0 and <= 4 && s.All(char.IsAsciiDigit) && int.TryParse(s, out n); }
    }

    /// <param name="dayIndex">Monday = 0.</param>
    public static DayFlags Flag(int dayIndex) => (DayFlags)(1 << dayIndex);

    /// <summary>"every day", "Mon to Fri", "Sat and Sun", "Mon, Wed, Fri".</summary>
    public static string Text(DayFlags days)
    {
        var on = Enumerable.Range(0, 7).Where(d => days.HasFlag(Flag(d))).ToList();
        if (on.Count == 7) return "every day";
        if (on.Count == 0) return "no day";
        if (on.Count > 2 && on[^1] - on[0] == on.Count - 1) return $"{Names[on[0]]} to {Names[on[^1]]}";
        return on.Count == 2 ? $"{Names[on[0]]} and {Names[on[1]]}" : string.Join(", ", on.Select(d => Names[d]));
    }
}

/// <summary>A piece of a day in which one clock runs.</summary>
/// <param name="From">Minutes after midnight.</param>
/// <param name="To">Exclusive end, up to 1440.</param>
/// <param name="Key">What it belongs to: an hour of the grid, a program or a date. An hour that a program interrupts has two pieces with one key.</param>
/// <param name="Timed">It comes from a program with its own times (not from a whole hour).</param>
/// <param name="OnTime">It starts exactly at its time: the song on air fades out.</param>
/// <param name="Whole">All of its hour is there (nothing with its own times lies over it).</param>
public sealed record DaySegment(int From, int To, Guid? ClockId, string Key, bool Timed, bool OnTime, bool Whole);

/// <summary>Which clock runs when: a 7 × 24 weekly grid, programs with their own times over it, and dates over both.</summary>
public sealed class ProgramSchedule
{
    public Guid?[] Weekly { get; set; } = new Guid?[7 * 24];
    public List<TimedProgram> Programs { get; set; } = new();
    public List<DateOverride> Overrides { get; set; } = new();

    public static int DayIndex(DayOfWeek d) => ((int)d + 6) % 7;   // Monday = 0

    public Guid? Get(int dayIndex, int hour) => Weekly[dayIndex * 24 + hour];
    public void Set(int dayIndex, int hour, Guid? clockId) => Weekly[dayIndex * 24 + hour] = clockId;

    /// <summary>The clock at the start of an hour.</summary>
    public Guid? ClockIdFor(DateTime date, int hour) => SegmentsFor(date).Last(s => s.From <= hour * 60).ClockId;

    /// <summary>
    /// The whole day (00:00 to 24:00) in pieces, in order. Over the hours of the grid lie the programs with their own times: where two of
    /// them meet, the one that started last plays, and afterwards the other goes on. Dates lie over everything (the last one added wins).
    /// </summary>
    /// <param name="without">Leave out these pieces (their keys), to see what lies under them.</param>
    public IReadOnlyList<DaySegment> SegmentsFor(DateTime date, IReadOnlySet<string>? without = null)
    {
        int day = DayIndex(date.DayOfWeek), before = (day + 6) % 7;
        var owner = new Layer[DayTime.Day];
        void Lay(Layer l)
        {
            if (without?.Contains(l.Key) == true) return;
            for (int m = Math.Max(0, l.From); m < Math.Min(DayTime.Day, l.To); m++) owner[m] = l;
        }

        for (int h = 0; h < 24; h++)
        {
            var hour = new Layer(h * 60, h * 60 + 60, Get(day, h), $"hour {h}", false, false);
            for (int m = hour.From; m < hour.To; m++) owner[m] = hour;
        }
        var programs = Programs.SelectMany(p => new[] { (P: p, From: p.From, On: p.IsOn(day)), (P: p, From: p.From - DayTime.Day, On: p.IsOn(before)) })
            .Where(x => x.On && x.P.From != x.P.To)
            .Select(x => new Layer(x.From, x.From + x.P.End - x.P.From, x.P.ClockId, $"program {x.P.Id:N}{(x.From < 0 ? " from the day before" : "")}", true, x.P.OnTime));
        foreach (var l in programs.OrderBy(l => l.From).ThenByDescending(l => l.To - l.From)) Lay(l);
        for (int i = 0; i < Overrides.Count; i++)
        {
            var o = Overrides[i];
            if (o.Date.Date != date.Date) continue;
            if (!o.WholeHours) Lay(new Layer(o.From, o.To, o.ClockId, $"date {i}", true, o.OnTime));
            else for (int h = o.FromHour; h < o.ToHour; h++) Lay(new Layer(h * 60, h * 60 + 60, o.ClockId, $"date {i} hour {h}", false, o.OnTime && h == o.FromHour));
        }

        var list = new List<DaySegment>();
        for (int from = 0, m = 1; m <= DayTime.Day; m++)
        {
            if (m < DayTime.Day && ReferenceEquals(owner[m], owner[from])) continue;
            var l = owner[from];
            list.Add(new DaySegment(from, m, l.ClockId, l.Key, l.Timed, l.OnTime && l.ClockId != null && from == l.From, !l.Timed && from == l.From && m == l.To));
            from = m;
        }
        return list;
    }

    private sealed record Layer(int From, int To, Guid? ClockId, string Key, bool Timed, bool OnTime);

    /// <summary>
    /// What the user painted: this time on these days now belongs to the clock. Programs that start inside the time give way; one that
    /// started before it goes on afterwards. The same program on another day joins the one that is there.
    /// Null clears: it takes the programs away that start there; where there is none, it leaves the time silent.
    /// </summary>
    /// <returns>The program that is there now; null when none was needed.</returns>
    public TimedProgram? Paint(DayFlags days, int from, int to, Guid? clockId, bool onTime)
    {
        if (to <= from || days == DayFlags.None) return null;
        var cleared = DayFlags.None;
        foreach (var p in Programs.Where(p => (p.Days & days) != 0 && p.From >= from && p.From < to).ToList())
        {
            cleared |= p.Days & days;
            if (p.End > to && p.From != from)
            {
                // it ends later than the painted time: on these days it starts after it
                var rest = p.Copy();
                rest.Days = p.Days & days;
                rest.From = to;
                Add(rest);
            }
            p.Days &= ~days;
            if (p.Days == DayFlags.None) Programs.Remove(p);
        }
        if (clockId == null)
        {
            days &= ~cleared;
            for (int d = 0; d < 7; d++)
                if (days.HasFlag(DayTime.Flag(d)) && !SegmentsFor(AnyDate(d)).Any(s => s.From < to && s.To > from && s.ClockId != null)) days &= ~DayTime.Flag(d);
            if (days == DayFlags.None) return null;
        }
        return Add(new TimedProgram { Days = days, From = from, To = to, ClockId = clockId, OnTime = onTime });
    }

    /// <summary>Adds a program. One with the same times and clock takes its days instead of standing twice in the list.</summary>
    public TimedProgram Add(TimedProgram p)
    {
        if (Programs.FirstOrDefault(x => x != p && x.From == p.From && x.To == p.To && x.ClockId == p.ClockId && x.OnTime == p.OnTime) is { } same)
        {
            same.Days |= p.Days;
            return same;
        }
        Programs.Add(p);
        return p;
    }

    /// <summary>Takes a program off one day; without any day left it is gone.</summary>
    public void TakeOff(TimedProgram p, int dayIndex)
    {
        p.Days &= ~DayTime.Flag(dayIndex);
        if (p.Days == DayFlags.None) Programs.Remove(p);
    }

    /// <summary>The program a piece of a day comes from, and the day of the week it starts on (null: from an hour or a date).</summary>
    public (TimedProgram Program, int Day)? ProgramOf(DaySegment piece, int dayIndex)
        => Programs.FirstOrDefault(p => piece.Key.StartsWith($"program {p.Id:N}")) is { } found
            ? (found, piece.Key.EndsWith("before") ? (dayIndex + 6) % 7 : dayIndex) : null;

    /// <summary>A date with that weekday on which no <see cref="Overrides"/> count (they are for real dates).</summary>
    private static DateTime AnyDate(int dayIndex) => new DateTime(1901, 1, 7).AddDays(dayIndex);      // (a Monday)

    /// <summary>The week as the grid shows it: the pieces of a weekday, without the dates.</summary>
    public IReadOnlyList<DaySegment> WeekDay(int dayIndex) => SegmentsFor(AnyDate(dayIndex));

    public void RemoveClock(Guid id)
    {
        for (int i = 0; i < Weekly.Length; i++) if (Weekly[i] == id) Weekly[i] = null;
        Programs.RemoveAll(p => p.ClockId == id);
        foreach (var o in Overrides.Where(o => o.ClockId == id)) o.ClockId = null;
    }
}

/// <summary>How the auto scheduler chooses between candidate tracks.</summary>
public sealed class AutoProgramSettings
{
    /// <summary>Pick randomly among the first N candidates. 0 = always the first (most rested) candidate.</summary>
    public int SelectionRandomness { get; set; }
    public int ArtistSeparationMinutes { get; set; } = 45;
    public int LinkedArtistSeparationMinutes { get; set; } = 20;
    /// <summary>A song played today at 14:10 is blocked at 14:10 ± window for this many following days.</summary>
    public int NextDaySeparationDays { get; set; } = 1;
    public int NextDayWindowMinutes { get; set; } = 30;
    /// <summary>When a track has no least-repetition set: block it for this fraction of its category's total length.</summary>
    public double AutoSeparationFactor { get; set; } = 0.5;
    /// <summary>If the live playlist falls this many minutes behind the log, stale tracks are skipped to catch up.</summary>
    public int GapActionMinutes { get; set; } = 5;
    /// <summary>Default folders: their songs play whenever no clock runs, or a clock has nothing (more) to play. Empty = silence then.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? DefaultFolders { get; set; }
    /// <summary>Auto mode keeps at least this much audio queued in the playlist.</summary>
    public int TopUpMinutes { get; set; } = 20;
}

/// <summary>Everything the clock scheduler needs, saved together.</summary>
public sealed class ProgramData
{
    public AutoProgramSettings Settings { get; set; } = new();
    public List<Clock> Clocks { get; set; } = new();
    public ProgramSchedule Schedule { get; set; } = new();
    /// <summary>Category rules for every clock or one clock (<see cref="ClockRule.ClockId"/>).</summary>
    public List<ClockRule> Rules { get; set; } = new();

    /// <summary>What the playlist and the Timeline call the time that is filled from the default folder.</summary>
    public const string DefaultClockName = "Default folder";

    /// <summary>The clock for every time without one: song after song from the default folders. Null when none is chosen.</summary>
    public Clock? DefaultClock() => Settings.DefaultFolders is not { Count: > 0 } folders ? null : new Clock
    {
        Id = Guid.Empty,
        Name = DefaultClockName,
        Slots =
        {
            new ClockSlot
            {
                Type = SlotType.Matching, WhenNoneFits = WhenNoneFits.RelaxThenBackup,
                Match = new CategoryMatch { FolderMode = MatchMode.OneOf, Folders = folders.ToList() }
            }
        }
    };

    public Clock? FindClock(Guid? id) => id == null ? null : Clocks.FirstOrDefault(c => c.Id == id);
    public Clock? ClockFor(DateTime date, int hour) => FindClock(Schedule.ClockIdFor(date, hour));

    /// <summary>The pieces of a day and what plays in them, to see later whether a day log still fits (<see cref="DayLog.OutOfDateFrom"/>).</summary>
    public List<PlannedPiece> PlanOf(DateTime date)
    {
        var marks = new Dictionary<Guid, string>();
        string Mark(Guid? id)
        {
            if (FindClock(id) is not { Slots.Count: > 0 } c) return "";
            if (marks.TryGetValue(c.Id, out var known)) return known;
            var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { c.FillHour, c.Slots, c.Rules, After = (object?)null });      // (After: as earlier versions wrote it)
            return marks[c.Id] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(json), 0, 6);
        }
        return Schedule.SegmentsFor(date).Select(p => new PlannedPiece(p.From, p.To, p.ClockId, p.OnTime, Mark(p.ClockId))).ToList();
    }

    /// <summary>When the clock next runs (<paramref name="now"/>, when it runs now); null when it has no time in the coming week.</summary>
    public DateTime? NextRun(Clock clock, DateTime now)
    {
        for (int d = 0; d <= 7; d++)
            foreach (var s in Schedule.SegmentsFor(now.Date.AddDays(d)))
                if (s.ClockId == clock.Id && now.Date.AddDays(d).AddMinutes(s.To) > now)
                    return now.Date.AddDays(d).AddMinutes(s.From) is var at && at > now ? at : now;
        return null;
    }

    /// <summary>The rules that apply while <paramref name="clock"/> runs: the program's rules for all clocks or this one, then the clock's own.</summary>
    public List<ClockRule> RulesFor(Clock clock)
        => Rules.Where(r => r.ClockId == null || r.ClockId == clock.Id).Concat(clock.Rules).ToList();

    /// <summary>Moves rules kept inside clocks (older versions) to the program's rule list. True when anything moved.</summary>
    public bool MoveClockRules()
    {
        bool moved = false;
        foreach (var c in Clocks)
        {
            foreach (var r in c.Rules) { r.ClockId = c.Id; Rules.Add(r); moved = true; }
            c.Rules.Clear();
        }
        // a rule for a clock that no longer exists does nothing: drop it (rather than let it cover every clock)
        if (Rules.RemoveAll(r => r.ClockId != null && FindClock(r.ClockId) == null) > 0) moved = true;
        return moved;
    }

    /// <summary>A separate copy (for creating a log in the background while the clocks can still be edited).</summary>
    public ProgramData Snapshot()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(this);
        return System.Text.Json.JsonSerializer.Deserialize<ProgramData>(json) ?? new ProgramData();
    }

    /// <summary>True when a clock line, its backup or a category rule names one of these categories.</summary>
    public bool Uses(IReadOnlySet<int> categories)
    {
        bool In(CategoryMatch? m) => m != null && m.Lists.Any(l => l.Ids.Any(categories.Contains));
        return Clocks.Any(c => c.Slots.Any(s => categories.Contains(s.CategoryId) || categories.Contains(s.BackupCategoryId) || In(s.Match) || In(s.BackupMatch)))
            || Rules.Concat(Clocks.SelectMany(c => c.Rules)).Any(r => categories.Contains(r.CategoryId) || categories.Contains(r.OtherCategoryId));
    }

    /// <summary>Plain-language problems that would make the clock produce nothing or odd results.</summary>
    public List<string> Validate(Clock clock, Func<int, string> categoryName, Func<int, bool>? categoryExists = null)
    {
        var problems = new List<string>();
        if (clock.Slots.Count == 0) problems.Add("The clock has no lines.");
        for (int i = 0; i < clock.Slots.Count; i++)
        {
            var s = clock.Slots[i];
            string n = $"Line {i + 1}";
            if (s.Type == SlotType.FromArtist && string.IsNullOrWhiteSpace(s.Artist)) problems.Add($"{n}: no artist chosen.");
            if ((s.Type == SlotType.SpecificTrack || s.Type == SlotType.Playlist) && !File.Exists(s.Path)) problems.Add($"{n}: file not found.");
            if (categoryExists != null)
            {
                var ids = new List<int>();
                if (s.Type == SlotType.FromCategory) ids.Add(s.CategoryId);
                ids.Add(s.BackupCategoryId);
                if (s.Type == SlotType.Matching && s.Match != null) ids.AddRange(s.Match.Lists.SelectMany(l => l.Ids));
                if (s.BackupMatch != null) ids.AddRange(s.BackupMatch.Lists.SelectMany(l => l.Ids));
                if (ids.Any(id => id != 0 && !categoryExists(id))) problems.Add($"{n}: uses a category that was deleted.");
            }
            if (s.Type == SlotType.Matching && s.Match is { } m)
            {
                if (m.Lists.Any(l => l.Mode != MatchMode.Any && l.Ids.Count == 0) || (m.FolderMode != MatchMode.Any && m.Folders.Count == 0))
                    problems.Add($"{n}: “{(m.Lists.Any(l => l.Mode == MatchMode.OneOf && l.Ids.Count == 0) || m.FolderMode == MatchMode.OneOf ? "One of" : "Not")}” " +
                                 "has nothing chosen, so it counts as “Any”. Press Choose…");
                foreach (var f in m.Folders.Where(f => m.FolderMode != MatchMode.Any && !Directory.Exists(f))) problems.Add($"{n}: the folder “{f}” is not found.");
            }
        }
        foreach (var r in RulesFor(clock))
        {
            if (r.Type == RuleType.NeverAfter && (r.CategoryId == 0 || r.OtherCategoryId == 0))
                problems.Add("A \"never after\" rule needs two categories.");
            if (r.Type == RuleType.MaxSameInARow && r.Count < 1)
                problems.Add($"A rule for {(r.CategoryId == 0 ? "all categories" : categoryName(r.CategoryId))} allows 0 songs in a row.");
        }
        if (clock.Slots.Count > 0 && clock.Slots.All(s => s.Type == SlotType.SpecificTrack && clock.FillHour))
            problems.Add("\"Repeat the lines\" plays the same chosen tracks again and again; add a line that picks from the database.");
        return problems;
    }
}
