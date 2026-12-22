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
/// </summary>
public sealed class AutoProgramRunner
{
    /// <summary>A planned silence longer than this makes the next entry a "timed" one that must not start early.</summary>
    private const double TimedGapSeconds = 20;
    private const double EarlyToleranceSeconds = 2;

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
    /// <summary>The log being followed (null until auto mode has loaded one).</summary>
    public DayLog? Log { get; private set; }
    /// <summary>Index in <see cref="Log"/> of the next entry that will be queued.</summary>
    public int NextIndex { get; private set; }
    public string Status { get; private set; } = "Auto mode is off";
    /// <summary>The background log creation in progress, if any (for tests).</summary>
    public Task? Pending { get; private set; }

    /// <summary>Something noteworthy happened (log created, tracks skipped...).</summary>
    public event Action<string>? Message;
    /// <summary>A different log was loaded, or the one followed was replaced.</summary>
    public event Action? LogChanged;

    /// <summary>"AUTO · clock “Morning” · Songs": how a song that auto mode queued came to be in the playlist.</summary>
    public static string SourceOf(LogEntry e, string mode = "AUTO")
    {
        var parts = new List<string> { mode };
        if (!string.IsNullOrWhiteSpace(e.ClockName)) parts.Add($"clock “{e.ClockName}”");
        if (!string.IsNullOrWhiteSpace(e.Category)) parts.Add(e.Category);
        return string.Join(" · ", parts);
    }

    // ---------------------------------------------------------------- creating logs

    /// <summary>Compile and save the log for a date. With <paramref name="fromHour"/> &gt; 0 an existing log is kept up to that hour.</summary>
    public DayLog CreateLog(DateTime date, int fromHour = 0) => CreateLog(date, fromHour, _program.Data);

    private DayLog CreateLog(DateTime date, int fromHour, ProgramData data)
    {
        var existing = fromHour > 0 ? _logs.Load(date) : null;
        var scheduler = new AutoScheduler(_lib, data, overlapSeconds: _engine.CrossfadeSeconds);
        // a log for a later day: what is still planned until then counts as well
        var now = DateTime.Now;
        var toPlay = new List<LogEntry>();
        for (var d = now.Date; d < date.Date && (date.Date - d).TotalDays <= 31; d = d.AddDays(1))
            if (_logs.Load(d) is { } earlier) toPlay.AddRange(earlier.Entries.Where(e => e.PlannedStart > now && e.PlannedStart < date.Date));
        var log = scheduler.CreateDay(date, fromHour, existing, toPlay);
        _logs.Save(log);
        return log;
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
        if (clearQueue) _playlist.Remove(_playlist.Items.Where(i => !i.IsPlayed && !i.IsCurrent).ToList());
        Log = null;
        NextIndex = 0;
        Say("Auto mode on");
        BeginLoad(now.Date, now, reposition: true);
    }

    public void Disable()
    {
        if (!Enabled) return;
        Enabled = false;
        Status = "Auto mode is off";
        Say("Auto mode off");
    }

    /// <summary>The log of the followed day was re-created: drop what was queued from the old one and pick up the new one.</summary>
    public void Reload(DateTime now)
    {
        if (!Enabled) return;
        RemoveQueuedFromLog();
        BeginLoad((Log?.Date ?? now.Date), now, reposition: true);
    }

    private void RemoveQueuedFromLog()
    {
        var stale = _playlist.Items.Where(i => !i.IsPlayed && !i.IsCurrent && _queued.TryGetValue(i, out _)).ToList();
        if (stale.Count > 0) _playlist.Remove(stale);
    }

    // ---------------------------------------------------------------- the clock tick

    public void Tick(DateTime now)
    {
        if (!Enabled || _loading || now < _retryAfter) return;
        var s = _program.Data.Settings;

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
            return;
        }

        double ahead = _playlist.AheadSeconds();
        double overlap = _engine.CrossfadeSeconds;
        double topUp = Math.Max(1, s.TopUpMinutes) * 60.0;
        int queued = 0, skipped = 0;

        while (NextIndex < Log.Entries.Count && queued < 60)
        {
            var e = Log.Entries[NextIndex];
            double lateness = (now.AddSeconds(ahead) - e.PlannedStart).TotalSeconds;

            if (lateness > s.GapActionMinutes * 60.0)          // gap action: we are too far behind, skip to catch up
            {
                skipped++;
                NextIndex++;
                continue;
            }
            if (ahead >= topUp) break;                          // enough is queued
            if (IsTimed(Log, NextIndex) && lateness < -EarlyToleranceSeconds) break;   // after a planned gap: wait for its time

            if (!File.Exists(e.Path))
            {
                Say($"Skipped {e.DisplayName}: the file is missing");
                NextIndex++;
                continue;
            }

            var info = new TrackInfo { Path = e.Path, Title = e.Title, Artist = e.Artist, Duration = TimeSpan.FromSeconds(e.DurationSeconds) };
            var before = _playlist.Items.Count;
            _playlist.AddTracks(new[] { info }, SourceOf(e));
            if (_playlist.Items.Count > before) _queued.AddOrUpdate(_playlist.Items[^1], e);

            ahead += Math.Max(0, e.DurationSeconds - Math.Min(overlap, e.DurationSeconds / 3));
            NextIndex++;
            queued++;
        }

        if (skipped > 0) Say($"Skipped {skipped} scheduled track{(skipped == 1 ? "" : "s")} to catch up with the clock");
        if (queued > 0 || skipped > 0) _playlist.RecalculateTimes();

        StartIfDue(now);
        _playlist.TrimPlayed(5);

        var next = NextIndex < Log.Entries.Count ? Log.Entries[NextIndex] : null;
        Status = $"Auto: {Log.Date:yyyy-MM-dd}, {NextIndex}/{Log.Entries.Count} queued, {ahead / 60:0.#} min ahead" +
                 (next != null ? $", next to queue {next.PlannedStart:HH:mm:ss}" : "");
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

    /// <summary>If nothing is audible, start the first waiting item once its planned time has come.</summary>
    private void StartIfDue(DateTime now)
    {
        if (_engine.IsPlaying || _engine.IsPaused) return;
        var first = _playlist.Items.FirstOrDefault(i => !i.IsPlayed && !i.IsMissing);
        if (first == null) return;
        if (_queued.TryGetValue(first, out var entry) && entry.PlannedStart > now.AddSeconds(EarlyToleranceSeconds)
            && IsTimed(Log!, IndexOf(entry)))
            return;     // a planned gap: stay quiet until it is time
        _playlist.Play(first);
    }

    private int IndexOf(LogEntry e) => Log == null ? -1 : Log.Entries.IndexOf(e);

    // ---------------------------------------------------------------- loading logs

    private void BeginLoad(DateTime date, DateTime now, bool reposition)
    {
        var log = _logs.Load(date);
        if (log != null)
        {
            Adopt(log, now, reposition);
            return;
        }

        _loading = true;
        Status = $"Auto: creating the log for {date:yyyy-MM-dd}...";
        Say($"Creating the log for {date:yyyy-MM-dd}");
        var work = CreateLogAsync(date);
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
            Adopt(t.Result, now, reposition);
        }, null), TaskScheduler.Default);
    }

    private void Adopt(DayLog log, DateTime now, bool reposition)
    {
        // rolling over: where the day before ended, so that its last hour ending early does not start this day before midnight
        if (Log == null || Log.Date != log.Date) _dayBeforeEnd = !reposition && Log is { } prev ? prev.Entries.LastOrDefault()?.PlannedEnd ?? prev.Date : null;
        Log = log;
        // reposition: continue with the first entry that has not started yet; rolling over to a new day starts at its beginning
        NextIndex = reposition ? FirstEntryAtOrAfter(log, now) : 0;
        Say($"Following the log for {log.Date:yyyy-MM-dd} ({log.Entries.Count} tracks, {(int)log.TotalDuration.TotalHours}:{log.TotalDuration.Minutes:00}:{log.TotalDuration.Seconds:00})");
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
