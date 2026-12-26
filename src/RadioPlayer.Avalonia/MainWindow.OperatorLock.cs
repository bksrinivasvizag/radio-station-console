using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The operator lock, as in BK Audio Player: a PIN for Settings (with Show / hide) and, as ticked in Settings › Operator lock,
/// the Scheduler, Auto program, the recording schedules and the layout. Everything that plays the station stays free.
/// After the right PIN it stays open while a locked part is in use and for a few minutes after; the padlock in the top bar
/// (shown only while the lock is on) locks it at once. The PIN check itself is <see cref="OperatorLock"/> (Core).
/// </summary>
public partial class MainWindow
{
    private OperatorLock _opLock = null!;
    private readonly DispatcherTimer _opTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string _opBtnKey = "";
    private bool _opLayoutWasFrozen;
    private bool _opFilling;

    /// <summary>The boxes, tabs and widths cannot be moved: the layout's own lock, or the operator lock.</summary>
    private bool LayoutFrozen => _settings.LayoutLocked || (_opLock != null && _opLock.Blocks(OperatorArea.Layout, DateTime.Now));

    /// <summary>Only the operator lock freezes the layout (so its tooltips point at the padlock).</summary>
    private bool LayoutFrozenByOperator => !_settings.LayoutLocked && _opLock != null && _opLock.Blocks(OperatorArea.Layout, DateTime.Now);

    private static IEnumerable<Window> OpenWindows
        => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows ?? Array.Empty<Window>();

    /// <summary>Wires the lock to Show / hide, the padlock and the Settings page (after the window's parts exist).</summary>
    private void InitOperatorLock()
    {
        _opBtnKey = _vis.AddExtra("Top bar", "Operator lock button");
        _vis.Visibility.Changed += OpLockUi;
        _vis.Locked = () => _opLock.Blocks(OperatorArea.Settings, DateTime.Now);
        _vis.Unlock = () => OpOk(OperatorArea.Settings, "Show / hide is locked. Type the PIN to open it.");

        _opLayoutWasFrozen = LayoutFrozen;
        _opTimer.Tick += (_, _) => OpLockTick();
        _opTimer.Start();

        OpLockFill();
        OpLockUi();
    }

    /// <summary>
    /// True: go on (no lock, the lock is open, or the right PIN was typed now). False: the PIN box was cancelled.
    /// <paramref name="message"/> says what is locked ("Settings is locked. Type the PIN to open it.").
    /// </summary>
    private bool OpOk(OperatorArea area, string message)
    {
        var now = DateTime.Now;
        if (!_opLock.Blocks(area, now))
        {
            _opLock.KeepOpen(now);
            return true;
        }
        var owner = OpenWindows.FirstOrDefault(w => w.IsActive && w.IsVisible) ?? this;
        bool ok = CodeDialog.Unlock(owner, _opLock, message, m => _log.LogSystem(m));
        if (ok) _log.LogSystem("Operator lock: opened with the PIN");
        OpLockUi();
        return ok;
    }

    /// <summary>Once a second: kept open while a locked part is in use; locks itself when the open time is over.</summary>
    private void OpLockTick()
    {
        if (_opLock.IsEnabled && _opLock.IsOpen(DateTime.Now) && OpLockInUse()) _opLock.KeepOpen(DateTime.Now);
        OpLockUi();
    }

    /// <summary>A part the lock closes is open on screen (Settings, Show / hide, Auto program, a schedule editor).</summary>
    private bool OpLockInUse()
    {
        if (_settingsWindow != null || _autoWindow is { IsVisible: true } || _recSchedWin != null || AutoTabAsks) return true;
        foreach (var w in OpenWindows)
            if (w is ShowHideWindow or EventEditorWindow || Equals(w.Tag, OpLockedTag)) return true;
        return false;
    }

    /// <summary>The Tag of a window the lock closes (the recording schedule editor), so the lock stays open while it is up.</summary>
    private const string OpLockedTag = "operator-locked";

    private void OpLockButton_Click(object? sender, RoutedEventArgs e)
    {
        if (!_opLock.IsEnabled) return;
        if (_opLock.IsOpen(DateTime.Now)) OpLockNow();
        else if (OpOk(OperatorArea.Settings, "Settings and the Scheduler are locked. Type the PIN to open them.")) SetStatus("Operator lock: open");
    }

    /// <summary>The padlock: locked at once, and the locked parts that are open are closed.</summary>
    private void OpLockNow()
    {
        _opLock.LockNow();
        try
        {
            _settingsWindow?.Close();
            foreach (var w in OpenWindows.OfType<ShowHideWindow>().ToList()) w.Close();
            _autoWindow?.Close();
            _recSchedWin?.Close();
            CloseAdWindows();
        }
        catch (InvalidOperationException) { }       // (a window already closing)
        OpLockUi();
        SetStatus("Locked: Settings and the Scheduler ask for the PIN.");
        _log.LogSystem("Operator lock: locked");
    }

    /// <summary>The padlock (shown, closed or open) and the layout's grips follow the lock.</summary>
    private void OpLockUi()
    {
        if (_opLock == null) return;
        AutoTabLock();
        bool on = _opLock.IsEnabled, open = _opLock.IsOpen(DateTime.Now);
        OpLockButton.IsVisible = on && !_vis.Visibility.IsHidden(_opBtnKey);
        if (on)
        {
            OpLockIcon.Kind = open ? "unlock" : "lock";
            if (open) OpLockButton.SetResourceReference(ForegroundProperty, "AccentBrush");      // ("on" states are bright)
            else OpLockButton.ClearValue(ForegroundProperty);
            ToolTip.SetTip(OpLockButton, open
                ? "Operator lock: open now — click to lock (it locks itself "
                  + $"{_settings.OperatorOpenMinutes} minute{(_settings.OperatorOpenMinutes == 1 ? "" : "s")} after the locked parts are closed)"
                : "Operator lock: Settings and the Scheduler ask for the PIN — click to unlock");
        }
        bool frozen = LayoutFrozen;
        if (frozen != _opLayoutWasFrozen)
        {
            _opLayoutWasFrozen = frozen;
            ApplyLayout();
        }
    }

    // =================================================================== Settings › Operator lock

    private void OpLockFill()
    {
        _opFilling = true;
        bool on = _opLock.IsEnabled;
        OpLockSchedCheck.IsChecked = _settings.OperatorLocksScheduler;
        OpLockAutoCheck.IsChecked = _settings.OperatorLocksAuto;
        OpLockRecCheck.IsChecked = _settings.OperatorLocksRecordings;
        OpLockLayoutCheck.IsChecked = _settings.OperatorLocksLayout;

        if (OpLockMinutesCombo.Items.Count == 0)
            foreach (int m in OperatorLock.OpenMinuteChoices)
                OpLockMinutesCombo.Items.Add(new ComboBoxItem { Content = m == 1 ? "1 minute" : $"{m} minutes", Tag = m });
        int minutes = _settings.OperatorOpenMinutes;
        OpLockMinutesCombo.SelectedItem = OpLockMinutesCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is int t && t == minutes)
                                          ?? OpLockMinutesCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is int t && t == 2);

        OpLockStatus.Text = on ? "The lock is on." : "The lock is off.";
        OpLockPinTitle.Text = on ? "CHANGE THE PIN" : "PIN";
        OpLockPinLabel.Text = on ? "New PIN (4 to 8 digits)" : "PIN (4 to 8 digits)";
        OpLockSaveButton.Content = on ? "Change the PIN" : "Turn the lock on";
        OpLockOffButton.IsEnabled = on;
        OpLockForgotText.Text = "Forgotten the PIN? Quit the player, open the file settings.json in "
                                + AppSettings.DataDir + " with a text editor, delete the line that begins with "
                                + "\"OperatorPinHash\", save the file and start the player again. The lock is then off.";
        _opFilling = false;
    }

    private void OpLockSave_Click(object? sender, RoutedEventArgs e)
    {
        string a = (OpLockPin1.Text ?? "").Trim(), b = (OpLockPin2.Text ?? "").Trim();
        if (!OperatorLock.IsValidPin(a)) { OpLockNote.Text = "The PIN is 4 to 8 digits (numbers only)."; OpLockPin1.Focus(); return; }
        if (a != b) { OpLockNote.Text = "The two PINs are not the same — type it again."; OpLockPin2.Text = ""; OpLockPin2.Focus(); return; }
        bool was = _opLock.IsEnabled;
        _opLock.SetPin(a, DateTime.Now);
        _settings.Save();
        OpLockPin1.Text = "";
        OpLockPin2.Text = "";
        OpLockFill();
        OpLockNote.Text = (was ? "The PIN is changed." : "The lock is on.") + " Write the PIN down somewhere safe — it can't be shown again.";
        _log.LogSystem(was ? "Operator lock: the PIN was changed" : "Operator lock: on");
        OpLockUi();
    }

    private void OpLockOff_Click(object? sender, RoutedEventArgs e)
    {
        if (!_opLock.IsEnabled) return;
        _opLock.TurnOff();                  // (the volume's padlock opens with it)
        _settings.Save();
        VolumeLockUi();
        OpLockFill();
        OpLockNote.Text = "The lock is off: everything opens without a PIN.";
        _log.LogSystem("Operator lock: off");
        OpLockUi();
    }

    private void OpLockAreas_Click(object? sender, RoutedEventArgs e)
    {
        if (_opFilling) return;
        _settings.OperatorLocksScheduler = OpLockSchedCheck.IsChecked == true;
        _settings.OperatorLocksAuto = OpLockAutoCheck.IsChecked == true;
        _settings.OperatorLocksRecordings = OpLockRecCheck.IsChecked == true;
        _settings.OperatorLocksLayout = OpLockLayoutCheck.IsChecked == true;
        _settings.Save();
        OpLockUi();
    }

    private void OpLockMinutes_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_opFilling || OpLockMinutesCombo.SelectedItem is not ComboBoxItem { Tag: int m }) return;
        _settings.OperatorOpenMinutes = m;
        _settings.Save();
        OpLockUi();
    }
}
