using System.Collections.Concurrent;
using System.Diagnostics;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using Xunit;

namespace RadioPlayer.Core.Tests;

/// <summary>A schedule and a clock of the auto program at the same time: the schedule plays first, then the clock begins with its first song.</summary>
public class ScheduleMeetsClockTests
{
    /// <summary>What is on before that time: a song that ends a little after it, a long song before a program that is exactly on time, or nothing.</summary>
    public enum Before { Song, Program, Silence }

    public sealed record Case(Before Before, ScheduleStart Start, ScheduleAfter After, bool AutoFirst, int Fade = 0, bool Stop = false, bool Replace = false, double PrepareSeconds = 0, int Offset = 0, int CatchUpMinutes = 5, double ClockSong = 2.5, bool LoopAll = false, bool NoSchedule = false);

    /// <summary>What the player's one thread runs: what is posted to it waits for its turn.</summary>
    private sealed class OneThread : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback, object?)> _work = new();
        public override void Post(SendOrPostCallback d, object? state) => _work.Enqueue((d, state));
        public void Run() { while (_work.TryDequeue(out var w)) w.Item1(w.Item2); }
    }

    /// <summary>
    /// Plays it in real time, as the apps do: each looks at the time once a second, half a second after the other. Gives the songs that
    /// started, with their second after the common time, and what auto mode said.
    /// </summary>
    private static (List<(string Title, double At)> Songs, List<string> Said) PlayOut(Case c, double seconds = 9)
    {
        (List<(string, double)>, List<string>) result = default;
        Exception? failed = null;
        var thread = new Thread(() => { try { result = Out(c, seconds); } catch (Exception ex) { failed = ex; } }) { IsBackground = true };
        thread.Start();
        thread.Join();
        return failed == null ? result : throw new InvalidOperationException(c + ": " + failed, failed);
    }

    private static (List<(string, double)>, List<string>) Out(Case c, double seconds)
    {
        var ui = new OneThread();
        SynchronizationContext.SetSynchronizationContext(ui);
        using var dir = new TempDir();
        using var engine = new PlayerEngine { CrossfadeSeconds = 0.2 };
        var settings = new AppSettings { RepeatPlaylist = c.LoopAll, FadeOutSeconds = 1 };
        var list = new PlaylistController(engine, settings, ui);
        var program = new ProgramStore(dir.File("program.json"));
        program.Data.Settings.GapActionMinutes = c.CatchUpMinutes;
        var logs = new DayLogStore(dir.File("logs"));
        var lib = new LibraryService(dir.File("lib.db"));
        var auto = new AutoProgramRunner(list, engine, program, logs, lib, ui);
        var sched = new SchedulerService(ui, dir.File("schedule.json"), dir.File("log"), new ScheduleCopies(dir.File("copies"), dir.File("copies.json")));
        var runner = new ScheduleRunner(list, engine, sched, settings, ui);
        sched.Due += runner.Run;
        auto.ScheduleFirst = runner.ComesNow;
        TrackInfo Song(string name, double len) => new() { Path = TestAudio.Tone(dir, name + ".wav", 400, len), Title = name, Duration = TimeSpan.FromSeconds(len) };

        if (DateTime.Now.AddSeconds(30).Date != DateTime.Now.Date) Thread.Sleep(31000);            // (not over midnight)
        var old = Song("Old", c.Before == Before.Program ? 40 : 5.5);
        var clock = Enumerable.Range(1, 5).Select(i => Song("C" + i, c.ClockSong)).ToList();
        var news = Song("News", 2);
        var now = DateTime.Now;
        var time = now.Date.AddSeconds(Math.Ceiling(now.TimeOfDay.TotalSeconds) + 2);
        var log = new DayLog { Date = now.Date, CreatedAt = now, Plan = program.Data.PlanOf(now.Date) };
        var t = time;
        foreach (var s in clock)
        {
            log.Entries.Add(new LogEntry { Seq = log.Entries.Count + 1, PlannedStart = t, Hour = t.Hour, Path = s.Path, Title = s.Title, ClockName = "Clock", DurationSeconds = c.ClockSong, OnTime = c.Before == Before.Program && s == clock[0] });
            t = t.AddSeconds(c.ClockSong - 0.2);
        }
        logs.Save(log);
        var ev = new ScheduledEvent { Name = "News", Start = c.Start, After = c.After, FadeBefore = c.Fade, Replace = c.Replace, Times = { new ScheduleTime { At = time.TimeOfDay + TimeSpan.FromSeconds(c.Offset) } } };
        if (c.Stop) ev.Source = ScheduleSource.Stop; else ev.Songs.Add(new ScheduleSong { Path = c.PrepareSeconds > 0 ? "https://www.youtube.com/watch?v=abcdefghijk" : news.Path, Name = "News" });
        if (!c.NoSchedule) sched.Events.Add(ev);
        runner.PrepareYouTube = async _ => { await Task.Delay(TimeSpan.FromSeconds(c.PrepareSeconds)); return news.Path; };

        var songs = new List<(string, double)>();
        var said = new List<string>();
        engine.TrackStarted += v => { var at = (DateTime.Now - time).TotalSeconds; var its = (PlaylistItem)v.Tag!; ui.Post(_ => songs.Add((its.Sched != null ? "News" : its.Title, at)), null); };
        auto.Message += said.Add;
        runner.Message += said.Add;
        if (c.Before != Before.Silence) { list.AddTracks(new[] { old }); list.Play(); }
        auto.Enable(DateTime.Now);

        var nextAuto = time.AddSeconds(-2 + (c.AutoFirst ? 0.02 : 0.52));
        var nextSched = time.AddSeconds(-2 + (c.AutoFirst ? 0.52 : 0.02));
        var watch = Stopwatch.StartNew();
        double pulled = 0;
        while ((DateTime.Now - time).TotalSeconds < seconds)
        {
            ui.Run();
            while (pulled < watch.Elapsed.TotalSeconds) { TestAudio.PullChunk(engine, out _); pulled += (double)TestAudio.Chunk / PlayerEngine.SampleRate; }
            ui.Run();
            if (DateTime.Now >= nextAuto) { auto.Tick(DateTime.Now); nextAuto = nextAuto.AddSeconds(1); }
            if (DateTime.Now >= nextSched) { sched.Tick(DateTime.Now); nextSched = nextSched.AddSeconds(1); }
            Thread.Sleep(5);
        }
        ui.Run();
        return (songs, said);
    }

    /// <summary>Plays all the cases at the same time (each about 9 seconds long) and compares the first songs.</summary>
    private static void Expect(params (Case Case, string First)[] cases)
    {
        var wrong = new ConcurrentBag<string>();
        var threads = cases.Select(x => new Thread(() =>
        {
            try
            {
                var songs = PlayOut(x.Case).Songs;
                if (!string.Join(" ", songs.Select(s => s.Title)).StartsWith(x.First))
                    wrong.Add($"{x.Case}\n   expected {x.First}\n   played   {string.Join("  ", songs.Select(s => $"{s.Title}@{s.At:0.0}"))}");
            }
            catch (Exception ex) { wrong.Add(ex.Message); }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Assert.True(wrong.IsEmpty, string.Join("\n", wrong));
    }

    [Fact]
    public void The_schedule_goes_first_and_the_clock_begins_with_its_first_song() => Expect(
        // a program exactly on time: whichever looks at the time first
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: true), "Old News C1 C2"),
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Next, AutoFirst: true), "Old News C1 C2"),
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: false), "Old News C1 C2"),
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Stop, AutoFirst: false), "Old News C1 C2"),
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: true, Fade: 1), "Old News C1 C2"),
        // "when the playing song ends": the program ends that song at its time
        (new(Before.Program, ScheduleStart.AfterSong, ScheduleAfter.Next, AutoFirst: true), "Old News C1 C2"),
        (new(Before.Program, ScheduleStart.AfterSong, ScheduleAfter.Next, AutoFirst: false), "Old News C1 C2"),
        // silence until then
        (new(Before.Silence, ScheduleStart.Cut, ScheduleAfter.Next, AutoFirst: true), "News C1 C2"),
        (new(Before.Silence, ScheduleStart.AfterSong, ScheduleAfter.Next, AutoFirst: false), "News C1 C2"),
        // an hour's clock waits for the song before it: that one comes back, or not, as the schedule says
        (new(Before.Song, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: true), "Old News Old C1 C2"),
        (new(Before.Song, ScheduleStart.Cut, ScheduleAfter.Next, AutoFirst: true), "Old News C1 C2"));

    [Fact]
    public void With_loop_all_the_clocks_next_song_follows_not_the_start_of_the_list() => Expect(
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: true, LoopAll: true, NoSchedule: true), "Old C1 C2 C3"),
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: true, LoopAll: true), "Old News C1 C2"),
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Next, AutoFirst: false, LoopAll: true, Fade: 1), "Old News C1 C2"),
        (new(Before.Program, ScheduleStart.AfterSong, ScheduleAfter.Next, AutoFirst: true, LoopAll: true), "Old News C1 C2"),
        (new(Before.Silence, ScheduleStart.Cut, ScheduleAfter.Next, AutoFirst: true, LoopAll: true), "News C1 C2"),
        (new(Before.Song, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: true, LoopAll: true), "Old News Old C1 C2"));

    [Fact]
    public void Long_slow_and_overlapping_schedules_leave_the_clock_whole() => Expect(
        // the music stops, and the clock begins; the songs that have played do not come again after it
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: true, Stop: true), "Old C1 C2 C3"),
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: false, Stop: true), "Old C1 C2 C3"),
        // over the music: both at once
        (new(Before.Program, ScheduleStart.Over, ScheduleAfter.Resume, AutoFirst: true), "Old C1 C2 C3"),
        // its songs take a while to be read
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Next, AutoFirst: true, PrepareSeconds: 2.5), "Old News C1 C2"),
        (new(Before.Silence, ScheduleStart.Cut, ScheduleAfter.Next, AutoFirst: false, PrepareSeconds: 2.5), "News C1 C2"),
        // it began before the clock's time and ends after it: not back to the song from before for a moment
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: true, Offset: -1), "Old News C1 C2"),
        // longer than the time after which auto mode catches up
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: false, Fade: 1, CatchUpMinutes: 0), "Old News C1"),
        // a long fade over the clock's time: the schedule interrupts the clock's song, and that one comes back
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: false, Fade: 5, Offset: 4, ClockSong: 8), "Old C1 News C1"),
        // the same, and the clock's song ends by itself during the fade: on with the next one, not back to a song that is over
        (new(Before.Program, ScheduleStart.Cut, ScheduleAfter.Resume, AutoFirst: false, Fade: 5, Offset: 4), "Old C1 News C2"));
}
