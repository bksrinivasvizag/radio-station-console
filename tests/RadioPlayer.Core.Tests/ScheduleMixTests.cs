using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer.Core.Tests;

/// <summary>A schedule's running order: folders (each with its own number and order) and songs between them; in order, shuffled, or one line each time.</summary>
public class ScheduleMixTests : IDisposable
{
    private static readonly DateTime Monday9 = new(2026, 12, 7, 9, 0, 0);
    private readonly TempDir _dir = new();
    private DateTime _now = Monday9;

    public void Dispose() => _dir.Dispose();

    private SchedulerService Service(Func<string, bool>? remote = null)
    {
        var copies = new ScheduleCopies(_dir.File("copies"), _dir.File("schedule-copies.json"));
        if (remote != null) copies.IsRemote = remote;
        return new SchedulerService(new InlineSyncContext(), _dir.File("schedule.json"), _dir.File("log"), copies) { Now = () => _now, Rand = new Random(5) };
    }

    private string Folder(string name, int songs)
    {
        var folder = Path.Combine(_dir.Path, name);
        Directory.CreateDirectory(folder);
        for (int i = 1; i <= songs; i++) File.WriteAllBytes(Path.Combine(folder, $"{name} {i}.mp3"), new byte[16]);
        return folder;
    }

    private static ScheduleSong Turn(string folder, int perRun = 1, string order = "random") => new() { Path = folder, Turn = new FolderTurn { PerRun = perRun, Order = order } };
    private static ScheduleSong Song(string name) => new() { Path = @"C:\x\" + name + ".mp3", Name = name };

    private static ScheduledEvent Event(ScheduleMix mix, params ScheduleSong[] lines) => new()
    {
        Name = "Mix", Mix = mix, Songs = lines.ToList(),
        Times = Enumerable.Range(0, 24).Select(h => new ScheduleTime { At = TimeSpan.FromHours(h) }).ToList(),
    };

    /// <summary>The next hour's time comes: the names of the songs it plays (null: nothing).</summary>
    private async Task<List<string>?> Next(SchedulerService svc)
    {
        var fire = svc.Tick(_now).Single();
        var songs = await svc.ResolveAsync(fire);
        _now = _now.AddHours(1);
        return songs?.Select(s => s.Title).ToList();
    }

    [Fact]
    public async Task Lines_play_in_their_order_each_folder_with_its_own_number_and_order()
    {
        var svc = Service();
        svc.Events.Add(Event(ScheduleMix.All, Song("jingle"), Turn(Folder("Instrumental", 5)), Turn(Folder("Telugu", 6), 2, "name"), Song("jingle"), Turn(Folder("Hindi", 4), 4)));

        var first = await Next(svc);
        Assert.Equal(9, first!.Count);
        Assert.Equal("jingle", first[0]);
        Assert.StartsWith("Instrumental", first[1]);
        Assert.Equal(new[] { "Telugu 1", "Telugu 2", "jingle" }, first.GetRange(2, 3));
        Assert.All(first.GetRange(5, 4), s => Assert.StartsWith("Hindi", s));

        var second = await Next(svc);
        Assert.Equal(new[] { "Telugu 3", "Telugu 4" }, second!.GetRange(2, 2));
        Assert.NotEqual(first[1], second[1]);
        var log = File.ReadAllText(svc.Log.CurrentFile);
        Assert.Contains("“Telugu”, round 1: 2 of 6 songs had played · picked: Telugu 3 · Telugu 4", log);
        Assert.Contains("every song of “Hindi” has now been picked — round 2 begins", log);
    }

    [Fact]
    public async Task Coming_up_shows_exactly_what_plays()
    {
        foreach (var mix in Enum.GetValues<ScheduleMix>())
        {
            var svc = Service();
            svc.Events.Clear();
            var ev = Event(mix, Song("jingle"), Turn(Folder("A" + mix, 9), 2), Song("jingle"), Turn(Folder("B" + mix, 9)));
            svc.Upsert(ev, null);
            await svc.RefreshRotationAsync(ev);
            for (int i = 0; i < 12; i++)
            {
                var shown = SchedulePlan.Songs(ev).Select(p => p.Title).ToList();
                Assert.All(SchedulePlan.Songs(ev), p => Assert.True(p.IsKnown));
                Assert.Equal(shown, await Next(svc));
            }
        }
    }

    [Fact]
    public async Task The_same_folder_on_two_lines_shares_its_round()
    {
        var svc = Service();
        var a = Folder("A", 6);
        var ev = Event(ScheduleMix.All, Turn(a), Song("jingle"), Turn(a, 2));
        svc.Events.Add(ev);
        for (int round = 0; round < 4; round++)
        {
            var played = new List<string>();
            for (int time = 0; time < 2; time++) played.AddRange((await Next(svc))!.Where(s => s != "jingle"));
            Assert.Equal(6, played.Count);
            Assert.Equal(6, played.Distinct().Count());                       // (every song once before any song again, whichever line plays it)
        }
    }

    [Fact]
    public async Task What_is_shown_stays_when_the_folders_are_read_again()
    {
        var svc = Service();
        var a = Folder("A", 5);
        var ev = Event(ScheduleMix.All, Turn(a, 2), Turn(a, 2));
        svc.Events.Add(ev);
        await svc.RefreshRotationAsync(ev);
        for (int i = 0; i < 10; i++)
        {
            var shown = SchedulePlan.Songs(ev).Select(p => p.Title).ToList();
            Assert.Equal(4, shown.Distinct().Count());
            await svc.RefreshRotationAsync(ev);
            Assert.Equal(shown, SchedulePlan.Songs(ev).Select(p => p.Title).ToList());
            await Next(svc);
        }
    }

    [Fact]
    public async Task One_line_each_time_in_turn_goes_through_the_lines()
    {
        var svc = Service();
        var ev = Event(ScheduleMix.Turn, Turn(Folder("A", 3)), Song("prayer"), Turn(Folder("B", 3), 2));
        svc.Events.Add(ev);
        var times = new List<string>();
        for (int i = 0; i < 4; i++) times.Add(string.Join("+", (await Next(svc))!.Select(s => s.Split(' ')[0])));
        Assert.Equal(new[] { "A", "prayer", "B+B", "A" }, times);
        // later times: a folder's songs are not chosen yet, so the line stands there in words
        Assert.Equal("prayer", SchedulePlan.Songs(ev).Single().Title);
        Assert.Equal("2 songs from “B”", SchedulePlan.Songs(ev, 1).Single().Title);
        Assert.False(SchedulePlan.Songs(ev, 1).Single().IsKnown);
    }

    [Fact]
    public async Task One_line_each_time_at_random_never_the_same_twice_in_a_row()
    {
        var svc = Service();
        svc.Upsert(Event(ScheduleMix.Random, Song("a"), Song("b"), Song("c")), null);
        var played = new List<string>();
        for (int i = 0; i < 40; i++) played.Add((await Next(svc))!.Single());
        Assert.Equal(3, played.Distinct().Count());
        Assert.DoesNotContain(played.Zip(played.Skip(1)), p => p.First == p.Second);
    }

    [Fact]
    public async Task Shuffled_plays_the_same_songs_in_another_order_each_time()
    {
        var svc = Service();
        var ev = Event(ScheduleMix.Shuffle, Song("a"), Song("b"), Song("c"), Song("d"), Song("e"));
        svc.Upsert(ev, null);
        var orders = new HashSet<string>();
        for (int i = 0; i < 10; i++)
        {
            var songs = await Next(svc);
            Assert.Equal(new[] { "a", "b", "c", "d", "e" }, songs!.Order());
            orders.Add(string.Join("", songs!));
        }
        Assert.True(orders.Count > 5);
    }

    [Fact]
    public async Task A_folder_that_cannot_be_read_is_left_out_and_the_rest_plays()
    {
        var svc = Service();
        string? said = null;
        svc.Message += m => said = m;
        var gone = Path.Combine(_dir.Path, "Gone");
        svc.Events.Add(Event(ScheduleMix.All, Song("jingle"), Turn(gone), Turn(Folder("Empty", 0)), Turn(Folder("A", 3))));
        var songs = await Next(svc);
        Assert.Equal(2, songs!.Count);
        Assert.Contains("the rest plays", said);
        var log = File.ReadAllText(svc.Log.CurrentFile);
        Assert.Contains("the folder “Gone” can’t be read now", log);
        Assert.Contains("no songs in the folder “Empty”", log);
    }

    [Fact]
    public async Task One_line_each_time_a_folder_that_cannot_be_read_gives_its_turn_to_the_next_line()
    {
        var svc = Service();
        var gone = Path.Combine(_dir.Path, "Gone");
        svc.Events.Add(Event(ScheduleMix.Turn, Turn(gone), Turn(Folder("A", 3)), Song("prayer")));
        Assert.StartsWith("A", (await Next(svc))!.Single());
        Assert.Equal("prayer", (await Next(svc))!.Single());
        svc.Events.Clear();
        svc.Events.Add(Event(ScheduleMix.Turn, Turn(gone), Turn(gone)));
        Assert.Null(await Next(svc));                                          // (none can be read: it ends, nothing plays)
        svc.Events.Clear();
        svc.Events.Add(Event(ScheduleMix.All, Turn(gone)));
        Assert.Null(await Next(svc));
    }

    [Fact]
    public async Task Skipping_one_of_two_same_jingles_skips_only_that_one()
    {
        var svc = Service();
        var ev = Event(ScheduleMix.All, Song("jingle"), Turn(Folder("A", 5)), Song("jingle"));
        svc.Events.Add(ev);
        await svc.RefreshRotationAsync(ev);
        var plan = SchedulePlan.Songs(ev);
        Assert.Equal(3, plan.Select(p => p.Key).Distinct().Count());
        string key = ScheduledEvent.Key(_now, _now.TimeOfDay);
        Assert.Equal("“jingle” skipped at 09:00", svc.SkipSong(ev, key, plan[2].Key));
        Assert.EndsWith("it comes another time", svc.SkipSong(ev, key, plan[1].Key));
        Assert.Equal(new[] { "jingle" }, await Next(svc));
        Assert.Empty(ev.Songs[1].Turn!.Rot!.Played);                          // (skipped: not counted)
    }

    [Fact]
    public async Task Another_song_takes_the_place_of_one_but_never_one_that_another_line_plays()
    {
        var svc = Service();
        var a = Folder("A", 4);
        var ev = Event(ScheduleMix.All, Turn(a), Turn(a), Song("jingle"));
        svc.Events.Add(ev);
        await svc.RefreshRotationAsync(ev);
        for (int i = 0; i < 20; i++)
        {
            var plan = SchedulePlan.Songs(ev);
            Assert.Contains("→", await svc.SwapAsync(ev, plan[1].Key));
            var now = SchedulePlan.Songs(ev);
            Assert.Equal(plan[0].Title, now[0].Title);
            Assert.NotEqual(plan[1].Title, now[1].Title);
            Assert.NotEqual(now[0].Title, now[1].Title);
        }
        Assert.Contains("no longer", await svc.SwapAsync(ev, @"C:\x\jingle.mp3"));
    }

    [Fact]
    public async Task Saving_keeps_the_round_of_a_folder_that_stays_also_when_its_line_moves()
    {
        var svc = Service();
        string a = Folder("A", 6), b = Folder("B", 6), c = Folder("C", 6);
        var ev = Event(ScheduleMix.Turn, Turn(a, 2), Turn(b, 2));
        svc.Events.Add(ev);
        await Next(svc);
        await Next(svc);
        await Next(svc);
        Assert.Equal(1, ev.NextLine);
        var played = ev.Songs[0].Turn!.Rot!.Played.ToList();
        Assert.Equal(4, played.Count);

        var edited = ev.Clone();
        edited.Songs = new() { Turn(c), edited.Songs[1], edited.Songs[0], Turn(a, 3) };
        edited.Songs[2].Turn!.Rot = null;                                     // (what the editor holds may be old)
        svc.Upsert(edited, ev);
        Assert.Same(ev, svc.Events.Single());
        Assert.Equal(played, ev.Songs[2].Turn!.Rot!.Played);
        Assert.Equal(played, ev.Songs[3].Turn!.Rot!.Played);                  // (the folder a second time: what has played counts for it too)
        Assert.Equal(1, ev.NextLine);                                         // (B was next, and still is)
        Assert.NotSame(edited.Songs[2], ev.Songs[2]);
    }

    [Fact]
    public async Task A_folder_schedule_of_an_earlier_version_goes_on_as_it_was()
    {
        var folder = Folder("Bhajans", 5);
        var json = System.Text.Json.JsonSerializer.Serialize(folder);
        File.WriteAllText(_dir.File("schedule.json"), $$"""
            [{ "Name": "Bhajans in turn", "Enabled": true, "Source": "Folder", "Songs": [{ "Path": "C:\\x\\old.mp3", "Name": "old" }], "Folder": {{json}},
               "Limit": "count", "PerRun": 3, "Minutes": 10, "Order": "name",
               "Rot": { "Played": ["Bhajans 1.mp3"], "Next": ["Bhajans 2.mp3", "Bhajans 3.mp3", "Bhajans 4.mp3"], "Last": ["Bhajans 1.mp3"], "Round": 2, "Total": 5, "Long": 0, "Len": {} },
               "Times": [{ "At": "09:00:00" }], "Repeat": "Daily", "Days": "All", "Start": "Cut", "After": "Resume",
               "SongSkips": { "2026-12-07 09:00:00": ["Bhajans 3.mp3"] } }]
            """);
        var svc = Service();
        var ev = Assert.Single(svc.Events);
        Assert.Equal(ScheduleSource.Songs, ev.Source);
        var line = Assert.Single(ev.Songs);
        Assert.Equal(folder, line.Path);
        Assert.Equal((3, "name", 2), (line.Turn!.PerRun, line.Turn.Order, line.Turn.Rot!.Round));
        Assert.Equal(new[] { "Bhajans 2", "Bhajans 4" }, await Next(svc));     // (its next songs, without the one skipped beforehand)

        // saved as it is now, and the same when it is read again
        var again = Service();
        Assert.DoesNotContain("\"Folder\"", File.ReadAllText(_dir.File("schedule.json")));
        Assert.Equal(line.Turn.Rot.Played, again.Events.Single().Songs[0].Turn!.Rot!.Played);
        Assert.Equal(3, again.Events.Single().Songs[0].Turn!.PerRun);
    }

    [Fact]
    public void The_running_order_in_words()
    {
        var svc = Service();
        var ev = Event(ScheduleMix.All, Song("jingle"), Turn(@"C:\Music\Telugu"), new ScheduleSong { Path = @"C:\Music\Hindi", Turn = new FolderTurn { Limit = "time", Minutes = 10 } }, Song("end"));
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal("4 lines: jingle · 1 song from “Telugu” · songs for 10 min from “Hindi” + 1 more", svc.SongsWords(ev));
        ev.Mix = ScheduleMix.Turn;
        Assert.StartsWith("4 lines, one each time in turn: ", svc.SongsWords(ev));
        Assert.Contains("Next line: jingle.", svc.Describe(ev, _now));
        Assert.Equal("2 songs at random from “A”", svc.SongsWords(Event(ScheduleMix.All, Turn(@"C:\Music\A", 2))));
        Assert.Null(SchedulerService.Check(ev));
        Assert.Equal("Choose the folder", SchedulerService.Check(Event(ScheduleMix.All, Turn("Telugu"))));
        Assert.Equal("Add at least one song or folder", SchedulerService.Check(Event(ScheduleMix.All)));
    }

    [Fact]
    public async Task The_next_songs_of_every_network_folder_are_copied_here_and_play_without_it()
    {
        string nas = Folder("Nas", 0), a = Path.Combine(nas, "A"), b = Path.Combine(nas, "B");
        foreach (var f in new[] { a, b })
        {
            Directory.CreateDirectory(f);
            for (int i = 1; i <= 4; i++) File.WriteAllBytes(Path.Combine(f, $"{i}.mp3"), new byte[32]);
        }
        var svc = Service(p => p.StartsWith(nas, StringComparison.OrdinalIgnoreCase));
        var ev = Event(ScheduleMix.All, Turn(a), Turn(b, 2));
        svc.Events.Add(ev);
        await svc.RefreshRotationAsync(ev);
        var r = await svc.Copies.SyncAsync(() => svc.Events.ToList());
        Assert.Equal(3, r.Copied);
        Directory.Move(nas, nas + " off");
        var songs = await svc.ResolveAsync(svc.Tick(_now).Single());
        Assert.Equal(3, songs!.Count);
        Assert.All(songs, s => Assert.True(File.Exists(s.Path)));
    }

    [Fact]
    public async Task A_scheduled_playlist_plays_its_folder_rows_too()
    {
        var folder = Path.Combine(_dir.Path, "A");
        Directory.CreateDirectory(folder);
        for (int i = 1; i <= 5; i++) TestAudio.Tone(folder, $"a{i}.wav", 400, 0.2);
        var song = TestAudio.Tone(_dir, "one.wav", 400, 0.2);
        var list = _dir.File("list.m3u8");
        M3uPlaylist.Write(list, new[] { (FolderLine.Make(folder, new FolderEntryOptions { N = 2 }), "A", TimeSpan.Zero), (song, "one", TimeSpan.Zero) });
        using var engine = new PlayerEngine();
        var playlist = new PlaylistController(engine, new AppSettings(), new InlineSyncContext()) { Folders = new FolderQueue(_dir.File("rounds.json")) };
        var tried = await playlist.ReadTracksAsync(new[] { list }, count: false);
        Assert.Equal(3, tried.Count);
        Assert.Equal(song, tried[2].Path);
        Assert.Equal(0, playlist.Folders.Info(folder, new FolderEntryOptions()).Played);
        await playlist.ReadTracksAsync(new[] { list });
        Assert.Equal(2, playlist.Folders.Info(folder, new FolderEntryOptions()).Played);
    }
}
