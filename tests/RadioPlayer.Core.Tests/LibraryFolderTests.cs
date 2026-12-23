using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using Xunit;

namespace RadioPlayer.Core.Tests;

/// <summary>The Library's folder tree, and reading a folder that was just added.</summary>
public sealed class LibraryFolderTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    private static string P(params string[] parts) => string.Join(Path.DirectorySeparatorChar, parts);
    private static readonly string Songs = OperatingSystem.IsWindows() ? @"D:\Songs" : "/Volumes/Music/Songs";

    [Fact]
    public void Folders_under_folders_show_with_their_songs_counted()
    {
        var tree = LibraryFolderTree.Build(new[] { Songs }, new[]
        {
            P(Songs, "theme.mp3"), P(Songs, "Telugu", "All Telugu Songs", "01 sravya vani", "a.mp3"),
            P(Songs, "Telugu", "All Telugu Songs", "02 Madhuravani", "b.mp3"), P(Songs, "Telugu", "c.mp3"),
            P(Songs, "Hindi", "d.mp3"), P(Songs + " old", "e.mp3"),
        })[Songs];

        Assert.Equal(5, tree.Count);                                   // ("Songs old" is another folder)
        Assert.Equal(new[] { "Hindi", "Telugu" }, tree.Folders.Select(f => f.Name));
        var telugu = tree.Folders[1];
        Assert.Equal(3, telugu.Count);
        var all = Assert.Single(telugu.Folders);
        Assert.Equal(("Telugu/All Telugu Songs", 2), (all.Key, all.Count));
        Assert.Equal(new[] { "01 sravya vani", "02 Madhuravani" }, all.Folders.Select(f => f.Name));
        Assert.All(all.Folders, f => Assert.Empty(f.Folders));
    }

    [Fact]
    public void A_library_folder_with_a_slash_at_its_end_has_the_same_tree()
    {
        string root = Songs + Path.DirectorySeparatorChar;
        var tree = LibraryFolderTree.Build(new[] { root }, new[] { P(Songs, "Hindi", "a.mp3") })[root];
        Assert.Equal((1, "Hindi"), (tree.Count, tree.Folders.Single().Name));
    }

    [Fact]
    public void Numbers_in_folder_names_count_as_numbers()
    {
        var names = new[] { "10 Hindi", "2 Telugu", "1 English", "తెలుగు", "02 Marathi", "album" };
        var tree = LibraryFolderTree.Build(new[] { Songs }, names.Select(n => P(Songs, n, "a.mp3")))[Songs];
        Assert.Equal(new[] { "1 English", "02 Marathi", "2 Telugu", "10 Hindi" }, tree.Folders.Take(4).Select(f => f.Name));
        Assert.Equal(6, tree.Folders.Count);
    }

    [Fact]
    public async Task The_files_of_a_folder_are_known_before_its_songs_are_read()
    {
        Directory.CreateDirectory(_dir.File("Songs/Hindi/Old"));
        TestAudio.Tone(_dir.File("Songs"), "one.wav", 300, 0.2);
        TestAudio.Tone(_dir.File("Songs/Hindi/Old"), "two.wav", 300, 0.2);
        var library = new LibraryService(_dir.File("library.db"));
        IReadOnlyCollection<string>? listed = null;
        int inLibrary = -1;
        int changed = await library.ScanAsync(new[] { _dir.File("Songs") },
            new ImportOptions { Listed = (_, files) => { listed = files; inLibrary = library.Count(); } });
        Assert.Equal((2, 0, 2), (listed!.Count, inLibrary, changed));
        Assert.Equal(library.AllPaths().OrderBy(p => p), listed.OrderBy(p => p));
    }

    [Fact]
    public async Task Reading_a_folder_can_be_stopped()
    {
        Directory.CreateDirectory(_dir.File("Songs"));
        TestAudio.Tone(_dir.File("Songs"), "one.wav", 300, 0.2);
        var library = new LibraryService(_dir.File("library.db"));
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.ScanAsync(new[] { _dir.File("Songs") },
            new ImportOptions { Listed = (_, _) => stop.Cancel() }, null, stop.Token));
        Assert.Equal(0, library.Count());
    }

    [Fact]
    public void A_folder_that_is_gone_cannot_be_read()
    {
        Assert.True(LibraryService.CanRead(_dir.Path));
        Assert.False(LibraryService.CanRead(_dir.File("not there")));
    }

    [Fact]
    public void Library_folders_lose_the_slash_at_their_end()
    {
        char s = Path.DirectorySeparatorChar;
        var settings = new AppSettings
        {
            LibraryFolders = { Songs + s, Songs, Path.GetPathRoot(Path.GetFullPath(Songs))! },
            LibraryUntickedFolders = { Songs + s },
            LibraryExpanded = { Songs + s + "|", Songs + s + "|Telugu/Old" },
            LibraryScope = "folder:" + Songs + s,
        };
        settings.TidyFolders();
        Assert.Equal(new[] { Songs, Path.GetPathRoot(Path.GetFullPath(Songs))! }, settings.LibraryFolders);
        Assert.Equal(new[] { Songs }, settings.LibraryUntickedFolders);
        Assert.Equal(new[] { Songs + "|", Songs + "|Telugu/Old" }, settings.LibraryExpanded);
        Assert.Equal("folder:" + Songs, settings.LibraryScope);
    }
}
