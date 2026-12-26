using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer.Core.Tests;

/// <summary>The schedules on a calendar: which times fall on which day, the blocks of a day side by side, a day's short lines, the counts, the lengths.</summary>
public class ScheduleCalendarTests : IDisposable
{
    private static readonly DateTime Mon21 = new(2026, 12, 21);
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    private static ScheduledEvent Ev(string name, string times, ScheduleRepeat repeat = ScheduleRepeat.Daily, DayFlags days = DayFlags.All, DateTime? date = null) => new()
    {
        Name = name, Repeat = repeat, Days = days, Date = date, Songs = { new ScheduleSong { Path = "x.mp3" } },
        Times = times.Split(',').Select(t => t.Split('-')).Select(p => new ScheduleTime { At = TimeSpan.Parse(p[0]), Until = p.Length > 1 ? TimeSpan.Parse(p[1]) : null }).ToList()
    };

    private static Func<ScheduledEvent, ScheduleTime, (TimeSpan, bool)> Minutes(double m) => (_, t) => (t.Length ?? TimeSpan.FromMinutes(m), false);
    private static IReadOnlyList<CalendarTime> Week(double minutes, params ScheduledEvent[] events) => ScheduleCalendar.Items(events, Mon21, Mon21.AddDays(7), Minutes(minutes));

    [Fact]
    public void Weeks_begin_on_Monday_and_a_month_has_all_the_weeks_it_touches()
    {
        Assert.Equal(Mon21, ScheduleCalendar.MondayOf(new DateTime(2026, 12, 25, 20, 0, 0)));
        Assert.Equal(Mon21, ScheduleCalendar.MondayOf(new DateTime(2026, 12, 27)));
        Assert.Equal(Mon21, ScheduleCalendar.MondayOf(Mon21));
        var december = ScheduleCalendar.WeeksOf(new DateTime(2026, 12, 25));
        Assert.Equal(new[] { new DateTime(2026, 11, 30), new DateTime(2026, 12, 7), new DateTime(2026, 12, 14), Mon21, new DateTime(2026, 12, 28) }, december);
        Assert.Equal(4, ScheduleCalendar.WeeksOf(new DateTime(2027, 2, 1)).Count);            // (1 February 2027 is a Monday)
        Assert.Equal(6, ScheduleCalendar.WeeksOf(new DateTime(2027, 5, 1)).Count);
    }

    [Theory]
    [InlineData("2026-12-21", "21 – 27 December 2026")]
    [InlineData("2026-11-30", "30 November – 6 December 2026")]
    [InlineData("2026-12-28", "28 December 2026 – 3 January 2027")]
    public void The_title_says_the_week(string monday, string title) => Assert.Equal(title, ScheduleCalendar.WeekTitle(DateTime.Parse(monday)));

    [Fact]
    public void Each_schedule_is_on_its_own_days()
    {
        var off = Ev("Off", "10:00");
        off.Enabled = false;
        var items = Week(30, Ev("Daily", "07:00"), Ev("Working days", "11:00", ScheduleRepeat.Days, DayFlags.Weekdays), Ev("Christmas", "09:00", ScheduleRepeat.Date, date: new DateTime(2026, 12, 25)), off);
        Assert.Equal(7 + 5 + 1, items.Count);
        Assert.Equal(new DateTime(2026, 12, 25, 9, 0, 0), items.Single(i => i.Name == "Christmas").At);
        Assert.False(items.Single(i => i.Name == "Christmas").Repeats);
        Assert.DoesNotContain(items, i => i.Name == "Off");
        Assert.Equal(new[] { "Daily", "Christmas", "Working days" }, items.Where(i => i.At.Day == 25).Select(i => i.Name));
    }

    [Fact]
    public void A_new_schedule_from_the_calendar_has_its_day()
    {
        var friday = new DateTime(2026, 12, 25);
        var ahead = new SchedulePreset(friday, TimeSpan.FromHours(7.5)).New(friday);
        Assert.Equal((ScheduleRepeat.Date, friday, DayFlags.Friday), (ahead.Repeat, ahead.Date!.Value, ahead.Days));
        var over = new SchedulePreset(new DateTime(2026, 12, 20), null).New(friday);              // (a Sunday that is over)
        Assert.Equal((ScheduleRepeat.Days, DayFlags.Sunday, true), (over.Repeat, over.Days, over.Enabled));
        Assert.Null(over.Date);
    }

    [Fact]
    public void Many_times_of_coming_days_can_be_skipped()
    {
        using var sched = new SchedulerService(new InlineSyncContext(), _dir.File("schedule.json"), _dir.File("log"), new ScheduleCopies(_dir.File("copies"), _dir.File("copies.json"))) { Now = () => Mon21.AddHours(9) };
        var ev = Ev("Time", string.Join(",", Enumerable.Range(0, 48).Select(h => $"{h / 2:00}:{h % 2 * 30:00}")));
        sched.Events.Add(ev);
        Assert.Equal("“Time” skipped on Thu 24 December", sched.Skip(ev, ScheduledEvent.Key(Mon21.AddDays(3), TimeSpan.FromHours(7)), wholeDay: true));
        Assert.Equal("“Time” skipped on Fri 25 December", sched.Skip(ev, ScheduledEvent.Key(Mon21.AddDays(4), TimeSpan.FromHours(7)), wholeDay: true));
        Assert.Equal("“Time” at 10:00 skipped", sched.Skip(ev, ScheduledEvent.Key(Mon21, TimeSpan.FromHours(10))));
        Assert.Equal(97, ScheduleCalendar.Count(Week(1, ev), Mon21, Mon21.AddDays(7)).Skipped);
    }

    [Fact]
    public void A_time_over_midnight_goes_on_the_next_day()
    {
        var items = Week(5, Ev("Night", "23:00-01:30"));
        Assert.Equal(8, items.Count);                                       // (Sunday the 20th's goes on into Monday)
        var monday = ScheduleCalendar.Blocks(items, Mon21, 20);
        Assert.Equal(2, monday.Count);
        Assert.Equal((0d, 90d, true), (monday[0].From, monday[0].To, monday[0].Continues));
        Assert.Equal((1380d, 1440d, false), (monday[1].From, monday[1].To, monday[1].Continues));
        Assert.All(monday, b => Assert.Equal(1, b.Columns));
        Assert.Equal(7, ScheduleCalendar.Count(items, Mon21, Mon21.AddDays(7)).Times);        // (counted once, on the day it begins)
    }

    [Fact]
    public void Blocks_that_meet_stand_side_by_side_and_the_others_have_the_whole_day()
    {
        var blocks = ScheduleCalendar.Blocks(Week(60, Ev("A", "07:00"), Ev("B", "07:30"), Ev("C", "08:10"), Ev("D", "12:00")), Mon21, 20);
        (int, int, int) Place(string n) { var b = blocks.Single(x => x.Item.Name == n); return (b.Column, b.Columns, b.Span); }
        Assert.Equal((0, 2, 1), Place("A"));
        Assert.Equal((1, 2, 1), Place("B"));
        Assert.Equal((0, 2, 1), Place("C"));                                // (A is over: its column is free again)
        Assert.Equal((0, 1, 1), Place("D"));
    }

    [Fact]
    public void A_block_is_as_wide_as_there_is_room_beside_it()
    {
        var blocks = ScheduleCalendar.Blocks(Week(60, Ev("A", "07:00-10:00"), Ev("B", "07:10-07:50"), Ev("C", "07:20-07:40"), Ev("D", "09:00-09:30")), Mon21, 5);
        Assert.Equal(new[] { ("A", 0, 1), ("B", 1, 1), ("C", 2, 1), ("D", 1, 2) }, blocks.Select(b => (b.Item.Name, b.Column, b.Span)));
        Assert.All(blocks, b => Assert.Equal(3, b.Columns));
    }

    [Fact]
    public void A_short_block_is_high_enough_to_read_also_at_the_end_of_the_day()
    {
        var blocks = ScheduleCalendar.Blocks(Week(0.2, Ev("A", "07:00"), Ev("B", "07:10"), Ev("Last", "23:59")), Mon21, 25);
        Assert.Equal((420d, 445d), (blocks[0].From, blocks[0].To));
        Assert.Equal(2, blocks[0].Columns);                                 // (drawn 25 minutes high, they would lie on each other)
        Assert.Equal((1415d, 1440d), (blocks[^1].From, blocks[^1].To));
    }

    [Fact]
    public void A_days_box_has_a_line_for_each_time_and_one_line_for_many()
    {
        var time = Ev("Time", string.Join(",", Enumerable.Range(6, 16).Select(h => $"{h:00}:00")));
        var lines = ScheduleCalendar.Lines(Week(1, time, Ev("News", "07:30,13:00")), Mon21);
        Assert.Equal(new[] { "06:00 ×16 Time", "07:30 News", "13:00 News" }, lines.Select(l => $"{l.When} {l.Name}"));
        Assert.Equal(16, lines[0].Items.Count);
        Assert.False(lines[0].IsOver(Mon21.AddHours(12)));
        Assert.True(lines[0].IsOver(Mon21.AddHours(22)));
    }

    [Fact]
    public void The_count_says_how_many_times_and_days_without_the_skipped_ones()
    {
        var news = Ev("News", "07:00,13:00");
        news.Skips.Add(ScheduledEvent.Key(Mon21, TimeSpan.FromHours(7)));
        var items = Week(5, news, Ev("Christmas", "09:00", ScheduleRepeat.Date, date: new DateTime(2026, 12, 25)));
        var n = ScheduleCalendar.Count(items, Mon21, Mon21.AddDays(7));
        Assert.Equal(new CalendarCount(2, 14, 7, 1), n);
        Assert.Equal("2 schedules · 14 times on 7 days · 1 skipped", ScheduleCalendar.CountWords(n, null, "week"));
        Assert.Equal("“News”: 1 time on 1 day", ScheduleCalendar.CountWords(new CalendarCount(1, 1, 1, 0), "News", "month"));
        Assert.Equal("“News” does not play in this month", ScheduleCalendar.CountWords(new CalendarCount(0, 0, 0, 0), "News", "month"));
        Assert.Equal("No schedule plays in this week · 2 skipped", ScheduleCalendar.CountWords(new CalendarCount(0, 0, 0, 2), null, "week"));
    }

    [Fact]
    public void The_words_of_a_time()
    {
        CalendarTime Item(string times, double seconds, bool about = false)
        {
            var ev = Ev("A", times);
            return new CalendarTime(ev, ev.Times[0], Mon21 + ev.Times[0].At, "", false, TimeSpan.FromSeconds(seconds), about);
        }
        Assert.Equal(("07:00 – 08:01", "1:01:59"), (Item("07:00", 3719).TimesText, Item("07:00", 3719).LengthText));
        Assert.Equal(("07:00 – about 07:12", "about 12:00"), (Item("07:00", 720, true).TimesText, Item("07:00", 720, true).LengthText));
        Assert.Equal(("07:00", "0:12"), (Item("07:00", 12).TimesText, Item("07:00", 12).LengthText));
        Assert.Equal(("07:00", ""), (Item("07:00", 0).TimesText, Item("07:00", 0).LengthText));
        Assert.Equal("19:00 – 19:30", Item("19:00-19:30", 1800).TimesText);
        Assert.Equal("23:30 – 00:30", Item("23:30", 3600).TimesText);
    }

    [Fact]
    public void White_letters_are_easy_to_read_on_every_colour()
    {
        foreach (var c in ScheduleCalendar.Colours)
        {
            double Part(int i) { double v = Convert.ToInt32(c.Substring(i, 2), 16) / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
            double light = 0.2126 * Part(1) + 0.7152 * Part(3) + 0.0722 * Part(5);
            Assert.True(1.05 / (light + 0.05) >= 4.5, $"{c}: {1.05 / (light + 0.05):0.00}");
        }
        Assert.Equal(ScheduleCalendar.Colours[1], ScheduleCalendar.ColourOf(ScheduleCalendar.Colours.Length + 1));
    }

    // ---------------------------------------------------------------- how long

    private string Songs(string folder, int n)
    {
        var dir = Path.Combine(_dir.Path, folder);
        Directory.CreateDirectory(dir);
        for (int i = 1; i <= n; i++) File.WriteAllBytes(Path.Combine(dir, $"{folder} {i}.mp3"), new byte[16]);
        return dir;
    }

    private static (TimeSpan, bool) Of(ScheduleLengths l, params ScheduleSong[] songs) => Of(l, ScheduleMix.All, songs);
    private static (TimeSpan, bool) Of(ScheduleLengths l, ScheduleMix mix, params ScheduleSong[] songs)
    {
        var ev = new ScheduledEvent { Mix = mix, Songs = songs.ToList(), Times = { new ScheduleTime { At = TimeSpan.FromHours(7) } } };
        l.Read(ev.Songs);
        return l.Of(ev, ev.Times[0]);
    }

    [Fact]
    public void A_whole_folder_and_a_playlist_are_added_up()
    {
        var folder = Songs("Programme", 5);
        var list = _dir.File("sankalpam.m3u8");
        File.WriteAllLines(list, Enumerable.Range(1, 3).Select(i => Path.Combine(folder, $"Programme {i}.mp3")));
        var l = new ScheduleLengths(_ => 100);
        Assert.Equal((TimeSpan.FromSeconds(500), false), Of(l, new ScheduleSong { Path = folder }));
        Assert.Equal((TimeSpan.FromSeconds(300), false), Of(l, new ScheduleSong { Path = list }));
        Assert.Equal((TimeSpan.FromSeconds(800), false), Of(l, new ScheduleSong { Path = folder }, new ScheduleSong { Path = list }));
        Assert.Equal((TimeSpan.FromSeconds(500), true), Of(l, ScheduleMix.Turn, new ScheduleSong { Path = folder }, new ScheduleSong { Path = list }));     // (one of them: the longest)
    }

    [Fact]
    public void Some_songs_of_a_folder_and_files_that_are_not_there_are_a_guess()
    {
        var folder = Songs("Hindi", 6);
        var l = new ScheduleLengths(_ => 200);
        Assert.Equal((TimeSpan.FromMinutes(15), true), Of(l, new ScheduleSong { Path = folder, Turn = new FolderTurn { Limit = "time", Minutes = 15 } }));
        Assert.Equal((TimeSpan.FromSeconds(600), true), Of(l, new ScheduleSong { Path = folder, Turn = new FolderTurn { PerRun = 3, Rot = new ScheduleRot { Next = { "Hindi 1.mp3", "Hindi 2.mp3", "Hindi 3.mp3" } } } }));
        Assert.Equal((TimeSpan.FromSeconds(480), true), Of(l, new ScheduleSong { Path = folder, Turn = new FolderTurn { PerRun = 2 } }));
        Assert.Equal((TimeSpan.FromSeconds(240), true), Of(l, new ScheduleSong { Path = _dir.File("gone.mp3") }));
    }

    [Fact]
    public void Lengths_are_unknown_until_read_and_a_file_is_measured_once()
    {
        var folder = Songs("Once", 4);
        int measured = 0;
        var l = new ScheduleLengths(_ => { measured++; return 60; });
        var ev = new ScheduledEvent { Songs = { new ScheduleSong { Path = folder } }, Times = { new ScheduleTime { At = TimeSpan.FromHours(7) }, new ScheduleTime { At = TimeSpan.FromHours(9), Until = TimeSpan.FromHours(10) } } };
        Assert.Equal((TimeSpan.Zero, false), l.Of(ev, ev.Times[0]));
        Assert.Equal((TimeSpan.FromHours(1), false), l.Of(ev, ev.Times[1]));                 // (an "until" needs no reading)
        Assert.True(l.Read(ev.Songs));
        Assert.False(l.Read(ev.Songs));
        Assert.Equal(4, measured);
        File.WriteAllBytes(Path.Combine(folder, "Once 5.mp3"), new byte[16]);
        Assert.True(l.Read(ev.Songs));
        Assert.Equal((TimeSpan.FromMinutes(5), false), l.Of(ev, ev.Times[0]));
        Assert.Equal(5, measured);
    }
}
