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

/// <summary>A song to play for a schedule: where it plays from, its name, and (a folder's) its path in the folder.</summary>
public sealed record ScheduleSongToPlay(string Path, string Title, string Rel);

public enum SongOutcome { Played, Skipped, NotReached, TakenOut }

/// <summary>
/// The Scheduler (BK Audio Player's): holds the schedules (schedule.json), says when one is due (<see cref="Due"/>), works out the
/// songs of a time (a folder's in turn), keeps the schedule log, and copies network / USB songs to this computer.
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
                for (int d = -1; d <= 0; d++)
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

    /// <summary>"2 songs: Traffic jingle · Silence prayer" / "2 songs at random from “Bhajans” · 37 of 120 played" / "the music stops".</summary>
    public string SongsWords(ScheduledEvent ev)
    {
        switch (ev.Source)
        {
            case ScheduleSource.Stop:
                return "the music stops";
            case ScheduleSource.Folder:
            {
                string folder = Path.GetFileName(ev.Folder.TrimEnd('\\', '/'));
                string how = ev.Limit == "time" ? $"songs for {ev.Minutes} min" : $"{ev.PerRun} song{(ev.PerRun == 1 ? "" : "s")}";
                string order = ev.Order == "name" ? "by name" : "at random";
                string round = ev.Rot is { Total: > 0 } r ? $" · {r.Played.Count} of {r.Total} played" : "";
                return $"{how} {order} from “{folder}”{round}";
            }
            default:
            {
                int n = ev.Songs.Count;
                if (n == 0) return "no songs yet";
                var names = ev.Songs.Take(3).Select(s => s.Title);
                return $"{n} song{(n == 1 ? "" : "s")}: {string.Join(" · ", names)}{(n > 3 ? $" + {n - 3} more" : "")}";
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

    /// <summary>"next 07:00", "tomorrow 07:00", "Mon 07:00", "done", "off".</summary>
    public string NextWords(ScheduledEvent ev, DateTime now)
    {
        if (ev.Repeat == ScheduleRepeat.Date && ev.Date?.Date < now.Date) return "done";
        if (!ev.Enabled) return "off";
        if (!On) return "Scheduler off";
        var n = NextRun(ev, now);
        if (n == null) return ev.Repeat == ScheduleRepeat.Date ? "done" : "—";
        string t = ScheduledEvent.Clock(n.Value.TimeOfDay);
        if (n.Value.Date == now.Date) return $"next {t}";
        if (n.Value.Date == now.Date.AddDays(1)) return $"tomorrow {t}";
        return $"{n.Value:ddd} {t}";
    }

    /// <summary>The plain-words description of a schedule (its row opened in the Scheduler).</summary>
    public string Describe(ScheduledEvent ev, DateTime now)
    {
        var parts = new List<string>
        {
            $"When: at {(ev.Times.Count == 0 ? "no time yet" : string.Join(", ", ev.Times.OrderBy(t => t.At).Select(t => t.Text)))} {DaysWords(ev, now)}.",
            ev.Source == ScheduleSource.Folder
                ? $"Songs: {SongsWords(ev)} (and its subfolders); no song plays again until every song of the folder has played."
                : ev.Source == ScheduleSource.Stop ? "Songs: none — the music stops." : $"Songs: {string.Join(" · ", ev.Songs.Select(s => s.Title))}.",
        };
        if (ev.Source == ScheduleSource.Folder && ev.Rot is { } r)
            parts.Add($"Round {Math.Max(1, r.Round)}: {r.Played.Count} of {r.Total} played{(r.Next.Count > 0 ? " · next: " + string.Join(" · ", r.Next.Select(f => ScheduledEvent.SongName(f))) : "")}{(r.Long > 0 ? $" · {r.Long} too long for {ev.Minutes} min, left out" : "")}.");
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

    /// <summary>The songs a time plays (song skips taken out; a folder's picked in turn and counted). Null: nothing to play (logged).</summary>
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
        if (ev.Source == ScheduleSource.Songs)
        {
            var songs = new List<ScheduleSongToPlay>();
            var off = new List<string>();
            foreach (var s in ev.Songs)
            {
                if (skipped.Contains(s.Path) || (s.From != null && skipped.Contains(s.From))) { off.Add(s.Title); continue; }
                string path = s.Path;
                // the copy here is gone but its drive is there: from the drive
                if (s.From != null && !File.Exists(path) && await Task.Run(() => File.Exists(s.From))) path = s.From;
                songs.Add(new ScheduleSongToPlay(path, s.Title, ""));
            }
            var lines = new List<string> { $"{head} — {songs.Count} song{(songs.Count == 1 ? "" : "s")}{tail}" };
            if (off.Count > 0) lines.Add($"     skipped beforehand (Coming up): {string.Join(" · ", off)}");
            if (songs.Count == 0) lines.Add("     every song was skipped — nothing played");
            Log.Write(lines.ToArray());
            return songs.Count > 0 ? songs : null;
        }
        return await ResolveFolderAsync(fire, head, tail, skipped);
    }

    private async Task<IReadOnlyList<ScheduleSongToPlay>?> ResolveFolderAsync(ScheduleFire fire, string head, string tail, HashSet<string> skipped)
    {
        var ev = fire.Event;
        string fname = Path.GetFileName(ev.Folder.TrimEnd('\\', '/'));
        head += $" — from the folder “{fname}”, {(ev.Limit == "time" ? $"songs for {ev.Minutes} min" : $"{ev.PerRun} song{(ev.PerRun == 1 ? "" : "s")}")} {(ev.Order == "name" ? "by name" : "at random")}{tail}";
        var (files, len) = await ScanAsync(ev);
        List<string> pool;
        if (files == null)
        {
            // the folder can't be read now (a NAS that is off, a pendrive taken out): the next songs copied here still play
            var next = ev.Rot?.Next ?? new List<string>();
            if (next.Count == 0 || !next.All(r => Copies.CopyOf(Path.Combine(ev.Folder, r.Replace('/', Path.DirectorySeparatorChar))) is { } l && File.Exists(l)))
            {
                Message?.Invoke($"Scheduler: “{NameOf(ev)}” — the folder {fname} can’t be read now, so nothing played");
                Log.Write(head, $"     ✕ the folder can’t be read now ({ev.Folder}) — nothing played");
                return null;
            }
            pool = next.ToList();
        }
        else
        {
            pool = ScheduleRotation.Refresh(ev, files, len, Rand);
            if (pool.Count == 0)
            {
                string why = files.Count > 0 ? $"no song of the folder is short enough for {ev.Minutes} min" : "no songs in the folder";
                Message?.Invoke($"Scheduler: “{NameOf(ev)}” — {why}");
                Log.Write(head, $"     ✕ {why} — nothing played");
                Save();
                return null;
            }
        }
        var rot = ev.Rot ??= new ScheduleRot();
        var picks = rot.Next.ToList();
        var off = picks.Where(skipped.Contains).ToList();
        picks = picks.Where(p => !skipped.Contains(p)).ToList();
        var lines = new List<string> { head, $"     round {Math.Max(1, rot.Round)}: {rot.Played.Count} of {(rot.Total > 0 ? rot.Total : pool.Count)} songs had played · {ev.Folder}" };
        if (picks.Count > 0) lines.Add($"     picked: {string.Join(" · ", picks.Select(p => ScheduledEvent.SongName(p)))}");
        if (off.Count > 0) lines.Add($"     skipped beforehand (Coming up): {string.Join(" · ", off.Select(p => ScheduledEvent.SongName(p)))} — not counted, they come another time");
        if (picks.Count == 0)
        {
            lines.Add("     every song was skipped — nothing played");
            Log.Write(lines.ToArray());
            return null;
        }
        Log.Write(lines.ToArray());
        if (fire.Counted)
        {
            // counted at once (written now: a restart doesn't play them again in this round), the songs after them chosen
            int round = rot.Round;
            if (files != null)
            {
                ScheduleRotation.Advance(pool, rot, picks);
                rot.Next = ScheduleRotation.Pick(pool, rot, ScheduleRotation.Limit.Of(ev, rot.Len), ev.Order, Rand);
            }
            else
            {
                rot.Played = rot.Played.Union(picks).ToList();
                rot.Last = picks;
                rot.Next = new();
                if (rot.Total > 0 && rot.Played.Count >= rot.Total) { rot.Played = new(); rot.Round++; }
            }
            if (rot.Round > round) Log.Write($"     every song of “{fname}” has now been picked — round {rot.Round} begins");
            Save();
            RefreshTexts(Now());
            _ = Copies.SyncAsync(() => Events.ToList());
        }
        return picks.Select(p => new ScheduleSongToPlay(Copies.FolderPath(ev.Folder, p), ScheduledEvent.SongName(p), p)).ToList();
    }

    /// <summary>The folder's songs (null: it can't be read now) and, with "minutes", their lengths — read away from the UI thread.</summary>
    private async Task<(List<string>? Files, Dictionary<string, double> Len)> ScanAsync(ScheduledEvent ev)
    {
        string folder = ev.Folder;
        bool time = ev.Limit == "time";
        var known = ev.Rot?.Len is { } l ? new Dictionary<string, double>(l) : new Dictionary<string, double>();
        var measure = Measure;
        var work = Task.Run(() =>
        {
            var files = string.IsNullOrEmpty(folder) ? null : FolderQueue.Scan(folder, sub: true);
            if (files != null && time)
            {
                var have = files.ToHashSet(StringComparer.Ordinal);
                foreach (var k in known.Keys.Where(k => !have.Contains(k)).ToList()) known.Remove(k);
                foreach (var f in files)
                {
                    if (known.TryGetValue(f, out var d) && d > 0) continue;
                    d = measure(Path.Combine(folder, f.Replace('/', Path.DirectorySeparatorChar)));
                    if (d > 0) known[f] = Math.Round(d * 10) / 10;
                }
            }
            return (files, known);
        });
        var done = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(60)));
        return done == work ? work.Result : (null, known);
    }

    /// <summary>Every folder schedule's folder read again (its round and next songs).</summary>
    public async Task RefreshFoldersAsync()
    {
        foreach (var ev in Events.Where(e => e.IsFolder).ToList()) await RefreshRotationAsync(ev);
        RefreshTexts(Now());
        _ = Copies.SyncAsync(() => Events.ToList());
    }

    /// <summary>A folder schedule's folder read again; the next songs chosen when needed (<paramref name="another"/>: other songs). False: it can't be read.</summary>
    public async Task<bool> RefreshRotationAsync(ScheduledEvent ev, bool another = false)
    {
        if (!ev.IsFolder) return false;
        var (files, len) = await ScanAsync(ev);
        if (files == null) return false;
        ScheduleRotation.Refresh(ev, files, len, Rand, another);
        Save();
        return true;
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
        bool fold = ev.IsFolder && rel.Length > 0 && counted;
        Log.Write($"     ⤼ {what}  {title}{when}{(why.Length > 0 ? $" ({why})" : "")}{(fold ? " · not counted: it comes another time" : "")}");
        // a folder's song that was counted when its time came but didn't play: not counted any more, so it comes another time
        if (fold && ev.Rot != null && ev.Rot.Played.Remove(rel)) { Save(); RefreshTexts(Now()); }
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
        return many ? $"“{NameOf(ev)}” skipped today" : $"“{NameOf(ev)}” at {time} skipped";
    }

    public string Unskip(ScheduledEvent ev, string key)
    {
        ev.Skips = ev.Skips.Where(k => k != key).ToList();
        Save();
        Log.Write($"·  Coming up: “{NameOf(ev)}” at {Label(key)} ({key[..10]}) — skip undone, it plays");
        RefreshTexts(Now());
        return $"“{NameOf(ev)}” at {Label(key)} plays again";
    }

    /// <summary>Skips one song of one time (or undoes it). A folder's song: it is not counted, it comes another time.</summary>
    public string SkipSong(ScheduledEvent ev, string key, string song, bool on = true)
    {
        var all = ev.SongSkips.Where(kv => kv.Key.Length >= 10 && string.CompareOrdinal(kv.Key[..10], Now().Date.AddDays(-1).ToString("yyyy-MM-dd")) >= 0)
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        var cur = all.TryGetValue(key, out var l) ? l.ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (on) cur.Add(song); else cur.Remove(song);
        if (cur.Count > 0) all[key] = cur.TakeLast(200).ToList(); else all.Remove(key);
        ev.SongSkips = all;
        Save();
        string nm = ScheduledEvent.SongName(song);
        Log.Write($"·  Coming up: “{NameOf(ev)}” at {Label(key)} — “{nm}” {(on ? "will be skipped" : "skip undone, it plays")}");
        Changed?.Invoke();
        return on ? $"“{nm}” skipped at {Label(key)}{(ev.IsFolder ? " — it comes another time" : "")}" : $"“{nm}” plays at {Label(key)} again";
    }

    public bool IsSongSkipped(ScheduledEvent ev, string key, string song)
        => ev.SongSkips.TryGetValue(key, out var l) && l.Contains(song, StringComparer.OrdinalIgnoreCase);

    /// <summary>A folder: other songs for the next time.</summary>
    public async Task<string> AnotherAsync(ScheduledEvent ev)
    {
        if (!await RefreshRotationAsync(ev, another: true)) return "The folder can’t be read now";
        var names = string.Join(" · ", (ev.Rot?.Next ?? new()).Select(f => ScheduledEvent.SongName(f)));
        Log.Write($"·  Coming up: “{NameOf(ev)}” — other songs picked: {names}");
        RefreshTexts(Now());
        _ = Copies.SyncAsync(() => Events.ToList());
        return $"Next: {names}";
    }

    /// <summary>A folder: another song in place of one of the next songs.</summary>
    public async Task<string> SwapAsync(ScheduledEvent ev, string song)
    {
        var (files, len) = await ScanAsync(ev);
        if (files == null) return "The folder can’t be read now";
        var pool = ScheduleRotation.Refresh(ev, files, len, Rand);
        if (ev.Rot == null || !ev.Rot.Next.Contains(song)) return "That song is no longer one of the next songs";
        var put = ScheduleRotation.Swap(ev, pool, song, Rand);
        if (put.Count == 0) return ev.Limit == "time" ? "No other song fits in the time left" : "There is no other song in the folder";
        Save();
        string names = string.Join(" · ", put.Select(f => $"“{ScheduledEvent.SongName(f)}”"));
        Log.Write($"·  Coming up: “{NameOf(ev)}” — “{ScheduledEvent.SongName(song)}” swapped for {names} (it stays unplayed: it comes another time)");
        RefreshTexts(Now());
        _ = Copies.SyncAsync(() => Events.ToList());
        return $"“{ScheduledEvent.SongName(song)}” → {string.Join(" · ", put.Select(f => ScheduledEvent.SongName(f)))}";
    }

    /// <summary>A folder: a new round — every song of the folder can play again.</summary>
    public async Task<string> RestartRoundAsync(ScheduledEvent ev)
    {
        if (!ev.IsFolder) return "";
        int round = ev.Rot?.Round ?? 1;
        ev.Rot = new ScheduleRot { Round = round + 1 };
        await RefreshRotationAsync(ev);
        Save();
        Log.Write($"·  “{NameOf(ev)}”: round started again by hand — every song of “{Path.GetFileName(ev.Folder.TrimEnd('\\', '/'))}” can play again");
        RefreshTexts(Now());
        return "A new round: every song of the folder can play again";
    }

    private static string Label(string key) => key.Length >= 19 && TimeSpan.TryParse(key[11..], out var t) ? ScheduledEvent.Clock(t) : key;

    /// <summary>Skips of times long gone are dropped (from yesterday on are kept: a time past midnight).</summary>
    private IEnumerable<string> KeepRecent(IEnumerable<string> keys)
    {
        string y = Now().Date.AddDays(-1).ToString("yyyy-MM-dd");
        return keys.Where(k => k.Length >= 10 && string.CompareOrdinal(k[..10], y) >= 0).TakeLast(50);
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
            case ScheduleSource.Folder:
                return ev.Limit == "time" ? TimeSpan.FromMinutes(ev.Minutes) : TimeSpan.FromSeconds(ev.PerRun * UnknownSongSeconds);
            default:
                double secs = 0;
                foreach (var s in ev.Songs)
                {
                    if (!_lengths.TryGetValue(s.Path, out var d))
                    {
                        d = ScheduleCopies.IsYouTube(s.Path) ? 0 : Measure(s.Path);
                        _lengths[s.Path] = d;
                    }
                    secs += d > 0 ? d : UnknownSongSeconds;
                }
                return TimeSpan.FromSeconds(secs);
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
        if (ev.Source == ScheduleSource.Folder)
        {
            if (string.IsNullOrWhiteSpace(ev.Folder) || !Path.IsPathFullyQualified(ev.Folder)) return "Choose the folder";
        }
        else if (ev.Source == ScheduleSource.Songs && ev.Songs.Count == 0) return "Add at least one song";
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
        Save();
        var now = Now();
        RefreshTexts(now);
        var n = NextRun(ev, now);
        int toCopy = ev.Songs.Count(s => { try { return Copies.CopySource(s) != null; } catch { return false; } });
        if (ev.IsFolder) _ = RefreshAfterSaveAsync(ev);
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
            if (!File.Exists(_file)) return;
            var list = JsonSerializer.Deserialize<List<ScheduledEvent>>(File.ReadAllText(_file), Json);
            Events.Clear();
            bool migrated = false;
            foreach (var e in list ?? new())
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
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Events.ToList(), Json));
            File.Move(tmp, _file, overwrite: true);
        }
        catch { /* written again next time */ }
    }

    /// <summary>The schedules as JSON (the phone remote, backups).</summary>
    public static string ToJson(IEnumerable<ScheduledEvent> events) => JsonSerializer.Serialize(events.ToList(), Json);

    public void Dispose() => _timer?.Dispose();
}
