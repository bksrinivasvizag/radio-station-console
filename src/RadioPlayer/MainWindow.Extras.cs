using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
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
        PreviewKeyDown += InAppShortcuts;
    }

    private void Sleep_Changed(object sender, SelectionChangedEventArgs e)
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

    private enum Hot { PlayPause = 1, Next, Previous, VolumeUp, VolumeDown, MediaPlayPause, MediaNext, MediaPrevious, MediaStop }

    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _hotkeySource;

    /// <summary>Registers or removes the global shortcuts to match the setting. Needs the window handle, so it runs from OnLoaded.</summary>
    private void ApplyGlobalShortcuts()
    {
        if (_hotkeySource == null)
        {
            _hotkeySource = (HwndSource?)PresentationSource.FromVisual(this);
            _hotkeySource?.AddHook(HotkeyHook);
        }
        if (_hotkeySource == null) return;

        foreach (Hot h in Enum.GetValues<Hot>()) UnregisterHotKey(_hotkeySource.Handle, (int)h);
        if (!_settings.GlobalShortcuts)
        {
            GlobalKeysStatus.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            return;
        }

        const uint all = MOD_CONTROL | MOD_ALT | MOD_SHIFT | MOD_NOREPEAT;
        var wanted = new (Hot Id, uint Mod, uint Vk)[]
        {
            (Hot.PlayPause, all, 0x20), (Hot.Previous, all, 0x25), (Hot.VolumeUp, all, 0x26), (Hot.Next, all, 0x27), (Hot.VolumeDown, all, 0x28),
            (Hot.MediaPrevious, MOD_NOREPEAT, 0xB1), (Hot.MediaNext, MOD_NOREPEAT, 0xB0), (Hot.MediaStop, MOD_NOREPEAT, 0xB2), (Hot.MediaPlayPause, MOD_NOREPEAT, 0xB3),
        };
        int failed = wanted.Count(w => !RegisterHotKey(_hotkeySource.Handle, (int)w.Id, w.Mod, w.Vk));
        if (failed > 0)
        {
            GlobalKeysStatus.Text += $"\nNote: {failed} shortcut(s) could not be used because another program already uses them.";
            GlobalKeysStatus.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
        }
    }

    private IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_HOTKEY) return IntPtr.Zero;
        handled = true;
        switch ((Hot)(int)wParam)
        {
            case Hot.PlayPause:
            case Hot.MediaPlayPause: PlayPause_Click(this, new RoutedEventArgs()); break;
            case Hot.Next:
            case Hot.MediaNext: _playlist.Next(); break;
            case Hot.Previous:
            case Hot.MediaPrevious: _playlist.Previous(); break;
            case Hot.MediaStop: Stop_Click(this, new RoutedEventArgs()); break;
            case Hot.VolumeUp: SetMasterVolume(VolumeBar.Value + 0.05); break;
            case Hot.VolumeDown: SetMasterVolume(VolumeBar.Value - 0.05); break;
        }
        return IntPtr.Zero;
    }

    private void ReleaseGlobalShortcuts()
    {
        if (_hotkeySource == null) return;
        foreach (Hot h in Enum.GetValues<Hot>()) UnregisterHotKey(_hotkeySource.Handle, (int)h);
        _hotkeySource.RemoveHook(HotkeyHook);
        _hotkeySource = null;
    }

    private void GlobalKeys_Click(object sender, RoutedEventArgs e)
    {
        _settings.GlobalShortcuts = GlobalKeysCheck.IsChecked == true;
        _settings.Save();
        ApplyGlobalShortcuts();
    }

    /// <summary>Shortcuts that work while the player is in front, without disturbing typing in a box.</summary>
    private void InAppShortcuts(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox or PasswordBox) return;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;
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

    // =================================================================== backup

    private void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Back up the player",
            Filter = $"{AppSettings.AppName} backup|*{BackupService.Extension}",
            FileName = $"RadioStationConsole-{DateTime.Now:yyyy-MM-dd}{BackupService.Extension}",
            DefaultExt = BackupService.Extension,
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            _settings.Save();
            var info = BackupService.Create(AppSettings.DataDir, dlg.FileName, AppSettings.AppName);
            SetStatus($"Backup saved: {info.Files} files in {System.IO.Path.GetFileName(dlg.FileName)}.");
        }
        catch (Exception ex) { Ui.Warn(this, "The backup could not be made: " + ex.Message); }
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Restore a backup",
            Filter = $"{AppSettings.AppName} backup|*{BackupService.Extension}|All files|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;
        var info = BackupService.Inspect(dlg.FileName);
        if (info == null) { Ui.Warn(this, "That file is not a backup made by this player."); return; }
        if (!Ui.Confirm(this,
                $"Restore the backup made on {info.CreatedAt:d MMMM yyyy HH:mm} ({info.Files} files)?\n\n" +
                "It replaces your current settings, library, clocks and logs the next time the player starts. " +
                "What it replaces is first kept as a before-restore backup in the data folder."))
            return;
        try
        {
            BackupService.StageRestore(AppSettings.DataDir, dlg.FileName);
            Ui.Info(this, "The backup is ready. Close the player and open it again to finish the restore.");
        }
        catch (Exception ex) { Ui.Warn(this, "The backup could not be restored: " + ex.Message); }
    }

    // =================================================================== unattended start

    private void StartWithWindows_Click(object sender, RoutedEventArgs e)
    {
        var error = StartupRegistration.Set(StartWithWindowsCheck.IsChecked == true);
        if (error != null)
        {
            StartWithWindowsCheck.IsChecked = StartupRegistration.IsEnabled();
            Ui.Warn(this, "Could not change the start-up setting: " + error);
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
