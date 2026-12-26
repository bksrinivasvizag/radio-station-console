using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>The parts of the player the operator lock can close. Settings (with Show / hide) is always among them.</summary>
public enum OperatorArea
{
    /// <summary>Settings, Show / hide (and its profiles), the right-click ticks on list headers.</summary>
    Settings,
    /// <summary>The Scheduler: adding, changing, deleting or turning off a timed event (YouTube ones too).</summary>
    Scheduler,
    /// <summary>The Auto program window: clocks, the week, day logs.</summary>
    AutoProgram,
    /// <summary>The Recorder's recording schedules: adding, changing, deleting or turning one off.</summary>
    RecordingSchedules,
    /// <summary>Moving boxes and tabs, changing their widths.</summary>
    Layout,
}

/// <summary>
/// The operator lock (as in BK Audio Player): a PIN of 4 to 8 digits for Settings and, as ticked in Settings, the Scheduler,
/// Auto program, recording schedules and the layout. Everything that plays the station stays free.
/// After the right PIN it stays open for <see cref="OpenTime"/>; the window keeps it open while a locked part is in use
/// (<see cref="KeepOpen"/>), and the padlock in the top bar locks it at once (<see cref="LockNow"/>).
/// The on-air volume has a padlock of its own (<see cref="VolumeLocked"/>) that opens with the same PIN.
/// It is a lock against changes made by mistake, not a safe: whoever can edit the settings file can remove the PIN.
/// </summary>
public sealed class OperatorLock
{
    public const int PinMin = 4, PinMax = 8;
    /// <summary>The choices for "Stays open for … minutes".</summary>
    public static readonly int[] OpenMinuteChoices = { 1, 2, 5, 10 };

    private readonly AppSettings _settings;
    private DateTime _openUntil = DateTime.MinValue;

    public OperatorLock(AppSettings settings)
    {
        _settings = settings;
        Code = new CodeLock(() => settings.OperatorPinHash, v => settings.OperatorPinHash = v, freeTries: 5);
    }

    /// <summary>The PIN check itself (five free tries, then 30 seconds' wait, growing).</summary>
    public CodeLock Code { get; }

    /// <summary>A PIN is set: the lock is on.</summary>
    public bool IsEnabled => Code.IsEnabled;

    public TimeSpan OpenTime => TimeSpan.FromMinutes(Math.Clamp(_settings.OperatorOpenMinutes, 1, 60));

    public static bool IsValidPin(string? pin)
        => pin is { Length: >= PinMin and <= PinMax } && pin.All(char.IsAsciiDigit);

    /// <summary>Turn the lock on, or change the PIN (whoever does this is in Settings, so it was open). It stays open for now.</summary>
    public void SetPin(string pin, DateTime now)
    {
        if (!IsValidPin(pin)) throw new ArgumentException($"The PIN is {PinMin} to {PinMax} digits.", nameof(pin));
        if (!IsEnabled) _settings.VolumeLocked = false;     // (left from a PIN that was taken out of the settings file)
        Code.SetCode(pin);
        _openUntil = now + OpenTime;
    }

    public void TurnOff()
    {
        Code.Clear();
        _settings.VolumeLocked = false;                     // (nothing could open it any more)
        _openUntil = DateTime.MinValue;
    }

    /// <summary>Whether the lock closes this part (when it is on).</summary>
    public bool Covers(OperatorArea area) => area switch
    {
        OperatorArea.Settings => true,
        OperatorArea.Scheduler => _settings.OperatorLocksScheduler,
        OperatorArea.AutoProgram => _settings.OperatorLocksAuto,
        OperatorArea.RecordingSchedules => _settings.OperatorLocksRecordings,
        OperatorArea.Layout => _settings.OperatorLocksLayout,
        _ => true,
    };

    /// <summary>No lock, or the right PIN was typed a short while ago.</summary>
    public bool IsOpen(DateTime now) => !IsEnabled || now < _openUntil;

    /// <summary>This part asks for the PIN right now.</summary>
    public bool Blocks(OperatorArea area, DateTime now) => IsEnabled && Covers(area) && !IsOpen(now);

    /// <summary>Check a typed PIN; the right one opens the lock for <see cref="OpenTime"/>.</summary>
    public ExitAttempt TryPin(string? pin, DateTime now)
    {
        var r = Code.Verify(pin?.Trim(), now);
        if (r.Ok && IsEnabled) _openUntil = now + OpenTime;
        return r;
    }

    /// <summary>While a locked part is in use (or was just used), the open time starts again.</summary>
    public void KeepOpen(DateTime now)
    {
        if (IsEnabled && IsOpen(now)) _openUntil = now + OpenTime;
    }

    public void LockNow() => _openUntil = DateTime.MinValue;

    // ------------------------------------------------------------------ the on-air volume

    /// <summary>
    /// The on-air volume is locked: nobody can turn it up or down or mute it, on the player or from a phone. It stays locked
    /// (also after the player is started again) until the PIN is typed: the open time of the other parts does not open it.
    /// </summary>
    public bool VolumeLocked => IsVolumeLocked(_settings);

    /// <summary>The same for the parts that only have the settings (the remote). Without a PIN nothing is locked.</summary>
    public static bool IsVolumeLocked(AppSettings settings) => settings.VolumeLocked && !string.IsNullOrEmpty(settings.OperatorPinHash);

    /// <summary>Lock the volume as it is now. False: there is no PIN yet, so nothing could open it again.</summary>
    public bool LockVolume()
    {
        if (!IsEnabled) return false;
        _settings.VolumeLocked = true;
        return true;
    }

    /// <summary>Check a PIN typed for the volume; the right one unlocks the volume, and only the volume.</summary>
    public ExitAttempt TryVolumePin(string? pin, DateTime now)
    {
        var r = Code.Verify(pin?.Trim(), now);
        if (r.Ok) _settings.VolumeLocked = false;
        return r;
    }
}
