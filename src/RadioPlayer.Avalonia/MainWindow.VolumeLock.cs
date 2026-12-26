using Avalonia.Controls;
using Avalonia.Interactivity;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The small padlock beside the speaker: it locks the on-air volume with the operator PIN. While it is locked nobody can turn
/// the volume up or down or mute it: not with the sliders, the keys, the mouse wheel or a phone. It stays locked, also after
/// the player is started again, until the PIN is typed. The rules are in <see cref="OperatorLock"/> (Core).
/// </summary>
public partial class MainWindow
{
    private void InitVolumeLock()
    {
        VolumeBar.LockedPress += () => VolumeHeld();
        SideVolumeBar.LockedPress += () => VolumeHeld();
        VolumeLockUi();
    }

    /// <summary>True: the volume is locked, so leave it as it is (the status line says why).</summary>
    private bool VolumeHeld()
    {
        if (_opLock == null || !_opLock.VolumeLocked) return false;
        SetStatus("The volume is locked. Click the padlock beside the speaker and type the PIN to change it.");
        return true;
    }

    private void VolumeLock_Click(object? sender, RoutedEventArgs e)
    {
        if (_opLock.VolumeLocked)
        {
            if (!CodeDialog.Unlock(this, _opLock, "The volume is locked. Type the PIN to change it.", m => _log.LogSystem(m), _opLock.TryVolumePin)) return;
            _log.LogSystem("Volume lock: opened with the PIN");
            SetStatus("The volume is unlocked. Click the padlock again to lock it.");
        }
        else if (!_opLock.IsEnabled)
        {
            // the lock opens with the operator PIN, so there has to be one
            OpenSettings("oplock");
            OpLockNote.Text = "The volume lock opens with this PIN. Set a PIN here, then click the padlock beside the speaker again.";
            OpLockPin1.Focus();
            return;
        }
        else if (_muted)
        {
            Ui.Info(this, "The sound is muted. Bring it back first, then lock the volume.");
            return;
        }
        else
        {
            _opLock.LockVolume();
            _settings.MasterVolume = VolumeBar.Value;
            string at = $"{(int)Math.Round(VolumeBar.Value * 100)}%";
            _log.LogSystem($"Volume lock: locked at {at}");
            SetStatus($"The volume is locked at {at}. The operator PIN opens it.");
        }
        _settings.Save();
        VolumeLockUi();
    }

    /// <summary>Both padlocks and both sliders follow the lock.</summary>
    private void VolumeLockUi()
    {
        bool locked = _opLock.VolumeLocked;
        VolumeBar.Locked = SideVolumeBar.Locked = locked;
        string tip = locked ? "The volume is locked: click and type the PIN to unlock it"
                            : "Lock the volume: nobody can change or mute it without the operator PIN";
        foreach (var (button, icon) in new[] { (VolumeLockButton, VolumeLockIcon), (SideVolumeLockButton, SideVolumeLockIcon) })
        {
            icon.Kind = locked ? "lock" : "unlock";
            if (locked) button.SetResourceReference(ForegroundProperty, "AccentBrush");      // ("on" states are bright)
            else button.ClearValue(ForegroundProperty);
            ToolTip.SetTip(button, tip);
        }
    }
}
