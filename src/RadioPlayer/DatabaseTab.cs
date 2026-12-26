using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// Auto program › Database: what the clock lines choose from. Songs, jingles, sweepers and voice tracks each have categories with
/// subcategories (songs have four lists of them); a category is filled with folders, whose later files come in by themselves, or with files.
/// </summary>
public sealed class DatabaseTab
{
    private const string All = "*", Loose = "0";
    private const int MostRows = 5000;
    private static readonly TrackKind[] Kinds = { TrackKind.Song, TrackKind.Jingle, TrackKind.Sweeper, TrackKind.VoiceTrack };

    private sealed record Row(LibraryTrack Track, string Title, string Artist, string Length, string Category, string Folder);

    private readonly Func<Window> _win;
    private readonly LibraryService _lib;
    private readonly Action<string, bool> _say;

    private TrackKind _kind = TrackKind.Song;
    private int _list = 1;
    private CategoryTree _tree = new(Array.Empty<Category>());
    private IReadOnlyDictionary<int, int> _counts = new Dictionary<int, int>();
    private bool _filling, _busy, _reading;

    private readonly Panel _kindBar;
    private readonly StackPanel _listBar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 0, 0) };
    private readonly ComboBox _listBox = new() { MinWidth = 130, DisplayMemberPath = nameof(ComboItem<int>.Text) };
    private readonly TreeList _cats = new();
    private readonly TextBlock _title = CategoryUi.Text("", bold: true, wrap: false);
    private readonly TextBlock _count = CategoryUi.Text("", size: 12, wrap: false);
    private readonly TextBox _search = new() { MinHeight = 24, Width = 220, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Type a part of a title or an artist" };
    private readonly StackPanel _folders = new();
    private readonly TextBlock _empty = CategoryUi.Text("", muted: true);
    private readonly Button _sub, _rename, _delete, _addSongs, _addFolder, _addFiles, _put, _takeOut, _play;
    // the tab of a box (narrow): ⋯ buttons for those with no room, and the parts that move
    private readonly Button _catMore, _more;
    private readonly DockPanel _top;
    private readonly StackPanel _find;
    private readonly TwoParts _parts;
    private readonly bool _inTab;
    private int _seen;
    private readonly System.Windows.Threading.DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    public FrameworkElement View { get; }
    public DataGrid Grid { get; } = new() { IsReadOnly = true, AutoGenerateColumns = false, SelectionMode = DataGridSelectionMode.Extended };

    /// <summary>The library folders (for the folder tree).</summary>
    public Func<IReadOnlyList<string>> LibraryFolders { get; set; } = () => Array.Empty<string>();
    /// <summary>Looks for new files in a folder and adds it to the library folders when it is in none. Returns how many tracks changed.</summary>
    public Func<string, IProgress<string>, Task<int>>? ReadFolder { get; set; }
    /// <summary>The database changed: the clock lines, the Library and Settings show it.</summary>
    public Action? Changed { get; set; }
    /// <summary>True when clock lines or category rules use one of these categories.</summary>
    public Func<HashSet<int>, bool> UsedInClocks { get; set; } = _ => false;
    /// <summary>Puts songs, or categories as folder rows, at the end of the playlist.</summary>
    public Func<IReadOnlyList<string>, Task>? ToPlaylist { get; set; }
    /// <summary>Settings › Show / hide: the line that names the folders of a category.</summary>
    public Func<bool> FoldersHidden { get; set; } = () => false;

    /// <param name="win">The window it is in now (its questions open above it).</param>
    /// <param name="inTab">In a tab of a box: the kinds go on in a second row, and the columns stay readable (the list scrolls sideways).</param>
    public DatabaseTab(Func<Window> win, LibraryService lib, Action<string, bool> say, bool inTab)
    {
        _win = win;
        _inTab = inTab;
        _kindBar = inTab ? new WrapPanel() : new StackPanel { Orientation = Orientation.Horizontal };
        _lib = lib;
        _say = say;

        // ---- on top: the kind, and for songs which of the four lists
        var top = _top = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = false };
        top.Children.Add(_kindBar);
        _listBar.Children.Add(CategoryUi.Text("List", muted: true, wrap: false));
        _listBox.Margin = new Thickness(8, 0, 0, 0);
        _listBox.SelectionChanged += (_, _) => { if (!_filling && _listBox.SelectedItem is ComboItem<int> i) Go(_kind, i.Value); };
        _listBar.Children.Add(_listBox);
        _listBar.Children.Add(new Info { Text = "Songs can be sorted in four ways, each with its own categories: by type, language, mood and voice. One list is enough to begin with. The lists get other names in Settings › Categories." });
        top.Children.Add(_listBar);

        // ---- left: the categories
        _cats.Picked += () => { if (!_filling) ShowSongs(); };
        _cats.Box.ContextMenu = new ContextMenu();
        _cats.Box.PreviewMouseRightButtonDown += (_, e) => { if (TreeList.LineOf(e.OriginalSource) is { } l) _cats.Draw(l.Row.Id); };
        _cats.Box.ContextMenuOpening += (_, e) => { if (!FillMenu(_cats.Box.ContextMenu)) e.Handled = true; };
        var add = Small("+ Category", () => NewCategory(0), "Make a main category");
        _sub = Small("+ Subcategory", () => { if (Current is { } c) NewCategory(c.Id); }, "Make a category inside the chosen one");
        _rename = Small("Rename", Rename);
        _delete = Small("Delete", Delete, "Delete the chosen category with its subcategories; the songs stay in the library");
        var catButtons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var b in new[] { add, _sub, _rename, _delete }) catButtons.Children.Add(b);
        _catMore = Small("⋯", () =>
        {
            var menu = new ContextMenu { PlacementTarget = _catMore, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            if (FillMenu(menu)) menu.IsOpen = true;
        }, "More for the chosen category: rename, colour, move, delete…");
        _catMore.Visibility = Visibility.Collapsed;
        catButtons.Children.Add(_catMore);
        if (inTab) foreach (var b in catButtons.Children.OfType<Button>()) b.Margin = new Thickness(0, 0, 5, 4);
        var left = new DockPanel();
        DockPanel.SetDock(catButtons, Dock.Bottom);
        left.Children.Add(catButtons);
        left.Children.Add(_cats.Box);

        // ---- right: the tracks of the chosen category
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var find = _find = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
        var icon = new Icon { Kind = "search", Width = 15, Height = 15, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Icon.ForegroundProperty, "MutedBrush");
        find.Children.Add(icon);
        find.Children.Add(_search);
        DockPanel.SetDock(find, Dock.Right);
        head.Children.Add(find);
        _count.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
        _count.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(_count, Dock.Right);
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        var name = new StackPanel { Orientation = Orientation.Horizontal };
        name.Children.Add(_title);
        name.Children.Add(_count);
        head.Children.Add(name);
        _search.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); ShowSongs(); };

        void Col(string header, string path, double width, bool star = false)
            => Grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path), Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width) });
        Col("Title", nameof(Row.Title), 1.6, true);
        Col("Artist", nameof(Row.Artist), 1.1, true);
        Col("Length", nameof(Row.Length), 66);
        Col("Category", nameof(Row.Category), 1.1, true);
        Col("Folder", nameof(Row.Folder), 1, true);
        if (inTab) foreach (var c in Grid.Columns.Where(c => c.Width.IsStar)) c.MinWidth = Equals(c.Header, "Title") ? 140 : 90;
        Grid.SelectionChanged += (_, _) => ShowButtons();
        _empty.TextAlignment = TextAlignment.Center;
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.MaxWidth = 460;
        _empty.IsHitTestVisible = false;
        var middle = new Grid();
        middle.Children.Add(Grid);
        middle.Children.Add(_empty);

        _addSongs = Ui.Button("Add songs…", (_, _) => AddSongs(), primary: true);
        _addSongs.ToolTip = "Choose songs of the library by hand and put them into the chosen category";
        ToolTipService.SetShowOnDisabled(_addSongs, true);
        _addFolder = Ui.Button("Add a folder…", async (_, _) => await AddFolders());
        _addFolder.ToolTip = "A folder becomes a category, and the folders in it become its subcategories. Its new files come in with every rescan.";
        _addFiles = Ui.Button("Add files…", async (_, _) => await AddFiles());
        _addFiles.ToolTip = "Put single audio files into the chosen category";
        _put = Ui.Button("Put in…", (_, _) => PutIn());
        _put.ToolTip = "Put the selected ones into categories";
        _takeOut = Ui.Button("Take out", (_, _) => TakeOut());
        _play = Ui.Button("Add to playlist…", (_, _) => PlaylistMenu());
        _play.ToolTip = "Put the chosen category, or the selected songs, into the playlist";
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var b in new[] { _addSongs, _addFolder, _addFiles, _put, _takeOut, _play }) { b.Margin = new Thickness(0, 0, 8, 4); buttons.Children.Add(b); }
        _more = CategoryUi.MoreButton(() => new[] { _addFolder, _addFiles, _put, _takeOut });
        _more.Visibility = Visibility.Collapsed;
        buttons.Children.Add(_more);

        var right = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        right.Children.Add(head);
        DockPanel.SetDock(_folders, Dock.Top);
        right.Children.Add(_folders);
        DockPanel.SetDock(buttons, Dock.Bottom);
        right.Children.Add(buttons);
        right.Children.Add(middle);

        var cols = _parts = new TwoParts(left, right, firstWidth: 330, leastFirst: 220, leastSecond: 380, share: 0.42, drag: true);

        var root = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(cols);
        View = root;
        Refresh();
    }

    /// <summary>A narrow box: the categories stand above their songs, and the buttons used less are in ⋯ menus.</summary>
    public void Stack(bool narrow)
    {
        Visibility wide = narrow ? Visibility.Collapsed : Visibility.Visible, small = narrow ? Visibility.Visible : Visibility.Collapsed;
        foreach (var b in new[] { _rename, _delete, _addFolder, _addFiles, _put, _takeOut }) b.Visibility = wide;
        _catMore.Visibility = _more.Visibility = small;
        DockPanel.SetDock(_kindBar, narrow ? Dock.Top : Dock.Left);
        DockPanel.SetDock(_listBar, narrow ? Dock.Top : Dock.Left);
        _listBar.Margin = new Thickness(narrow ? 0 : 18, narrow ? 2 : 0, 0, 0);
        _parts.Stack(narrow);
    }

    /// <summary>The search stands beside the name of the category, or (no room) under it.</summary>
    public void SearchUnder(bool under)
    {
        DockPanel.SetDock(_find, under ? Dock.Bottom : Dock.Right);
        _find.Margin = new Thickness(under ? 0 : 12, under ? 5 : 0, 0, 0);
    }

    /// <summary>It comes on screen again: read again when songs came into the library, or went, meanwhile.</summary>
    public void Follow()
    {
        if (Fingerprint(_lib.CountByKind()) != _seen) Refresh();
    }

    private static int Fingerprint(IReadOnlyDictionary<TrackKind, (int All, int Loose)> kinds)
        => kinds.OrderBy(k => k.Key).Aggregate(17, (sum, k) => HashCode.Combine(sum, k.Key, k.Value.All, k.Value.Loose));

    private static Button Small(string text, Action click, string? tip = null)
    {
        var b = CategoryUi.Small(text, (_, _) => click(), tip);
        b.Margin = new Thickness(0, 0, 5, 0);
        b.Padding = new Thickness(8, 4, 8, 4);
        return b;
    }

    private string KindWord(int n) => (n == 1 ? CategoryUi.KindOne(_kind) : CategoryUi.KindPlural(_kind)).ToLowerInvariant();
    private static string Of(int n, string one) => $"{n:N0} {(n != 1 && one.EndsWith('y') ? one[..^1] + "ies" : n == 1 ? one : one + "s")}";

    private string Place => _cats.Selected?.Id ?? All;
    private Category? Current => int.TryParse(Place, out int id) && id > 0 ? _tree.Get(id) : null;

    // ------------------------------------------------------------------ showing

    /// <summary>Shows a kind and (songs) one of its lists.</summary>
    public void Go(TrackKind kind, int list = 1)
    {
        _kind = kind;
        _list = kind == TrackKind.Song ? list : 1;
        Refresh(All);
    }

    /// <summary>Reads the database again; the chosen category stays.</summary>
    public void Refresh(string? select = null)
    {
        select ??= Place;
        _filling = true;
        try
        {
            var kinds = _lib.CountByKind();
            _seen = Fingerprint(kinds);
            var cats = _lib.GetCategories();
            var lists = _lib.GetCategoryLists();
            _counts = _lib.CountInTree();
            _tree = new CategoryTree(cats.Where(c => c.Kind == _kind && (_kind != TrackKind.Song || c.List == _list)));

            _kindBar.Children.Clear();
            foreach (var k in Kinds)
            {
                var t = CategoryUi.OnToggle($"{CategoryUi.KindPlural(k)}  {kinds.GetValueOrDefault(k).All:N0}", k == _kind);
                t.Click += (_, _) => Go(k);
                if (_inTab) t.Margin = new Thickness(0, 0, 4, 3);
                _kindBar.Children.Add(t);
            }
            _listBar.Visibility = _kind == TrackKind.Song ? Visibility.Visible : Visibility.Collapsed;
            _listBox.Items.Clear();
            foreach (var l in lists) _listBox.Items.Add(new ComboItem<int>(l.List, l.Name));
            _listBox.SelectedItem = _listBox.Items.Cast<ComboItem<int>>().First(i => i.Value == _list);

            int all = kinds.GetValueOrDefault(_kind).All;
            int loose = _lib.Summary(new LibraryQuery { Kind = _kind, Lists = new() { [_list] = 0 } }).Count;
            var rows = new List<TreeRow>
            {
                new(All, $"All {KindWord(2)}", $"All {KindWord(2)}", 0, false, all) { Color = "" },
                new(Loose, "In no category", "In no category", 0, false, loose) { Color = "" }
            };
            rows.AddRange(TreeModel.Categories(cats, _counts, _kind, _list));
            _cats.Set(rows, rows.Any(r => r.Id == select) ? select : All);
        }
        catch (Exception ex) { _say("The library could not be read: " + ex.Message, true); }
        finally { _filling = false; }
        ShowSongs();
    }

    private void ShowSongs()
    {
        var c = Current;
        var q = new LibraryQuery { Kind = _kind, Text = _search.Text, Limit = MostRows };
        if (c != null) q.CategoryId = c.Id;
        else if (Place == Loose) q.Lists = new() { [_list] = 0 };
        IReadOnlyList<LibraryTrack> found;
        int all;
        try
        {
            found = _lib.Search(q);
            all = found.Count < MostRows ? found.Count : _lib.Summary(q).Count;
        }
        catch (Exception ex) { _say("The library could not be read: " + ex.Message, true); return; }

        Grid.ItemsSource = found.Select(t => new Row(t, t.Title, t.Artist,
            t.Duration.TotalHours >= 1 ? t.Duration.ToString(@"h\:mm\:ss") : t.Duration.ToString(@"m\:ss"),
            string.Join(", ", t.CategoryIds.Select(_tree.PathOf).Where(p => p.Length > 0)),
            Path.GetFileName(Path.GetDirectoryName(t.Path)) ?? "")).ToList();
        _title.Text = c != null ? _tree.PathOf(c.Id) : _cats.Selected?.Name ?? "";
        _count.Text = all > found.Count ? $"{found.Count:N0} of {all:N0} shown: search to find the others" : $"{all:N0} {KindWord(all)}";

        ShowFolders(c);
        bool none = _tree.Rows.Count == 0;
        string kinds = KindWord(2), one = CategoryUi.KindOne(_kind).ToLowerInvariant();
        _empty.Text = found.Count > 0 ? ""
            : _search.Text.Trim().Length > 0 ? "Nothing was found."
            : none ? $"No {one} categories yet.\n\nPress “+ Category” and type a name. “+ Subcategory” makes one inside it, and so on, as deep as you need. " +
                     $"Then “Add songs…” puts {kinds} in.\n\nOr press “Add a folder…”: the folder becomes a category, and the folders in it become its subcategories."
            : c != null ? $"No {kinds} in this category yet. Press “Add songs…”, “Add a folder…” or “Add files…”." : $"No {kinds} here.";
        ShowButtons();
    }

    /// <summary>"Filled from …\Old": one line for each folder that fills the chosen category.</summary>
    private void ShowFolders(Category? c)
    {
        _folders.Children.Clear();
        if (c == null || FoldersHidden()) return;
        foreach (var f in _lib.GetCategoryFolders().Where(f => f.CategoryId == c.Id))
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var x = CategoryUi.Small("✕", (_, _) =>
            {
                _lib.RemoveCategoryFolder(f.Folder, f.CategoryId);
                _say($"New files of “{LibraryFolderTree.NameOf(f.Folder)}” no longer come into this category. The {KindWord(2)} that are here stay.", false);
                ShowFolders(c);
            }, "Stop: new files of this folder no longer come into this category. What is here stays.");
            x.Padding = new Thickness(7, 0, 7, 0);
            x.Margin = new Thickness(4, 0, 0, 0);
            DockPanel.SetDock(x, Dock.Right);
            row.Children.Add(x);
            bool there = Directory.Exists(f.Folder);
            var look = CategoryUi.Small("Look for new files", async (_, _) => { if (await Read(f.Folder)) Refresh(); },
                "Reads this folder now. A rescan in the Library brings its new files here too.");
            look.IsEnabled = there && !_reading;
            look.Padding = new Thickness(8, 0, 8, 0);
            look.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(look, Dock.Right);
            row.Children.Add(look);
            var t = CategoryUi.Text(there ? $"Filled from {f.Folder}" : $"This folder is not found now: {f.Folder}", size: 12, wrap: false);
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            t.ToolTip = f.Folder;
            t.SetResourceReference(TextBlock.ForegroundProperty, there ? "InfoBrush" : "WarnBrush");
            row.Children.Add(t);
            _folders.Children.Add(row);
        }
    }

    /// <summary>Reads the new files of a folder into the library; the window stays usable meanwhile.</summary>
    public async Task<bool> Read(string folder)
    {
        if (ReadFolder is not { } read) return true;
        string name = LibraryFolderTree.NameOf(folder);
        if (_reading) { _say("Another folder is being read. Try again when it is done.", true); return false; }
        _reading = true;
        _say($"Looking for new files in “{name}”…", false);
        var progress = new Progress<string>(f => { if (_reading) _say($"Reading new files of “{name}”: {Path.GetFileName(f)}", false); });
        try
        {
            int n = await read(folder, progress);
            _reading = false;
            _say(n == 0 ? $"“{name}”: no new files." : $"“{name}”: {Of(n, "file")} added, updated or removed.", false);
            return true;
        }
        catch (Exception ex) { _say($"“{name}” could not be read: {ex.Message}", true); return false; }
        finally { _reading = false; }
    }

    private List<string> Selection() => Grid.SelectedItems.OfType<Row>().Select(r => r.Track.Path).ToList();

    private void ShowButtons()
    {
        bool cat = Current != null, some = Grid.SelectedItems.Count > 0;
        _addFolder.IsEnabled = !_busy;
        _addSongs.IsEnabled = cat && !_busy;
        _play.IsEnabled = (cat || some) && !_busy;
        _addFiles.IsEnabled = cat && !_busy;
        _sub.IsEnabled = _rename.IsEnabled = _delete.IsEnabled = _catMore.IsEnabled = cat && !_busy;
        _put.IsEnabled = some && !_busy;
        bool back = !cat && _kind != TrackKind.Song;
        _takeOut.Content = back ? "Back to songs" : "Take out";
        _takeOut.ToolTip = back ? $"The selected ones are no {KindWord(2)}: count them as songs again" : "Take the selected ones out of this category; they stay in the library";
        _takeOut.IsEnabled = some && (cat || back) && !_busy;
    }

    // ------------------------------------------------------------------ categories

    private bool FillMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        if (Current is not { } c || _busy) return false;
        void Item(string text, Action click, bool on = true)
        {
            var i = new MenuItem { Header = text, IsEnabled = on };
            i.Click += (_, _) => click();
            menu.Items.Add(i);
        }
        Item("Add songs…", AddSongs);
        Item("Add a folder…", async () => await AddFolders());
        Item("Add files…", async () => await AddFiles());
        Item("New subcategory…", () => NewCategory(c.Id));
        menu.Items.Add(new Separator());
        foreach (var i in PlaylistItems(Array.Empty<string>()).ToList()) menu.Items.Add(i);
        menu.Items.Add(new Separator());
        Item("Rename…", Rename);
        menu.Items.Add(CategoryUi.ColorMenu(c.Color, hex => { _lib.SetCategoryColor(c.Id, hex); Tell(c.Id); }));
        Item("Move up", () => { _lib.MoveCategory(c.Id, -1); Tell(c.Id); });
        Item("Move down", () => { _lib.MoveCategory(c.Id, 1); Tell(c.Id); });
        menu.Items.Add(new Separator());
        Item("Delete…", Delete);
        return true;
    }

    /// <summary>The database changed: shown here at once, and the other windows are told.</summary>
    private void Tell(int select)
    {
        Refresh(select == 0 ? All : select.ToString());
        Changed?.Invoke();
    }

    private Category Make(string name, int parent)
    {
        var beside = _tree.Rows.Select(r => r.Category).Where(c => c.ParentId == parent);
        return _lib.AddCategory(name, _kind, parent != 0 ? _tree.Get(parent)?.Color ?? "" : CategoryUi.NextColor(beside), _list, parent);
    }

    private Category? AskNew(Window over, int parent)
    {
        string prompt = parent == 0 ? $"Name of the new category for {KindWord(2)}:" : $"Name of the new subcategory of “{_tree.PathOf(parent)}”:";
        return CategoryUi.AskName(over, _lib, parent == 0 ? "New category" : "New subcategory", prompt, _kind, _list, parentId: parent) is { } name ? Make(name, parent) : null;
    }

    private void NewCategory(int parent)
    {
        if (AskNew(_win(), parent) is not { } c) return;
        Tell(c.Id);
        _say($"“{_tree.PathOf(c.Id)}” was made. “Add songs…” puts songs in, “+ Subcategory” makes a category inside it.", false);
    }

    private void Rename()
    {
        if (Current is not { } c) return;
        var name = CategoryUi.AskName(_win(), _lib, "Rename", $"New name for “{c.Name}”:", _kind, _list, c.Name, c.Id, c.ParentId);
        if (name == null || name == c.Name) return;
        _lib.RenameCategory(c.Id, name);
        Tell(c.Id);
    }

    private void Delete()
    {
        if (Current is not { } c) return;
        var gone = _tree.WithBelow(c.Id);
        int n = _counts.GetValueOrDefault(c.Id);
        string what = $"Delete “{_tree.PathOf(c.Id)}”" + (gone.Count > 1 ? $" with its {Of(gone.Count - 1, "subcategory")}" : "") + "?";
        if (n > 0) what += $"\n\nIts {n:N0} {KindWord(n)} stay in the library, and no file is deleted.";
        if (UsedInClocks(gone)) what += "\n\nClock lines or category rules use it: they will ignore it.";
        if (!Ui.Confirm(_win(), what)) return;
        _lib.DeleteCategory(c.Id);
        Tell(c.ParentId);
        _say($"“{c.Name}” was deleted.", false);
    }

    // ------------------------------------------------------------------ filling a category

    private void Busy(bool on)
    {
        _busy = on;
        Mouse.OverrideCursor = on ? Cursors.Wait : null;
        ShowButtons();
    }

    private void AddSongs()
    {
        if (Current is not { } c) return;
        int n = SongAdder.Show(_win(), _lib, LibraryFolders(), c, _lib.GetCategoryTree());
        if (n == 0) return;
        Tell(c.Id);
        _say($"{n:N0} {KindWord(n)} put into “{_tree.PathOf(c.Id)}”.", false);
    }

    // ------------------------------------------------------------------ from the database into the playlist

    private static readonly int[] Numbers = { 1, 2, 3, 4, 5, 6, 8, 10 };

    private void PlaylistMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _play, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var i in PlaylistItems(Selection())) menu.Items.Add(i);
        menu.IsOpen = menu.Items.Count > 0;
    }

    /// <summary>What can go into the playlist: the selected songs, the category as one row that plays some of its songs each time, or all its songs.</summary>
    private IEnumerable<MenuItem> PlaylistItems(List<string> selected) => PlaylistItems((IReadOnlyList<string>)selected);

    private IEnumerable<MenuItem> PlaylistItems(IReadOnlyList<string> selected)
    {
        MenuItem Item(string text, Func<IReadOnlyList<string>> lines, string done)
        {
            var i = new MenuItem { Header = text };
            i.Click += async (_, _) =>
            {
                if (ToPlaylist is not { } put) return;
                try { await put(lines()); _say(done, false); }
                catch (Exception ex) { _say("Not added to the playlist: " + ex.Message, true); }
            };
            return i;
        }
        if (selected.Count > 0)
            yield return Item($"The {selected.Count:N0} selected {KindWord(selected.Count)}", () => selected, $"{selected.Count:N0} {KindWord(selected.Count)} added to the playlist.");
        if (Current is not { } c) yield break;
        string source = CategorySource.Make(c, _tree), name = _tree.PathOf(c.Id);
        var some = new MenuItem { Header = "Add to the playlist: some each time", ToolTip = "One row of the playlist: when its turn comes, some songs of the category play, and the playlist goes on" };
        foreach (int k in Numbers)
            some.Items.Add(Item($"{k} {KindWord(k)}", () => new[] { FolderLine.Make(source, new FolderEntryOptions { How = "count", N = k }) },
                                $"“{name}” is a row of the playlist: it plays {k} {KindWord(k)} each time. Right-click the row to change it."));
        yield return some;
        int n = _counts.GetValueOrDefault(c.Id);
        var every = Item($"Add to the playlist: all its {n:N0} {KindWord(n)}", () => _lib.SongsOfCategory(source) ?? Array.Empty<string>(), $"The {KindWord(2)} of “{name}” were added to the playlist.");
        every.IsEnabled = n > 0;
        yield return every;
    }

    // ------------------------------------------------------------------ folders and files

    private async Task AddFolders()
    {
        var into = Current;
        var plan = LibraryChooser.ForDatabase(_win(), _lib, LibraryFolders(), _kind, into == null ? "" : _tree.PathOf(into.Id));
        if (plan == null) return;
        int last = into?.Id ?? 0;
        var done = new List<(string Folder, int Category)>();
        Busy(true);
        try
        {
            foreach (var folder in plan.Folders)
            {
                string name = LibraryFolderTree.NameOf(folder);
                _say($"Putting “{name}” into the database…", false);
                var cat = plan.Where == LibraryChooser.Place.Itself && into != null ? into : Make(name, plan.Where == LibraryChooser.Place.NewSub && into != null ? into.Id : 0);
                await Task.Run(() => _lib.AddFolderToCategory(folder, cat.Id, plan.Levels));
                done.Add((folder, last = cat.Id));
                _tree = new CategoryTree(_lib.GetCategories(_kind).Where(c => _kind != TrackKind.Song || c.List == _list));      // (the next colour, the parents)
            }
        }
        catch (Exception ex) { _say("The folder could not be added: " + ex.Message, true); }
        finally { Busy(false); }
        if (done.Count == 0) return;
        _cats.Model.SetOpen(last.ToString(), true);
        Tell(last);

        // files of the folders that are not in the library yet come in now
        foreach (var (folder, _) in done)
            if (!await Read(folder)) return;
        if (!_win().IsLoaded) return;
        Refresh();
        int n = done.Select(d => d.Category).Distinct().Sum(id => _counts.GetValueOrDefault(id)), subs = done.Select(d => d.Category).Distinct().Sum(id => _tree.WithBelow(id).Count - 1);
        _say(n == 0 ? "No audio files were found in " + (done.Count == 1 ? "the folder." : "the folders.")
                    : $"{(done.Count == 1 ? $"“{LibraryFolderTree.NameOf(done[0].Folder)}”" : $"{done.Count} folders")}: {n:N0} {KindWord(n)}" + (subs > 0 ? $" in {Of(subs, "subcategory")}" : "") + ". Clock lines can choose them now.", n == 0);
    }

    private async Task AddFiles()
    {
        if (Current is not { } c) return;
        var dlg = new OpenFileDialog
        {
            Title = $"Add files to “{_tree.PathOf(c.Id)}”", Multiselect = true,
            Filter = "Audio|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac;*.wma|All files|*.*"
        };
        if (dlg.ShowDialog(_win()) != true) return;
        await Fill(c, dlg.FileNames);
    }

    private async Task Fill(Category c, IReadOnlyCollection<string> files)
    {
        Busy(true);
        int n = 0;
        string? failed = null;
        var progress = new Progress<string>(f => { if (_busy) _say("Reading " + Path.GetFileName(f), false); });
        try { n = await Task.Run(() => _lib.AddFilesToCategory(files, c.Id, progress)); }
        catch (Exception ex) { failed = ex.Message; }
        finally { Busy(false); }
        Tell(c.Id);
        if (failed != null) _say("The files could not be added: " + failed, true);
        else _say(n == 0 ? $"They are in “{_tree.PathOf(c.Id)}” already." : $"{n:N0} {KindWord(n)} put into “{_tree.PathOf(c.Id)}”.", false);
    }

    private void PutIn()
    {
        var paths = Selection();
        if (paths.Count == 0) return;
        var lists = _lib.GetCategoryLists();
        bool made = false;
        var ids = LibraryChooser.Categories(_win(), _lib, _kind, _list, CategoryUi.ListName(lists, _list), Array.Empty<int>(), null, (over, parent) =>
        {
            if (AskNew(over, parent) is not { } c) return 0;
            made = true;
            _tree = new CategoryTree(_lib.GetCategories(_kind).Where(x => _kind != TrackKind.Song || x.List == _list));
            return c.Id;
        });
        if (made) { Refresh(); Changed?.Invoke(); }
        if (ids == null || ids.Count == 0) return;
        int max = _kind == TrackKind.Song ? lists.First(l => l.List == _list).MaxPerTrack : int.MaxValue;
        if (ids.Count > max)
        {
            Ui.Warn(_win(), max == 1 ? "A song can be in one category of this list. Choose one." : $"A song can be in up to {max} categories of this list. Choose fewer.");
            return;
        }
        foreach (int id in ids) _lib.AddFilesToCategory(paths, id);
        string names = string.Join(", ", ids.Select(_tree.PathOf));
        Refresh();
        Changed?.Invoke();
        _say($"{paths.Count:N0} {KindWord(paths.Count)} put into {names}.", false);
    }

    private void TakeOut()
    {
        var paths = Selection();
        if (paths.Count == 0) return;
        if (Current is { } c)
        {
            int n = _lib.TakeOutOfCategory(paths, c.Id);
            Tell(c.Id);
            _say($"{n:N0} {KindWord(n)} taken out of “{_tree.PathOf(c.Id)}”; they stay in the library.", false);
            return;
        }
        if (!Ui.Confirm(_win(), $"Count {paths.Count:N0} {KindWord(paths.Count)} as {(paths.Count == 1 ? "a song" : "songs")} again?\n\nThey leave their {CategoryUi.KindOne(_kind).ToLowerInvariant()} categories.")) return;
        _lib.MassUpdate(paths, new TrackPatch { Kind = TrackKind.Song });
        Refresh();
        Changed?.Invoke();
        _say($"{paths.Count:N0} counted as songs again.", false);
    }
}
