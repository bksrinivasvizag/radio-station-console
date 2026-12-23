using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer.Core.Tests;

/// <summary>The Scheduler (BK Audio Player's rules): times, "until", fade before, skips, folders in turn, old files, the log, copies.</summary>
public class SchedulerTests
{
    // 2026-12-07 is a Monday
    private static readonly DateTime Monday9 = new(2026, 12, 7, 9, 0, 0);

    private static SchedulerService Service(TempDir dir, Func<string, bool>? remote = null)
    {
        var copies = new ScheduleCopies(dir.File("copies"), dir.File("schedule-copies.json"));
        if (remote != null) copies.IsRemote = remote;
        return new SchedulerService(new InlineSyncContext(), dir.File("schedule.json"), dir.File("log"), copies) { Now = () => Monday9 };
    }

    private static ScheduledEvent Daily(params string[] times) => new()
    {
        Name = "Test",
        Songs = { new ScheduleSong { Path = @"C:\x\a.mp3", Name = "a" } },
        Times = times.Select(t => new ScheduleTime { At = TimeSpan.Parse(t) }).ToList(),
    };

    [Fact]
    public void A_time_fires_once_and_is_not_played_late_after_two_minutes()
    {
        using var dir = new TempDir();
        var svc = Service(dir);
        var ev = Daily("09:00");
        svc.Events.Add(ev);
        Assert.Empty(svc.Tick(Monday9.AddSeconds(-1)));
        Assert.Single(svc.Tick(Monday9));
        Assert.Empty(svc.Tick(Monday9.AddSeconds(5)));            // once

        var late = Daily("09:00");
        svc.Events.Add(late);
        Assert.Empty(svc.Tick(Monday9.AddMinutes(2)));            // missed: not played late
        svc.Events.Remove(late);
        var ok = Daily("09:00");
        svc.Events.Add(ok);
        Assert.Single(svc.Tick(Monday9.AddSeconds(119)));          // within the 2 minutes
    }

    [Fact]
    public void Several_times_and_selected_days()
    {
        using var dir = new TempDir();
        var svc = Service(dir);
        var ev = Daily("09:00", "13:00:30");
        ev.Repeat = ScheduleRepeat.Days;
        ev.Days = DayFlags.Monday | DayFlags.Saturday;
        svc.Events.Add(ev);
        Assert.Single(svc.Tick(Monday9));
        var f = Assert.Single(svc.Tick(Monday9.Date + new TimeSpan(13, 0, 31)));
        Assert.Equal("13:00:30", f.Label);
        Assert.Empty(svc.Tick(Monday9.AddDays(1)));               // Tuesday
        Assert.Single(svc.Tick(Monday9.AddDays(5)));              // Saturday
    }

    [Fact]
    public void With_until_a_late_start_still_happens_until_30_seconds_before_it()
    {
        using var dir = new TempDir();
        var svc = Service(dir);
        var a = Daily("09:00");
        a.Times[0].Until = TimeSpan.Parse("09:10");
        svc.Events.Add(a);
        var f = Assert.Single(svc.Tick(Monday9.AddMinutes(9).AddSeconds(29)));
        Assert.Equal(Monday9.AddMinutes(10), f.EndAt);

        var b = Daily("09:00");
        b.Times[0].Until = TimeSpan.Parse("09:10");
        svc.Events.Add(b);
        Assert.Empty(svc.Tick(Monday9.AddMinutes(9).AddSeconds(31)));
    }

    [Fact]
    public void A_time_whose_until_is_after_midnight_still_starts_the_next_day()
    {
        using var dir = new TempDir();
        var svc = Service(dir);
        var ev = Daily("23:00");
        ev.Times[0].Until = TimeSpan.Parse("01:00");
        ev.Repeat = ScheduleRepeat.Date;
        ev.Date = Monday9.Date;
        svc.Events.Add(ev);
        var f = Assert.Single(svc.Tick(Monday9.Date.AddDays(1).AddMinutes(30)));     // Tuesday 00:30
        Assert.Equal(Monday9.Date.AddDays(1).AddHours(1), f.EndAt);
        Assert.Equal(Monday9.Date.AddHours(23), f.StartAt);
    }

    [Fact]
    public void Fade_before_hands_the_time_over_early_and_the_songs_start_at_the_time()
    {
        using var dir = new TempDir();
        var svc = Service(dir);
        var ev = Daily("09:00");
        ev.FadeBefore = 10;
        svc.Events.Add(ev);
        Assert.Empty(svc.Tick(Monday9.AddSeconds(-11)));
        var f = Assert.Single(svc.Tick(Monday9.AddSeconds(-10)));
        Assert.Equal(Monday9, f.StartAt);

        var other = Daily("09:00");
        other.FadeBefore = 10;
        other.Card = "another card";                                 // (on another card nothing fades)
        svc.Events.Add(other);
        Assert.Empty(svc.Tick(Monday9.AddSeconds(-5)));
    }

    [Fact]
    public void A_skipped_time_does_not_play_and_undo_brings_it_back()
    {
        using var dir = new TempDir();
        var svc = Service(dir);
        var ev = Daily("09:00", "10:00");
        svc.Events.Add(ev);
        string key9 = ScheduledEvent.Key(Monday9.Date, TimeSpan.FromHours(9));
        string key10 = ScheduledEvent.Key(Monday9.Date, TimeSpan.FromHours(10));
        svc.Skip(ev, key9);
        Assert.Empty(svc.Tick(Monday9));
        Assert.Contains(key9, ev.Fired);
        Assert.Equal(Monday9.AddHours(1), svc.NextRun(ev, Monday9.AddSeconds(-30)));

        svc.Skip(ev, key10);
        svc.Unskip(ev, key10);
        Assert.Single(svc.Tick(Monday9.AddHours(1)));
    }

    [Fact]
    public void Skip_today_skips_all_its_times_that_day()
    {
        using var dir = new TempDir();
        var svc = Service(dir);
        var ev = Daily("09:00", "10:00");
        svc.Events.Add(ev);
        svc.Skip(ev, ScheduledEvent.Key(Monday9.Date, TimeSpan.FromHours(9)), wholeDay: true);
        Assert.Empty(svc.Tick(Monday9));
        Assert.Empty(svc.Tick(Monday9.AddHours(1)));
        Assert.Single(svc.Tick(Monday9.AddDays(1)));
    }

    [Fact]
    public async Task A_song_skipped_beforehand_is_left_out_of_its_time()
    {
        using var dir = new TempDir();
        var svc = Service(dir);
        var ev = Daily("09:00");
        ev.Songs.Add(new ScheduleSong { Path = @"C:\x\b.mp3", Name = "b" });
        svc.Events.Add(ev);
        string key = ScheduledEvent.Key(Monday9.Date, TimeSpan.FromHours(9));
        svc.SkipSong(ev, key, @"C:\x\a.mp3");
        Assert.True(svc.IsSongSkipped(ev, key, @"C:\x\a.mp3"));
        var fire = Assert.Single(svc.Tick(Monday9));
        var songs = await svc.ResolveAsync(fire);
        Assert.NotNull(songs);
        Assert.Equal("b", Assert.Single(songs!).Title);
    }

    [Fact]
    public void A_1_0_timed_event_becomes_a_schedule()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("schedule.json"),
            """[{"Id":"7d0e3a52-37c8-4a5e-8f43-5d7c1d0a9b11","Name":"News","Enabled":true,"Time":"18:00:00","Days":31,"Action":3,"Path":"C:\\x\\news.mp3","LastRun":"2026-12-04T18:00:02","Until":null}]""");
        var svc = Service(dir);
        var ev = Assert.Single(svc.Events);
        Assert.Equal("News", ev.Name);
        Assert.Equal(TimeSpan.FromHours(18), Assert.Single(ev.Times).At);
        Assert.Equal(ScheduleRepeat.Days, ev.Repeat);
        Assert.Equal(DayFlags.Weekdays, ev.Days);
        Assert.Equal(ScheduleStart.Over, ev.Start);
        Assert.Equal(@"C:\x\news.mp3", Assert.Single(ev.Songs).Path);
        Assert.Contains("2026-12-04 18:00:00", ev.Fired);

        // written in the new form, without the old fields
        var text = File.ReadAllText(dir.File("schedule.json"));
        Assert.DoesNotContain("\"Action\"", text);
        Assert.DoesNotContain("\"LastRun\"", text);
        var again = Service(dir);
        Assert.Equal(TimeSpan.FromHours(18), Assert.Single(Assert.Single(again.Events).Times).At);
    }

    [Fact]
    public void Old_actions_map_to_how_it_comes_in()
    {
        var stop = new ScheduledEvent { OldTime = TimeSpan.FromHours(1), OldAction = ScheduleAction.StopPlayback, OldPath = "" };
        Assert.True(stop.Migrate());
        Assert.Equal(ScheduleSource.Stop, stop.Source);
        var list = new ScheduledEvent { OldTime = TimeSpan.FromHours(1), OldAction = ScheduleAction.StartPlaylist, OldPath = @"C:\x\day.m3u" };
        list.Migrate();
        Assert.True(list.Replace);
        var next = new ScheduledEvent { OldTime = TimeSpan.FromHours(1), OldAction = ScheduleAction.InsertNext, OldPath = @"C:\x\a.mp3" };
        next.Migrate();
        Assert.Equal(ScheduleStart.AfterSong, next.Start);
        Assert.False(new ScheduledEvent().Migrate());
    }

    [Fact]
    public void A_folder_in_turn_plays_every_song_once_before_a_new_round()
    {
        var files = new List<string> { "1.mp3", "2.mp3", "sub/3.mp3", "4.mp3", "5.mp3" };
        var ev = new ScheduledEvent { Source = ScheduleSource.Folder, Folder = @"C:\music", PerRun = 2 };
        var rand = new Random(7);
        var played = new List<string>();
        for (int time = 0; time < 3; time++)
        {
            var pool = ScheduleRotation.Refresh(ev, files, new Dictionary<string, double>(), rand);
            var picks = ev.Rot!.Next.ToList();
            Assert.Equal(2, picks.Count);
            played.AddRange(picks);
            ScheduleRotation.Advance(pool, ev.Rot, picks);
            ev.Rot.Next = ScheduleRotation.Pick(pool, ev.Rot, ScheduleRotation.Limit.Of(ev, ev.Rot.Len), ev.Order, rand);
        }
        Assert.Equal(5, played.Take(5).Distinct().Count());            // all five before any song again
        Assert.Equal(2, ev.Rot!.Round);
    }

    [Fact]
    public void By_name_goes_on_from_where_it_stopped()
    {
        var files = new List<string> { "1.mp3", "2.mp3", "3.mp3", "4.mp3", "5.mp3" };
        var ev = new ScheduledEvent { Source = ScheduleSource.Folder, Folder = @"C:\music", PerRun = 2, Order = "name" };
        var rand = new Random(1);
        var times = new List<string>();
        for (int time = 0; time < 3; time++)
        {
            var pool = ScheduleRotation.Refresh(ev, files, new Dictionary<string, double>(), rand);
            var picks = ev.Rot!.Next.ToList();
            times.Add(string.Join(",", picks));
            ScheduleRotation.Advance(pool, ev.Rot, picks);
            ev.Rot.Next = new();
        }
        Assert.Equal(new[] { "1.mp3,2.mp3", "3.mp3,4.mp3", "5.mp3,1.mp3" }, times);
    }

    [Fact]
    public void With_minutes_the_songs_fit_and_longer_ones_are_left_out()
    {
        var files = new List<string> { "a.mp3", "b.mp3", "c.mp3", "long.mp3" };
        var len = new Dictionary<string, double> { ["a.mp3"] = 120, ["b.mp3"] = 150, ["c.mp3"] = 200, ["long.mp3"] = 900 };
        var ev = new ScheduledEvent { Source = ScheduleSource.Folder, Folder = @"C:\music", Limit = "time", Minutes = 5 };
        ScheduleRotation.Refresh(ev, files, len, new Random(3));
        Assert.Equal(1, ev.Rot!.Long);
        Assert.Equal(3, ev.Rot.Total);
        Assert.True(ev.Rot.Next.Sum(f => len[f]) <= 300);
        Assert.DoesNotContain("long.mp3", ev.Rot.Next);
    }

    [Fact]
    public void Swap_puts_another_song_in_its_place()
    {
        var pool = new List<string> { "a", "b", "c", "d" };
        var ev = new ScheduledEvent { Source = ScheduleSource.Folder, Folder = @"C:\music", PerRun = 2, Rot = new ScheduleRot { Next = new() { "a", "b" } } };
        var put = ScheduleRotation.Swap(ev, pool, "a", new Random(2));
        var x = Assert.Single(put);
        Assert.NotEqual("a", x);
        Assert.NotEqual("b", x);
        Assert.Equal(2, ev.Rot!.Next.Count);
        Assert.Contains("b", ev.Rot.Next);
    }

    [Fact]
    public async Task A_folder_time_counts_its_songs_but_play_now_does_not()
    {
        using var dir = new TempDir();
        var folder = Path.Combine(dir.Path, "Bhajans");
        Directory.CreateDirectory(folder);
        foreach (var n in new[] { "1.mp3", "2.mp3", "3.mp3", "4.mp3" }) File.WriteAllBytes(Path.Combine(folder, n), new byte[16]);
        var svc = Service(dir);
        var ev = new ScheduledEvent { Name = "Bhajans", Source = ScheduleSource.Folder, Folder = folder, PerRun = 2, Times = { new ScheduleTime { At = TimeSpan.FromHours(9) } } };
        svc.Events.Add(ev);
        var songs = await svc.ResolveAsync(svc.Tick(Monday9).Single());
        Assert.Equal(2, songs!.Count);
        Assert.Equal(2, ev.Rot!.Played.Count);
        Assert.Equal(2, ev.Rot.Next.Count);
        Assert.Empty(ev.Rot.Next.Intersect(ev.Rot.Played));

        ScheduleFire? tried = null;
        svc.Due += f => tried = f;
        svc.RunNow(ev);
        Assert.False(tried!.Counted);
        await svc.ResolveAsync(tried);
        Assert.Equal(2, ev.Rot.Played.Count);                           // (not counted)

        // a song that didn't play is not counted any more: it comes another time
        var rel = ev.Rot.Played[0];
        svc.ReportSong(ev, "09:00", "x", SongOutcome.Skipped, "test", null, null, 0, 0, rel, counted: true);
        Assert.DoesNotContain(rel, ev.Rot.Played);
        Assert.Contains("round 1", File.ReadAllText(svc.Log.CurrentFile));
    }

    [Fact]
    public void Overlaps_on_the_same_sound_card_are_found()
    {
        using var dir = new TempDir();
        var svc = Service(dir);
        var a = Daily("13:00");
        a.Times[0].Until = TimeSpan.Parse("13:05");
        var b = Daily("13:02");
        b.Name = "News";
        b.Times[0].Until = TimeSpan.Parse("13:10");
        svc.Events.Add(a);
        svc.Events.Add(b);
        var line = Assert.Single(svc.Overlaps(a, Monday9));
        Assert.Contains("“News”", line);
        b.Card = "Studio 2";
        Assert.Empty(svc.Overlaps(a, Monday9));
    }

    [Fact]
    public void Words_for_the_list()
    {
        using var dir = new TempDir();
        var svc = Service(dir);
        var ev = Daily("07:00", "13:00");
        ev.Times[1].Until = TimeSpan.Parse("13:30");
        svc.Events.Add(ev);
        Assert.Equal("07:00, 13:00 – 13:30 · every day", svc.WhenWords(ev, Monday9));
        Assert.Equal("13:00", svc.NextWords(ev, Monday9));
        Assert.Equal($"{Monday9.AddDays(1):ddd} 07:00", svc.NextWords(ev, Monday9.AddHours(5)));
        ev.Enabled = false;
        Assert.Equal("off", svc.NextWords(ev, Monday9));
        ev.Enabled = true;
        ev.Repeat = ScheduleRepeat.Date;
        ev.Date = Monday9.Date.AddDays(-1);
        Assert.Equal("done", svc.NextWords(ev, Monday9));
        svc.On = false;
        ev.Repeat = ScheduleRepeat.Daily;
        Assert.Equal("off", svc.NextWords(ev, Monday9));
        Assert.Empty(svc.Tick(Monday9.Date.AddHours(13)));             // off: nothing plays
        Assert.Contains("Songs: a.", svc.Describe(ev, Monday9));
    }

    [Fact]
    public void A_youtube_live_needs_an_until()
    {
        var ev = Daily("18:00");
        ev.Songs[0] = new ScheduleSong { Path = "https://www.youtube.com/@somechannel/live" };
        Assert.NotNull(SchedulerService.Check(ev));
        ev.Times[0].Until = TimeSpan.Parse("19:30");
        Assert.Null(SchedulerService.Check(ev));
        Assert.Equal("Add at least one time", SchedulerService.Check(new ScheduledEvent { Songs = { new ScheduleSong { Path = "x" } } }));
    }

    [Fact]
    public void The_log_has_day_headers_and_reads_back()
    {
        using var dir = new TempDir();
        var now = Monday9;
        var log = new ScheduleLog(dir.File("log"), () => now);
        log.Write("▶  “News” at 09:00 — 1 song", "     ♪ played       news — 09:00:00–09:02:00 (2:00)");
        now = now.AddDays(1);
        log.Write("■  “News” at 09:00 finished — 1 played");
        var text = File.ReadAllText(log.CurrentFile);
        Assert.Contains("──────── Monday 7 December 2026 ────────", text);
        Assert.Contains("──────── Tuesday 8 December 2026 ────────", text);
        var lines = log.Read(1);
        Assert.Equal(3, lines.Count);
        Assert.Equal(Monday9.Date.AddDays(1), lines[2].Day);
        Assert.True(lines[1].IsDetail);
        Assert.StartsWith("Date,Time,What happened", ScheduleLog.ToCsv(lines));
    }

    [Fact]
    public async Task Network_songs_are_copied_here_and_unused_copies_go()
    {
        using var dir = new TempDir();
        var nas = Path.Combine(dir.Path, "nas");
        Directory.CreateDirectory(nas);
        var song = Path.Combine(nas, "prayer.mp3");
        File.WriteAllBytes(song, new byte[64]);
        var svc = Service(dir, p => p.StartsWith(nas, StringComparison.OrdinalIgnoreCase));
        var ev = Daily("09:00");
        ev.Songs[0] = new ScheduleSong { Path = song, Name = "prayer" };
        Assert.Equal(SongWhere.Remote, svc.Copies.WhereInEditor(ev.Songs[0]));
        svc.Events.Add(ev);
        var r = await svc.Copies.SyncAsync(() => svc.Events.ToList());
        Assert.Equal(1, r.Copied);
        Assert.Equal(song, ev.Songs[0].From);
        Assert.True(File.Exists(ev.Songs[0].Path));
        Assert.Equal(SongWhere.Here, svc.Copies.Where(ev.Songs[0]));
        var copy = ev.Songs[0].Path;

        svc.Events.Clear();
        r = await svc.Copies.SyncAsync(() => svc.Events.ToList());
        Assert.Equal(1, r.Removed);
        Assert.False(File.Exists(copy));
    }
}
