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
    /// <summary>A track of the given kind that matches <see cref="ClockSlot.Match"/> (one condition per category list).</summary>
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

/// <summary>A programming template for one hour: an ordered list of slots plus selection rules.</summary>
public sealed class Clock
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "New clock";
    public string Color { get; set; } = "#3A4A63";
    /// <summary>Repeat the slot list until the hour is full. Off = play the slot list once.</summary>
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

/// <summary>Replaces the weekly clock for a range of hours on one date ("specific dates override weekdays").</summary>
public sealed class DateOverride
{
    public DateTime Date { get; set; } = DateTime.Today;
    public int FromHour { get; set; }
    /// <summary>Exclusive end hour, 1–24.</summary>
    public int ToHour { get; set; } = 24;
    /// <summary>null = no programming at all in this range.</summary>
    public Guid? ClockId { get; set; }
}

/// <summary>Which clock runs in which hour: a 7 × 24 weekly grid plus date overrides.</summary>
public sealed class ProgramSchedule
{
    public Guid?[] Weekly { get; set; } = new Guid?[7 * 24];
    public List<DateOverride> Overrides { get; set; } = new();

    public static int DayIndex(DayOfWeek d) => ((int)d + 6) % 7;   // Monday = 0

    public Guid? Get(int dayIndex, int hour) => Weekly[dayIndex * 24 + hour];
    public void Set(int dayIndex, int hour, Guid? clockId) => Weekly[dayIndex * 24 + hour] = clockId;

    public Guid? ClockIdFor(DateTime date, int hour)
    {
        // later overrides win
        for (int i = Overrides.Count - 1; i >= 0; i--)
        {
            var o = Overrides[i];
            if (o.Date.Date == date.Date && hour >= o.FromHour && hour < o.ToHour) return o.ClockId;
        }
        return Get(DayIndex(date.DayOfWeek), hour);
    }

    public void RemoveClock(Guid id)
    {
        for (int i = 0; i < Weekly.Length; i++) if (Weekly[i] == id) Weekly[i] = null;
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

    public Clock? FindClock(Guid? id) => id == null ? null : Clocks.FirstOrDefault(c => c.Id == id);
    public Clock? ClockFor(DateTime date, int hour) => FindClock(Schedule.ClockIdFor(date, hour));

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

    /// <summary>Plain-language problems that would make the clock produce nothing or odd results.</summary>
    public List<string> Validate(Clock clock, Func<int, string> categoryName, Func<int, bool>? categoryExists = null)
    {
        var problems = new List<string>();
        if (clock.Slots.Count == 0) problems.Add("The clock has no slots.");
        for (int i = 0; i < clock.Slots.Count; i++)
        {
            var s = clock.Slots[i];
            string n = $"Slot {i + 1}";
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
        }
        foreach (var r in RulesFor(clock))
        {
            if (r.Type == RuleType.NeverAfter && (r.CategoryId == 0 || r.OtherCategoryId == 0))
                problems.Add("A \"never after\" rule needs two categories.");
            if (r.Type == RuleType.MaxSameInARow && r.Count < 1)
                problems.Add($"A rule for {(r.CategoryId == 0 ? "all categories" : categoryName(r.CategoryId))} allows 0 songs in a row.");
        }
        if (clock.Slots.Count > 0 && clock.Slots.All(s => s.Type == SlotType.SpecificTrack && clock.FillHour))
            problems.Add("\"Fill the hour\" repeats the same specific tracks; add a slot that picks from a category.");
        return problems;
    }
}
