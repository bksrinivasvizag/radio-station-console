using System.Runtime.CompilerServices;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>
/// Auto mode: follows the compiled day log and keeps the on-air playlist topped up.
///
/// Every <see cref="Tick"/> it looks at how much audio is already queued, appends the next log entries until enough is
/// queued (top-up), skips entries that can no longer be played on time (gap action), holds entries that follow a planned
/// gap until their time, rolls over to the next day's log, and starts playback when the station has gone quiet and the
/// next entry is due. Call <see cref="Tick"/> about once a second on the UI thread.
///
/// A program that starts exactly on time (<see cref="LogEntry.OnTime"/>) waits in the playlist with its time; nothing after it is
/// queued until it plays. When the music would end before it, more songs of the clock before it are added; at its time the song on
/// air fades out, and what was still waiting from the log before it is dropped.
///
/// A schedule with the same time as a clock goes first (<see cref="ScheduleFirst"/>); the clock begins, with its first track, after it.
///
/// When the clocks or the week change, the hours to come are planned again by themselves (<see cref="LookAtClocks"/>).
/// </summary>
public sealed class AutoProgramRunner
{
    /// <summary>A planned silence longer than this makes the next entry a "timed" one that must not start early.</summary>
    private const double TimedGapSeconds = 20;
    private const double EarlyToleranceSeconds = 2;
    /// <summary>A program that is exactly on time follows the song before it without a cut when that ends at most this much before its time.</summary>
    private const double EarlyStartSeconds = 20;

    private readonly PlaylistController _playlist;
    private readonly PlayerEngine _engine;
    private readonly ProgramStore _program;
    private readonly DayLogStore _logs;
    private readonly LibraryService _lib;
    private readonly SynchronizationContext _ui;
    private readonly ConditionalWeakTable<PlaylistItem, LogEntry> _queued = new();
    private bool _loading;
    private DateTime _retryAfter = DateTime.MinValue;
    private DateTime? _dayBeforeEnd;
    /// <summary>The program that waits for its time: its first track in the playlist, its time, and whether silence is planned before it.</summary>
    private (PlaylistItem Item, LogEntry Entry, DateTime At, bool AfterGap)? _waiting;
    /// <summary>The first track of a program was missing or taken out: the entry with this index has its time.</summary>
    private (int Index, DateTime At)? _instead;
    /// <summary>What follows the scheduled songs on air was worked out again when the program's time came (once).</summary>
    private bool _askedAgain;
    private bool _filling;
    private DateTime _fillAgain = DateTime.MinValue;
    /// <summary>So long after the last change of a clock the log is made again (while someone still adds lines it would be made each time).</summary>
    private const double SettleSeconds = 8;
    private int _clocksSeen;
    private DateTime? _lookAt;
    private bool _remaking;

    public AutoProgramRunner(PlaylistController playlist, PlayerEngine engine, ProgramStore program, DayLogStore logs,
                             LibraryService lib, SynchronizationContext ui)
    {
        _playlist = playlist;
        _engine = engine;
        _program = program;
        _logs = logs;
        _lib = lib;
        _ui = ui;
    }

    public bool Enabled { get; private set; }
    /// <summary>
    /// What is being followed (null until auto mode has loaded it): the day log, and between its clocks the songs of the default folder,
    /// which are chosen while auto mode is on and are in no day log.
    /// </summary>
    public DayLog? Log { get; private set; }
    /// <summary>The day log itself, as it was saved: only what the clocks play.</summary>
    private DayLog? _saved;
    /// <summary>The default folders whose songs are in <see cref="Log"/>.</summary>
    private string _folderSeen = "";
    /// <summary>Index in <see cref="Log"/> of the next entry that will be queued.</summary>
    public int NextIndex { get; private set; }
    public string Status { get; private set; } = "Auto mode is off";
    /// <summary>The background log creation in progress, if any (for tests).</summary>
    public Task? Pending { get; private set; }

    /// <summary>Whether a schedule is about to play on the player's sound card (<see cref="ScheduleRunner.ComesNow"/>): it goes first.</summary>
    public Func<DateTime, bool>? ScheduleFirst { get; set; }

    /// <summary>Something noteworthy happened (log created, tracks skipped...).</summary>
    public event Action<string>? Message;
    /// <summary>A different log was loaded, or the one followed was replaced.</summary>
    public event Action? LogChanged;

    /// <summary>"AUTO · clock “Morning” · Songs": how a song that auto mode queued came to be in the playlist.</summary>
    public static string SourceOf(LogEntry e, string mode = "AUTO")
    {
        var parts = new List<string> { mode };
        if (!string.IsNullOrWhiteSpace(e.ClockName)) parts.Add(e.ClockName == ProgramData.DefaultClockName ? e.ClockName : $"clock “{e.ClockName}”");
        if (!string.IsNullOrWhiteSpace(e.Category)) parts.Add(e.Category);
        return string.Join(" · ", parts);
    }

    // ---------------------------------------------------------------- creating logs

    /// <summary>Compile and save the log for a date. With <paramref name="fromHour"/> &gt; 0 an existing log is kept up to that hour.</summary>
    public DayLog CreateLog(DateTime date, int fromHour = 0) => CreateLog(date, fromHour, _program.Data);

    private DayLog CreateLog(DateTime date, int fromHour, ProgramData data)
        => Make(date, data, fromHour > 0 ? _logs.Load(date) : null, (s, existing, toPlay) => s.CreateDay(date, fromHour, existing, toPlay));

    private DayLog Make(DateTime date, ProgramData data, DayLog? existing, Func<AutoScheduler, DayLog?, List<LogEntry>, DayLog> create)
    {
        var log = create(new AutoScheduler(_lib, data, overlapSeconds: _engine.CrossfadeSeconds), existing, StillToPlay(date));
        _logs.Save(log);
        return log;
    }

    /// <summary>For a later day: what is still planned until then counts for repetition and separation as well.</summary>
    private List<LogEntry> StillToPlay(DateTime date)
    {
        var now = DateTime.Now;
        var followed = Log;                 // (with its folder songs; its list does not change once it is made)
        var toPlay = new List<LogEntry>();
        for (var d = now.Date; d < date.Date && (date.Date - d).TotalDays <= 31; d = d.AddDays(1))
            if ((followed?.Date == d ? followed : _logs.Load(d)) is { } earlier) toPlay.AddRange(earlier.Entries.Where(e => e.PlannedStart > now && e.PlannedStart < date.Date));
        return toPlay;
    }

    private static string FoldersOf(ProgramData data) => string.Join("|", data.Settings.DefaultFolders ?? new());

    /// <summary>The day log with songs of the default folder between its clocks, from a time on.</summary>
    /// <param name="before">What was followed until then.</param>
    private (DayLog Saved, DayLog Live, string Problem) WithFolder(ProgramData data, DayLog saved, DateTime from, DayLog? before)
    {
        var scheduler = new AutoScheduler(_lib, data, overlapSeconds: _engine.CrossfadeSeconds);
        var live = scheduler.AddFolderSongs(saved, from, before?.Entries, StillToPlay(saved.Date));
        return (saved, live, scheduler.FolderProblem);
    }

    /// <summary>Same as <see cref="CreateLog"/> but off the UI thread.</summary>
    public Task<DayLog> CreateLogAsync(DateTime date, int fromHour = 0)
    {
        var data = _program.Data.Snapshot();      // taken here, on the calling (UI) thread, so edits made meanwhile can't disturb it
        return Task.Run(() => CreateLog(date, fromHour, data));
    }

    // ---------------------------------------------------------------- on / off

    /// <summary>
    /// Switch auto mode on. <paramref name="clearQueue"/> removes everything still waiting in the playlist so the
    /// log is the only source; otherwise what is already queued plays first.
    /// </summary>
    public void Enable(DateTime now, bool clearQueue = false)
    {
        Enabled = true;
        StopWaiting();
        if (clearQueue) _playlist.Remove(_playlist.Items.Where(i => !i.IsPlayed && !i.IsCurrent).ToList());
        Log = _saved = null;
        NextIndex = 0;
        Say("Auto mode on");
        BeginLoad(now.Date, now, reposition: true);
    }

    public void Disable()
    {
        if (!Enabled) return;
        Enabled = false;
        StopWaiting();
        Status = "Auto mode is off";
        Say("Auto mode off");
    }

    /// <summary>Nothing waits for its time any more: a program that did plays in its turn, as the rest of the playlist.</summary>
    private void StopWaiting()
    {
        _instead = null;
        _fillAgain = DateTime.MinValue;
        if (_waiting is not { } w) return;
        _waiting = null;
        w.Item.AutoTimed = false;
        if (w.Item.PlayAt == null) return;
        w.Item.PlayAt = null;
        _playlist.RefreshNext();
    }

    /// <summary>The log of the followed day was re-created: drop what was queued from the old one and pick up the new one.</summary>
    public void Reload(DateTime now)
    {
        if (!Enabled) return;
        _waiting = null;
        _instead = null;
        _fillAgain = DateTime.MinValue;
        RemoveQueuedFromLog();
        BeginLoad((Log?.Date ?? now.Date), now, reposition: true);
    }

    private void RemoveQueuedFromLog(PlaylistItem? except = null)
    {
        var stale = _playlist.Items.Where(i => i != except && !i.IsPlayed && !i.IsCurrent && _queued.TryGetValue(i, out _)).ToList();
        if (stale.Count > 0) _playlist.Remove(stale);
    }

    // ---------------------------------------------------------------- the clock tick

    public void Tick(DateTime now)
    {
        if (!Enabled || _loading || now < _retryAfter) return;
        var s = _program.Data.Settings;
        LookAtClocks(now);
        if (WaitForProgram(now)) return;

        if (Log == null || NextIndex >= Log.Entries.Count)
        {
            // This day's log is used up. Load the next one shortly before midnight (or when it is already past it).
            var date = Log?.Date ?? now.Date;
            if (Log == null || now.AddMinutes(Math.Max(1, s.TopUpMinutes)) >= date.AddDays(1))
            {
                BeginLoad(Log == null ? date : date.AddDays(1), now, reposition: Log == null);
                return;
            }
            Status = $"Auto: all of {date:yyyy-MM-dd} is queued";
            StartIfDue(now);
            NeverSilent(now);
            return;
        }

        double ahead = _playlist.AheadSeconds();
        double overlap = _engine.CrossfadeSeconds;
        double topUp = Math.Max(1, s.TopUpMinutes) * 60.0;
        int queued = 0, skipped = 0;

        while (NextIndex < Log.Entries.Count && queued < 60)
        {
            var e = Log.Entries[NextIndex];
            if (OnTimeAt(NextIndex) is { } at)
            {
                if ((now - at).TotalMinutes > s.GapActionMinutes) { skipped++; NextIndex++; continue; }
                if (ahead >= topUp) break;
                if (!File.Exists(e.Path))
                {
                    Say($"Skipped {e.DisplayName}: the file is missing");
                    TakesOver(++NextIndex, e, at);
                    continue;
                }
                bool afterGap = IsTimed(Log, NextIndex);
                Queue(e, item => { item.AutoTimed = true; item.PlayAt = at; });
                _waiting = (_playlist.Items[^1], e, at, afterGap);
                _askedAgain = false;
                NextIndex++;
                queued++;
                break;                                          // nothing after it until it plays
            }
            // it would start when a program that is exactly on time takes over: go on with that one
            if (NextOnTime(NextIndex) is var on && on > 0 && (Log.Entries[on].PlannedStart - now).TotalSeconds - ahead <= AutoScheduler.TailSeconds)
            {
                skipped += on - NextIndex;
                NextIndex = on;
                continue;
            }
            // a song of the default folder that would only start when the next clock has its time: on with the clock
            if (ClockAfterFolder(NextIndex) is var after && after > 0 && (AfterDefaultFolder(after)!.Value - now).TotalSeconds - ahead <= AutoScheduler.TailSeconds)
            {
                skipped += after - NextIndex;
                NextIndex = after;
                continue;
            }
            double lateness = (now.AddSeconds(ahead) - e.PlannedStart).TotalSeconds;

            if (lateness > s.GapActionMinutes * 60.0)          // gap action: we are too far behind, skip to catch up
            {
                skipped++;
                NextIndex++;
                continue;
            }
            if (ahead >= topUp) break;                          // enough is queued
            if (IsTimed(Log, NextIndex) && lateness < -EarlyToleranceSeconds) break;   // after a planned gap: wait for its time
            if (AfterDefaultFolder(NextIndex) is { } own && (own - now).TotalSeconds - ahead > EarlyStartSeconds)
            {
                // the music runs ahead of the log (auto mode was switched on in the middle of a song): the folder goes on until the clock's time
                if (!_filling && now >= _fillAgain) FillUntil(now.AddSeconds(ahead), own, null, now);
                break;
            }

            if (!File.Exists(e.Path))
            {
                Say($"Skipped {e.DisplayName}: the file is missing");
                NextIndex++;
                continue;
            }

            Queue(e);
            ahead += Math.Max(0, e.DurationSeconds - Math.Min(overlap, e.DurationSeconds / 3));
            NextIndex++;
            queued++;
        }

        if (skipped > 0) Say($"Skipped {skipped} scheduled track{(skipped == 1 ? "" : "s")} to catch up with the clock");
        if (queued > 0 || skipped > 0) _playlist.RecalculateTimes();
        if (WaitForProgram(now)) return;

        StartIfDue(now);
        NeverSilent(now);
        _playlist.TrimPlayed(5);

        var next = NextIndex < Log.Entries.Count ? Log.Entries[NextIndex] : null;
        Status = $"Auto: {Log.Date:yyyy-MM-dd}, {NextIndex}/{Log.Entries.Count} queued, {ahead / 60:0.#} min ahead" +
                 (next != null ? $", next to queue {next.PlannedStart:HH:mm:ss}" : "");
    }

    // ---------------------------------------------------------------- the clocks were changed while auto mode runs

    /// <summary>
    /// The followed log was made before the last change of the clocks or the week: what is still to come is made again, in the
    /// background. What plays now, and the hour or program that runs now, stay as they are.
    /// </summary>
    private void LookAtClocks(DateTime now)
    {
        if (_program.Version != _clocksSeen)
        {
            _clocksSeen = _program.Version;
            _lookAt = now.AddSeconds(SettleSeconds);
        }
        if (_remaking || Log is not { } old || _saved is not { } saved || _lookAt is not { } t || now < t) return;
        _lookAt = null;
        int? changed = saved.OutOfDateFrom(_program.Data.PlanOf(old.Date), now);
        string folders = FoldersOf(_program.Data);
        bool otherFolder = folders != _folderSeen;
        if (changed == null && !otherFolder) return;

        _remaking = true;
        // (another default folder counts from now on; a change of the clocks from the first hour that changed)
        var from = otherFolder ? now > old.Date ? now : old.Date : old.Date.AddMinutes(changed!.Value);
        if (changed is { } minute) Say($"The clocks were changed: planning {old.Date:yyyy-MM-dd} again from {DayTime.Text(minute)}");
        var data = _program.Data.Snapshot();
        var work = Task.Run(() => WithFolder(data,
            changed is { } m ? Make(old.Date, data, saved, (s, existing, toPlay) => s.CreateDayFrom(old.Date, m, existing, toPlay)) : saved, from, old));
        Pending = work.ContinueWith(t => _ui.Post(_ =>
        {
            _remaking = false;
            if (!Enabled || Log != old) return;
            if (t.IsFaulted)
            {
                _lookAt = now.AddSeconds(30);
                Say("Could not create the log: " + t.Exception!.GetBaseException().Message);
                return;
            }
            _saved = t.Result.Saved;
            _folderSeen = folders;
            Exchange(old, t.Result.Live, from);
            if (t.Result.Problem.Length > 0) Say(t.Result.Problem);
        }, null), TaskScheduler.Default);
    }

    /// <summary>The same day, planned again from a time on: what was queued from before it stays, the rest makes room.</summary>
    private void Exchange(DayLog old, DayLog log, DateTime from)
    {
        if (_waiting is { } w && w.At >= from)
        {
            _waiting = null;
            w.Item.AutoTimed = false;
        }
        if (_instead is { } i && i.At >= from) _instead = null;
        var stale = _playlist.Items.Where(i => !i.IsPlayed && !i.IsCurrent && _queued.TryGetValue(i, out var e) && e.PlannedStart >= from && old.Entries.Contains(e)).ToList();
        if (stale.Count > 0) _playlist.Remove(stale);
        // (the tracks before that time are the same ones, in the same places)
        NextIndex = Math.Min(NextIndex, old.Entries.Count(e => e.PlannedStart < from));
        Log = log;
        var clocks = log.Entries.Where(e => e.PlannedStart >= from).Select(e => e.ClockName).Distinct().ToList();
        Say(clocks.Count == 0 ? $"Planned again: nothing more on {log.Date:yyyy-MM-dd}" : $"Planned again from {from:HH:mm}: {string.Join(", ", clocks.Take(4).Select(c => $"“{c}”"))}{(clocks.Count > 4 ? "…" : "")}");
        LogChanged?.Invoke();
    }

    /// <summary>
    /// What auto mode does next while the playlist is empty: the clock and its time ("" and no time: nothing more today). Null when it is
    /// off, or still getting ready.
    /// </summary>
    public (string Clock, DateTime? At)? ComingNext()
    {
        if (!Enabled || _loading || Log == null) return null;
        if (NextIndex >= Log.Entries.Count) return _remaking ? null : ("", null);
        var e = Log.Entries[NextIndex];
        return (string.IsNullOrWhiteSpace(e.ClockName) ? e.DisplayName : e.ClockName, e.PlannedStart);
    }

    /// <summary>A song to come: from the playlist (<paramref name="Item"/>) or still in the day log.</summary>
    /// <param name="NewClock">With this song a clock of the auto program starts: its name.</param>
    /// <param name="ClockTracks">How many tracks that clock has in its hour or program.</param>
    public sealed record ComingSong(DateTime Start, DateTime End, string Title, string Artist, TimeSpan Length, PlaylistItem? Item, string? NewClock = null, int ClockTracks = 0)
    {
        /// <summary>The clock, the schedule or the folder it plays for.</summary>
        public SongOrigin Origin { get; init; } = SongOrigin.None;
    }

    /// <summary>
    /// What plays until a time, in order: the song on air, what waits in the playlist, and then what auto mode will queue from the day
    /// log, each with the time it is expected at. With auto mode off only the playlist.
    /// </summary>
    public IReadOnlyList<ComingSong> Coming(DateTime now, DateTime until)
    {
        var list = new List<ComingSong>();
        (int, string)? clock = null;
        void Add(DateTime start, DateTime end, PlaylistItem? item, LogEntry? e)
        {
            string? starts = null;
            if (e != null)
            {
                var its = (e.ClockName == ProgramData.DefaultClockName ? -1 : e.BlockStart, e.ClockName);      // (hours of the default folder follow each other as one)
                if (its != clock && start > now) starts = string.IsNullOrWhiteSpace(e.ClockName) ? e.DisplayName : e.ClockName;
                clock = its;
            }
            if (start >= until) return;
            list.Add(new ComingSong(start, end, item?.Title ?? (e!.Title.Length > 0 ? e.Title : Path.GetFileNameWithoutExtension(e.Path)), item?.Artist ?? e!.Artist,
                item?.Duration ?? TimeSpan.FromSeconds(e!.DurationSeconds), item, starts, starts == null ? 0 : Log!.TracksOf(e!))
                { Origin = item == null ? SongOrigin.OfClock(e!.ClockName) : SongOrigin.Of(item) is { Kind: not OriginKind.None } known ? known : e != null ? SongOrigin.OfClock(e.ClockName) : SongOrigin.None });
        }

        double overlap = _engine.CrossfadeSeconds;
        DateTime After(DateTime start, DateTime end) => end.AddSeconds(-Math.Min(overlap, (end - start).TotalSeconds / 3));
        DateTime? free = null;                                   // the music that is known so far ends here
        bool ours(PlaylistItem i, out LogEntry? e) => _queued.TryGetValue(i, out e) && Enabled && Log != null;
        foreach (var (start, end, item) in _playlist.Planned(now, DateTime.MaxValue))
        {
            Add(start, end, item, ours(item, out var e) ? e : null);
            free = After(start, end);
        }
        if (!Enabled || Log == null) return list;
        if (free == null && _waiting is { } w && w.At > now)     // silence until a program starts at its time
        {
            var end = w.At.AddSeconds(w.Entry.DurationSeconds);
            Add(w.At, end, w.Item, w.Entry);
            free = After(w.At, end);
        }

        double late = Math.Max(0, _program.Data.Settings.GapActionMinutes) * 60.0;
        for (int i = NextIndex; i < Log.Entries.Count; i++)
        {
            var e = Log.Entries[i];
            DateTime start;
            if (OnTimeAt(i) is { } at)
            {
                if ((now - at).TotalSeconds > late) continue;
                start = at < now ? now : at;
            }
            else
            {
                var from = free ?? now;
                start = e.PlannedStart > from && (free == null || IsTimed(Log, i)) ? e.PlannedStart
                      : AfterDefaultFolder(i) is { } own && (own - from).TotalSeconds > EarlyStartSeconds ? own : from;
                if ((start - e.PlannedStart).TotalSeconds > late) continue;                      // (skipped to catch up)
                if (NextOnTime(i) is var on && on > 0 && (Log.Entries[on].PlannedStart - start).TotalSeconds <= AutoScheduler.TailSeconds) continue;
                if (ClockAfterFolder(i) is var after && after > 0 && (AfterDefaultFolder(after)!.Value - start).TotalSeconds <= AutoScheduler.TailSeconds) continue;
            }
            if (start >= until) break;
            var end = start.AddSeconds(e.DurationSeconds);
            Add(start, end, null, e);
            free = After(start, end);
        }
        return list;
    }

    private static TrackInfo InfoOf(LogEntry e) => new() { Path = e.Path, Title = e.Title, Artist = e.Artist, Duration = TimeSpan.FromSeconds(e.DurationSeconds) };

    private void Queue(LogEntry e, Action<PlaylistItem>? each = null)
    {
        var before = _playlist.Items.Count;
        _playlist.AddTracks(new[] { InfoOf(e) }, SourceOf(e));
        if (_playlist.Items.Count == before) return;
        Queued(_playlist.Items[^1], e);
        each?.Invoke(_playlist.Items[^1]);
    }

    /// <summary>Remembers which entry of the day log a song of the playlist is, and its clock.</summary>
    private void Queued(PlaylistItem item, LogEntry e)
    {
        _queued.AddOrUpdate(item, e);
        item.AutoClock = e.ClockName ?? "";
    }

    // ---------------------------------------------------------------- programs that start exactly on time

    /// <summary>The time at which this entry starts exactly (null: it plays in its turn).</summary>
    private DateTime? OnTimeAt(int index)
        => _instead is { } i && i.Index == index ? i.At : Log!.Entries[index].OnTime ? Log.Entries[index].PlannedStart : null;

    /// <summary>The next entry after this one that starts exactly on time (0: none among those that could be queued now).</summary>
    private int NextOnTime(int index)
    {
        for (int i = index + 1; i < Math.Min(Log!.Entries.Count, index + 60); i++) if (Log.Entries[i].OnTime) return i;
        return 0;
    }

    /// <summary>The first track of a program can't play: the next one of the program starts at its time instead.</summary>
    private void TakesOver(int index, LogEntry first, DateTime at)
        => _instead = index < Log!.Entries.Count && Log.Entries[index].BlockStart == first.BlockStart ? (index, at) : null;

    /// <summary>
    /// Looks after the program that waits for its time: keeps the music going until then, and starts it. False when none waits.
    /// </summary>
    private bool WaitForProgram(DateTime now)
    {
        if (_waiting is not { } w) return false;
        var (item, entry, time, afterGap) = w;
        string name = string.IsNullOrWhiteSpace(entry.ClockName) ? entry.DisplayName : entry.ClockName;
        if (item.IsCurrent || item.IsPlayed || item.IsMissing || item.PlayAt is not { } at || !_playlist.Items.Contains(item))
        {
            // it plays (or was started by hand), its time was taken away, or it was taken out of the playlist
            _waiting = null;
            item.AutoTimed = false;
            if (!item.IsCurrent && !item.IsPlayed && !_playlist.Items.Contains(item) && time > now && Log != null) TakesOver(NextIndex, entry, time);
            if (item.IsCurrent && now >= time)
            {
                // (it followed the scheduled songs)
                RemoveQueuedFromLog(except: item);
                Say($"“{name}” starts now ({time:HH:mm})");
            }
            return false;
        }

        if (now >= at)
        {
            bool scheduled = _engine.IsPlaying && _playlist.CurrentItem?.Sched != null;
            // (long scheduled songs: the program still begins with its first track, unless its own time is over by then)
            if ((now - at).TotalMinutes > _program.Data.Settings.GapActionMinutes && !(scheduled && StillRuns(entry, now)))
            {
                // the player was paused (or the computer slept) for too long: on with what is due now
                _waiting = null;
                RemoveQueuedFromLog();
                Say($"Skipped the start of “{name}” ({at:HH:mm}) to catch up with the clock");
                return false;
            }
            if (_engine.IsPaused || scheduled)
            {
                if (scheduled && !_askedAgain)
                {
                    _askedAgain = true;
                    _playlist.RefreshNext();                    // (now it follows them, not the song they interrupted)
                }
                Status = $"Auto: “{name}” ({at:HH:mm}) starts when {(scheduled ? "the scheduled songs end" : "you press Play")}";
                return true;
            }
            if (ScheduleFirst?.Invoke(now) == true)
            {
                Status = $"Auto: “{name}” ({at:HH:mm}) starts after the schedule";
                return true;
            }
            if (_playlist.Items.FirstOrDefault(i => i.Sched != null && !i.IsPlayed && !i.IsMissing) is { Sched.Event.Start: ScheduleStart.AfterSong } first)
            {
                // a schedule that waits for the end of the song on air, which ends now: its songs, and then the program
                Say($"“{first.Sched!.Name}” plays now, then “{name}” ({at:HH:mm})");
                _playlist.PlayAtItsTime(first);
                return true;
            }
            _waiting = null;
            item.AutoTimed = false;
            RemoveQueuedFromLog(except: item);
            Say($"“{name}” starts now ({at:HH:mm})");
            _playlist.PlayAtItsTime(item);
            return false;
        }

        double ahead = _playlist.AheadSeconds();
        double early = (at - now).TotalSeconds - ahead;       // the music ends so many seconds before its time (less than 0: after it)
        bool silent = !_engine.IsPlaying && !_engine.IsPaused && _playlist.GapUntil == null;
        if (!afterGap && !_engine.IsPaused)
        {
            if (early > EarlyStartSeconds && !_filling && now >= _fillAgain) FillUntil(now.AddSeconds(ahead), at, item, now);
            bool alone = silent && !_playlist.Items.Any(i => i != item && !i.IsPlayed && !i.IsMissing && i.PlayAt == null);
            // (scheduled songs on air: what they interrupted may come back, so it keeps its time)
            if ((ahead <= 30 && early > -3 && early <= EarlyStartSeconds && _playlist.CurrentItem?.Sched == null) || (alone && !_filling && early > EarlyStartSeconds))
            {
                // the song on air ends just before its time (or there is nothing to play until then): it follows straight on
                _waiting = null;
                item.AutoTimed = false;
                item.PlayAt = null;
                _playlist.RefreshNext();
                _playlist.RecalculateTimes();
                return false;
            }
        }
        if (silent && !(_filling && ahead <= 0)) StartIfDue(now);
        NeverSilent(now);
        _playlist.TrimPlayed(5);
        Status = $"Auto: {Log?.Date:yyyy-MM-dd}, {ahead / 60:0.#} min ahead, “{name}” starts at {at:HH:mm}";
        return true;
    }

    /// <summary>The program (or hour) of this entry is not over yet.</summary>
    private bool StillRuns(LogEntry entry, DateTime now) => Log!.Entries.Any(e => e.BlockStart == entry.BlockStart && e.PlannedEnd > now);

    /// <summary>The music ends before a program that is exactly on time: more songs of the clock that runs until then go before it.</summary>
    /// <param name="before">The program's first track, or null: at the end of the playlist.</param>
    private void FillUntil(DateTime from, DateTime until, PlaylistItem? before, DateTime now)
    {
        _filling = true;
        _fillAgain = now.AddMinutes(1);
        var planned = Log!.Entries.ToList();
        planned.AddRange(_playlist.Items.Where(i => !i.IsFolder && !planned.Any(e => e.Path == i.Path))
            .Select(i => new LogEntry { Path = i.Path, Artist = i.Artist, PlannedStart = i.StartedAt ?? i.EstimatedStart ?? now, DurationSeconds = i.Duration.TotalSeconds }));
        var data = _program.Data.Snapshot();
        double overlap = _engine.CrossfadeSeconds;
        var work = Task.Run(() => new AutoScheduler(_lib, data, overlapSeconds: overlap).FillTime(from, until, planned));
        Pending = work.ContinueWith(t => _ui.Post(_ =>
        {
            _filling = false;
            if (!Enabled || t.IsFaulted || _waiting?.Item != before || (before != null && !_playlist.Items.Contains(before))) return;
            var songs = t.Result.Where(e => File.Exists(e.Path)).ToList();
            foreach (var e in songs)
            {
                var added = _playlist.InsertTracksAt(before != null ? _playlist.Items.IndexOf(before) : _playlist.Items.Count, new[] { InfoOf(e) }, SourceOf(e));
                foreach (var i in added) Queued(i, e);
            }
            if (songs.Count == 0) return;
            _fillAgain = DateTime.MinValue;
            Say($"Added {songs.Count} song{(songs.Count == 1 ? "" : "s")} to fill the time until {until:HH:mm}");
        }, null), TaskScheduler.Default);
    }

    /// <summary>
    /// With a default folder nothing stays silent: when the music has ended all the same (songs were taken out or are missing, a clock
    /// found nothing) and the next track of the log has to wait for its time, songs of the folder play until then.
    /// </summary>
    private void NeverSilent(DateTime now)
    {
        if (_filling || _remaking || _lookAt != null || now < _fillAgain || Log == null || _program.Data.Settings.DefaultFolders is not { Count: > 0 }) return;
        if (_engine.IsPlaying || _engine.IsPaused || _engine.ActiveCarts > 0 || _playlist.GapUntil != null) return;
        if (_playlist.Items.Any(i => !i.IsPlayed && !i.IsMissing && !i.AutoTimed)) return;
        var next = _waiting?.At ?? (NextIndex < Log.Entries.Count ? Log.Entries[NextIndex].PlannedStart : Log.Date.AddDays(1));
        if ((next - now).TotalSeconds <= TimedGapSeconds) return;
        FillUntil(now, next < now.AddMinutes(20) ? next : now.AddMinutes(20), _waiting?.Item, now);
    }

    /// <summary>True when the entry follows a planned silence (a gap before it), so it should start at its own time.</summary>
    private bool IsTimed(DayLog log, int index)
    {
        if (index < 0) return false;            // (a track of the day before: it was queued in its own time)
        // the first entry is timed when nothing is scheduled before it: the log does not begin at midnight, or the day before ended early
        if (index == 0) return log.Entries.Count > 0 && (log.Entries[0].PlannedStart - (_dayBeforeEnd ?? log.Date)).TotalSeconds > TimedGapSeconds;
        var prev = log.Entries[index - 1];
        return (log.Entries[index].PlannedStart - prev.PlannedEnd).TotalSeconds > TimedGapSeconds;
    }

    /// <summary>With this entry a clock starts after the time that the default folder filled: the time the clock was given (null: it does not).</summary>
    private DateTime? AfterDefaultFolder(int index)
        => index > 0 && Log!.Entries[index].ClockName != ProgramData.DefaultClockName && Log.Entries[index - 1].ClockName == ProgramData.DefaultClockName
            ? Log.Date.AddMinutes(Log.Entries[index].BlockStart) : null;

    /// <summary>For a song of the default folder: the entry with which the next clock starts (0: none among those that could be queued now).</summary>
    private int ClockAfterFolder(int index)
    {
        if (Log!.Entries[index].ClockName != ProgramData.DefaultClockName) return 0;
        for (int i = index + 1; i < Math.Min(Log.Entries.Count, index + 60); i++) if (Log.Entries[i].ClockName != ProgramData.DefaultClockName) return i;
        return 0;
    }

    /// <summary>If nothing is audible, start the first waiting item once its planned time has come.</summary>
    private void StartIfDue(DateTime now)
    {
        if (_engine.IsPlaying || _engine.IsPaused) return;
        var first = _playlist.Items.FirstOrDefault(i => !i.IsPlayed && !i.IsMissing && !i.AutoTimed);
        if (first == null) return;
        if (_queued.TryGetValue(first, out var entry) && entry.PlannedStart > now.AddSeconds(EarlyToleranceSeconds)
            && IsTimed(Log!, IndexOf(entry)))
            return;     // a planned gap: stay quiet until it is time
        if (ScheduleFirst?.Invoke(now) == true) return;     // a schedule has the same time: it goes first
        _playlist.Play(first);
    }

    private int IndexOf(LogEntry e) => Log == null ? -1 : Log.Entries.IndexOf(e);

    // ---------------------------------------------------------------- loading logs

    private void BeginLoad(DateTime date, DateTime now, bool reposition)
    {
        var log = _logs.Load(date);
        // (made before the clocks were changed: only what is still to come is made again)
        int? again = log?.OutOfDateFrom(_program.Data.PlanOf(date), now);
        string folders = FoldersOf(_program.Data);
        if (log != null && again == null && folders.Length == 0)
        {
            Adopt(log, log, "", now, reposition);
            return;
        }

        _loading = true;
        Status = log != null && again == null ? "Auto: choosing songs from the default folder..." : $"Auto: creating the log for {date:yyyy-MM-dd}...";
        if (again is { } a) Say($"The clocks were changed: planning {date:yyyy-MM-dd} again from {DayTime.Text(a)}");
        else if (log == null) Say($"Creating the log for {date:yyyy-MM-dd}");
        var data = _program.Data.Snapshot();
        var fillFrom = reposition && now > date ? now : date;
        var work = Task.Run(() => WithFolder(data,
            log == null ? CreateLog(date, 0, data)
            : again is { } from ? Make(date, data, log, (s, existing, toPlay) => s.CreateDayFrom(date, from, existing, toPlay)) : log, fillFrom, null));
        Pending = work.ContinueWith(t => _ui.Post(_ =>
        {
            _loading = false;
            if (!Enabled) return;
            if (t.IsFaulted)
            {
                _retryAfter = now.AddSeconds(30);
                Status = "Auto: could not create the log, trying again in 30 seconds";
                Say("Could not create the log: " + t.Exception!.GetBaseException().Message);
                return;
            }
            Adopt(t.Result.Saved, t.Result.Live, folders, now, reposition);
            if (t.Result.Problem.Length > 0) Say(t.Result.Problem);
        }, null), TaskScheduler.Default);
    }

    /// <param name="saved">The day log; <paramref name="log"/> is the same with the songs of the default folder.</param>
    private void Adopt(DayLog saved, DayLog log, string folders, DateTime now, bool reposition)
    {
        // rolling over: where the day before ended, so that its last hour ending early does not start this day before midnight
        if (Log == null || Log.Date != log.Date) _dayBeforeEnd = !reposition && Log is { } prev ? prev.Entries.LastOrDefault()?.PlannedEnd ?? prev.Date : null;
        Log = log;
        _saved = saved;
        _folderSeen = folders;
        _instead = null;
        // reposition: continue with the first entry that has not started yet; rolling over to a new day starts at its beginning
        NextIndex = reposition ? FirstEntryAtOrAfter(log, now) : 0;
        Say($"Following the log for {log.Date:yyyy-MM-dd} ({saved.Entries.Count} tracks, {(int)saved.TotalDuration.TotalHours}:{saved.TotalDuration.Minutes:00}:{saved.TotalDuration.Seconds:00})" +
            (log != saved ? "; the default folder plays between its clocks" : ""));
        LogChanged?.Invoke();
        Tick(now);
    }

    private static int FirstEntryAtOrAfter(DayLog log, DateTime now)
    {
        for (int i = 0; i < log.Entries.Count; i++)
            if (log.Entries[i].PlannedStart >= now) return i;
        return log.Entries.Count;
    }

    private void Say(string text) => Message?.Invoke(text);
}
