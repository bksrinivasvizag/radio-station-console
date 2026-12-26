using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using Xunit;

namespace RadioPlayer.Core.Tests;

/// <summary>Auto mode keeps up with the clocks: changed while it runs, in the Timeline, and with the default folder nothing is silent.</summary>
public class AutoKeepsUpTests
{
    private static readonly DateTime Day = Fx.Mon;

    /// <summary>40 songs of 5 minutes in "music", 12 in "spare", and a clock "Morning" at 8:00.</summary>
    private static async Task<(RunnerRig Rig, string Spare, int Gold)> Station()
    {
        var rig = new RunnerRig();
        string music = Path.Combine(rig.Dir.Path, "music"), spare = Path.Combine(rig.Dir.Path, "spare");
        for (int i = 1; i <= 40; i++) Fx.SilentWav(music, $"Artist{i} - Song {i}.wav", 300);
        for (int i = 1; i <= 12; i++) Fx.SilentWav(spare, $"Spare{i} - Spare {i}.wav", 240);
        var cat = rig.Lib.AddCategory("Gold", TrackKind.Song);
        await rig.Lib.ScanAsync(new[] { music }, new ImportOptions { Kind = TrackKind.Song, CategoryId = cat.Id });
        await rig.Lib.ScanAsync(new[] { spare }, new ImportOptions { Kind = TrackKind.Song });
        Give(rig, "Morning", 8, cat.Id);
        return (rig, spare, cat.Id);
    }

    private static Clock Give(RunnerRig rig, string name, int hour, int category)
    {
        var c = Fx.MakeClock(name, true, Fx.Song(category));
        rig.Program.Data.Clocks.Add(c);
        rig.Program.Data.Schedule.Set(0, hour, c.Id);
        return c;
    }

    private static async Task Later(RunnerRig rig, DateTime now)
    {
        rig.Runner.Tick(now.AddSeconds(1));                       // it sees the change…
        rig.Runner.Tick(now.AddSeconds(12));                      // …and a little later it plans again
        if (rig.Runner.Pending is { } p) await p;
        rig.Runner.Tick(now.AddSeconds(13));
    }

    [Fact]
    public async Task A_clock_given_an_hour_while_auto_runs_is_planned()
    {
        var (rig, _, gold) = await Station();
        using var _r = rig;
        rig.Runner.CreateLog(Day);
        var before = rig.Logs.Load(Day)!.Entries.Select(e => e.Path).ToList();
        var now = Day.AddHours(13.2);
        rig.Runner.Enable(now);
        Assert.Equal(("", (DateTime?)null), rig.Runner.ComingNext());

        Give(rig, "Afternoon", 14, gold);
        rig.Program.Save();
        await Later(rig, now);
        Assert.Equal(("Afternoon", (DateTime?)Day.AddHours(14)), rig.Runner.ComingNext());
        Assert.Empty(rig.Playlist.Items);                         // (silence is planned until then)
        Assert.Contains(rig.Messages, m => m.Contains("again from 14:00"));
        var saved = rig.Logs.Load(Day)!;
        Assert.Equal(before, saved.Entries.Take(before.Count).Select(e => e.Path));       // the morning is as it was
        Assert.All(saved.Entries.Skip(before.Count), e => Assert.Equal("Afternoon", e.ClockName));

        rig.Runner.Tick(Day.AddHours(14));
        Assert.True(rig.Engine.IsPlaying);
        Assert.Contains("Afternoon", rig.Playlist.CurrentItem!.Source);
    }

    [Fact]
    public async Task A_log_made_before_the_clock_was_there_is_made_again_when_auto_is_switched_on()
    {
        var (rig, _, gold) = await Station();
        using var _r = rig;
        var log = rig.Runner.CreateLog(Day);
        log.Plan = null;                                          // (as older versions wrote it)
        rig.Logs.Save(log);
        Give(rig, "Afternoon", 14, gold);
        rig.Runner.Enable(Day.AddHours(13));
        await rig.Runner.Pending!;
        Assert.Equal("Afternoon", rig.Runner.ComingNext()!.Value.Clock);
    }

    [Fact]
    public async Task Saving_without_a_change_plans_nothing_again()
    {
        var (rig, _, gold) = await Station();
        using var _r = rig;
        var c = Give(rig, "Afternoon", 14, gold);
        rig.Runner.CreateLog(Day);
        var now = Day.AddHours(13);
        rig.Runner.Enable(now);
        var log = rig.Runner.Log;
        c.Name = "After lunch";                                   // (the name and the colour change nothing one hears)
        c.Color = "#112233";
        rig.Program.Save();
        await Later(rig, now);
        Assert.Same(log, rig.Runner.Log);
        Assert.Null(rig.Runner.Pending);
    }

    [Fact]
    public async Task What_was_queued_from_a_changed_hour_makes_room_and_the_song_on_air_plays_on()
    {
        var (rig, _, gold) = await Station();
        using var _r = rig;
        Give(rig, "Nine", 9, gold);
        rig.Runner.CreateLog(Day);
        var now = Day.AddHours(8).AddMinutes(51);
        rig.Runner.Enable(now);
        rig.Runner.Tick(now);
        var current = rig.Playlist.CurrentItem;
        Assert.NotNull(current);
        Assert.Contains(rig.Playlist.Items, i => i.Source.Contains("“Nine”"));

        rig.Program.Data.Schedule.Set(0, 9, null);
        Give(rig, "Talk", 9, gold);
        rig.Program.Save();
        await Later(rig, now);
        Assert.Same(current, rig.Playlist.CurrentItem);
        Assert.DoesNotContain(rig.Playlist.Items, i => i.Source.Contains("“Nine”"));
        Assert.Contains(rig.Playlist.Items, i => i.Source.Contains("“Talk”"));
        Assert.Equal(rig.Playlist.Items.Count, rig.Playlist.Items.Select(i => i.Path).Distinct().Count());
    }

    [Fact]
    public void Only_what_is_still_to_come_counts_as_out_of_date()
    {
        var pd = new ProgramData();
        Clock Make(string name) { var c = new Clock { Name = name, Slots = { new ClockSlot() } }; pd.Clocks.Add(c); return c; }
        Clock a = Make("A"), b = Make("B");
        for (int h = 8; h < 12; h++) pd.Schedule.Set(0, h, a.Id);
        var log = new DayLog { Date = Day, Plan = pd.PlanOf(Day), Entries = Enumerable.Range(16, 8).Select(i => new LogEntry { PlannedStart = Day.AddMinutes(i * 30) }).ToList() };
        int? From(double hour) => log.OutOfDateFrom(pd.PlanOf(Day), Day.AddHours(hour));
        Assert.Null(From(0));

        pd.Schedule.Set(0, 10, b.Id);
        Assert.Equal(600, From(0));
        Assert.Equal(600, From(9.99));
        Assert.Null(From(10));                                    // it runs already: it stays as it is
        pd.Schedule.Set(0, 10, a.Id);
        Assert.Null(From(0));

        var program = pd.Schedule.Add(new TimedProgram { ClockId = b.Id, From = 570, To = 585, Days = DayFlags.All });
        Assert.Equal(570, From(9.2));                             // inside the hour that runs
        log.Plan = pd.PlanOf(Day);
        pd.Schedule.Programs.Remove(program);
        Assert.Equal(570, From(9.2));                             // and taken away again
        log.Plan = pd.PlanOf(Day);

        a.Slots.Add(new ClockSlot());
        Assert.Equal(600, From(9.2));                             // a line more: from the next hour on
        log.Plan = pd.PlanOf(Day);

        pd.Schedule.Set(0, 13, a.Id);
        Assert.Equal(13 * 60 + 30, From(13.5));                   // the hour that runs was silent: from now on
        pd.Schedule.Set(0, 13, null);
        pd.Schedule.Set(0, 11, null);
        Assert.Equal(660, From(9.2));                             // a clock taken away
    }

    [Fact]
    public async Task The_day_log_has_only_the_times_with_a_clock_and_auto_plays_the_default_folder_between_them()
    {
        var (rig, spare, gold) = await Station();
        using var _r = rig;
        Give(rig, "Evening", 20, gold);
        var without = rig.Runner.CreateLog(Day);
        rig.Program.Data.Settings.DefaultFolders = new() { spare };
        var log = rig.Runner.CreateLog(Day);
        Assert.Equal(new[] { (480, "Morning"), (1200, "Evening") }, log.Parts().Select(p => (p.From, p.Clock)));
        Assert.Equal(without.Entries.Select(e => e.PlannedStart), log.Entries.Select(e => e.PlannedStart));      // (each clock starts exactly at its time)
        Assert.Equal(Day.AddHours(8), log.Entries[0].PlannedStart);
        Assert.Empty(log.Problems);
        Assert.Equal("08:00–09:04 and 20:00–21:04", log.TimesWords());
        Assert.Equal(new[] { "00:00 to 08:00", "09:00 to 20:00", "21:00 to 24:00" }, log.Creation.Where(c => c.Contains("  no clock")).Select(c => c[..14]));

        // AUTO is on in the free time: it plays the folder, and the saved log stays as it was
        var now = Day.AddHours(12);
        rig.Runner.Enable(now);
        await rig.Runner.Pending!;
        rig.Runner.Tick(now);
        Assert.True(rig.Engine.IsPlaying);
        Assert.StartsWith(spare, rig.Playlist.CurrentItem!.Path);
        Assert.Equal(now, rig.Runner.Log!.Entries.First(e => e.PlannedStart >= Day.AddHours(10)).PlannedStart);    // (chosen from now on)
        Assert.Equal(log.Entries.Select(e => e.Path), rig.Logs.Load(Day)!.Entries.Select(e => e.Path));
        Assert.Equal(log.Entries.Select(e => e.Path), rig.Runner.Log.Entries.Where(e => e.ClockName != ProgramData.DefaultClockName).Select(e => e.Path));

        // the clocks change: only their part of the saved log is made again, and it still holds no folder song
        Give(rig, "Night", 22, gold);
        rig.Program.Save();
        await Later(rig, now);
        Assert.Equal(new[] { "Morning", "Evening", "Night" }, rig.Logs.Load(Day)!.Parts().Select(p => p.Clock));
        Assert.Equal(new[] { "Morning", "Default folder", "Evening", "Default folder", "Night", "Default folder" }, rig.Runner.Log!.Parts().Select(p => p.Clock));

        // the folder is taken off, and chosen again
        rig.Program.Data.Settings.DefaultFolders = null;
        rig.Program.Save();
        await Later(rig, now.AddMinutes(1));
        Assert.DoesNotContain(rig.Runner.Log!.Entries, e => e.PlannedStart > now.AddMinutes(1) && e.ClockName == ProgramData.DefaultClockName);
        Assert.Equal("Evening", rig.Runner.ComingNext()!.Value.Clock);
        rig.Program.Data.Settings.DefaultFolders = new() { spare };
        rig.Program.Save();
        await Later(rig, now.AddMinutes(2));
        Assert.Contains(rig.Runner.Coming(now.AddMinutes(2), Day.AddHours(13)), c => c.Origin.Words == "Default folder");
    }

    [Fact]
    public async Task A_day_log_of_an_older_version_loses_its_folder_songs_and_keeps_its_clocks()
    {
        var (rig, spare, _) = await Station();
        using var _r = rig;
        rig.Program.Data.Settings.DefaultFolders = new() { spare };
        var log = rig.Runner.CreateLog(Day);
        var paths = log.Entries.Select(e => e.Path).ToList();
        log.ClocksOnly = false;                                   // (as 1.1.4.6 to 1.1.4.9 wrote it)
        log.Entries.Insert(0, new LogEntry { PlannedStart = Day, Path = Directory.GetFiles(spare)[0], DurationSeconds = 240, ClockName = ProgramData.DefaultClockName });
        log.Creation.Insert(0, "00:00  Default folder: 15 tracks, 1:02:44");
        log.Plan = log.Plan!.Select(p => p.Clock == null ? p with { Lines = "ABCDEF" } : p).ToList();
        rig.Logs.Save(log);

        var read = rig.Logs.Load(Day)!;
        Assert.Equal(paths, read.Entries.Select(e => e.Path));
        Assert.DoesNotContain(read.Creation, c => c.Contains("Default folder:"));
        Assert.Null(read.OutOfDateFrom(rig.Program.Data.PlanOf(Day), Day));        // (nothing has to be made again)
    }

    [Fact]
    public async Task A_new_day_goes_on_with_the_default_folder_after_midnight()
    {
        var (rig, spare, _) = await Station();
        using var _r = rig;
        rig.Program.Data.Settings.DefaultFolders = new() { spare };
        var now = Day.AddHours(23.9);
        rig.Runner.Enable(now);
        for (int i = 0; i < 4; i++)
        {
            if (rig.Runner.Pending is { } p) await p;
            rig.Runner.Tick(now.AddSeconds(i));
        }
        Assert.Equal(Day.AddDays(1), rig.Runner.Log!.Date);
        Assert.Empty(rig.Logs.Load(Day.AddDays(1))!.Entries);                       // (Tuesday has no clock at all)
        var coming = rig.Runner.Coming(now.AddSeconds(4), Day.AddDays(1).AddHours(2));
        Assert.True(coming[^1].End >= Day.AddDays(1).AddHours(2));
        for (int i = 1; i < coming.Count; i++) Assert.InRange((coming[i].Start - coming[i - 1].End).TotalSeconds, -6, 1);
        for (int i = 1; i < coming.Count; i++) Assert.NotEqual(coming[i - 1].Title, coming[i].Title);
    }

    [Fact]
    public async Task The_default_folder_fills_every_time_without_a_clock()
    {
        var (rig, spare, gold) = await Station();
        using var _r = rig;
        var once = Fx.MakeClock("Once", false, Fx.Song(gold));    // plays one song, then has nothing more
        rig.Program.Data.Clocks.Add(once);
        rig.Program.Data.Schedule.Add(new TimedProgram { ClockId = once.Id, From = 14 * 60, To = 15 * 60, Days = DayFlags.All, OnTime = true });
        rig.Program.Data.Settings.DefaultFolders = new() { spare };
        var saved = rig.Runner.CreateLog(Day);
        Assert.DoesNotContain(saved.Entries, e => e.ClockName == ProgramData.DefaultClockName);
        var log = new AutoScheduler(rig.Lib, rig.Program.Data, overlapSeconds: rig.Engine.CrossfadeSeconds).AddFolderSongs(saved, Day);

        Assert.Equal(Day, log.Entries[0].PlannedStart);
        Assert.True(log.Entries[^1].PlannedEnd >= Day.AddDays(1));
        for (int i = 1; i < log.Entries.Count; i++) Assert.True((log.Entries[i].PlannedStart - log.Entries[i - 1].PlannedEnd).TotalSeconds <= 10, $"silence before {log.Entries[i].PlannedStart:HH:mm:ss}");
        Assert.Empty(log.Problems);
        Assert.All(log.Entries.Where(e => e.ClockName == ProgramData.DefaultClockName), e => Assert.StartsWith(spare, e.Path));
        var two = log.Entries.Where(e => e.Hour == 14).ToList();
        Assert.Equal(("Once", Day.AddHours(14), true), (two[0].ClockName, two[0].PlannedStart, two[0].OnTime));
        Assert.All(two.Skip(1), e => Assert.Equal(ProgramData.DefaultClockName, e.ClockName));
        for (int i = 1; i < log.Entries.Count; i++) Assert.NotEqual(log.Entries[i - 1].Path, log.Entries[i].Path);
        // the clock is planned at 8:00; the folder's last song may at most run over it a little, none starts just before it
        var eight = log.Entries.First(e => e.ClockName == "Morning");
        Assert.Equal(Day.AddHours(8), eight.PlannedStart);
        var before = log.Entries.Last(e => e.PlannedStart < eight.PlannedStart);
        Assert.InRange(before.PlannedEnd, Day.AddHours(8).AddSeconds(-10), Day.AddHours(8).AddMinutes(3));
        Assert.True(before.PlannedStart < Day.AddHours(8).AddSeconds(-60));
        var toTwo = log.Entries.Last(e => e.PlannedStart < Day.AddHours(14));
        Assert.True(toTwo.PlannedEnd <= Day.AddHours(14));        // (a program that is exactly on time cuts it)
        // hours of the folder that follow each other are one part of the day
        Assert.Equal(new[] { (0, "Default folder"), (480, "Morning"), (540, "Default folder"), (840, "Once"), (900, "Default folder") }, log.Parts().Select(p => (p.From, p.Clock)));
    }

    [Fact]
    public async Task With_a_default_folder_auto_plays_where_no_clock_runs_and_starts_the_clock_in_time()
    {
        var (rig, spare, gold) = await Station();
        using var _r = rig;
        rig.Runner.CreateLog(Day);
        var now = Day.AddHours(13).AddMinutes(30).AddSeconds(20);
        rig.Runner.Enable(now);
        Assert.False(rig.Engine.IsPlaying);

        rig.Program.Data.Settings.DefaultFolders = new() { spare };       // chosen while auto mode runs
        Give(rig, "Afternoon", 14, gold);
        rig.Program.Save();
        await Later(rig, now);
        Assert.True(rig.Engine.IsPlaying);
        Assert.StartsWith(spare, rig.Playlist.CurrentItem!.Path);

        var coming = rig.Runner.Coming(now.AddSeconds(13), Day.AddHours(15));
        Assert.Same(rig.Playlist.CurrentItem, coming[0].Item);
        Assert.Contains(coming, c => c.Item == null);                     // more than what is in the playlist
        var starts = Assert.Single(coming, c => c.NewClock == "Afternoon");
        Assert.InRange(starts.Start, Day.AddHours(14).AddSeconds(-10), Day.AddHours(14).AddMinutes(4));
        Assert.True(starts.ClockTracks >= 12);
        for (int i = 1; i < coming.Count; i++) Assert.InRange((coming[i].Start - coming[i - 1].End).TotalSeconds, -6, 1);
    }

    [Fact]
    public async Task Joined_in_the_middle_of_a_song_the_folder_goes_on_until_the_clocks_own_time()
    {
        var (rig, spare, gold) = await Station();
        using var _r = rig;
        rig.Program.Data.Settings.DefaultFolders = new() { spare };
        Give(rig, "Afternoon", 14, gold);
        rig.Runner.CreateLog(Day);
        var now = Day.AddHours(13).AddMinutes(41.5);
        rig.Runner.Enable(now);
        if (rig.Runner.Pending is { } p) await p;
        rig.Playlist.Remove(rig.Playlist.Items.Where(i => !i.IsCurrent && i.AutoClock == ProgramData.DefaultClockName).Take(1).ToList());      // (a song is taken out: the music runs ahead)
        rig.Runner.Tick(now);
        var clock = rig.Runner.Coming(now, Day.AddHours(15)).Single(c => c.NewClock == "Afternoon");
        Assert.InRange(clock.Start, Day.AddHours(14).AddSeconds(-20), Day.AddHours(14).AddMinutes(4));
        rig.Program.Data.Settings.TopUpMinutes = 30;
        rig.Runner.Tick(now);
        if (rig.Runner.Pending is { } more) await more;
        rig.Runner.Tick(now);
        Assert.Contains(rig.Messages, m => m.StartsWith("Added ") && m.EndsWith("until 14:00"));
        var items = rig.Playlist.Items.ToList();
        int at = items.FindIndex(i => i.Source.Contains("“Afternoon”"));
        Assert.True(at > 0);
        Assert.All(items.Take(at), i => Assert.StartsWith(spare, i.Path));
        // later than planned (a pause, a schedule): a folder song that would start after 14:00 makes way for the clock
        rig.Playlist.Remove(rig.Playlist.Items.Where(i => !i.IsCurrent).ToList());
        var late = rig.Runner.Coming(Day.AddHours(13.95), Day.AddHours(15)).Where(c => c.Item == null).ToList();
        Assert.DoesNotContain(late.TakeWhile(c => c.NewClock != "Afternoon"), c => c.Start > Day.AddHours(14).AddSeconds(-10));
        Assert.InRange(items.Take(at).Sum(i => i.Duration.TotalSeconds - 4), (Day.AddHours(14) - now).TotalSeconds - 25, (Day.AddHours(14) - now).TotalSeconds + 240);
    }

    [Fact]
    public async Task Songs_that_are_gone_leave_no_silence_with_a_default_folder()
    {
        var (rig, spare, _) = await Station();
        using var _r = rig;
        rig.Program.Data.Settings.DefaultFolders = new() { spare };
        // a log that has nothing before 14:00 (its songs were deleted, or taken out of the playlist)
        rig.Logs.Save(new DayLog { Date = Day, Plan = rig.Program.Data.PlanOf(Day), Entries = { new LogEntry { Seq = 1, PlannedStart = Day.AddHours(14), Hour = 14, Path = rig.Songs(1)[0], DurationSeconds = 180 } } });
        var now = Day.AddHours(10);
        rig.Runner.Enable(now);
        if (rig.Runner.Pending is { } p) await p;
        rig.Runner.Tick(now.AddSeconds(1));
        Assert.True(rig.Engine.IsPlaying);
        Assert.StartsWith(spare, rig.Playlist.CurrentItem!.Path);

        rig.Playlist.Pause();
        int items = rig.Playlist.Items.Count;
        rig.Runner.Tick(now.AddMinutes(3));
        Assert.Equal(items, rig.Playlist.Items.Count);                     // paused by hand: nothing is added
    }

    [Fact]
    public async Task The_timeline_knows_the_planned_songs_with_their_times()
    {
        var (rig, _, gold) = await Station();
        using var _r = rig;
        Give(rig, "Afternoon", 14, gold);
        var log = rig.Runner.CreateLog(Day);
        var now = Day.AddHours(13.5);
        Assert.Empty(rig.Runner.Coming(now, Day.AddDays(1)));              // auto mode is off
        rig.Runner.Enable(now);
        Assert.Empty(rig.Runner.Coming(now, Day.AddHours(14)));
        var coming = rig.Runner.Coming(now, Day.AddDays(1));
        var planned = log.Entries.Where(e => e.Hour == 14).ToList();
        Assert.Equal(planned.Select(e => (e.PlannedStart, e.Title)), coming.Select(c => (c.Start, c.Title)));
        Assert.Equal("Afternoon", coming[0].NewClock);
        Assert.Equal(planned.Count, coming[0].ClockTracks);
        Assert.All(coming.Skip(1), c => Assert.Null(c.NewClock));
    }

    [Fact]
    public void Without_a_default_folder_nothing_changes()
    {
        var pd = new ProgramData();
        Assert.Null(pd.DefaultClock());
        Assert.All(pd.PlanOf(Day), p => Assert.Equal("", p.Lines));
        pd.Settings.DefaultFolders = new() { "C:\\Songs" };
        Assert.All(pd.PlanOf(Day), p => Assert.Equal("", p.Lines));        // (the folder is no part of a day log)
        Assert.Equal(pd.Settings.DefaultFolders, pd.Snapshot().Settings.DefaultFolders);
    }
}
