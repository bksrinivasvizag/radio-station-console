using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// Database › Add songs…: songs of the library put into one category by hand. The folders are on the left, the songs of the chosen one on
/// the right, with a search; what is selected goes in with the button (or a double-click), and the window stays open for the next ones.
/// </summary>
public static class SongAdder
{
    private const string Everything = "*";
    private const int MostRows = 5000;

    private sealed record Row(LibraryTrack Track, string Title, string Artist, string Length, string Category, string Folder);

    /// <summary>Shows the window; returns how many songs were put in.</summary>
    public static int Show(Window owner, LibraryService lib, IReadOnlyList<string> roots, Category into, CategoryTree tree)
    {
        bool songs = into.Kind == TrackKind.Song;
        string name = tree.PathOf(into.Id), word = songs ? "song" : "file";
        int added = 0;

        var folders = new TreeList();
        var search = new TextBox { MinHeight = 26, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(search, "Type a part of a title or an artist");
        var loose = new CheckBox
        {
            Content = songs ? $"Only songs in no {CategoryUi.ListName(lib.GetCategoryLists(), into.List)} category yet" : "Only files in no category yet", VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, SelectionMode = DataGridSelectionMode.Extended };
        void Col(string header, string path, double width, bool star = false)
            => grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path, BindingMode.OneWay), Width = star ? new DataGridLength(width, DataGridLengthUnitType.Star) : new DataGridLength(width) });
        Col("Title", nameof(Row.Title), 1.6, true);
        Col("Artist", nameof(Row.Artist), 1.1, true);
        Col("Length", nameof(Row.Length), 66);
        Col("Category", nameof(Row.Category), 1.2, true);
        Col("Folder", nameof(Row.Folder), 1, true);
        var info = CategoryUi.Text("", size: 12, wrap: false);
        info.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
        info.TextTrimming = TextTrimming.CharacterEllipsis;
        info.Margin = new Thickness(0, 0, 12, 0);
        var add = Ui.Button($"Add to “{name}”", null, primary: true);
        add.Margin = new Thickness(0);
        var close = Ui.Button("Close", null, minWidth: 80);
        close.IsCancel = true;
        Window win = null!;
        List<Row> shown = new();

        void Load()
        {
            var q = new LibraryQuery { Kind = songs ? TrackKind.Song : null, Text = search.Text, Limit = MostRows };
            if (folders.Selected is { } f && f.Id != Everything) q.InFolder = f.Id;
            IReadOnlyList<LibraryTrack> found;
            try
            {
                found = lib.Search(q);
                if (loose.IsChecked == true) found = found.Where(t => songs ? t.CategoryIds.All(c => tree.Get(c)?.List != into.List) : t.CategoryIds.Count == 0).ToList();
            }
            catch (Exception ex) { info.Text = "The library could not be read: " + ex.Message; return; }
            grid.ItemsSource = shown = found.Select(t => new Row(t, t.Title, t.Artist,
                t.Duration.TotalHours >= 1 ? t.Duration.ToString(@"h\:mm\:ss") : t.Duration.ToString(@"m\:ss"),
                string.Join(", ", t.CategoryIds.Select(tree.PathOf).Where(p => p.Length > 0)), Path.GetFileName(Path.GetDirectoryName(t.Path)) ?? "")).ToList();
            Buttons();
        }
        void Buttons()
        {
            int n = grid.SelectedItems.Count;
            add.IsEnabled = n > 0;
            string words = shown.Count >= MostRows ? $"The first {MostRows:N0} are shown: choose a folder or search. " : $"{shown.Count:N0} shown. ";
            info.Text = (added > 0 ? $"{added:N0} added so far. " : "") + words + (n > 0 ? $"{n:N0} selected." : $"Select {word}s: hold Ctrl or Shift for several.");
        }
        void Add()
        {
            var paths = grid.SelectedItems.OfType<Row>().Select(r => r.Track.Path).ToList();
            if (paths.Count == 0) return;
            int at = grid.SelectedIndex, n;
            win.Cursor = new Cursor(StandardCursorType.Wait);
            try { n = lib.AddFilesToCategory(paths, into.Id); }
            catch (Exception ex) { info.Text = "Not added: " + ex.Message; return; }
            finally { win.Cursor = null; }
            added += n;
            Load();
            // (the next one is ready to be chosen)
            int next = loose.IsChecked == true ? at : at + paths.Count;
            if (shown.Count > 0) { grid.SelectedIndex = Math.Clamp(next, 0, shown.Count - 1); grid.ScrollIntoView(grid.SelectedItem, null); }
            info.Text = (n == 0 ? $"In “{name}” already. " : $"{n:N0} added to “{name}”. ") + (added > n ? $"{added:N0} added so far." : "");
        }

        var paths = lib.AllPaths();
        var rows = new List<TreeRow> { new(Everything, "Whole library", "Whole library", 0, false, paths.Count) };
        rows.AddRange(TreeModel.Folders(roots, paths));
        if (roots.Count == 1) folders.Model.Open.Add(roots[0]);
        folders.Set(rows, Everything);
        folders.Picked += Load;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => { timer.Stop(); Load(); };
        search.TextChanged += (_, _) => { timer.Stop(); timer.Start(); };
        loose.Click += (_, _) => Load();
        grid.SelectionChanged += (_, _) => Buttons();
        grid.DoubleTapped += (_, e) => { if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>(true) != null) Add(); };
        add.Click += (_, _) => Add();
        close.Click += (_, _) => win.Close();

        var icon = new Icon { Kind = "search", Width = 15, Height = 15, Margin = new Thickness(2, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Icon.ForegroundProperty, "MutedBrush");
        var top = new DockPanel { Margin = new Thickness(0, 0, 34, 8) };                 // (the ⓘ stands in the corner)
        DockPanel.SetDock(icon, Dock.Left);
        top.Children.Add(icon);
        DockPanel.SetDock(loose, Dock.Right);
        top.Children.Add(loose);
        top.Children.Add(search);

        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(add, Dock.Right);
        bar.Children.Add(add);
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        bar.Children.Add(info);

        var cols = new Grid();
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270), MinWidth = 160 });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 340 });
        cols.Children.Add(folders.Box);
        var split = new GridSplitter { Width = 10, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent, Focusable = false };
        Grid.SetColumn(split, 1);
        cols.Children.Add(split);
        Grid.SetColumn(grid, 2);
        cols.Children.Add(grid);

        var root = new DockPanel { Margin = new Thickness(16, 12, 16, 14) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(cols);

        win = Ui.Dialog(owner, $"Add {(songs ? "songs" : CategoryUi.KindPlural(into.Kind).ToLowerInvariant())} to “{name}”", 1020, 660, root);
        win.MinWidth = 700;
        win.MinHeight = 400;
        CornerHelp.Attach(win, WindowHelp.AddSongs);
        win.Loaded += (_, _) => search.Focus();
        win.Closed += (_, _) => timer.Stop();
        Load();
        Ui.ShowDialog(win, owner);
        return added;
    }
}
