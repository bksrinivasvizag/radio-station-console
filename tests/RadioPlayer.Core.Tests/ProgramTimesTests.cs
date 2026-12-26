using System.Text.Json;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using static RadioPlayer.Core.Tests.Fx;

namespace RadioPlayer.Core.Tests;

/// <summary>Programs with their own start and end (08:00 to 08:30, 08:05 to 08:25…) over the hours of the week.</summary>
public class ProgramTimesTests
{
    private static readonly DateTime Day = Fx.Mon;
    private static int At(string t) => DayTime.Parse(t)!.Value;

    private static (ProgramData Data, Clock Hour, Clock Talk) Data()
    {
        var pd = new ProgramData();
        var hour = new Clock { Name = "Hour", Slots = { Song() } };
        var talk = new Clock { Name = "Talk", Slots = { Song() } };
        pd.Clocks.AddRange(new[] { hour, talk });
        for (int h = 0; h < 24; h++) pd.Schedule.Set(0, h, hour.Id);
        return (pd, hour, talk);
    }

    private static TimedProgram Timed(Clock? c, string from, string to, DayFlags days = DayFlags.All, bool onTime = true)
        => new() { ClockId = c?.Id, From = At(from), To = At(to), Days = days, OnTime = onTime };

    /// <summary>"08:00-08:30 Talk" for the pieces that differ from whole hours of the hour clock.</summary>
    private static string[] Pieces(ProgramData pd, DateTime date, int from = 0, int to = 24)
        => pd.Schedule.SegmentsFor(date).Where(s => s.From >= from * 60 && s.From < to * 60)
             .Select(s => $"{DayTime.Text(s.From)}-{DayTime.Text(s.To)} {pd.FindClock(s.ClockId)?.Name ?? "-"}").ToArray();

    [Theory]
    [InlineData("8", 480)]
    [InlineData("8:05", 485)]
    [InlineData("8.05", 485)]
    [InlineData("805", 485)]
    [InlineData("0805", 485)]
    [InlineData(" 08:25 ", 505)]
    [InlineData("24:00", 1440)]
    [InlineData("24", 1440)]
    [InlineData("0", 0)]
    [InlineData("8:5", null)]
    [InlineData("8:60", null)]
    [InlineData("25", null)]
    [InlineData("24:01", null)]
    [InlineData("abc", null)]
    [InlineData("", null)]
    [InlineData("-1", null)]
    public void Times_are_read_as_people_write_them(string text, int? minutes) => Assert.Equal(minutes, DayTime.Parse(text));

    [Fact]
    public void Days_are_named_shortly()
    {
        Assert.Equal("every day", DayTime.Text(DayFlags.All));
        Assert.Equal("Mon to Fri", DayTime.Text(DayFlags.Weekdays));
        Assert.Equal("Sat and Sun", DayTime.Text(DayFlags.Saturday | DayFlags.Sunday));
        Assert.Equal("Mon, Wed, Fri", DayTime.Text(DayFlags.Monday | DayFlags.Wednesday | DayFlags.Friday));
        Assert.Equal("Tue", DayTime.Text(DayFlags.Tuesday));
    }

    [Fact]
    public void Without_programs_a_day_is_24_whole_hours()
    {
        var (pd, _, _) = Data();
        var day = pd.Schedule.SegmentsFor(Day);
        Assert.Equal(24, day.Count);
        Assert.All(day, s => Assert.True(s.Whole && !s.Timed && !s.OnTime && s.To - s.From == 60));
    }

    [Fact]
    public void Two_half_hours_share_an_hour()
    {
        var (pd, _, talk) = Data();
        var news = new Clock { Name = "News", Slots = { Song() } };
        pd.Clocks.Add(news);
        pd.Schedule.Add(Timed(talk, "8:00", "8:30"));
        pd.Schedule.Add(Timed(news, "8:30", "9:00"));
        Assert.Equal(new[] { "07:00-08:00 Hour", "08:00-08:30 Talk", "08:30-09:00 News", "09:00-10:00 Hour" }, Pieces(pd, Day, 7, 10));
        Assert.Equal(new[] { "08:00-08:30 Talk", "08:30-09:00 News" }, Pieces(pd, Day.AddDays(1), 8, 9));       // (nothing in the grid on Tuesday)
        Assert.Same(talk, pd.ClockFor(Day, 8));
    }

    [Fact]
    public void A_program_inside_an_hour_leaves_the_rest_to_the_hour()
    {
        var (pd, _, talk) = Data();
        pd.Schedule.Add(Timed(talk, "8:05", "8:25", DayFlags.Monday));
        Assert.Equal(new[] { "08:00-08:05 Hour", "08:05-08:25 Talk", "08:25-09:00 Hour" }, Pieces(pd, Day, 8, 9));
        var parts = pd.Schedule.SegmentsFor(Day).Where(s => s.From is >= 480 and < 540).ToList();
        Assert.Equal(parts[0].Key, parts[2].Key);                       // the same hour goes on
        Assert.True(parts[1].OnTime);
        Assert.False(parts[2].OnTime);
        Assert.False(parts[0].Whole);
    }

    [Fact]
    public void Of_programs_that_overlap_the_one_that_started_last_plays_and_the_other_goes_on()
    {
        var (pd, hour, talk) = Data();
        var s = pd.Schedule;
        s.Add(Timed(talk, "8:15", "8:19"));
        s.Add(Timed(hour, "8:00", "9:30"));
        Assert.Equal(new[] { "08:00-08:15 Hour", "08:15-08:19 Talk", "08:19-09:30 Hour" }, Pieces(pd, Day.AddDays(1), 8, 9));
        var outer = s.SegmentsFor(Day.AddDays(1)).Where(x => x.ClockId == hour.Id).ToList();
        Assert.Equal(outer[0].Key, outer[1].Key);
        Assert.True(outer[0].OnTime);
        Assert.False(outer[1].OnTime);                                  // it goes on: no cut there
    }

    [Fact]
    public void A_program_past_midnight_belongs_to_the_day_it_starts_on()
    {
        var (pd, _, talk) = Data();
        pd.Schedule.Add(Timed(talk, "23:30", "0:45", DayFlags.Sunday));
        Assert.Equal(new[] { "23:00-23:30 -", "23:30-24:00 Talk" }, Pieces(pd, Day.AddDays(6), 23));
        Assert.Equal(new[] { "00:00-00:45 Talk", "00:45-01:00 Hour" }, Pieces(pd, Day, 0, 1));
        Assert.False(pd.Schedule.SegmentsFor(Day)[0].OnTime);           // it started yesterday: nothing is cut at midnight
        Assert.Equal(new[] { "00:00-01:00 -" }, Pieces(pd, Day.AddDays(1), 0, 1));
    }

    [Fact]
    public void Dates_win_over_programs_and_may_have_minutes()
    {
        var (pd, _, talk) = Data();
        pd.Schedule.Add(Timed(talk, "8:00", "9:00"));
        pd.Schedule.Overrides.Add(new DateOverride { Date = Day, FromHour = 8, FromMinute = 15, ToHour = 8, ToMinute = 19, ClockId = null });
        Assert.Equal(new[] { "08:00-08:15 Talk", "08:15-08:19 -", "08:19-09:00 Talk" }, Pieces(pd, Day, 8, 9));
        Assert.Equal(new[] { "08:00-09:00 Talk" }, Pieces(pd, Day.AddDays(7), 8, 9));

        // whole hours on a date stay whole hours, as in the grid
        pd.Schedule.Overrides.Add(new DateOverride { Date = Day, FromHour = 8, ToHour = 10, ClockId = talk.Id });
        Assert.Equal(new[] { "08:00-09:00 Talk", "09:00-10:00 Talk" }, Pieces(pd, Day, 8, 10));
        Assert.All(pd.Schedule.SegmentsFor(Day).Where(s => s.From is >= 480 and < 600), s => Assert.True(s.Whole && !s.OnTime));
    }

    [Fact]
    public void Painting_replaces_what_starts_there_and_keeps_the_rest()
    {
        var (pd, hour, talk) = Data();
        var s = pd.Schedule;
        var p = s.Paint(DayFlags.Weekdays, At("8:00"), At("8:30"), talk.Id, true)!;
        Assert.Equal(DayFlags.Weekdays, p.Days);

        // the same program on Saturday joins it
        Assert.Same(p, s.Paint(DayFlags.Saturday, At("8:00"), At("8:30"), talk.Id, true));
        Assert.Equal(DayFlags.Weekdays | DayFlags.Saturday, Assert.Single(s.Programs).Days);

        // another clock on Monday only: the others keep theirs
        s.Paint(DayFlags.Monday, At("8:00"), At("8:30"), hour.Id, true);
        Assert.Equal(new[] { "08:00-08:30 Hour", "08:30-09:00 Hour" }, Pieces(pd, Day, 8, 9));
        Assert.Contains("08:00-08:30 Talk", Pieces(pd, Day.AddDays(1), 8, 9));
        Assert.Equal(2, s.Programs.Count);

        // painted over the end of nothing, the start of one that is longer: that one starts later now
        s.Programs.Clear();
        s.Add(Timed(talk, "8:15", "9:15", DayFlags.Monday));
        s.Paint(DayFlags.Monday, At("8:00"), At("8:30"), hour.Id, true);
        Assert.Equal(new[] { "08:00-08:30 Hour", "08:30-09:15 Talk", "09:15-10:00 Hour" }, Pieces(pd, Day, 8, 10));
    }

    [Fact]
    public void Clearing_takes_a_program_away_and_leaves_silence_only_over_an_hour_with_a_clock()
    {
        var (pd, _, talk) = Data();
        var s = pd.Schedule;
        s.Paint(DayFlags.All, At("8:00"), At("8:30"), talk.Id, true);
        Assert.Null(s.Paint(DayFlags.All, At("8:00"), At("8:30"), null, true));          // the program goes, the hour is back
        Assert.Empty(s.Programs);
        Assert.Equal(new[] { "08:00-09:00 Hour" }, Pieces(pd, Day, 8, 9));
        Assert.NotNull(s.Paint(DayFlags.All, At("8:00"), At("8:30"), null, true));       // once more: silence, on Monday only (it has the hour clock)
        Assert.Equal(DayFlags.Monday, Assert.Single(s.Programs).Days);
        Assert.Equal(new[] { "08:00-08:30 -", "08:30-09:00 Hour" }, Pieces(pd, Day, 8, 9));
        Assert.Equal(new[] { "08:00-09:00 -" }, Pieces(pd, Day.AddDays(1), 8, 9));
        Assert.Null(s.Paint(DayFlags.All, At("8:00"), At("8:30"), null, true));          // and again: the silence goes
        Assert.Empty(s.Programs);
    }

    [Fact]
    public void The_program_behind_a_piece_is_known()
    {
        var (pd, _, talk) = Data();
        var s = pd.Schedule;
        var p = s.Add(Timed(talk, "23:30", "0:45", DayFlags.Sunday | DayFlags.Tuesday));
        Assert.Equal((p, 6), s.ProgramOf(s.WeekDay(6)[^1], 6));
        Assert.Equal((p, 6), s.ProgramOf(s.WeekDay(0)[0], 0));          // Monday's first piece began on Sunday
        Assert.Null(s.ProgramOf(s.WeekDay(0)[5], 0));
        Assert.Equal("23:30 to 00:45 (next day)", p.Times);
        s.TakeOff(p, 6);
        Assert.Equal(DayFlags.Tuesday, p.Days);
        s.TakeOff(p, 1);
        Assert.Empty(s.Programs);
    }

    [Fact]
    public void A_deleted_clock_takes_its_programs_along()
    {
        var (pd, _, talk) = Data();
        pd.Schedule.Add(Timed(talk, "8:00", "8:30"));
        pd.Schedule.RemoveClock(talk.Id);
        Assert.Empty(pd.Schedule.Programs);
    }

    [Fact]
    public void Next_run_is_found_to_the_minute()
    {
        var (pd, _, talk) = Data();
        pd.Schedule.Add(Timed(talk, "8:05", "8:25", DayFlags.Tuesday));
        Assert.Equal(Day.AddDays(1).AddMinutes(485), pd.NextRun(talk, Day.AddHours(12)));
        Assert.Equal(Day.AddDays(1).AddMinutes(490), pd.NextRun(talk, Day.AddDays(1).AddMinutes(490)));      // it runs now
        Assert.Equal(Day.AddDays(8).AddMinutes(485), pd.NextRun(talk, Day.AddDays(1).AddMinutes(510)));
        Assert.Null(pd.NextRun(new Clock(), Day));
    }

    [Fact]
    public void Programs_are_saved_and_older_files_still_load()
    {
        var (pd, _, talk) = Data();
        pd.Schedule.Add(Timed(talk, "8:05", "8:25", DayFlags.Weekdays, onTime: false));
        var copy = pd.Snapshot();
        var p = Assert.Single(copy.Schedule.Programs);
        Assert.Equal((485, 505, DayFlags.Weekdays, false, (Guid?)talk.Id), (p.From, p.To, p.Days, p.OnTime, p.ClockId));

        var old = JsonSerializer.Deserialize<ProgramSchedule>("""{"Overrides":[{"Date":"2026-01-05T00:00:00","FromHour":9,"ToHour":11,"ClockId":null}]}""")!;
        Assert.Empty(old.Programs);
        Assert.True(Assert.Single(old.Overrides).WholeHours);
        Assert.False(old.Overrides[0].OnTime);
        var log = JsonSerializer.Deserialize<LogEntry>("""{"Seq":1,"PlannedStart":"2026-01-05T10:00:00","Hour":10,"DurationSeconds":60}""")!;
        Assert.Equal(600, log.BlockStart);
        Assert.Equal(new DateTime(2026, 1, 5, 10, 1, 0), log.PlannedEnd);
    }

    [Fact]
    public void A_copied_line_has_every_option_and_is_its_own()
    {
        var line = new ClockSlot
        {
            Type = SlotType.Matching, Kind = TrackKind.Jingle, WhenNoneFits = WhenNoneFits.NeverRelax,
            Match = new CategoryMatch { FolderMode = MatchMode.OneOf, Folders = { "D:\\Jingles" } }, BackupMatch = new CategoryMatch()
        };
        var copy = line.Duplicate();
        Assert.Equal(JsonSerializer.Serialize(line), JsonSerializer.Serialize(copy));
        copy.Match!.Folders.Add("D:\\More");
        Assert.Single(line.Match.Folders);
    }

    // ---------------------------------------------------------------- the day log

    private static List<LogEntry> Block(DayLog log, string start) => log.Entries.Where(e => e.BlockStart == At(start)).ToList();

    [Fact]
    public async Task Half_hour_programs_start_exactly_and_the_song_before_is_cut()
    {
        using var dir = new TempDir();
        var (lib, gold, _) = await Library(dir, 40, 420);          // 7-minute songs never end at a half hour
        var a = MakeClock("A", true, Song(gold.Id));
        var b = MakeClock("B", true, Song(gold.Id));
        var pd = Fx.Program(MakeClock("Hour", true, Song(gold.Id)), 8, 9);
        pd.Clocks.AddRange(new[] { a, b });
        pd.Schedule.Add(Timed(a, "8:00", "8:30"));
        pd.Schedule.Add(Timed(b, "8:30", "9:00"));

        var log = Scheduler(lib, pd).CreateDay(Day, 8);
        var first = Block(log, "8:00");
        var second = Block(log, "8:30");
        Assert.All(first, e => Assert.Equal("A", e.ClockName));
        Assert.All(second, e => Assert.Equal("B", e.ClockName));
        Assert.Equal(Day.AddHours(8), first[0].PlannedStart);
        Assert.Equal(Day.AddHours(8.5), second[0].PlannedStart);
        Assert.True(second[0].OnTime);
        Assert.False(second[1].OnTime);
        Assert.Equal(Day.AddHours(8.5), first[^1].CutAt);
        Assert.Equal(Day.AddHours(8.5), first[^1].PlannedEnd);
        // the hour after them is not a program: it starts when the last song ends
        var nine = Block(log, "9:00");
        Assert.False(nine[0].OnTime);
        Assert.Null(second[^1].CutAt);
        Assert.Equal(second[^1].PlannedEnd, nine[0].PlannedStart);
        Assert.Contains(log.Creation, c => c.StartsWith("08:00 to 08:30  A:") && c.Contains("exactly on time"));
        Assert.Contains(log.Creation, c => c.StartsWith("09:00  Hour:"));
    }

    [Fact]
    public async Task A_program_that_is_not_on_time_waits_for_the_song_to_end()
    {
        using var dir = new TempDir();
        var (lib, gold, _) = await Library(dir, 30, 420);
        var a = MakeClock("A", true, Song(gold.Id));
        var pd = Fx.Program(MakeClock("Hour", true, Song(gold.Id)), 8);
        pd.Clocks.Add(a);
        pd.Schedule.Add(Timed(a, "8:30", "9:00", onTime: false));
        var log = Scheduler(lib, pd).CreateDay(Day, 8);
        var before = Block(log, "8:00");
        Assert.Equal(before[^1].PlannedEnd, Block(log, "8:30")[0].PlannedStart);
        Assert.Equal(Day.AddMinutes(515), Block(log, "8:30")[0].PlannedStart);        // 5 × 7 minutes
        Assert.DoesNotContain(log.Entries, e => e.OnTime || e.CutAt != null);
    }

    [Fact]
    public async Task An_interrupted_hour_goes_on_with_its_next_line()
    {
        using var dir = new TempDir();
        var (lib, gold, _) = await Library(dir, 30, 120);
        var paths = Enumerable.Range(1, 6).Select(i => SilentWav(dir.File("lines"), $"L{i} - Line {i}.wav", 120)).ToArray();
        var hour = MakeClock("Hour", false, paths.Select(p => new ClockSlot { Type = SlotType.SpecificTrack, Path = p }).ToArray());
        var talk = MakeClock("Talk", true, Song(gold.Id));
        var pd = Fx.Program(hour, 8);
        pd.Clocks.Add(talk);
        pd.Schedule.Add(Timed(talk, "8:05", "8:25"));
        var log = Scheduler(lib, pd).CreateDay(Day, 8);
        Assert.Equal(paths[..3], Block(log, "8:00").Select(e => e.Path));
        Assert.Equal(paths[3..], Block(log, "8:25").Select(e => e.Path));
        Assert.Equal(Day.AddMinutes(485), Block(log, "8:05")[0].PlannedStart);
        Assert.Equal(Day.AddMinutes(485), Block(log, "8:00")[^1].CutAt);
        Assert.Equal(Day.AddMinutes(505), Block(log, "8:25")[0].PlannedStart);
    }

    [Fact]
    public async Task A_playlist_line_that_a_program_interrupts_goes_on_where_it_was()
    {
        using var dir = new TempDir();
        var (lib, gold, _) = await Library(dir, 30, 240);
        var paths = Enumerable.Range(1, 6).Select(i => SilentWav(dir.File("lines"), $"L{i} - Line {i}.wav", 240)).ToArray();
        File.WriteAllLines(dir.File("list.m3u"), paths);
        var hour = MakeClock("Hour", false, new ClockSlot { Type = SlotType.Playlist, Path = dir.File("list.m3u") });
        var talk = MakeClock("Talk", true, Song(gold.Id));
        var pd = Fx.Program(hour, 8);
        pd.Clocks.Add(talk);
        pd.Schedule.Add(Timed(talk, "8:12", "8:20"));
        var log = Scheduler(lib, pd).CreateDay(Day, 8);
        Assert.Equal(paths, log.Entries.Where(e => e.ClockName == "Hour").Select(e => e.Path));
        Assert.Equal(3, Block(log, "8:00").Count);
    }

    [Fact]
    public async Task A_program_ends_with_its_time_and_says_which_lines_had_none()
    {
        using var dir = new TempDir();
        var (lib, _, _) = await Library(dir, 3, 60);
        var paths = Enumerable.Range(1, 5).Select(i => SilentWav(dir.File("lines"), $"L{i} - Line {i}.wav", 120)).ToArray();
        var talk = MakeClock("Talk", false, paths.Select(p => new ClockSlot { Type = SlotType.SpecificTrack, Path = p }).ToArray());
        var pd = new ProgramData();
        pd.Clocks.Add(talk);
        pd.Schedule.Add(Timed(talk, "8:15", "8:19"));
        var log = Scheduler(lib, pd).CreateDay(Day, 8);
        Assert.Equal(paths[..2], log.Entries.Select(e => e.Path));
        Assert.Contains(log.Problems, p => p.StartsWith("08:15 to 08:19") && p.Contains("last 3 lines"));
        Assert.DoesNotContain(log.Problems, p => p.Contains("no clock"));
        Assert.Equal(new[] { "08:00 to 08:15  no clock", "08:19 to 24:00  no clock" }, log.Creation.Where(c => c.Contains("no clock")));
    }

    [Fact]
    public async Task Songs_that_end_with_the_program_are_preferred()
    {
        using var dir = new TempDir();
        var (lib, gold, _) = await Library(dir, 12, 300);
        // two songs of 4 minutes among many of 5: only they fit 8:15 to 8:19
        foreach (var n in new[] { 1, 2 }) SilentWav(dir.File("music-Talk"), $"Short{n} - Four {n}.wav", 240);
        foreach (var n in Enumerable.Range(1, 9)) SilentWav(dir.File("music-Talk"), $"Long{n} - Five {n}.wav", 300);
        var talks = lib.AddCategory("Talks", TrackKind.Song);
        await lib.ScanAsync(new[] { dir.File("music-Talk") }, new ImportOptions { Kind = TrackKind.Song, CategoryId = talks.Id });
        var talk = MakeClock("Talk", true, Song(talks.Id));
        var pd = Fx.Program(MakeClock("Hour", true, Song(gold.Id)), 8);
        pd.Clocks.Add(talk);
        pd.Settings.SelectionRandomness = 1;
        pd.Schedule.Add(Timed(talk, "8:15", "8:19"));
        var log = Scheduler(lib, pd).CreateDay(Day, 8);
        Assert.StartsWith("Four", Assert.Single(Block(log, "8:15")).Title);
        Assert.Equal(Day.AddMinutes(499), Block(log, "8:19")[0].PlannedStart);
        Assert.All(log.Entries, e => Assert.Null(e.CutAt));             // 3 × 5 minutes end at 8:15
    }

    [Fact]
    public async Task Re_creating_from_an_hour_starts_with_the_program_that_runs_then()
    {
        using var dir = new TempDir();
        var (lib, gold, _) = await Library(dir, 40, 300);
        var talk = MakeClock("Talk", true, Song(gold.Id));
        var pd = Fx.Program(MakeClock("Hour", true, Song(gold.Id)), 7, 8);
        pd.Clocks.Add(talk);
        var old = Scheduler(lib, pd).CreateDay(Day, 7);
        pd.Schedule.Add(Timed(talk, "7:47", "8:15"));
        var log = Scheduler(lib, pd).CreateDay(Day, 8, keepBefore: old);
        Assert.Equal(Day.AddMinutes(467), Block(log, "7:47")[0].PlannedStart);
        Assert.Equal(old.Entries.Where(e => e.PlannedStart < Day.AddMinutes(467)).Select(e => e.Path), Block(log, "7:00").Select(e => e.Path));
        Assert.Equal(Day.AddMinutes(467), Block(log, "7:00")[^1].CutAt);
        Assert.Equal(log.Entries.Count, log.Entries.Select(e => e.Seq).Distinct().Count());
        Assert.Contains(log.Creation, c => c.StartsWith("00:00 to 07:47  kept"));
    }

    [Fact]
    public async Task Time_left_before_a_program_is_filled_with_songs_not_planned_already()
    {
        using var dir = new TempDir();
        var (lib, gold, tracks) = await Library(dir, 10, 200);
        var pd = Fx.Program(MakeClock("Hour", true, Song(gold.Id), new ClockSlot { Type = SlotType.SpecificTrack, Path = tracks[0].Path }), 7);
        var planned = tracks.Take(6).Select((t, i) => new LogEntry { Path = t.Path, Artist = t.Artist, PlannedStart = Day.AddHours(6.5 + i * 0.4) }).ToList();
        var songs = Scheduler(lib, pd).FillTime(Day.AddMinutes(470), Day.AddHours(8), planned);
        Assert.Equal(3, songs.Count);                                   // 10 minutes
        Assert.Empty(songs.Select(s => s.Path).Intersect(planned.Select(p => p.Path)));
        Assert.Empty(Scheduler(lib, pd).FillTime(Day.AddMinutes(530), Day.AddHours(9), planned));      // no clock at 8:50
    }
}

/// <summary>Auto mode and programs that start exactly on time.</summary>
public class ProgramOnTimeRunnerTests
{
    private static readonly DateTime Eight = Fx.Mon.AddHours(8);

    /// <summary>Songs of 3 minutes from <paramref name="start"/>, then the program "Morning" at 8:00 with 3 songs.</summary>
    private static string[] Log(RunnerRig rig, DateTime start, int before)
    {
        var songs = rig.Songs(before + 3);
        var log = new DayLog { Date = Fx.Mon, CreatedAt = DateTime.Now };
        var t = start;
        for (int i = 0; i < songs.Length; i++)
        {
            if (i == before)
            {
                if (log.Entries.LastOrDefault() is { } last && last.PlannedEnd > Eight) last.CutAt = Eight;
                t = Eight;
            }
            log.Entries.Add(new LogEntry
            {
                Seq = i + 1, PlannedStart = t, Hour = i < before ? 7 : 8, OnTime = i == before, ClockName = i < before ? "Early" : "Morning",
                Path = songs[i], Title = $"Song {i + 1}", Artist = $"Artist{i + 1}", DurationSeconds = 180
            });
            t = t.AddSeconds(176);
        }
        rig.Logs.Save(log);
        return songs;
    }

    private static PlaylistItem Morning(RunnerRig rig, int before) => rig.Playlist.Items.Single(i => i.Title == $"Song {before + 1}");

    [Fact]
    public void The_program_waits_with_its_time_and_cuts_the_song_on_air()
    {
        using var rig = new RunnerRig();
        Log(rig, Eight.AddMinutes(-5), 2);                    // 7:55:00 and 7:57:56 (that one would end at 8:00:56)
        var now = Eight.AddMinutes(-5);
        rig.Runner.Enable(now);
        Assert.Equal(3, rig.Playlist.Items.Count);            // nothing after the program is queued before it plays
        var item = Morning(rig, 2);
        Assert.Equal(Eight, item.PlayAt);
        Assert.Contains("“Morning” starts at 08:00", rig.Runner.Status);

        rig.Playlist.Tick(Eight.AddSeconds(1));               // the playlist by itself leaves it alone
        Assert.False(item.IsCurrent);
        rig.Runner.Tick(Eight.AddSeconds(-1));
        Assert.False(item.IsCurrent);
        rig.Runner.Tick(Eight);
        Assert.True(item.IsCurrent);
        Assert.True(rig.Engine.IsPlaying);
        Assert.Null(item.PlayAt);
        Assert.DoesNotContain(rig.Playlist.Items, i => i.Title == "Song 2");      // it did not play in time: dropped
        Assert.Contains(rig.Playlist.Items, i => i.Title == "Song 4");            // and the program goes on
        Assert.Contains(rig.Messages, m => m.Contains("“Morning” starts now"));
    }

    [Fact]
    public void A_song_that_ends_just_before_its_time_is_not_cut()
    {
        using var rig = new RunnerRig();
        Log(rig, Eight.AddSeconds(-186), 1);                  // 180 s with 4 s crossfade: the next one starts 10 s before 8:00
        rig.Runner.Enable(Eight.AddSeconds(-186));
        var item = Morning(rig, 1);
        rig.Engine.Seek(TimeSpan.FromSeconds(160));           // 20 s are left, at 7:59:34
        rig.Runner.Tick(Eight.AddSeconds(-26));
        Assert.Null(item.PlayAt);                             // it follows straight on
        Assert.False(item.IsCurrent);
        Assert.Contains(rig.Playlist.Items, i => i.Title == "Song 4");
        Assert.Same(item, rig.Playlist.PeekNext());
    }

    [Fact]
    public async Task When_the_music_would_end_too_early_songs_of_the_clock_before_fill_the_time()
    {
        using var rig = new RunnerRig();
        var music = Path.Combine(rig.Dir.Path, "music");
        for (int i = 1; i <= 8; i++) Fx.SilentWav(music, $"Filler{i} - Fill {i}.wav", 200);
        var cat = rig.Lib.AddCategory("Gold", TrackKind.Song);
        await rig.Lib.ScanAsync(new[] { music }, new ImportOptions { Kind = TrackKind.Song, CategoryId = cat.Id });
        var clock = Fx.MakeClock("Early", true, Fx.Song(cat.Id));
        rig.Program.Data.Clocks.Add(clock);
        rig.Program.Data.Schedule.Set(0, 7, clock.Id);
        Log(rig, Eight.AddMinutes(-3), 1);                    // planned at 7:57, after a long song; auto mode is switched on at 7:51
        var log = rig.Logs.Load(Fx.Mon)!;
        log.Entries.Insert(0, new LogEntry { Seq = 0, PlannedStart = Eight.AddMinutes(-13), Hour = 7, Path = log.Entries[0].Path, DurationSeconds = 600 });
        rig.Logs.Save(log);

        rig.Runner.Enable(Eight.AddMinutes(-9));
        Assert.True(rig.Engine.IsPlaying);                    // no silence meanwhile
        await rig.Runner.Pending!;
        rig.Runner.Tick(Eight.AddMinutes(-9));
        var titles = rig.Playlist.Items.Select(i => i.Title).ToList();
        Assert.Equal(2, titles.Count(t => t.StartsWith("Fill")));                 // 6 minutes
        Assert.Equal("Song 2", titles[^1]);                   // the program stands after them
        Assert.Contains(rig.Messages, m => m.StartsWith("Added 2 songs"));
        Assert.Equal(Eight, Morning(rig, 1).PlayAt);
        Assert.All(rig.Playlist.Items.Where(i => i.Title.StartsWith("Fill")), i => Assert.Contains("clock “Early”", i.Source));
    }

    [Fact]
    public async Task Without_any_song_to_fill_the_time_the_program_starts_early_rather_than_silence()
    {
        using var rig = new RunnerRig();
        Log(rig, Eight, 0);                                   // no clock before 8:00, but the log of the day before runs until midnight
        var log = rig.Logs.Load(Fx.Mon)!;
        log.Entries.Insert(0, new LogEntry { Seq = 0, PlannedStart = Eight.AddMinutes(-3), Hour = 7, Path = log.Entries[0].Path + ".gone", DurationSeconds = 180 });
        rig.Logs.Save(log);
        rig.Runner.Enable(Eight.AddMinutes(-3));
        await rig.Runner.Pending!;
        rig.Runner.Tick(Eight.AddMinutes(-3).AddSeconds(1));
        Assert.True(rig.Engine.IsPlaying);
        Assert.Equal("Song 1", rig.Playlist.CurrentItem!.Title);
    }

    [Fact]
    public void After_a_planned_silence_it_starts_exactly_at_its_time()
    {
        using var rig = new RunnerRig();
        Log(rig, Eight, 0);                                   // nothing before 8:00
        rig.Runner.Enable(Eight.AddMinutes(-4));
        rig.Runner.Tick(Eight.AddSeconds(-1));
        Assert.False(rig.Engine.IsPlaying);
        rig.Runner.Tick(Eight);
        Assert.Equal("Song 1", rig.Playlist.CurrentItem!.Title);
        Assert.Equal(3, rig.Playlist.Items.Count);
    }

    [Fact]
    public void While_paused_it_waits_and_after_a_long_pause_it_is_skipped()
    {
        using var rig = new RunnerRig();
        Log(rig, Eight.AddMinutes(-5), 2);
        rig.Runner.Enable(Eight.AddMinutes(-5));
        var item = Morning(rig, 2);
        rig.Engine.Pause();
        rig.Runner.Tick(Eight.AddMinutes(1));
        Assert.False(item.IsCurrent);
        Assert.True(rig.Engine.IsPaused);
        Assert.Contains("when you press Play", rig.Runner.Status);
        rig.Runner.Tick(Eight.AddMinutes(6));                 // more than the 5 minutes of the gap action
        Assert.DoesNotContain(item, rig.Playlist.Items);
        Assert.Contains(rig.Messages, m => m.StartsWith("Skipped the start of “Morning”"));
    }

    [Fact]
    public void Songs_that_would_start_after_its_time_are_not_queued()
    {
        using var rig = new RunnerRig();
        rig.Program.Data.Settings.TopUpMinutes = 15;
        Log(rig, Eight.AddMinutes(-12), 4);
        rig.Runner.Enable(Eight.AddMinutes(-12));
        var item = Morning(rig, 4);
        // three songs end at 7:56:48, the fourth is cut at 8:00
        Assert.Equal(new[] { "Song 1", "Song 2", "Song 3", "Song 4", "Song 5" }, rig.Playlist.Items.Select(i => i.Title));

        // 4 minutes late: the fourth would start after 8:00
        using var late = new RunnerRig();
        late.Program.Data.Settings.TopUpMinutes = 15;
        Log(late, Eight.AddMinutes(-12), 4);
        late.Playlist.AddTracks(new[] { new TrackInfo { Path = late.Songs(1)[0], Title = "By hand", Duration = TimeSpan.FromSeconds(244) } });
        late.Runner.Enable(Eight.AddMinutes(-12));
        Assert.DoesNotContain(late.Playlist.Items, i => i.Title == "Song 4");
        Assert.Contains(late.Playlist.Items, i => i.Title == "Song 5");
        Assert.NotNull(item.PlayAt);
    }

    [Fact]
    public void Its_first_track_missing_or_taken_out_the_next_one_has_its_time()
    {
        using var rig = new RunnerRig();
        var songs = Log(rig, Eight.AddMinutes(-5), 2);
        File.Delete(songs[2]);
        rig.Runner.Enable(Eight.AddMinutes(-5));
        Assert.Equal(Eight, Morning(rig, 3).PlayAt);

        rig.Playlist.Remove(new[] { Morning(rig, 3) });
        rig.Runner.Tick(Eight.AddMinutes(-4));
        Assert.Equal(Eight, Morning(rig, 4).PlayAt);
    }

    [Fact]
    public void Auto_mode_off_no_program_waits_any_more()
    {
        using var rig = new RunnerRig();
        Log(rig, Eight.AddMinutes(-5), 2);
        rig.Runner.Enable(Eight.AddMinutes(-5));
        rig.Runner.Disable();
        Assert.All(rig.Playlist.Items, i => Assert.True(i.PlayAt == null && !i.AutoTimed));
    }
}
