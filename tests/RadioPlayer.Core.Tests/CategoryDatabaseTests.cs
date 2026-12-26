using Microsoft.Data.Sqlite;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer.Core.Tests;

/// <summary>Subcategories, folders that fill a category, and clock lines that choose from the database or from folders.</summary>
public class CategoryDatabaseTests
{
    /// <summary>music/Telugu/Old (3), music/Telugu/New (2), music/Hindi/Old (2), music/loose (1); every file a plain song, as a scan makes it.</summary>
    private static async Task<(LibraryService Lib, string Music)> Rig(TempDir dir)
    {
        var music = Path.Combine(dir.Path, "music");
        void Songs(string sub, string artist, int n) { for (int i = 1; i <= n; i++) Fx.SilentWav(Path.Combine(music, sub), $"{artist}{i} - Song {i}.wav", 200); }
        Songs(Path.Combine("Telugu", "Old"), "TOld", 3);
        Songs(Path.Combine("Telugu", "New"), "TNew", 2);
        Songs(Path.Combine("Hindi", "Old"), "HOld", 2);
        Fx.SilentWav(music, "Loose1 - Song.wav", 200);
        var lib = new LibraryService(dir.File("lib.db"));
        await lib.ScanAsync(new[] { music });
        return (lib, music);
    }

    private static ClockSlot Line(TrackKind kind, CategoryMatch match) => new() { Type = SlotType.Matching, Kind = kind, Match = match, WhenNoneFits = WhenNoneFits.RelaxThenBackup };
    private static CategoryMatch InFolders(params string[] folders) => new() { FolderMode = MatchMode.OneOf, Folders = folders.ToList() };

    private static List<LogEntry> Play(LibraryService lib, params ClockSlot[] slots)
        => new AutoScheduler(lib, Fx.Program(Fx.MakeClock("C", true, slots), 10)).CreateDay(Fx.Mon).Entries.Where(e => e.Hour == 10).ToList();

    [Fact]
    public async Task AFolderBecomesACategoryAndItsSubfoldersItsSubcategories()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var telugu = lib.AddCategory("Telugu", TrackKind.Song, "#111111");

        Assert.Equal(5, lib.AddFolderToCategory(Path.Combine(music, "Telugu"), telugu.Id));

        var rows = lib.GetCategoryTree().Rows;
        Assert.Equal(new[] { "Telugu", "Telugu › New", "Telugu › Old" }, rows.Select(r => r.Path).OrderBy(p => p, StringComparer.Ordinal));
        Assert.Equal(new[] { 0, 1, 1 }, rows.Select(r => r.Depth));
        Assert.All(rows, r => Assert.Equal("#111111", r.Category.Color));
        var old = rows.Single(r => r.Category.Name == "Old").Category;
        Assert.Equal(telugu.Id, old.ParentId);
        Assert.Equal(3, lib.Search(new LibraryQuery { CategoryId = old.Id }).Count);
        Assert.Equal(5, lib.Search(new LibraryQuery { CategoryId = telugu.Id }).Count);           // (with its subcategories)
        Assert.Equal(5, lib.Summary(new LibraryQuery { Lists = new() { [1] = telugu.Id } }).Count);
        Assert.Equal(5, lib.GetCandidates(TrackKind.Song, telugu.Id).Count);
        Assert.Equal(5, lib.CountInTree()[telugu.Id]);
        Assert.Equal(3, lib.CountInTree()[old.Id]);
        Assert.Equal((8, 3), lib.CountByKind()[TrackKind.Song]);
        Assert.Equal(3, lib.Search(new LibraryQuery { Lists = new() { [1] = 0 } }).Count);        // nothing from the list
        // a second time changes nothing
        Assert.Equal(0, lib.AddFolderToCategory(Path.Combine(music, "Telugu"), telugu.Id));
        Assert.Equal(3, lib.GetCategories().Count);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 3)]
    [InlineData(CategoryFolder.AllLevels, 6)]
    public async Task TheLevelsOfSubfoldersCanBeChosen(int levels, int categories)
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var all = lib.AddCategory("All", TrackKind.Song);
        lib.AddFolderToCategory(music, all.Id, levels);
        // all; + Telugu, Hindi; + Telugu › Old, Telugu › New, Hindi › Old
        Assert.Equal(categories, lib.GetCategories().Count);
        Assert.Equal(8, lib.CountInTree()[all.Id]);
    }

    [Fact]
    public async Task TheSameNameMayStandUnderTwoCategories()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var telugu = lib.AddCategory("Telugu", TrackKind.Song);
        var hindi = lib.AddCategory("Hindi", TrackKind.Song);
        var a = lib.AddCategory("Old", TrackKind.Song, parentId: telugu.Id);
        var b = lib.AddCategory("Old", TrackKind.Song, parentId: hindi.Id);
        Assert.NotEqual(a.Id, b.Id);
        Assert.Equal(a.Id, lib.AddCategory("old", TrackKind.Song, parentId: telugu.Id).Id);
        Assert.True(lib.CategoryNameTaken("OLD", TrackKind.Song, 1, 0, telugu.Id));
        Assert.False(lib.CategoryNameTaken("Old", TrackKind.Song, 1));                             // free as a main category
        lib.AddFolderToCategory(Path.Combine(music, "Telugu"), telugu.Id);
        lib.AddFolderToCategory(Path.Combine(music, "Hindi"), hindi.Id);
        Assert.Equal(3, lib.CountInTree()[a.Id]);
        Assert.Equal(2, lib.CountInTree()[b.Id]);
        Assert.Equal("Hindi › Old", lib.GetCategoryTree().PathOf(b.Id));
    }

    [Fact]
    public async Task NewFilesOfALinkedFolderGoIntoItsCategoryByThemselves()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var jingles = Path.Combine(music, "Jingles");
        Fx.SilentWav(jingles, "Id1.wav", 10);
        await lib.ScanAsync(new[] { music });
        Assert.Equal(TrackKind.Song, lib.Get(Path.Combine(jingles, "Id1.wav"))!.Kind);

        var ids = lib.AddCategory("Station IDs", TrackKind.Jingle);
        Assert.Equal(1, lib.AddFolderToCategory(jingles, ids.Id));
        Assert.Equal(TrackKind.Jingle, lib.Get(Path.Combine(jingles, "Id1.wav"))!.Kind);           // it was a song before

        Fx.SilentWav(jingles, "Id2.wav", 10);
        Fx.SilentWav(Path.Combine(jingles, "Morning"), "Id3.wav", 10);
        Fx.SilentWav(Path.Combine(music, "Telugu"), "Plain.wav", 10);
        await lib.ScanAsync(new[] { music });

        var two = lib.Get(Path.Combine(jingles, "Id2.wav"))!;
        Assert.Equal((TrackKind.Jingle, ids.Id), (two.Kind, two.CategoryId));
        var three = lib.Get(Path.Combine(jingles, "Morning", "Id3.wav"))!;
        Assert.Equal("Station IDs › Morning", lib.GetCategoryTree().PathOf(three.CategoryId));
        Assert.Equal(TrackKind.Jingle, three.Kind);
        var plain = lib.Get(Path.Combine(music, "Telugu", "Plain.wav"))!;
        Assert.Equal((TrackKind.Song, 0), (plain.Kind, plain.CategoryId));

        // the link taken away: later files are plain songs again, the others stay
        lib.RemoveCategoryFolder(jingles, ids.Id);
        Assert.Empty(lib.GetCategoryFolders());
        Fx.SilentWav(jingles, "Id4.wav", 10);
        await lib.ScanAsync(new[] { music });
        Assert.Equal(TrackKind.Song, lib.Get(Path.Combine(jingles, "Id4.wav"))!.Kind);
        Assert.Equal(3, lib.CountInTree()[ids.Id]);
    }

    [Fact]
    public async Task FilesGoIntoACategoryAndOutAgain()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var outside = Fx.SilentWav(Path.Combine(dir.Path, "elsewhere"), "Sweep.wav", 5);
        var known = Path.Combine(music, "Loose1 - Song.wav");
        var top = lib.AddCategory("Sweeps", TrackKind.Sweeper);
        var sub = lib.AddCategory("Night", TrackKind.Sweeper, parentId: top.Id);

        Assert.Equal(2, lib.AddFilesToCategory(new[] { outside, known, dir.File("missing.wav"), dir.File("lib.db") }, top.Id));
        Assert.Equal(2, lib.CountInTree()[top.Id]);
        Assert.All(new[] { outside, known }, f => Assert.Equal(TrackKind.Sweeper, lib.Get(f)!.Kind));

        Assert.Equal(1, lib.AddFilesToCategory(new[] { outside }, sub.Id));
        Assert.Equal(new[] { sub.Id }, lib.Get(outside)!.CategoryIds);                             // moved down, not in both
        Assert.Equal(0, lib.AddFilesToCategory(new[] { outside }, top.Id));                        // already in it, through Night

        Assert.Equal(1, lib.TakeOutOfCategory(new[] { outside, dir.File("missing.wav") }, top.Id));
        Assert.Empty(lib.Get(outside)!.CategoryIds);
        Assert.Equal(TrackKind.Sweeper, lib.Get(outside)!.Kind);
    }

    [Fact]
    public async Task AListThatTakesOneValueTakesTheNewOne()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var file = Path.Combine(music, "Loose1 - Song.wav");
        var telugu = lib.AddCategory("Telugu", TrackKind.Song, list: 2);
        var hindi = lib.AddCategory("Hindi", TrackKind.Song, list: 2);
        var slow = lib.AddCategory("Slow", TrackKind.Song, list: 1);
        lib.AddFilesToCategory(new[] { file }, telugu.Id);
        lib.AddFilesToCategory(new[] { file }, slow.Id);
        lib.AddFilesToCategory(new[] { file }, hindi.Id);
        Assert.Equal(new[] { slow.Id, hindi.Id }, lib.Get(file)!.CategoryIds);
    }

    [Fact]
    public async Task DeletingACategoryTakesItsSubcategoriesAndFoldersAlong()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var telugu = lib.AddCategory("Telugu", TrackKind.Song);
        lib.AddFolderToCategory(Path.Combine(music, "Telugu"), telugu.Id);
        lib.DeleteCategory(telugu.Id);
        Assert.Empty(lib.GetCategories());
        Assert.Empty(lib.GetCategoryFolders());
        Assert.Equal(8, lib.Count());
        Assert.All(lib.Search(new LibraryQuery()), t => Assert.Empty(t.CategoryIds));
    }

    [Fact]
    public async Task ALineForACategoryPlaysItsSubcategoriesToo()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var telugu = lib.AddCategory("Telugu", TrackKind.Song);
        lib.AddFolderToCategory(Path.Combine(music, "Telugu"), telugu.Id);
        int old = lib.GetCategories().Single(c => c.Name == "Old").Id;

        var all = Play(lib, Line(TrackKind.Song, CategoryMatch.Of(1, telugu.Id)));
        Assert.Contains(all, e => e.Artist.StartsWith("TOld"));
        Assert.Contains(all, e => e.Artist.StartsWith("TNew"));
        Assert.DoesNotContain(all, e => e.Artist.StartsWith("HOld") || e.Artist.StartsWith("Loose"));
        Assert.Contains(all, e => e.Category == "Telugu › Old");

        Assert.All(Play(lib, Line(TrackKind.Song, CategoryMatch.Of(1, old))), e => Assert.StartsWith("TOld", e.Artist));

        var not = new CategoryMatch { Lists = { new ListMatch { List = 1, Mode = MatchMode.Not, Ids = { telugu.Id } } } };
        Assert.All(Play(lib, Line(TrackKind.Song, not)), e => Assert.False(e.Artist.StartsWith("T")));
    }

    [Fact]
    public async Task ALineCanChooseFoldersOfTheLibrary()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var one = Play(lib, Line(TrackKind.Song, InFolders(Path.Combine(music, "Telugu", "Old"))));
        Assert.NotEmpty(one);
        Assert.All(one, e => Assert.StartsWith("TOld", e.Artist));

        var two = Play(lib, Line(TrackKind.Song, InFolders(Path.Combine(music, "Telugu", "New"), Path.Combine(music, "Hindi"))));
        Assert.All(two, e => Assert.True(e.Artist.StartsWith("TNew") || e.Artist.StartsWith("HOld")));

        var not = new CategoryMatch { FolderMode = MatchMode.Not, Folders = { Path.Combine(music, "Telugu") } };
        Assert.All(Play(lib, Line(TrackKind.Song, not)), e => Assert.False(e.Artist.StartsWith("T")));

        // folder and category together: both must hold
        var cat = lib.AddCategory("Pick", TrackKind.Song);
        lib.AddFilesToCategory(new[] { one[0].Path, two.First(e => e.Artist.StartsWith("HOld")).Path }, cat.Id);
        var both = CategoryMatch.Of(1, cat.Id);
        both.FolderMode = MatchMode.OneOf;
        both.Folders.Add(Path.Combine(music, "Telugu"));
        Assert.All(Play(lib, Line(TrackKind.Song, both)), e => Assert.Equal(one[0].Path, e.Path));
    }

    [Fact]
    public async Task AJingleLineTakesTheFilesOfItsFolderThatStillCountAsSongs()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var folder = Path.Combine(music, "Hindi", "Old");
        var log = Play(lib, Line(TrackKind.Jingle, InFolders(folder)), Line(TrackKind.Song, InFolders(Path.Combine(music, "Telugu"))));
        Assert.Equal(TrackKind.Jingle, log[0].Kind);
        Assert.StartsWith("HOld", log[0].Artist);
        Assert.Equal(TrackKind.Song, log[1].Kind);
        Assert.Equal(2, new AutoScheduler(lib, new ProgramData()).CountCandidates(TrackKind.Jingle, InFolders(folder), Fx.Mon).Matching);

        // files of another kind stay out of a song line
        lib.AddFilesToCategory(lib.AllPaths().Where(p => p.Contains("HOld")), lib.AddCategory("IDs", TrackKind.Jingle).Id);
        Assert.Equal(0, new AutoScheduler(lib, new ProgramData()).CountCandidates(TrackKind.Song, InFolders(folder), Fx.Mon).Matching);
    }

    [Fact]
    public async Task ASmallFolderInALargeLibraryKeepsAShortRest()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        // 100 hours more of songs in no category: by category every loose song would rest for 48 hours
        for (int i = 0; i < 10; i++) Fx.SilentWav(Path.Combine(music, "Big"), $"Big{i} - Long.wav", 36000);
        await lib.ScanAsync(new[] { music });
        var folder = Path.Combine(music, "Telugu", "Old");
        var song = lib.AllPaths().First(p => p.Contains("TOld1"));
        lib.RecordPlayed(song, Fx.Mon.AddHours(8));
        var s = new ProgramData();
        s.Settings.NextDaySeparationDays = 0;
        Assert.Equal((3, 3), new AutoScheduler(lib, s).CountCandidates(TrackKind.Song, InFolders(folder), Fx.Mon.AddHours(10)));
    }

    [Fact]
    public async Task RulesForACategoryCountItsSubcategories()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var telugu = lib.AddCategory("Telugu", TrackKind.Song);
        lib.AddFolderToCategory(Path.Combine(music, "Telugu"), telugu.Id);
        var program = Fx.Program(Fx.MakeClock("C", false, Enumerable.Range(0, 4).Select(_ => Line(TrackKind.Song, new CategoryMatch())).ToArray()), 10);
        program.Rules.Add(new ClockRule { Type = RuleType.MaxSameInARow, CategoryId = telugu.Id, Count = 1, Unbreakable = true });
        var log = new AutoScheduler(lib, program).CreateDay(Fx.Mon).Entries;
        for (int i = 1; i < log.Count; i++) Assert.False(log[i].Artist.StartsWith("T") && log[i - 1].Artist.StartsWith("T"));
    }

    [Fact]
    public void TheCheckNamesWhatIsNotChosenAndAMissingFolder()
    {
        var clock = Fx.MakeClock("C", true, Line(TrackKind.Song, new CategoryMatch { Lists = { new ListMatch { List = 1, Mode = MatchMode.OneOf } } }),
                                            Line(TrackKind.Song, InFolders(Path.Combine(Path.GetTempPath(), "no such folder 4711"))));
        var problems = new ProgramData { Clocks = { clock } }.Validate(clock, _ => "", _ => true);
        Assert.Contains(problems, p => p.StartsWith("Line 1:") && p.Contains("One of"));
        Assert.Contains(problems, p => p.StartsWith("Line 2:") && p.Contains("not found"));
    }

    [Fact]
    public void FoldersOfALineAreSavedAndCopied()
    {
        var clock = Fx.MakeClock("C", true, Line(TrackKind.Song, InFolders("/a/b")));
        var copy = clock.Duplicate().Slots[0].Match!;
        Assert.Equal((MatchMode.OneOf, "/a/b"), (copy.FolderMode, copy.Folders.Single()));
        Assert.False(copy.IsAny);
        var again = copy.Copy();
        copy.Folders.Clear();
        Assert.Equal("/a/b", again.Folders.Single());
        Assert.True(CategoryMatch.IsIn("/a/b", "/a/b/c.mp3"));
        Assert.True(CategoryMatch.IsIn("/a/b/", "/A/B/c/d.mp3"));
        Assert.False(CategoryMatch.IsIn("/a/b", "/a/bc/d.mp3"));
    }

    [Fact]
    public void ALibraryOfAnEarlierVersionGetsSubcategoriesAndKeepsItsCategories()
    {
        using var dir = new TempDir();
        var file = dir.File("old.db");
        using (var c = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE categories (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, kind INTEGER NOT NULL, list INTEGER NOT NULL DEFAULT 1,
                    color TEXT NOT NULL DEFAULT '', sort INTEGER NOT NULL DEFAULT 0, is_default INTEGER NOT NULL DEFAULT 0, UNIQUE(name, kind, list));
                INSERT INTO categories (id, name, kind, list, color, sort, is_default) VALUES (3, 'Zed', 0, 1, '#123456', 0, 1), (5, 'Abc', 0, 1, '', 1, 0), (6, 'Telugu', 0, 2, '', 0, 0), (9, 'gone', 1, 1, '', 0, 0);
                DELETE FROM categories WHERE id = 9;
                """;
            cmd.ExecuteNonQuery();
        }
        var lib = new LibraryService(file);
        Assert.Equal(new[] { (3, "Zed", 1, "#123456", true), (5, "Abc", 1, "", false), (6, "Telugu", 2, "", false) },
                     lib.GetCategories().Select(x => (x.Id, x.Name, x.List, x.Color, x.IsDefault)));
        Assert.All(lib.GetCategories(), x => Assert.Equal(0, x.ParentId));
        Assert.Equal(10, lib.AddCategory("Zed", TrackKind.Song, parentId: 5).Id);                  // (a deleted category's number is not used again)
        Assert.Equal(4, new LibraryService(file).GetCategories().Count);                            // opened again: nothing is lost
    }

    [Fact]
    public void ACircleOfParentsDoesNotHang()
    {
        var tree = new CategoryTree(new[] { new Category { Id = 1, Name = "A", ParentId = 2 }, new Category { Id = 2, Name = "B", ParentId = 1 }, new Category { Id = 3, Name = "C", ParentId = 77 } });
        Assert.Equal(new[] { "A", "B", "C" }, tree.Rows.Select(r => r.Path));
        Assert.Equal(new[] { 1 }, tree.WithBelow(1));
    }

    [Fact]
    public async Task ACategoryMayHaveThousandsOfSubcategories()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var top = lib.AddCategory("Films", TrackKind.Song);
        using (var c = new SqliteConnection($"Data Source={dir.File("lib.db")};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 3000) INSERT INTO categories (name, kind, list, parent_id, sort) SELECT 'Film ' || i, 0, 1, {top.Id}, i FROM n";
            cmd.ExecuteNonQuery();
        }
        var last = lib.GetCategories().Single(x => x.Name == "Film 3000");
        lib.AddFilesToCategory(new[] { lib.AllPaths()[0] }, last.Id);
        Assert.Single(lib.Search(new LibraryQuery { CategoryId = top.Id }));
        Assert.Single(lib.GetCandidates(TrackKind.Song, top.Id));
        Assert.Equal(7, lib.Search(new LibraryQuery { Lists = new() { [1] = 0 } }).Count);
        lib.DeleteCategory(top.Id);
        Assert.Empty(lib.GetCategories());
    }

    // ------------------------------------------------------------------ the trees on the screen

    private static TreeModel Tree()
    {
        var m = new TreeModel();
        m.Set(new[]
        {
            new TreeRow("t", "Telugu", "Telugu", 0, true, 5), new TreeRow("to", "Old", "Telugu › Old", 1, true, 3), new TreeRow("tof", "Film", "Telugu › Old › Film", 2, false, 1),
            new TreeRow("tn", "New", "Telugu › New", 1, false, 2), new TreeRow("h", "Hindi", "Hindi", 0, true, 2), new TreeRow("ho", "Old", "Hindi › Old", 1, false, 2)
        });
        return m;
    }

    private static string Ids(TreeModel m) => string.Join(" ", m.Visible().Lines.Select(l => l.Row.Id));

    [Fact]
    public void ATreeShowsOnlyWhatIsOpen()
    {
        var m = Tree();
        Assert.Equal("t h", Ids(m));
        m.SetOpen("to", true);                     // (its parent is closed: still not shown)
        Assert.Equal("t h", Ids(m));
        m.SetOpen("t", true);
        Assert.Equal("t to tof tn h", Ids(m));
        m.SetOpen("t", false);
        Assert.Equal("t h", Ids(m));
        m.Open.Clear();
        m.Reveal("tof");
        Assert.Equal("t to tof tn h", Ids(m));
        m.Reveal("nothing");
    }

    [Fact]
    public void ASearchLooksAtTheWholeNameAndIgnoresWhatIsClosed()
    {
        var m = Tree();
        m.Filter = "old tel";
        Assert.Equal("to tof", Ids(m));
        Assert.Equal("Telugu › Old", m.Visible().Lines[0].Text);
        m.Filter = "zzz";
        Assert.Empty(m.Visible().Lines);
        m.Set(Enumerable.Range(0, TreeModel.Most + 7).Select(i => new TreeRow($"{i}", $"Film {i}", $"Film {i}", 0, false, 1)).ToList());
        m.Filter = "film";
        Assert.Equal((TreeModel.Most, 7), (m.Visible().Lines.Count, m.Visible().More));
    }

    [Fact]
    public void ATickCoversWhatIsUnderIt()
    {
        var m = Tree();
        m.Open.UnionWith(new[] { "t", "to", "h" });
        m.Tick("t", true);
        m.Tick("tof", true);
        m.Tick("ho", true);
        var lines = m.Visible().Lines.ToDictionary(l => l.Row.Id);
        Assert.Equal((true, false), (lines["t"].Ticked, lines["t"].ByParent));
        Assert.Equal((true, true), (lines["to"].Ticked, lines["to"].ByParent));
        Assert.Equal((false, false), (lines["h"].Ticked, lines["h"].ByParent));
        Assert.Equal((true, false), (lines["ho"].Ticked, lines["ho"].ByParent));
        Assert.Equal(new[] { "t", "ho" }, m.Chosen());
        m.Tick("t", false);
        Assert.Equal(new[] { "tof", "ho" }, m.Chosen());
    }

    [Fact]
    public async Task TheFolderTreeAndTheShortNamesOfFolders()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var rows = TreeModel.Folders(new[] { music }, lib.AllPaths(), new[] { Path.Combine(music, "Telugu"), "/else/Jingles" });
        Assert.Equal(new[] { "Jingles", "music", "Hindi", "Old", "Telugu", "New", "Old" }, rows.Select(r => r.Name));
        Assert.Equal(new[] { 0, 0, 1, 2, 1, 2, 2 }, rows.Select(r => r.Depth));
        Assert.Equal((Path.Combine(music, "Telugu", "Old"), "music › Telugu › Old", 3), (rows[^1].Id, rows[^1].Path, rows[^1].Count));

        Assert.Equal("Telugu › Old", LibraryFolderTree.ShortName(rows[^1].Id, new[] { music, "/else" }));
        Assert.Equal("music", LibraryFolderTree.ShortName(music, new[] { music }));
        Assert.Equal("Jingles", LibraryFolderTree.ShortName("/other/Jingles/", new[] { music }));
    }

    [Fact]
    public void TheCategoryTreeOfOneList()
    {
        var cats = new[]
        {
            new Category { Id = 1, Name = "Telugu", Color = "#1" }, new Category { Id = 2, Name = "Old", ParentId = 1 }, new Category { Id = 3, Name = "Slow", List = 3 },
            new Category { Id = 4, Name = "IDs", Kind = TrackKind.Jingle }
        };
        var rows = TreeModel.Categories(cats, new Dictionary<int, int> { [1] = 7 }, TrackKind.Song, 1);
        Assert.Equal(new[] { ("1", "Telugu", 7, true), ("2", "Telugu › Old", 0, false) }, rows.Select(r => (r.Id, r.Path, r.Count, r.HasChildren)));
        Assert.Equal("IDs", TreeModel.Categories(cats, new Dictionary<int, int>(), TrackKind.Jingle, 1).Single().Name);
    }

    // ------------------------------------------------------------------ a category used like a folder

    [Fact]
    public async Task ACategoryPlaysItsSongsInTurnLikeAFolder()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var telugu = lib.AddCategory("Telugu", TrackKind.Song);
        lib.AddFolderToCategory(Path.Combine(music, "Telugu"), telugu.Id);
        var old = lib.GetCategories().Single(c => c.Name == "Old");
        var off = lib.AllPaths().First(p => p.Contains("TOld3"));
        lib.MassUpdate(new[] { off }, new TrackPatch { Enabled = false });
        CategorySource.Songs = lib.SongsOfCategory;
        try
        {
            string source = CategorySource.Make(old, lib.GetCategoryTree());
            Assert.Equal($"database:{old.Id}:0:1:Telugu › Old", source);
            Assert.Equal(("Telugu › Old", "category"), (CategorySource.NameOf(source), CategorySource.Word(source)));

            // a row of the playlist, also after it was saved in a file
            var line = FolderLine.Parse(FolderLine.Make(source, new FolderEntryOptions { How = "count", N = 1 }));
            Assert.Equal((source, 1), (line!.Value.Folder, line.Value.Options!.N));
            Assert.Null(FolderLine.Parse(FolderLine.Make("database:nonsense", null)));
            var item = PlaylistItem.ForFolder(source, null);
            Assert.Equal(("Telugu › Old", "Category", true, "category “Telugu › Old”"), (item.Title, item.Artist, item.IsCategory, item.FolderCalled));

            // both songs once, then a new round; the one that is switched off never
            var queue = new FolderQueue(dir.File("rounds.json"));
            var one = new FolderEntryOptions { How = "count", N = 1 };
            var first = queue.Pick(source, one);
            var second = queue.Pick(source, one);
            Assert.True(first.Ok && second.Ok, first.Error + second.Error);
            Assert.Equal(2, first.Paths.Concat(second.Paths).Distinct().Count());
            Assert.All(first.Paths.Concat(second.Paths), p => { Assert.True(File.Exists(p), p); Assert.Contains("TOld", p); });
            Assert.DoesNotContain(off, first.Paths.Concat(second.Paths));
            Assert.Equal(2, queue.Info(source, one).Total);

            // another name: the same category and the same round
            lib.RenameCategory(old.Id, "Classics");
            Assert.Equal(2, queue.Pick(source, one).Round);
            // gone: said in words
            lib.DeleteCategory(old.Id);
            Assert.Contains("not in the database", queue.Pick(source, one).Error);
            Assert.False(queue.Info(source, one).Ok);
        }
        finally { CategorySource.Songs = null; }
    }

    [Fact]
    public void ACategoryIsFoundByItsNameFirstThenByItsNumber()
    {
        var a = new Category { Id = 1, Name = "Telugu" };
        var b = new Category { Id = 2, Name = "Old", ParentId = 1 };
        var tree = new CategoryTree(new[] { a, b, new Category { Id = 3, Name = "Telugu", Kind = TrackKind.Jingle } });
        Assert.Equal(2, CategorySource.Find("database:7:0:1:telugu › old", tree)!.Id);              // (from another computer)
        Assert.Equal(2, CategorySource.Find("database:2:0:1:Telugu › Former name", tree)!.Id);
        Assert.Equal(3, CategorySource.Find("database:1:1:1:Telugu", tree)!.Id);
        Assert.Null(CategorySource.Find("database:9:0:1:Nothing", tree));
        Assert.Null(CategorySource.Find("database:2:1:1:Nothing", tree));                           // (a number of another kind)
        Assert.Null(CategorySource.Find("/music/Telugu", tree));
    }

    [Fact]
    public async Task AScheduleLinePlaysACategory()
    {
        using var dir = new TempDir();
        var (lib, music) = await Rig(dir);
        var cat = lib.AddCategory("Bhajans", TrackKind.Song);
        lib.AddFolderToCategory(Path.Combine(music, "Hindi", "Old"), cat.Id);
        string source = CategorySource.Make(cat, lib.GetCategoryTree());
        CategorySource.Songs = lib.SongsOfCategory;
        try
        {
            using var sched = new SchedulerService(new InlineSyncContext(), dir.File("schedule.json"), dir.File("log"), new ScheduleCopies(dir.File("copies"), dir.File("map.json")));
            var ev = new ScheduledEvent { Name = "Morning", Source = ScheduleSource.Songs, Times = { new ScheduleTime { At = TimeSpan.FromHours(7) } },
                                          Songs = { new ScheduleSong { Path = source, Turn = new FolderTurn { PerRun = 2 } } } };
            Assert.Null(SchedulerService.Check(ev));
            Assert.Equal("Bhajans", ev.Songs[0].Title);
            Assert.Equal("2 songs from the category", SchedulePlan.CountWords(ev));
            Assert.Equal(SongWhere.Here, sched.Copies.WhereInEditor(ev.Songs[0]));
            sched.Events.Add(ev);
            Assert.True(await sched.RefreshRotationAsync(ev));
            var next = SchedulePlan.Songs(ev).Select(p => SchedulePlan.FullPath(p.Line!, p.Rel)).ToList();
            Assert.Equal(2, next.Count);
            Assert.All(next, p => Assert.True(File.Exists(p), p));
            lib.DeleteCategory(cat.Id);
            Assert.Equal(SongWhere.Gone, sched.Copies.WhereInEditor(ev.Songs[0]));
        }
        finally { CategorySource.Songs = null; }
    }
}
