using Microsoft.Data.Sqlite;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer.Core.Tests;

/// <summary>Builders shared by the library, scheduler and runner tests.</summary>
internal static class Fx
{
    public static readonly DateTime Mon = new(2026, 12, 7);     // a Monday

    /// <summary>A valid mono 16-bit WAV of any length. The data part is never written (sparse), so a 10-minute "song" costs nothing.</summary>
    public static string SilentWav(string folder, string name, double seconds, int rate = 8000)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        int dataLen = (int)(seconds * rate * 2);
        using var fs = new FileStream(path, FileMode.Create);
        using (var w = new BinaryWriter(fs, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8); w.Write(36 + dataLen); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(dataLen);
        }
        fs.SetLength(44 + dataLen);
        return path;
    }

    /// <summary>A library with <paramref name="songs"/> songs "ArtistN - Song N.wav" in one category.</summary>
    public static async Task<(LibraryService Lib, Category Cat, List<LibraryTrack> Tracks)> Library(
        TempDir dir, int songs, double seconds = 600, string category = "Gold", string artist = "Artist")
    {
        var music = Path.Combine(dir.Path, "music-" + category);
        for (int i = 1; i <= songs; i++) SilentWav(music, $"{artist}{i} - Song {i}.wav", seconds);
        var lib = new LibraryService(dir.File("lib.db"));
        var cat = lib.AddCategory(category, TrackKind.Song);
        await lib.ScanAsync(new[] { music }, new ImportOptions { Kind = TrackKind.Song, CategoryId = cat.Id });
        return (lib, cat, lib.Search(new LibraryQuery { CategoryId = cat.Id }).OrderBy(t => t.Path).ToList());
    }

    public static ClockSlot Song(int categoryId = 0, int backup = 0)
        => new() { Type = SlotType.FromCategory, Kind = TrackKind.Song, CategoryId = categoryId, BackupCategoryId = backup };

    public static Clock MakeClock(string name, bool fill, params ClockSlot[] slots)
    {
        var c = new Clock { Name = name, FillHour = fill };
        c.Slots.AddRange(slots);
        return c;
    }

    public static ProgramData Program(Clock clock, params int[] hours)
    {
        var pd = new ProgramData();
        pd.Clocks.Add(clock);
        foreach (var h in hours) pd.Schedule.Set(ProgramSchedule.DayIndex(Mon.DayOfWeek), h, clock.Id);
        return pd;
    }

    public static AutoScheduler Scheduler(LibraryService lib, ProgramData pd, double overlap = 0)
        => new(lib, pd, new Random(7), overlap);
}

public class LibraryV2Tests
{
    [Fact]
    public async Task Import_by_subfolder_creates_categories_and_counts_them()
    {
        using var dir = new TempDir();
        var music = Path.Combine(dir.Path, "music");
        Fx.SilentWav(Path.Combine(music, "Gold"), "A - One.wav", 60);
        Fx.SilentWav(Path.Combine(music, "Gold"), "B - Two.wav", 120);
        Fx.SilentWav(Path.Combine(music, "New"), "C - Three.wav", 30);

        var lib = new LibraryService(dir.File("lib.db"));
        await lib.ScanAsync(new[] { music }, new ImportOptions { By = CategorizeBy.SubfolderName });

        var cats = lib.GetCategories(TrackKind.Song);
        Assert.Equal(new[] { "Gold", "New" }, cats.Select(c => c.Name).OrderBy(n => n));
        var gold = cats.Single(c => c.Name == "Gold");
        var stats = lib.GetCategoryStats().Single(s => s.CategoryId == gold.Id);
        Assert.Equal(2, stats.Count);
        Assert.Equal(180, stats.TotalSeconds, 1);
    }

    [Fact]
    public async Task Query_filters_by_kind_category_bookmark_and_enabled()
    {
        using var dir = new TempDir();
        var (lib, gold, tracks) = await Fx.Library(dir, 4, 60);
        var ids = lib.AddCategory("Station IDs", TrackKind.Jingle);

        lib.MassUpdate(new[] { tracks[0].Path }, new TrackPatch { Kind = TrackKind.Jingle, CategoryId = ids.Id });
        lib.MassUpdate(new[] { tracks[1].Path }, new TrackPatch { Bookmarked = true });
        lib.MassUpdate(new[] { tracks[2].Path }, new TrackPatch { Enabled = false });

        Assert.Single(lib.Search(new LibraryQuery { Kind = TrackKind.Jingle }));
        Assert.Equal(3, lib.Search(new LibraryQuery { Kind = TrackKind.Song }).Count);
        Assert.Equal(3, lib.Search(new LibraryQuery { CategoryId = gold.Id }).Count);
        Assert.Single(lib.Search(new LibraryQuery { OnlyBookmarked = true }));
        Assert.Equal(3, lib.Search(new LibraryQuery { IncludeDisabled = false }).Count);
        Assert.Equal(4, lib.Search(new LibraryQuery()).Count);

        // candidates for the scheduler never include the disabled track or other kinds
        var cand = lib.GetCandidates(TrackKind.Song, gold.Id);
        Assert.Equal(2, cand.Count);
        Assert.DoesNotContain(cand, t => t.Path == tracks[2].Path);
    }

    [Fact]
    public async Task Scheduling_properties_survive_a_round_trip_and_a_rescan()
    {
        using var dir = new TempDir();
        var (lib, gold, tracks) = await Fx.Library(dir, 2, 60);
        var path = tracks[0].Path;

        var t = lib.Get(path)!;
        t.RepeatHours = 3; t.RepeatDays = 2; t.Comment = "morning only";
        t.AvailableFrom = new DateTime(2026, 12, 1); t.AvailableTo = new DateTime(2026, 12, 31);
        t.Blocks.Add(new TimeBlock { Days = DayFlags.Weekdays, FromHour = 22, ToHour = 6 });
        t.Enabled = false; t.Bookmarked = true;
        lib.Update(t);

        void Check()
        {
            var r = lib.Get(path)!;
            Assert.Equal(3, r.RepeatHours);
            Assert.Equal(2, r.RepeatDays);
            Assert.Equal("morning only", r.Comment);
            Assert.Equal(new DateTime(2026, 12, 1), r.AvailableFrom);
            Assert.Equal(new DateTime(2026, 12, 31), r.AvailableTo);
            Assert.False(r.Enabled);
            Assert.True(r.Bookmarked);
            Assert.Equal(gold.Id, r.CategoryId);
            Assert.True(r.IsBlockedAt(Fx.Mon.AddHours(23)));            // Monday 23:00
            Assert.True(r.IsBlockedAt(Fx.Mon.AddDays(1).AddHours(3)));  // Tuesday 03:00 (wraps past midnight)
            Assert.False(r.IsBlockedAt(Fx.Mon.AddDays(5).AddHours(23)));// Saturday is not covered
            Assert.False(r.IsBlockedAt(Fx.Mon.AddHours(12)));
            Assert.True(r.IsAvailableOn(new DateTime(2026, 12, 15)));
            Assert.False(r.IsAvailableOn(new DateTime(2027, 1, 2)));
        }
        Check();

        // the file changes on disk: tags are re-read, the user's scheduling settings stay
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(10));
        await lib.ScanAsync(new[] { Path.GetDirectoryName(path)! }, new ImportOptions { Kind = TrackKind.Song, CategoryId = gold.Id });
        Check();
    }

    [Fact]
    public async Task Played_tracks_are_counted_and_logged_with_their_artist()
    {
        using var dir = new TempDir();
        var (lib, _, tracks) = await Fx.Library(dir, 2, 60);
        var at = new DateTime(2026, 12, 7, 9, 30, 0);
        lib.RecordPlayed(tracks[0].Path, at);
        lib.RecordPlayed(tracks[0].Path, at.AddHours(2));
        lib.RecordPlayed(tracks[1].Path, at.AddHours(1));

        var t = lib.Get(tracks[0].Path)!;
        Assert.Equal(2, t.PlayCount);
        Assert.Equal(at.AddHours(2), t.LastPlayed);

        var plays = lib.GetPlays(at.AddMinutes(-1), at.AddHours(3));
        Assert.Equal(3, plays.Count);
        Assert.True(plays.Zip(plays.Skip(1), (a, b) => a.PlayedAt <= b.PlayedAt).All(x => x));   // oldest first
        Assert.Equal(tracks[1].Artist, plays[1].Artist);
        Assert.Empty(lib.GetPlays(at.AddHours(5), at.AddHours(6)));
    }

    [Fact]
    public async Task Linked_artists_are_symmetric()
    {
        using var dir = new TempDir();
        var (lib, _, _) = await Fx.Library(dir, 1, 60);
        lib.LinkArtists("Lata", "Rafi");
        var links = lib.GetAllLinks();
        Assert.Contains("Rafi", links["Lata"]);
        Assert.Contains("Lata", links["Rafi"]);
        lib.SetLinkedArtists("Lata", Array.Empty<string>());
        Assert.Empty(lib.GetLinkedArtists("Lata"));
    }

    [Fact]
    public void An_old_v1_database_is_upgraded_in_place()
    {
        using var dir = new TempDir();
        var db = dir.File("old.db");
        using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE tracks (path TEXT PRIMARY KEY, title TEXT NOT NULL, artist TEXT NOT NULL, album TEXT NOT NULL,
                    genre TEXT NOT NULL, year INTEGER NOT NULL, duration_ms INTEGER NOT NULL, mtime INTEGER NOT NULL,
                    added INTEGER NOT NULL, last_played INTEGER NOT NULL DEFAULT 0, play_count INTEGER NOT NULL DEFAULT 0);
                INSERT INTO tracks VALUES ('C:\old\a.mp3','Title','Artist','','',2000,180000,1,1,0,3);
                """;
            cmd.ExecuteNonQuery();
        }

        var lib = new LibraryService(db);
        Assert.Equal(1, lib.Count());
        var t = lib.Get(@"C:\old\a.mp3")!;
        Assert.True(t.Enabled);
        Assert.Equal(TrackKind.Song, t.Kind);
        Assert.Equal(0, t.CategoryId);
        Assert.Equal(3, t.PlayCount);
        Assert.Equal(180, t.Duration.TotalSeconds, 1);
        Assert.InRange(t.ShuffleKey, 0.0, 1.0);
    }
}

public class AutoSchedulerTests
{
    private static readonly DateTime Mon = Fx.Mon;

    [Fact]
    public async Task A_fill_hour_clock_runs_the_hour_full_back_to_back()
    {
        using var dir = new TempDir();
        var (lib, gold, _) = await Fx.Library(dir, 8, 600);
        var pd = Fx.Program(Fx.MakeClock("Music", true, Fx.Song(gold.Id)), 10);

        var log = Fx.Scheduler(lib, pd).CreateDay(Mon, 10);

        Assert.Equal(6, log.Entries.Count);
        Assert.Equal(Mon.AddHours(10), log.Entries[0].PlannedStart);
        for (int i = 1; i < log.Entries.Count; i++)
            Assert.Equal(log.Entries[i - 1].PlannedEnd, log.Entries[i].PlannedStart);
        Assert.Equal(Mon.AddHours(11), log.Entries[^1].PlannedEnd);
        Assert.Equal(6, log.Entries.Select(e => e.Path).Distinct().Count());
        Assert.All(log.Entries, e => Assert.Equal("Gold", e.Category));
        Assert.DoesNotContain(log.Problems, p => p.Contains("relax"));
        Assert.Empty(log.Problems);                                               // (hours without a clock are left empty on purpose)
        Assert.Equal("11:00 to 24:00  no clock", log.Creation[^1]);
    }

    [Fact]
    public async Task Artists_are_kept_apart_by_the_separation_time()
    {
        using var dir = new TempDir();
        var a = await Fx.Library(dir, 3, 600, "Gold", "Alpha");
        // second batch by another artist into the same category
        var music = Path.Combine(dir.Path, "music-B");
        for (int i = 1; i <= 3; i++) Fx.SilentWav(music, $"Beta{i} - Song {i}.wav", 600);
        await a.Lib.ScanAsync(new[] { music }, new ImportOptions { Kind = TrackKind.Song, CategoryId = a.Cat.Id });
        // make the artist names identical within each batch
        foreach (var t in a.Lib.Search(new LibraryQuery()))
        {
            t.Artist = t.Path.Contains("Alpha") ? "Alpha" : "Beta";
            a.Lib.Update(t);
        }

        var pd = Fx.Program(Fx.MakeClock("Mix", false, Fx.Song(a.Cat.Id), Fx.Song(a.Cat.Id), Fx.Song(a.Cat.Id), Fx.Song(a.Cat.Id)), 10);
        pd.Settings.ArtistSeparationMinutes = 15;

        var log = Fx.Scheduler(a.Lib, pd).CreateDay(Mon, 10);
        var artists = log.Entries.Where(e => e.Hour == 10).Select(e => e.Artist).ToList();
        Assert.Equal(4, artists.Count);
        for (int i = 1; i < artists.Count; i++) Assert.NotEqual(artists[i - 1], artists[i]);
        Assert.DoesNotContain(log.Problems, p => p.Contains("relax"));

        // with a longer separation than the songs allow, the scheduler relaxes it and says so
        pd.Settings.ArtistSeparationMinutes = 45;
        var relaxed = Fx.Scheduler(a.Lib, pd).CreateDay(Mon, 10);
        Assert.Equal(4, relaxed.Entries.Count(e => e.Hour == 10));
        Assert.Contains(relaxed.Entries, e => e.Relaxed);
        Assert.Contains(relaxed.Problems, p => p.Contains("artist separation"));
    }

    [Fact]
    public async Task Max_same_in_a_row_keeps_a_category_from_clumping()
    {
        using var dir = new TempDir();
        var gold = await Fx.Library(dir, 6, 600, "Gold", "G");
        var newCat = gold.Lib.AddCategory("New", TrackKind.Song);
        var music = Path.Combine(dir.Path, "music-New");
        for (int i = 1; i <= 6; i++) Fx.SilentWav(music, $"N{i} - Hit {i}.wav", 600);
        await gold.Lib.ScanAsync(new[] { music }, new ImportOptions { Kind = TrackKind.Song, CategoryId = newCat.Id });

        var clock = Fx.MakeClock("Mix", false, Enumerable.Range(0, 6).Select(_ => Fx.Song(0)).ToArray());
        clock.Rules.Add(new ClockRule { Type = RuleType.MaxSameInARow, CategoryId = gold.Cat.Id, Count = 1 });
        var pd = Fx.Program(clock, 10);
        pd.Settings.ArtistSeparationMinutes = 0;

        var log = Fx.Scheduler(gold.Lib, pd).CreateDay(Mon, 10);
        var cats = log.Entries.Where(e => e.Hour == 10).Select(e => e.Category).ToList();
        Assert.Equal(6, cats.Count);
        for (int i = 1; i < cats.Count; i++)
            Assert.False(cats[i] == "Gold" && cats[i - 1] == "Gold", $"two Gold songs in a row at {i}: {string.Join(",", cats)}");
        Assert.DoesNotContain(log.Problems, p => p.Contains("relax"));
    }

    [Fact]
    public async Task A_never_after_rule_that_cannot_be_met_is_relaxed_and_reported()
    {
        using var dir = new TempDir();
        var gold = await Fx.Library(dir, 3, 600, "Gold", "G");
        var newCat = gold.Lib.AddCategory("New", TrackKind.Song);
        var music = Path.Combine(dir.Path, "music-New");
        for (int i = 1; i <= 3; i++) Fx.SilentWav(music, $"N{i} - Hit {i}.wav", 600);
        await gold.Lib.ScanAsync(new[] { music }, new ImportOptions { Kind = TrackKind.Song, CategoryId = newCat.Id });

        var clock = Fx.MakeClock("Fixed order", false, Fx.Song(gold.Cat.Id), Fx.Song(newCat.Id));
        clock.Rules.Add(new ClockRule { Type = RuleType.NeverAfter, CategoryId = newCat.Id, OtherCategoryId = gold.Cat.Id });
        var pd = Fx.Program(clock, 10);

        var log = Fx.Scheduler(gold.Lib, pd).CreateDay(Mon, 10);
        var hour = log.Entries.Where(e => e.Hour == 10).ToList();
        Assert.Equal(2, hour.Count);
        Assert.False(hour[0].Relaxed);
        Assert.True(hour[1].Relaxed);
        Assert.Contains(log.Problems, p => p.Contains("category rules"));
    }

    [Fact]
    public async Task The_backup_category_is_used_when_the_main_one_is_empty()
    {
        using var dir = new TempDir();
        var (lib, gold, _) = await Fx.Library(dir, 3, 600);
        var empty = lib.AddCategory("Empty", TrackKind.Song);
        var pd = Fx.Program(Fx.MakeClock("Backup", false, Fx.Song(empty.Id, backup: gold.Id)), 10);

        var log = Fx.Scheduler(lib, pd).CreateDay(Mon, 10);
        var e = Assert.Single(log.Entries);
        Assert.Equal("Gold", e.Category);
        Assert.Contains(log.Problems, p => p.Contains("backup category"));

        // without a backup the slot stays empty and is reported
        var pd2 = Fx.Program(Fx.MakeClock("No backup", false, Fx.Song(empty.Id)), 10);
        var log2 = Fx.Scheduler(lib, pd2).CreateDay(Mon, 10);
        Assert.Empty(log2.Entries);
        Assert.Contains(log2.Problems, p => p.Contains("no track could be found"));
    }

    [Fact]
    public async Task Blocked_expired_future_and_disabled_tracks_are_never_scheduled()
    {
        using var dir = new TempDir();
        var (lib, gold, tracks) = await Fx.Library(dir, 10, 600);

        void Edit(int i, Action<LibraryTrack> change) { var t = lib.Get(tracks[i].Path)!; change(t); lib.Update(t); }
        Edit(0, t => t.Blocks.Add(new TimeBlock { Days = DayFlags.All, FromHour = 10, ToHour = 11 }));
        Edit(1, t => t.AvailableTo = Mon.AddDays(-1));
        Edit(2, t => t.AvailableFrom = Mon.AddDays(1));
        Edit(3, t => t.Enabled = false);

        var pd = Fx.Program(Fx.MakeClock("Music", true, Fx.Song(gold.Id)), 10);
        var log = Fx.Scheduler(lib, pd).CreateDay(Mon, 10);

        var used = log.Entries.Where(e => e.Hour == 10).Select(e => e.Path).ToList();
        Assert.Equal(6, used.Count);
        for (int i = 0; i < 4; i++) Assert.DoesNotContain(tracks[i].Path, used);
    }

    [Fact]
    public async Task A_track_played_ten_minutes_before_is_not_scheduled_again_straight_away()
    {
        using var dir = new TempDir();
        var (lib, gold, tracks) = await Fx.Library(dir, 3, 600);
        lib.RecordPlayed(tracks[0].Path, Mon.AddHours(9).AddMinutes(55));
        var pd = Fx.Program(Fx.MakeClock("Two", false, Fx.Song(gold.Id), Fx.Song(gold.Id)), 10);

        var log = Fx.Scheduler(lib, pd).CreateDay(Mon, 10);
        Assert.Equal(2, log.Entries.Count(e => e.Hour == 10));
        Assert.DoesNotContain(log.Entries, e => e.Path == tracks[0].Path);
    }

    [Fact]
    public async Task Next_day_same_time_separation_is_the_first_rule_to_give_way()
    {
        using var dir = new TempDir();
        var (lib, gold, tracks) = await Fx.Library(dir, 3, 600);
        var x = tracks[0];
        lib.RecordPlayed(x.Path, Mon.AddDays(-1).AddHours(10).AddMinutes(5));     // yesterday 10:05
        var pd = Fx.Program(Fx.MakeClock("Three", false, Fx.Song(gold.Id), Fx.Song(gold.Id), Fx.Song(gold.Id)), 10);

        var log = Fx.Scheduler(lib, pd).CreateDay(Mon, 10);
        var hour = log.Entries.Where(e => e.Hour == 10).ToList();
        Assert.Equal(3, hour.Count);
        Assert.DoesNotContain(hour.Take(2), e => e.Path == x.Path);       // 10:00 and 10:10 are inside yesterday's 10:05 window
        Assert.Equal(x.Path, hour[2].Path);                               // 10:20 only works by relaxing that rule
        Assert.True(hour[2].Relaxed);
        Assert.Contains(log.Problems, p => p.Contains("next-day"));
    }

    [Fact]
    public async Task Specific_tracks_and_playlists_play_exactly_as_listed()
    {
        using var dir = new TempDir();
        var (lib, _, tracks) = await Fx.Library(dir, 3, 120);
        var m3u = dir.File("news.m3u");
        File.WriteAllLines(m3u, new[] { tracks[1].Path, tracks[2].Path });

        var clock = Fx.MakeClock("News", false,
            new ClockSlot { Type = SlotType.SpecificTrack, Path = tracks[0].Path },
            new ClockSlot { Type = SlotType.Playlist, Path = m3u });
        var log = Fx.Scheduler(lib, Fx.Program(clock, 10)).CreateDay(Mon, 10);

        Assert.Equal(new[] { tracks[0].Path, tracks[1].Path, tracks[2].Path }, log.Entries.Where(e => e.Hour == 10).Select(e => e.Path));

        // a missing file is reported, not silently dropped
        clock.Slots.Add(new ClockSlot { Type = SlotType.SpecificTrack, Path = dir.File("gone.wav") });
        var log2 = Fx.Scheduler(lib, Fx.Program(clock, 10)).CreateDay(Mon, 10);
        Assert.Contains(log2.Problems, p => p.Contains("file not found"));
    }

    [Fact]
    public async Task A_clock_that_ends_early_leaves_a_reported_gap_and_the_next_hour_starts_on_the_hour()
    {
        using var dir = new TempDir();
        var (lib, gold, _) = await Fx.Library(dir, 10, 600);
        var early = Fx.MakeClock("Short", false, Fx.Song(gold.Id), Fx.Song(gold.Id));
        var full = Fx.MakeClock("Full", true, Fx.Song(gold.Id));
        var pd = new ProgramData();
        pd.Clocks.AddRange(new[] { early, full });
        int day = ProgramSchedule.DayIndex(Mon.DayOfWeek);
        pd.Schedule.Set(day, 10, early.Id);
        pd.Schedule.Set(day, 11, full.Id);

        var log = Fx.Scheduler(lib, pd).CreateDay(Mon, 10);
        Assert.Equal(Mon.AddHours(11), log.Entries.First(e => e.Hour == 11).PlannedStart);
        Assert.Contains(log.Problems, p => p.Contains("nothing is scheduled"));
    }

    [Fact]
    public async Task Re_creating_from_an_hour_keeps_the_earlier_part_of_the_day()
    {
        using var dir = new TempDir();
        var (lib, gold, _) = await Fx.Library(dir, 16, 600);
        var pd = Fx.Program(Fx.MakeClock("Music", true, Fx.Song(gold.Id)), 10, 11);

        var first = Fx.Scheduler(lib, pd).CreateDay(Mon, 10);
        var again = Fx.Scheduler(lib, pd).CreateDay(Mon, 11, keepBefore: first);

        var h10a = first.Entries.Where(e => e.Hour == 10).Select(e => e.Path).ToList();
        var h10b = again.Entries.Where(e => e.Hour == 10).Select(e => e.Path).ToList();
        Assert.Equal(h10a, h10b);
        var h11 = again.Entries.Where(e => e.Hour == 11).ToList();
        Assert.Equal(6, h11.Count);
        Assert.Equal(Mon.AddHours(11), h11[0].PlannedStart);
        Assert.Empty(h11.Select(e => e.Path).Intersect(h10b));       // kept tracks count as just played
        Assert.Equal(12, again.Entries.Select(e => e.Seq).Distinct().Count());
    }
}

public class ProgramDataTests
{
    [Fact]
    public void Date_overrides_beat_the_weekly_grid_and_removed_clocks_disappear()
    {
        var a = new Clock { Name = "A" };
        var b = new Clock { Name = "B" };
        var pd = new ProgramData();
        pd.Clocks.AddRange(new[] { a, b });
        int mon = ProgramSchedule.DayIndex(DayOfWeek.Monday);
        pd.Schedule.Set(mon, 9, a.Id);
        var day = Fx.Mon;                                  // Monday
        pd.Schedule.Overrides.Add(new DateOverride { Date = day, FromHour = 9, ToHour = 11, ClockId = b.Id });

        Assert.Same(b, pd.ClockFor(day, 9));               // override
        Assert.Null(pd.ClockFor(day, 11));                 // outside the override and nothing weekly there
        Assert.Same(a, pd.ClockFor(day.AddDays(7), 9));    // next Monday uses the weekly grid

        pd.Schedule.Overrides.Add(new DateOverride { Date = day, FromHour = 9, ToHour = 10, ClockId = null });
        Assert.Null(pd.ClockFor(day, 9));                  // a later "no programming" override wins

        pd.Schedule.RemoveClock(a.Id);
        Assert.Null(pd.ClockFor(day.AddDays(7), 9));
        Assert.Equal(0, pd.Schedule.Weekly.Count(x => x == a.Id));
    }

    [Fact]
    public void Validate_explains_what_is_wrong_with_a_clock()
    {
        var pd = new ProgramData();
        var clock = new Clock();
        Assert.Contains("The clock has no lines.", pd.Validate(clock, _ => ""));

        clock.Slots.Add(new ClockSlot { Type = SlotType.FromArtist });
        clock.Slots.Add(new ClockSlot { Type = SlotType.SpecificTrack, Path = @"C:\nope.mp3" });
        clock.Rules.Add(new ClockRule { Type = RuleType.NeverAfter, CategoryId = 1 });
        var problems = pd.Validate(clock, id => "Cat" + id);
        Assert.Contains(problems, p => p.Contains("no artist chosen"));
        Assert.Contains(problems, p => p.Contains("file not found"));
        Assert.Contains(problems, p => p.Contains("needs two categories"));
    }

    [Fact]
    public void Program_and_day_logs_are_saved_and_loaded()
    {
        using var dir = new TempDir();
        var store = new ProgramStore(dir.File("program.json"));
        var clock = new Clock { Name = "Morning", Color = "#112233" };
        clock.Slots.Add(new ClockSlot { Type = SlotType.FromArtist, Artist = "Lata", BackupCategoryId = 4 });
        clock.Rules.Add(new ClockRule { Type = RuleType.MaxSameInARow, CategoryId = 2, Count = 2 });
        store.Data.Clocks.Add(clock);
        store.Data.Schedule.Set(0, 6, clock.Id);
        store.Data.Settings.TopUpMinutes = 33;
        store.Save();

        var loaded = new ProgramStore(dir.File("program.json")).Data;
        Assert.Equal(33, loaded.Settings.TopUpMinutes);
        var c = Assert.Single(loaded.Clocks);
        Assert.Equal("Morning", c.Name);
        Assert.Equal("Lata", c.Slots[0].Artist);
        Assert.Equal(4, c.Slots[0].BackupCategoryId);
        Assert.Equal(2, c.Rules[0].Count);
        Assert.Equal(c.Id, loaded.Schedule.Get(0, 6));
        Assert.Equal(7 * 24, loaded.Schedule.Weekly.Length);

        var logs = new DayLogStore(dir.File("logs"));
        var log = new DayLog { Date = Fx.Mon, CreatedAt = DateTime.Now };
        log.Entries.Add(new LogEntry { Seq = 1, PlannedStart = Fx.Mon.AddHours(10), Title = "T", Artist = "A", DurationSeconds = 100, Path = "x.mp3" });
        log.Problems.Add("p");
        logs.Save(log);
        logs.Save(new DayLog { Date = Fx.Mon.AddDays(-5) });

        Assert.True(logs.Exists(Fx.Mon));
        var back = logs.Load(Fx.Mon)!;
        Assert.Equal("A - T", back.Entries[0].DisplayName);
        Assert.Equal(Fx.Mon.AddHours(10).AddSeconds(100), back.Entries[0].PlannedEnd);
        Assert.Equal(2, logs.Dates().Count);
        Assert.Equal(1, logs.CleanUp(Fx.Mon.AddDays(-1)));
        Assert.False(logs.Exists(Fx.Mon.AddDays(-5)));
    }

    [Fact]
    public void DayLog_Written_TellsWhenALogWasMadeAgain()
    {
        using var dir = new TempDir();
        var logs = new DayLogStore(dir.File("logs"));
        Assert.Null(logs.Written(Fx.Mon));

        logs.Save(new DayLog { Date = Fx.Mon });
        var file = Assert.Single(Directory.GetFiles(dir.File("logs")));
        File.SetLastWriteTimeUtc(file, new DateTime(2026, 1, 5, 6, 0, 0, DateTimeKind.Utc));
        var first = logs.Written(Fx.Mon);
        Assert.Equal(new DateTime(2026, 1, 5, 6, 0, 0, DateTimeKind.Utc), first);

        logs.Save(new DayLog { Date = Fx.Mon });
        Assert.True(logs.Written(Fx.Mon) > first);
        Assert.Null(logs.Written(Fx.Mon.AddDays(1)));
    }
}

/// <summary>Auto mode against a real engine and playlist, with the clock supplied by the test.</summary>
public sealed class RunnerRig : IDisposable
{
    public readonly TempDir Dir = new();
    public readonly PlayerEngine Engine = new() { CrossfadeSeconds = 4 };
    public readonly PlaylistController Playlist;
    public readonly ProgramStore Program;
    public readonly DayLogStore Logs;
    public readonly LibraryService Lib;
    public readonly AutoProgramRunner Runner;
    public readonly List<string> Messages = new();

    public RunnerRig()
    {
        Playlist = new PlaylistController(Engine, new AppSettings { RepeatPlaylist = false }, new InlineSyncContext());
        Program = new ProgramStore(Dir.File("program.json"));
        Program.Data.Settings.TopUpMinutes = 10;
        Program.Data.Settings.GapActionMinutes = 5;
        Logs = new DayLogStore(Dir.File("logs"));
        Lib = new LibraryService(Dir.File("lib.db"));
        Runner = new AutoProgramRunner(Playlist, Engine, Program, Logs, Lib, new InlineSyncContext());
        Runner.Message += Messages.Add;
    }

    public string[] Songs(int n, double seconds = 180)
        => Enumerable.Range(1, n).Select(i => Fx.SilentWav(Dir.File("songs"), $"Artist{i} - Song {i}.wav", seconds)).ToArray();

    /// <summary>A day log whose entries follow each other with the crossfade overlap, starting at <paramref name="start"/>.</summary>
    public DayLog SaveLog(DateTime date, DateTime start, IReadOnlyList<string> paths, double seconds = 180)
    {
        var log = new DayLog { Date = date, CreatedAt = DateTime.Now };
        var t = start;
        for (int i = 0; i < paths.Count; i++)
        {
            log.Entries.Add(new LogEntry { Seq = i + 1, PlannedStart = t, Hour = t.Hour, Path = paths[i], Title = $"Song {i + 1}", Artist = $"Artist{i + 1}", DurationSeconds = seconds });
            t = t.AddSeconds(seconds - Engine.CrossfadeSeconds);
        }
        Logs.Save(log);
        return log;
    }

    public void Dispose() { Engine.Dispose(); Dir.Dispose(); }
}

public class AutoProgramRunnerTests
{
    private static readonly DateTime Ten = Fx.Mon.AddHours(10);

    [Fact]
    public void Auto_mode_queues_ahead_up_to_the_top_up_time_and_starts_playing()
    {
        using var rig = new RunnerRig();
        rig.SaveLog(Fx.Mon, Ten, rig.Songs(10));

        rig.Runner.Enable(Ten);

        Assert.Equal(4, rig.Playlist.Items.Count);            // 3 x 176 s is still under 10 minutes, the 4th reaches it
        Assert.Equal(4, rig.Runner.NextIndex);
        Assert.True(rig.Engine.IsPlaying);                    // the station was silent, so auto mode starts the first track
        Assert.Equal("Song 1", rig.Playlist.CurrentItem!.Title);
        Assert.Contains("queued", rig.Runner.Status);

        // nothing more is added while enough is queued
        rig.Runner.Tick(Ten.AddSeconds(5));
        Assert.Equal(4, rig.Playlist.Items.Count);
    }

    [Fact]
    public void An_entry_after_a_planned_gap_waits_for_its_time()
    {
        using var rig = new RunnerRig();
        var songs = rig.Songs(2);
        var log = new DayLog { Date = Fx.Mon, CreatedAt = DateTime.Now };
        log.Entries.Add(new LogEntry { Seq = 1, PlannedStart = Ten, Hour = 10, Path = songs[0], Title = "One", DurationSeconds = 180 });
        log.Entries.Add(new LogEntry { Seq = 2, PlannedStart = Ten.AddMinutes(30), Hour = 10, Path = songs[1], Title = "Two", DurationSeconds = 180 });
        rig.Logs.Save(log);

        rig.Runner.Enable(Ten);
        Assert.Single(rig.Playlist.Items);                    // the 10:30 entry follows a 27 minute gap: not queued yet
        Assert.Equal(1, rig.Runner.NextIndex);

        rig.Runner.Tick(Ten.AddMinutes(27).AddSeconds(10));   // the queued audio would end at about 10:30
        Assert.Equal(2, rig.Playlist.Items.Count);
        Assert.Equal(2, rig.Runner.NextIndex);
    }

    [Fact]
    public void Falling_far_behind_skips_stale_entries_to_catch_up()
    {
        using var rig = new RunnerRig();
        rig.SaveLog(Fx.Mon, Ten, rig.Songs(12));
        rig.Runner.Enable(Ten);
        Assert.Equal(4, rig.Runner.NextIndex);

        // 20 minutes later the audio queued at 10:00 still has not played (paused / stuck): the log has moved on
        rig.Runner.Tick(Ten.AddMinutes(20));

        Assert.True(rig.Runner.NextIndex > 4);
        Assert.Contains(rig.Messages, m => m.StartsWith("Skipped") && m.Contains("catch up"));
    }

    [Fact]
    public void Missing_files_are_skipped_with_a_message()
    {
        using var rig = new RunnerRig();
        var songs = rig.Songs(3);
        File.Delete(songs[1]);
        rig.SaveLog(Fx.Mon, Ten, songs);

        rig.Runner.Enable(Ten);

        Assert.Equal(2, rig.Playlist.Items.Count);
        Assert.Contains(rig.Messages, m => m.Contains("the file is missing"));
        Assert.Equal(3, rig.Runner.NextIndex);
    }

    [Fact]
    public void Switching_auto_mode_on_can_clear_what_was_queued_by_hand()
    {
        using var rig = new RunnerRig();
        var songs = rig.Songs(2);
        rig.Playlist.AddTracks(new[] { TrackInfo.Read(songs[0]) });
        rig.SaveLog(Fx.Mon, Ten, songs);

        rig.Runner.Enable(Ten, clearQueue: true);
        Assert.DoesNotContain(rig.Playlist.Items, i => !_log(rig).Contains(i.Path));
        Assert.Equal(2, rig.Playlist.Items.Count);            // exactly the two log entries
        static HashSet<string> _log(RunnerRig r) => r.Logs.Load(Fx.Mon)!.Entries.Select(e => e.Path).ToHashSet();
    }

    [Fact]
    public void At_the_end_of_the_day_the_next_days_log_is_followed()
    {
        using var rig = new RunnerRig();
        var songs = rig.Songs(4);
        var lateEvening = Fx.Mon.AddHours(23).AddMinutes(30);
        rig.SaveLog(Fx.Mon, lateEvening, songs.Take(2).ToArray());
        rig.SaveLog(Fx.Mon.AddDays(1), Fx.Mon.AddDays(1), songs.Skip(2).ToArray());

        rig.Runner.Enable(lateEvening);
        Assert.Equal(Fx.Mon, rig.Runner.Log!.Date);
        Assert.Equal(2, rig.Runner.NextIndex);

        rig.Runner.Tick(Fx.Mon.AddHours(23).AddMinutes(55));  // within the top-up time of midnight
        Assert.Equal(Fx.Mon.AddDays(1), rig.Runner.Log!.Date);
        Assert.Contains(rig.Playlist.Items, i => i.Path == songs[2]);
    }

    [Fact]
    public async Task A_missing_log_is_created_from_the_clocks_and_then_followed()
    {
        using var rig = new RunnerRig();
        var music = Path.Combine(rig.Dir.Path, "music");
        for (int i = 1; i <= 8; i++) Fx.SilentWav(music, $"Artist{i} - Song {i}.wav", 600);
        var cat = rig.Lib.AddCategory("Gold", TrackKind.Song);
        await rig.Lib.ScanAsync(new[] { music }, new ImportOptions { Kind = TrackKind.Song, CategoryId = cat.Id });
        var clock = Fx.MakeClock("Music", true, Fx.Song(cat.Id));
        rig.Program.Data.Clocks.Add(clock);
        rig.Program.Data.Schedule.Set(ProgramSchedule.DayIndex(Fx.Mon.DayOfWeek), 10, clock.Id);

        rig.Runner.Enable(Ten);
        await rig.Runner.Pending!;

        Assert.True(rig.Logs.Exists(Fx.Mon));
        Assert.NotNull(rig.Runner.Log);
        // 10-minute songs overlap by the 4 s crossfade, so six of them end at 59:36 and a seventh is needed to fill the hour
        Assert.Equal(7, rig.Runner.Log!.Entries.Count);
        Assert.NotEmpty(rig.Playlist.Items);
        Assert.True(rig.Engine.IsPlaying);

        rig.Runner.Disable();
        Assert.False(rig.Runner.Enabled);
    }

    [Fact]
    public void Playlist_ahead_time_and_trimming()
    {
        using var rig = new RunnerRig();
        var songs = rig.Songs(8, 100);
        rig.Playlist.AddTracks(songs.Select(TrackInfo.Read));
        // nothing playing: every item counts, each shortened by the 4 s crossfade
        Assert.Equal(8 * 96, rig.Playlist.AheadSeconds(), 1);

        foreach (var item in rig.Playlist.Items.Take(6)) item.IsPlayed = true;
        Assert.Equal(2 * 96, rig.Playlist.AheadSeconds(), 1);
        rig.Playlist.TrimPlayed(2);
        Assert.Equal(4, rig.Playlist.Items.Count);            // 2 played kept + 2 unplayed
    }
}
