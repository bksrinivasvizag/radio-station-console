using System.Collections.Concurrent;
using System.Diagnostics;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using Xunit;

namespace RadioPlayer.Core.Tests;

internal static class VoiceTests
{
    /// <summary>The loudest sample of the first half second.</summary>
    public static float Loudest(this TrackVoice voice)
    {
        using (voice)
        {
            var b = new float[PlayerEngine.SampleRate];
            int n = voice.Read(b, 0, b.Length);
            return b.Take(n).Max(Math.Abs);
        }
    }
}

/// <summary>Ad breaks on air, in real time: after the playing song, before a schedule and a clock of the same time, whole and never mixed.</summary>
public class AdsOnAirTests
{
    private sealed class OneThread : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback, object?)> _work = new();
        public override void Post(SendOrPostCallback d, object? state) => _work.Enqueue((d, state));
        public void Run() { while (_work.TryDequeue(out var w)) w.Item1(w.Item2); }
    }

    /// <summary>One try: what is set up, and what is done (seconds after the time of the ads).</summary>
    private sealed class Case
    {
        public required string Name;
        /// <summary>What must play, in this order (it may go on after that, unless it ends with ".").</summary>
        public required string Plays;
        public bool Silence, Program;
        public double FirstSong = 8.5;             // (it starts 6 seconds before the time)
        public Action<AppSettings>? Settings;
        public Action<AdOptions>? Ads;
        public ScheduledEvent? Schedule;
        public double ScheduleEarlier;
        public (double At, Action<Air> Do)[] Script = Array.Empty<(double, Action<Air>)>();
        public Action<Air>? Check;
    }

    private sealed class Air
    {
        public required PlayerEngine Engine;
        public required PlaylistController List;
        public required AdService Ads;
        public required ScheduleRunner Runner;
        public required Dictionary<string, Ad> Ad;
        public readonly List<(string Title, double At)> Songs = new();
        /// <summary>What the Ads tab said, one after the other.</summary>
        public readonly List<string> Words = new();
        public double At(string title) => Songs.First(s => s.Title == title).At;
        public string Log => string.Join(" ", Ads.Log.All.Select(e => $"{e.Title}:{e.Result}"));
        public AdLogEntry Of(string title) => Ads.Log.All.Last(e => e.Title == title);
    }

    private static string? Play(Case c, DateTime time, double until)
    {
        string? wrong = null;
        var thread = new Thread(() => { try { wrong = Out(c, time, until); } catch (Exception ex) { wrong = c.Name + ": " + ex; } }) { IsBackground = true };
        thread.Start();
        thread.Join();
        return wrong;
    }

    private static string? Out(Case c, DateTime time, double until)
    {
        var ui = new OneThread();
        SynchronizationContext.SetSynchronizationContext(ui);
        using var dir = new TempDir();
        using var engine = new PlayerEngine { CrossfadeSeconds = 0.5 };
        var settings = new AppSettings { FadeOutSeconds = 1 };
        c.Settings?.Invoke(settings);
        var list = new PlaylistController(engine, settings, ui);
        TrackInfo Song(string name, double len) => new() { Path = TestAudio.Tone(dir, name + ".wav", 400, len), Title = name, Duration = TimeSpan.FromSeconds(len) };
        var songs = new[] { Song("S1", c.FirstSong), Song("S2", 4), Song("S3", 4), Song("S4", 4) };
        var sched = new SchedulerService(ui, dir.File("schedule.json"), dir.File("log"), new ScheduleCopies(dir.File("copies"), dir.File("copies.json")));
        var ads = new AdService(ui, dir.File("ads.json"), dir.File("Ads log"));
        var runner = new ScheduleRunner(list, engine, sched, settings, ui) { Ads = ads };
        sched.Due += runner.Run;
        ads.Options.OpenSound = Song("O", 0.8).Path;
        ads.Options.CloseSound = Song("C", 0.8).Path;
        c.Ads?.Invoke(ads.Options);
        ads.Tick(DateTime.Now);
        Ad Spot(string name, double len) => new()
        {
            Title = name, Start = time.Date, End = time.Date.AddDays(1), Times = { new AdTimes { At = { 0, DayTime.Day - 1 } } }, Place = name == "A" ? AdPlace.First : AdPlace.Any,
            Files = { new AdFile { Path = Song("ad " + name, len).Path, Seconds = len } }
        };
        var a = Spot("A", 1.6);
        var b = Spot("B", 1.4);
        var y = Spot("Y", 1.2);
        foreach (var ad in new[] { a, b, y }) ads.Save(ad);
        // (a time of day is a whole minute; one made up can be any moment, so the test need not wait for the next minute)
        foreach (var ad in new[] { a, b }) ads.Data.MakeUps.Add(new AdMakeUp { Ad = ad.Id, Planned = time.Date, At = time });
        if (c.Schedule is { } ev)
        {
            ev.Name = "News";
            ev.Times.Add(new ScheduleTime { At = time.TimeOfDay - TimeSpan.FromSeconds(c.ScheduleEarlier) });
            if (ev.Source != ScheduleSource.Stop)
            {
                ev.Songs.Add(new ScheduleSong { Path = Song("P1", c.ScheduleEarlier > 0 ? c.FirstSong > 20 ? 45 : 5 : 1.5).Path, Name = "P1" });
                if (c.ScheduleEarlier > 0) ev.Songs.Add(new ScheduleSong { Path = Song("P2", 1.5).Path, Name = "P2" });
            }
            sched.Events.Add(ev);
        }
        AutoProgramRunner? auto = null;
        if (c.Program)
        {
            var program = new ProgramStore(dir.File("program.json"));
            var logs = new DayLogStore(dir.File("logs"));
            var log = new DayLog { Date = time.Date, CreatedAt = DateTime.Now, Plan = program.Data.PlanOf(time.Date) };
            var t = time;
            for (int i = 1; i <= 4; i++, t = t.AddSeconds(3.5))
                log.Entries.Add(new LogEntry { Seq = i, PlannedStart = t, Hour = t.Hour, Path = Song("K" + i, 4).Path, Title = "K" + i, ClockName = "Clock", DurationSeconds = 4, OnTime = i == 1 });
            logs.Save(log);
            auto = new AutoProgramRunner(list, engine, program, logs, new LibraryService(dir.File("lib.db")), ui) { ScheduleFirst = runner.ComesNow };
        }

        var air = new Air { Engine = engine, List = list, Ads = ads, Runner = runner, Ad = new() { ["A"] = a, ["B"] = b, ["Y"] = y } };
        engine.TrackStarted += v =>
        {
            var at = (DateTime.Now - time).TotalSeconds;
            var item = (PlaylistItem)v.Tag!;
            string name = Path.GetFileNameWithoutExtension(item.Path);
            ui.Post(_ => air.Songs.Add((name.StartsWith("ad ") ? name[3..] : name, at)), null);
        };
        var wait = time.AddSeconds(-6) - DateTime.Now;
        if (wait > TimeSpan.Zero) Thread.Sleep(wait);
        if (!c.Silence) { list.AddTracks(c.Program ? songs.Take(1) : songs); list.Play(); }
        auto?.Enable(DateTime.Now);

        // each part looks at the time once a second, in turn
        var next = new[] { DateTime.Now, DateTime.Now.AddSeconds(0.3), DateTime.Now.AddSeconds(0.6) };
        int step = 0;
        var watch = Stopwatch.StartNew();
        double pulled = 0;
        while ((DateTime.Now - time).TotalSeconds < until)
        {
            ui.Run();
            while (pulled < watch.Elapsed.TotalSeconds) { TestAudio.PullChunk(engine, out _); pulled += (double)TestAudio.Chunk / PlayerEngine.SampleRate; }
            ui.Run();
            var now = DateTime.Now;
            if (now >= next[0]) { sched.Tick(now); next[0] = next[0].AddSeconds(1); }
            if (now >= next[1]) { auto?.Tick(now); next[1] = next[1].AddSeconds(1); }
            if (now >= next[2]) { ads.Tick(now); runner.AdsTick(now); next[2] = next[2].AddSeconds(1); }
            while (step < c.Script.Length && (now - time).TotalSeconds >= c.Script[step].At) c.Script[step++].Do(air);
            if (air.Words.LastOrDefault() != runner.AdsText) air.Words.Add(runner.AdsText);
            if (list.CurrentItem is { IsAd: true } ad1 && list.PeekNext() == ad1) return $"{c.Name}: {ad1.Title} says it comes again after itself";
            Thread.Sleep(4);
        }
        ui.Run();
        string played = string.Join(" ", air.Songs.Select(s => s.Title)) + (engine.IsPlaying ? "" : ".");
        if (!(played + " ").StartsWith(c.Plays + (c.Plays.EndsWith('.') ? "" : " ")) && !(c.Plays + ".").Equals(played))
            return $"{c.Name}\n   expected {c.Plays}\n   played   {string.Join("  ", air.Songs.Select(s => $"{s.Title}@{s.At:0.0}"))}{(engine.IsPlaying ? "" : ".")}\n   log      {air.Log}";
        try { c.Check?.Invoke(air); }
        catch (Exception ex) { return $"{c.Name}: {ex.Message}\n   played   {string.Join("  ", air.Songs.Select(s => $"{s.Title}@{s.At:0.00}"))}\n   log      {string.Join(" | ", air.Ads.Log.All)}"; }
        return null;
    }

    private static ScheduledEvent News(ScheduleStart start, ScheduleAfter after, int fade = 0, bool replace = false, bool stop = false)
        => new() { Start = start, After = after, FadeBefore = fade, Replace = replace, Source = stop ? ScheduleSource.Stop : ScheduleSource.Songs };

    private static void BothWhole(Air x)
    {
        Assert.Equal(2, x.Ads.Log.All.Count(e => e.Result == AdResult.Played));
        Assert.Equal(1.6, x.Of("A").Heard, 1);
        Assert.Equal(1.4, x.Of("B").Heard, 1);
    }

    /// <summary>What did not play whole has a new time on the same day (near midnight there is none left).</summary>
    private static void Later(int ads, Air x) { if (DateTime.Now.TimeOfDay < TimeSpan.FromHours(22.5)) Assert.Equal(ads, x.Ads.Data.MakeUps.Count); }

    [Fact]
    public void Ads_play_whole_in_their_place()
    {
        var cases = new Case[]
        {
            new() { Name = "after the song", Plays = "S1 O A B C S2", Check = x =>
            {
                BothWhole(x);
                // nothing is mixed into an ad: each begins when the one before it has ended
                Assert.InRange(x.At("O"), 2.3, 3.2);
                Assert.InRange(x.At("A") - x.At("O"), 0.7, 1.05);
                Assert.InRange(x.At("B") - x.At("A"), 1.5, 1.85);
                Assert.InRange(x.At("C") - x.At("B"), 1.3, 1.65);
                Assert.InRange(x.At("S2") - x.At("C"), 0.7, 1.05);
                Assert.All(x.Ads.Log.All, e => Assert.Equal(DateTime.Now.Date, e.Planned!.Value.Date));
                Assert.Equal(new[] { "", "2 ads wait for the end of the song", "On air now: O · 2 more after it", "On air now: A · 1 more after it", "On air now: B", "On air now: C", "" }, x.Words);
            } },
            new() { Name = "breaking in, then the next song", Plays = "S1 O A B C S2", FirstSong = 30, Ads = o => o.Start = AdStart.CutNext, Check = x => { BothWhole(x); Assert.InRange(x.At("O"), 0.8, 3); } },
            new() { Name = "breaking in, then the same song goes on", Plays = "S1 O A B C S1", FirstSong = 30, Ads = o => o.Start = AdStart.CutResume, Check = BothWhole },
            new() { Name = "the player is stopped", Plays = "O A B C.", Silence = true, Check = BothWhole },
            new() { Name = "the player is stopped and ads wait for it", Plays = ".", Silence = true, Ads = o => o.WhenStopped = false, Check = x =>
            {
                Assert.Equal("A:Missed B:Missed", x.Log);
                Assert.Equal("the player was stopped", x.Of("A").Why);
                Later(2, x);
            } },
            // a schedule at the same time: the ads first, then the schedule, and after it as the schedule says
            new() { Name = "a schedule that breaks in and goes back", Plays = "S1 O A B C P1 S1", FirstSong = 30, Schedule = News(ScheduleStart.Cut, ScheduleAfter.Resume), Check = x => { BothWhole(x); Assert.InRange(x.At("O"), -0.1, 1.8); } },
            new() { Name = "a schedule that breaks in, then the next song", Plays = "S1 O A B C P1 S2", FirstSong = 30, Schedule = News(ScheduleStart.Cut, ScheduleAfter.Next), Check = BothWhole },
            new() { Name = "a schedule after the song", Plays = "S1 O A B C P1 S2", Schedule = News(ScheduleStart.AfterSong, ScheduleAfter.Next), Check = BothWhole },
            new() { Name = "a schedule after which it stops", Plays = "S1 O A B C P1.", FirstSong = 30, Schedule = News(ScheduleStart.Cut, ScheduleAfter.Stop), Check = BothWhole },
            new() { Name = "a schedule the music fades out for", Plays = "S1 O A B C P1 S1", FirstSong = 30, Schedule = News(ScheduleStart.Cut, ScheduleAfter.Resume, fade: 3), Check = x => { BothWhole(x); Assert.InRange(x.At("O"), -0.2, 0.6); } },
            new() { Name = "a schedule that stops the music", Plays = "S1 O A B C.", FirstSong = 30, Schedule = News(ScheduleStart.Cut, ScheduleAfter.Stop, stop: true), Check = BothWhole },
            new() { Name = "a schedule that is the new playlist", Plays = "S1 O A B C P1", FirstSong = 30, Schedule = News(ScheduleStart.Cut, ScheduleAfter.Next, replace: true), Check = BothWhole },
            new() { Name = "a schedule while the player is stopped", Plays = "O A B C P1.", Silence = true, Schedule = News(ScheduleStart.Cut, ScheduleAfter.Next), Check = BothWhole },
            // a schedule that plays already
            new() { Name = "between two songs of a schedule", Plays = "S1 P1 O A B C P2 S1", FirstSong = 15, Schedule = News(ScheduleStart.Cut, ScheduleAfter.Resume), ScheduleEarlier = 3, Check = BothWhole },
            new() { Name = "into a long song of a schedule", Plays = "S1 P1 O A B C P1", FirstSong = 30, Schedule = News(ScheduleStart.Cut, ScheduleAfter.Resume), ScheduleEarlier = 3,
                Script = new[] { (1.5, (Action<Air>)(x => x.Runner.AdsTick(DateTime.Now.AddMinutes(11)))) }, Check = BothWhole },
            // a clock of the auto program exactly at that time
            new() { Name = "a clock at the same time", Plays = "S1 O A B C K1 K2", FirstSong = 30, Program = true, Check = x => { BothWhole(x); Assert.InRange(x.At("O"), -0.1, 1.8); } },
            // the settings that hold the next song back
            new() { Name = "loop one", Plays = "S1 O A B C S1", Settings = s => s.LoopOne = true, Check = BothWhole },
            new() { Name = "silence between songs", Plays = "S1 O A B C S2", Settings = s => s.GapSeconds = 2, Check = x => { BothWhole(x); Assert.InRange(x.At("A") - x.At("O"), 0.7, 1.1); Assert.InRange(x.At("S2") - x.At("C"), 2.6, 3.4); } },
            new() { Name = "stop after each song", Plays = "S1 O A B C.", Settings = s => s.StopAfterEach = true, Check = BothWhole },
            new() { Name = "remove played", Plays = "S1 O A B C S2", Settings = s => s.QueueMode = true, Check = x => { BothWhole(x); Assert.DoesNotContain(x.List.Items, i => i.IsAd); } },
            new() { Name = "only a part of an ad's file, and softer", Plays = "S1 O A B C S2", Script = new[] { (-4.0, (Action<Air>)(x => { var f = x.Ad["A"].Files[0]; (f.From, f.To, f.Volume) = (0.3, 1.5, -20); })) }, Check = x =>
            {
                Assert.Equal("A:Played B:Played", x.Log);
                Assert.Equal(1.2, x.Of("A").Length, 2);
                Assert.Equal(1.2, x.Of("A").Heard, 1);
                Assert.InRange(x.At("B") - x.At("A"), 1.1, 1.45);
                Assert.Equal(0.1f, new TrackVoice(x.Ad["A"].Files[0].Path, PlayerEngine.SampleRate) { Level = 0.1f }.Loudest() / new TrackVoice(x.Ad["A"].Files[0].Path, PlayerEngine.SampleRate).Loudest(), 0.01f);
            } },
            // a long song: after the time they may wait they break in, and it goes on
            new() { Name = "into a long song", Plays = "S1 O A B C S1", FirstSong = 45, Script = new[] { (1.0, (Action<Air>)(x => x.Runner.AdsTick(DateTime.Now.AddMinutes(9)))), (2.0, x => { Assert.Single(x.Songs); x.Runner.AdsTick(DateTime.Now.AddMinutes(11)); }) },
                Check = x => { BothWhole(x); Assert.InRange(x.At("O"), 2.8, 4.2); } },
            // by hand
            new() { Name = "more ads join the break that waits", Plays = "S1 O A B Y C S2", Script = new[] { (1.0, (Action<Air>)(x => x.Ads.PlayNow(x.Ad["Y"]))) }, Check = x => { Assert.Equal("A:Played B:Played Y:Played", x.Log); Assert.Null(x.Of("Y").Planned); } },
            new() { Name = "Next during an ad", Plays = "S1 O A B C S2", Script = new[] { (4.4, (Action<Air>)(x => x.List.Next())) }, Check = x =>
            {
                Assert.Equal("A:Cut B:Played", x.Log);
                Later(1, x);
            } },
            new() { Name = "Stop during an ad", Plays = "S1 O A.", Script = new[] { (4.4, (Action<Air>)(x => x.List.Stop())), (6.0, x => x.Runner.AdsTick(DateTime.Now)), (6.5, x => x.Runner.AdsTick(DateTime.Now.AddMinutes(2))) }, Check = x =>
            {
                Assert.Equal("A:Cut B:Missed", x.Log);
                Assert.Equal("the player was stopped", x.Of("B").Why);
                Assert.DoesNotContain(x.List.Items, i => i.IsAd);
                Later(2, x);
            } },
            new() { Name = "the player closes during an ad", Plays = "S1 O A", Script = new[] { (4.4, (Action<Air>)(x => { x.Runner.Closing(); x.Ads.Dispose(); x.List.Pause(); })) }, Check = x =>
            {
                Assert.Equal("A:Cut B:Missed", x.Log);
                Assert.Equal("the player was closed", x.Of("A").Why);
            } },
            new() { Name = "an ad whose file is gone", Plays = "S1 O B C S2", Script = new[] { (-4.0, (Action<Air>)(x => File.Delete(x.Ad["A"].Files[0].Path))) }, Check = x =>
            {
                Assert.Equal("A:Missed B:Played", x.Log);
                Assert.Equal("its sound file was not found", x.Of("A").Why);
            } },
        };
        // all the tries play at the same time (not over midnight)
        if (DateTime.Now.AddSeconds(40).Date != DateTime.Now.Date) Thread.Sleep(41000);
        var time = DateTime.Now.Date.AddSeconds(Math.Ceiling(DateTime.Now.TimeOfDay.TotalSeconds) + 10);
        var wrong = new ConcurrentBag<string>();
        var threads = cases.Select(c => new Thread(() => { if (Play(c, time, 14) is { } w) wrong.Add(w); })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Assert.True(wrong.IsEmpty, "\n" + string.Join("\n", wrong));
    }
}
