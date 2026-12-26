using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using Xunit;

namespace RadioPlayer.Core.Tests;

/// <summary>Ads: their times, the breaks they make, what is written down of every planned time, plays made up later, and the reports.</summary>
public class AdsTests
{
    private const DayFlags Weekdays = DayFlags.Monday | DayFlags.Tuesday | DayFlags.Wednesday | DayFlags.Thursday | DayFlags.Friday;
    private static readonly DateTime Day = new(2026, 5, 6);          // a Wednesday

    private sealed class Rig : IDisposable
    {
        public readonly TempDir Dir = new();
        public AdService Ads;
        public DateTime Time;
        public readonly List<AdBreak> Breaks = new();
        public readonly List<string> Said = new();
        /// <summary>What the player does with a break: null = nothing yet.</summary>
        public Action<AdBreak>? Player;

        public Rig(DateTime start) { Time = start; Ads = Open(); }

        private AdService Open()
        {
            var s = new AdService(new SynchronizationContext(), Dir.File("ads.json"), Dir.File("Ads log")) { Now = () => Time };
            s.Due += b => { Breaks.Add(b); Player?.Invoke(b); };
            s.Message += Said.Add;
            s.Tick(Time);
            return s;
        }

        /// <summary>Each ad is heard to its end, one after the other.</summary>
        public void PlayWhole(AdBreak b)
        {
            var at = Time;
            foreach (var s in b.Slots) { Ads.Reported(s, at, s.Ad.Seconds, s.Ad.Seconds, true, ""); at = at.AddSeconds(s.Ad.Seconds); }
        }

        public void To(DateTime until, int step = 1) { for (; Time < until; Time = Time.AddSeconds(step)) Ads.Tick(Time); Time = until; Ads.Tick(Time); }

        public void ClosedUntil(DateTime until, bool crash = false)
        {
            if (!crash) Ads.Dispose();
            Time = until;
            Ads = Open();
        }

        public void Dispose() => Dir.Dispose();
    }

    private static Ad Spot(string title, params int[] times) => new()
    {
        Title = title, Advertiser = "Central Govt", Agency = "CBC", Start = Day, End = Day.AddDays(12),
        Files = { new AdFile { Path = $"C:/ads/{title}.mp3", Seconds = 35 } }, Times = { new AdTimes { At = times.ToList() } }
    };

    private static int At(int h, int m = 0) => h * 60 + m;

    // ================================================================ times

    [Fact]
    public void Times_are_spread_over_the_hours_on_half_hours_where_that_is_enough()
    {
        string Words(int n, int from, int to) => string.Join(" ", AdTimesOfDay.Spread(n, from, to).Select(DayTime.Text));
        Assert.Equal("07:00 08:00 08:30 09:30 10:30 11:30 12:00 13:00", Words(8, At(7), At(13)));
        Assert.Equal("07:00 08:00 09:00 10:00 11:00 12:00 13:00", Words(7, At(7), At(13)));
        Assert.Equal("09:00 13:00 17:00", Words(3, At(9), At(17)));
        Assert.Equal("06:00", Words(1, At(6), At(23)));
        Assert.Equal("10:00 10:05 10:10", Words(50, At(10), At(10, 10)));
        for (int n = 1; n <= 60; n++)
        {
            var t = AdTimesOfDay.Spread(n, At(6), At(23));
            Assert.Equal(n, t.Count);
            Assert.True(t.Zip(t.Skip(1)).All(p => p.Second > p.First));
        }
    }

    [Fact]
    public void Typed_times_are_read_in_the_ways_people_write_them()
    {
        var (times, bad) = AdTimesOfDay.Parse("7:30, 8 14.15;2 pm 12am 12:30 PM, 7:30");
        Assert.Equal(new[] { 0, At(7, 30), At(8), At(12, 30), At(14), At(14, 15) }, times);
        Assert.Empty(bad);
        (times, bad) = AdTimesOfDay.Parse("25:00 9:75 x 13pm 23:59");
        Assert.Equal(new[] { At(23, 59) }, times);
        Assert.Equal(new[] { "25:00", "9:75", "x", "13pm" }, bad);
        Assert.Empty(AdTimesOfDay.Parse("").Times);
    }

    [Fact]
    public void Other_times_on_other_days_and_the_total_of_all_plays()
    {
        var ad = Spot("A", At(8), At(9));
        ad.Times[0].Days = Weekdays;
        ad.Times.Add(new AdTimes { Days = DayFlags.Saturday | DayFlags.Sunday, At = { At(18), At(10), At(11) } });
        Assert.Equal(new[] { At(8), At(9) }, ad.TimesOn(Day));
        Assert.Equal(new[] { At(10), At(11), At(18) }, ad.TimesOn(Day.AddDays(3)));
        Assert.Empty(ad.TimesOn(Day.AddDays(-1)));
        Assert.Empty(ad.TimesOn(Day.AddDays(13)));
        for (int from = -3; from < 15; from++)
            Assert.Equal(Enumerable.Range(0, 40).Sum(i => ad.TimesOn(Day.AddDays(from + i)).Count), AdTimesOfDay.CountDays(ad, Day.AddDays(from)));
        Assert.Equal("Mon–Fri 2 times · Sat, Sun 3 times — 30 plays on 13 days", AdTimesOfDay.TotalWords(ad));
        var plain = Spot("B", Enumerable.Range(7, 8).Select(h => At(h)).ToArray());
        plain.End = plain.Start.AddDays(55);
        Assert.Equal("8 times a day × 56 days = 448 plays", AdTimesOfDay.TotalWords(plain));
        plain.End = null;
        Assert.Equal("8 times a day, until you stop it", AdTimesOfDay.TotalWords(plain));
        Assert.Null(AdTimesOfDay.CountDays(plain, Day));
        Assert.Equal("No times yet", AdTimesOfDay.TotalWords(Spot("C")));
    }

    // ================================================================ breaks

    [Fact]
    public void Ads_with_the_same_time_make_one_break_and_it_comes_once()
    {
        using var r = new Rig(Day.AddHours(7));
        r.Ads.Save(Spot("A", At(8), At(9)));
        r.Ads.Save(Spot("B", At(8)));
        var paused = Spot("C", At(8)); paused.Status = AdStatus.Paused;
        r.Ads.Save(paused);
        r.Ads.Options.OpenSound = "open.wav"; r.Ads.Options.OpenSeconds = 4;
        var next = r.Ads.NextBreak(r.Time)!;
        Assert.Equal((Day.AddHours(8), 2, 74.0), (next.At, next.Count, next.Seconds));
        r.Player = r.PlayWhole;
        r.To(Day.AddHours(10));
        Assert.Equal(new[] { "A B", "A" }, r.Breaks.Select(b => string.Join(" ", b.Slots.Select(s => s.Ad.Title).Order())));
        Assert.Equal(3, r.Ads.Log.All.Count);
        Assert.Equal(Day.AddDays(1).AddHours(8), r.Ads.NextBreak(r.Time)!.At);
    }

    [Fact]
    public void First_and_last_keep_their_place_the_others_take_turns_and_the_same_business_stays_apart()
    {
        Ad Named(string t, string business = "", AdPlace place = AdPlace.Any) { var a = Spot(t, At(8)); a.Business = business; a.Place = place; return a; }
        var slots = new[] { Named("Last", place: AdPlace.Last), Named("a", "Banks"), Named("b", "Banks"), Named("c", "Shops"), Named("d", "Banks"), Named("e", "Food"), Named("First", place: AdPlace.First) }
            .Select(a => new AdSlot { Ad = a, Planned = Day.AddHours(8) }).ToList();
        var fronts = new HashSet<string>();
        for (int i = 0; i < 40; i++)
        {
            var o = AdService.Order(slots, Day.AddDays(i).AddHours(8 + i % 3));
            Assert.Equal(7, o.Distinct().Count());
            Assert.Equal(("First", "Last"), (o[0].Ad.Title, o[^1].Ad.Title));
            Assert.DoesNotContain(o.Zip(o.Skip(1)), p => p.First.Ad.Business.Length > 0 && p.First.Ad.Business == p.Second.Ad.Business);
        }
        var plain = new[] { "a", "b", "c" }.Select(t => new AdSlot { Ad = Named(t), Planned = Day }).ToList();
        for (int i = 0; i < 6; i++) fronts.Add(AdService.Order(plain, Day.AddDays(i))[0].Ad.Title);
        Assert.Equal(3, fronts.Count);
    }

    [Fact]
    public async Task Two_files_play_in_turn()
    {
        using var r = new Rig(Day.AddHours(7));
        var one = TestAudio.Tone(r.Dir, "one.wav", 400, 1);
        var two = TestAudio.Tone(r.Dir, "two.wav", 500, 1);
        var ad = Spot("A", At(8));
        ad.Files = new() { new() { Path = one, Seconds = 1 }, new() { Path = r.Dir.File("gone.wav"), Seconds = 1 }, new() { Path = two, Seconds = 1 } };
        r.Ads.Save(ad);
        async Task<string> Next() => Path.GetFileName(await r.Ads.PickSoundAsync(new AdSlot { Ad = ad }) ?? "none");
        Assert.Equal("one.wav two.wav one.wav two.wav", $"{await Next()} {await Next()} {await Next()} {await Next()}");
        r.Ads.Save(ad.Copy());                                      // (changing the ad does not begin the turns again)
        r.ClosedUntil(Day.AddHours(7.5));
        ad = r.Ads.Find(ad.Id)!;
        Assert.Equal("one.wav", await Next());
        ad.Files = new() { new() { Path = r.Dir.File("gone.wav") } };
        r.Ads.Save(ad);
        Assert.Equal("none", await Next());
    }

    [Fact]
    public void A_skipped_time_is_written_down_and_not_made_up()
    {
        using var r = new Rig(Day.AddHours(7));
        r.Ads.Save(Spot("A", At(8), At(10), At(12)));
        r.Player = r.PlayWhole;
        var slot = r.Ads.NextBreak(r.Time)!.Slots[0];
        r.Ads.Skip(slot);
        Assert.True(r.Ads.Breaks(r.Time, Day.AddHours(9))[0].Skipped);
        Assert.Equal(Day.AddHours(10), r.Ads.NextBreak(r.Time)!.At);
        r.Ads.Skip(slot, false);
        Assert.Equal(Day.AddHours(8), r.Ads.NextBreak(r.Time)!.At);
        r.Ads.Skip(slot);
        r.To(Day.AddHours(13), 5);
        Assert.Equal(new[] { Day.AddHours(10), Day.AddHours(12) }, r.Breaks.Select(b => b.At));
        var e = Assert.Single(r.Ads.Log.All, x => x.Result == AdResult.Missed);
        Assert.Equal((Day.AddHours(8), AdService.SkippedWords), (e.Planned, e.Why));
    }

    // ================================================================ what is missed is made up

    [Fact]
    public void A_time_missed_while_the_player_was_closed_is_made_up_in_another_break_of_the_day()
    {
        using var r = new Rig(Day.AddHours(7));
        r.Ads.Save(Spot("A", At(8), At(9), At(12)));
        r.Ads.Save(Spot("B", At(10, 30), At(11, 40)));
        r.Player = r.PlayWhole;
        r.To(Day.AddHours(8.5), 5);
        r.ClosedUntil(Day.AddHours(9).AddMinutes(20));
        var m = Assert.Single(r.Ads.Data.MakeUps);
        Assert.Equal((Day.AddHours(9), Day.AddHours(10.5)), (m.Planned, m.At));                 // (with B, well apart from its own 12:00)
        r.To(Day.AddHours(13), 5);
        var a = r.Ads.Ads[0];
        var day = Assert.Single(AdReport.Make(r.Ads.Log, r.Ads.Ads, new AdReportAsk { Ad = a.Id, From = Day, To = Day }, 10)[0].Days);
        Assert.Equal((3, 3, 1, 0), (day.Planned, day.Played, day.MadeUp, day.Missed));
        Assert.Equal(new[] { "08:00", "10:30", "12:00" }, day.Plays.Select(p => p.When.ToString("HH:mm")));
        Assert.Equal("A B", string.Join(" ", r.Breaks.Single(b => b.At == Day.AddHours(10.5)).Slots.Select(s => s.Ad.Title).Order()));
        Assert.Equal("the player was closed", r.Ads.Log.All.Single(e => e.Result == AdResult.Missed).Why);
        // the next day all is as planned
        Assert.Equal(new[] { 8, 9, 12 }, r.Ads.Breaks(Day.AddDays(1), Day.AddDays(2)).Where(b => b.Slots.Any(s => s.Ad.Id == a.Id)).Select(b => b.At.Hour));
    }

    [Fact]
    public void With_no_break_to_join_it_gets_a_time_of_its_own_between_two_others()
    {
        using var r = new Rig(Day.AddHours(7));
        r.Ads.Save(Spot("A", At(8), At(9), At(10)));
        r.Player = b => { foreach (var s in b.Slots) if (b.At.Hour == 8 && b.At.Minute == 0) r.Ads.Reported(s, r.Time, 10, 35, false, "the next song was started"); else r.PlayWhole(b); };
        r.To(Day.AddHours(8.01));
        var m = Assert.Single(r.Ads.Data.MakeUps);
        Assert.Equal(Day.AddHours(8.5), m.At);
        Assert.Contains(r.Said, s => s.Contains("was cut short: the next song was started. It plays again at 08:30."));
        r.To(Day.AddHours(11), 5);
        var part = AdReport.Make(r.Ads.Log, r.Ads.Ads, new AdReportAsk { From = Day, To = Day }, 10)[0];
        Assert.Equal((3, 3, 0, 0), (part.Planned, part.Played, part.Cut, part.Missed));
    }

    [Fact]
    public void Nothing_is_made_up_after_the_hours_of_the_ad_or_when_that_is_turned_off()
    {
        using var r = new Rig(Day.AddHours(7));
        r.Ads.Save(Spot("A", At(8), At(9)));
        r.ClosedUntil(Day.AddHours(10).AddMinutes(1));
        Assert.Empty(r.Ads.Data.MakeUps);
        Assert.Equal(2, r.Ads.Log.All.Count(e => e.Result == AdResult.Missed));
        r.ClosedUntil(Day.AddDays(1).AddHours(8.2));
        Assert.Single(r.Ads.Data.MakeUps);
        r.Ads.Options.MakeUp = false;
        r.ClosedUntil(Day.AddDays(2).AddHours(8.2));
        Assert.Empty(r.Ads.Data.MakeUps);
        // days closed: every planned time has its line, once
        r.ClosedUntil(Day.AddDays(20));
        r.ClosedUntil(Day.AddDays(21));
        Assert.Equal(26, r.Ads.Log.All.Select(e => e.Planned).Distinct().Count());
        Assert.Equal(27, r.Ads.Log.All.Count);                     // (and the one made up on the second day, which was missed too)
    }

    [Fact]
    public void A_file_that_is_not_there_is_not_tried_for_ever()
    {
        using var r = new Rig(Day.AddHours(5));
        r.Ads.Save(Spot("A", At(6), At(22)));
        r.Player = b => { foreach (var s in b.Slots) r.Ads.Reported(s, null, 0, 0, false, "its sound file was not found"); };
        r.To(Day.AddHours(21), 10);
        Assert.Equal(4, r.Breaks.Count);
        Assert.All(r.Ads.Log.All, e => Assert.Equal(Day.AddHours(6), e.Planned));
    }

    [Fact]
    public void What_waited_when_the_player_crashed_is_missed_and_made_up()
    {
        using var r = new Rig(Day.AddHours(7));
        r.Ads.Save(Spot("A", At(8), At(10)));
        r.To(Day.AddHours(8).AddMinutes(1));                       // (handed over, nothing heard yet)
        Assert.Empty(r.Ads.Log.All);
        r.ClosedUntil(Day.AddHours(8).AddMinutes(20), crash: true);
        var e = Assert.Single(r.Ads.Log.All);
        Assert.Equal((Day.AddHours(8), AdResult.Missed), (e.Planned, e.Result));
        Assert.Single(r.Ads.Data.MakeUps);
        r.ClosedUntil(Day.AddHours(8).AddMinutes(25));
        Assert.Single(r.Ads.Log.All);
    }

    // ================================================================ never twice within minutes

    [Fact]
    public void A_late_break_does_not_play_the_same_ad_again_a_minute_later()
    {
        using var r = new Rig(Day.AddHours(7));
        r.Ads.Save(Spot("A", At(8), At(8, 30), At(10)));
        AdBreak? waits = null;
        r.Player = b => { if (b.At.TimeOfDay == TimeSpan.FromHours(8)) waits = b; else r.PlayWhole(b); };
        r.To(Day.AddHours(8).AddMinutes(29));
        r.PlayWhole(waits!);                                       // (a long programme: 08:00 plays at 08:29)
        r.To(Day.AddHours(11), 5);
        var part = AdReport.Make(r.Ads.Log, r.Ads.Ads, new AdReportAsk { From = Day, To = Day }, 10)[0];
        Assert.Equal((3, 3), (part.Planned, part.Played));
        Assert.Empty(part.Days[0].TooSoon);
        Assert.Contains(r.Ads.Log.All, e => e.Why == "put off: it had just played at 08:29");
        Assert.Equal("08:29 09:00 10:00", string.Join(" ", part.Days[0].Plays.Select(p => p.When.ToString("HH:mm"))));
    }

    [Fact]
    public void Times_chosen_close_together_stay_as_they_were_chosen()
    {
        using var r = new Rig(Day.AddHours(7));
        r.Ads.Save(Spot("A", At(8), At(8, 5), At(8, 10)));
        r.Player = r.PlayWhole;
        r.To(Day.AddHours(9), 5);
        Assert.Equal(3, r.Breaks.Count);
    }

    [Fact]
    public void Ads_can_be_turned_off_and_an_ad_ends_after_its_most_plays()
    {
        using var r = new Rig(Day.AddHours(7));
        var ad = Spot("A", At(8), At(9), At(10), At(11));
        ad.MostPlays = 6;
        r.Ads.Save(ad);
        r.Player = r.PlayWhole;
        Assert.Equal(6, r.Ads.Breaks(Day, Day.AddDays(12)).Count);
        r.To(Day.AddHours(12), 5);
        Assert.Equal(2, r.Ads.Breaks(Day, Day.AddDays(12)).Count);
        Assert.Equal((AdState.On, 4, 4, 4, (int?)6), Of(r.Ads.Standing(ad, r.Time)));
        r.Ads.Options.On = false;
        r.To(Day.AddDays(1).AddHours(8.2), 5);
        Assert.Equal(4, r.Breaks.Count);
        Assert.Equal("the ads were turned off", r.Ads.Log.All[^1].Why);
        r.Ads.Options.On = true;
        r.Ads.OptionsChanged();
        Assert.Equal(Day.AddDays(1).AddHours(8.25), Assert.Single(r.Ads.Data.MakeUps).At);
        r.To(Day.AddDays(2), 5);
        Assert.Equal(6, r.Breaks.Count);
        Assert.Equal(AdState.Ended, r.Ads.Standing(ad, r.Time).State);
        r.To(Day.AddDays(3), 5);
        Assert.Equal(6, r.Breaks.Count);
    }

    private static (AdState, int, int, int, int?) Of(AdStanding s) => (s.State, s.PlayedToday, s.PlannedToday, s.PlayedAll, s.PlannedAll);

    [Fact]
    public void How_an_ad_stands_is_said_in_a_few_words()
    {
        using var r = new Rig(Day.AddHours(7));
        var ad = Spot("A", Enumerable.Range(7, 8).Select(h => At(h, 30)).ToArray());
        r.Ads.Save(ad);
        r.Player = r.PlayWhole;
        r.To(Day.AddHours(12), 5);
        Assert.Equal((AdState.On, 5, 8, 5, (int?)104), Of(r.Ads.Standing(ad, r.Time)));
        Assert.Equal("Waiting", r.Ads.Standing(ad, Day.AddDays(-1)).Words);
        Assert.Equal("3 days left", r.Ads.Standing(ad, Day.AddDays(10)).Words);
        Assert.Equal("On", r.Ads.Standing(ad, Day.AddDays(9)).Words);
        Assert.Equal("Last day", r.Ads.Standing(ad, Day.AddDays(12)).Words);
        Assert.Equal("Ended", r.Ads.Standing(ad, Day.AddDays(13)).Words);
        // an ad added at noon is planned from then on
        var late = Spot("B", At(8), At(18));
        r.Ads.Save(late);
        Assert.Equal((AdState.On, 0, 1, 0, (int?)25), Of(r.Ads.Standing(late, r.Time)));
        r.Ads.SetStatus(late, AdStatus.Paused);
        Assert.Equal("Paused", r.Ads.Standing(late, r.Time).Words);
        late.Files.Clear(); late.Status = AdStatus.On;
        Assert.Equal((AdState.Problem, "No sound file"), (r.Ads.Standing(late, r.Time).State, r.Ads.Standing(late, r.Time).Words));
    }

    [Fact]
    public void A_break_played_early_by_hand_counts_for_its_time_and_an_ad_by_hand_is_extra()
    {
        using var r = new Rig(Day.AddHours(7));
        var ad = Spot("A", At(8), At(9));
        r.Ads.Save(ad);
        r.Player = r.PlayWhole;
        r.Time = Day.AddHours(7.5);
        r.Ads.PlayNow(r.Ads.NextBreak(r.Time)!.Slots);
        r.To(Day.AddHours(8.5), 5);
        Assert.Single(r.Breaks);                                   // (it has played: 08:00 does not play it again)
        r.Ads.PlayNow(ad);
        r.To(Day.AddHours(10), 5);
        var part = AdReport.Make(r.Ads.Log, r.Ads.Ads, new AdReportAsk { From = Day, To = Day }, 10)[0];
        Assert.Equal((2, 2, 1, 3), (part.Planned, part.Played, part.ByHand, part.Whole));
    }

    // ================================================================ thirteen days, with everything going wrong

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Every_planned_time_ends_up_in_the_report_and_no_ad_plays_twice_within_minutes(int seed)
    {
        using var r = new Rig(Day.AddMinutes(-10));
        var rnd = new Random(seed);
        var a = Spot("Telugu-Viksit Bharat", AdTimesOfDay.Spread(8, At(7), At(13)).ToArray());
        a.Times[0].Days = Weekdays;
        a.Times.Add(new AdTimes { Days = DayFlags.Saturday | DayFlags.Sunday, At = AdTimesOfDay.Spread(10, At(7), At(21)) });
        r.Ads.Save(a);
        r.Ads.Save(Spot("Jeweller", AdTimesOfDay.Spread(12, At(6), At(22)).ToArray()));
        r.Ads.Save(Spot("School", At(9, 15), At(17, 45)));
        var waiting = new List<(AdBreak Break, DateTime At)>();
        r.Player = b => waiting.Add((b, r.Time.AddSeconds(rnd.Next(100) < 15 ? rnd.Next(1500) : rnd.Next(240))));     // (now and then a long programme)
        while (r.Time < Day.AddDays(13))
        {
            r.Time = r.Time.AddSeconds(10);
            r.Ads.Tick(r.Time);
            foreach (var w in waiting.Where(w => w.At <= r.Time).ToList())
            {
                waiting.Remove(w);
                var at = r.Time;
                foreach (var s in w.Break.Slots)
                {
                    int luck = rnd.Next(100);
                    if (luck < 4) r.Ads.Reported(s, null, 0, 0, false, "the player was stopped");
                    else if (luck < 7) r.Ads.Reported(s, at, 12, 35, false, "the next song was started");
                    else r.Ads.Reported(s, at, 35, 35, true, "");
                    at = at.AddSeconds(35);
                }
            }
            if (rnd.Next(9000) == 0) { bool crash = rnd.Next(2) == 0; waiting.Clear(); r.ClosedUntil(r.Time.AddMinutes(rnd.Next(5, 90)), crash); }
        }
        var ask = new AdReportAsk { From = Day, To = Day.AddDays(12), ForStation = true };
        var parts = AdReport.Make(r.Ads.Log, r.Ads.Ads, ask, 10);
        foreach (var ad in r.Ads.Ads)
        {
            var p = parts.Single(x => x.Id == ad.Id);
            Assert.Equal(AdTimesOfDay.CountDays(ad, Day), p.Planned);
            Assert.Equal(p.Planned, p.Played + p.Cut + p.Missed);
            Assert.True(p.Played >= p.Planned * 0.95, $"{ad.Title}: {p.Played} of {p.Planned}");
            Assert.All(p.Days, d => Assert.Empty(d.TooSoon));
            var starts = r.Ads.Log.Of(ad.Id).Where(e => e.Started != null).Select(e => e.Started!.Value).Order().ToList();
            Assert.All(starts.Zip(starts.Skip(1)), s => Assert.True((s.Second - s.First).TotalMinutes > 5, $"{ad.Title} at {s.First} and {s.Second}"));
        }
        Assert.Contains(parts, p => p.MadeUp > 0);
        // the log read again from its files is the same
        var again = new AdLog(r.Dir.File("Ads log"));
        Assert.Equal(r.Ads.Log.All.OrderBy(e => e.Day).Select(e => (e.AdId, e.Planned, e.Result, e.Why, e.MadeUp)), again.All.OrderBy(e => e.Day).Select(e => (e.AdId, e.Planned, e.Result, e.Why, e.MadeUp)));
    }

    // ================================================================ files

    [Fact]
    public void Names_with_commas_quotes_and_telugu_come_back_from_the_log_and_a_broken_line_is_passed_over()
    {
        using var dir = new TempDir();
        var id = Guid.NewGuid();
        var e = new AdLogEntry(id, "వికసిత భారత్, \"45\" sec", "Rao & Sons, Ltd", "CBC", Day.AddHours(8), AdResult.Cut, Day.AddHours(8).AddSeconds(63), 12.4, 45, "C:/ads/a,b.mp3", "the next\nsong, was started", true);
        var log = new AdLog(dir.File("log"));
        log.Add(e);
        log.Add(e with { Planned = null, Result = AdResult.Played, Why = "", MadeUp = false, Started = Day.AddMonths(1) });
        File.AppendAllText(log.FileFor(Day), "2026-05-06,08:0");
        Assert.Equal(2, Directory.GetFiles(dir.File("log")).Length);
        var again = new AdLog(dir.File("log"));
        Assert.Equal(2, again.All.Count);
        Assert.Equal(e with { Why = "the next song, was started" }, again.All[0]);
        Assert.True(again.Has(id, Day.AddHours(8)));
        Assert.Null(again.All[1].Planned);
    }

    [Fact]
    public void A_line_that_could_not_be_written_is_written_with_the_next_one()
    {
        using var dir = new TempDir();
        var log = new AdLog(dir.File("log"));
        AdLogEntry E(int h) => new(Guid.NewGuid(), "A", "", "", Day.AddHours(h), AdResult.Played, Day.AddHours(h), 35, 35, "", "", false);
        log.Add(E(8));
        using (new FileStream(log.FileFor(Day), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            log.Add(E(9));
            Assert.NotEqual("", log.Problem);
        }
        log.Add(E(10));
        Assert.Equal("", log.Problem);
        Assert.Equal(new[] { 8, 9, 10 }, new AdLog(dir.File("log")).All.Select(e => e.Planned!.Value.Hour));
    }

    [Fact]
    public void Ads_fields_and_companies_are_kept_and_a_company_can_be_renamed()
    {
        using var r = new Rig(Day);
        var ad = Spot("A", At(8));
        ad.Own["f1"] = "yes";
        r.Ads.Options.Fields.Add(new AdField { Key = "f1", Name = "GST paid", IsOwn = true, Kind = AdFieldKind.YesNo, OnReport = true });
        r.Ads.Options.Field("cost")!.Shown = true;
        r.Ads.Save(ad);
        r.ClosedUntil(Day.AddMinutes(5));
        Assert.Equal(new[] { "Central Govt", "CBC" }, r.Ads.Data.Companies.Select(c => c.Name));
        Assert.True(r.Ads.Options.Shows("cost"));
        Assert.False(r.Ads.Options.Shows("notes"));
        Assert.Equal("Yes", AdReport.ValueOf(r.Ads.Ads[0], r.Ads.Options.Field("f1")!));
        r.Ads.SaveCompanies(r.Ads.Data.Companies.Select(c => (c.Name, new AdCompany { Name = c.Name == "CBC" ? "Central Bureau of Communication" : c.Name })));
        Assert.Equal("Central Bureau of Communication", r.Ads.Ads[0].Agency);
        Assert.Equal(2, r.Ads.Data.Companies.Count);
        Assert.Equal(AdOptions.BuiltIn.Length + 1, r.Ads.Options.Fields.Count);

        // a field that is not needed is deleted: one of the player's can be put back, with what was typed; one of the user's own is gone
        var agency = r.Ads.Options.Field("agency")!;
        Assert.Equal((1, 0, 0, 0, 1), (r.Ads.UsedIn(agency), r.Ads.UsedIn(r.Ads.Options.Field("type")!), r.Ads.UsedIn(r.Ads.Options.Field("place")!), r.Ads.UsedIn(r.Ads.Options.Field("most")!), r.Ads.UsedIn(r.Ads.Options.Field("f1")!)));
        r.Ads.DeleteField(agency);
        r.Ads.DeleteField(r.Ads.Options.Field("f1")!);
        r.ClosedUntil(Day.AddMinutes(6));
        agency = r.Ads.Options.Field("agency")!;
        Assert.Equal((true, false, false), (agency.Deleted, agency.Shown, agency.OnReport));
        Assert.Null(r.Ads.Options.Field("f1"));
        Assert.Empty(r.Ads.Ads[0].Own);
        r.Ads.PutBackField(agency);
        r.ClosedUntil(Day.AddMinutes(7));
        Assert.True(r.Ads.Options.Shows("agency"));
        Assert.Equal("Central Bureau of Communication", r.Ads.Ads[0].Agency);
        r.Ads.Delete(r.Ads.Ads[0]);
        Assert.Empty(r.Ads.Breaks(Day, Day.AddDays(5)));
    }

    [Fact]
    public void A_backup_holds_the_ads_and_their_log_and_never_puts_back_a_shorter_log()
    {
        using var dir = new TempDir();
        string data = dir.File("data"), log = Path.Combine(data, "Ads log"), zip = dir.File("b.rscbackup");
        Directory.CreateDirectory(log);
        File.WriteAllText(Path.Combine(data, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(data, "ads.json"), "{ \"Ads\": [] }");
        File.WriteAllText(Path.Combine(log, "2026-05 ads.csv"), "one\n");
        File.WriteAllText(Path.Combine(log, "2026-04 ads.csv"), "april\n");
        BackupService.Create(data, zip, "Test");
        File.WriteAllText(Path.Combine(log, "2026-05 ads.csv"), "one\ntwo\n");
        File.Delete(Path.Combine(log, "2026-04 ads.csv"));
        File.WriteAllText(Path.Combine(data, "ads.json"), "changed");
        BackupService.StageRestore(data, zip);
        Assert.True(BackupService.ApplyPendingRestore(data, "Test"));
        Assert.Equal("{ \"Ads\": [] }", File.ReadAllText(Path.Combine(data, "ads.json")));
        Assert.Equal("one\ntwo\n", File.ReadAllText(Path.Combine(log, "2026-05 ads.csv")));
        Assert.Equal("april\n", File.ReadAllText(Path.Combine(log, "2026-04 ads.csv")));
    }

    // ================================================================ reports

    private static AdLog SomeLog(TempDir dir, Ad a, Ad b)
    {
        var log = new AdLog(dir.File("log"));
        void Add(Ad ad, DateTime? planned, AdResult r, DateTime? at, string why = "", bool made = false) => log.Add(new AdLogEntry(ad.Id, ad.Name, ad.Advertiser, ad.Agency, planned, r, at, at == null ? 0 : r == AdResult.Cut ? 9 : 35, 35, "x.mp3", why, made));
        Add(a, Day.AddHours(8), AdResult.Played, Day.AddHours(8).AddSeconds(12));
        Add(a, Day.AddHours(9), AdResult.Missed, null, "the player was closed");
        Add(a, Day.AddHours(9), AdResult.Played, Day.AddHours(10).AddSeconds(3), made: true);
        Add(a, Day.AddHours(12), AdResult.Cut, Day.AddHours(12), "the next song was started");
        Add(a, null, AdResult.Played, Day.AddHours(10).AddMinutes(2));
        Add(a, Day.AddDays(1).AddHours(8), AdResult.Missed, null, "skipped by hand");
        Add(b, Day.AddHours(8), AdResult.Played, Day.AddHours(8).AddMinutes(1));
        return log;
    }

    [Fact]
    public void The_report_for_the_company_shows_what_was_heard_and_the_stations_what_is_missing()
    {
        using var dir = new TempDir();
        var a = Spot("Viksit <Bharat>", At(8));
        var b = Spot("Other", At(8)); b.Advertiser = "Shop"; b.Agency = "";
        a.OrderNo = "22104/13";
        var log = SomeLog(dir, a, b);
        var o = new AdOptions(); o.Clean();
        var ask = new AdReportAsk { Company = "cbc", From = Day, To = Day.AddDays(12) };
        var parts = AdReport.Make(log, new[] { a }, ask, 10);                        // (b was taken out of the list: its log stays)
        var p = Assert.Single(parts);
        Assert.Equal((4, 2, 1, 1, 1, 1, 3), (p.Planned, p.Played, p.MadeUp, p.Cut, p.Missed, p.ByHand, p.Whole));
        Assert.Equal((Day.AddHours(10).AddSeconds(3), Day.AddHours(10).AddMinutes(2)), Assert.Single(p.Days[0].TooSoon));

        string html = AdReport.Html("Radio Test", null, ask, parts, o, "made by");
        Assert.Contains("Viksit &lt;Bharat&gt;", html);
        Assert.Contains("22104/13", html);
        Assert.Contains("08:00:12, 10:00:03, 10:02:00", html);
        Assert.Contains("3 times", html);
        Assert.Contains("Signature and seal", html);
        Assert.Contains("6 – 18 May 2026", html);
        foreach (var secret in new[] { "issed", "cut short", "closed", "made up", "planned", "by hand" }) Assert.DoesNotContain(secret, html, StringComparison.OrdinalIgnoreCase);

        var station = new AdReportAsk { From = Day, To = Day.AddDays(12), ForStation = true };
        parts = AdReport.Make(log, new[] { a }, station, 10);
        Assert.Equal(new[] { "Other", "Viksit <Bharat>" }, parts.Select(x => x.Title));
        html = AdReport.Html("Radio Test", new byte[] { 1 }, station, parts, o, "made by");
        foreach (var words in new[] { "2 of 4 planned, and 1 by hand", "Missed 08:00", "skipped by hand", "Cut short 12:00", "09:00 made up at 10:00", "Again too soon: 10:00 and 10:02", "All ads together: 4 plays · 3 of 5 planned" })
            Assert.Contains(words, html);
        Assert.DoesNotContain("Signature", html);

        foreach (bool forStation in new[] { false, true })
        {
            var each = new AdReportAsk { Ad = a.Id, From = Day, To = Day.AddDays(12), ForStation = forStation, EachPlay = true };
            parts = AdReport.Make(log, new[] { a }, each, 10);
            Assert.Equal(forStation ? 5 : 3, AdReport.Html("", null, each, parts, o, "").Split("<tr><td").Length - 1);
            Assert.Equal(forStation ? 6 : 4, AdReport.Csv(each, parts).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        }
        Assert.Empty(AdReport.Make(log, new[] { a }, new AdReportAsk { From = Day.AddDays(5), To = Day.AddDays(6) }, 10));
    }

    [Fact]
    public void The_day_shows_what_played_what_was_missed_and_what_is_to_come()
    {
        using var r = new Rig(Day.AddHours(7));
        r.Ads.Options.OpenSound = "C:/ads/Break jingle.wav";
        r.Ads.Options.OpenSeconds = 5;
        r.Ads.Save(Spot("Rice", At(8), At(10), At(12), At(18)));
        r.Ads.Save(Spot("Oil", At(10), At(18)));
        Assert.Equal("Next break 08:00 · Break jingle · 1 ad · 0:40 of 3:00 allowed · after the playing song", AdViews.NextBreak(r.Ads.NextBreak(r.Time), r.Ads.Options, r.Time));
        Assert.Equal("6 to come", AdViews.DaySum(AdViews.Day(r.Ads, Day, r.Time)));
        Assert.Equal("", AdViews.MissedToday(AdViews.Day(r.Ads, Day, r.Time), r.Ads));

        r.Player = r.PlayWhole;
        r.To(Day.AddHours(9), 20);
        r.Player = null;                                    // (the break of 10:00 is on air, or waits)
        r.To(Day.AddHours(10).AddSeconds(30), 10);
        var day = AdViews.Day(r.Ads, Day, r.Time);
        Assert.Equal(new[] { "08:00", "10:00", "12:00", "18:00" }, day.Select(b => b.At.ToString("HH:mm")));
        Assert.Equal("1 played · 2 on air or waiting · 3 to come", AdViews.DaySum(day));
        Assert.Equal("played 08:00:00", day[0].Lines.Single().Words);
        Assert.Equal(75, day[1].Seconds);
        Assert.Equal((false, true), (day[1].Ahead, day[2].Ahead));

        foreach (var s in r.Ads.Waiting.ToList()) r.Ads.Reported(s, null, 0, 35, false, "the player was stopped");
        Assert.Equal("2 plays were missed or cut short today; they play again later", AdViews.MissedToday(AdViews.Day(r.Ads, Day, r.Time), r.Ads));
        r.Ads.Skip(AdViews.Day(r.Ads, Day, r.Time).Last(b => b.At.Hour == 18).Lines.First(l => l.Title == "Oil").Slot!);
        day = AdViews.Day(r.Ads, Day, r.Time);
        var missed = day.First(b => b.At == Day.AddHours(10)).Lines.Single(l => l.Title == "Rice");
        Assert.Equal(AdPlay.Missed, missed.State);
        Assert.Matches("^missed: the player was stopped · plays again at \\d\\d:\\d\\d$", missed.Words);
        Assert.Contains(day, b => b.Lines.Any(l => l.Words == "to come, made up for 10:00"));
        Assert.Contains("1 skipped", AdViews.DaySum(day));

        // played by hand: it counts for its time, and the day says so
        r.Player = r.PlayWhole;
        r.Ads.PlayNow(new[] { missed.Slot! });
        r.Ads.PlayNow(r.Ads.Ads[0]);
        day = AdViews.Day(r.Ads, Day, r.Time);
        Assert.Equal("played 10:00:30, made up", day.First(b => b.At == Day.AddHours(10)).Lines.Single(l => l.Title == "Rice").Words);
        Assert.Equal("Rice", day.Single(b => b.ByHand).Lines.Single().Title);
        Assert.StartsWith("1 play was missed or cut short today", AdViews.MissedToday(day, r.Ads));

        // another day: nothing played, all to come; and a day before the ad began
        Assert.Equal("6 to come", AdViews.DaySum(AdViews.Day(r.Ads, Day.AddDays(1), r.Time)));
        Assert.Equal("No ads on this day", AdViews.DaySum(AdViews.Day(r.Ads, Day.AddDays(-1), r.Time)));
    }

    [Fact]
    public void The_list_of_ads_can_be_searched_and_a_break_that_grows_too_long_is_said()
    {
        using var r = new Rig(Day.AddHours(7));
        var rice = Spot("Rice", At(8), At(10));
        var oil = Spot("Oil", At(10), At(12));
        oil.Advertiser = "Gold Drop";
        oil.Files[0].Seconds = 160;
        var old = Spot("Old", At(10));
        (old.Start, old.End) = (Day.AddDays(-20), Day.AddDays(-2));
        var silent = Spot("Silent", At(9));
        silent.Files.Clear();
        foreach (var a in new[] { rice, oil, old, silent }) r.Ads.Save(a);

        string Names(string show, string find) => string.Join(" ", AdViews.List(r.Ads, r.Time, show, find).Select(x => x.Ad.Title));
        Assert.Equal("Silent Oil Rice Old", Names("", ""));
        Assert.Equal("Old", Names("ended", ""));
        Assert.Equal("Oil", Names("on", "gold oil"));
        Assert.Equal("6 – 18 May", AdViews.Dates(rice, Day));
        Assert.Equal("At 10:00 the break grows to 3:15 (3:00 allowed)", AdViews.Crowded(r.Ads, rice));
        Assert.Equal("Oil", AdViews.Others(r.Ads, rice)[At(10)].Single().Title);
        rice.Times[0].Days = DayFlags.Sunday;
        oil.Times[0].Days = Weekdays;
        Assert.Equal("", AdViews.Crowded(r.Ads, rice));                 // (never on the same day)
        Assert.Equal("Ad report (station) A B 45  2026-05-06 to 2026-05-07", AdViews.FileName(new AdReportAsk { Ad = rice.Id, From = Day, To = Day.AddDays(1), ForStation = true }, Array.Empty<AdReportPart>(), "A/B 45?"));
    }

    [Fact]
    public void A_part_of_a_file_counts_as_long_as_it_plays()
    {
        Assert.Equal(20, new AdFile { Seconds = 35, From = 5, To = 25 }.Heard);
        Assert.Equal(30, new AdFile { Seconds = 35, From = 5 }.Heard);
        Assert.Equal(35, new AdFile { Seconds = 35, To = 60 }.Heard);
        var a = Spot("A", At(8));
        a.Files[0].From = 5;
        Assert.Equal(30, a.Copy().Seconds);
    }
}
