using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using RadioPlayer.Core.Models;
using IconControl = RadioPlayer.Controls.Icon;

namespace RadioPlayer;

/// <summary>
/// The playlist as in BK Audio Player: drag songs up and down to change the order (several at once, too), drop songs from
/// the Library or Explorer between two rows, and the right-click menu of a song (or of the selected songs).
/// </summary>
public partial class MainWindow
{
    private const string PlaylistRowsFormat = "RSC.PlaylistRows";
    /// <summary>Dragged songs say where they come from (the Library, a folder of it…), for the logs. Files from Explorer have none.</summary>
    private const string SourceFormat = "RSC.Source";
    private Point _plDownAt;
    private bool _plDragCandidate;
    private PlaylistItem? _plPressedSelected;   // a song of a selection of several was pressed: the selection stays for a drag
    private DropLineAdorner? _dropLine;
    private ScrollViewer? _plScroll;

    // =================================================================== the selection

    /// <summary>The selected songs, in the playlist's order.</summary>
    private List<PlaylistItem> SelectedPlaylistItems()
        => PlaylistGrid.SelectedItems.OfType<PlaylistItem>().Where(_playlist.Items.Contains)
                       .OrderBy(i => _playlist.Items.IndexOf(i)).ToList();

    private void SelectPlaylistItems(IReadOnlyCollection<PlaylistItem> items)
    {
        PlaylistGrid.SelectedItems.Clear();
        foreach (var i in items) PlaylistGrid.SelectedItems.Add(i);
        if (items.Count > 0) PlaylistGrid.ScrollIntoView(items.First());
    }

    private static string Who(IReadOnlyList<PlaylistItem> list) => list.Count == 1 ? $"“{list[0].Title}”" : $"{list.Count} songs";

    // =================================================================== drag to change the order

    private void Playlist_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _plDragCandidate = false;
        _plPressedSelected = null;
        var src = e.OriginalSource as DependencyObject;
        if (FindAncestor<ScrollBar>(src) != null || FindAncestor<DataGridColumnHeader>(src) != null) return;
        if (FindAncestor<DataGridRow>(src) is not { Item: PlaylistItem item } row) return;
        _plDragCandidate = true;
        _plDownAt = e.GetPosition(PlaylistGrid);
        // a press on a song of a selection of several keeps the selection, so all of them can be dragged together
        // (a click without dragging then selects only that song, as usual)
        if (e.ClickCount == 1 && row.IsSelected && PlaylistGrid.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            _plPressedSelected = item;
            PlaylistGrid.Focus();
            e.Handled = true;
        }
    }

    private void Playlist_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_plPressedSelected is { } item)
        {
            PlaylistGrid.SelectedItem = item;
            PlaylistGrid.CurrentItem = item;
        }
        _plPressedSelected = null;
        _plDragCandidate = false;
    }

    private void Playlist_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_plDragCandidate) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _plDragCandidate = false; return; }
        var d = e.GetPosition(PlaylistGrid) - _plDownAt;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _plDragCandidate = false;
        _plPressedSelected = null;
        var items = SelectedPlaylistItems();
        if (items.Count == 0) return;
        try { DragDrop.DoDragDrop(PlaylistGrid, new DataObject(PlaylistRowsFormat, items), DragDropEffects.Move); }
        finally { HideDropLine(); }
    }

    private void Playlist_DragOver(object sender, DragEventArgs e)
    {
        bool rows = e.Data.GetDataPresent(PlaylistRowsFormat), files = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Handled = true;
        if (!rows && !files)
        {
            e.Effects = DragDropEffects.None;
            HideDropLine();
            return;
        }
        e.Effects = rows ? DragDropEffects.Move : DragDropEffects.Copy;
        ShowDropLine(e);
        AutoScrollPlaylist(e);
    }

    private void Playlist_DragLeave(object sender, DragEventArgs e)
    {
        var p = e.GetPosition(PlaylistGrid);
        if (p.X < 0 || p.Y < 0 || p.X >= PlaylistGrid.ActualWidth || p.Y >= PlaylistGrid.ActualHeight) HideDropLine();
    }

    private async void Playlist_Drop(object sender, DragEventArgs e)
    {
        int to = DropIndex(e, out _);
        HideDropLine();
        e.Handled = true;
        if (e.Data.GetData(PlaylistRowsFormat) is List<PlaylistItem> rows)
        {
            if (_playlist.MoveItems(rows, to))
            {
                SelectPlaylistItems(rows);
                SetStatus(rows.Count == 1 ? $"Moved “{rows[0].Title}”." : $"Moved {rows.Count} songs.");
            }
            return;
        }
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            string source = e.Data.GetData(SourceFormat) as string ?? "Dropped from Windows Explorer";
            // a folder: "Add as a folder — plays some songs in turn" or "Add all the songs" (as BK Audio Player)
            if (AskFolderDrop(paths, to, source, e.Data.GetDataPresent(LibraryFolderFormat) ? e.Data.GetData(LibraryFolderFormat) as string : null)) return;
            await AddPaths(paths, to, source);
        }
    }

    /// <summary>Where a drop lands: the index in the playlist, and the row whose top or bottom edge shows it.</summary>
    private int DropIndex(DragEventArgs e, out (DataGridRow Row, bool After)? line)
    {
        line = null;
        var row = FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject);
        if (row?.Item is PlaylistItem item && _playlist.Items.IndexOf(item) is var idx and >= 0)
        {
            bool after = e.GetPosition(row).Y > row.ActualHeight / 2;
            line = (row, after);
            return idx + (after ? 1 : 0);
        }
        // below the last row (or an empty list): at the end
        int n = _playlist.Items.Count;
        if (n > 0 && PlaylistGrid.ItemContainerGenerator.ContainerFromIndex(n - 1) is DataGridRow last && last.IsVisible)
            line = (last, true);
        return n;
    }

    private void ShowDropLine(DragEventArgs e)
    {
        DropIndex(e, out var line);
        if (line is not { } l) { HideDropLine(); return; }
        if (_dropLine == null)
        {
            var layer = AdornerLayer.GetAdornerLayer(PlaylistGrid);
            if (layer == null) return;
            _dropLine = new DropLineAdorner(PlaylistGrid, (Brush)FindResource("AccentBrush"));
            layer.Add(_dropLine);
        }
        double y = l.Row.TranslatePoint(new Point(0, l.After ? l.Row.ActualHeight : 0), PlaylistGrid).Y;
        _dropLine.SetY(y);
    }

    private void HideDropLine()
    {
        if (_dropLine == null) return;
        AdornerLayer.GetAdornerLayer(PlaylistGrid)?.Remove(_dropLine);
        _dropLine = null;
    }

    /// <summary>Near the top or the bottom edge while dragging: the list scrolls.</summary>
    private void AutoScrollPlaylist(DragEventArgs e)
    {
        _plScroll ??= FindChild<ScrollViewer>(PlaylistGrid);
        if (_plScroll == null) return;
        double y = e.GetPosition(PlaylistGrid).Y, h = PlaylistGrid.ActualHeight;
        if (y < 44) _plScroll.LineUp();
        else if (y > h - 24) _plScroll.LineDown();
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var c = VisualTreeHelper.GetChild(parent, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } found) return found;
        }
        return null;
    }

    /// <summary>The line between two rows that shows where the dragged songs will land.</summary>
    private sealed class DropLineAdorner : Adorner
    {
        private readonly Pen _pen;
        private readonly Brush _brush;
        private double _y = -1;

        public DropLineAdorner(UIElement element, Brush brush) : base(element)
        {
            IsHitTestVisible = false;
            _brush = brush;
            _pen = new Pen(brush, 2);
            _pen.Freeze();
        }

        public void SetY(double y)
        {
            if (Math.Abs(_y - y) < 0.1) return;
            _y = y;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_y < 0) return;
            double w = AdornedElement.RenderSize.Width;
            dc.DrawLine(_pen, new Point(8, _y), new Point(w - 6, _y));
            dc.DrawEllipse(_brush, null, new Point(6, _y), 3.5, 3.5);
        }
    }

    // =================================================================== the right-click menu

    private void Playlist_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var src = e.OriginalSource as DependencyObject;
        if (FindAncestor<DataGridColumnHeader>(src) != null) return;              // the columns' own menu
        if (FindAncestor<DataGridRow>(src) is not { Item: PlaylistItem t })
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
        item.FontWeight = FontWeights.SemiBold;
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
        menu.Items.Add(PlItem("Show in Explorer", "reveal", () => ShowInExplorer(t.Path), enabled: File.Exists(t.Path)));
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
        menu.Items.Add(PlItem("Clear the selection", "dot", () => PlaylistGrid.UnselectAll()));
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

    // =================================================================== undo a removal (Ctrl+Z), as BK Audio Player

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
        PlaylistUndo.Visibility = Visibility.Visible;
        SetStatus(message + " — Undo (Ctrl+Z) puts them back.");
    }

    /// <summary>The playlist changed in another way since the removal: Undo is no longer offered.</summary>
    private void SyncUndo()
    {
        if (_undoAfter == null || _playlist.Items.SequenceEqual(_undoAfter)) return;
        _undoBefore = _undoAfter = null;
        PlaylistUndo.Visibility = Visibility.Collapsed;
    }

    private void PlaylistUndo_Click(object sender, RoutedEventArgs e) => UndoRemoval();

    private void UndoRemoval()
    {
        SyncUndo();
        if (_undoBefore is not { } before) return;
        var back = before.Where(i => !_playlist.Items.Contains(i)).ToList();
        _undoBefore = _undoAfter = null;
        PlaylistUndo.Visibility = Visibility.Collapsed;
        _playlist.Restore(before);
        SelectPlaylistItems(back);
        SetStatus(back.Count == 1 ? $"“{back[0].Title}” is back in the playlist." : $"{back.Count} songs are back in the playlist.");
    }

    // =================================================================== the selection bar

    private void Playlist_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int n = PlaylistGrid.SelectedItems.Count;
        PlaylistSelBar.Visibility = n > 1 ? Visibility.Visible : Visibility.Collapsed;
        PlaylistSelCount.Text = $"{n} selected";
    }

    private void SelNext_Click(object sender, RoutedEventArgs e)
    {
        var list = SelectedPlaylistItems();
        int k = _playlist.PlayNext(list);
        if (k == 0) return;
        SelectPlaylistItems(list.Where(_playlist.Items.Contains).ToList());
        SetStatus($"{(k == 1 ? "1 song" : k + " songs")} will play next.");
    }

    private void SelTop_Click(object sender, RoutedEventArgs e) => MoveTo(SelectedPlaylistItems(), 0);
    private void SelBottom_Click(object sender, RoutedEventArgs e) => MoveTo(SelectedPlaylistItems(), _playlist.Items.Count);
    private void SelRemove_Click(object sender, RoutedEventArgs e) => RemoveFromPlaylist(SelectedPlaylistItems());
    private void SelNone_Click(object sender, RoutedEventArgs e) => PlaylistGrid.UnselectAll();

    // =================================================================== the tools menu

    private void PlaylistTools_Click(object sender, RoutedEventArgs e)
    {
        var items = _playlist.Items;
        var cur = _playlist.CurrentItem != null && items.Contains(_playlist.CurrentItem) ? _playlist.CurrentItem : null;
        var played = items.Where(i => i.IsPlayed && i != cur).ToList();
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = PlacementMode.Bottom };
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
        menu.IsOpen = true;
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

    /// <summary>Ctrl+Z: puts back the songs just removed from the playlist.</summary>
    private void PlaylistKeys(object sender, KeyEventArgs e)
    {
        if (e.Handled || Keyboard.FocusedElement is TextBoxBase or PasswordBox) return;
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control && _undoBefore != null)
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
        var dlg = new SaveFileDialog { Filter = "M3U playlist|*.m3u8", FileName = "songs.m3u8" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _playlist.Save(dlg.FileName, list);
            SetStatus($"Saved {list.Count} songs as {Path.GetFileName(dlg.FileName)}.");
        }
        catch (Exception ex) { SetStatus("Could not save: " + ex.Message, true); }
    }

    private void ShowInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { SetStatus("Could not open Explorer: " + ex.Message, true); }
    }

}
