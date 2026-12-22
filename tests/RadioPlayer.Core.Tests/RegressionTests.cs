using System.IO.Compression;
using NAudio.Wave;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Remote;
using RadioPlayer.Core.Services;
using RadioPlayer.Core.YouTube;
using Xunit;

namespace RadioPlayer.Core.Tests;

/// <summary>One test for each bug of the December 2026 check, so that none of them comes back.</summary>
public class PlaybackRegressionTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly PlayerEngine _engine = new() { CrossfadeSeconds = 0.2 };
    private readonly AppSettings _settings = new() { RepeatPlaylist = false };
    private readonly PlaylistController _list;
    private readonly List<string> _order = new();

    public PlaybackRegressionTests()
    {
        _list = new PlaylistController(_engine, _settings, new InlineSyncContext());
        _engine.TrackStarted += v => _order.Add(((PlaylistItem)v.Tag!).Title);
    }

    public void Dispose() { _engine.Dispose(); _dir.Dispose(); }

    private TrackInfo Song(string name, double seconds)
        => new() { Path = TestAudio.Tone(_dir, name + ".wav", 400, seconds), Title = name, Duration = TimeSpan.FromSeconds(seconds) };

    private async Task PumpUntil(Func<bool> done, double maxRealSeconds = 10, double step = 0.1)
    {
        var end = DateTime.UtcNow.AddSeconds(maxRealSeconds);
        while (!done() && DateTime.UtcNow < end)
        {
            TestAudio.Pump(_engine, () => false, step);
            await Task.Delay(15);
        }
    }

    private SchedulerService Scheduler(Func<string, bool>? remote = null)
    {
        var copies = new ScheduleCopies(_dir.File("copies"), _dir.File("copies.json"));
        if (remote != null) copies.IsRemote = remote;
        return new SchedulerService(new InlineSyncContext(), _dir.File("schedule.json"), _dir.File("log"), copies);
    }

    private static ScheduledEvent Event(string name, TimeSpan at, params TrackInfo[] songs)
        => new() { Name = name, Songs = songs.Select(s => new ScheduleSong { Path = s.Path, Name = s.Title }).ToList(), Times = { new ScheduleTime { At = at } } };

    private static ScheduleFire Fire(ScheduledEvent ev, DateTime at) => new() { Event = ev, Label = "now", Key = "k" + ev.Name, StartAt = at };

    [Fact]
    public void The_coming_times_count_parts_waits_stops_and_the_speed()
    {
        _engine.CrossfadeSeconds = 0;
        _list.AddTracks("ABCD".Select(c => Song(c.ToString(), 10)));
        var items = _list.Items;
        items[0].CutSeconds = 6;             // only its first 6 seconds
        items[1].WaitSeconds = 5;            // then 5 seconds of silence
        items[2].StopAfter = true;           // then the player stops
        _list.Play();
        var now = DateTime.Now;

        double Sec(DateTime? t) => (t!.Value - now).TotalSeconds;
        Assert.Equal(6, Sec(_list.CurrentEnds(now)), 0.5);
        Assert.Equal(6, Sec(_list.NextStarts(now)), 0.5);
        var plan = _list.Planned(now, now.AddHours(1));
        Assert.Equal(new[] { "A", "B", "C" }, plan.Select(p => p.Item.Title));      // (D waits until Play is pressed)
        Assert.Equal(6, Sec(plan[1].Start), 0.5);
        Assert.Equal(21, Sec(plan[2].Start), 0.5);

        _engine.Speed = 2;                   // twice as fast: half the time (a silence stays as long)
        plan = _list.Planned(now, now.AddHours(1));
        Assert.Equal(3, Sec(plan[1].Start), 0.5);
        Assert.Equal(13, Sec(plan[2].Start), 0.5);
        Assert.Equal(18, Sec(plan[2].End), 0.5);
    }

    [Fact]
    public async Task A_song_started_by_hand_is_followed_by_the_song_after_it()
    {
        _list.AddTracks("ABCDE".Select(c => Song(c.ToString(), 3)));
        _list.Play();
        TestAudio.Pump(_engine, () => false, 0.3);
        _list.RefreshNext();                                   // B is lined up (in the background)
        for (int i = 0; i < 200 && _engine.Next == null; i++) await Task.Delay(10);
        Assert.NotNull(_engine.Next);

        _list.PlayItem(_list.Items[3]);
        await PumpUntil(() => _order.Count >= 3);

        Assert.Equal(new[] { "A", "D", "E" }, _order);
    }

    [Fact]
    public async Task A_song_removed_while_it_was_lined_up_is_replaced_by_the_one_after_it()
    {
        _list.AddTracks("ABC".Select(c => Song(c.ToString(), 3)));
        _list.Play();
        _list.RefreshNext();
        for (int i = 0; i < 200 && _engine.Next == null; i++) await Task.Delay(10);
        _list.Remove(new[] { _list.Items[1] });
        for (int i = 0; i < 200 && _engine.Next == null; i++) await Task.Delay(10);
        Assert.Equal("C", ((PlaylistItem)_engine.Next!.Tag!).Title);
    }

    [Fact]
    public void Starting_a_song_while_another_is_paused_lets_the_paused_one_go()
    {
        var a = Song("A", 5);
        _list.AddTracks(new[] { a, Song("B", 5) });
        _list.Play();
        TestAudio.Pump(_engine, () => false, 0.3);
        var old = _engine.Current!;
        _list.Pause();
        TestAudio.Pump(_engine, () => false, 0.5);
        _list.PlayItem(_list.Items[1]);
        TestAudio.Pump(_engine, () => false, 1);

        Assert.True(old.Ended);
        Assert.True(SpinWait.SpinUntil(() =>
        {
            try { using var f = new FileStream(a.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; }
            catch (IOException) { return false; }
        }, 3000), "the paused song's file is still locked");
    }

    [Fact]
    public async Task Songs_started_at_the_moment_others_end_never_stop_the_player()
    {
        var a = Song("A", 0.2).Path;
        using var engine = new PlayerEngine();
        bool stop = false;
        long plays = 0, reads = 0;
        var reader = new Thread(() => { while (!Volatile.Read(ref stop)) { TestAudio.PullChunk(engine, out _); Interlocked.Increment(ref reads); } }) { IsBackground = true };
        var ui = new Thread(() => { while (!Volatile.Read(ref stop)) { engine.Play(engine.OpenVoice(a), 0.01); Interlocked.Increment(ref plays); } }) { IsBackground = true };
        reader.Start();
        ui.Start();
        await Task.Delay(4000);
        Volatile.Write(ref stop, true);
        Assert.True(reader.Join(5000) && ui.Join(5000), $"both threads are stuck after {plays} songs and {reads} reads");
    }

    [Fact]
    public async Task A_schedule_plays_after_an_earlier_one_was_stopped_by_hand()
    {
        var sched = Scheduler();
        var runner = new ScheduleRunner(_list, _engine, sched, _settings, new InlineSyncContext());
        _list.AddTracks(new[] { Song("A", 60) });
        _list.Play();
        runner.Run(Fire(Event("One", TimeSpan.Zero, Song("S1", 30), Song("S2", 30)), DateTime.Now));
        await PumpUntil(() => _order.Contains("S1"));
        Assert.Contains("S1", _order);

        _list.Stop();
        await PumpUntil(() => !_engine.HasTrack, 1);
        runner.Run(Fire(Event("Two", TimeSpan.Zero, Song("T1", 30)), DateTime.Now));
        await PumpUntil(() => _order.Contains("T1"), 5);

        Assert.Equal("T1", _order[^1]);
        Assert.DoesNotContain(_list.Items, i => i.Title == "S2");
    }

    [Fact]
    public async Task A_schedule_during_the_songs_of_another_still_follows_them()
    {
        var runner = new ScheduleRunner(_list, _engine, Scheduler(), _settings, new InlineSyncContext());
        _list.AddTracks(new[] { Song("A", 60) });
        _list.Play();
        runner.Run(Fire(Event("One", TimeSpan.Zero, Song("S1", 2), Song("S2", 2)), DateTime.Now));
        await PumpUntil(() => _order.Contains("S1"));
        runner.Run(Fire(Event("Two", TimeSpan.Zero, Song("T1", 2)), DateTime.Now));
        await PumpUntil(() => _order.Count(o => o == "A") == 2);
        Assert.Equal(new[] { "A", "S1", "S2", "T1", "A" }, _order);
    }

    [Fact]
    public async Task Fade_before_plays_the_scheduled_song_once()
    {
        var runner = new ScheduleRunner(_list, _engine, Scheduler(), _settings, new InlineSyncContext());
        _list.AddTracks(new[] { Song("A", 60), Song("B", 3) });
        _list.Play();
        TestAudio.Pump(_engine, () => false, 0.3);
        var ev = Event("Fade", TimeSpan.Zero, Song("S1", 3));
        runner.Run(Fire(ev, DateTime.Now.AddSeconds(1)));
        for (int i = 0; i < 200 && _engine.Next == null; i++) await Task.Delay(10);      // S1 is lined up after A as well
        Assert.Equal(new[] { "A" }, _order);
        await PumpUntil(() => _order.Count >= 3, 12, 0.05);

        Assert.Equal(new[] { "A", "S1", "A" }, _order);
    }

    [Fact]
    public async Task Taking_the_songs_out_during_the_fade_brings_the_music_back()
    {
        var runner = new ScheduleRunner(_list, _engine, Scheduler(), _settings, new InlineSyncContext());
        _list.AddTracks(new[] { Song("A", 60) });
        _list.Play();
        TestAudio.Pump(_engine, () => false, 0.3);
        runner.Run(Fire(Event("Fade", TimeSpan.Zero, Song("S1", 3)), DateTime.Now.AddSeconds(1)));
        await PumpUntil(() => _list.Items.Any(i => i.Sched != null), 3, 0.02);
        TestAudio.Pump(_engine, () => false, 1.2);             // (faded out)
        _list.Remove(_list.Items.Where(i => i.Sched != null).ToList());
        await Task.Delay(1200);
        TestAudio.Pump(_engine, () => false, 1.2);
        Assert.True(TestAudio.PullChunk(_engine, out _) > 0.3f);
        Assert.False(runner.IsRunning);
    }

    [Fact]
    public void Fade_before_begins_the_evening_before_for_a_time_just_after_midnight()
    {
        var sched = Scheduler();
        var ev = Event("Midnight", TimeSpan.Zero, Song("S", 1));
        ev.FadeBefore = 5;
        sched.Events.Add(ev);
        var midnight = new DateTime(2026, 12, 22);
        Assert.Empty(sched.Tick(midnight.AddSeconds(-7)));
        var fired = Assert.Single(sched.Tick(midnight.AddSeconds(-4)));
        Assert.Equal(midnight, fired.StartAt);
        Assert.Empty(sched.Tick(midnight));                    // (once)
    }

    [Fact]
    public async Task Songs_are_copied_also_after_a_start_with_nothing_to_copy()
    {
        var usb = Path.Combine(_dir.Path, "usb");
        Directory.CreateDirectory(usb);
        var sched = Scheduler(p => p.StartsWith(usb, StringComparison.OrdinalIgnoreCase));
        await sched.Copies.SyncAsync(() => sched.Events.ToList());
        var song = TestAudio.Tone(usb, "s.wav", 400, 1);
        sched.Events.Add(new ScheduledEvent { Name = "S", Songs = { new ScheduleSong { Path = song } }, Times = { new ScheduleTime() } });
        var r = await sched.Copies.SyncAsync(() => sched.Events.ToList());
        Assert.Equal(1, r.Copied);
        Assert.NotNull(sched.Copies.CopyOf(song));
    }

    [Fact]
    public void Fade_on_the_phone_also_ends_a_silence_between_songs()
    {
        _settings.GapSeconds = 30;
        _list.AddTracks(new[] { Song("A", 0.5), Song("B", 3) });
        var lib = new LibraryService(_dir.File("lib.db"));
        var auto = new AutoProgramRunner(_list, _engine, new ProgramStore(_dir.File("program.json")), new DayLogStore(_dir.File("logs")), lib, new InlineSyncContext());
        using var host = new PlayerRemoteHost(_list, _engine, lib, auto, _settings, null);
        _list.Play();
        TestAudio.Pump(_engine, () => _list.GapUntil != null, 3);
        Assert.NotNull(_list.GapUntil);
        host.Fade();
        Assert.Null(_list.GapUntil);
    }

    // ---------------------------------------------------------------- the sound card goes away

    private sealed class FakeOutput : ILosableOutput
    {
        public bool IsLost { get; private set; }
        public bool Disposed { get; private set; }
        public event Action? Lost;
        public void Unplug() { IsLost = true; Lost?.Invoke(); }
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeCards : IAudioBackend
    {
        public bool There = true;
        public readonly List<FakeOutput> Opened = new();
        public string Name => "fake";
        public string DefaultDeviceName => "default";
        public IReadOnlyList<AudioDevice> GetOutputDevices() => Array.Empty<AudioDevice>();
        public IAudioOutput OpenOutput(ISampleProvider source, string? deviceId, bool allowDefaultFallback)
        {
            if (!There) throw new AudioDeviceUnavailableException();
            var o = new FakeOutput();
            Opened.Add(o);
            return o;
        }
        public IAudioFileReader OpenFile(string path) => ManagedAudioFiles.Open(path);
    }

    [Fact]
    public void An_unplugged_sound_card_is_noticed_and_used_again_when_it_is_back()
    {
        var cards = new FakeCards();
        var before = AudioBackend.Current;
        AudioBackend.Current = cards;
        try
        {
            using var engine = new PlayerEngine();
            using var guard = new OutputGuard(engine, new InlineSyncContext(), TimeSpan.FromHours(1));
            int lost = 0, back = 0;
            guard.Lost += () => lost++;
            guard.Back += () => back++;
            guard.Start("usb");
            cards.There = false;
            cards.Opened[0].Unplug();
            Assert.True(guard.IsLost);
            Assert.Equal(1, lost);
            guard.TryAgain();
            Assert.True(guard.IsLost);
            cards.There = true;
            guard.TryAgain();
            Assert.False(guard.IsLost);
            Assert.Equal((1, 1, 2), (lost, back, cards.Opened.Count));
            guard.Start("other");                              // changing the card is not losing one
            cards.Opened[1].Unplug();
            Assert.Equal(1, lost);
        }
        finally { AudioBackend.Current = before; }
    }

    private sealed class EndlessLive : IAudioFileReader
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
        public TimeSpan TotalTime => TimeSpan.FromHours(24);
        public TimeSpan CurrentTime { get => TimeSpan.Zero; set { } }
        public int Read(float[] buffer, int offset, int count) { Array.Clear(buffer, offset, count); return count; }
        public void Dispose() { }
    }

    [Fact]
    public void A_live_stream_stays_on_air_when_someone_drags_the_seek_bar()
    {
        using var engine = new PlayerEngine();
        engine.Play(new TrackVoice("https://www.youtube.com/watch?v=abcdefghijk", 44100, new EndlessLive()));
        TestAudio.Pump(engine, () => false, 0.2);
        engine.Seek(TimeSpan.FromHours(24));
        TestAudio.Pump(engine, () => false, 0.5);
        Assert.True(engine.IsPlaying);
        Assert.True(engine.Current!.Position < TimeSpan.FromSeconds(5));
    }
}

public class DataRegressionTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    [Fact]
    public void A_damaged_backup_is_refused_and_leaves_nothing_to_restore()
    {
        var data = Path.Combine(_dir.Path, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), "{\"StationName\":\"A\"}");
        File.WriteAllText(Path.Combine(data, "program.json"), "{}");
        var noise = new byte[200_000];
        new Random(1).NextBytes(noise);
        File.WriteAllBytes(Path.Combine(data, "library.db"), noise);
        var zip = _dir.File("b" + BackupService.Extension);
        BackupService.Create(data, zip, "x");

        var bytes = File.ReadAllBytes(zip);
        for (int i = 60_000; i < 60_050; i++) bytes[i] ^= 0x5A;       // in the middle of library.db
        File.WriteAllBytes(zip, bytes);

        Assert.ThrowsAny<Exception>(() => BackupService.StageRestore(data, zip));
        Assert.False(BackupService.HasPendingRestore(data));
        Assert.False(BackupService.ApplyPendingRestore(data, "x"));
        Assert.True(File.Exists(Path.Combine(data, "program.json")));
        Assert.Empty(Directory.GetDirectories(data));
    }

    [Fact]
    public void A_restore_that_fails_half_way_puts_the_old_data_back()
    {
        var data = Path.Combine(_dir.Path, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), "old settings");
        File.WriteAllText(Path.Combine(data, "program.json"), "old clocks");
        var pending = Path.Combine(data, "restore-pending");
        Directory.CreateDirectory(pending);
        File.WriteAllText(Path.Combine(pending, "settings.json"), "new settings");
        // a folder stands where the restored file has to go: putting it in place fails, after the old files were taken away
        File.WriteAllText(Path.Combine(pending, "schedule.json"), "[]");
        Directory.CreateDirectory(Path.Combine(data, "schedule.json"));

        Assert.ThrowsAny<Exception>(() => BackupService.ApplyPendingRestore(data, "x"));
        Assert.Equal("old settings", File.ReadAllText(Path.Combine(data, "settings.json")));
        Assert.Equal("old clocks", File.ReadAllText(Path.Combine(data, "program.json")));
    }

    [Fact]
    public void A_damaged_schedule_file_is_kept_and_the_last_good_one_is_used()
    {
        var file = _dir.File("schedule.json");
        SchedulerService Open() => new(new InlineSyncContext(), file, _dir.File("log"), new ScheduleCopies(_dir.File("c"), _dir.File("c.json")));
        var s = Open();
        s.Events.Add(new ScheduledEvent { Name = "Morning", Times = { new ScheduleTime() } });
        s.Save();
        s.Save();
        File.WriteAllText(file, "[{\"Name\":\"Mor");

        s = Open();
        Assert.Equal("Morning", Assert.Single(s.Events).Name);
        Assert.Contains(SafeFile.TakeNotices(), n => n.Contains("schedule.json"));
        s.Save();
        s.Save();
        Assert.Single(Open().Events);
        Assert.Equal("[{\"Name\":\"Mor", File.ReadAllText(Assert.Single(Directory.GetFiles(_dir.Path, "schedule.json.damaged-*"))));
    }

    [Fact]
    public void A_damaged_file_without_a_good_copy_is_never_lost()
    {
        var file = _dir.File("program.json");
        File.WriteAllText(file, "{ broken");
        var p = new ProgramStore(file);
        p.Save();
        Assert.Equal("{ broken", File.ReadAllText(Assert.Single(Directory.GetFiles(_dir.Path, "program.json.damaged-*"))));
    }

    [Fact]
    public async Task The_library_can_be_written_while_a_scan_reads_the_songs()
    {
        var songs = Path.Combine(_dir.Path, "songs");
        Directory.CreateDirectory(songs);
        for (int i = 0; i < 6; i++) Fx.SilentWav(songs, $"A{i} - S{i}.wav", 1);
        var lib = new LibraryService(_dir.File("lib.db"));
        int written = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // (IProgress is called on the scan's own thread between the songs: a scan holding the database would block this write)
        await lib.ScanAsync(new[] { songs }, new Now(f => { lib.RecordPlayed(f); written++; }));
        Assert.Equal(6, written);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10));
        Assert.Equal(6, lib.Search(new LibraryQuery()).Count);
    }

    private sealed class Now(Action<string> act) : IProgress<string> { public void Report(string value) => act(value); }

    [Fact]
    public async Task A_quiet_tool_is_left_alone_while_it_converts()
    {
        var (exe, args) = OperatingSystem.IsWindows() ? ("ping", new[] { "-n", "9", "127.0.0.1" }) : ("sleep", new[] { "8" });
        bool chatty = OperatingSystem.IsWindows();
        // (ping says something every second; so the limit is below that, and only QuietAllowed keeps it alive)
        var r = await new ProcessRunner().RunAsync(new ProcessRequest(exe, args) { StallTimeout = TimeSpan.FromMilliseconds(chatty ? 1 : 1000), QuietAllowed = () => true }, CancellationToken.None);
        Assert.False(r.TimedOut);
    }
}

public class AutoRegressionTests
{
    [Fact]
    public void A_day_that_ends_early_does_not_start_tomorrow_before_midnight()
    {
        using var rig = new RunnerRig();
        var songs = rig.Songs(4);
        rig.SaveLog(Fx.Mon, Fx.Mon.AddHours(23).AddMinutes(40), songs.Take(2).ToList());
        rig.SaveLog(Fx.Mon.AddDays(1), Fx.Mon.AddDays(1), songs.Skip(2).ToList());
        rig.Runner.Enable(Fx.Mon.AddHours(23).AddMinutes(39));
        rig.Runner.Tick(Fx.Mon.AddHours(23).AddMinutes(40));
        rig.Runner.Tick(Fx.Mon.AddHours(23).AddMinutes(51));                 // today is used up: tomorrow's log is loaded
        rig.Runner.Tick(Fx.Mon.AddHours(23).AddMinutes(51).AddSeconds(1));
        Assert.Equal(Fx.Mon.AddDays(1), rig.Runner.Log!.Date);
        Assert.Equal(2, rig.Playlist.Items.Count);

        // the last songs of today are over; at midnight tomorrow's first one comes
        rig.Playlist.Clear();
        rig.Playlist.Stop();
        rig.Runner.Tick(Fx.Mon.AddHours(23).AddMinutes(58));
        Assert.Empty(rig.Playlist.Items);
        rig.Runner.Tick(Fx.Mon.AddDays(1));
        Assert.Equal("Song 1", rig.Playlist.Items[0].Title);
        Assert.True(rig.Engine.HasTrack);
    }

    [Fact]
    public async Task A_song_that_rests_seven_days_is_not_used_after_four()
    {
        using var dir = new TempDir();
        var (lib, gold, tracks) = await Fx.Library(dir, 2, 600);
        Assert.Equal(0, lib.LongestRestHours());
        tracks[0].RepeatDays = 7;
        lib.Update(tracks[0]);
        Assert.Equal(168, lib.LongestRestHours());
        lib.RecordPlayed(tracks[0].Path, Fx.Mon.AddDays(-4));
        lib.RecordPlayed(tracks[1].Path, Fx.Mon.AddHours(5));
        var pd = Fx.Program(Fx.MakeClock("Music", false, Fx.Song(gold.Id)), 10);

        var log = Fx.Scheduler(lib, pd).CreateDay(Fx.Mon, 10);
        Assert.Equal(tracks[1].Path, log.Entries[0].Path);
    }

    [Fact]
    public async Task Songs_still_to_play_today_count_for_tomorrow()
    {
        using var dir = new TempDir();
        var (lib, gold, tracks) = await Fx.Library(dir, 2, 600);
        foreach (var t in tracks) { t.RepeatDays = t == tracks[0] ? 2 : 0; lib.Update(t); }
        lib.RecordPlayed(tracks[1].Path, Fx.Mon.AddHours(5));
        var pd = Fx.Program(Fx.MakeClock("Music", false, Fx.Song(gold.Id)), 10);
        var planned = new[] { new LogEntry { Path = tracks[0].Path, Artist = tracks[0].Artist, PlannedStart = Fx.Mon.AddHours(-1) } };

        Assert.Equal(tracks[0].Path, Fx.Scheduler(lib, pd).CreateDay(Fx.Mon, 10).Entries[0].Path);
        Assert.Equal(tracks[1].Path, Fx.Scheduler(lib, pd).CreateDay(Fx.Mon, 10, null, planned).Entries[0].Path);
    }
}
