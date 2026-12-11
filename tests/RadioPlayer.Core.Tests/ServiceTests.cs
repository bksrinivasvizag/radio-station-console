using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer.Core.Tests;

/// <summary>Runs posted callbacks immediately on the calling thread, so tests stay deterministic.</summary>
public sealed class InlineSyncContext : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) => d(state);
    public override void Send(SendOrPostCallback d, object? state) => d(state);
}

public class SchedulerTests
{
    // 2026-12-07 is a Monday
    private static readonly DateTime Monday9 = new(2026, 12, 7, 9, 0, 0);

    [Fact]
    public void Daily_event_fires_once_inside_its_window()
    {
        var ev = new ScheduledEvent { Time = TimeSpan.FromHours(9), Days = DayFlags.All };
        Assert.False(ev.IsDueOn(Monday9.AddSeconds(-1)));
        Assert.True(ev.IsDueOn(Monday9));
        Assert.True(ev.IsDueOn(Monday9.AddSeconds(45)));
        Assert.False(ev.IsDueOn(Monday9.AddSeconds(61)));    // missed window: skipped, not played late
        ev.LastRun = Monday9;
        Assert.False(ev.IsDueOn(Monday9.AddSeconds(5)));      // already ran today
        Assert.False(ev.IsDueOn(Monday9.AddDays(1).AddSeconds(-1)));
    }

    [Fact]
    public void Weekday_mask_respects_day_of_week()
    {
        var ev = new ScheduledEvent { Time = TimeSpan.FromHours(9), Days = DayFlags.Saturday | DayFlags.Sunday };
        Assert.False(ev.IsDueOn(Monday9));                                  // Monday
        Assert.True(ev.IsDueOn(new DateTime(2026, 12, 12, 9, 0, 0)));        // Saturday
        Assert.True(ev.IsDueOn(new DateTime(2026, 12, 13, 9, 0, 5)));        // Sunday

        var weekdays = new ScheduledEvent { Time = TimeSpan.FromHours(9), Days = DayFlags.Weekdays };
        Assert.True(weekdays.IsDueOn(Monday9));
        Assert.False(weekdays.IsDueOn(new DateTime(2026, 12, 13, 9, 0, 0))); // Sunday
    }

    [Fact]
    public void One_off_date_event_fires_then_disables_itself()
    {
        using var dir = new TempDir();
        var svc = new SchedulerService(new InlineSyncContext(), dir.File("schedule.json"));
        var ev = new ScheduledEvent { Name = "special", Time = TimeSpan.FromHours(9), Date = Monday9.Date, Days = DayFlags.None };
        svc.Events.Add(ev);

        var fired = new List<ScheduledEvent>();
        svc.EventDue += fired.Add;

        svc.Tick(Monday9.AddSeconds(2));
        svc.Tick(Monday9.AddSeconds(3));

        Assert.Single(fired);
        Assert.False(ev.Enabled);
    }

    [Fact]
    public void Events_survive_a_save_and_reload()
    {
        using var dir = new TempDir();
        var file = dir.File("schedule.json");
        var svc = new SchedulerService(new InlineSyncContext(), file);
        svc.Events.Add(new ScheduledEvent { Name = "News", Time = TimeSpan.FromHours(18), Days = DayFlags.Weekdays, Action = ScheduleAction.OverlayCart, Path = @"C:\x\news.mp3" });
        svc.Save();

        var again = new SchedulerService(new InlineSyncContext(), file);
        var e = Assert.Single(again.Events);
        Assert.Equal("News", e.Name);
        Assert.Equal(TimeSpan.FromHours(18), e.Time);
        Assert.Equal(DayFlags.Weekdays, e.Days);
        Assert.Equal(ScheduleAction.OverlayCart, e.Action);
    }
}

public class M3uTests
{
    [Fact]
    public void Roundtrip_keeps_paths_in_order()
    {
        using var dir = new TempDir();
        var file = dir.File("list.m3u");
        M3uPlaylist.Write(file, new[]
        {
            (dir.File("a.mp3"), "Artist A - One", TimeSpan.FromSeconds(61)),
            (dir.File("b.mp3"), "Artist B - Two", TimeSpan.FromSeconds(95)),
        });
        var read = M3uPlaylist.Read(file);
        Assert.Equal(new[] { dir.File("a.mp3"), dir.File("b.mp3") }, read);
    }

    [Fact]
    public void Relative_paths_resolve_against_the_playlist_folder()
    {
        using var dir = new TempDir();
        var file = dir.File("list.m3u");
        File.WriteAllText(file, "#EXTM3U\nsub\\song.mp3\n");
        Assert.Equal(new[] { Path.Combine(dir.Path, "sub", "song.mp3") }, M3uPlaylist.Read(file));
    }
}

public class LibraryTests
{
    [Fact]
    public async Task Scan_search_and_rescan()
    {
        using var dir = new TempDir();
        var music = Path.Combine(dir.Path, "music");
        Directory.CreateDirectory(music);
        TestAudio.Tone(music, "Queen - Radio Ga Ga.wav", 440, 1);
        TestAudio.Tone(music, "Queen - Bohemian Rhapsody.wav", 440, 1);
        TestAudio.Tone(music, "Abba - Waterloo.wav", 440, 1);
        File.WriteAllText(Path.Combine(music, "notes.txt"), "ignore me");

        var lib = new LibraryService(dir.File("lib.db"));
        Assert.Equal(3, await lib.ScanAsync(new[] { music }));
        Assert.Equal(3, lib.Count());

        var queen = lib.Search("queen");
        Assert.Equal(2, queen.Count);
        Assert.All(queen, t => Assert.Equal("Queen", t.Artist));

        Assert.Single(lib.Search("queen rhapsody"));
        Assert.Empty(lib.Search("zzz"));
    }

    [Fact]
    public async Task Rescan_only_touches_changes_and_removes_deleted_files()
    {
        using var dir = new TempDir();
        var music = Path.Combine(dir.Path, "music");
        Directory.CreateDirectory(music);
        TestAudio.Tone(music, "A - One.wav", 440, 1);
        TestAudio.Tone(music, "B - Two.wav", 440, 1);

        var lib = new LibraryService(dir.File("lib.db"));
        await lib.ScanAsync(new[] { music });
        Assert.Equal(0, await lib.ScanAsync(new[] { music }));          // nothing changed

        File.Delete(Path.Combine(music, "B - Two.wav"));
        Assert.Equal(1, await lib.ScanAsync(new[] { music }));          // one removal
        Assert.Equal(1, lib.Count());
    }

    [Fact]
    public async Task Search_treats_wildcards_literally()
    {
        using var dir = new TempDir();
        var music = Path.Combine(dir.Path, "music");
        Directory.CreateDirectory(music);
        TestAudio.Tone(music, "X - 100% Pure.wav", 440, 1);
        TestAudio.Tone(music, "X - Other.wav", 440, 1);
        var lib = new LibraryService(dir.File("lib.db"));
        await lib.ScanAsync(new[] { music });
        Assert.Single(lib.Search("100%"));
        Assert.Empty(lib.Search("_"));
    }
}

public class PlaylistControllerTests
{
    private static PlaylistController Make(PlayerEngine engine, AppSettings? s = null)
        => new(engine, s ?? new AppSettings { RepeatPlaylist = false }, new InlineSyncContext());

    [Fact]
    public async Task Plays_through_the_list_in_order_with_crossfades()
    {
        using var dir = new TempDir();
        var files = new[]
        {
            TestAudio.Tone(dir, "A - One.wav", 300, 4),
            TestAudio.Tone(dir, "B - Two.wav", 400, 4),
            TestAudio.Tone(dir, "C - Three.wav", 500, 4),
        };
        using var engine = new PlayerEngine { CrossfadeSeconds = 1 };
        var pl = Make(engine);
        var order = new List<string>();
        pl.NowPlayingChanged += i => order.Add(i.Title);
        bool idle = false;
        pl.Idle += () => idle = true;

        await pl.AddAsync(files);
        Assert.Equal(3, pl.Items.Count);
        Assert.Equal("One", pl.Items[0].Title);
        Assert.Equal("A", pl.Items[0].Artist);

        pl.Play();
        // the next track is opened on a worker thread: give it time between buffers, like a real-time sound card does
        TestAudio.Pump(engine, () => { if (!idle) Thread.Sleep(1); return idle; }, 30);

        Assert.Equal(new[] { "One", "Two", "Three" }, order);
        Assert.All(pl.Items, i => Assert.True(i.IsPlayed));
        Assert.True(idle);
        Assert.Null(pl.CurrentItem);
    }

    [Fact]
    public async Task Repeat_wraps_back_to_the_first_track()
    {
        using var dir = new TempDir();
        var files = new[] { TestAudio.Tone(dir, "A - One.wav", 300, 3), TestAudio.Tone(dir, "B - Two.wav", 400, 3) };
        using var engine = new PlayerEngine { CrossfadeSeconds = 0.5 };
        var pl = Make(engine, new AppSettings { RepeatPlaylist = true });
        var order = new List<string>();
        pl.NowPlayingChanged += i => order.Add(i.Title);

        await pl.AddAsync(files);
        pl.Play();
        TestAudio.Pump(engine, () => { Thread.Sleep(1); return order.Count >= 4; }, 30);

        Assert.Equal(new[] { "One", "Two", "One", "Two" }, order.Take(4));
    }

    [Fact]
    public async Task Unplayable_files_are_skipped()
    {
        using var dir = new TempDir();
        var good1 = TestAudio.Tone(dir, "A - One.wav", 300, 3);
        var bad = dir.File("B - Broken.mp3");
        File.WriteAllText(bad, "this is not audio");
        var good2 = TestAudio.Tone(dir, "C - Three.wav", 500, 3);

        using var engine = new PlayerEngine { CrossfadeSeconds = 0.5 };
        var pl = Make(engine);
        var order = new List<string>();
        var errors = new List<string>();
        pl.NowPlayingChanged += i => order.Add(i.Title);
        pl.Error += errors.Add;
        bool idle = false;
        pl.Idle += () => idle = true;

        await pl.AddAsync(new[] { good1, bad, good2 });
        pl.Play();
        TestAudio.Pump(engine, () => { if (!idle) Thread.Sleep(1); return idle; }, 30);

        Assert.Equal(new[] { "One", "Three" }, order);
        Assert.True(pl.Items[1].IsMissing);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task Next_and_previous_move_through_the_list()
    {
        using var dir = new TempDir();
        var files = new[] { TestAudio.Tone(dir, "A - One.wav", 300, 30), TestAudio.Tone(dir, "B - Two.wav", 400, 30), TestAudio.Tone(dir, "C - Three.wav", 500, 30) };
        using var engine = new PlayerEngine();
        var pl = Make(engine);
        await pl.AddAsync(files);

        pl.Play();
        Assert.Equal("One", pl.CurrentItem!.Title);
        pl.Next();
        Assert.Equal("Two", pl.CurrentItem!.Title);
        pl.Next();
        Assert.Equal("Three", pl.CurrentItem!.Title);
        TestAudio.Pump(engine, () => false, 0.2);                 // < 3 s into the track: Previous goes to the prior item
        pl.Previous();
        Assert.Equal("Two", pl.CurrentItem!.Title);
    }

    [Fact]
    public async Task Queue_mode_removes_played_tracks()
    {
        using var dir = new TempDir();
        var files = new[] { TestAudio.Tone(dir, "A - One.wav", 300, 30), TestAudio.Tone(dir, "B - Two.wav", 400, 30) };
        using var engine = new PlayerEngine();
        var pl = Make(engine, new AppSettings { RepeatPlaylist = false, QueueMode = true });
        await pl.AddAsync(files);
        pl.Play();
        pl.Next();
        Assert.Single(pl.Items);
        Assert.Equal("Two", pl.Items[0].Title);
    }

    [Fact]
    public async Task Insert_after_current_goes_right_behind_the_playing_track()
    {
        using var dir = new TempDir();
        var files = new[] { TestAudio.Tone(dir, "A - One.wav", 300, 30), TestAudio.Tone(dir, "B - Two.wav", 400, 30) };
        var extra = TestAudio.Tone(dir, "Z - Jingle.wav", 900, 5);
        using var engine = new PlayerEngine();
        var pl = Make(engine);
        await pl.AddAsync(files);
        pl.Play();
        await pl.InsertAfterCurrentAsync(new[] { extra });
        Assert.Equal(new[] { "One", "Jingle", "Two" }, pl.Items.Select(i => i.Title));
    }

    [Fact]
    public async Task Shuffle_keeps_the_playing_track_in_place_and_all_items()
    {
        using var dir = new TempDir();
        var files = Enumerable.Range(0, 12).Select(i => TestAudio.Tone(dir, $"T{i:00} - Song{i:00}.wav", 300 + i, 30)).ToArray();
        using var engine = new PlayerEngine();
        var pl = Make(engine);
        await pl.AddAsync(files);
        pl.Play();
        var first = pl.CurrentItem;
        pl.Shuffle();
        Assert.Equal(12, pl.Items.Count);
        Assert.Equal(12, pl.Items.Distinct().Count());
        Assert.Same(first, pl.Items[0]);
    }
}

