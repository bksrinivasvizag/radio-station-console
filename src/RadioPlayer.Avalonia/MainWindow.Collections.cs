using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using IconControl = RadioPlayer.Controls.Icon;
using RadioPlayer.Core.Models;

namespace RadioPlayer;

/// <summary>
/// Favourites, Recently played and Most played as tabs of their own, beside Library and YouTube (they can be moved to the other
/// box or hidden like every tab). Each lists its songs with a box to find one, and the songs can be double-clicked or dragged
/// into the playlist, played next, pre-listened, made or unmade favourites, or shown in Explorer.
/// </summary>
public partial class MainWindow
{
    private sealed class CollTab
    {
        public required string Id { get; init; }           // the tab id: "favourites", "recent", "most"
        public required string Coll { get; init; }         // the list: "fav", "recent", "most"
        public required string Name { get; init; }         // the tab's name, and the "picked from" of its songs
        public required Grid Panel { get; init; }
        public required DataGrid Grid { get; init; }
        public required TextBox Filter { get; init; }
        public required TextBlock Count { get; init; }
        public required TextBlock Empty { get; init; }
        public IReadOnlyList<LibraryTrack> All { get; set; } = Array.Empty<LibraryTrack>();
    }

    private CollTab[] _collTabs = Array.Empty<CollTab>();
    private readonly DispatcherTimer _collRefresh = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private Point _collDownAt;
    private bool _collDragCandidate;

    /// <summary>How far the pointer moves with the button down before a drag starts (WPF: SystemParameters.MinimumHorizontalDragDistance).</summary>
    private const double CollDragDistance = 4;

    /// <summary>Makes the three tab pages and puts them in the hidden parking grid (the layout then moves them into their box).</summary>
    private IEnumerable<TabPage> MakeCollectionTabs()
    {
        _collTabs = new[]
        {
            BuildCollTab("favourites", "fav", "Favourites", "FAVOURITES",
                "No favourites yet. Press the heart (F) while a song plays, or right-click songs in the playlist or the Library."),
            BuildCollTab("recent", "recent", "Recent", "RECENTLY PLAYED",
                "Nothing from the Library has played yet. Songs show here, the last played first, once they have been on air."),
            BuildCollTab("most", "most", "Most played", "MOST PLAYED",
                "Nothing from the Library has played yet. Songs show here, the most played first, once they have been on air."),
        };
        _collRefresh.Tick += (_, _) =>
        {
            _collRefresh.Stop();
            foreach (var t in _collTabs) if (CollShown(t.Panel)) RefreshCollTab(t);
        };
        foreach (var t in _collTabs)
        {
            Parking.Children.Add(t.Panel);
            _vis.AddGrid(t.Grid, "coll-" + t.Id, $"Columns — {t.Name}");
            _vis.CollectFrom(t.Panel);
        }
        return _collTabs.Select(t => new TabPage(t.Id, t.Name, t.Panel));
    }

    /// <summary>The lists changed (a song played, a favourite was set): read the ones that are showing again, soon.</summary>
    private void QueueCollectionsRefresh()
    {
        _collRefresh.Stop();
        _collRefresh.Start();
    }

    /// <summary>
    /// WPF's IsVisible: the tab page is on screen (in a box, its tab open, and every parent shown). A page in the hidden parking grid
    /// or out of the window is not.
    /// </summary>
    private static bool CollShown(Control panel) => panel.IsEffectivelyVisible && TopLevel.GetTopLevel(panel) != null;

    // =================================================================== building a tab

    private CollTab BuildCollTab(string id, string coll, string name, string title, string emptyText)
    {
        var panel = new Grid { Margin = new Thickness(8) };
        foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            panel.RowDefinitions.Add(new RowDefinition { Height = h });

        // header: the name and how many songs
        var header = new DockPanel { Margin = new Thickness(2, 0, 0, 6) };
        header.Children.Add(new TextBlock { Text = title, Theme = Ui.Theme("SectionTitle") });
        var count = new TextBlock { Theme = Ui.Theme("ChipText") };
        header.Children.Add(new Border
        {
            Theme = Ui.Theme("Chip"), Margin = new Thickness(10, 0, 0, 0), CornerRadius = new CornerRadius(9),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Child = count,
        });
        panel.Children.Add(header);

        // a box to find a song in the list, in the same row
        var findRow = new DockPanel { Margin = new Thickness(12, 0, 0, 0) };
        Vis.SetOption(findRow, $"{name}|Search box");
        var findIcon = new IconControl { Kind = "search", Width = 15, Height = 15, Margin = new Thickness(2, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        findIcon.SetResourceReference(IconControl.ForegroundProperty, "MutedBrush");
        DockPanel.SetDock(findIcon, Dock.Left);
        findRow.Children.Add(findIcon);
        var filter = new TextBox { MinHeight = 24, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(filter, $"Type part of a title or an artist to find it in {name.ToLowerInvariant()}");
        var filterHost = new Grid();
        filterHost.Children.Add(filter);
        AddSearchClear(filter, filterHost);
        findRow.Children.Add(filterHost);
        header.Children.Add(findRow);          // (beside the count: the list gets the row)

        // the songs (the DataGrid shows only the rows on screen, however long the list)
        var grid = new DataGrid { BorderThickness = new Thickness(0), SelectionMode = DataGridSelectionMode.Extended };
        var dur = Ui.Find("Dur") as IValueConverter;
        DataGridTextColumn Col(string header, string path, DataGridLength width, string? format = null, IValueConverter? conv = null)
            => new() { Header = header, Width = width, Binding = new Binding(path, BindingMode.OneWay) { StringFormat = format, Converter = conv } };
        var titleCol = Col("Title", "Title", new DataGridLength(1.4, DataGridLengthUnitType.Star));
        var artistCol = Col("Artist", "Artist", new DataGridLength(1, DataGridLengthUnitType.Star));
        var timeCol = Col("Time", "Duration", new DataGridLength(52), conv: dur);
        var playsCol = Col("Plays", "PlayCount", new DataGridLength(52));
        var lastCol = Col("Last played", "LastPlayed", new DataGridLength(98), "{0:dd MMM HH:mm}");
        var catCol = Col("Category", "CategoryName", new DataGridLength(0.8, DataGridLengthUnitType.Star));
        var cols = coll switch
        {
            "recent" => new[] { lastCol, titleCol, artistCol, timeCol, playsCol, catCol },
            "most" => new[] { playsCol, titleCol, artistCol, timeCol, lastCol, catCol },
            _ => new[] { titleCol, artistCol, timeCol, catCol, playsCol, lastCol },
        };
        foreach (var c in cols) grid.Columns.Add(c);
        Grid.SetRow(grid, 2);
        panel.Children.Add(grid);

        var empty = new TextBlock
        {
            Text = emptyText, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(24),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false,
            IsVisible = false,
        };
        empty.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        Grid.SetRow(empty, 2);
        panel.Children.Add(empty);

        var tab = new CollTab { Id = id, Coll = coll, Name = name, Panel = panel, Grid = grid, Filter = filter, Count = count, Empty = empty };

        // the buttons under the list
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        Vis.SetOption(buttons, $"{name}|Buttons under the list");
        Button Btn(string text, string tip, Action click)
        {
            var b = new Button { Content = text, Theme = Ui.Theme("SmallButton"), Margin = new Thickness(0, 0, 6, 6) };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => click();
            buttons.Children.Add(b);
            return b;
        }
        Btn("Add to playlist", "Put the selected songs at the end of the playlist (or double-click a song, or drag songs to the playlist)", () => CollAdd(tab, false));
        Btn("Play next", "Put the selected songs right after the song on air", () => CollAdd(tab, true));
        Btn("Pre-listen", "Hear the selected song on the pre-listen sound card, not on air", () => CollPrelisten(tab));
        if (coll == "fav") Btn("Remove from favourites", "Take the selected songs out of the favourites (they stay in the Library)", () => CollSetFav(tab, false));
        else Btn("Add to favourites", "Make the selected songs favourites", () => CollSetFav(tab, true));
        Grid.SetRow(buttons, 3);
        panel.Children.Add(buttons);

        // what the user does with it
        filter.TextChanged += (_, _) => { MarkSearch(filter, findIcon, (filter.Text ?? "").Length > 0); ApplyCollFilter(tab); };
        // (WPF: IsVisibleChanged. The layout shows a page by moving it into a box and making it visible: either reads the list again,
        // once, when the page is on screen)
        bool shownQueued = false;
        void PageShown()
        {
            if (shownQueued) return;
            shownQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                shownQueued = false;
                if (CollShown(panel)) RefreshCollTab(tab);
            }, DispatcherPriority.Background);
        }
        panel.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty && panel.IsVisible) PageShown(); };
        panel.AttachedToVisualTree += (_, _) => PageShown();
        grid.AddHandler(DoubleTappedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true) != null) CollAdd(tab, false);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        grid.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _collDragCandidate = e.GetCurrentPoint(grid).Properties.IsLeftButtonPressed
                                 && (e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true) != null;
            _collDownAt = e.GetPosition(null);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        grid.AddHandler(PointerMovedEvent, (_, e) => CollDragMove(tab, e), RoutingStrategies.Tunnel, handledEventsToo: true);
        // (a right-click on a column name opens the columns' own menu instead: VisibilityManager takes it first)
        var menu = new ContextMenu();
        menu.Opening += (_, e) => FillCollMenu(tab, e);
        grid.ContextMenu = menu;
        return tab;
    }

    // =================================================================== showing the songs

    private void RefreshCollTab(CollTab t)
    {
        try { t.All = CollTracks(t.Coll); }
        catch (Exception ex)
        {
            t.All = Array.Empty<LibraryTrack>();
            t.Count.Text = "Library error: " + ex.Message;
            return;
        }
        ApplyCollFilter(t);
    }

    private void ApplyCollFilter(CollTab t)
    {
        var words = (t.Filter.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var list = words.Length == 0 ? t.All.ToList()
            : t.All.Where(x => words.All(w => $"{x.Title} {x.Artist} {x.Album} {Path.GetFileName(x.Path)}".Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList();

        // keep the selection when the list is read again (a song started, a favourite was set)
        var keep = t.Grid.SelectedItems.OfType<LibraryTrack>().Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        t.Grid.ItemsSource = list;
        if (keep.Count > 0)
            foreach (var x in list.Where(x => keep.Contains(x.Path))) t.Grid.SelectedItems.Add(x);

        string songs = t.All.Count == 1 ? "1 song" : $"{t.All.Count} songs";
        t.Count.Text = words.Length == 0 ? songs : $"{list.Count} of {songs}";
        t.Empty.IsVisible = t.All.Count == 0;
    }

    private List<LibraryTrack> CollSelection(CollTab t) => t.Grid.SelectedItems.OfType<LibraryTrack>().ToList();

    // =================================================================== actions

    private void CollAdd(CollTab t, bool next)
    {
        var list = CollSelection(t);
        if (list.Count == 0) { SetStatus("Select songs in the list first."); return; }
        if (next) _playlist.InsertTracksAfterCurrent(list, CollName(t.Coll));
        else _playlist.AddTracks(list, CollName(t.Coll));
        string what = list.Count == 1 ? $"“{list[0].Title}”" : $"{list.Count} songs";
        string from = CollName(t.Coll).ToLowerInvariant();
        SetStatus(next ? $"{what} from {from} play next." : $"Added {what} from {from} to the playlist.");
    }

    private void CollPrelisten(CollTab t)
    {
        if (CollSelection(t).FirstOrDefault() is { } x) PrelistenFile(x.Path, x.Title);
        else SetStatus("Select a song in the list first.");
    }

    private void CollSetFav(CollTab t, bool on)
    {
        var list = CollSelection(t);
        var paths = list.Where(x => x.Bookmarked != on).Select(x => x.Path).ToList();
        if (list.Count == 0) { SetStatus("Select songs in the list first."); return; }
        if (paths.Count == 0) { SetStatus(on ? "They are already favourites." : "They are not favourites."); return; }
        try { _library.MassUpdate(paths, new TrackPatch { Bookmarked = on }); }
        catch (Exception ex) { SetStatus("Could not change the favourites: " + ex.Message, true); return; }
        string what = paths.Count == 1 ? $"“{list.First(x => x.Path == paths[0]).Title}”" : $"{paths.Count} songs";
        SetStatus(on ? $"Added {what} to the favourites." : $"Took {what} out of the favourites.");
        UpdateFav(_playlist.CurrentItem);
        RunSearch();                                   // (reads the Library and these lists again)
    }

    private void CollClearFavourites(CollTab t)
    {
        int n = t.All.Count;
        if (n == 0) return;
        if (!Ui.Confirm(this, $"Take all {n} song(s) out of the favourites?\n\nThe songs themselves stay in the Library.")) return;
        try { _library.MassUpdate(t.All.Select(x => x.Path).ToList(), new TrackPatch { Bookmarked = false }); }
        catch (Exception ex) { SetStatus("Could not change the favourites: " + ex.Message, true); return; }
        SetStatus("The favourites were cleared.");
        UpdateFav(_playlist.CurrentItem);
        RunSearch();
    }

    /// <summary>The list's right-click menu, filled as it opens (WPF: ContextMenuOpening; e.Cancel = WPF's e.Handled: no menu).</summary>
    private void FillCollMenu(CollTab t, CancelEventArgs e)
    {
        var menu = t.Grid.ContextMenu!;
        menu.Items.Clear();
        var list = CollSelection(t);
        if (list.Count == 0 && t.All.Count == 0) { e.Cancel = true; return; }
        bool any = list.Count > 0;
        string what = list.Count == 1 ? "" : $" ({list.Count})";
        menu.Items.Add(PlItem("Add to playlist" + what, "plus", () => CollAdd(t, false), enabled: any));
        menu.Items.Add(PlItem("Play next" + what, "playNext", () => CollAdd(t, true), enabled: any));
        menu.Items.Add(PlItem("Pre-listen", "headphones", () => CollPrelisten(t), enabled: any));
        menu.Items.Add(new Separator());
        bool allFav = any && list.All(x => x.Bookmarked);
        menu.Items.Add(allFav
            ? PlItem("Remove from favourites", "heart", () => CollSetFav(t, false), reset: true)
            : PlItem("Add to favourites", "heartFill", () => CollSetFav(t, true), enabled: any));
        // MAC: Finder instead of Windows Explorer (the same action: the file shown selected in its folder)
        menu.Items.Add(PlItem(Ui.IsMac ? "Show in Finder" : "Show in Windows Explorer", "reveal", () => ShowInExplorer(list[0].Path), enabled: list.Count == 1));
        if (t.Coll == "fav")
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(PlItem("Clear all favourites…", "trash", () => CollClearFavourites(t), enabled: t.All.Count > 0, danger: true));
        }
    }

    /// <summary>Dragging songs out of the list into the playlist (they say where they came from, for the logs).</summary>
    private async void CollDragMove(CollTab t, PointerEventArgs e)
    {
        if (!_collDragCandidate || !e.GetCurrentPoint(t.Grid).Properties.IsLeftButtonPressed) return;
        var d = e.GetPosition(null) - _collDownAt;
        if (Math.Abs(d.X) < CollDragDistance && Math.Abs(d.Y) < CollDragDistance) return;
        _collDragCandidate = false;
        var paths = CollSelection(t).Select(x => x.Path).ToArray();
        if (paths.Length == 0) return;
        await DragPaths(e, paths, CollName(t.Coll));        // (MainWindow.Playlist.cs: the paths, where they came from, the files)
    }
}
