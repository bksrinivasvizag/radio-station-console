using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The Log tab has two logs: the player log (everything the player did: songs, jingles, buttons pressed, the system) and the
/// songs log (only the songs: from what time to what time each one played, where it was picked from, and its file with the path).
/// Each is a file per day in the log folder; any earlier day can be picked.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// A right-click on a list's column header: its own column-ticks menu opens, not the rows' menu.
    /// (Avalonia: give it the ContextRequestedEventArgs of the list. The header's menu usually takes the click before the list sees it.)
    /// </summary>
    private static bool OnColumnHeader(RoutedEventArgs e)
        => LogsHelpers.Up<DataGridColumnHeader>(e.Source) != null;

    private bool _songsLogShown;
    private bool _fillingLogDays;

    private void InitLogs()
    {
        _vis.AddGrid(PlayerLogGrid, "playerlog", "Columns — Player log");
        _vis.AddGrid(SongsLogGrid, "songslog", "Columns — Songs log");
        _playlist.SongFinished += (item, reached) => LogSongEnd(item, reached, null);
        foreach (var grid in new[] { PlayerLogGrid, SongsLogGrid })
        {
            // (this handler is added before the menu, so it fills the menu before the menu opens)
            grid.ContextRequested += LogGrid_ContextMenuOpening;
            var menu = new ContextMenu();
            menu.Opening += (_, e) => { if (menu.Items.Count == 0) e.Cancel = true; };
            grid.ContextMenu = menu;
        }
        // WPF: IsVisibleChanged (which also told when the tab's box or the window came on screen): read the log again when the tab is shown
        LogPanel.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) QueueLogShown(); };
        LogPanel.AttachedToVisualTree += (_, _) => QueueLogShown();
        Loaded += (_, _) => QueueLogShown();
        FillLogDays();
        RefreshLog();
    }

    private void QueueLogShown()
        => Dispatcher.UIThread.Post(() => { if (LogPanel.IsEffectivelyVisible) { FillLogDays(); RefreshLog(); } }, DispatcherPriority.Background);

    /// <summary>A song left the air: its line in the songs log.</summary>
    private void LogSongEnd(PlaylistItem item, TimeSpan reached, string? why)
    {
        if (item.StartedAt is not { } start) return;
        item.StartedAt = null;                                // (written once, even when the end is reported twice)
        var len = item.PlayLength;
        if (reached.TotalSeconds > item.PlayFrom) reached -= TimeSpan.FromSeconds(item.PlayFrom);      // (how long it played, not where it was in the file)
        string ended = why ?? (len <= TimeSpan.Zero || reached >= len - TimeSpan.FromSeconds(Math.Max(3, _engine.CrossfadeSeconds + 2))
            ? "Played to the end"
            : $"Stopped at {FormatTime(reached)} of {FormatTime(len)}");
        _log.LogSong(item, start, DateTime.Now, reached, ended);
        RefreshLog();
    }

    private DateTime ShownLogDay => Ui.Picked<DateTime>(LogDayCombo) is { } d && d != default ? d : DateTime.Today;

    private void RefreshLog()
    {
        if (!IsLoaded || !LogPanel.IsEffectivelyVisible) return;          // (read again when the tab is shown)
        if (LogDayCombo.ItemsSource is List<ComboItem<DateTime>> { Count: > 0 } days && days[0].Value != DateTime.Today)
            FillLogDays(followToday: Ui.Picked<DateTime>(LogDayCombo) == days[0].Value);    // past midnight: a new day
        PlayerLogGrid.IsVisible = !_songsLogShown;
        SongsLogGrid.IsVisible = _songsLogShown;
        PlayerLogTab.Tag = _songsLogShown ? "" : "active";
        SongsLogTab.Tag = _songsLogShown ? "active" : "";
        if (_songsLogShown)
        {
            var rows = _log.ReadSongsLog(ShownLogDay);
            SongsLogGrid.ItemsSource = rows;
            LogCountText.Text = rows.Count == 1 ? "1 song" : $"{rows.Count} songs";
        }
        else
        {
            var rows = _log.ReadPlayerLog(ShownLogDay);
            PlayerLogGrid.ItemsSource = rows;
            LogCountText.Text = rows.Count == 1 ? "1 line" : $"{rows.Count} lines";
        }
    }

    /// <summary>The days that have logs, newest first ("Today" always there).</summary>
    private void FillLogDays(bool followToday = false)
    {
        var keep = followToday ? DateTime.Today : Ui.Picked<DateTime>(LogDayCombo);
        var days = _log.Days().ToList();
        if (!days.Contains(DateTime.Today)) days.Insert(0, DateTime.Today);
        var items = days.Select(d => new ComboItem<DateTime>(d,
            d == DateTime.Today ? "Today" : d == DateTime.Today.AddDays(-1) ? "Yesterday" : d.ToString("ddd d MMM yyyy"))).ToList();
        _fillingLogDays = true;
        try
        {
            LogDayCombo.ItemsSource = items;
            LogDayCombo.SelectedItem = items.FirstOrDefault(i => i.Value == keep) ?? items[0];
        }
        finally { _fillingLogDays = false; }
    }

    private void LogDay_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_fillingLogDays) RefreshLog();
    }

    private void LogKind_Click(object? sender, RoutedEventArgs e)
    {
        _songsLogShown = ReferenceEquals(sender, SongsLogTab);
        RefreshLog();
    }

    private void OpenLogFile_Click(object? sender, RoutedEventArgs e)
    {
        var file = _songsLogShown ? _log.SongsFile(ShownLogDay) : _log.PlayerFile(ShownLogDay);
        if (!File.Exists(file))
        {
            SetStatus(_songsLogShown ? "No song has finished on that day yet, so there is no songs log file." : "There is no player log file for that day.");
            return;
        }
        try { Ui.OpenPath(file); }
        catch (Exception ex) { SetStatus("Could not open the log file: " + ex.Message, true); }
    }

    /// <summary>Right-click a line: show the file in Explorer (Finder on a Mac), copy its path, or put the song in the playlist again.</summary>
    private void LogGrid_ContextMenuOpening(object? sender, ContextRequestedEventArgs e)
    {
        if (OnColumnHeader(e)) return;                                         // the columns' own menu (ticks)
        if (sender is not DataGrid grid || grid.ContextMenu is not { } menu) return;
        // the line under the mouse is the one the menu is for
        if (LogsHelpers.Up<DataGridRow>(e.Source) is { DataContext: { } rowItem } && !grid.SelectedItems.Contains(rowItem)) grid.SelectedItem = rowItem;
        string path = grid.SelectedItem switch
        {
            SongLogLine s => s.Path,
            PlayerLogLine p => p.Path,
            _ => "",
        };
        menu.Items.Clear();
        if (string.IsNullOrWhiteSpace(path)) { e.Handled = true; return; }
        bool there = File.Exists(path);
        menu.Items.Add(PlItem("Add to the playlist again", "plus",
            async () => await AddPaths(new[] { path }, source: "Log (played again)"), enabled: there));
        menu.Items.Add(PlItem(Ui.IsMac ? "Show in Finder" : "Show in Windows Explorer", "reveal", () => ShowInExplorer(path), enabled: there));
        menu.Items.Add(PlItem("Copy the path", "list", () =>
        {
            try { Ui.CopyText(path); SetStatus("The path is copied."); }
            catch (Exception ex) { SetStatus("Could not copy: " + ex.Message, true); }
        }));
    }
}

/// <summary>Small helpers of MainWindow.Logs.cs.</summary>
internal static class LogsHelpers
{
    /// <summary>The element itself or the nearest one above it (visual tree, else logical) that is a <typeparamref name="T"/> (WPF's FindAncestor).</summary>
    public static T? Up<T>(object? source) where T : class
    {
        for (var d = source as StyledElement; d != null; d = (d as Visual)?.GetVisualParent() as StyledElement ?? d.Parent)
            if (d is T t) return t;
        return null;
    }
}
