using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>
/// Turns clocks + the weekly schedule + the music library into a final <see cref="DayLog"/>.
///
/// For every slot of every hour it builds a pool of candidate tracks, removes the ones that would break a rule
/// (track repetition, artist and linked-artist separation, next-day same-time separation, availability,
/// time-slot blocking, the clock's category rules), then takes the track that has rested the longest.
/// If nothing is left it follows the line's <see cref="WhenNoneFits"/>: relax the rules one at a time and/or use the
/// line's backup, and reports it in the problems log. Unbreakable rules are never relaxed.
/// </summary>
public sealed class AutoScheduler
{
    /// <summary>Rules are relaxed in this order when a slot would otherwise stay empty.</summary>
    private enum Relax { None = 0, NextDay = 1, Artist = 2, CategoryRules = 3, TrackRepeat = 4 }

    private readonly LibraryService _lib;
    private readonly ProgramData _program;
    private readonly Random _rng;
    private readonly double _overlapSeconds;

    public AutoScheduler(LibraryService lib, ProgramData program, Random? rng = null, double overlapSeconds = 0)
    {
        _lib = lib;
        _program = program;
        _rng = rng ?? new Random();
        _overlapSeconds = Math.Max(0, overlapSeconds);
    }

    private sealed record Planned(string Path, string Artist, DateTime Start, TrackKind Kind, int[] Cats);

    /// <summary>Where a line takes its tracks from: a kind, plus one category, an artist or a match of the lists.</summary>
    private sealed record Source(TrackKind Kind, int CategoryId, string Artist, CategoryMatch? Match)
    {
        public string Key => $"{(int)Kind}|{CategoryId}|{Artist.ToLowerInvariant()}|" +
                             (Match == null ? "" : string.Join(";", Match.Lists.Where(l => l.Mode != MatchMode.Any && l.Ids.Count > 0)
                                 .OrderBy(l => l.List).Select(l => $"{l.List}{l.Mode}{string.Join(",", l.Ids.OrderBy(i => i))}")));
    }

    private sealed class Run
    {
        public required DayLog Log { get; init; }
        public required AutoProgramSettings S { get; init; }
        public List<Planned> Plan { get; } = new();
        public Dictionary<string, DateTime> PlanLastByPath { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, DateTime> PlanLastByArtist { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<DateTime>> HistByPath { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<DateTime>> HistByArtist { get; } = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyDictionary<string, HashSet<string>> Links { get; set; } = new Dictionary<string, HashSet<string>>();
        public Dictionary<(int Category, TrackKind Kind), double> AutoRepHours { get; } = new();
        public Dictionary<int, string> CategoryNames { get; } = new();
        public Dictionary<int, int> CategoryLists { get; } = new();
        public IReadOnlyDictionary<string, int[]> CatsByPath { get; set; } = new Dictionary<string, int[]>();
        public Dictionary<string, IReadOnlyList<LibraryTrack>> Pools { get; } = new();
        public Dictionary<Guid, List<ClockRule>> Rules { get; } = new();
        public int Counter;
    }

    // ================================================================== public API

    /// <summary>
    /// Compile the log for <paramref name="date"/>, starting at <paramref name="fromHour"/>.
    /// With <paramref name="keepBefore"/> the tracks of that earlier log that start before <paramref name="fromHour"/> are kept
    /// (and count for repetition and separation), so a day can be re-created from the current hour on.
    /// </summary>
    /// <param name="stillToPlay">Tracks of the days before that are planned but have not played yet (tomorrow's log made today): they
    /// count for repetition and separation as if they had.</param>
    public DayLog CreateDay(DateTime date, int fromHour = 0, DayLog? keepBefore = null, IEnumerable<LogEntry>? stillToPlay = null)
    {
        date = date.Date;
        fromHour = Math.Clamp(fromHour, 0, 23);
        var s = _program.Settings;
        var log = new DayLog { Date = date, CreatedAt = DateTime.Now };
        var run = new Run { Log = log, S = s };
        Prepare(run, date, stillToPlay);

        DateTime cursor = date.AddHours(fromHour);
        if (keepBefore != null && fromHour > 0)
        {
            foreach (var e in keepBefore.Entries.Where(e => e.PlannedStart < cursor).OrderBy(e => e.Seq))
            {
                log.Entries.Add(e);
                Register(run, e, e.PlannedStart);
                run.Counter = Math.Max(run.Counter, e.Seq);
            }
            log.Creation.Add($"00:00 to {fromHour:00}:00  kept {log.Entries.Count} tracks from the earlier log");
            var last = log.Entries.LastOrDefault();
            if (last != null)
            {
                var resume = last.PlannedEnd.AddSeconds(-_overlapSeconds);
                if (resume > cursor) cursor = resume;     // the last kept track overruns into the new hour
            }
        }
        DateTime? gapFrom = null;      // the previous clock ended before its hour was over
        for (int hour = fromHour; hour < 24; hour++)
        {
            var clock = _program.ClockFor(date, hour);
            DateTime hourStart = date.AddHours(hour);
            DateTime hourEnd = hourStart.AddHours(1);
            if (clock == null)
            {
                log.Problems.Add($"{hour:00}:00 has no clock, so nothing is scheduled for that hour.");
                log.Creation.Add($"{hour:00}:00  no clock assigned");
                if (cursor < hourEnd) cursor = hourEnd;
                gapFrom = null;
                continue;
            }
            if (clock.Slots.Count == 0)
            {
                log.Problems.Add($"{hour:00}:00 uses clock \"{clock.Name}\", which has no slots.");
                if (cursor < hourEnd) cursor = hourEnd;
                gapFrom = null;
                continue;
            }

            // Each hour starts at the top of the hour. If the last clock ended early that leaves a gap, which we report.
            if (cursor < hourStart)
            {
                if (gapFrom != null)
                    log.Problems.Add($"{gapFrom:HH:mm:ss} to {hourStart:HH:mm}: nothing is scheduled (the previous clock ended early; use \"fill the hour\" to avoid this).");
                cursor = hourStart;
            }
            gapFrom = null;

            int before = log.Entries.Count;
            DateTime started = cursor;
            cursor = FillHour(run, clock, hour, cursor, hourEnd);
            if (cursor < hourEnd) gapFrom = cursor;
            var added = log.Entries.Skip(before).ToList();
            log.Creation.Add($"{hour:00}:00  {clock.Name}: {added.Count} tracks, {FormatLength(TimeSpan.FromSeconds(added.Sum(e => e.DurationSeconds)))}" +
                             (started < hourStart ? $" (started {started:HH:mm:ss})" : ""));
        }
        return log;
    }

    // ================================================================== preparation

    private void Prepare(Run run, DateTime date, IEnumerable<LogEntry>? stillToPlay = null)
    {
        var s = run.S;
        foreach (var c in _lib.GetCategories())
        {
            run.CategoryNames[c.Id] = c.Name;
            run.CategoryLists[c.Id] = c.List;
        }
        run.CatsByPath = _lib.GetAllCategorySets();

        // history: far enough back to cover next-day separation, the artist window at midnight, the automatic rest (up to 48 hours)
        // and the longest rest a track asks for ("7 days")
        long restDays = Math.Min((_lib.LongestRestHours() + 23) / 24, 3660);
        var from = date.AddDays(-Math.Max(Math.Max(s.NextDaySeparationDays, 2), restDays) - 1);
        foreach (var p in _lib.GetPlays(from, date.AddDays(1)))
        {
            Add(run.HistByPath, p.Path, p.PlayedAt);
            if (!string.IsNullOrEmpty(p.Artist)) Add(run.HistByArtist, p.Artist, p.PlayedAt);
        }
        foreach (var e in (stillToPlay ?? Enumerable.Empty<LogEntry>()).OrderBy(e => e.PlannedStart))
        {
            Add(run.HistByPath, e.Path, e.PlannedStart);
            if (!string.IsNullOrEmpty(e.Artist)) Add(run.HistByArtist, e.Artist, e.PlannedStart);
        }
        run.Links = _lib.GetAllLinks();

        foreach (var st in _lib.GetCategoryStats())
        {
            double hours = st.TotalSeconds / 3600.0 * s.AutoSeparationFactor;
            run.AutoRepHours[(st.CategoryId, st.Kind)] = Math.Clamp(hours, 0.5, 48);
        }

        static void Add(Dictionary<string, List<DateTime>> map, string key, DateTime t)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = new List<DateTime>();
            list.Add(t);   // GetPlays returns oldest first
        }
    }

    // ================================================================== hour / slot

    private DateTime FillHour(Run run, Clock clock, int hour, DateTime cursor, DateTime hourEnd)
    {
        int produced = 0;
        for (int pass = 0; pass < 500; pass++)
        {
            int passStart = run.Log.Entries.Count;
            foreach (var slot in clock.Slots)
            {
                foreach (var entry in ResolveSlot(run, clock, slot, hour, cursor))
                {
                    entry.Seq = ++run.Counter;
                    entry.PlannedStart = cursor;
                    run.Log.Entries.Add(entry);
                    Register(run, entry, cursor);
                    cursor = cursor.AddSeconds(Math.Max(1, entry.DurationSeconds - _overlapSeconds));
                    produced++;
                }
                if (clock.FillHour && cursor >= hourEnd) return cursor;
            }

            if (!clock.FillHour) return cursor;
            if (run.Log.Entries.Count == passStart)
            {
                run.Log.Problems.Add($"{hour:00}:00 clock \"{clock.Name}\": no slot could be filled, the hour stays short.");
                return cursor;
            }
            if (cursor >= hourEnd) return cursor;
        }
        return cursor;
    }

    private static void Register(Run run, LogEntry e, DateTime at)
    {
        var cats = run.CatsByPath.TryGetValue(e.Path, out var known) ? known : e.CategoryId != 0 ? new[] { e.CategoryId } : Array.Empty<int>();
        run.Plan.Add(new Planned(e.Path, e.Artist, at, e.Kind, cats));
        run.PlanLastByPath[e.Path] = at;
        if (!string.IsNullOrEmpty(e.Artist)) run.PlanLastByArtist[e.Artist] = at;
    }

    private IEnumerable<LogEntry> ResolveSlot(Run run, Clock clock, ClockSlot slot, int hour, DateTime cursor)
    {
        switch (slot.Type)
        {
            case SlotType.SpecificTrack:
            {
                var e = EntryFromPath(run, slot.Path, clock, hour, slot.Kind);
                if (e == null) run.Log.Problems.Add($"{hour:00}:00 clock \"{clock.Name}\": file not found: {slot.Path}");
                else yield return e;
                yield break;
            }
            case SlotType.Playlist:
            {
                if (!File.Exists(slot.Path))
                {
                    run.Log.Problems.Add($"{hour:00}:00 clock \"{clock.Name}\": playlist not found: {slot.Path}");
                    yield break;
                }
                foreach (var p in M3uPlaylist.Read(slot.Path))
                {
                    var e = EntryFromPath(run, p, clock, hour, slot.Kind);
                    if (e != null) yield return e;
                }
                yield break;
            }
        }

        var main = slot.Type switch
        {
            SlotType.AnyTrack => new Source(slot.Kind, 0, "", null),
            SlotType.FromArtist => new Source(slot.Kind, 0, slot.Artist, null),
            SlotType.Matching => new Source(slot.Kind, 0, "", slot.Match),
            _ => new Source(slot.Kind, slot.CategoryId, "", null)
        };
        Source? backup = slot.BackupMatch != null ? new Source(slot.Kind, 0, "", slot.BackupMatch)
                       : slot.BackupCategoryId != 0 ? new Source(slot.Kind, slot.BackupCategoryId, "", null)
                       : null;

        LogEntry? picked = null;
        bool usedBackup = false;
        LogEntry? Main(Relax from, Relax to) => Pick(run, clock, slot, main, hour, cursor, from, to);
        LogEntry? Backup(Relax from, Relax to)
        {
            if (backup == null) return null;
            var e = Pick(run, clock, slot, backup, hour, cursor, from, to);
            if (e != null) usedBackup = true;
            return e;
        }
        switch (slot.WhenNoneFits)
        {
            case WhenNoneFits.BackupThenRelax:
                picked = Main(Relax.None, Relax.None) ?? Backup(Relax.None, Relax.None)
                      ?? Main(Relax.NextDay, Relax.TrackRepeat) ?? Backup(Relax.NextDay, Relax.TrackRepeat);
                break;
            case WhenNoneFits.NeverRelax:
                picked = Main(Relax.None, Relax.None) ?? Backup(Relax.None, Relax.None);
                break;
            default:
                picked = Main(Relax.None, Relax.TrackRepeat) ?? Backup(Relax.None, Relax.TrackRepeat);
                break;
        }
        if (picked != null && usedBackup)
            run.Log.Problems.Add(slot.BackupMatch != null
                ? $"{hour:00}:00 {Describe(run, slot)}: nothing was available, used the backup ({DescribeMatch(run, slot.Kind, slot.BackupMatch)})."
                : $"{hour:00}:00 {Describe(run, slot)}: nothing was available, used backup category \"{CategoryName(run, slot.BackupCategoryId)}\".");
        if (picked == null)
        {
            run.Log.Problems.Add($"{hour:00}:00 {Describe(run, slot)}: no track could be found for this slot.");
            yield break;
        }
        yield return picked;
    }

    private LogEntry? EntryFromPath(Run run, string path, Clock clock, int hour, TrackKind kind)
    {
        if (!File.Exists(path)) return null;
        var lt = _lib.Get(path);
        TrackInfo info = lt ?? TrackInfo.Read(path);
        return MakeEntry(run, info, lt?.Kind ?? kind, lt?.CategoryId ?? 0, clock, hour, relaxed: false, lt?.CategoryIds);
    }

    private LogEntry MakeEntry(Run run, TrackInfo t, TrackKind kind, int categoryId, Clock clock, int hour, bool relaxed, IReadOnlyList<int>? cats = null)
    {
        string category = cats is { Count: > 1 }
            ? string.Join(" · ", cats.Select(id => CategoryName(run, id)).Where(n => n.Length > 0))
            : CategoryName(run, categoryId);
        double secs = t.Duration.TotalSeconds;
        if (secs <= 0) secs = 180;     // unknown length: assume a typical song so the hour still fills
        return new LogEntry
        {
            Hour = hour,
            Path = t.Path,
            Title = t.Title,
            Artist = t.Artist,
            Kind = kind,
            CategoryId = categoryId,
            Category = category,
            DurationSeconds = secs,
            ClockName = clock.Name,
            Relaxed = relaxed
        };
    }

    // ================================================================== candidate selection

    private IReadOnlyList<LibraryTrack> Pool(Run run, Source src)
    {
        if (run.Pools.TryGetValue(src.Key, out var pool)) return pool;
        if (src.Match is { IsAny: false } m)
        {
            var all = Pool(run, src with { Match = null });
            pool = all.Where(t => m.Matches(t.CategoryIds)).ToList();
        }
        else pool = _lib.GetCandidates(src.Kind, src.CategoryId, string.IsNullOrEmpty(src.Artist) ? null : src.Artist);
        run.Pools[src.Key] = pool;
        return pool;
    }

    private List<ClockRule> RulesOf(Run run, Clock clock)
    {
        if (!run.Rules.TryGetValue(clock.Id, out var rules)) run.Rules[clock.Id] = rules = _program.RulesFor(clock);
        return rules;
    }

    private LogEntry? Pick(Run run, Clock clock, ClockSlot slot, Source src, int hour, DateTime cursor, Relax from, Relax to)
    {
        var pool = Pool(run, src);
        if (pool.Count == 0) return null;
        var rules = RulesOf(run, clock);

        foreach (Relax level in Enum.GetValues<Relax>())
        {
            if (level < from || level > to) continue;
            var ok = new List<LibraryTrack>();
            foreach (var t in pool)
                if (Passes(run, rules, t, cursor, level)) ok.Add(t);
            if (ok.Count == 0) continue;

            var ordered = ok
                .OrderBy(t => LastPlayedBefore(run, t, cursor) ?? DateTime.MinValue)
                .ThenBy(t => t.ShuffleKey)
                .ToList();
            int window = Math.Min(Math.Max(run.S.SelectionRandomness, 0), ordered.Count);
            var chosen = window > 1 ? ordered[_rng.Next(window)] : ordered[0];

            if (level != Relax.None)
                run.Log.Problems.Add($"{hour:00}:{cursor.Minute:00} {Describe(run, slot)}: \"{chosen.Artist} - {chosen.Title}\" was placed by relaxing {DescribeRelax(level)}.");
            return MakeEntry(run, chosen, chosen.Kind, chosen.CategoryId, clock, hour, relaxed: level != Relax.None, chosen.CategoryIds);
        }
        return null;
    }

    /// <summary>
    /// For the clock line editor: how many tracks of the kind match, and how many of those could play at <paramref name="at"/>
    /// (the others are resting, blocked, out of their dates or kept apart from their artist).
    /// </summary>
    public (int Matching, int Free) CountCandidates(TrackKind kind, CategoryMatch? match, DateTime at, int categoryId = 0, string? artist = null)
    {
        var run = new Run { Log = new DayLog { Date = at.Date, CreatedAt = DateTime.Now }, S = _program.Settings };
        Prepare(run, at.Date);
        var pool = Pool(run, new Source(kind, categoryId, artist ?? "", match));
        var noRules = new List<ClockRule>();
        return (pool.Count, pool.Count(t => Passes(run, noRules, t, at, Relax.None)));
    }

    private bool Passes(Run run, IReadOnlyList<ClockRule> rules, LibraryTrack t, DateTime cursor, Relax relaxed)
    {
        // never relaxed: the track simply may not play now
        if (!t.Enabled || !t.AutoPick || !t.IsAvailableOn(cursor) || t.IsBlockedAt(cursor)) return false;

        var last = LastPlayedBefore(run, t, cursor);

        if (relaxed < Relax.TrackRepeat && last != null)
        {
            double needHours = RepeatHours(run, t);
            if ((cursor - last.Value).TotalHours < needHours) return false;
        }

        if (relaxed < Relax.NextDay && run.S.NextDaySeparationDays > 0 && run.HistByPath.TryGetValue(t.Path, out var plays))
        {
            var window = TimeSpan.FromMinutes(run.S.NextDayWindowMinutes);
            for (int d = 1; d <= run.S.NextDaySeparationDays; d++)
            {
                var center = cursor.AddDays(-d);
                if (plays.Any(p => p >= center - window && p <= center + window)) return false;
            }
        }

        if (relaxed < Relax.Artist && !string.IsNullOrWhiteSpace(t.Artist))
        {
            var lastArtist = LastArtistPlay(run, t.Artist, cursor);
            if (lastArtist != null && (cursor - lastArtist.Value).TotalMinutes < run.S.ArtistSeparationMinutes) return false;

            if (run.Links.TryGetValue(t.Artist, out var linked))
                foreach (var other in linked)
                {
                    var lastLinked = LastArtistPlay(run, other, cursor);
                    if (lastLinked != null && (cursor - lastLinked.Value).TotalMinutes < run.S.LinkedArtistSeparationMinutes) return false;
                }
        }

        if (t.Kind == TrackKind.Song && rules.Count > 0 && !SatisfiesRules(run, rules, t, onlyUnbreakable: relaxed >= Relax.CategoryRules)) return false;
        return true;
    }

    private static DateTime? LastPlayedBefore(Run run, LibraryTrack t, DateTime cursor)
    {
        DateTime? best = null;
        if (run.PlanLastByPath.TryGetValue(t.Path, out var planned)) best = planned;
        if (run.HistByPath.TryGetValue(t.Path, out var list))
        {
            var h = LastBefore(list, cursor);
            if (h != null && (best == null || h > best)) best = h;
        }
        return best;
    }

    private static DateTime? LastArtistPlay(Run run, string artist, DateTime cursor)
    {
        DateTime? best = null;
        if (run.PlanLastByArtist.TryGetValue(artist, out var planned)) best = planned;
        if (run.HistByArtist.TryGetValue(artist, out var list))
        {
            var h = LastBefore(list, cursor);
            if (h != null && (best == null || h > best)) best = h;
        }
        return best;
    }

    /// <summary>Latest time in a sorted list that is strictly before <paramref name="t"/>.</summary>
    private static DateTime? LastBefore(List<DateTime> sorted, DateTime t)
    {
        int lo = 0, hi = sorted.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (sorted[mid] < t) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return found < 0 ? null : sorted[found];
    }

    private static double RepeatHours(Run run, LibraryTrack t)
    {
        double own = t.RepeatHours + 24.0 * t.RepeatDays;
        if (own > 0) return own;
        return run.AutoRepHours.TryGetValue((t.CategoryId, t.Kind), out var auto) ? auto : 2.0;
    }

    /// <summary>
    /// The category rules, for a song that would play next. A track counts for every category it has.
    /// "In a row" counts the songs just before that share the category; jingles, sweepers and voice tracks
    /// in between are skipped, unless the rule says a jingle breaks the run.
    /// </summary>
    private static bool SatisfiesRules(Run run, IReadOnlyList<ClockRule> rules, LibraryTrack t, bool onlyUnbreakable)
    {
        IReadOnlyCollection<int> cats = t.CategoryIds.Count > 0 ? t.CategoryIds : t.CategoryId != 0 ? new[] { t.CategoryId } : Array.Empty<int>();
        if (cats.Count == 0) return true;

        foreach (var rule in rules)
        {
            if (onlyUnbreakable && !rule.Unbreakable) continue;
            switch (rule.Type)
            {
                case RuleType.MaxSameInARow:
                {
                    int max = Math.Max(1, rule.Count);
                    var targets = rule.CategoryId != 0
                        ? (cats.Contains(rule.CategoryId) ? new[] { rule.CategoryId } : Array.Empty<int>())
                        : cats.Where(id => !run.CategoryLists.TryGetValue(id, out var list) || list == 1).ToArray();
                    foreach (var cat in targets)
                        if (RunLength(run, cat, rule.JingleCancels) >= max) return false;
                    break;
                }
                case RuleType.NeverAfter:
                    if (rule.CategoryId == 0 || !cats.Contains(rule.CategoryId)) break;
                    var prev = PreviousSong(run, rule.JingleCancels);
                    if (prev != null && prev.Cats.Contains(rule.OtherCategoryId)) return false;
                    break;
            }
        }
        return true;
    }

    /// <summary>How many songs just before now have the category (newest first, stopping at the first that has not).</summary>
    private static int RunLength(Run run, int category, bool jingleBreaks)
    {
        int n = 0;
        for (int i = run.Plan.Count - 1; i >= 0; i--)
        {
            var p = run.Plan[i];
            if (p.Kind != TrackKind.Song)
            {
                if (jingleBreaks) break;
                continue;
            }
            if (!p.Cats.Contains(category)) break;
            n++;
        }
        return n;
    }

    /// <summary>The song just before now; null when there is none, or a jingle stands between and breaks the rule.</summary>
    private static Planned? PreviousSong(Run run, bool jingleBreaks)
    {
        for (int i = run.Plan.Count - 1; i >= 0; i--)
        {
            var p = run.Plan[i];
            if (p.Kind == TrackKind.Song) return p;
            if (jingleBreaks) return null;
        }
        return null;
    }

    // ================================================================== text helpers

    private static string CategoryName(Run run, int id)
        => id == 0 ? "" : run.CategoryNames.TryGetValue(id, out var n) ? n : $"#{id}";

    private static string Describe(Run run, ClockSlot s) => s.Type switch
    {
        SlotType.FromArtist => $"{s.Kind} by {s.Artist}",
        SlotType.AnyTrack => $"any {s.Kind}",
        SlotType.FromCategory => $"{s.Kind} from \"{(s.CategoryId == 0 ? "any category" : CategoryName(run, s.CategoryId))}\"",
        SlotType.Matching => DescribeMatch(run, s.Kind, s.Match),
        _ => s.Type.ToString()
    };

    private static string DescribeMatch(Run run, TrackKind kind, CategoryMatch? m)
    {
        if (m == null || m.IsAny) return $"any {kind}";
        var parts = m.Lists.Where(l => l.Mode != MatchMode.Any && l.Ids.Count > 0)
            .Select(l => (l.Mode == MatchMode.Not ? "not " : "") + string.Join(" or ", l.Ids.Select(id => CategoryName(run, id))));
        return $"{kind} ({string.Join("; ", parts)})";
    }

    private static string DescribeRelax(Relax r) => r switch
    {
        Relax.NextDay => "the next-day same-time separation",
        Relax.Artist => "the artist separation",
        Relax.CategoryRules => "the clock's category rules",
        Relax.TrackRepeat => "the track's least-repetition time",
        _ => "nothing"
    };

    private static string FormatLength(TimeSpan t)
        => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : t.ToString(@"m\:ss");
}
