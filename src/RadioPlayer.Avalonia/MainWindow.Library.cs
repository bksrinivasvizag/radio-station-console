using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RadioPlayer.Core.Models;

namespace RadioPlayer;

/// <summary>
/// The Library's folder tree, as in BK Audio Player: Favourites, Recently played and Most played on top, then each library
/// folder with its subfolders (open and close them with the arrow) and how many songs each holds. A click on a folder shows only
/// its songs (a second click, or the chip above the songs, shows all again); the tick leaves a folder's songs out; a folder can be
/// dragged to the playlist; right-click for more.
/// </summary>
public partial class MainWindow
{
    /// <summary>One row of the folder tree.</summary>
    public sealed class FolderNode
    {
        public string Coll { get; init; } = "";          // "fav", "recent", "most" (a list, not a folder)
        public string Root { get; init; } = "";          // the library folder the row belongs to
        public string Key { get; init; } = "";           // the subfolder under it ("a/b"); "" = the library folder itself
        public string Name { get; init; } = "";
        public string Sub { get; init; } = "";
        public string CountText { get; init; } = "";
        public int Count { get; init; }
        public int Depth { get; init; }
        public bool HasChildren { get; init; }
        public bool IsOpen { get; init; }
        public bool IsTop { get; init; }
        public bool On { get; init; } = true;
        public bool IsScoped { get; init; }
        public bool IsSeparator { get; init; }
        public string IconKind { get; init; } = "folder";
        public string? Tip { get; init; }

        public string FullPath => Key.Length == 0 ? Root : Path.Combine(Root, Key.Replace('/', Path.DirectorySeparatorChar));
        public Thickness Indent => new(2 + Depth * 16, 2, 2, 2);
        public string Chevron => IsOpen ? "chevronDown" : "chevronRight";
        // (WPF's Visibility values as Avalonia's IsVisible: true = shown. WPF's "Hidden" chevron of a folder without subfolders keeps
        // its room, so the names line up: ChevronVis is true for it, and the row template hides it by HasChildren)
        public bool ChevronVis => !IsSeparator;
        public bool CheckVis => IsTop;
        public bool SubVis => Sub.Length > 0;
        public bool RowVis => true;
        public double Fade => On ? 1 : 0.5;
    }

    /// <summary>A folder of the tree with the songs under it.</summary>
    private sealed class TreeNode
    {
        public string Name = "", Key = "";
        public int Count;
        public readonly SortedDictionary<string, TreeNode> Kids = new(StringComparer.CurrentCultureIgnoreCase);
    }

    private Dictionary<string, TreeNode> _folderTrees = new(StringComparer.OrdinalIgnoreCase);
    private int _treeBuiltCount = -1;
    private Point _ftDownAt;
    private FolderNode? _ftPressed;

    /// <summary>How far the pointer moves with the button down before a drag starts (WPF: SystemParameters.MinimumHorizontalDragDistance).</summary>
    private const double FolderDragDistance = 4;

    private IEnumerable<string> LibraryRoots => FolderList.Items.OfType<string>();

    // =================================================================== the scope (what the song list shows)

    /// <summary>"Library", "Library · Favourites" or "Library · folder “Telugu Hits”": where songs picked in the song list came from.</summary>
    private string LibrarySource()
    {
        string folder = ScopeFolder, coll = ScopeColl;
        if (coll.Length > 0) return "Library · " + CollName(coll);
        if (folder.Length > 0) return $"Library · folder “{(Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : folder)}”";
        return "Library";
    }

    private string ScopeFolder => _settings.LibraryScope.StartsWith("folder:", StringComparison.Ordinal) ? _settings.LibraryScope[7..] : "";
    private string ScopeColl => _settings.LibraryScope.StartsWith("coll:", StringComparison.Ordinal) ? _settings.LibraryScope[5..] : "";

    private void SetLibraryScope(string scope)
    {
        if (_settings.LibraryScope == scope) return;
        _settings.LibraryScope = scope;
        _settings.Save();
        RefreshFolderChecks();
        RunSearch();
    }

    private void LibraryScopeChip_Click(object? sender, RoutedEventArgs e) => SetLibraryScope("");

    private static string CollName(string coll) => coll switch
    {
        "fav" => "Favourites",
        "recent" => "Recently played",
        "most" => "Most played",
        _ => coll,
    };

    /// <summary>The songs of a list on top of the tree (Recently played and Most played keep their order).</summary>
    private IReadOnlyList<LibraryTrack> CollTracks(string coll) => coll switch
    {
        "recent" => _library.RecentlyPlayed(),
        "most" => _library.MostPlayed(),
        _ => _library.Search(new LibraryQuery { OnlyBookmarked = true, Limit = 100000 }),
    };

    /// <summary>The song list's words above it: the chip that takes the scope off ("in 02 Telugu Songs ✕").</summary>
    private void UpdateScopeChip()
    {
        string folder = ScopeFolder, coll = ScopeColl;
        if (folder.Length == 0 && coll.Length == 0)
        {
            LibraryScopeChip.IsVisible = false;
            return;
        }
        string name = coll.Length > 0 ? CollName(coll) : Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : folder;
        LibraryScopeChip.Content = $"in {name}  ✕";
        ToolTip.SetTip(LibraryScopeChip, (coll.Length > 0 ? $"Showing {name.ToLowerInvariant()}" : $"Showing the songs in {folder}") + " — click to show all songs again");
        LibraryScopeChip.IsVisible = true;
    }

    // =================================================================== building the tree

    /// <summary>Reads the songs of the library again for the counts (after a scan, an import, a folder added or removed).</summary>
    private void ReloadFolderTree()
    {
        var roots = LibraryRoots.ToList();
        var trees = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in roots) trees[r] = new TreeNode { Name = r };
        try
        {
            var paths = _library.AllPaths();
            _treeBuiltCount = paths.Count;
            foreach (var p in paths)
                foreach (var root in roots)
                {
                    var prefix = root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                    if (!p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var node = trees[root];
                    node.Count++;
                    var dir = Path.GetDirectoryName(p.Substring(prefix.Length)) ?? "";
                    foreach (var part in dir.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (!node.Kids.TryGetValue(part, out var kid))
                        {
                            kid = new TreeNode { Name = part, Key = node.Key.Length == 0 ? part : node.Key + "/" + part };
                            node.Kids[part] = kid;
                        }
                        node = kid;
                        node.Count++;
                    }
                }
        }
        catch { /* the library cannot be read now: the folders show without counts */ }
        _folderTrees = trees;
    }

    /// <summary>The songs in the library changed in number since the tree was built: build it again.</summary>
    private void ReloadFolderTreeIfChanged(int libraryCount)
    {
        if (libraryCount == _treeBuiltCount) return;
        ReloadFolderTree();
        ShowFolderRows();
    }

    /// <summary>Builds the rows of the tree again (the counts are read again too).</summary>
    private void RefreshFolderChecks()
    {
        ReloadFolderTree();
        ShowFolderRows();
    }

    private void ShowFolderRows()
    {
        // (Favourites, Recently played and Most played are tabs of their own now: MainWindow.Collections.cs)
        if (ScopeColl.Length > 0) _settings.LibraryScope = "";
        var rows = new List<FolderNode>();
        string scopeFolder = ScopeFolder;
        var roots = LibraryRoots.ToList();
        foreach (var root in roots)
        {
            bool on = !_settings.LibraryUntickedFolders.Contains(root, StringComparer.OrdinalIgnoreCase);
            bool missing = !Directory.Exists(root);
            _folderTrees.TryGetValue(root, out var tree);
            bool has = tree != null && tree.Kids.Count > 0;
            bool open = has && _settings.LibraryExpanded.Contains(root + "|", StringComparer.OrdinalIgnoreCase);
            var name = Path.GetFileName(root.TrimEnd('\\', '/'));
            rows.Add(new FolderNode
            {
                Root = root, Name = string.IsNullOrEmpty(name) ? root : name, IsTop = true, On = on, HasChildren = has, IsOpen = open,
                Sub = missing ? "Not found — is the drive connected?" : root,
                Count = tree?.Count ?? 0, CountText = missing ? "!" : (tree?.Count ?? 0).ToString(),
                IsScoped = string.Equals(scopeFolder, root, StringComparison.OrdinalIgnoreCase),
                Tip = $"{root}\nClick to see only this folder's songs · drag it to the playlist · right-click for more",
            });
            if (open) AddSubRows(rows, root, tree!, 1, on, scopeFolder);
        }
        FolderChecks.ItemsSource = rows;
        FolderChecksEmpty.IsVisible = roots.Count == 0;
        UpdateScopeChip();
    }

    private void AddSubRows(List<FolderNode> rows, string root, TreeNode node, int depth, bool on, string scopeFolder)
    {
        foreach (var kid in node.Kids.Values)
        {
            bool has = kid.Kids.Count > 0;
            bool open = has && _settings.LibraryExpanded.Contains(root + "|" + kid.Key, StringComparer.OrdinalIgnoreCase);
            var full = Path.Combine(root, kid.Key.Replace('/', Path.DirectorySeparatorChar));
            rows.Add(new FolderNode
            {
                Root = root, Key = kid.Key, Name = kid.Name, Depth = depth, On = on, HasChildren = has, IsOpen = open,
                Count = kid.Count, CountText = kid.Count.ToString(),
                IsScoped = string.Equals(scopeFolder, full, StringComparison.OrdinalIgnoreCase),
                Tip = kid.Key.Replace("/", " › ") + "\nClick to see the songs in this folder · drag it to the playlist",
            });
            if (open) AddSubRows(rows, root, kid, depth + 1, on, scopeFolder);
        }
    }

    // =================================================================== clicks

    private static FolderNode? NodeOf(object? source) => (source as StyledElement)?.DataContext as FolderNode;

    /// <summary>A click on a row (WPF: its MouseLeftButtonUp; here its pointer released after a left press).</summary>
    private void FolderRow_Click(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        if (NodeOf(sender) is not { IsSeparator: false } node) return;
        e.Handled = true;
        if (node.Coll.Length > 0)
        {
            SetLibraryScope(node.IsScoped ? "" : "coll:" + node.Coll);
            return;
        }
        if (node.IsScoped) { SetLibraryScope(""); return; }
        // browsing a folder: it is ticked, and its subfolders show
        if (_settings.LibraryUntickedFolders.RemoveAll(f => string.Equals(f, node.Root, StringComparison.OrdinalIgnoreCase)) > 0) _settings.Save();
        if (node.HasChildren && !node.IsOpen) SetExpanded(node, true, refresh: false);
        SetLibraryScope("folder:" + node.FullPath);
    }

    private void FolderExpand_Click(object? sender, RoutedEventArgs e)
    {
        if (NodeOf(sender) is not { HasChildren: true } node) return;
        SetExpanded(node, !node.IsOpen, refresh: true);
    }

    private void SetExpanded(FolderNode node, bool open, bool refresh)
    {
        string k = node.Root + "|" + node.Key;
        _settings.LibraryExpanded.RemoveAll(x => string.Equals(x, k, StringComparison.OrdinalIgnoreCase));
        if (open) _settings.LibraryExpanded.Add(k);
        _settings.Save();
        if (refresh) ShowFolderRows();
    }

    private void FolderCheck_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box || NodeOf(box) is not { IsTop: true } node) return;
        _settings.LibraryUntickedFolders.RemoveAll(f => string.Equals(f, node.Root, StringComparison.OrdinalIgnoreCase));
        if (box.IsChecked != true)
        {
            _settings.LibraryUntickedFolders.Add(node.Root);
            // (the songs of an unticked folder are not shown: browsing inside it ends)
            if (ScopeFolder.StartsWith(node.Root, StringComparison.OrdinalIgnoreCase)) _settings.LibraryScope = "";
        }
        _settings.Save();
        ShowFolderRows();
        RunSearch();
    }

    private async void FolderRescan_Click(object? sender, RoutedEventArgs e)
    {
        if (NodeOf(sender) is not { IsTop: true } node) return;
        await RescanFolder(node.Root);
    }

    private async Task RescanFolder(string root)
    {
        if (!Directory.Exists(root)) { SetStatus($"“{root}” is not found — is the drive connected?", true); return; }
        var progress = new Progress<string>(f => LibraryStatus.Text = "Scanning… " + Path.GetFileName(f));
        try
        {
            SetStatus($"Scanning {root}…");
            int changed = await _library.ScanAsync(new[] { root }, progress);
            SetStatus($"Rescanned {Path.GetFileName(root.TrimEnd('\\', '/'))}: {changed} song(s) added, updated or removed.");
        }
        catch (Exception ex) { SetStatus("Scan failed: " + ex.Message, true); }
        RefreshFolderChecks();
        RunSearch();
    }

    private void FolderRemove_Click(object? sender, RoutedEventArgs e)
    {
        if (NodeOf(sender) is { IsTop: true } node) RemoveLibraryFolder(node);
    }

    /// <summary>Takes a folder out of the library: its songs leave the song list (the files on the disk stay).</summary>
    private void RemoveLibraryFolder(FolderNode node)
    {
        string root = node.Root;
        var prefix = root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var paths = _library.AllPaths().Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!Ui.Confirm(this, $"Remove “{node.Name}” from the library?\n\n{root}\n\n" +
                              (paths.Count > 0 ? $"Its {paths.Count} song(s) leave the library, with their categories and settings. " : "") +
                              "The files on the disk are not deleted. Add the folder again (and Rescan) to bring the songs back."))
            return;
        if (paths.Count > 0) _library.Delete(paths);
        FolderList.ItemsSource = LibraryRoots.Where(f => !string.Equals(f, root, StringComparison.OrdinalIgnoreCase)).ToList();
        _settings.LibraryUntickedFolders.RemoveAll(f => string.Equals(f, root, StringComparison.OrdinalIgnoreCase));
        _settings.LibraryExpanded.RemoveAll(x => x.StartsWith(root + "|", StringComparison.OrdinalIgnoreCase));
        if (ScopeFolder.StartsWith(root, StringComparison.OrdinalIgnoreCase)) _settings.LibraryScope = "";
        Options_Click(this, new RoutedEventArgs());
        _settings.Save();
        RefreshFolderChecks();
        RunSearch();
        SetStatus($"“{node.Name}” was removed from the library (the files are not deleted).");
    }

    // =================================================================== drag a folder to the playlist

    /// <summary>WPF: PreviewMouseLeftButtonDown on the tree (a press on a row, not on one of its buttons, may start a drag).</summary>
    private void FolderTree_MouseDown(object? sender, PointerPressedEventArgs e)
    {
        _ftPressed = null;
        if (!e.GetCurrentPoint(FolderChecks).Properties.IsLeftButtonPressed) return;
        if ((e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) != null) return;     // (a button, the arrow or the tick)
        if (NodeOf(e.Source) is { IsSeparator: false } node)
        {
            _ftPressed = node;
            _ftDownAt = e.GetPosition(FolderChecks);
        }
    }

    private async void FolderTree_MouseMove(object? sender, PointerEventArgs e)
    {
        if (_ftPressed is not { } node) return;
        if (!e.GetCurrentPoint(FolderChecks).Properties.IsLeftButtonPressed) { _ftPressed = null; return; }
        var d = e.GetPosition(FolderChecks) - _ftDownAt;
        if (Math.Abs(d.X) < FolderDragDistance && Math.Abs(d.Y) < FolderDragDistance) return;
        _ftPressed = null;
        var paths = SongsOf(node).Select(t => t.Path).ToArray();
        if (paths.Length == 0) return;
        string source = node.Coll.Length > 0 ? "Library · " + CollName(node.Coll) : $"Library · folder “{node.Name}”";
        if (node.Coll.Length == 0 && Directory.Exists(node.FullPath)) await DragFolderSongs(e, paths, source, node.FullPath);   // (the playlist asks: as a folder, or all its songs)
        else await DragPaths(e, paths, source);
    }

    private static readonly DataFormat<string> LibraryFolderData = DataFormat.CreateStringApplicationFormat(LibraryFolderFormat);

    /// <summary>
    /// A folder's songs dragged out of the tree: as <c>DragPaths</c> (MainWindow.Playlist.cs: the paths, where they came from, the
    /// files for Finder / Explorer), and the folder itself (<see cref="LibraryFolderFormat"/>), so the playlist can ask how to add it.
    /// </summary>
    private async Task DragFolderSongs(PointerEventArgs trigger, IReadOnlyList<string> paths, string source, string folder)
    {
        var data = new DataTransfer();
        var words = DataTransferItem.Create(PathsData, string.Join("\n", paths));
        words.Set(SourceData, source);
        words.Set(LibraryFolderData, folder);
        data.Add(words);
        foreach (var item in StorageItemsOf(paths)) data.Add(DataTransferItem.CreateFile(item));
        try { await DragDrop.DoDragDropAsync(trigger, data, DragDropEffects.Copy); }
        catch { /* (the system refused the drag) */ }
    }

    /// <summary>The songs of a row: a folder's in the order of their files, a list's in its own order.</summary>
    private List<LibraryTrack> SongsOf(FolderNode node)
    {
        try
        {
            if (node.Coll.Length > 0) return CollTracks(node.Coll).ToList();
            return _library.Search(new LibraryQuery { InFolder = node.FullPath, Limit = 100000 })
                           .OrderBy(t => t.Path, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception ex)
        {
            SetStatus("Library error: " + ex.Message, true);
            return new List<LibraryTrack>();
        }
    }

    // =================================================================== the right-click menu

    /// <summary>The tree's right-click menu, filled for the row under the pointer (WPF: ContextMenuOpening; Handled = no menu).</summary>
    private void FolderTree_ContextMenuOpening(object? sender, ContextRequestedEventArgs e)
    {
        if (NodeOf(e.Source) is not { IsSeparator: false } node || FolderChecks.ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }
        menu.Items.Clear();
        var list = SongsOf(node);
        int n = list.Count;
        string songs = n == 1 ? "1 song" : $"{n} songs";
        string from = node.Coll.Length > 0 ? "Library · " + CollName(node.Coll) : $"Library · folder “{node.Name}”";
        menu.Items.Add(PlItem("Play all now (replaces the playlist)", "playSmall", () => PlayAllNow(list, node.Name, from), enabled: n > 0));
        menu.Items.Add(PlItem($"Add all {songs} to the playlist", "plus", () =>
        {
            _playlist.AddTracks(list, from);
            SetStatus($"Added {songs} from “{node.Name}” to the playlist.");
        }, enabled: n > 0));
        menu.Items.Add(PlItem($"Play all {songs} next", "playNext", () =>
        {
            _playlist.InsertTracksAfterCurrent(list, from);
            SetStatus($"{songs} from “{node.Name}” play next.");
        }, enabled: n > 0));
        menu.Items.Add(PlItem("Browse this folder", "search", () =>
        {
            if (_settings.LibraryUntickedFolders.RemoveAll(f => string.Equals(f, node.Root, StringComparison.OrdinalIgnoreCase)) > 0) _settings.Save();
            SetLibraryScope("folder:" + node.FullPath);
        }));
        // MAC: Finder instead of Explorer
        menu.Items.Add(PlItem(Ui.IsMac ? "Open in Finder" : "Open in Explorer", "folderOpen", () =>
        {
            try { Ui.OpenPath(node.FullPath); }
            catch (Exception ex) { SetStatus("Could not open the folder: " + ex.Message, true); }
        }, enabled: Directory.Exists(node.FullPath)));
        if (!node.IsTop) return;
        menu.Items.Add(new Separator());
        menu.Items.Add(PlItem("Rescan", "refresh", async () => await RescanFolder(node.Root)));
        menu.Items.Add(PlItem("Remove from library", "x", () => RemoveLibraryFolder(node), danger: true));
    }

    /// <summary>"Play all": the playlist becomes these songs and the first one plays (asked first while something is on air).</summary>
    private void PlayAllNow(List<LibraryTrack> list, string name, string from)
    {
        if (list.Count == 0) return;
        if ((_engine.HasTrack || _playlist.Items.Count > 0) &&
            !Ui.Confirm(this, $"Replace the playlist with the {list.Count} song(s) of “{name}” and play them now?\n\nThe song on air stops."))
            return;
        SwitchAutoOffForStop();
        _playlist.Stop();
        _playlist.Clear();
        _playlist.AddTracks(list, from);
        _playlist.Play();
        SetStatus($"Playing {list.Count} song(s) from “{name}”.");
    }
}
