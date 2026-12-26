using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Core.Models;
using IconControl = RadioPlayer.Controls.Icon;

namespace RadioPlayer;

/// <summary>
/// The playlist as in BK Audio Player: drag songs up and down to change the order (several at once, too), drop songs from
/// the Library or Finder / Explorer between two rows, and the right-click menu of a song (or of the selected songs).
/// </summary>
public partial class MainWindow
{
    private const string PlaylistRowsFormat = "RSC.PlaylistRows";
    /// <summary>Dragged songs say where they come from (the Library, a folder of it…), for the logs. Files from Finder / Explorer have none.</summary>
    private const string SourceFormat = "RSC.Source";
    /// <summary>The paths of songs dragged from a list of this window, one per line (in their order, folders too).</summary>
    private const string PathsFormat = "RSC.Paths";
    private static readonly DataFormat<string> RowsData = DataFormat.CreateStringApplicationFormat(PlaylistRowsFormat);
    private static readonly DataFormat<string> SourceData = DataFormat.CreateStringApplicationFormat(SourceFormat);
    private static readonly DataFormat<string> PathsData = DataFormat.CreateStringApplicationFormat(PathsFormat);
    private Point _plDownAt;
    private bool _plDragCandidate;
    private PlaylistItem? _plPressedSelected;   // a song of a selection of several was pressed: the selection stays for a drag
    private List<PlaylistItem>? _plDragRows;    // the songs being dragged inside the playlist (the drag itself only says "rows")
    private DropLineAdorner? _dropLine;
    private bool _rowRefreshQueued;
    private bool _plOrderChanged;               // songs changed places and the list on screen does not show it yet

    // =================================================================== the rows' look

    /// <summary>
    /// WPF's RowStyle of the playlist: a played song is grey, a missing file red, the song on air a green row in white bold
    /// (App.axaml's DataGridRow classes played / missing / current). The rows follow the songs as they change.
    /// </summary>
    private void StylePlaylistRows()
    {
        GridRowStyler.Attach(PlaylistGrid, o => o is PlaylistItem i ? PlaylistRowClasses(i) : Array.Empty<string>());
        foreach (var i in _playlist.Items) HookPlaylistRow(i);
        _playlist.Items.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Move) QueuePlaylistOrder();
            if (e.Action == NotifyCollectionChangedAction.Reset)
                foreach (var i in _playlist.Items) HookPlaylistRow(i);
            else if (e.NewItems != null)
                foreach (var i in e.NewItems.OfType<PlaylistItem>()) HookPlaylistRow(i);
            QueuePlaylistRowRefresh();
        };
    }

    /// <summary>
    /// Avalonia's DataGrid takes no notice when a song of the list only changes its place (WPF's moves the row): after a drag, the
    /// arrows, "Play next" or a sort it would go on showing the old order. So it reads the list again, once for all the moves of one
    /// action; the selection and the scroll position stay.
    /// </summary>
    private void QueuePlaylistOrder()
    {
        if (_plOrderChanged) return;
        _plOrderChanged = true;
        Dispatcher.UIThread.Post(ShowPlaylistOrder, DispatcherPriority.Normal);
    }

    /// <summary>Shows the songs in their new order now (before one of them is selected or scrolled to).</summary>
    private void ShowPlaylistOrder()
    {
        if (!_plOrderChanged) return;
        _plOrderChanged = false;
        PlaylistGrid.CollectionView?.Refresh();
        PlaylistGrid.UpdateLayout();            // (the rows are laid out again first, or a scroll to a song higher up would be lost)
        QueuePlaylistRowRefresh();
    }

    private static IEnumerable<string> PlaylistRowClasses(PlaylistItem i)
    {
        if (i.IsPlayed) yield return "played";
        if (i.IsMissing) yield return "missing";
        if (i.IsScheduled) yield return "scheduled";
        if (i.IsCurrent) yield return "current";
    }

    private void HookPlaylistRow(PlaylistItem i)
    {
        i.PropertyChanged -= PlaylistRow_PropertyChanged;
        i.PropertyChanged += PlaylistRow_PropertyChanged;
    }

    private void PlaylistRow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlaylistItem.IsPlayed) or nameof(PlaylistItem.IsMissing) or nameof(PlaylistItem.IsCurrent) or nameof(PlaylistItem.IsScheduled) or null or "")
            QueuePlaylistRowRefresh();
    }

    private void QueuePlaylistRowRefresh()
    {
        if (_rowRefreshQueued) return;
        _rowRefreshQueued = true;
        Dispatcher.UIThread.Post(() => { _rowRefreshQueued = false; GridRowStyler.Refresh(PlaylistGrid); }, DispatcherPriority.Background);
    }

    // =================================================================== the selection

    /// <summary>The selected songs, in the playlist's order.</summary>
    private List<PlaylistItem> SelectedPlaylistItems()
        => PlaylistGrid.SelectedItems.OfType<PlaylistItem>().Where(_playlist.Items.Contains)
                       .OrderBy(i => _playlist.Items.IndexOf(i)).ToList();

    private void SelectPlaylistItems(IReadOnlyCollection<PlaylistItem> items)
    {
        ShowPlaylistOrder();
        PlaylistGrid.SelectedItems.Clear();
        foreach (var i in items) PlaylistGrid.SelectedItems.Add(i);
        if (items.Count > 0) PlaylistGrid.ScrollIntoView(items.First(), null);
    }

    private static string Who(IReadOnlyList<PlaylistItem> list) => list.Count == 1 ? $"“{list[0].Title}”" : $"{list.Count} songs";

    // =================================================================== drag to change the order

    // (these three are WPF's Preview handlers: WireGridPointers wires them as tunnelling handlers; a bubbling call is ignored)

    private void Playlist_PreviewMouseDown(object? sender, PointerPressedEventArgs e)
    {
        if (e.Route != RoutingStrategies.Tunnel) return;
        _plDragCandidate = false;
        _plPressedSelected = null;
        if (!e.GetCurrentPoint(PlaylistGrid).Properties.IsLeftButtonPressed) return;
        var src = e.Source;
        if (FindAncestor<ScrollBar>(src) != null || FindAncestor<DataGridColumnHeader>(src) != null) return;
        if (FindAncestor<DataGridRow>(src) is not { DataContext: PlaylistItem item }) return;
        _plDragCandidate = true;
        _plDownAt = e.GetPosition(PlaylistGrid);
        // a press on a song of a selection of several keeps the selection, so all of them can be dragged together
        // (a click without dragging then selects only that song, as usual)
        if (e.ClickCount == 1 && PlaylistGrid.SelectedItems.Contains(item) && PlaylistGrid.SelectedItems.Count > 1 && e.KeyModifiers == KeyModifiers.None)
        {
            _plPressedSelected = item;
            PlaylistGrid.Focus();
            e.Handled = true;
        }
    }

    private void Playlist_PreviewMouseUp(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Route != RoutingStrategies.Tunnel) return;
        if (_plPressedSelected is { } item) PlaylistGrid.SelectedItem = item;
        _plPressedSelected = null;
        _plDragCandidate = false;
    }

    private async void Playlist_PreviewMouseMove(object? sender, PointerEventArgs e)
    {
        if (e.Route != RoutingStrategies.Tunnel || !_plDragCandidate) return;
        if (!e.GetCurrentPoint(PlaylistGrid).Properties.IsLeftButtonPressed) { _plDragCandidate = false; return; }
        var d = e.GetPosition(PlaylistGrid) - _plDownAt;
        if (Math.Abs(d.X) < DragDistance && Math.Abs(d.Y) < DragDistance) return;
        _plDragCandidate = false;
        _plPressedSelected = null;
        var items = SelectedPlaylistItems();
        if (items.Count == 0) return;
        _plDragRows = items;
        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(RowsData, items.Count.ToString()));
            await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
        }
        catch { /* (the system refused the drag: nothing moves) */ }
        finally
        {
            _plDragRows = null;
            HideDropLine();
        }
    }

    /// <summary>True for songs dragged inside the playlist (from this window).</summary>
    private bool IsRowsDrag(DragEventArgs e)
    {
        if (_plDragRows == null) return false;
        try { return e.DataTransfer.Contains(RowsData) || !DragHasPaths(e); }
        catch { return true; }          // (the songs are known here; the drag itself only says "rows")
    }

    private void Playlist_DragOver(object? sender, DragEventArgs e)
    {
        bool rows = IsRowsDrag(e), files = !rows && DragHasPaths(e);
        e.Handled = true;
        if (!rows && !files)
        {
            e.DragEffects = DragDropEffects.None;
            HideDropLine();
            return;
        }
        e.DragEffects = rows ? DragDropEffects.Move : DragDropEffects.Copy;
        ShowDropLine(e);
        AutoScrollPlaylist(e);
    }

    private void Playlist_DragLeave(object? sender, DragEventArgs e)
    {
        var p = e.GetPosition(PlaylistGrid);
        if (p.X < 0 || p.Y < 0 || p.X >= PlaylistGrid.Bounds.Width || p.Y >= PlaylistGrid.Bounds.Height) HideDropLine();
    }

    private async void Playlist_Drop(object? sender, DragEventArgs e)
    {
        int to = DropIndex(e, out _);
        HideDropLine();
        e.Handled = true;
        if (IsRowsDrag(e))
        {
            var rows = _plDragRows!;
            if (_playlist.MoveItems(rows, to))
            {
                SelectPlaylistItems(rows);
                SetStatus(rows.Count == 1 ? $"Moved “{rows[0].Title}”." : $"Moved {rows.Count} songs.");
            }
            return;
        }
        var paths = DroppedPaths(e);
        if (paths.Length > 0)
        {
            // MAC: files dropped from Finder (WPF: "Dropped from Windows Explorer")
            string source = DroppedText(e, SourceFormat) ?? (Ui.IsMac ? "Dropped from Finder" : "Dropped from Windows Explorer");
            // a folder: "Add as a folder — plays some songs in turn" or "Add all the songs" (as BK Audio Player)
            if (AskFolderDrop(paths, to, source, DroppedText(e, LibraryFolderFormat))) return;
            await AddPaths(paths, to, source);
        }
    }

    /// <summary>Where a drop lands: the index in the playlist, and the row whose top or bottom edge shows it.</summary>
    private int DropIndex(DragEventArgs e, out (DataGridRow Row, bool After)? line)
    {
        line = null;
        var row = FindAncestor<DataGridRow>(e.Source);
        if (row?.DataContext is PlaylistItem item && _playlist.Items.IndexOf(item) is var idx and >= 0)
        {
            bool after = e.GetPosition(row).Y > row.Bounds.Height / 2;
            line = (row, after);
            return idx + (after ? 1 : 0);
        }
        // below the last row (or an empty list): at the end
        int n = _playlist.Items.Count;
        if (n > 0 && ShownPlaylistRows().FirstOrDefault(r => ReferenceEquals(r.DataContext, _playlist.Items[n - 1])) is { } last)
            line = (last, true);
        return n;
    }

    /// <summary>The playlist rows on screen now (rows are reused while the list scrolls: only those showing a song).</summary>
    private IEnumerable<DataGridRow> ShownPlaylistRows()
        => PlaylistGrid.GetVisualDescendants().OfType<DataGridRow>()
                       .Where(r => r.IsVisible && r.DataContext is PlaylistItem && ReferenceEquals(r.FindAncestorOfType<DataGrid>(), PlaylistGrid));

    private void ShowDropLine(DragEventArgs e)
    {
        DropIndex(e, out var line);
        if (line is not { } l) { HideDropLine(); return; }
        if (_dropLine == null)
        {
            _dropLine = new DropLineAdorner(Ui.Brush("AccentBrush"));
            PlaylistGrid.SetValue(AdornerLayer.AdornerProperty, _dropLine);
        }
        double y = l.Row.TranslatePoint(new Point(0, l.After ? l.Row.Bounds.Height : 0), PlaylistGrid)?.Y ?? -1;
        _dropLine.SetY(y);
    }

    private void HideDropLine()
    {
        if (_dropLine == null) return;
        PlaylistGrid.ClearValue(AdornerLayer.AdornerProperty);
        _dropLine = null;
    }

    /// <summary>Near the top or the bottom edge while dragging: the list scrolls (by a row: the list has no scroll viewer of its own).</summary>
    private void AutoScrollPlaylist(DragEventArgs e)
    {
        double y = e.GetPosition(PlaylistGrid).Y, h = PlaylistGrid.Bounds.Height;
        if (y >= 44 && y <= h - 24) return;
        var shown = ShownPlaylistRows()
            .Select(r => (Row: r, Top: r.TranslatePoint(new Point(0, 0), PlaylistGrid)?.Y ?? double.NaN))
            .Where(x => !double.IsNaN(x.Top) && x.Top > -x.Row.Bounds.Height && x.Top < h)
            .Select(x => _playlist.Items.IndexOf((PlaylistItem)x.Row.DataContext!)).Where(i => i >= 0).ToList();
        if (shown.Count == 0) return;
        int to = y < 44 ? shown.Min() - 1 : shown.Max() + 1;
        if (to >= 0 && to < _playlist.Items.Count) PlaylistGrid.ScrollIntoView(_playlist.Items[to], null);
    }

    /// <summary>The line between two rows that shows where the dragged songs will land.</summary>
    private sealed class DropLineAdorner : Control
    {
        private readonly IPen _pen;
        private readonly IBrush _brush;
        private double _y = -1;

        public DropLineAdorner(IBrush brush)
        {
            IsHitTestVisible = false;
            _brush = brush;
            _pen = new Pen(brush, 2);
        }

        public void SetY(double y)
        {
            if (Math.Abs(_y - y) < 0.1) return;
            _y = y;
            InvalidateVisual();
        }

        public override void Render(DrawingContext dc)
        {
            if (_y < 0) return;
            double w = Bounds.Width;
            dc.DrawLine(_pen, new Point(8, _y), new Point(w - 6, _y));
            dc.DrawEllipse(_brush, null, new Point(6, _y), 3.5, 3.5);
        }
    }

    // =================================================================== dragging files (shared with the other lists of the window)

    /// <summary>
    /// Drags songs (files or folders) out of a list of this window: to the playlist or a jingle pad, which also learn where they
    /// come from (<paramref name="source"/>), or to Finder / Explorer as files (as WPF's FileDrop did).
    /// </summary>
    private async Task DragPaths(PointerEventArgs trigger, IReadOnlyList<string> paths, string? source)
    {
        var data = new DataTransfer();
        var words = DataTransferItem.Create(PathsData, string.Join("\n", paths));
        if (source != null) words.Set(SourceData, source);
        data.Add(words);
        foreach (var item in StorageItemsOf(paths)) data.Add(DataTransferItem.CreateFile(item));
        try { await DragDrop.DoDragDropAsync(trigger, data, DragDropEffects.Copy); }
        catch { /* (the system refused the drag) */ }
    }

    /// <summary>The most songs a drag also gives Finder as files on a Mac (each file is a drag item of its own there).</summary>
    private const int MaxDragFiles = 200;

    /// <summary>The files and folders as the system's storage items (for a drop outside the app); a path it cannot give is left out.</summary>
    private List<IStorageItem> StorageItemsOf(IEnumerable<string> paths)
    {
        var list = new List<IStorageItem>();
        if (StorageProvider is not { } sp) return list;
        // MAC: a drag of more songs than this carries no files for Finder (macOS would build a drag picture for each one before the
        // drag could start); inside the app nothing changes, as the playlist and the pads read the paths
        if (Ui.IsMac && paths.Skip(MaxDragFiles).Any()) return list;
        foreach (var p in paths)
        {
            try
            {
                IStorageItem? item = Directory.Exists(p) ? Ui.Wait(sp.TryGetFolderFromPathAsync(p))
                                   : File.Exists(p) ? Ui.Wait(sp.TryGetFileFromPathAsync(p)) : null;
                if (item != null) list.Add(item);
            }
            catch { /* (the playlist still gets it by its path) */ }
        }
        return list;
    }

    /// <summary>True when a drag brings files (from Finder / Explorer) or songs from a list of this window.</summary>
    private static bool DragHasPaths(DragEventArgs e)
    {
        try
        {
            if (e.DataTransfer.Contains(PathsData) || e.DataTransfer.Contains(DataFormat.File)) return true;
        }
        catch { /* (an odd drag: see below) */ }
#pragma warning disable CS0618 // a drag started with Avalonia's older IDataObject API
        try { return e.Data.Contains(DataFormats.Files) || e.Data.Contains(DataFormats.FileNames); }
        catch { return false; }
#pragma warning restore CS0618
    }

    /// <summary>The words a drag carries in a format of this app ("RSC.Source", "RSC.Folder"…), or null.</summary>
    private static string? DroppedText(DragEventArgs e, string format)
    {
        try
        {
            if (e.DataTransfer.TryGetValue(DataFormat.CreateStringApplicationFormat(format)) is { } s) return s;
        }
        catch { /* (see below) */ }
#pragma warning disable CS0618 // a drag started with Avalonia's older IDataObject API
        try { return e.Data.Get(format) as string; }
        catch { return null; }
#pragma warning restore CS0618
    }

    /// <summary>The paths a drag brings: songs from a list of this window (in their order), or files and folders from Finder / Explorer.</summary>
    private static string[] DroppedPaths(DragEventArgs e)
    {
        if (DroppedText(e, PathsFormat) is { Length: > 0 } words) return words.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var list = new List<string>();
        try
        {
            if (e.DataTransfer.TryGetFiles() is { } files)
                foreach (var f in files)
                    if (f.TryGetLocalPath() is { Length: > 0 } p) list.Add(p);
        }
        catch { /* (see below) */ }
        if (list.Count > 0) return list.ToArray();
#pragma warning disable CS0618 // a drag started with Avalonia's older IDataObject API
        try
        {
            if (e.Data.GetFiles() is { } old)
                foreach (var f in old)
                    if (f.TryGetLocalPath() is { Length: > 0 } p) list.Add(p);
            if (list.Count == 0 && e.Data.GetFileNames() is { } names) list.AddRange(names);
        }
        catch { /* nothing usable */ }
#pragma warning restore CS0618
        return list.ToArray();
    }

    // =================================================================== the right-click menu

    private void Playlist_ContextMenuOpening(object? sender, ContextRequestedEventArgs e)
    {
        var src = e.Source;
        if (FindAncestor<DataGridColumnHeader>(src) != null) return;              // the columns' own menu
        if (FindAncestor<DataGridRow>(src) is not { DataContext: PlaylistItem t })
        {
            e.Handled = true;                                                       // (no menu on the empty part of the list)
            return;
        }
        var menu = PlaylistGrid.ContextMenu ??= new ContextMenu();
        menu.Items.Clear();
        var sel = SelectedPlaylistItems();
        if (sel.Count > 1 && sel.Contains(t)) FillManyMenu(menu, sel);
        else
        {
            PlaylistGrid.SelectedItem = t;
            FillOneMenu(menu, t);
        }
    }

    private static MenuItem PlItem(string text, string icon, Action action, bool enabled = true, bool danger = false, bool reset = false)
    {
        var item = new MenuItem { Header = text, IsEnabled = enabled, Icon = new IconControl { Kind = icon, Width = 16, Height = 16 } };
        if (danger) item.SetResourceReference(ForegroundProperty, "DangerBrush");
        else if (reset) MarkReset(item);
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>
    /// A menu item that takes a setting off again ("No wait after it", "Play the whole song", "Cancel the set time"…) stands out
    /// in orange on an orange tint, bold, as in BK Audio Player: when a song has something set, the way back is seen at once.
    /// </summary>
    internal static void MarkReset(MenuItem item)
    {
        item.SetResourceReference(ForegroundProperty, "ResetBrush");
        item.SetResourceReference(BackgroundProperty, "ResetBgBrush");
        item.FontWeight = FontWeight.SemiBold;
    }

    private void FillOneMenu(ContextMenu menu, PlaylistItem t)
    {
        if (t.IsFolder) { FillFolderMenu(menu, t); return; }
        int i = _playlist.Items.IndexOf(t), n = _playlist.Items.Count;
        bool onAir = t == _playlist.CurrentItem && _engine.HasTrack;
        var one = new List<PlaylistItem> { t };

        // (the rows may move while the menu is open: each action finds the song again)
        bool Still() { if (_playlist.Items.Contains(t)) return true; SetStatus($"“{t.Title}” is no longer in the playlist."); return false; }

        menu.Items.Add(PlItem("Play", "playSmall", () => { if (Still()) _playlist.PlayItem(t); }));
        if (t != _playlist.CurrentItem)
            menu.Items.Add(PlItem("Play next", "playNext", () => { if (Still() && _playlist.PlayNext(one) > 0) { SelectPlaylistItems(one); SetStatus($"“{t.Title}” plays next."); } }));
        menu.Items.Add(PlItem("Move to top", "top", () => { if (Still()) MoveTo(one, 0); }, enabled: i > 0));
        menu.Items.Add(PlItem("Move to bottom", "bottom", () => { if (Still()) MoveTo(one, _playlist.Items.Count); }, enabled: i < n - 1));
        menu.Items.Add(new Separator());
        if (!onAir) AddAtItems(menu, one);
        AddTimingItems(menu, one);
        menu.Items.Add(new Separator());
        if (!string.IsNullOrEmpty(_settings.CueDeviceId))
            menu.Items.Add(PlItem("Pre-listen", "headphones", () => PrelistenFile(t.Path, CueTitleOf(t), t)));
        if (LibraryTrackOf(t) is { } lt)
            menu.Items.Add(lt.Bookmarked
                ? PlItem("Remove from favourites", "heartFill", () => SetFavourites(one, false), reset: true)
                : PlItem("Add to favourites", "heart", () => SetFavourites(one, true)));
        // MAC: "Show in Finder" (WPF: "Show in Explorer")
        menu.Items.Add(PlItem(Ui.IsMac ? "Show in Finder" : "Show in Explorer", "reveal", () => ShowInExplorer(t.Path), enabled: File.Exists(t.Path)));
        YtPlaylistItems(menu, t);
        menu.Items.Add(new Separator());
        menu.Items.Add(onAir
            ? PlItem("Remove from the playlist (it is on air)", "x", () => { }, enabled: false)
            : PlItem("Remove from the playlist", "x", () => { if (Still()) RemoveFromPlaylist(one); }, danger: true));
    }

    private void FillManyMenu(ContextMenu menu, List<PlaylistItem> list)
    {
        int n = list.Count;
        var title = PlItem($"{n} selected", "check", () => { }, enabled: false);
        menu.Items.Add(title);
        menu.Items.Add(new Separator());
        menu.Items.Add(PlItem("Play next", "playNext", () =>
        {
            int k = _playlist.PlayNext(list);
            if (k > 0) { SelectPlaylistItems(list.Where(_playlist.Items.Contains).ToList()); SetStatus($"{(k == 1 ? "1 song" : k + " songs")} will play next."); }
        }));
        menu.Items.Add(PlItem("Move to top", "top", () => MoveTo(list, 0)));
        menu.Items.Add(PlItem("Move to bottom", "bottom", () => MoveTo(list, _playlist.Items.Count)));
        menu.Items.Add(new Separator());
        var notOnAir = list.Where(x => !(x == _playlist.CurrentItem && _engine.HasTrack)).ToList();
        if (notOnAir.Count > 0) AddAtItems(menu, notOnAir);
        var songs = list.Where(x => !x.IsFolder).ToList();             // (a folder row has no part, wait or stop of its own)
        if (songs.Count > 0) AddTimingItems(menu, songs);
        menu.Items.Add(new Separator());
        if (list.Any(x => LibraryTrackOf(x) != null))
            menu.Items.Add(PlItem("Add to favourites", "heart", () => SetFavourites(list, true)));
        menu.Items.Add(PlItem($"Save the {n} as a playlist…", "save", () => SaveAsPlaylist(list)));
        menu.Items.Add(PlItem("Select all", "list", () => { PlaylistGrid.SelectAll(); SetStatus($"{_playlist.Items.Count} selected."); }));
        menu.Items.Add(PlItem("Clear the selection", "dot", () => PlaylistGrid.SelectedItems.Clear()));
        menu.Items.Add(new Separator());
        var removable = list.Where(x => !(x == _playlist.CurrentItem && _engine.HasTrack)).ToList();
        menu.Items.Add(PlItem(removable.Count == n ? $"Remove {n} from the playlist" : $"Remove {removable.Count} from the playlist (not the one on air)",
                              "x", () => RemoveFromPlaylist(removable), enabled: removable.Count > 0, danger: true));
    }

    /// <summary>"Play at a specific time…" (or the time that is set, and "Cancel the set time").</summary>
    private void AddAtItems(ContextMenu menu, List<PlaylistItem> list)
    {
        var t = list[0];
        bool one = list.Count == 1;
        menu.Items.Add(PlItem(one && t.PlayAt is { } at ? $"Plays at {at:HH:mm} — change…" : "Play at a specific time…", "clock",
                              () => OpenSongTiming(list, SongTimingWindow.Mode.At)));
        if (one && t.PlayAt != null)
            menu.Items.Add(PlItem("Cancel the set time", "undo", () =>
            {
                t.PlayAt = null;
                _playlist.TimingChanged();
                SetStatus($"“{t.Title}”: the set time is cancelled — it plays in its turn.");
            }, reset: true));
    }

    /// <summary>"Play only part of it…", "Wait after this song…" and their undo items, as BK Audio Player.</summary>
    private void AddTimingItems(ContextMenu menu, List<PlaylistItem> list)
    {
        var t = list[0];
        bool one = list.Count == 1;
        menu.Items.Add(PlItem(one && t.HasPart ? $"Plays only {t.PartWords} — change…" : "Play only part of it…",
                              "scissors", () => OpenSongTiming(list, SongTimingWindow.Mode.Part)));
        if (one && t.HasPart)
            menu.Items.Add(PlItem("Play the whole song", "undo", () =>
            {
                t.CutSeconds = 0;
                t.StartSeconds = 0;
                _playlist.TimingChanged();
                SetStatus($"“{t.Title}” plays to its end.");
            }, reset: true));
        menu.Items.Add(PlItem(one && t.HasWait ? $"Waits {SongTimingWindow.WaitWords(t)} after it — change…" : "Wait after this song…",
                              "hourglass", () => OpenSongTiming(list, SongTimingWindow.Mode.Wait)));
        if (one && t.HasWait)
            menu.Items.Add(PlItem("No wait after it", "undo", () =>
            {
                t.WaitSeconds = 0;
                t.WaitUntil = null;
                t.WaitNext = false;
                _playlist.TimingChanged();
                SetStatus($"After “{t.Title}” the next song plays at once.");
            }, reset: true));
        if (one && t.StopAfter)
            menu.Items.Add(PlItem("Don’t stop after it", "undo", () =>
            {
                t.StopAfter = false;
                _playlist.TimingChanged();
                SetStatus($"After “{t.Title}” the next song plays.");
            }, reset: true));
    }

    private void OpenSongTiming(List<PlaylistItem> list, SongTimingWindow.Mode mode)
    {
        var items = list.Where(_playlist.Items.Contains).ToList();
        if (items.Count == 0) return;
        var w = new SongTimingWindow(this, mode, items, _playlist, _settings.FadeOutSeconds, m => SetStatus(m));
        w.ShowDialog();
    }

    // =================================================================== the actions

    private void MoveTo(List<PlaylistItem> list, int to)
    {
        if (_playlist.MoveItems(list, to)) SelectPlaylistItems(list.Where(_playlist.Items.Contains).ToList());
    }

    private void RemoveFromPlaylist(List<PlaylistItem> list)
    {
        var gone = list.Where(_playlist.Items.Contains).Where(x => !(x == _playlist.CurrentItem && _engine.HasTrack)).ToList();
        if (gone.Count == 0) return;
        RememberRemoval();
        _playlist.Remove(gone);
        AfterRemoval(gone.Count == 1 ? $"Removed “{gone[0].Title}” from the playlist" : $"Removed {gone.Count} songs from the playlist");
    }

    // =================================================================== undo a removal (Ctrl+Z, Cmd+Z on a Mac), as BK Audio Player

    private List<PlaylistItem>? _undoBefore;     // the playlist before the last removal
    private List<PlaylistItem>? _undoAfter;      // and as the removal left it (Undo works while it is still so)
    private bool _undoHooked;

    private void RememberRemoval()
    {
        _undoBefore = _playlist.Items.ToList();
        _undoAfter = null;
    }

    private void AfterRemoval(string message)
    {
        if (_undoBefore == null) return;
        _undoAfter = _playlist.Items.ToList();
        if (!_undoHooked)
        {
            _undoHooked = true;
            _playlist.Items.CollectionChanged += (_, _) => SyncUndo();
        }
        PlaylistUndo.IsVisible = true;
        SetStatus(message + Ui.KeyText(" — Undo (Ctrl+Z) puts them back."));
    }

    /// <summary>The playlist changed in another way since the removal: Undo is no longer offered.</summary>
    private void SyncUndo()
    {
        if (_undoAfter == null || _playlist.Items.SequenceEqual(_undoAfter)) return;
        _undoBefore = _undoAfter = null;
        PlaylistUndo.IsVisible = false;
    }

    private void PlaylistUndo_Click(object? sender, RoutedEventArgs e) => UndoRemoval();

    private void UndoRemoval()
    {
        SyncUndo();
        if (_undoBefore is not { } before) return;
        var back = before.Where(i => !_playlist.Items.Contains(i)).ToList();
        _undoBefore = _undoAfter = null;
        PlaylistUndo.IsVisible = false;
        _playlist.Restore(before);
        SelectPlaylistItems(back);
        SetStatus(back.Count == 1 ? $"“{back[0].Title}” is back in the playlist." : $"{back.Count} songs are back in the playlist.");
    }

    // =================================================================== the selection bar

    private void Playlist_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        int n = PlaylistGrid.SelectedItems.Count;
        PlaylistSelBar.IsVisible = n > 1;
        PlaylistSelCount.Text = $"{n} selected";
    }

    private void SelNext_Click(object? sender, RoutedEventArgs e)
    {
        var list = SelectedPlaylistItems();
        int k = _playlist.PlayNext(list);
        if (k == 0) return;
        SelectPlaylistItems(list.Where(_playlist.Items.Contains).ToList());
        SetStatus($"{(k == 1 ? "1 song" : k + " songs")} will play next.");
    }

    private void SelTop_Click(object? sender, RoutedEventArgs e) => MoveTo(SelectedPlaylistItems(), 0);
    private void SelBottom_Click(object? sender, RoutedEventArgs e) => MoveTo(SelectedPlaylistItems(), _playlist.Items.Count);
    private void SelRemove_Click(object? sender, RoutedEventArgs e) => RemoveFromPlaylist(SelectedPlaylistItems());
    private void SelNone_Click(object? sender, RoutedEventArgs e) => PlaylistGrid.SelectedItems.Clear();

    // =================================================================== the tools menu

    private void PlaylistTools_Click(object? sender, RoutedEventArgs e)
    {
        var items = _playlist.Items;
        var cur = _playlist.CurrentItem != null && items.Contains(_playlist.CurrentItem) ? _playlist.CurrentItem : null;
        var played = items.Where(i => i.IsPlayed && i != cur).ToList();
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        menu.Items.Add(PlItem("Remove duplicates", "list", () =>
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (cur != null) seen.Add(cur.Path);                          // the playing song always stays
            var dupes = items.Where(i => i != cur && !seen.Add(i.Path)).ToList();
            if (dupes.Count == 0) { SetStatus("No duplicates found."); return; }
            RemoveFromPlaylist(dupes);
        }, enabled: items.Count > 1));
        menu.Items.Add(PlItem("Remove played songs", "x", () => RemoveFromPlaylist(played), enabled: played.Count > 0));
        menu.Items.Add(new Separator());
        menu.Items.Add(PlItem("Shuffle the order (once)", "shuffle", () =>
        {
            _playlist.Shuffle();
            SetStatus("Playlist shuffled — the playing song and the played ones keep their places.");
        }, enabled: items.Count > 1));
        menu.Items.Add(PlItem("Sort by name (A–Z)", "list", () => ReorderComing(l => l.OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase).ToList(), "sorted by name")));
        menu.Items.Add(PlItem("Sort by folder", "folder", () => ReorderComing(l => l
            .OrderBy(i => Path.GetDirectoryName(i.Path) ?? "", StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(i => Path.GetFileName(i.Path), StringComparer.CurrentCultureIgnoreCase).ToList(), "sorted by folder")));
        menu.Items.Add(PlItem("Reverse the order", "undo", () => ReorderComing(l => Enumerable.Reverse(l).ToList(), "reversed")));
        menu.Items.Add(new Separator());
        menu.Items.Add(PlItem("Add a folder…", "folder", () => AddFolder_Click(this, new RoutedEventArgs())));
        menu.Items.Add(PlItem("Add a folder (plays some songs in turn)…", "folder", AddFolderEntry_Click));
        menu.Items.Add(PlItem("Add from the database…", "database", () => AddFromDatabase_Click(this, new RoutedEventArgs())));
        menu.Items.Add(PlItem("Save the playlist…", "save", () => SavePlaylist_Click(this, new RoutedEventArgs()), enabled: items.Count > 0));
        menu.Items.Add(new Separator());
        menu.Items.Add(PlItem("Clear the playlist", "trash", () => Clear_Click(this, new RoutedEventArgs()), enabled: items.Count > 0, danger: true));
        menu.Open(sender as Control ?? PlaylistGrid);
    }

    /// <summary>Sorts or reverses the songs after the playing one (all of them when nothing plays); the played ones above stay.</summary>
    private void ReorderComing(Func<List<PlaylistItem>, List<PlaylistItem>> how, string what)
    {
        var items = _playlist.Items.ToList();
        int from = _playlist.CurrentItem is { } c && items.Contains(c) ? items.IndexOf(c) + 1 : 0;
        if (items.Count - from < 2) { SetStatus("There is nothing to put in order after the playing song."); return; }
        var order = items.Take(from).Concat(how(items.Skip(from).ToList())).ToList();
        if (_playlist.SetOrder(order))
            SetStatus(from > 0 ? $"The songs after the playing one are {what}." : $"Playlist {what}.");
    }

    /// <summary>Ctrl+Z (Cmd+Z on a Mac): puts back the songs just removed from the playlist.</summary>
    private void PlaylistKeys(object? sender, KeyEventArgs e)
    {
        if (e.Handled || FocusManager?.GetFocusedElement() is TextBox) return;
        if (e.Key == Key.Z && e.KeyModifiers == Ui.CmdKey && _undoBefore != null)
        {
            UndoRemoval();
            e.Handled = true;
        }
    }

    private LibraryTrack? LibraryTrackOf(PlaylistItem item)
    {
        try { return _library.Get(item.Path); }
        catch { return null; }
    }

    /// <summary>Favourites are the Library's bookmarks (only songs of the Library can be favourites).</summary>
    private void SetFavourites(List<PlaylistItem> list, bool on)
    {
        var paths = list.Select(LibraryTrackOf).Where(x => x != null && x.Bookmarked != on).Select(x => x!.Path).ToList();
        if (paths.Count == 0)
        {
            SetStatus(on ? "They are already favourites." : "It is not a favourite.");
            return;
        }
        _library.MassUpdate(paths, new TrackPatch { Bookmarked = on });
        SetStatus(on ? (paths.Count == 1 ? $"Added “{list.First(x => x.Path == paths[0]).Title}” to the favourites." : $"Added {paths.Count} songs to the favourites.")
                     : $"Removed “{list[0].Title}” from the favourites.");
        UpdateFav(_playlist.CurrentItem);
        RunSearch();
    }

    private void SaveAsPlaylist(List<PlaylistItem> list)
    {
        var file = Ui.SaveFile(this, null, "songs.m3u8", ("M3U playlist", new[] { "m3u8" }));
        if (file == null) return;
        try
        {
            _playlist.Save(file, list);
            SetStatus($"Saved {list.Count} songs as {Path.GetFileName(file)}.");
        }
        catch (Exception ex) { SetStatus("Could not save: " + ex.Message, true); }
    }

    /// <summary>Shows the file selected in Finder (Explorer on Windows).</summary>
    private void ShowInExplorer(string path)
    {
        try { Ui.RevealInFinder(path); }
        catch (Exception ex) { SetStatus((Ui.IsMac ? "Could not open Finder: " : "Could not open Explorer: ") + ex.Message, true); }
    }

}
