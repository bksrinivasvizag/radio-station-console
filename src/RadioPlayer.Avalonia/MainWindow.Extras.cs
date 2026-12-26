using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>Sleep timer, media keys and global shortcuts, backup and restore.</summary>
public partial class MainWindow
{
    // =================================================================== volume helper

    /// <summary>Sets the master volume from code (shortcuts, remote), keeping the bar, the text and the engine in step.</summary>
    private void SetMasterVolume(double v)
    {
        if (VolumeHeld()) return;       // (the padlock beside the speaker)
        VolumeBar.Value = Math.Clamp(v, 0, 1);
        ClearMute();        // sets the engine volume and the text from the bar
    }

    // =================================================================== sleep timer

    private readonly DispatcherTimer _sleepTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime? _sleepAt;

    private void InitExtras()
    {
        // the same choices as BK Audio Player's sleep timer (-1: stop when the playing song ends)
        SleepCombo.ItemsSource = new[]
        {
            new ComboItem<int>(0, "Off"), new ComboItem<int>(5, "5 min"), new ComboItem<int>(10, "10 min"), new ComboItem<int>(15, "15 min"),
            new ComboItem<int>(30, "30 min"), new ComboItem<int>(45, "45 min"), new ComboItem<int>(60, "1 hour"), new ComboItem<int>(90, "1½ hours"),
            new ComboItem<int>(120, "2 hours"), new ComboItem<int>(-1, "After this song"),
        };
        SleepCombo.SelectedIndex = 0;
        _sleepTimer.Tick += (_, _) => SleepTick();

        GlobalKeysCheck.IsChecked = _settings.GlobalShortcuts;
        _globalKeysText = GlobalKeysStatus.Text ?? "";
        AddHandler(KeyDownEvent, InAppShortcuts, RoutingStrategies.Tunnel);      // (WPF: PreviewKeyDown)
        ApplyMacWording();
    }

    private void Sleep_Changed(object? sender, SelectionChangedEventArgs e)
    {
        int minutes = (SleepCombo.SelectedItem as ComboItem<int>)?.Value ?? 0;
        _playlist.SetStopAfterCurrent(minutes == -1);
        if (minutes <= 0)
        {
            _sleepAt = null;
            _sleepTimer.Stop();
            SleepText.Text = minutes == -1 ? "The player stops when the playing song ends." : "";
            if (!_loadingSettings) SetStatus(minutes == -1 ? "Sleep timer: stop after this song." : "Sleep timer: off.");
            if (IsLoaded) UpdateSleepLeft();
            return;
        }
        _sleepAt = DateTime.Now.AddMinutes(minutes);
        _sleepTimer.Start();
        SleepTick();
        SetStatus($"Sleep timer: {minutes} min.");
        UpdateSleepLeft();
    }

    private void SleepTick()
    {
        if (_sleepAt is not { } at) return;
        var left = at - DateTime.Now;
        if (left > TimeSpan.Zero)
        {
            SleepText.Text = $"Stops at {at:HH:mm} (in {(int)left.TotalMinutes}:{left.Seconds:00}).";
            return;
        }
        _sleepAt = null;
        _sleepTimer.Stop();
        SleepCombo.SelectedIndex = 0;
        SwitchAutoOffForStop();
        _playlist.FadeOutAndStop(Math.Max(_settings.FadeOutSeconds, 5));     // a slow fade, not a cut (as BK Audio Player)
        SetStatus("Sleep timer: the player was faded out and stopped.");
    }

    // =================================================================== shortcuts

    /// <summary>The help text of Settings › Keyboard as the window has it (the notes below are added to it).</summary>
    private string _globalKeysText = "";

    /// <summary>
    /// Registers or removes the global shortcuts to match the setting. Called from OnLoaded.
    /// MAC: WPF registered Windows hot keys (RegisterHotKey: Ctrl+Alt+Shift+Space / arrows, and the media keys) so they worked
    /// while another program was in front. There is no such thing here (on a Mac it would need an event tap and the
    /// Accessibility permission): nothing is registered, and Settings › Keyboard says so. The in-player shortcuts below work.
    /// </summary>
    private void ApplyGlobalShortcuts()
    {
        GlobalKeysStatus.Text = _globalKeysText;
        if (Ui.IsMac || !_settings.GlobalShortcuts)
        {
            GlobalKeysStatus.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            return;
        }
        GlobalKeysStatus.Text += "\nNote: media keys and global shortcuts cannot be used in this version of the player; the shortcuts in the player work while it is in front.";
        GlobalKeysStatus.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
    }

    /// <summary>MAC: nothing was registered (see <see cref="ApplyGlobalShortcuts"/>), so there is nothing to give back.</summary>
    private void ReleaseGlobalShortcuts() { }

    private void GlobalKeys_Click(object? sender, RoutedEventArgs e)
    {
        _settings.GlobalShortcuts = GlobalKeysCheck.IsChecked == true;
        _settings.Save();
        ApplyGlobalShortcuts();
    }

    /// <summary>Shortcuts that work while the player is in front, without disturbing typing in a box (Ctrl on Windows, Cmd on a Mac).</summary>
    private void InAppShortcuts(object? sender, KeyEventArgs e)
    {
        if (e.Handled || FocusManager?.GetFocusedElement() is TextBox || e.Source is TextBox) return;
        if (!Ui.IsCmd(e.KeyModifiers) || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
        switch (e.Key)
        {
            case Key.Space: PlayPause_Click(this, new RoutedEventArgs()); break;
            case Key.Right: _playlist.Next(); break;
            case Key.Left: _playlist.Previous(); break;
            case Key.Up: SetMasterVolume(VolumeBar.Value + 0.05); break;
            case Key.Down: SetMasterVolume(VolumeBar.Value - 0.05); break;
            case Key.OemComma: OpenSettings(null); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>
    /// MAC: the words of the Settings window that only fit Windows. Ctrl shortcuts are shown as the Mac's (⌘…) in every text and
    /// tooltip of the window that names one; "Start with Windows" is a login item there; Windows' own shutdown guard and the global
    /// shortcuts do not exist. On Windows nothing changes. The x:Names and the Show / hide keys stay the same.
    /// </summary>
    private void ApplyMacWording()
    {
        if (!Ui.IsMac) return;

        // "Ctrl+…" in the window's texts and tooltips -> "⌘…" (also the Show / hide help, the find box, the Settings button)
        foreach (var node in this.GetLogicalDescendants().OfType<Control>())
        {
            // (only a text that changes is set again, so a text that comes from a binding keeps its binding)
            if (node is TextBlock { Text: { } text } tb && MacKeys(text) is var macText && macText != text) tb.Text = macText;
            if (ToolTip.GetTip(node) is string tip && MacKeys(tip) is var macTip && macTip != tip) ToolTip.SetTip(node, macTip);
        }
        // ("Ctrl + ←" is written with spaces in a few tooltips)
        static string MacKeys(string text) => Ui.KeyText(text.Replace("Ctrl + ", "Ctrl+"));
        _globalKeysText = "Media keys and global shortcuts (also when the player is not in front) are not available on a Mac. " +
                          "In the player: ⌘Space play/pause, ⌘← / ⌘→ previous/next, ⌘↑ / ⌘↓ volume, ⌘, Settings, F1-F12 cart pads.";
        GlobalKeysStatus.Text = _globalKeysText;
        GlobalKeysCheck.IsEnabled = false;
        ToolTip.SetTip(GlobalKeysCheck, "Not available on a Mac");
        ToolTip.SetShowOnDisabled(GlobalKeysCheck, true);

        // StartupRegistration writes a LaunchAgent on a Mac: the player opens when the user logs in
        StartWithWindowsCheck.Content = "Open at login";
        ToolTip.SetTip(StartWithWindowsCheck, "Opens the player when you log in to this Mac");
        if (SettingsNav.Items.OfType<ListBoxItem>().FirstOrDefault(i => Equals(i.Tag, "startup")) is { } nav)
            foreach (var line in nav.GetLogicalDescendants().OfType<TextBlock>())
                if (line.Text == "Start with Windows, AUTO, sleep timer") line.Text = "Open at login, AUTO, sleep timer";

        // Quit, log out and shut down all go through the main window's closing on a Mac (App), where the exit lock asks for the
        // code: there is no separate shutdown guard to switch. The tick stays (the setting is kept) but cannot be changed here;
        // set above local values (RefreshExitLockUi switches IsEnabled with the lock).
        ExitBlockShutdownCheck.Content = "Also refuse shutdown / log out while the lock is on";
        ExitBlockShutdownCheck.SetValue(IsEnabledProperty, false, BindingPriority.Animation);
        ToolTip.SetTip(ExitBlockShutdownCheck,
            "Not needed on a Mac: while the lock is on, Quit, log out and shut down all ask for the exit code first");
        ToolTip.SetShowOnDisabled(ExitBlockShutdownCheck, true);
    }

    // =================================================================== backup

    private void BackupNow_Click(object? sender, RoutedEventArgs e)
    {
        // (the file windows and messages show over the Settings window, where the button is)
        string? file = Ui.SaveFile(DialogOwner, "Back up the player", $"RadioStationConsole-{DateTime.Now:yyyy-MM-dd}{BackupService.Extension}",
                                   ($"{AppSettings.AppName} backup", new[] { BackupService.Extension.TrimStart('.') }));
        if (file == null) return;
        try
        {
            _settings.Save();
            var info = BackupService.Create(AppSettings.DataDir, file, AppSettings.AppName);
            SetStatus($"Backup saved: {info.Files} files in {System.IO.Path.GetFileName(file)}.");
        }
        catch (Exception ex) { Ui.Warn(DialogOwner, "The backup could not be made: " + ex.Message); }
    }

    private void Restore_Click(object? sender, RoutedEventArgs e)
    {
        string? file = Ui.OpenFile(DialogOwner, "Restore a backup",
                                   ($"{AppSettings.AppName} backup", new[] { BackupService.Extension.TrimStart('.') }),
                                   ("All files", new[] { "*" }));
        if (file == null) return;
        var info = BackupService.Inspect(file);
        if (info == null) { Ui.Warn(DialogOwner, "That file is not a backup made by this player."); return; }
        if (!Ui.Confirm(DialogOwner,
                $"Restore the backup made on {info.CreatedAt:d MMMM yyyy HH:mm} ({info.Files} files)?\n\n" +
                "It replaces your current settings, library, clocks and logs the next time the player starts. " +
                "What it replaces is first kept as a before-restore backup in the data folder."))
            return;
        try
        {
            BackupService.StageRestore(AppSettings.DataDir, file);
            Ui.Info(DialogOwner, "The backup is ready. Close the player and open it again to finish the restore.");
        }
        catch (Exception ex) { Ui.Warn(DialogOwner, "The backup could not be restored: " + ex.Message); }
    }

    // =================================================================== unattended start

    /// <summary>Start with Windows (on a Mac: open at login, a LaunchAgent — StartupRegistration does either).</summary>
    private void StartWithWindows_Click(object? sender, RoutedEventArgs e)
    {
        var error = StartupRegistration.Set(StartWithWindowsCheck.IsChecked == true);
        if (error != null)
        {
            StartWithWindowsCheck.IsChecked = StartupRegistration.IsEnabled();
            Ui.Warn(DialogOwner, "Could not change the start-up setting: " + error);
        }
    }

    /// <summary>After a power cut or reboot: pick up the broadcast without anyone touching the player.</summary>
    private void StartUnattended()
    {
        if (_settings.StartAutoOnLaunch && (_dayLogs.Exists(DateTime.Today) || _program.Data.Clocks.Count > 0))
        {
            _auto.Enable(DateTime.Now, clearQueue: true);
            UpdateAutoButton();
            SetStatus("Started in AUTO mode.");
        }
        else if (_settings.StartPlayingOnLaunch && _playlist.Items.Count > 0)
        {
            _playlist.Play(null);
            SetStatus("Started playing.");
        }
    }
}
