using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>
/// Turns clocks + the weekly schedule + the music library into a final <see cref="DayLog"/>.
///
/// The day goes piece by piece: the hours of the week, and the programs with their own times (<see cref="ProgramSchedule.SegmentsFor"/>).
/// For every slot of every piece it builds a pool of candidate tracks, removes the ones that would break a rule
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

    /// <param name="Cats">The track's categories, with every category above them.</param>
    private sealed record Planned(string Path, string Artist, DateTime Start, TrackKind Kind, int[] Cats);

    /// <summary>Where a line takes its tracks from: a kind, plus one category, an artist or a match of the lists.</summary>
    private sealed record Source(TrackKind Kind, int CategoryId, string Artist, CategoryMatch? Match)
    {
        public string Key => $"{(int)Kind}|{CategoryId}|{Artist.ToLowerInvariant()}|" +
                             (Match == null ? "" : string.Join(";", Match.Lists.Where(l => l.Mode != MatchMode.Any && l.Ids.Count > 0)
                                 .OrderBy(l => l.List).Select(l => $"{l.List}{l.Mode}{string.Join(",", l.Ids.OrderBy(i => i))}")) +
                                 (Match.FolderMode == MatchMode.Any || Match.Folders.Count == 0 ? "" : $";{Match.FolderMode}{string.Join("|", Match.Folders).ToLowerInvariant()}"));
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
        public CategoryTree Tree { get; set; } = new(Array.Empty<Category>());
        public Dictionary<int, int> CategoryLists { get; } = new();
        public IReadOnlyDictionary<string, int[]> CatsByPath { get; set; } = new Dictionary<string, int[]>();
        public Dictionary<string, IReadOnlyList<LibraryTrack>> Pools { get; } = new();
        public Dictionary<Guid, List<ClockRule>> Rules { get; } = new();
        public int Counter;
        /// <summary>The songs should end about here: a program ends, or one that is exactly on time starts (null: no matter).</summary>
        public DateTime? Fit;
    }

    /// <summary>How far a clock has come: an hour that a program interrupts goes on with its next line.</summary>
    private sealed class Place
    {
        public int Line;
        /// <summary>Tracks already taken from the playlist of that line.</summary>
        public int Track;
    }

    /// <summary>With less time than this left before a fixed end, no further song is started.</summary>
    public const double TailSeconds = 10;

    // ================================================================== public API

    /// <summary>
    /// Compile the log for <paramref name="date"/>, starting at <paramref name="fromHour"/> (or, when a program with its own times runs
    /// at that moment, at its start). With <paramref name="keepBefore"/> the tracks of that earlier log that start before it are kept
    /// (and count for repetition and separation), so a day can be re-created from the current hour on.
    /// </summary>
    /// <param name="stillToPlay">Tracks of the days before that are planned but have not played yet (tomorrow's log made today): they
    /// count for repetition and separation as if they had.</param>
    public DayLog CreateDay(DateTime date, int fromHour = 0, DayLog? keepBefore = null, IEnumerable<LogEntry>? stillToPlay = null)
    {
        int from = Math.Clamp(fromHour, 0, 23) * 60;
        if (_program.Schedule.SegmentsFor(date.Date).FirstOrDefault(p => p.Timed && p.From < from && p.To > from) is { } running) from = running.From;
        return CreateDayFrom(date, from, keepBefore, stillToPlay);
    }

    /// <summary>The same from any minute of the day; a clock that runs at that moment starts there with its first line.</summary>
    public DayLog CreateDayFrom(DateTime date, int from, DayLog? keepBefore = null, IEnumerable<LogEntry>? stillToPlay = null)
    {
        date = date.Date;
        var s = _program.Settings;
        var log = new DayLog { Date = date, CreatedAt = DateTime.Now, Plan = _program.PlanOf(date), ClocksOnly = true };
        var run = new Run { Log = log, S = s };
        Prepare(run, date, stillToPlay);

        var pieces = _program.Schedule.SegmentsFor(date).Select(p => p.From < from && p.To > from ? p with { From = from, OnTime = false, Whole = false } : p)
            .Select(p => (P: p, Clock: _program.FindClock(p.ClockId))).ToList();
        // (a day log has only the times that were given a clock; the default folder plays between them, chosen while AUTO is on: AddFolderSongs)
        bool folder = s.DefaultFolders is { Count: > 0 };
        bool OnTime(int i) => pieces[i].P.OnTime && pieces[i].Clock is { Slots.Count: > 0 };

        DateTime cursor = date.AddMinutes(from);
        if (keepBefore != null && from > 0)
        {
            foreach (var e in keepBefore.Entries.Where(e => e.PlannedStart < cursor).OrderBy(e => e.Seq))
            {
                log.Entries.Add(e);
                Register(run, e, e.PlannedStart);
                run.Counter = Math.Max(run.Counter, e.Seq);
            }
            log.Creation.Add($"00:00 to {DayTime.Text(from)}  kept {log.Entries.Count} tracks from the earlier log");
            var last = log.Entries.LastOrDefault();
            if (last != null)
            {
                if (last.CutAt >= cursor) last.CutAt = null;      // (what comes now decides again whether it is cut)
                var resume = last.PlannedEnd.AddSeconds(-_overlapSeconds);
                if (resume > cursor) cursor = resume;     // the last kept track overruns into the new hour
            }
        }
        DateTime? gapFrom = null;      // the previous clock ended before its time was over
        int? emptyFrom = null;         // no clock from here on
        void NoClockUntil(int minute)
        {
            if (emptyFrom is { } f) log.Creation.Add($"{DayTime.Text(f)} to {DayTime.Text(minute)}  no clock{(folder ? " (while AUTO is on, the default folder plays)" : "")}");
            emptyFrom = null;
        }
        var places = new Dictionary<string, Place>();
        for (int i = 0; i < pieces.Count; i++)
        {
            var (piece, clock) = pieces[i];
            if (piece.From < from) continue;
            DateTime start = date.AddMinutes(piece.From);
            DateTime end = date.AddMinutes(piece.To);
            string at = DayTime.Text(piece.From);
            string span = piece.Whole ? at : $"{at} to {DayTime.Text(piece.To)}";
            if (clock == null)
            {
                emptyFrom ??= piece.From;
                if (cursor < end) cursor = end;
                gapFrom = null;
                continue;
            }
            NoClockUntil(piece.From);
            if (clock.Slots.Count == 0)
            {
                log.Problems.Add($"{at} uses clock \"{clock.Name}\", which has no lines.");
                if (cursor < end) cursor = end;
                gapFrom = null;
                continue;
            }

            // Each piece starts at its time. If the last clock ended early that leaves a gap, which we report.
            if (cursor < start)
            {
                if (gapFrom != null && !folder)
                    log.Problems.Add($"{gapFrom:HH:mm:ss} to {start:HH:mm}: nothing is scheduled (the previous clock ended early; use \"fill the hour\" to avoid this).");
                cursor = start;
            }
            gapFrom = null;

            // Exactly on time: the song before it fades out at its start. Otherwise it starts when that song ends.
            DateTime songEnds = cursor;
            var songBefore = log.Entries.LastOrDefault();
            if (OnTime(i)) cursor = start;

            // nothing starts after a program's end, after the start of one that is exactly on time, or while a program interrupts this hour
            bool goesOn = pieces.Skip(i + 1).Any(p => p.P.Key == piece.Key);
            DateTime? stop = piece.Timed || goesOn ? end : null;
            for (int n = i + 1; n < pieces.Count; n++)
            {
                if (!OnTime(n)) continue;
                var next = date.AddMinutes(pieces[n].P.From);
                if (stop == null || next < stop) stop = next;
                break;
            }

            if (!places.TryGetValue(piece.Key, out var place)) places[piece.Key] = place = new Place();
            int before = log.Entries.Count;
            cursor = FillPiece(run, clock, clock.Slots, piece, place, cursor, end, stop);
            var added = log.Entries.Skip(before).ToList();
            if (OnTime(i))
            {
                if (added.Count > 0)
                {
                    added[0].OnTime = true;
                    if (songEnds > start && songBefore != null) songBefore.CutAt = start;
                }
                else if (cursor < songEnds) cursor = songEnds;
            }
            if (cursor < end && (stop is not { } close || cursor < close.AddSeconds(-TailSeconds))) gapFrom = cursor;
            log.Creation.Add($"{span}  {clock.Name}: {added.Count} tracks, {FormatLength(TimeSpan.FromSeconds(added.Sum(e => e.DurationSeconds)))}" +
                             (OnTime(i) ? " (exactly on time)" : ""));
            int left = clock.Slots.Count - place.Line;
            if (!clock.FillHour && !goesOn && left > 0)
                log.Problems.Add($"{span} clock \"{clock.Name}\": the time was over before its last {(left == 1 ? "line" : $"{left} lines")}.");
        }
        NoClockUntil(DayTime.Day);
        return log;
    }

    /// <summary>
    /// The day as AUTO plays it: the day log, and songs of the default folder wherever it has nothing (no clock, or a clock that has played
    /// all it had). This is chosen while AUTO is on and never saved. The day log itself when no default folder is chosen or it is empty
    /// (<see cref="FolderProblem"/>).
    /// </summary>
    /// <param name="from">What is before this stays as it is.</param>
    /// <param name="before">What AUTO followed until then, with its folder songs (null: the day log).</param>
    /// <param name="stillToPlay">Tracks of the day before that have not played yet.</param>
    public DayLog AddFolderSongs(DayLog log, DateTime from, IEnumerable<LogEntry>? before = null, IEnumerable<LogEntry>? stillToPlay = null)
    {
        FolderProblem = "";
        if (_program.Settings.DefaultFolders is not { Count: > 0 }) return log;
        var live = new DayLog { Date = log.Date, CreatedAt = log.CreatedAt, Plan = log.Plan, Creation = log.Creation };
        var run = new Run { Log = live, S = _program.Settings };
        Prepare(run, log.Date, stillToPlay);
        if (Fallback(run) is not { } folder)
        {
            FolderProblem = live.Problems.LastOrDefault() ?? "";
            return log;
        }
        var match = new Source(folder.Slots[0].Kind, 0, "", folder.Slots[0].Match);
        double rest = RestFor(run, Pool(run, match).Sum(t => t.Duration.TotalSeconds));
        live.Entries.AddRange((before ?? log.Entries).Where(e => e.PlannedStart < from).OrderBy(e => e.PlannedStart));
        var ahead = log.Entries.Where(e => e.PlannedStart >= from).OrderBy(e => e.PlannedStart).ToList();
        var pieces = _program.Schedule.SegmentsFor(log.Date);
        DateTime day = log.Date.Date.AddDays(1), cursor = from;
        void After(LogEntry e) { if (e.PlannedEnd.AddSeconds(-_overlapSeconds) is var end && end > cursor) cursor = end; }
        if (live.Entries.LastOrDefault() is { } last) After(last);
        for (int i = 0; i <= ahead.Count; i++)
        {
            var next = i < ahead.Count ? ahead[i] : null;
            var until = next?.PlannedStart ?? day;
            foreach (var piece in pieces)
            {
                DateTime end = log.Date.Date.AddMinutes(piece.To);
                if (end <= cursor) continue;
                if (cursor >= until.AddSeconds(-TailSeconds)) break;
                bool here = end >= until;                       // the next clock (or midnight) comes in this piece
                Known(run, live.Entries, ahead.Skip(i), here ? until : end, rest);
                // (the folder's last song before a clock is chosen to end near the clock's time)
                cursor = FillFrom(run, folder, piece, cursor, here ? until : end, here && next != null ? until : null);
                if (here) break;
            }
            if (next == null) break;
            if (next.OnTime && live.Entries.LastOrDefault() is { } cut && cut.ClockName == folder.Name && cut.PlannedEnd > next.PlannedStart) cut.CutAt = next.PlannedStart;
            live.Entries.Add(next);
            After(next);
        }
        return live;
    }

    /// <summary>Why <see cref="AddFolderSongs"/> found no songs ("" when it did).</summary>
    public string FolderProblem { get; private set; } = "";

    /// <summary>What counts for repetition and separation when songs are put between others: those before, and those that come soon after.</summary>
    private static void Known(Run run, IEnumerable<LogEntry> before, IEnumerable<LogEntry> after, DateTime until, double restHours)
    {
        run.Plan.Clear();
        run.PlanLastByPath.Clear();
        run.PlanLastByArtist.Clear();
        foreach (var e in before) Register(run, e, e.PlannedStart);
        foreach (var e in after)
        {
            if (e.PlannedStart < until.AddHours(restHours)) run.PlanLastByPath[e.Path] = e.PlannedStart;            // (it comes later: not now as well)
            if (!string.IsNullOrEmpty(e.Artist) && e.PlannedStart < until.AddMinutes(run.S.ArtistSeparationMinutes)) run.PlanLastByArtist[e.Artist] = e.PlannedStart;
        }
    }

    /// <summary>The clock for the time without one (see <see cref="ProgramData.DefaultClock"/>); a folder that holds only jingles plays those.</summary>
    private Clock? Fallback(Run run)
    {
        if (_program.DefaultClock() is not { } c) return null;
        foreach (var kind in new[] { TrackKind.Song, TrackKind.Jingle, TrackKind.VoiceTrack, TrackKind.Sweeper })
            if (Pool(run, new Source(kind, 0, "", c.Slots[0].Match)).Count > 0) { c.Slots[0].Kind = kind; return c; }
        run.Log.Problems.Add($"The default folder has no songs in the library: {string.Join(", ", _program.Settings.DefaultFolders!)}");
        return null;
    }

    /// <summary>Fills a time from the default folder. A small folder repeats itself: that is no problem to report for every song.</summary>
    private DateTime FillFrom(Run run, Clock fallback, DaySegment piece, DateTime cursor, DateTime end, DateTime? stop)
    {
        int problems = run.Log.Problems.Count, first = run.Log.Entries.Count;
        cursor = FillPiece(run, fallback, fallback.Slots, piece, new Place(), cursor, end, stop);
        run.Log.Problems.RemoveRange(problems, run.Log.Problems.Count - problems);
        foreach (var e in run.Log.Entries.Skip(first)) e.Relaxed = false;
        return cursor;
    }

    /// <summary>
    /// More songs for the time that is left before a program that starts exactly on time (the music runs ahead of the day log):
    /// from the song lines of the clock that runs at <paramref name="from"/>, or from the default folder when no clock runs then or it
    /// chooses no songs. Empty when there is neither.
    /// </summary>
    /// <param name="planned">The day log and what waits in the playlist: none of it is played twice.</param>
    public IReadOnlyList<LogEntry> FillTime(DateTime from, DateTime until, IEnumerable<LogEntry> planned)
    {
        var date = from.Date;
        int minute = (int)(from - date).TotalMinutes;
        var piece = _program.Schedule.SegmentsFor(date).First(p => p.To > minute);
        var clock = _program.FindClock(piece.ClockId);
        var lines = clock?.Slots.Where(s => s.Kind == TrackKind.Song && s.Type is not (SlotType.SpecificTrack or SlotType.Playlist)).ToList() ?? new();
        if (lines.Count == 0 && _program.Settings.DefaultFolders is not { Count: > 0 }) return Array.Empty<LogEntry>();

        var run = new Run { Log = new DayLog { Date = date, CreatedAt = DateTime.Now }, S = _program.Settings };
        Prepare(run, date);
        var all = planned.OrderBy(e => e.PlannedStart).ToList();
        Known(run, all.Where(e => e.PlannedStart < from), all.Where(e => e.PlannedStart >= from), until, 48);
        if (clock != null && lines.Count > 0)
            FillPiece(run, new Clock { Id = clock.Id, Name = clock.Name, FillHour = true, Rules = clock.Rules }, lines, piece, new Place(), from, until, until);
        if (run.Log.Entries.Count == 0 && Fallback(run) is { } fallback) FillFrom(run, fallback, piece, from, until, until);
        return run.Log.Entries;
    }

    // ================================================================== preparation

    private void Prepare(Run run, DateTime date, IEnumerable<LogEntry>? stillToPlay = null)
    {
        var s = run.S;
        var categories = _lib.GetCategories();
        run.Tree = new CategoryTree(categories);
        foreach (var c in categories) run.CategoryLists[c.Id] = c.List;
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
            run.AutoRepHours[(st.CategoryId, st.Kind)] = RestFor(run, st.TotalSeconds);
        }

        static void Add(Dictionary<string, List<DateTime>> map, string key, DateTime t)
        {
            if (!map.TryGetValue(key, out var list)) map[key] = list = new List<DateTime>();
            list.Add(t);   // GetPlays returns oldest first
        }
    }

    // ================================================================== piece / slot

    /// <param name="stop">No track starts from here on, whatever lines are left (null: an hour that may run over its end, as always).</param>
    /// <returns>When the last track ends.</returns>
    private DateTime FillPiece(Run run, Clock clock, IReadOnlyList<ClockSlot> slots, DaySegment piece, Place place, DateTime cursor, DateTime end, DateTime? stop)
    {
        int at = piece.From;
        bool Over() => stop is { } s && cursor >= s.AddSeconds(-TailSeconds);
        run.Fit = stop;
        if (place.Line >= slots.Count && clock.FillHour) place.Line = 0;
        for (int pass = 0; pass < 500; pass++)
        {
            int passStart = run.Log.Entries.Count, firstLine = place.Line;
            while (place.Line < slots.Count)
            {
                if (Over()) return cursor;
                var slot = slots[place.Line];
                foreach (var entry in ResolveSlot(run, clock, slot, at, cursor).Skip(place.Track))
                {
                    entry.Seq = ++run.Counter;
                    entry.PlannedStart = cursor;
                    run.Log.Entries.Add(entry);
                    Register(run, entry, cursor);
                    cursor = cursor.AddSeconds(Math.Max(1, entry.DurationSeconds - _overlapSeconds));
                    if (slot.Type != SlotType.Playlist) continue;
                    place.Track++;
                    if (Over()) return cursor;
                }
                place.Line++;
                place.Track = 0;
                if (clock.FillHour && cursor >= end) return cursor;
            }

            if (!clock.FillHour) return cursor;
            place.Line = 0;
            if (run.Log.Entries.Count == passStart && firstLine == 0)
            {
                run.Log.Problems.Add($"{DayTime.Text(at)} clock \"{clock.Name}\": no slot could be filled, the {(piece.Timed ? "program" : "hour")} stays short.");
                return cursor;
            }
        }
        return cursor;
    }

    /// <summary>How badly a song's length suits the time left (0: well). Best is one that ends there, or leaves time for another song.</summary>
    private int Misfit(LibraryTrack t, double secondsLeft)
    {
        double length = t.Duration.TotalSeconds is > 0 and var d ? d : 180;
        double after = secondsLeft - Math.Max(1, length - _overlapSeconds);
        if (after >= 150 || Math.Abs(after) <= TailSeconds) return 0;
        return after < 0 ? 1 + (int)Math.Min(5, -after / 60) : 7;      // (cut a little; else a song would start only to be cut at once)
    }

    private static void Register(Run run, LogEntry e, DateTime at)
    {
        var cats = run.CatsByPath.TryGetValue(e.Path, out var known) ? known : e.CategoryId != 0 ? new[] { e.CategoryId } : Array.Empty<int>();
        run.Plan.Add(new Planned(e.Path, e.Artist, at, e.Kind, run.Tree.WithAbove(cats)));
        run.PlanLastByPath[e.Path] = at;
        if (!string.IsNullOrEmpty(e.Artist)) run.PlanLastByArtist[e.Artist] = at;
    }

    /// <param name="at">When its piece of the day starts, in minutes after midnight.</param>
    private IEnumerable<LogEntry> ResolveSlot(Run run, Clock clock, ClockSlot slot, int at, DateTime cursor)
    {
        string time = DayTime.Text(at);
        switch (slot.Type)
        {
            case SlotType.SpecificTrack:
            {
                var e = EntryFromPath(run, slot.Path, clock, at, slot.Kind);
                if (e == null) run.Log.Problems.Add($"{time} clock \"{clock.Name}\": file not found: {slot.Path}");
                else yield return e;
                yield break;
            }
            case SlotType.Playlist:
            {
                if (!File.Exists(slot.Path))
                {
                    run.Log.Problems.Add($"{time} clock \"{clock.Name}\": playlist not found: {slot.Path}");
                    yield break;
                }
                foreach (var p in M3uPlaylist.Read(slot.Path))
                {
                    var e = EntryFromPath(run, p, clock, at, slot.Kind);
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
        LogEntry? Main(Relax from, Relax to) => Pick(run, clock, slot, main, at, cursor, from, to);
        LogEntry? Backup(Relax from, Relax to)
        {
            if (backup == null) return null;
            var e = Pick(run, clock, slot, backup, at, cursor, from, to);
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
                ? $"{time} {Describe(run, slot)}: nothing was available, used the backup ({DescribeMatch(run, slot.Kind, slot.BackupMatch)})."
                : $"{time} {Describe(run, slot)}: nothing was available, used backup category \"{CategoryName(run, slot.BackupCategoryId)}\".");
        if (picked == null)
        {
            run.Log.Problems.Add($"{time} {Describe(run, slot)}: no track could be found for this slot.");
            yield break;
        }
        yield return picked;
    }

    private LogEntry? EntryFromPath(Run run, string path, Clock clock, int at, TrackKind kind)
    {
        if (!File.Exists(path)) return null;
        var lt = _lib.Get(path);
        TrackInfo info = lt ?? TrackInfo.Read(path);
        return MakeEntry(run, info, lt?.Kind ?? kind, lt?.CategoryId ?? 0, clock, at, relaxed: false, lt?.CategoryIds);
    }

    private LogEntry MakeEntry(Run run, TrackInfo t, TrackKind kind, int categoryId, Clock clock, int at, bool relaxed, IReadOnlyList<int>? cats = null)
    {
        string category = cats is { Count: > 1 }
            ? string.Join(" · ", cats.Select(id => CategoryName(run, id)).Where(n => n.Length > 0))
            : CategoryName(run, categoryId);
        double secs = t.Duration.TotalSeconds;
        if (secs <= 0) secs = 180;     // unknown length: assume a typical song so the hour still fills
        return new LogEntry
        {
            Hour = at / 60,
            Minute = at % 60,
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
            IEnumerable<LibraryTrack> Fitting(TrackKind kind) => Pool(run, src with { Kind = kind, Match = null }).Where(t => m.Matches(run.Tree.WithAbove(t.CategoryIds), t.Path));
            var found = Fitting(src.Kind).ToList();
            // a jingle line that names a folder also takes the files the library still counts as songs (a scan adds every file as a song)
            if (m.FromFolders && src.Kind != TrackKind.Song) found.AddRange(Fitting(TrackKind.Song).Select(t => t.As(src.Kind)));
            pool = found;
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

    private LogEntry? Pick(Run run, Clock clock, ClockSlot slot, Source src, int at, DateTime cursor, Relax from, Relax to)
    {
        var pool = Pool(run, src);
        if (pool.Count == 0) return null;
        var rules = RulesOf(run, clock);
        var rest = RestInFolders(run, src, pool);

        foreach (Relax level in Enum.GetValues<Relax>())
        {
            if (level < from || level > to) continue;
            var ok = new List<LibraryTrack>();
            foreach (var t in pool)
                if (Passes(run, rules, t, cursor, level, rest)) ok.Add(t);
            if (ok.Count == 0) continue;

            var ordered = ok
                .OrderBy(t => LastPlayedBefore(run, t, cursor) ?? DateTime.MinValue)
                .ThenBy(t => t.ShuffleKey)
                .ToList();
            if (run.Fit is { } fit && slot.Kind == TrackKind.Song)
                ordered = ordered.GroupBy(t => Misfit(t, (fit - cursor).TotalSeconds)).MinBy(g => g.Key)!.ToList();
            int window = Math.Min(Math.Max(run.S.SelectionRandomness, 0), ordered.Count);
            var chosen = window > 1 ? ordered[_rng.Next(window)] : ordered[0];

            if (level != Relax.None)
                run.Log.Problems.Add($"{cursor:HH:mm} {Describe(run, slot)}: \"{chosen.Artist} - {chosen.Title}\" was placed by relaxing {DescribeRelax(level)}.");
            return MakeEntry(run, chosen, chosen.Kind, chosen.CategoryId, clock, at, relaxed: level != Relax.None, chosen.CategoryIds);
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
        var src = new Source(kind, categoryId, artist ?? "", match);
        var pool = Pool(run, src);
        var rest = RestInFolders(run, src, pool);
        var noRules = new List<ClockRule>();
        return (pool.Count, pool.Count(t => Passes(run, noRules, t, at, Relax.None, rest)));
    }

    /// <summary>
    /// The automatic rest of a line that takes its tracks from folders: it follows the length of those folders, as it follows the length
    /// of the category for other lines (a small folder in a large library would otherwise never keep its rest). Null = by category.
    /// </summary>
    private static double? RestInFolders(Run run, Source src, IReadOnlyList<LibraryTrack> pool)
        => src.Match is { FromFolders: true } ? RestFor(run, pool.Sum(t => t.Duration.TotalSeconds)) : null;

    private static double RestFor(Run run, double totalSeconds) => Math.Clamp(totalSeconds / 3600.0 * run.S.AutoSeparationFactor, 0.5, 48);

    private bool Passes(Run run, IReadOnlyList<ClockRule> rules, LibraryTrack t, DateTime cursor, Relax relaxed, double? restInFolders)
    {
        // never relaxed: the track simply may not play now
        if (!t.Enabled || !t.AutoPick || !t.IsAvailableOn(cursor) || t.IsBlockedAt(cursor)) return false;

        var last = LastPlayedBefore(run, t, cursor);

        if (relaxed < Relax.TrackRepeat && last != null)
        {
            double needHours = RepeatHours(run, t, restInFolders);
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

    private static double RepeatHours(Run run, LibraryTrack t, double? restInFolders)
    {
        double own = t.RepeatHours + 24.0 * t.RepeatDays;
        if (own > 0) return own;
        return restInFolders ?? (run.AutoRepHours.TryGetValue((t.CategoryId, t.Kind), out var auto) ? auto : 2.0);
    }

    /// <summary>
    /// The category rules, for a song that would play next. A track counts for every category it has.
    /// "In a row" counts the songs just before that share the category; jingles, sweepers and voice tracks
    /// in between are skipped, unless the rule says a jingle breaks the run.
    /// </summary>
    private static bool SatisfiesRules(Run run, IReadOnlyList<ClockRule> rules, LibraryTrack t, bool onlyUnbreakable)
    {
        IReadOnlyCollection<int> own = t.CategoryIds.Count > 0 ? t.CategoryIds : t.CategoryId != 0 ? new[] { t.CategoryId } : Array.Empty<int>();
        if (own.Count == 0) return true;
        var cats = run.Tree.WithAbove(own);           // (a rule for "Telugu" also counts the songs of "Telugu › Old")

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
                        : own.Where(id => !run.CategoryLists.TryGetValue(id, out var list) || list == 1).ToArray();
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
        => id == 0 ? "" : run.Tree.PathOf(id) is { Length: > 0 } n ? n : $"#{id}";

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
            .Select(l => (l.Mode == MatchMode.Not ? "not " : "") + string.Join(" or ", l.Ids.Select(id => CategoryName(run, id)))).ToList();
        if (m.FolderMode != MatchMode.Any && m.Folders.Count > 0)
            parts.Add((m.FolderMode == MatchMode.Not ? "not in folder " : "in folder ") + string.Join(" or ", m.Folders.Select(f => Path.GetFileName(f.TrimEnd('\\', '/')))));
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
