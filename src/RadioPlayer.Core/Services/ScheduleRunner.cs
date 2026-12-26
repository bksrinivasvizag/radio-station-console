using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.YouTube;

namespace RadioPlayer.Core.Services;

/// <summary>
/// Plays a schedule whose time has come (BK Audio Player's): on the player's sound card the playing song fades out (from "fade
/// before" seconds before the time, so the songs start exactly then), the scheduled songs play (in amber in the playlist, each leaving
/// it when it has played), then back to the interrupted song where it was, the next song, or stop; at its "until" the scheduled songs
/// stop. A second schedule while scheduled songs play follows them. On another sound card the songs play alongside the music, at their
/// own volume. Also (radio extras): over the music like a jingle, the songs as the new playlist, or the music stopping.
/// </summary>
public sealed class ScheduleRunner
{
    private readonly PlaylistController _playlist;
    private readonly PlayerEngine _engine;
    private readonly SchedulerService _scheduler;
    private readonly AppSettings _settings;
    private readonly SynchronizationContext _ui;
    private int _ids;
    private MainRun? _run;
    private readonly Dictionary<string, CardRun> _cards = new(StringComparer.Ordinal);
    private readonly List<CardRun> _overs = new();

    public event Action<string>? Message;
    /// <summary>What plays for a schedule changed (the "Playing scheduled … Stop" box).</summary>
    public event Action? StateChanged;

    /// <summary>
    /// Turns a YouTube video link into what is played: the downloaded sound file (a video), or the link itself (a live stream, played
    /// from the internet). Set by the front end, which has the YouTube tools; null = YouTube links are played as live streams.
    /// </summary>
    public Func<string, Task<string>>? PrepareYouTube { get; set; }

    private sealed class Tally
    {
        public required ScheduledEvent Event { get; init; }
        public required string Label { get; init; }
        public int Played, NotPlayed;
        public DateTime From = DateTime.Now;
    }

    private sealed class Song
    {
        public required ScheduleMark Mark { get; set; }
        public required string Title { get; init; }
        public required bool Live { get; init; }
        public PlaylistItem? Item { get; init; }
        public TrackInfo? Info { get; init; }
    }

    /// <summary>Scheduled songs on the player's card.</summary>
    private sealed class MainRun
    {
        public int Id;
        public ScheduleAfter After;
        public PlaylistItem? Interrupted;
        public double Position;
        public bool WasPlaying, Waited, Begun, Logged, NaturalEnd;
        public DateTime StartAt;
        public DateTime? EndAt;
        public CancellationTokenSource? EndCts;
        public readonly List<Tally> Tallies = new();
        public readonly List<Song> Songs = new();
        public string Title = "", Label = "";
        /// <summary>Only ads in it (no schedule's songs); and it broke into the playing song, which goes on after it.</summary>
        public bool AdsOnly, Cut, BreakingIn;
        public DateTime? HaltedAt;
    }

    /// <summary>Scheduled songs on another card (alongside the music), or over the music.</summary>
    private sealed class CardRun
    {
        public string CardId = "", CardName = "";
        public PlayerEngine? Engine;
        public readonly List<Song> List = new();
        public int I = -1;
        public TrackVoice? Voice;
        public DateTime? EndAt;
        public CancellationTokenSource? EndCts;
        public readonly List<Tally> Tallies = new();
        public bool Logged, Over;
        public string Title = "", Label = "";
        public float Level = 1f;
    }

    public ScheduleRunner(PlaylistController playlist, PlayerEngine engine, SchedulerService scheduler, AppSettings settings, SynchronizationContext? ui = null)
    {
        _playlist = playlist;
        _engine = engine;
        _scheduler = scheduler;
        _settings = settings;
        _ui = ui ?? SynchronizationContext.Current ?? new SynchronizationContext();
        _playlist.ScheduledNext = FollowOf;
        _playlist.NowPlayingChanged += OnNowPlaying;
        _playlist.SongFinished += OnSongFinished;
        _playlist.ScheduledSongLeft += OnSongLeft;
        _playlist.Idle += OnIdle;
        _engine.CartEnded += v => _ui.Post(_ => OnCartEnded(v), null);
    }

    private double CutFade => Math.Max(0.5, Math.Min(_settings.FadeOutSeconds > 0 ? _settings.FadeOutSeconds : 2, 5));

    // ================================================================ what plays now

    public bool IsRunning => _run != null || _cards.Count > 0 || _overs.Count > 0;

    /// <summary>"Playing scheduled “Morning murli” (09:30) on the player's sound card" — one line per place; "" when nothing scheduled plays.</summary>
    public string NowText
    {
        get
        {
            var lines = new List<string>();
            if (_run is { AdsOnly: true } a) lines.Add($"{(_playlist.CurrentItem?.Sched?.RunId != a.Id ? "Waiting for the end of the song:" : Halted(a) ? "Stopped:" : "Playing")} ads, {a.Title}");
            else if (_run != null) lines.Add($"{(!_run.Begun ? "Coming in:" : Halted(_run) ? "Stopped:" : "Playing")} scheduled “{_run.Title}” ({_run.Label}) on the player's sound card{(_run.EndAt is { } e ? $", until {ScheduledEvent.Clock(e.TimeOfDay)}" : "")}");
            foreach (var c in _cards.Values) lines.Add($"Playing scheduled “{c.Title}” ({c.Label}) on {c.CardName}, alongside the music");
            foreach (var c in _overs) lines.Add($"Playing scheduled “{c.Title}” ({c.Label}) over the music");
            return string.Join("\n", lines);
        }
    }

    /// <summary>What the ads do now, for the Ads tab: "On air now: Rice · 2 more after it", "3 ads wait for the end of the song"; "" when none is on.</summary>
    public string AdsText
    {
        get
        {
            if (_run == null) return "";
            var cur = _playlist.CurrentItem;
            int left = _playlist.Items.Count(i => i.Sched?.Ad?.Slot != null && !i.IsPlayed && i != cur);
            if (cur is { IsAd: true } && _engine.HasTrack) return $"{(_engine.IsPlaying ? "On air now" : "Stopped at")}: {cur.Title}{(left > 0 ? $" · {left} more after it" : "")}";
            return left == 0 ? "" : $"{(left == 1 ? "1 ad waits" : $"{left} ads wait")} for the end of the song";
        }
    }

    /// <summary>The Scheduler's Stop: every scheduled song stops now (on the player's card, then what the schedule says).</summary>
    public void Stop()
    {
        if (_run != null) EndNow(_run, "stopped (Scheduler › Stop)", "Scheduler › Stop");
        foreach (var c in _cards.Values.ToList()) EndCard(c, "stopped (Scheduler › Stop)", "Scheduler › Stop");
        foreach (var c in _overs.ToList()) EndCard(c, "stopped (Scheduler › Stop)", "Scheduler › Stop");
        StateChanged?.Invoke();
    }

    /// <summary>How near a schedule must be for auto mode to let it go first; and how long it waits while the songs are still being read.</summary>
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(3), ReadingLimit = TimeSpan.FromSeconds(15);
    private readonly List<DateTime> _reading = new();

    /// <summary>
    /// A schedule is about to change what the player's sound card plays: its time is now or in the next seconds, its songs are being read,
    /// or the music fades out for it. A clock of the auto program with the same time then starts after it, not a moment before it.
    /// </summary>
    public bool ComesNow(DateTime now)
        => (_run is { Begun: false } r && r.StartAt - now <= Soon)
           || _reading.Any(t => now - t < ReadingLimit)
           || Ads?.ComesNow(now, Soon) == true
           || _scheduler.Upcoming(now.AddSeconds(-2), now + Soon).Any(o => !o.Skipped && InTheMusic(o.Event));

    private static bool InTheMusic(ScheduledEvent ev) => ev.Source == ScheduleSource.Stop || (ev.OnMainCard && ev.Start != ScheduleStart.Over);

    // ================================================================ a time has come

    public async void Run(ScheduleFire fire)
    {
        var ev = fire.Event;
        string name = string.IsNullOrWhiteSpace(ev.Name) ? "Schedule" : ev.Name;
        var began = DateTime.Now;
        bool inTheMusic = InTheMusic(ev);
        if (inTheMusic)
        {
            _reading.Add(began);
            Ads?.BringForward(fire.StartAt);           // (ads of the same time go first)
        }
        try
        {
            var songs = await _scheduler.ResolveAsync(fire);
            if (songs == null) return;
            if (inTheMusic) await AdsReadAsync();
            if (ev.Source == ScheduleSource.Stop) { StopMusic(fire, name); return; }

            var list = new List<Song>();
            foreach (var s in songs)
            {
                string path = s.Path;
                if (YouTubeUrl.TryParse(path, out var yt) && path.StartsWith("http", StringComparison.OrdinalIgnoreCase) && yt.VideoId != null && PrepareYouTube != null)
                {
                    try { path = await PrepareYouTube(path); }
                    catch (Exception ex)
                    {
                        _scheduler.ReportSong(ev, fire.Label, s.Title, SongOutcome.Skipped, "the YouTube video could not be read: " + ex.Message.TrimEnd('.'), null, null, 0, 0, s.Rel, fire.Counted);
                        continue;
                    }
                }
                if (fire.EndAt is { } end && AudioBackend.IsStream(path)) LiveStreamReader.KeepTrying(path, end);
                List<TrackInfo> infos;
                try { infos = await _playlist.ReadTracksAsync(new[] { path }, fire.Counted); }
                catch { infos = new(); }
                if (infos.Count == 0)
                {
                    _scheduler.ReportSong(ev, fire.Label, s.Title, SongOutcome.Skipped, "not found", null, null, 0, 0, s.Rel, fire.Counted);
                    continue;
                }
                foreach (var info in infos)
                {
                    if (infos.Count == 1 && string.IsNullOrWhiteSpace(info.Title)) info.Title = s.Title;
                    var mark = new ScheduleMark { RunId = 0, Event = ev, Label = fire.Label, Rel = infos.Count == 1 ? s.Rel : "", Counted = fire.Counted };
                    list.Add(new Song { Mark = mark, Title = info.Title.Length > 0 ? info.Title : s.Title, Live = AudioBackend.IsStream(info.Path), Info = info });
                }
            }
            if (list.Count == 0)
            {
                _scheduler.ReportEnd(ev, fire.Label, "ended — none of its songs could be played", "", 0, songs.Count, DateTime.Now, DateTime.Now);
                Message?.Invoke($"Schedule “{name}”: none of its songs could be played");
                return;
            }
            if (inTheMusic) await AdsReadAsync();
            if (!ev.OnMainCard) await PlayAlongsideAsync(fire, list, name);
            else if (ev.Start == ScheduleStart.Over) PlayOver(fire, list, name);
            else if (ev.Replace) await ReplaceAsync(fire, list, name);
            else PlayOnMain(fire, list, name);
        }
        catch (Exception ex)
        {
            Message?.Invoke($"Schedule “{name}” failed: {ex.Message}");
            _scheduler.Note(ev, "failed: " + ex.Message);
        }
        finally { _reading.Remove(began); }
        StateChanged?.Invoke();
    }

    /// <summary>"Stop the music": scheduled songs end, the music fades out.</summary>
    private void StopMusic(ScheduleFire fire, string name)
    {
        if (_run is { AdsOnly: true } ads && !Halted(ads))
        {
            // the ads of this time still play, then the music stops
            JoinAds(ads, ScheduleAfter.Stop, cut: true, DateTime.Now);
            _scheduler.ReportEnd(fire.Event, fire.Label, "the music stops after the ads", "", 0, 0, DateTime.Now, DateTime.Now);
            Message?.Invoke($"Scheduled {fire.Label}: “{name}” — the music stops after the ads");
            return;
        }
        if (_run != null) EndNow(_run, $"stopped by the schedule “{name}”", $"“{name}” stops the music", forceStop: true);
        _playlist.FadeOutAndStop(CutFade);
        _scheduler.ReportEnd(fire.Event, fire.Label, "the music stopped", "", 0, 0, DateTime.Now, DateTime.Now);
        Message?.Invoke($"Scheduled {fire.Label}: “{name}” — the music stops");
    }

    // ---------------------------------------------------------------- the player's sound card

    private void PlayOnMain(ScheduleFire fire, List<Song> songs, string name)
    {
        var ev = fire.Event;
        var tally = new Tally { Event = ev, Label = fire.Label };
        bool ads = songs[0].Mark.Ad != null;
        string source = ads ? $"Ads · {name}" : $"Scheduler · {name}";
        var run = _run;
        if (run != null && Halted(run))
        {
            // the scheduled songs were stopped (or paused) by hand: they don't hold this schedule back
            EndNow(run, $"ended — it was stopped, then “{name}” came", "the music was stopped", forceStop: true);
            run = null;
        }
        if (run != null && ads)
        {
            AddAds(run, songs, source);
            Message?.Invoke($"Ads, {name}: {Count(songs)} after the {(_playlist.CurrentItem?.IsAd == true ? "ads" : "song")} on air");
            StateChanged?.Invoke();
            return;
        }
        if (run is { AdsOnly: true })
        {
            // ads wait or play: they go first, then this schedule, and what comes after is as it says
            run.Title = name;
            run.Label = fire.Label;
            run.Tallies.Add(tally);
            int end0 = -1;
            for (int i = 0; i < _playlist.Items.Count; i++) if (_playlist.Items[i].Sched?.RunId == run.Id) end0 = i;
            AddSongs(run, songs, end0 >= 0 ? end0 + 1 : _playlist.NextSlot, source);
            if (fire.EndAt is { } e0) ArmEnd(run, e0);
            JoinAds(run, ev.After, ev.Start == ScheduleStart.Cut, fire.StartAt);
            Message?.Invoke($"Scheduled {fire.Label}: “{name}” plays after the ads");
            return;
        }
        if (run != null)
        {
            // another schedule while scheduled songs play: its songs follow them (and its end time counts)
            int last = -1;
            for (int i = 0; i < _playlist.Items.Count; i++) if (_playlist.Items[i].Sched?.RunId == run.Id) last = i;
            AddSongs(run, songs, last >= 0 ? last + 1 : _playlist.NextSlot, source);
            run.Tallies.Add(tally);
            if (fire.EndAt is { } e && (run.EndAt == null || e > run.EndAt)) ArmEnd(run, e);
            Message?.Invoke($"Scheduled {fire.Label}: “{name}” plays after the scheduled songs{(fire.EndAt is { } u ? $" (until {ScheduledEvent.Clock(u.TimeOfDay)})" : "")}");
            return;
        }

        var cur = _playlist.CurrentItem;
        bool playing = _engine.IsPlaying;
        // in a silence between songs the music is on its way: the song waiting hasn't played yet — the scheduled songs go before it
        bool waiting = _playlist.GapUntil != null && _playlist.GapNext != null && _playlist.Items.Contains(_playlist.GapNext);
        var waitE = waiting ? _playlist.GapNext : null;
        run = _run = new MainRun
        {
            Id = ++_ids,
            After = ev.Start == ScheduleStart.AfterSong && ev.After == ScheduleAfter.Resume ? ScheduleAfter.Next : ev.After,
            Interrupted = waitE ?? cur,
            Position = waitE != null ? 0 : _engine.Current?.Position.TotalSeconds ?? 0,
            WasPlaying = playing || waiting,
            Waited = waitE != null,
            StartAt = fire.StartAt,
            Title = name,
            Label = fire.Label,
            AdsOnly = ads,
            Cut = ev.Start == ScheduleStart.Cut && playing,
        };
        if (!ads) run.Tallies.Add(tally);
        int at = waitE != null ? _playlist.Items.IndexOf(waitE) : cur != null && _playlist.Items.Contains(cur) ? _playlist.Items.IndexOf(cur) + 1 : _playlist.NextSlot;
        AddSongs(run, songs, at, source);
        if (fire.EndAt is { } end) ArmEnd(run, end);
        StateChanged?.Invoke();

        if (ev.Start == ScheduleStart.AfterSong && playing)
        {
            // when the playing song ends: the playlist goes on to them
            run.Begun = true;
            if (ads) Message?.Invoke($"Ads, {name}: {Count(songs)} when the playing song ends");
            else Message?.Invoke($"Scheduled {fire.Label}: “{name}” plays when the playing song ends{(fire.EndAt is { } u ? $", until {ScheduledEvent.Clock(u.TimeOfDay)}" : "")}");
            return;
        }
        var wait = fire.StartAt - DateTime.Now;
        if (wait > TimeSpan.FromMilliseconds(250))
        {
            // fading out before its time: the fade ends at the time, the songs start then (also when nothing plays: not before their time)
            if (playing) _engine.Current?.FadeTo(0f, wait, FadeShape.Linear);
            Message?.Invoke($"Scheduled {fire.Label}: “{name}” — {(playing ? "the music fades out for" : "it starts in")} {Math.Round(wait.TotalSeconds)} s{(fire.EndAt is { } u ? $", it plays until {ScheduledEvent.Clock(u.TimeOfDay)}" : "")}");
            _ = GoLaterAsync(run, wait);
            return;
        }
        if (ads) Message?.Invoke($"Ads, {name}: {Count(songs)}");
        else Message?.Invoke($"Scheduled {fire.Label}: “{name}”{(fire.EndAt is { } u2 ? $" until {ScheduledEvent.Clock(u2.TimeOfDay)}" : "")}");
        Go(run, playing ? CutFade : 0);
    }

    /// <summary>Its songs had begun, but nothing plays and nothing is about to: Stop, Fade, "Stop at", the sleep timer or Pause.</summary>
    private bool Halted(MainRun run)
        => run.Begun && _playlist.GapUntil == null && (_engine.IsPaused || (_engine.Current == null && _playlist.CurrentItem == null));

    private void AddSongs(MainRun run, List<Song> songs, int at, string source)
    {
        var items = _playlist.InsertTracksAt(at, songs.Select(s => s.Info!), source, item =>
        {
            var s = songs.First(x => x.Info == item.Info);
            item.Sched = new ScheduleMark { RunId = run.Id, Event = s.Mark.Event, Label = s.Mark.Label, Rel = s.Mark.Rel, Counted = s.Mark.Counted, Ad = s.Mark.Ad };
            if (s.Mark.Ad?.Slot?.Sound is { } f) (item.StartSeconds, item.CutSeconds, item.VolumeDb) = (f.From, f.To, f.Volume);
        });
        foreach (var item in items) run.Songs.Add(new Song { Mark = item.Sched!, Title = item.Title.Length > 0 ? item.Title : songs.First(x => x.Info == item.Info).Title, Live = AudioBackend.IsStream(item.Path), Item = item });
        if (run.Waited && run.Interrupted != null) _playlist.RefreshNext();
    }

    private async Task GoLaterAsync(MainRun run, TimeSpan wait)
    {
        await Task.Delay(wait);
        Go(run, 0.05);
    }

    private void Go(MainRun run, double fade)
    {
        if (_run != run || run.Begun) return;
        run.Begun = true;
        if (_engine is { IsPlaying: true, Current: { } on } && _playlist.CurrentItem is { Sched: null } cur && cur != run.Interrupted)
        {
            // (another song began before its time, for example a program of auto mode: that one is interrupted)
            run.Interrupted = cur;
            run.Position = on.Position.TotalSeconds;
            run.WasPlaying = true;
            run.Waited = false;
        }
        var first = _playlist.Items.FirstOrDefault(i => i.Sched?.RunId == run.Id);
        if (first != null) _playlist.PlayItemWithFade(first, fade);
        else
        {
            _engine.Current?.FadeTo(1f, TimeSpan.FromSeconds(1), FadeShape.Linear);      // (the fade before its time is undone)
            EndRun(run, "ended: its songs were taken out of the playlist", "", "taken out of the playlist");
        }
        StateChanged?.Invoke();
    }

    private void ArmEnd(MainRun run, DateTime end)
    {
        run.EndCts?.Cancel();
        run.EndAt = end;
        var cts = run.EndCts = new CancellationTokenSource();
        _ = EndLaterAsync(run, end, cts.Token);
    }

    private async Task EndLaterAsync(MainRun run, DateTime end, CancellationToken ct)
    {
        try { var wait = end - DateTime.Now; if (wait > TimeSpan.Zero) await Task.Delay(wait, ct); }
        catch (TaskCanceledException) { return; }
        if (_run != run) return;
        Message?.Invoke($"Schedule “{run.Title}” ended at {ScheduledEvent.Clock(end.TimeOfDay)}");
        EndNow(run, $"stopped at its end time {ScheduledEvent.Clock(end.TimeOfDay)}", "its end time came");
    }

    /// <summary>What follows a scheduled song that ends by itself (the playlist asks): the next scheduled song, or what the schedule says.</summary>
    private ScheduleFollow? FollowOf(PlaylistItem after)
    {
        var run = _run;
        if (run == null || after.Sched?.RunId != run.Id) return null;
        bool more = _playlist.Items.Any(i => i != after && i.Sched?.RunId == run.Id && !i.IsPlayed);
        if (more) return null;
        run.NaturalEnd = true;
        return new ScheduleFollow(FollowFor(run, after));
    }

    /// <summary>After the scheduled songs: the interrupted song (on where it was), the next song, or none (stop). The music wasn't playing: none.</summary>
    private PlaylistItem? FollowFor(MainRun run, PlaylistItem? after)
    {
        if (!run.WasPlaying || run.After == ScheduleAfter.Stop) return null;
        // a program of auto mode whose time has come meanwhile: it, not the rest of the song from before it
        if (_playlist.Items.FirstOrDefault(i => i.AutoTimed && !i.IsPlayed && !i.IsMissing && i.PlayAt <= DateTime.Now.AddSeconds(1.5)) is { } program) return program;
        if (run.AdsOnly && _settings.LoopOne && run.After == ScheduleAfter.Next && run.Interrupted is { } same && _playlist.Items.Contains(same)) return same;     // (loop one: that song again)
        if (run.After == ScheduleAfter.Next) return _playlist.FollowingAfter(after ?? run.Interrupted);
        var back = run.Interrupted;
        if (back == null) return _playlist.FollowingAfter(after);
        if (!_playlist.Items.Contains(back))
        {
            // (it left the playlist when the scheduled songs began — "remove played": it goes back in, after them)
            int idx = after != null && _playlist.Items.Contains(after) ? _playlist.Items.IndexOf(after) + 1 : _playlist.NextSlot;
            _playlist.Items.Insert(Math.Min(idx, _playlist.Items.Count), back);
        }
        back.IsMissing = false;
        if (!run.Waited) back.ResumeSeconds = run.Position;
        return back;
    }

    /// <summary>The scheduled songs stop now (its "until", Stop): the waiting ones leave the playlist, then what the schedule says.</summary>
    private void EndNow(MainRun run, string how, string why, bool forceStop = false)
    {
        var cur = _playlist.CurrentItem;
        bool curIsRun = cur?.Sched?.RunId == run.Id;
        if (curIsRun && cur!.Sched is { } m) m.Position = _engine.Current?.Position.TotalSeconds ?? m.Position;
        var anchor = curIsRun ? cur : _playlist.Items.LastOrDefault(i => i.Sched?.RunId == run.Id);
        var follow = forceStop ? null : FollowFor(run, anchor);
        foreach (var item in _playlist.Items.Where(i => i.Sched?.RunId == run.Id && i != cur).ToList())
        {
            Report(run, item, why);
            _playlist.RemoveScheduled(item);
        }
        EndRun(run, how, ThenWords(run, follow), why);
        if (!run.Begun)
        {
            // (it hadn't begun: the fade before its time is undone)
            if (_engine.Current is { } v && !forceStop) v.FadeTo(1f, TimeSpan.FromSeconds(1), FadeShape.Linear);
            return;
        }
        if (curIsRun)
        {
            if (follow != null) _playlist.PlayItemWithFade(follow, CutFade);
            else
            {
                _playlist.FadeOutAndStop(CutFade);
                _playlist.RemoveScheduled(cur!);
            }
        }
    }

    private string ThenWords(MainRun run, PlaylistItem? follow)
    {
        string still = run.WasPlaying ? "" : " (not started: the music wasn’t playing)";
        if (follow == null) return run.WasPlaying ? "stopped" : "stopped" + still;
        if (follow == run.Interrupted && run.After == ScheduleAfter.Resume) return $"back to “{follow.Title}”";
        return $"the next song “{follow.Title}”";
    }

    /// <summary>The run is over: every song not reported yet is, and each schedule in it gets its ■ line.</summary>
    private void EndRun(MainRun run, string how, string then, string why)
    {
        if (run.Logged) return;
        run.Logged = true;
        run.EndCts?.Cancel();
        foreach (var s in run.Songs) if (!s.Mark.Reported) Report(run, s, why);
        foreach (var t in run.Tallies) _scheduler.ReportEnd(t.Event, t.Label, how, then, t.Played, t.NotPlayed, t.From, DateTime.Now);
        if (_run == run) _run = null;
        StateChanged?.Invoke();
    }

    private void OnNowPlaying(PlaylistItem item)
    {
        if (item.Sched is { } m && m.From == null) { m.From = DateTime.Now; m.Duration = item.Duration.TotalSeconds; }
        var run = _run;
        // (the playing song ended during the fade before the time: the playlist went on to the scheduled songs by itself)
        if (run != null && !run.Begun && item.Sched?.RunId == run.Id)
        {
            run.Begun = true;
            if (run.After == ScheduleAfter.Resume && !run.Waited) run.After = ScheduleAfter.Next;      // (it was not interrupted: nothing to go back to)
        }
        if (run == null || !run.Begun || item.Sched?.RunId == run.Id) { StateChanged?.Invoke(); return; }
        // the music moved on from the scheduled songs
        bool natural = run.NaturalEnd;
        string how = natural ? "finished" : "ended — another song was chosen";
        string then = item == run.Interrupted && run.After == ScheduleAfter.Resume && natural ? $"back to “{item.Title}”"
            : natural ? $"the next song “{item.Title}”" : $"“{item.Title}”";
        foreach (var other in _playlist.Items.Where(i => i.Sched?.RunId == run.Id && !i.IsCurrent).ToList())
        {
            Report(run, other, "another song was chosen");
            _playlist.RemoveScheduled(other);
        }
        EndRun(run, how, then, "another song was chosen");
    }

    private void OnSongFinished(PlaylistItem item, TimeSpan position)
    {
        if (item.Sched is not { } m) return;
        m.Position = position.TotalSeconds;
        m.RanOut = _playlist.EndedByItself;
        if (m.Duration <= 0) m.Duration = item.Duration.TotalSeconds;
        if (item.Sound.To > 0 && item.Sound.To < m.Duration) m.Duration = item.Sound.To;      // (the silence after its last sound is skipped)
        var run = _run != null && _run.Id == m.RunId ? _run : null;
        bool ended = m.Duration > 0 && m.Position >= m.Duration - 1.5;
        Report(run, item, ended ? "" : "the next song was started");
    }

    private void OnSongLeft(PlaylistItem item)
    {
        if (item.Sched is not { Reported: false }) return;
        var run = _run != null && _run.Id == item.Sched.RunId ? _run : null;
        Report(run, item, "taken out of the playlist");
    }

    private void OnIdle()
    {
        var run = _run;
        if (run == null || !run.Begun || _engine.Current != null) return;
        if (_playlist.Items.Any(i => i.Sched?.RunId == run.Id && !i.IsPlayed)) return;
        EndRun(run, run.NaturalEnd ? "finished" : "ended", "stopped", "the music stopped");
    }

    private void Report(MainRun? run, PlaylistItem item, string why)
    {
        if (item.Sched is not { } m) return;
        var song = run?.Songs.FirstOrDefault(s => s.Mark == m) ?? new Song { Mark = m, Title = item.Title, Live = AudioBackend.IsStream(item.Path), Item = item };
        if (run != null) Report(run, song, why);
        else Report(null as List<Tally>, song, why);
    }

    private void Report(MainRun run, Song s, string why) => Report(run.Tallies, s, why);

    private void Report(List<Tally>? tallies, Song s, string why)
    {
        var m = s.Mark;
        if (m.Reported) return;
        m.Reported = true;
        var now = DateTime.Now;
        double secs = m.From == null ? 0 : s.Live ? (now - m.From.Value).TotalSeconds : m.Position;
        bool ended = m.Duration > 0 && secs >= m.Duration - 1.5;
        if (m.Ad is { } ad)
        {
            // (stricter for an ad: it was paid for as a whole. A file whose length is told a little wrong ends by itself all the same)
            // (only a part of the file can be the ad: what counts is that part)
            double begin = s.Item?.StartSeconds ?? 0, cut = s.Item?.CutSeconds ?? 0;
            double full = Math.Max(0, (cut > 0 && (m.Duration <= 0 || cut < m.Duration) ? cut : m.Duration) - begin);
            secs = Math.Max(0, secs - begin);
            ended = full > 0 && (secs >= full - Math.Clamp(full * 0.05, 0.25, 1) || (m.RanOut && secs >= full * 0.9));
            if (ad.Slot != null) Ads?.Reported(ad.Slot, m.From, secs, full, ended, why.Length > 0 ? why : "it stopped before its end");
            return;
        }
        var outcome = m.From == null ? SongOutcome.NotReached
            : s.Live || ended || (m.Duration > 0 && secs >= m.Duration / 2) ? SongOutcome.Played : SongOutcome.Skipped;
        var tally = tallies?.FirstOrDefault(t => t.Event == m.Event && t.Label == m.Label);
        if (tally != null) { if (outcome == SongOutcome.Played) tally.Played++; else tally.NotPlayed++; }
        string text = outcome == SongOutcome.Played ? (ended || s.Live || why.Length == 0 ? "" : $"more than half played — {why}") : why;
        _scheduler.ReportSong(m.Event, m.Label, s.Title, outcome, text, m.From, m.From != null ? now : null, secs, s.Live ? 0 : m.Duration, m.Rel, m.Counted);
    }

    // ---------------------------------------------------------------- ad breaks

    private AdService? _ads;
    private int _adsReading;

    /// <summary>The ads: their breaks play here, as scheduled songs do — before a schedule of the same time.</summary>
    public AdService? Ads
    {
        get => _ads;
        set
        {
            if (_ads != null) _ads.Due -= RunAds;
            _ads = value;
            if (_ads != null) _ads.Due += RunAds;
        }
    }

    private static string Count(List<Song> songs) => songs.Count(s => s.Mark.Ad?.Slot != null) is var n && n == 1 ? "1 ad" : $"{n} ads";

    /// <summary>A break's time has come: its sounds are read, then they play when the song on air ends (or as the settings say).</summary>
    public async void RunAds(AdBreak b)
    {
        var ads = _ads!;
        var o = ads.Options;
        if (!o.WhenStopped && !b.ByHand && !_engine.IsPlaying && _playlist.GapUntil == null)
        {
            foreach (var s in b.Slots) ads.Reported(s, null, 0, 0, false, _engine.IsPaused ? "the player was paused" : "the player was stopped");
            return;
        }
        var began = DateTime.Now;
        _reading.Add(began);
        _adsReading++;
        try
        {
            var ev = new ScheduledEvent
            {
                Name = b.Name,
                Start = o.Start == AdStart.AfterSong || b.ByHand ? ScheduleStart.AfterSong : ScheduleStart.Cut,
                After = o.Start == AdStart.CutResume && !b.ByHand ? ScheduleAfter.Resume : ScheduleAfter.Next,
            };
            // (read side by side: a slow drive holds the break up once, not once for each ad)
            var found = await Task.WhenAll(b.Slots.Select(async s => (Slot: s, Info: await ReadSoundAsync(await ads.PickSoundAsync(s)))));
            var list = new List<Song>();
            void Add(TrackInfo info, AdSlot? slot, bool closes = false)
                => list.Add(new Song { Mark = new ScheduleMark { RunId = 0, Event = ev, Label = b.Label, Ad = new AdMark(slot, closes) }, Title = info.Title, Live = false, Info = info });
            foreach (var (slot, info) in found)
            {
                if (info == null)
                {
                    ads.Reported(slot, null, 0, 0, false, slot.Ad.Files.Count == 0 ? "it has no sound file" : "its sound file was not found");
                    continue;
                }
                info.Title = slot.Ad.Name;
                info.Artist = slot.Ad.Advertiser.Trim();
                Add(info, slot);
            }
            if (list.Count == 0) return;
            if (await ReadSoundAsync(await ads.FindSoundAsync(o.OpenSound)) is { } open) { Add(open, null); list.Insert(0, list[^1]); list.RemoveAt(list.Count - 1); }
            if (await ReadSoundAsync(await ads.FindSoundAsync(o.CloseSound)) is { } close) Add(close, null, closes: true);
            // (breaking in: the song fades out first, so nothing of it lies under the first ad)
            PlayOnMain(new ScheduleFire { Event = ev, Label = b.Label, StartAt = ev.Start == ScheduleStart.Cut && _engine.IsPlaying ? DateTime.Now.AddSeconds(CutFade) : DateTime.Now, Counted = false }, list, b.Name);
        }
        catch (Exception ex)
        {
            Message?.Invoke($"Ads, {b.Name}: {ex.Message}");
            foreach (var s in b.Slots.Where(s => _run?.Songs.Any(x => x.Mark.Ad?.Slot == s) != true)) ads.Reported(s, null, 0, 0, false, "it could not be played: " + ex.Message);
        }
        finally
        {
            _reading.Remove(began);
            _adsReading--;
        }
        StateChanged?.Invoke();
    }

    private async Task<TrackInfo?> ReadSoundAsync(string? path)
    {
        if (path == null) return null;
        try { return (await _playlist.ReadTracksAsync(new[] { path }, count: false)).FirstOrDefault(); }
        catch { return null; }
    }

    /// <summary>A schedule waits until the ads of its time are read (they go first), but not for long.</summary>
    private async Task AdsReadAsync()
    {
        for (int i = 0; i < 300 && _adsReading > 0; i++) await Task.Delay(50);
    }

    /// <summary>More ads while scheduled songs or ads play or wait: into the break that waits, else straight after what is on air.</summary>
    private void AddAds(MainRun run, List<Song> songs, string source)
    {
        var items = _playlist.Items;
        var closing = items.LastOrDefault(i => i.Sched is { Ad.Closes: true } m && m.RunId == run.Id && !i.IsPlayed && !i.IsCurrent);
        var lastAd = items.LastOrDefault(i => i.IsAd && i.Sched!.RunId == run.Id && !i.IsPlayed);
        int at;
        if (closing != null)
        {
            // one break: the sounds that open and close it play once
            songs = songs.Where(s => s.Mark.Ad!.Slot != null).ToList();
            at = items.IndexOf(closing);
        }
        else if (lastAd != null)
        {
            songs = songs.Where(s => s.Mark.Ad!.Slot != null || s.Mark.Ad.Closes).ToList();
            at = items.IndexOf(lastAd) + 1;
        }
        else if (_playlist.CurrentItem is { } cur && cur.Sched?.RunId == run.Id) at = items.IndexOf(cur) + 1;
        else at = items.FirstOrDefault(i => i.Sched?.RunId == run.Id) is { } first ? items.IndexOf(first) : _playlist.NextSlot;
        AddSongs(run, songs, at, source);
    }

    /// <summary>A schedule joins ads that wait or play: from now on its rules count for what comes after them.</summary>
    private void JoinAds(MainRun run, ScheduleAfter after, bool cut, DateTime at)
    {
        bool on = _playlist.CurrentItem?.Sched?.RunId == run.Id;
        run.AdsOnly = false;
        if (cut && !on && run.Begun) { BreakIn(run, after, at); return; }
        run.After = after == ScheduleAfter.Resume && !run.Cut ? ScheduleAfter.Next : after;
    }

    /// <summary>The songs that wait for the end of the playing song don't wait any longer: it fades out (and goes on after them).</summary>
    private void BreakIn(MainRun run, ScheduleAfter after, DateTime at)
    {
        run.After = after;
        run.Cut = true;
        run.Begun = false;
        run.Interrupted = _playlist.CurrentItem;
        run.Position = _engine.Current?.Position.TotalSeconds ?? 0;
        run.WasPlaying = run.WasPlaying || _engine.IsPlaying;
        run.Waited = false;
        run.StartAt = at;
        var wait = at - DateTime.Now;
        if (wait > TimeSpan.FromMilliseconds(250))
        {
            _engine.Current?.FadeTo(0f, wait, FadeShape.Linear);
            _ = GoLaterAsync(run, wait);
        }
        else Go(run, _engine.IsPlaying ? CutFade : 0);
    }

    /// <summary>
    /// Once a second: ads that have waited long enough for the end of a song break into it, and it goes on after them; ads that were
    /// stopped by hand are given up after a minute (they are made up later).
    /// </summary>
    public void AdsTick(DateTime now)
    {
        if (_run is not { } run || _ads is not { } ads || !run.Begun || run.BreakingIn) return;
        if (run.AdsOnly && Halted(run))
        {
            run.HaltedAt ??= now;
            if (now - run.HaltedAt > TimeSpan.FromMinutes(1)) EndNow(run, "ended — the player was stopped", "the player was stopped", forceStop: true);
            return;
        }
        run.HaltedAt = null;
        if (ads.Options.Start != AdStart.AfterSong || ads.Options.WaitMinutes <= 0 || !_engine.IsPlaying || _engine.Current is not { } voice || _playlist.CurrentItem is not { IsAd: false } cur) return;
        if (_playlist.Items.FirstOrDefault(i => i.IsAd && !i.IsPlayed && i.Sched!.RunId == run.Id)?.Sched is not { } first) return;
        if (now - first.Since < TimeSpan.FromMinutes(ads.Options.WaitMinutes) || (voice.Length > TimeSpan.Zero && voice.RealRemaining < TimeSpan.FromSeconds(30))) return;
        Message?.Invoke($"The ads waited {ads.Options.WaitMinutes} min for the end of “{cur.Title}”: they play now, then it goes on");
        if (cur.Sched?.RunId != run.Id)
        {
            BreakIn(run, run.After == ScheduleAfter.Stop ? ScheduleAfter.Stop : ScheduleAfter.Resume, DateTime.Now.AddSeconds(CutFade));
            return;
        }
        _ = BreakIntoOwnAsync(run, cur, voice);
    }

    /// <summary>A schedule's own song is on air: what is left of it goes in again after the ads, as the same song for the schedule log.</summary>
    private async Task BreakIntoOwnAsync(MainRun run, PlaylistItem cur, TrackVoice voice)
    {
        double position = voice.Position.TotalSeconds;
        run.BreakingIn = true;
        voice.FadeTo(0f, TimeSpan.FromSeconds(CutFade), FadeShape.Linear);
        await Task.Delay(TimeSpan.FromSeconds(CutFade));
        run.BreakingIn = false;
        if (_run != run || _playlist.CurrentItem != cur || _engine.Current != voice) return;
        if (!_playlist.Items.Any(i => i.IsAd && !i.IsPlayed && i.Sched!.RunId == run.Id)) { voice.FadeTo(1f, TimeSpan.FromSeconds(1), FadeShape.Linear); return; }
        var old = cur.Sched!;
        var rest = new ScheduleMark { RunId = run.Id, Event = old.Event, Label = old.Label, Rel = old.Rel, Counted = old.Counted, From = old.From, Duration = old.Duration, Position = position };
        old.Reported = true;
        var last = _playlist.Items.Last(i => i.IsAd && i.Sched!.RunId == run.Id);
        var again = _playlist.InsertTracksAt(_playlist.Items.IndexOf(last) + 1, new[] { cur.Info }, cur.Source, i => { i.Sched = rest; i.ResumeSeconds = position; })[0];
        if (run.Songs.FirstOrDefault(s => s.Mark == old) is { } song) run.Songs[run.Songs.IndexOf(song)] = new Song { Mark = rest, Title = song.Title, Live = song.Live, Item = again };
        if (_playlist.Items.FirstOrDefault(i => i.IsAd && !i.IsPlayed && i.Sched!.RunId == run.Id) is { } go) _playlist.PlayItemWithFade(go, 0.05);
    }

    /// <summary>The player closes: what was heard of an ad on air is written down (those still waiting are written by <see cref="AdService.Dispose"/>).</summary>
    public void Closing()
    {
        if (_playlist.CurrentItem is not { IsAd: true } cur || cur.Sched is not { Reported: false } m) return;
        m.Position = _engine.Current?.Position.TotalSeconds ?? m.Position;
        Report(_run, cur, "the player was closed");
    }

    // ---------------------------------------------------------------- the songs as the new playlist

    private async Task ReplaceAsync(ScheduleFire fire, List<Song> songs, string name)
    {
        if (_run is { AdsOnly: true } ads && !Halted(ads))
        {
            // the ads of this time first
            JoinAds(ads, ScheduleAfter.Stop, cut: true, fire.StartAt);
            while (_run == ads && !Halted(ads)) await Task.Delay(100);
        }
        if (_run != null) EndNow(_run, $"ended — “{name}” replaced the playlist", "the playlist was replaced", forceStop: true);
        _playlist.Stop();
        _playlist.Clear();
        await _playlist.AddAsync(songs.Select(s => s.Info!.Path), source: $"Scheduler · {name}");
        _playlist.Play();
        _scheduler.ReportEnd(fire.Event, fire.Label, $"— its {songs.Count} song{(songs.Count == 1 ? "" : "s")} became the new playlist", "", songs.Count, 0, DateTime.Now, DateTime.Now);
        Message?.Invoke($"Scheduled {fire.Label}: “{name}” — the playlist was replaced and plays");
    }

    // ---------------------------------------------------------------- over the music (as a jingle)

    private void PlayOver(ScheduleFire fire, List<Song> songs, string name)
    {
        var c = new CardRun { Over = true, Title = name, Label = fire.Label, EndAt = fire.EndAt };
        c.List.AddRange(songs);
        c.Tallies.Add(new Tally { Event = fire.Event, Label = fire.Label });
        _overs.Add(c);
        if (fire.EndAt is { } end) ArmCardEnd(c, end);
        Message?.Invoke($"Scheduled {fire.Label}: “{name}” over the music");
        NextOver(c);
    }

    private void NextOver(CardRun c)
    {
        if (c.I >= 0 && c.I < c.List.Count) ReportCardSong(c, c.List[c.I], "the next song was started");
        c.I++;
        if (c.I >= c.List.Count) { EndCard(c, "finished (over the music)", ""); return; }
        var s = c.List[c.I];
        try
        {
            s.Mark.From = DateTime.Now;
            s.Mark.Duration = s.Info?.Duration.TotalSeconds ?? 0;
            c.Voice = _engine.PlayCart(s.Info!.Path, 1f, s.Mark);
        }
        catch (Exception ex)
        {
            s.Mark.From = null;
            ReportCardSong(c, s, "could not be played: " + ex.Message);
            NextOver(c);
        }
        StateChanged?.Invoke();
    }

    private void OnCartEnded(TrackVoice v)
    {
        var c = _overs.FirstOrDefault(x => x.Voice == v);
        if (c == null) return;
        if (c.I >= 0 && c.I < c.List.Count) c.List[c.I].Mark.Position = v.Position.TotalSeconds;
        NextOver(c);
    }

    // ---------------------------------------------------------------- another sound card, alongside the music

    private async Task PlayAlongsideAsync(ScheduleFire fire, List<Song> songs, string name)
    {
        var ev = fire.Event;
        string cardId = ev.Card!, cardName = ev.CardName.Length > 0 ? ev.CardName : "its sound card";
        var tally = new Tally { Event = ev, Label = fire.Label };
        if (_cards.TryGetValue(cardId, out var busy))
        {
            // already playing there: these follow
            busy.List.AddRange(songs);
            busy.Tallies.Add(tally);
            if (fire.EndAt is { } e && (busy.EndAt == null || e > busy.EndAt)) ArmCardEnd(busy, e);
            Message?.Invoke($"Scheduled {fire.Label}: “{name}” plays on {cardName} after the scheduled songs there");
            return;
        }
        var c = new CardRun { CardId = cardId, CardName = cardName, Title = name, Label = fire.Label, Level = (float)Math.Pow(Math.Clamp(ev.Volume, 0, 100) / 100.0, 2) };
        c.List.AddRange(songs);
        c.Tallies.Add(tally);
        _cards[cardId] = c;                 // (taken at once, so a second schedule due in the same moment sees it)
        var engine = new PlayerEngine { CrossfadeSeconds = 0, DuckForCarts = false };
        try { await Task.Run(() => engine.StartOutput(cardId, allowDefaultFallback: false)); }
        catch
        {
            engine.Dispose();
            Message?.Invoke($"Schedule “{name}”: its sound card ({cardName}) is not connected");
            EndCard(c, "not played — its sound card is not connected", "its sound card is not connected");
            return;
        }
        if (!_cards.TryGetValue(cardId, out var still) || still != c) { engine.Dispose(); return; }      // stopped meanwhile
        c.Engine = engine;
        engine.MasterVolume = c.Level;
        engine.TrackEnded += (v, _) => _ui.Post(_ => { if (v.Tag is ScheduleMark m) m.Position = v.Position.TotalSeconds; }, null);
        engine.PlaybackIdle += () => _ui.Post(_ => { if (_cards.TryGetValue(cardId, out var cur) && cur == c && c.Engine != null && !c.Engine.HasTrack) NextCard(c); }, null);
        engine.OutputLost += () => _ui.Post(_ =>
        {
            if (!_cards.TryGetValue(cardId, out var cur) || cur != c) return;
            Message?.Invoke($"Schedule “{name}”: its sound card ({cardName}) went away");
            EndCard(c, "stopped — its sound card went away", "its sound card went away");
        }, null);
        if (fire.EndAt is { } end) ArmCardEnd(c, end);
        Message?.Invoke($"Scheduled {fire.Label}: “{name}” on {cardName}{(fire.EndAt is { } u ? $" until {ScheduledEvent.Clock(u.TimeOfDay)}" : "")}");
        NextCard(c);
    }

    private void NextCard(CardRun c)
    {
        if (c.Engine == null) return;
        if (c.I >= 0 && c.I < c.List.Count) ReportCardSong(c, c.List[c.I], "the next song was started");
        c.I++;
        if (c.I >= c.List.Count) { EndCard(c, $"finished (on {c.CardName})", ""); return; }
        var s = c.List[c.I];
        try
        {
            var v = c.Engine.OpenVoice(s.Info!.Path, s.Mark);
            s.Mark.From = DateTime.Now;
            s.Mark.Duration = v.Length.TotalSeconds;
            c.Voice = v;
            c.Engine.Play(v);
        }
        catch (Exception ex)
        {
            ReportCardSong(c, s, "could not be played: " + ex.Message);
            _ui.Post(_ => NextCard(c), null);
        }
        StateChanged?.Invoke();
    }

    private void ArmCardEnd(CardRun c, DateTime end)
    {
        c.EndCts?.Cancel();
        c.EndAt = end;
        var cts = c.EndCts = new CancellationTokenSource();
        _ = CardEndLaterAsync(c, end, cts.Token);
    }

    private async Task CardEndLaterAsync(CardRun c, DateTime end, CancellationToken ct)
    {
        try { var wait = end - DateTime.Now; if (wait > TimeSpan.Zero) await Task.Delay(wait, ct); }
        catch (TaskCanceledException) { return; }
        Message?.Invoke($"Schedule “{c.Title}” {(c.Over ? "over the music" : "on " + c.CardName)} ended at {ScheduledEvent.Clock(end.TimeOfDay)}");
        EndCard(c, $"stopped at its end time {ScheduledEvent.Clock(end.TimeOfDay)}{(c.Over ? "" : $" (on {c.CardName})")}", "its end time came");
    }

    private void ReportCardSong(CardRun c, Song s, string why)
    {
        if (c.Voice != null && c.Voice.Tag == s.Mark && !s.Mark.Reported) s.Mark.Position = Math.Max(s.Mark.Position, c.Voice.Position.TotalSeconds);
        Report(c.Tallies, s, why);
    }

    private void EndCard(CardRun c, string how, string why)
    {
        if (c.Logged) return;
        c.Logged = true;
        c.EndCts?.Cancel();
        foreach (var s in c.List) if (!s.Mark.Reported) ReportCardSong(c, s, why.Length > 0 ? why : "the schedule ended");
        foreach (var t in c.Tallies) _scheduler.ReportEnd(t.Event, t.Label, how, "", t.Played, t.NotPlayed, t.From, DateTime.Now);
        if (c.Over)
        {
            _overs.Remove(c);
            if (c.Voice != null) _engine.StopCart(c.Voice);
        }
        else
        {
            if (_cards.TryGetValue(c.CardId, out var cur) && cur == c) _cards.Remove(c.CardId);
            var engine = c.Engine;
            c.Engine = null;
            if (engine != null)
            {
                try { engine.Stop(0.3); } catch { }
                _ = Task.Run(async () => { await Task.Delay(500); try { engine.StopOutput(); engine.Dispose(); } catch { } });
            }
        }
        StateChanged?.Invoke();
    }
}
