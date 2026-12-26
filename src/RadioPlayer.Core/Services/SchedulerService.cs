using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.YouTube;

namespace RadioPlayer.Core.Services;

/// <summary>One time of one schedule on one day (Coming up, the Timeline).</summary>
public sealed record ScheduleOccurrence(ScheduledEvent Event, ScheduleTime Time, DateTime At, DateTime? End, string Key, bool Skipped)
{
    public string Label => ScheduledEvent.Clock(Time.At);
}

/// <summary>A schedule whose time has come (or "Play now"): handed to the <see cref="ScheduleRunner"/>.</summary>
public sealed class ScheduleFire
{
    public required ScheduledEvent Event { get; init; }
    /// <summary>"07:00" — the time it plays for.</summary>
    public required string Label { get; init; }
    /// <summary>"yyyy-MM-dd hh:mm:ss"; "" for "Play now".</summary>
    public string Key { get; init; } = "";
    /// <summary>When its songs start (before it, the music fades out).</summary>
    public DateTime StartAt { get; init; }
    /// <summary>Its "until": the scheduled songs stop then.</summary>
    public DateTime? EndAt { get; init; }
    /// <summary>False for "Play now" (to try it): a folder's songs are not counted.</summary>
    public bool Counted { get; init; } = true;
}

/// <summary>A song to play for a schedule: where it plays from, its name, and (a folder's, played in turn) its whole path in the folder.</summary>
public sealed record ScheduleSongToPlay(string Path, string Title, string Rel);

public enum SongOutcome { Played, Skipped, NotReached, TakenOut }

/// <summary>
/// The Scheduler (BK Audio Player's): holds the schedules (schedule.json), says when one is due (<see cref="Due"/>), works out the
/// songs of a time (its running order: songs, and folders each in turn), keeps the schedule log, and copies network / USB songs to this computer.
/// Rules: a time plays once; a missed time is not played late, except within 2 minutes — with an "until", it still starts late
/// until 30 seconds before it; a time whose "until" is after midnight still starts the next day; with "fade before" the time is
/// handed over that many seconds early (the music fades out until the time). Times and songs can be skipped beforehand.
/// </summary>
public sealed class SchedulerService : IDisposable
{
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(2), EndMargin = TimeSpan.FromSeconds(30);
    public const double UnknownSongSeconds = 240;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly string _file;
    private readonly SynchronizationContext _ui;
    private Timer? _timer;
    private DateTime _lastTexts, _lastCopyTry;
    private readonly Dictionary<string, double> _lengths = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<ScheduledEvent> Events { get; } = new();

    /// <summary>The Scheduler is on (Settings › Scheduler): off, no schedule plays.</summary>
    public bool On { get; set; } = true;

    public ScheduleLog Log { get; }
    public ScheduleCopies Copies { get; }

    /// <summary>The clock (tests give their own).</summary>
    public Func<DateTime> Now { get; set; } = () => DateTime.Now;
    public Random Rand { get; set; } = new();
    /// <summary>A song's length in seconds (0: can't be read).</summary>
    public Func<string, double> Measure { get; set; } = p => { try { return TrackInfo.Read(p).Duration.TotalSeconds; } catch { return 0; } };

    /// <summary>A schedule's time has come (on the UI thread).</summary>
    public event Action<ScheduleFire>? Due;
    /// <summary>The schedules or what is shown about them changed (lists, Coming up).</summary>
    public event Action? Changed;
    /// <summary>A message for the status bar.</summary>
    public event Action<string>? Message;

    public SchedulerService(SynchronizationContext ui, string? file = null, string? logDir = null, ScheduleCopies? copies = null)
    {
        _ui = ui;
        _file = file ?? Path.Combine(AppSettings.DataDir, "schedule.json");
        Log = new ScheduleLog(logDir ?? Path.Combine(Path.GetDirectoryName(_file)!, "Schedule log"));
        Copies = copies ?? new ScheduleCopies(mapFile: Path.Combine(Path.GetDirectoryName(_file)!, "schedule-copies.json"));
        Copies.Log += l => Log.Write(l);
        Copies.Message += m => Message?.Invoke(m);
        Events.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (ScheduledEvent ev in e.NewItems) ev.PropertyChanged += EventPropertyChanged;
            if (e.OldItems != null) foreach (ScheduledEvent ev in e.OldItems) ev.PropertyChanged -= EventPropertyChanged;
        };
        Load();
    }

    private void EventPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is ScheduledEvent ev && e.PropertyName == nameof(ScheduledEvent.IsExpanded) && ev.IsExpanded) ev.DetailText = Describe(ev, Now());
    }

    public void Start()
    {
        _timer ??= new Timer(_ => _ui.Post(__ => Tick(Now()), null), null, 1000, 1000);
        RefreshTexts(Now());
        _ = RefreshFoldersAsync();
        _ = Copies.SyncAsync(() => Events.ToList());
    }

    // ================================================================ times

    /// <summary>The end of a time on a day — or null (no "until": the songs play to their end).</summary>
    public static DateTime? EndOf(ScheduleTime t, DateTime day) => t.Length is { } len ? day.Date + t.At + len : null;

    /// <summary>How late a time may still start: within 2 minutes; with an "until", until 30 seconds before it.</summary>
    public static TimeSpan LateLimit(ScheduleTime t)
    {
        if (t.Length is not { } len) return Grace;
        var limit = len - EndMargin;
        var half = TimeSpan.FromTicks(len.Ticks / 2);
        return limit > half ? limit : half;
    }

    /// <summary>Seconds before its time the music fades out (the player's card, songs that cut in).</summary>
    public static TimeSpan PreOf(ScheduledEvent ev)
        => ev.OnMainCard && ev.Start == ScheduleStart.Cut && ev.Source != ScheduleSource.Stop && !ev.Replace ? TimeSpan.FromSeconds(ev.FadeBefore) : TimeSpan.Zero;

    /// <summary>Checks every schedule against <paramref name="now"/>; raises <see cref="Due"/> for each one whose time has come. Public for tests.</summary>
    public IReadOnlyList<ScheduleFire> Tick(DateTime now)
    {
        var fired = new List<ScheduleFire>();
        bool changed = false;
        if (On)
        {
            foreach (var ev in Events.ToList())
            {
                if (!ev.Enabled) continue;
                for (int d = -1; d <= 1; d++)             // (tomorrow: just after midnight the "fade before" begins today)
                {
                    var day = now.Date.AddDays(d);
                    if (!ev.PlaysOn(day)) continue;
                    foreach (var t in ev.Times.ToList())
                    {
                        var at = day + t.At;
                        string key = ScheduledEvent.Key(day, t.At);
                        if (ev.Fired.Contains(key)) continue;
                        if (now < at - PreOf(ev)) continue;
                        if (now - at >= LateLimit(t)) continue;                   // missed (the player was closed): not played late
                        var end = EndOf(t, day);
                        if (ev.Skips.Contains(key))
                        {
                            if (now < at) continue;
                            MarkFired(ev, key);
                            changed = true;
                            Log.Write($"·  “{NameOf(ev)}” at {ScheduledEvent.Clock(t.At)} — skipped beforehand (Coming up › Skip): nothing played");
                            continue;
                        }
                        if (end != null && now >= end - TimeSpan.FromSeconds(1)) continue;
                        MarkFired(ev, key);
                        changed = true;
                        var fire = new ScheduleFire { Event = ev, Label = ScheduledEvent.Clock(t.At), Key = key, StartAt = at, EndAt = end };
                        fired.Add(fire);
                    }
                }
            }
        }
        if (changed) Save();
        foreach (var f in fired) Due?.Invoke(f);
        if (changed || now - _lastTexts > TimeSpan.FromSeconds(20) || now.Minute != _lastTexts.Minute) RefreshTexts(now);
        if (now - _lastCopyTry > TimeSpan.FromMinutes(1))
        {
            _lastCopyTry = now;
            if (Copies.WaitingCount(Events) > 0) _ = Copies.SyncAsync(() => Events.ToList());
        }
        return fired;
    }

    private static void MarkFired(ScheduledEvent ev, string key)
    {
        ev.Fired.Add(key);
        if (ev.Fired.Count > 20) ev.Fired.RemoveRange(0, ev.Fired.Count - 20);
    }

    /// <summary>The next time a schedule plays (within 8 days), or null.</summary>
    public DateTime? NextRun(ScheduledEvent ev, DateTime from)
    {
        if (!ev.Enabled || ev.Times.Count == 0) return null;
        for (int d = -1; d < 8; d++)
        {
            var day = from.Date.AddDays(d);
            if (!ev.PlaysOn(day)) continue;
            foreach (var t in ev.Times.OrderBy(t => t.At))
            {
                var at = day + t.At;
                string key = ScheduledEvent.Key(day, t.At);
                if (ev.Skips.Contains(key)) continue;
                if (at > from || (from - at < LateLimit(t) && !ev.Fired.Contains(key))) return at;
            }
        }
        return null;
    }

    /// <summary>The times between two moments (enabled schedules; with the Scheduler on), in order; also skipped ones (marked).</summary>
    public IReadOnlyList<ScheduleOccurrence> Upcoming(DateTime from, DateTime until)
    {
        var list = new List<ScheduleOccurrence>();
        if (!On) return list;
        foreach (var ev in Events)
        {
            if (!ev.Enabled) continue;
            for (var day = from.Date.AddDays(-1); day <= until.Date; day = day.AddDays(1))
            {
                if (!ev.PlaysOn(day)) continue;
                foreach (var t in ev.Times)
                {
                    var at = day + t.At;
                    string key = ScheduledEvent.Key(day, t.At);
                    if (at > until || ev.Fired.Contains(key)) continue;
                    if (at < from && from - at >= TimeSpan.FromSeconds(1)) continue;
                    list.Add(new ScheduleOccurrence(ev, t, at, EndOf(t, day), key, ev.Skips.Contains(key)));
                }
            }
        }
        return list.OrderBy(o => o.At).ThenBy(o => o.Event.Name).ToList();
    }

    // ================================================================ words

    private static string NameOf(ScheduledEvent ev) => string.IsNullOrWhiteSpace(ev.Name) ? "Schedule" : ev.Name;

    private static readonly string[] DayShort = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

    /// <summary>"07:00, 13:00, 19:00 – 19:30 · every day".</summary>
    public string WhenWords(ScheduledEvent ev, DateTime now)
    {
        string times = ev.Times.Count == 0 ? "no time yet" : string.Join(", ", ev.Times.OrderBy(t => t.At).Select(t => t.Text));
        return $"{times} · {DaysWords(ev, now)}";
    }

    public static string DaysWords(ScheduledEvent ev, DateTime now) => ev.Repeat switch
    {
        ScheduleRepeat.Daily => "every day",
        ScheduleRepeat.Date => ev.Date?.Date == now.Date ? "today only" : ev.Date is { } d ? $"on {d:ddd d MMM yyyy}" : "on a date",
        _ => ev.Days == DayFlags.All ? "every day" : ev.Days == DayFlags.Weekdays ? "Mon – Fri" : ev.Days == (DayFlags.Saturday | DayFlags.Sunday) ? "Sat, Sun"
            : string.Join(", ", Enumerable.Range(0, 7).Where(i => (ev.Days & (DayFlags)(1 << i)) != 0).Select(i => DayShort[i]))
    };

    public string CardWords(ScheduledEvent ev) => ev.OnMainCard ? "the player's sound card" : $"{(ev.CardName.Length > 0 ? ev.CardName : "another sound card")}, alongside the music";

    /// <summary>"2 songs: Traffic jingle · Silence prayer" / "2 songs at random from “Bhajans” · 37 of 120 played" / "3 lines: Jingle · 1 song from “Telugu” · …" / "the music stops".</summary>
    public string SongsWords(ScheduledEvent ev)
    {
        switch (ev.Source)
        {
            case ScheduleSource.Stop:
                return "the music stops";
            default:
            {
                int n = ev.Songs.Count;
                if (n == 0) return "no songs yet";
                if (n == 1 && ev.Songs[0].Turn is { } t)
                    return $"{t.HowMany} {t.OrderWords} from “{ev.Songs[0].Title}”{(t.Rot is { Total: > 0 } r ? $" · {r.Played.Count} of {r.Total} played" : "")}";
                var names = ev.Songs.Take(3).Select(SchedulePlan.LineWords);
                return $"{SchedulePlan.CountWords(ev)}: {string.Join(" · ", names)}{(n > 3 ? $" + {n - 3} more" : "")}";
            }
        }
    }

    /// <summary>How it comes in and what follows, in words.</summary>
    public static string HowWords(ScheduledEvent ev)
    {
        if (ev.Source == ScheduleSource.Stop) return ev.OnMainCard ? "the music fades out and stops" : "the other card stops";
        if (!ev.OnMainCard) return $"they play on the other card alongside the music, at volume {ev.Volume}";
        if (ev.Replace) return "the playlist is cleared, the songs become the new playlist and play";
        if (ev.Start == ScheduleStart.Over) return "they play over the music, which goes quieter";
        string start = ev.Start == ScheduleStart.AfterSong ? "they play when the playing song ends"
            : ev.FadeBefore > 0 ? $"the music fades out from {ev.FadeBefore} s before, the songs play" : "the music fades out, the songs play";
        string after = ev.After switch
        {
            ScheduleAfter.Resume when ev.Start != ScheduleStart.AfterSong => "then back to the song that was playing, where it was",
            ScheduleAfter.Stop => "then the music stops",
            _ => "then the next song of the playlist"
        };
        return $"{start}, {after}";
    }

    /// <summary>The words in the list's narrow "Next" column: "07:00" (today), "Mon 07:00", "done", "off" (this one, or the whole Scheduler).</summary>
    public string NextWords(ScheduledEvent ev, DateTime now)
    {
        if (ev.Repeat == ScheduleRepeat.Date && ev.Date?.Date < now.Date) return "done";
        if (!ev.Enabled || !On) return "off";
        var n = NextRun(ev, now);
        if (n == null) return ev.Repeat == ScheduleRepeat.Date ? "done" : "—";
        string t = ScheduledEvent.Clock(n.Value.TimeOfDay);
        return n.Value.Date == now.Date ? t : $"{n.Value:ddd} {t}";
    }

    /// <summary>The plain-words description of a schedule (its row opened in the Scheduler).</summary>
    public string Describe(ScheduledEvent ev, DateTime now)
    {
        var parts = new List<string>
        {
            $"When: at {(ev.Times.Count == 0 ? "no time yet" : string.Join(", ", ev.Times.OrderBy(t => t.At).Select(t => t.Text)))} {DaysWords(ev, now)}.",
            ev.Source == ScheduleSource.Stop ? "Songs: none — the music stops."
                : $"Songs{(ev.Songs.Count > 1 ? SchedulePlan.MixWords(ev.Mix) : "")}: {string.Join(" · ", ev.Songs.Select(l => l.Turn is { } t ? $"{t.HowMany} {t.OrderWords} from “{l.Title}”" : l.Title))}."
                  + (ev.HasFolders ? " No song of a folder (and its subfolders) plays again until every song of it has played." : ""),
        };
        if (ev.HasFolders)
            foreach (var line in ev.Songs)
                if (line.Turn is { Rot: { } r } t)
                    parts.Add($"“{line.Title}”, round {Math.Max(1, r.Round)}: {r.Played.Count} of {r.Total} played{(r.Next.Count > 0 ? " · next: " + string.Join(" · ", r.Next.Select(f => ScheduledEvent.SongName(f))) : "")}{(r.Long > 0 ? $" · {r.Long} too long for {t.Minutes} min, left out" : "")}.");
        if (ev.Source == ScheduleSource.Songs && ev.OnePerTime && ev.Songs.Count > 1)
            parts.Add($"Next line: {SchedulePlan.LineWords(ev.Songs[Math.Clamp(ev.NextLine, 0, ev.Songs.Count - 1)])}.");
        parts.Add($"Where: {CardWords(ev)}.");
        parts.Add($"How: {HowWords(ev)}.");
        var n = NextRun(ev, now);
        parts.Add(!On ? "Now: the Scheduler is off — nothing plays until it is on again."
            : !ev.Enabled ? "Now: this schedule is off."
            : n == null ? "Now: no time to come." : $"Now: on — next {(n.Value.Date == now.Date ? "today" : n.Value.Date == now.Date.AddDays(1) ? "tomorrow" : n.Value.ToString("ddd d MMM"))} {ScheduledEvent.Clock(n.Value.TimeOfDay)}.");
        var last = LastTimes(ev, 3);
        if (last.Count > 0) parts.Add("Last times: " + string.Join(" · ", last) + ".");
        return string.Join("  ", parts);
    }

    /// <summary>The last lines of the schedule log about this schedule (started / ended).</summary>
    public IReadOnlyList<string> LastTimes(ScheduledEvent ev, int count)
    {
        string tag = $"“{NameOf(ev)}”";
        return Log.Read(2).Where(l => l.Text.StartsWith("■") && l.Text.Contains(tag))
            .TakeLast(count).Select(l => $"{l.Day:ddd d MMM} {l.Time[..5]} {l.Text.TrimStart('■', ' ').Replace(tag + " ", "")}").ToList();
    }

    /// <summary>The texts the lists show (When, What, Next; an opened row's description).</summary>
    public void RefreshTexts(DateTime now)
    {
        _lastTexts = now;
        foreach (var ev in Events)
        {
            ev.WhenText = WhenWords(ev, now);
            ev.WhatText = $"{SongsWords(ev)} · {CardWords(ev)}";
            ev.NextText = NextWords(ev, now);
            ev.IsDone = ev.Repeat == ScheduleRepeat.Date && ev.Date?.Date < now.Date;
            if (ev.IsExpanded) ev.DetailText = Describe(ev, now);
        }
        Changed?.Invoke();
    }

    /// <summary>"Scheduler on · 3 schedules · next: today 13:00 “Traffic control”".</summary>
    public string Summary(DateTime now)
    {
        int n = Events.Count;
        if (n == 0) return "No schedules yet.";
        var next = Events.Select(e => (Ev: e, At: NextRun(e, now))).Where(x => x.At != null).OrderBy(x => x.At).FirstOrDefault();
        string head = $"{n} schedule{(n == 1 ? "" : "s")}";
        if (!On) return head + " · the Scheduler is off: nothing plays until it is on again.";
        if (next.Ev == null) return head + " · no time to come.";
        var at = next.At!.Value;
        string day = at.Date == now.Date ? "today" : at.Date == now.Date.AddDays(1) ? "tomorrow" : at.ToString("ddd d MMM");
        return $"{head} · next: {day} {ScheduledEvent.Clock(at.TimeOfDay)} “{NameOf(next.Ev)}”";
    }

    // ================================================================ the songs of a time

    /// <summary>
    /// The songs a time plays, from its running order (song skips taken out; a folder's picked in turn and counted). A folder that can't
    /// be read or has no song is left out and the rest plays; with one line each time, the line after it plays. Null: nothing to play (logged).
    /// </summary>
    public async Task<IReadOnlyList<ScheduleSongToPlay>?> ResolveAsync(ScheduleFire fire)
    {
        var ev = fire.Event;
        string head = $"▶  “{NameOf(ev)}” at {fire.Label}{(fire.Counted ? "" : " (Play now — tried by hand, not counted)")}";
        string tail = (fire.EndAt is { } e ? $", until {ScheduledEvent.Clock(e.TimeOfDay)}" : "") + (ev.OnMainCard ? "" : $" · on {CardWords(ev)}");
        var skipped = fire.Key.Length > 0 && ev.SongSkips.TryGetValue(fire.Key, out var sk) ? sk.ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>();

        if (ev.Source == ScheduleSource.Stop)
        {
            Log.Write($"{head} — the music stops{tail}");
            return Array.Empty<ScheduleSongToPlay>();
        }

        // ---- the folders are read, their next songs checked (chosen again when they are no longer right)
        var pools = new Dictionary<ScheduleSong, List<string>>();
        var bad = new Dictionary<ScheduleSong, string>();
        if (ev.OnePerTime)
        {
            for (int tries = 0; tries < ev.Songs.Count; tries++)
            {
                var line = ev.Songs[Math.Clamp(ev.NextLine, 0, ev.Songs.Count - 1)];
                if (line.Turn == null) break;
                pools = ChooseNext(ev, await ScanAsync(new[] { line }));
                if (!ev.Songs.Contains(line)) { tries = -1; pools.Clear(); bad.Clear(); continue; }        // (saved again in the editor meanwhile)
                if (Trouble(line, pools) is not { } why) break;
                bad[line] = why;
                ev.NextLine = (ev.NextLine + 1) % ev.Songs.Count;
            }
        }
        else
        {
            if (ev.HasFolders) pools = ChooseNext(ev, await ScanAsync(ev.Songs));
            foreach (var line in ev.Songs)
                if (line.Turn != null && Trouble(line, pools) is { } why) bad[line] = why;
        }

        // ---- the songs of this time
        var now = new List<PlannedSong>();
        var off = new List<PlannedSong>();
        foreach (var p in SchedulePlan.Songs(ev))
        {
            if (!p.IsKnown || p.Line == null || bad.ContainsKey(p.Line)) continue;
            bool skip = skipped.Contains(p.Key) || (p.Line.From != null && skipped.Contains(p.Line.Path));
            (skip ? off : now).Add(p);
        }
        var lines = new List<string> { $"{head} — {TimeWords(ev, now)}{tail}" };
        foreach (var (line, why) in bad)
        {
            string left = now.Count > 0 ? "left out, the rest plays" : off.Count > 0 ? "left out" : "nothing played";
            lines.Add($"     ✕ {why} ({line.Path}) — {left}");
            Message?.Invoke($"Scheduler: “{NameOf(ev)}” — {why}{(now.Count > 0 ? ": it is left out, the rest plays" : ", so nothing played")}");
        }
        foreach (var line in ev.Songs.Where(l => l.Turn?.Rot != null && !bad.ContainsKey(l)))
        {
            var picks = now.Where(p => p.Line == line).Select(p => p.Title).ToList();
            if (picks.Count == 0) continue;
            var rot = line.Turn!.Rot!;
            lines.Add($"     “{line.Title}”, round {Math.Max(1, rot.Round)}: {rot.Played.Count} of {(rot.Total > 0 ? rot.Total : rot.Next.Count)} songs had played · picked: {string.Join(" · ", picks)}");
        }
        if (off.Count > 0) lines.Add($"     skipped beforehand (Coming up): {string.Join(" · ", off.Select(p => p.Title))}{(off.Any(p => p.FromFolder) ? " — a folder's song is not counted, it comes another time" : "")}");
        if (now.Count == 0)
        {
            if (off.Count > 0) lines.Add("     every song was skipped — nothing played");
            else if (bad.Count == 0) lines.Add("     ✕ no songs — nothing played");
            Log.Write(lines.ToArray());
            Save();
            return null;
        }
        Log.Write(lines.ToArray());

        var songs = new List<ScheduleSongToPlay>();
        foreach (var p in now)
        {
            if (p.FromFolder)
            {
                songs.Add(new ScheduleSongToPlay(Copies.FolderPath(p.Line!.Path, p.Rel), p.Title, SchedulePlan.FullPath(p.Line, p.Rel)));
                continue;
            }
            var s = p.Line!;
            string path = s.Path;
            // the copy here is gone but its drive is there: from the drive
            if (s.From != null && !File.Exists(path) && await Task.Run(() => File.Exists(s.From))) path = s.From;
            songs.Add(new ScheduleSongToPlay(path, p.Title, ""));
        }
        if (fire.Counted && (ev.HasFolders || ev.Mix != ScheduleMix.All)) Count(ev, now, pools);
        return songs;
    }

    /// <summary>"3 songs", "2 songs at random from the folder “Bhajans”", "4 songs, from line 2 of 3".</summary>
    private static string TimeWords(ScheduledEvent ev, List<PlannedSong> songs)
    {
        if (ev.Songs.Count == 1 && ev.Songs[0].Turn is { } t) return $"from the {CategorySource.Word(ev.Songs[0].Path)} “{ev.Songs[0].Title}”, {t.HowMany} {t.OrderWords}";
        string count = $"{songs.Count} song{(songs.Count == 1 ? "" : "s")}";
        if (ev.Songs.Count < 2) return count;
        if (ev.OnePerTime) return $"{count}, line {Math.Clamp(ev.NextLine, 0, ev.Songs.Count - 1) + 1} of {ev.Songs.Count}";
        return ev.Mix == ScheduleMix.Shuffle ? count + ", shuffled" : count;
    }

    /// <summary>
    /// Counted at once, when the time comes (written now: a restart doesn't play them again in this round): the songs count as played for
    /// every line with their folder, the next songs are chosen, and the next line or order.
    /// </summary>
    private void Count(ScheduledEvent ev, List<PlannedSong> songs, Dictionary<ScheduleSong, List<string>> pools)
    {
        var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var taken = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ev.Songs)
        {
            if (line.Turn is not { Rot: { } rot } turn) continue;
            var others = Taken(taken, line);
            var picks = songs.Where(p => p.FromFolder && string.Equals(p.Line!.Path, line.Path, StringComparison.OrdinalIgnoreCase)).Select(p => p.Rel).Distinct().ToList();
            int round = rot.Round;
            if (picks.Count > 0 && pools.TryGetValue(line, out var pool))
            {
                var limit = ScheduleRotation.Limit.Of(turn, rot.Len);
                ScheduleRotation.Advance(pool, rot, picks.Where(pool.Contains).ToList());
                if (songs.Any(p => p.Line == line) || !ScheduleRotation.NextValid(pool, rot, limit, others))
                    rot.Next = ScheduleRotation.Pick(pool, rot, limit, turn.Order, Rand, others);
            }
            else if (picks.Count > 0)
            {
                // (the folder can't be read now: its songs were copied here before)
                rot.Played = rot.Played.Union(picks).ToList();
                rot.Last = picks;
                rot.Next = new();
                if (rot.Total > 0 && rot.Played.Count >= rot.Total) { rot.Played = new(); rot.Round++; }
            }
            if (rot.Round > round && said.Add(line.Path)) Log.Write($"     every song of “{line.Title}” has now been picked — round {rot.Round} begins");
            others.UnionWith(rot.Next);
        }
        SchedulePlan.Advance(ev, Rand);
        Save();
        RefreshTexts(Now());
        _ = Copies.SyncAsync(() => Events.ToList());
    }

    private static HashSet<string> Taken(Dictionary<string, HashSet<string>> taken, ScheduleSong line)
        => taken.TryGetValue(line.Path, out var t) ? t : taken[line.Path] = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// The next songs of every folder that was read (<paramref name="another"/>: other songs for these lines); two lines with the same folder
    /// don't choose the same song. Returns the songs each line can play.
    /// </summary>
    private Dictionary<ScheduleSong, List<string>> ChooseNext(ScheduledEvent ev, Dictionary<string, FolderScan> scans, Func<ScheduleSong, bool>? another = null)
    {
        var pools = new Dictionary<ScheduleSong, List<string>>();
        var taken = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ev.Songs)
        {
            if (line.Turn is not { } turn) continue;
            var others = Taken(taken, line);
            if (scans.TryGetValue(line.Path, out var scan) && scan.Files != null)
                pools[line] = ScheduleRotation.Refresh(turn, scan.Files, scan.Len, Rand, another?.Invoke(line) == true, others);
            if (turn.Rot != null) others.UnionWith(turn.Rot.Next);
        }
        return pools;
    }

    /// <summary>Why a folder line has nothing to play now (null: it has).</summary>
    private string? Trouble(ScheduleSong line, Dictionary<ScheduleSong, List<string>> pools)
    {
        if (pools.TryGetValue(line, out var pool))
            return pool.Count > 0 ? null
                : line.Turn!.Rot is { Long: > 0 } ? $"no song of the {CategorySource.Word(line.Path)} “{line.Title}” is short enough for {line.Turn.Minutes} min"
                : $"no songs in the {CategorySource.Word(line.Path)} “{line.Title}”";
        // the folder can't be read now (a NAS that is off, a pendrive taken out): the next songs copied here still play
        return NextAreHere(line) ? null : CategorySource.Is(line.Path) ? $"the category “{line.Title}” is not in the database" : $"the folder “{line.Title}” can’t be read now";
    }

    private bool NextAreHere(ScheduleSong line)
        => line.Turn?.Rot is { Next.Count: > 0 } rot && rot.Next.All(r => Copies.CopyOf(SchedulePlan.FullPath(line, r)) is { } l && File.Exists(l));

    private sealed record FolderScan(List<string>? Files, Dictionary<string, double> Len);

    /// <summary>
    /// The songs of the folders of these lines (Files null: it can't be read now) and, with "minutes", their lengths — read away from the
    /// UI thread, the folders side by side, each once. A folder whose next songs are copied here is not waited for long (its drive may be gone).
    /// </summary>
    private async Task<Dictionary<string, FolderScan>> ScanAsync(IEnumerable<ScheduleSong> lines)
    {
        var measure = Measure;
        var work = new Dictionary<string, Task<FolderScan>>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in lines.Where(l => l.Turn != null).GroupBy(l => l.Path, StringComparer.OrdinalIgnoreCase))
        {
            bool time = g.Any(l => l.Turn!.ByTime);
            var known = new Dictionary<string, double>();
            foreach (var l in g)
                if (l.Turn!.Rot?.Len is { } len)
                    foreach (var kv in len) known[kv.Key] = kv.Value;
            work[g.Key] = OneAsync(g.Key, time, known, TimeSpan.FromSeconds(g.All(NextAreHere) ? 5 : 60));
        }
        await Task.WhenAll(work.Values);
        return work.ToDictionary(kv => kv.Key, kv => kv.Value.Result, StringComparer.OrdinalIgnoreCase);

        async Task<FolderScan> OneAsync(string folder, bool time, Dictionary<string, double> known, TimeSpan wait)
        {
            var read = Task.Run(() =>
            {
                var len = new Dictionary<string, double>(known);
                var files = string.IsNullOrEmpty(folder) ? null : FolderQueue.Scan(folder, sub: true);
                if (files != null && time)
                {
                    var have = files.ToHashSet(StringComparer.Ordinal);
                    foreach (var k in len.Keys.Where(k => !have.Contains(k)).ToList()) len.Remove(k);
                    foreach (var f in files)
                    {
                        if (len.TryGetValue(f, out var d) && d > 0) continue;
                        d = measure(Path.Combine(folder, f.Replace('/', Path.DirectorySeparatorChar)));
                        if (d > 0) len[f] = Math.Round(d * 10) / 10;
                    }
                }
                return new FolderScan(files, len);
            });
            var done = await Task.WhenAny(read, Task.Delay(wait));
            return done == read ? read.Result : new FolderScan(null, known);
        }
    }

    /// <summary>The folders of every schedule read again (their rounds and next songs).</summary>
    public async Task RefreshFoldersAsync()
    {
        foreach (var ev in Events.Where(e => e.HasFolders).ToList()) await RefreshRotationAsync(ev);
        RefreshTexts(Now());
        _ = Copies.SyncAsync(() => Events.ToList());
    }

    /// <summary>A schedule's folders read again; the next songs chosen when needed (<paramref name="another"/>: other songs for the next time). False: none can be read.</summary>
    public async Task<bool> RefreshRotationAsync(ScheduledEvent ev, bool another = false)
    {
        if (!ev.HasFolders) return false;
        var scans = await ScanAsync(ev.Songs);
        var coming = SchedulePlan.Songs(ev).Select(p => p.Line).ToHashSet();
        ChooseNext(ev, scans, another ? coming.Contains : null);
        Save();
        return scans.Values.Any(s => s.Files != null);
    }

    // ================================================================ what happened (the runner says)

    /// <summary>A scheduled song left: played (to its end, or more than half), skipped, not reached, or taken out.</summary>
    public void ReportSong(ScheduledEvent ev, string label, string title, SongOutcome outcome, string why, DateTime? from, DateTime? to, double secs, double dur, string rel, bool counted)
    {
        string T(DateTime? d) => d?.ToString("HH:mm:ss") ?? "";
        if (outcome == SongOutcome.Played)
        {
            string part = dur > 0 && Math.Abs(dur - secs) > 3 ? $" of {ScheduleLog.Length(dur)}" : "";
            Log.Write($"     ♪ played       {title} — {T(from)}–{T(to)} ({ScheduleLog.Length(secs)}{part}){(why.Length > 0 ? " · " + why : "")}");
            return;
        }
        string what = outcome == SongOutcome.TakenOut ? "taken out  " : outcome == SongOutcome.NotReached ? "not played " : "skipped    ";
        string when = from != null ? $" — {T(from)}–{T(to)}, after {ScheduleLog.Length(secs)}{(dur > 0 ? " of " + ScheduleLog.Length(dur) : "")}" : "";
        bool fold = rel.Length > 0 && counted;
        Log.Write($"     ⤼ {what}  {title}{when}{(why.Length > 0 ? $" ({why})" : "")}{(fold ? " · not counted: it comes another time" : "")}");
        // a folder's song that was counted when its time came but didn't play: not counted any more, so it comes another time
        if (!fold) return;
        int back = 0;
        foreach (var line in ev.Songs)
            if (line.Turn?.Rot is { } rot) back += rot.Played.RemoveAll(r => string.Equals(SchedulePlan.FullPath(line, r), rel, StringComparison.OrdinalIgnoreCase));
        if (back > 0) { Save(); RefreshTexts(Now()); }
    }

    /// <summary>A time's scheduled songs are over: how it ended, and what followed.</summary>
    public void ReportEnd(ScheduledEvent ev, string label, string how, string then, int played, int skipped, DateTime from, DateTime to)
    {
        int mins = (int)Math.Round((to - from).TotalMinutes);
        Log.Write($"■  “{NameOf(ev)}” at {label} {how} — {played} played{(skipped > 0 ? $", {skipped} skipped" : "")} · {from:HH:mm}–{to:HH:mm} ({mins} min){(then.Length > 0 ? " · then " + then : "")}");
        RefreshTexts(Now());
    }

    public void Note(ScheduledEvent? ev, string text) => Log.Write($"·  {(ev != null ? $"“{NameOf(ev)}”: " : "")}{text}");

    // ================================================================ Coming up: skipping and swapping

    /// <summary>Skips a time (or, <paramref name="wholeDay"/>, all its times that day).</summary>
    public string Skip(ScheduledEvent ev, string key, bool wholeDay = false)
    {
        var keys = new List<string> { key };
        if (wholeDay && DateTime.TryParse(key[..10], out var day) && ev.PlaysOn(day))
            keys.AddRange(ev.Times.Select(t => ScheduledEvent.Key(day, t.At)));
        ev.Skips = KeepRecent(ev.Skips.Concat(keys).Distinct()).ToList();
        Save();
        string time = Label(key);
        bool many = wholeDay && keys.Distinct().Count() > 1;
        Log.Write($"·  Coming up: “{NameOf(ev)}” {(many ? $"— all its times on {key[..10]} skipped" : $"at {time} ({key[..10]}) will be skipped")}");
        RefreshTexts(Now());
        string on = key.StartsWith(Now().ToString("yyyy-MM-dd"), StringComparison.Ordinal) ? "" : $" on {DateTime.Parse(key[..10], System.Globalization.CultureInfo.InvariantCulture).ToString("ddd d MMMM", System.Globalization.CultureInfo.InvariantCulture)}";
        return many ? $"“{NameOf(ev)}” skipped{(on.Length > 0 ? on : " today")}" : $"“{NameOf(ev)}” at {time}{on} skipped";
    }

    public string Unskip(ScheduledEvent ev, string key)
    {
        ev.Skips = ev.Skips.Where(k => k != key).ToList();
        Save();
        Log.Write($"·  Coming up: “{NameOf(ev)}” at {Label(key)} ({key[..10]}) — skip undone, it plays");
        RefreshTexts(Now());
        return $"“{NameOf(ev)}” at {Label(key)} plays again";
    }

    /// <summary>Skips one song of one time (or undoes it); <paramref name="song"/>: its key (<see cref="PlannedSong"/>). A folder's song: it is not counted, it comes another time.</summary>
    public string SkipSong(ScheduledEvent ev, string key, string song, bool on = true)
    {
        var all = ev.SongSkips.Where(kv => kv.Key.Length >= 10 && string.CompareOrdinal(kv.Key[..10], Now().Date.AddDays(-1).ToString("yyyy-MM-dd")) >= 0)
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        var cur = all.TryGetValue(key, out var l) ? l.ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (on) cur.Add(song); else cur.Remove(song);
        if (cur.Count > 0) all[key] = cur.TakeLast(200).ToList(); else all.Remove(key);
        ev.SongSkips = all;
        Save();
        var planned = SchedulePlan.Songs(ev).FirstOrDefault(p => string.Equals(p.Key, song, StringComparison.OrdinalIgnoreCase));
        string nm = planned?.Title ?? ScheduledEvent.SongName(SchedulePlan.PathOf(song));
        Log.Write($"·  Coming up: “{NameOf(ev)}” at {Label(key)} — “{nm}” {(on ? "will be skipped" : "skip undone, it plays")}");
        Changed?.Invoke();
        return on ? $"“{nm}” skipped at {Label(key)}{(planned?.FromFolder == true ? " — it comes another time" : "")}" : $"“{nm}” plays at {Label(key)} again";
    }

    public bool IsSongSkipped(ScheduledEvent ev, string key, string song)
        => ev.SongSkips.TryGetValue(key, out var l) && l.Contains(song, StringComparer.OrdinalIgnoreCase);

    /// <summary>Other songs of its folders for the next time.</summary>
    public async Task<string> AnotherAsync(ScheduledEvent ev)
    {
        if (!await RefreshRotationAsync(ev, another: true)) return "The folder can’t be read now";
        var names = string.Join(" · ", SchedulePlan.Songs(ev).Where(p => p.FromFolder).Select(p => p.Title));
        Log.Write($"·  Coming up: “{NameOf(ev)}” — other songs picked: {names}");
        RefreshTexts(Now());
        _ = Copies.SyncAsync(() => Events.ToList());
        return $"Next: {names}";
    }

    /// <summary>Another song of its folder in place of one of the next songs (<paramref name="song"/>: its key).</summary>
    public async Task<string> SwapAsync(ScheduledEvent ev, string song)
    {
        PlannedSong? Find() => SchedulePlan.Songs(ev).FirstOrDefault(p => p.FromFolder && string.Equals(p.Key, song, StringComparison.OrdinalIgnoreCase));
        if (Find()?.Line is not { } first) return "That song is no longer one of the next songs";
        var pools = ChooseNext(ev, await ScanAsync(new[] { first }));
        if (Find() is not { Line: { Turn: { } turn } line } was) return "That song is no longer one of the next songs";
        if (!pools.TryGetValue(line, out var pool)) return "The folder can’t be read now";
        var others = ev.Songs.Where(l => l != line && l.Turn?.Rot != null && string.Equals(l.Path, line.Path, StringComparison.OrdinalIgnoreCase))
            .SelectMany(l => l.Turn!.Rot!.Next).ToHashSet(StringComparer.Ordinal);
        var put = ScheduleRotation.Swap(turn, pool, was.Rel, Rand, others);
        if (put.Count == 0) return turn.ByTime ? "No other song fits in the time left" : $"There is no other song in the {CategorySource.Word(line.Path)}";
        Save();
        string names = string.Join(" · ", put.Select(f => $"“{ScheduledEvent.SongName(f)}”"));
        Log.Write($"·  Coming up: “{NameOf(ev)}” — “{was.Title}” swapped for {names} (it stays unplayed: it comes another time)");
        RefreshTexts(Now());
        _ = Copies.SyncAsync(() => Events.ToList());
        return $"“{was.Title}” → {string.Join(" · ", put.Select(f => ScheduledEvent.SongName(f)))}";
    }

    /// <summary>A new round of a folder of a schedule: every song of it can play again (on every line with this folder).</summary>
    public async Task<string> RestartRoundAsync(ScheduledEvent ev, string folder)
    {
        var lines = ev.Songs.Where(l => l.Turn != null && string.Equals(l.Path, folder, StringComparison.OrdinalIgnoreCase)).ToList();
        if (lines.Count == 0) return "";
        foreach (var l in lines) l.Turn!.Rot = new ScheduleRot { Round = (l.Turn.Rot?.Round ?? 1) + 1 };
        await RefreshRotationAsync(ev);
        Log.Write($"·  “{NameOf(ev)}”: round started again by hand — every song of “{lines[0].Title}” can play again");
        RefreshTexts(Now());
        return $"“{lines[0].Title}”: a new round, every song of the {CategorySource.Word(lines[0].Path)} can play again";
    }

    private static string Label(string key) => key.Length >= 19 && TimeSpan.TryParse(key[11..], out var t) ? ScheduledEvent.Clock(t) : key;

    /// <summary>Skips of times long gone are dropped (from yesterday on are kept: a time past midnight).</summary>
    private IEnumerable<string> KeepRecent(IEnumerable<string> keys)
    {
        string y = Now().Date.AddDays(-1).ToString("yyyy-MM-dd");
        return keys.Where(k => k.Length >= 10 && string.CompareOrdinal(k[..10], y) >= 0).TakeLast(1000);      // (the calendar skips days ahead, too)
    }

    // ================================================================ "Play now" and overlaps

    /// <summary>Plays a schedule now, to try it (a folder's songs are not counted): until the end of the time it is in now, else as long as its first time with an "until" lasts.</summary>
    public ScheduleFire RunNow(ScheduledEvent ev)
    {
        var now = Now();
        DateTime? end = null;
        foreach (var t in ev.Times)
            for (int d = -1; d <= 0; d++)
            {
                var day = now.Date.AddDays(d);
                var at = day + t.At;
                if (EndOf(t, day) is { } e && at <= now && now < e) end = e;
            }
        if (end == null && ev.Times.FirstOrDefault(t => t.Length != null) is { Length: { } len }) end = now + len;
        var fire = new ScheduleFire { Event = ev, Label = ScheduledEvent.Clock(now.TimeOfDay), StartAt = now, EndAt = end, Counted = false };
        Due?.Invoke(fire);
        return fire;
    }

    /// <summary>About how long a time of a schedule lasts (for the overlap warning).</summary>
    public TimeSpan LengthOf(ScheduledEvent ev, ScheduleTime t)
    {
        if (t.Length is { } len) return len;
        switch (ev.Source)
        {
            case ScheduleSource.Stop: return TimeSpan.Zero;
            default:
                // (one line each time: the longest)
                var lengths = ev.Songs.Select(SecondsOf).ToList();
                return TimeSpan.FromSeconds(lengths.Count == 0 ? 0 : ev.OnePerTime ? lengths.Max() : lengths.Sum());
        }

        double SecondsOf(ScheduleSong s)
        {
            if (s.Turn is { } turn) return turn.ByTime ? turn.Minutes * 60 : turn.PerRun * UnknownSongSeconds;
            if (!_lengths.TryGetValue(s.Path, out var d))
            {
                d = ScheduleCopies.IsYouTube(s.Path) ? 0 : Measure(s.Path);
                _lengths[s.Path] = d;
            }
            return d > 0 ? d : UnknownSongSeconds;
        }
    }

    /// <summary>
    /// Does <paramref name="ev"/> overlap another schedule on the same sound card (in the next 7 days)? The lines to show, e.g.
    /// "13:00 – about 13:06 runs into “News” (13:00 – 13:05)". Schedules over the music and the music stopping are left out.
    /// </summary>
    public IReadOnlyList<string> Overlaps(ScheduledEvent ev, DateTime now)
    {
        var lines = new List<string>();
        if (!ev.Enabled || ev.Source == ScheduleSource.Stop || ev.Start == ScheduleStart.Over) return lines;
        foreach (var other in Events)
        {
            if (other.Id == ev.Id || !other.Enabled || other.Source == ScheduleSource.Stop || other.Start == ScheduleStart.Over) continue;
            if (!string.Equals(other.Card ?? "", ev.Card ?? "", StringComparison.Ordinal)) continue;
            for (int d = 0; d < 7 && lines.Count < 5; d++)
            {
                var day = now.Date.AddDays(d);
                if (!ev.PlaysOn(day) || !other.PlaysOn(day)) continue;
                foreach (var a in ev.Times)
                    foreach (var b in other.Times)
                    {
                        var aStart = day + a.At;
                        var aEnd = aStart + LengthOf(ev, a);
                        var bStart = day + b.At;
                        var bEnd = bStart + LengthOf(other, b);
                        if (aStart < bEnd && bStart < aEnd)
                        {
                            string aw = $"{ScheduledEvent.Clock(a.At)} – {(a.Until == null ? "about " : "")}{ScheduledEvent.Clock(aEnd.TimeOfDay)}";
                            string bw = $"{ScheduledEvent.Clock(b.At)} – {(b.Until == null ? "about " : "")}{ScheduledEvent.Clock(bEnd.TimeOfDay)}";
                            string line = $"{aw} runs into “{NameOf(other)}” ({bw})";
                            if (!lines.Contains(line)) lines.Add(line);
                        }
                    }
                if (lines.Count > 0) break;          // (one day says it)
            }
        }
        return lines;
    }

    // ================================================================ changes from the Scheduler window

    /// <summary>What is wrong with a schedule the editor wants to save (null: nothing).</summary>
    public static string? Check(ScheduledEvent ev)
    {
        if (ev.Source == ScheduleSource.Songs)
        {
            if (ev.Songs.Count == 0) return "Add at least one song or folder";
            if (ev.Songs.Any(l => l.Turn != null && !Path.IsPathFullyQualified(l.Path) && CategorySource.Parse(l.Path) == null)) return "Choose the folder";
        }
        if (ev.Times.Count == 0) return "Add at least one time";
        if (ev.Repeat == ScheduleRepeat.Date && ev.Date == null) return "Choose the date";
        if (ev.Repeat == ScheduleRepeat.Days && ev.Days == DayFlags.None) return "Choose at least one day";
        foreach (var t in ev.Times)
            if (t.Until is { } u && u == t.At) return $"The end time for {ScheduledEvent.Clock(t.At)} is the same as its start";
        // a channel's live page plays as long as it is live: it needs an end time
        if (ev.Source == ScheduleSource.Songs && ev.Songs.Any(s => ScheduleCopies.IsYouTubeLive(s.Path)) && ev.Times.Any(t => t.Until == null))
            return "A YouTube live needs an end time for every start time (“until”)";
        return null;
    }

    /// <summary>Saves an edited schedule (<paramref name="existing"/>: the one it was copied from; null: a new one). Returns the message to show.</summary>
    public string Upsert(ScheduledEvent edited, ScheduledEvent? existing)
    {
        edited.Clean();
        ScheduledEvent ev;
        bool newMix = existing == null || existing.Mix != edited.Mix;
        if (existing != null && Events.Contains(existing))
        {
            existing.TakeSettings(edited);
            existing.Clean();
            ev = existing;
        }
        else
        {
            edited.Fired = new();
            edited.Skips = new();
            edited.SongSkips = new();
            Events.Add(edited);
            ev = edited;
        }
        if (newMix)
        {
            ev.Seed = Rand.Next();
            ev.NextLine = ev.Mix == ScheduleMix.Random && ev.Songs.Count > 0 ? Rand.Next(ev.Songs.Count) : 0;
        }
        Save();
        var now = Now();
        RefreshTexts(now);
        var n = NextRun(ev, now);
        int toCopy = ev.Songs.Count(s => { try { return Copies.CopySource(s) != null; } catch { return false; } });
        if (ev.HasFolders) _ = RefreshAfterSaveAsync(ev);
        else _ = Copies.SyncAsync(() => Events.ToList(), announce: true);
        return $"Saved “{NameOf(ev)}”" + (n is { } at ? $" — next: {(at.Date == now.Date ? "today" : at.ToString("yyyy-MM-dd"))} {ScheduledEvent.Clock(at.TimeOfDay)}" : "")
               + (toCopy > 0 ? $" · copying {(toCopy == 1 ? "1 song" : $"{toCopy} songs")} to this computer" : "");
    }

    private async Task RefreshAfterSaveAsync(ScheduledEvent ev)
    {
        await RefreshRotationAsync(ev);
        RefreshTexts(Now());
        await Copies.SyncAsync(() => Events.ToList(), announce: true);
    }

    public string Delete(ScheduledEvent ev)
    {
        Events.Remove(ev);
        Save();
        RefreshTexts(Now());
        _ = Copies.SyncAsync(() => Events.ToList());       // (its copies are removed when no other schedule uses them)
        return $"Deleted “{NameOf(ev)}”";
    }

    public void SetEnabled(ScheduledEvent ev, bool on)
    {
        ev.Enabled = on;
        Save();
        RefreshTexts(Now());
    }

    public void SetOn(bool on)
    {
        On = on;
        RefreshTexts(Now());
        Log.Write(on ? "·  Scheduler on" : "·  Scheduler off — no schedule plays until it is on again");
    }

    // ================================================================ the file

    public void Load()
    {
        try
        {
            var list = SafeFile.Load(_file, "The schedules", s => JsonSerializer.Deserialize<List<ScheduledEvent>>(s, Json));
            if (list == null) return;
            Events.Clear();
            bool migrated = false;
            foreach (var e in list)
            {
                migrated |= e.Migrate();
                e.Clean();
                Events.Add(e);
            }
            if (migrated) Save();
        }
        catch { /* ignore a corrupt schedule file */ }
    }

    public void Save()
    {
        try
        {
            SafeFile.Write(_file, JsonSerializer.Serialize(Events.ToList(), Json));
        }
        catch { /* written again next time */ }
    }

    /// <summary>The schedules as JSON (the phone remote, backups).</summary>
    public static string ToJson(IEnumerable<ScheduledEvent> events) => JsonSerializer.Serialize(events.ToList(), Json);

    public void Dispose() => _timer?.Dispose();
}
