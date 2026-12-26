using System.IO;
using System.Windows;
using System.Windows.Controls;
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
    /// <summary>A right-click on a list's column header: its own column-ticks menu opens, not the rows' menu.</summary>
    private static bool OnColumnHeader(ContextMenuEventArgs e)
        => FindAncestor<System.Windows.Controls.Primitives.DataGridColumnHeader>(e.OriginalSource as DependencyObject) != null;

    private bool _songsLogShown;
    private bool _fillingLogDays;

    private void InitLogs()
    {
        _vis.AddGrid(PlayerLogGrid, "playerlog", "Columns — Player log");
        _vis.AddGrid(SongsLogGrid, "songslog", "Columns — Songs log");
        _playlist.SongFinished += (item, reached) => LogSongEnd(item, reached, null);
        foreach (var grid in new[] { PlayerLogGrid, SongsLogGrid })
        {
            grid.ContextMenu = new ContextMenu();
            grid.ContextMenuOpening += LogGrid_ContextMenuOpening;
        }
        LogPanel.IsVisibleChanged += (_, _) => { if (LogPanel.IsVisible) { FillLogDays(); RefreshLog(); } };
        FillLogDays();
        RefreshLog();
    }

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
        if (!IsLoaded || !LogPanel.IsVisible) return;          // (read again when the tab is shown)
        if (LogDayCombo.ItemsSource is List<ComboItem<DateTime>> { Count: > 0 } days && days[0].Value != DateTime.Today)
            FillLogDays(followToday: Ui.Picked<DateTime>(LogDayCombo) == days[0].Value);    // past midnight: a new day
        PlayerLogGrid.Visibility = _songsLogShown ? Visibility.Collapsed : Visibility.Visible;
        SongsLogGrid.Visibility = _songsLogShown ? Visibility.Visible : Visibility.Collapsed;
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
        LogDayCombo.ItemsSource = items;
        LogDayCombo.SelectedItem = items.FirstOrDefault(i => i.Value == keep) ?? items[0];
        _fillingLogDays = false;
    }

    private void LogDay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_fillingLogDays) RefreshLog();
    }

    private void LogKind_Click(object sender, RoutedEventArgs e)
    {
        _songsLogShown = ReferenceEquals(sender, SongsLogTab);
        RefreshLog();
    }

    private void OpenLogFile_Click(object sender, RoutedEventArgs e)
    {
        var file = _songsLogShown ? _log.SongsFile(ShownLogDay) : _log.PlayerFile(ShownLogDay);
        if (!File.Exists(file))
        {
            SetStatus(_songsLogShown ? "No song has finished on that day yet, so there is no songs log file." : "There is no player log file for that day.");
            return;
        }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true }); }
        catch (Exception ex) { SetStatus("Could not open the log file: " + ex.Message, true); }
    }

    /// <summary>Right-click a line: show the file in Explorer, copy its path, or put the song in the playlist again.</summary>
    private void LogGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (OnColumnHeader(e)) return;                                         // the columns' own menu (ticks)
        if (sender is not DataGrid grid || grid.ContextMenu is not { } menu) return;
        // the line under the mouse is the one the menu is for
        if (FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject) is { } row && !row.IsSelected) grid.SelectedItem = row.Item;
        string path = grid.SelectedItem switch
        {
            SongLogLine s => s.Path,
            PlayerLogLine p => p.Path,
            _ => "",
        };
        if (string.IsNullOrWhiteSpace(path)) { e.Handled = true; return; }
        menu.Items.Clear();
        bool there = File.Exists(path);
        menu.Items.Add(PlItem("Add to the playlist again", "plus",
            async () => await AddPaths(new[] { path }, source: "Log (played again)"), enabled: there));
        menu.Items.Add(PlItem("Show in Windows Explorer", "reveal", () => ShowInExplorer(path), enabled: there));
        menu.Items.Add(PlItem("Copy the path", "list", () =>
        {
            try { Clipboard.SetText(path); SetStatus("The path is copied."); }
            catch (Exception ex) { SetStatus("Could not copy: " + ex.Message, true); }
        }));
    }
}
