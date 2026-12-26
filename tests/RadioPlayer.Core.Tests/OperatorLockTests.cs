using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using Xunit;

namespace RadioPlayer.Core.Tests;

public class OperatorLockTests
{
    [Fact]
    public void The_volume_locks_only_with_a_pin_and_opens_only_with_the_right_one()
    {
        var settings = new AppSettings();
        var gate = new OperatorLock(settings);
        Assert.False(gate.LockVolume());                    // no PIN: nothing could open it again
        Assert.False(gate.VolumeLocked);

        gate.SetPin("4321", T0);                            // (the other parts are open for a while now)
        Assert.True(gate.LockVolume());
        Assert.True(gate.VolumeLocked);
        Assert.True(new OperatorLock(settings).VolumeLocked);       // also after the player is started again
        Assert.False(gate.TryVolumePin("1111", T0).Ok);
        Assert.True(gate.VolumeLocked);

        gate.LockNow();
        Assert.True(gate.TryVolumePin(" 4321 ", T0).Ok);
        Assert.False(gate.VolumeLocked);
        Assert.True(gate.Blocks(OperatorArea.Settings, T0));        // the volume only, not Settings
    }

    [Fact]
    public void The_volume_lock_goes_with_the_pin()
    {
        var settings = new AppSettings();
        var gate = new OperatorLock(settings);
        gate.SetPin("4321", T0);
        gate.LockVolume();
        gate.SetPin("8765", T0);                            // a new PIN: still locked
        Assert.True(gate.VolumeLocked);
        gate.TurnOff();
        Assert.False(gate.VolumeLocked);

        gate.SetPin("4321", T0);
        gate.LockVolume();
        settings.OperatorPinHash = null;                    // forgotten: taken out of the settings file
        Assert.False(gate.VolumeLocked);
        gate.SetPin("2468", T0);
        Assert.False(gate.VolumeLocked);
    }

    private static readonly DateTime T0 = new(2026, 12, 16, 10, 0, 0);

    [Theory]
    [InlineData("1234", true)]
    [InlineData("12345678", true)]
    [InlineData("123", false)]
    [InlineData("123456789", false)]
    [InlineData("12a4", false)]
    [InlineData("12 4", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void The_PIN_is_four_to_eight_digits(string? pin, bool valid)
        => Assert.Equal(valid, OperatorLock.IsValidPin(pin));

    [Fact]
    public void Without_a_PIN_nothing_is_locked()
    {
        var gate = new OperatorLock(new AppSettings());
        Assert.False(gate.IsEnabled);
        foreach (var area in Enum.GetValues<OperatorArea>()) Assert.False(gate.Blocks(area, T0));
    }

    [Fact]
    public void A_new_PIN_is_kept_only_as_a_hash_and_stays_open_for_the_open_time()
    {
        var settings = new AppSettings { OperatorOpenMinutes = 2 };
        var gate = new OperatorLock(settings);
        gate.SetPin("4321", T0);
        Assert.True(gate.IsEnabled);
        Assert.DoesNotContain("4321", settings.OperatorPinHash);
        Assert.False(gate.Blocks(OperatorArea.Settings, T0.AddMinutes(1)));
        Assert.True(gate.Blocks(OperatorArea.Settings, T0.AddMinutes(2)));
    }

    [Fact]
    public void The_right_PIN_opens_it_and_a_wrong_one_does_not()
    {
        var gate = new OperatorLock(new AppSettings());
        gate.SetPin("2468", T0);
        gate.LockNow();
        Assert.True(gate.Blocks(OperatorArea.Settings, T0));
        Assert.False(gate.TryPin("1111", T0).Ok);
        Assert.True(gate.Blocks(OperatorArea.Settings, T0));
        Assert.True(gate.TryPin(" 2468 ", T0).Ok);       // (spaces around it are forgiven)
        Assert.False(gate.Blocks(OperatorArea.Settings, T0));
    }

    [Fact]
    public void While_a_locked_part_is_in_use_it_stays_open()
    {
        var gate = new OperatorLock(new AppSettings { OperatorOpenMinutes = 1 });
        gate.SetPin("2468", T0);
        gate.KeepOpen(T0.AddSeconds(50));
        Assert.False(gate.Blocks(OperatorArea.Settings, T0.AddSeconds(100)));
        Assert.True(gate.Blocks(OperatorArea.Settings, T0.AddSeconds(111)));
        gate.KeepOpen(T0.AddSeconds(200));                 // (once locked, using it does not open it again)
        Assert.True(gate.Blocks(OperatorArea.Settings, T0.AddSeconds(201)));
    }

    [Fact]
    public void Five_wrong_PINs_make_it_wait_thirty_seconds_even_for_the_right_one()
    {
        var gate = new OperatorLock(new AppSettings());
        gate.SetPin("2468", T0);
        gate.LockNow();
        for (int i = 0; i < 4; i++) Assert.False(gate.TryPin("0000", T0).LockedOut);
        var fifth = gate.TryPin("0000", T0);
        Assert.True(fifth.LockedOut);
        Assert.Equal(TimeSpan.FromSeconds(30), fifth.Wait);
        Assert.False(gate.TryPin("2468", T0.AddSeconds(10)).Ok);
        Assert.True(gate.TryPin("2468", T0.AddSeconds(31)).Ok);
    }

    [Fact]
    public void Settings_are_always_covered_and_the_rest_as_ticked()
    {
        var settings = new AppSettings
        {
            OperatorLocksScheduler = false, OperatorLocksAuto = true, OperatorLocksRecordings = false, OperatorLocksLayout = true,
        };
        var gate = new OperatorLock(settings);
        gate.SetPin("2468", T0);
        gate.LockNow();
        Assert.True(gate.Blocks(OperatorArea.Settings, T0));
        Assert.False(gate.Blocks(OperatorArea.Scheduler, T0));
        Assert.True(gate.Blocks(OperatorArea.AutoProgram, T0));
        Assert.False(gate.Blocks(OperatorArea.RecordingSchedules, T0));
        Assert.True(gate.Blocks(OperatorArea.Layout, T0));
    }

    [Fact]
    public void Turning_it_off_removes_the_PIN()
    {
        var settings = new AppSettings();
        var gate = new OperatorLock(settings);
        gate.SetPin("2468", T0);
        gate.TurnOff();
        Assert.Null(settings.OperatorPinHash);
        Assert.False(gate.Blocks(OperatorArea.Settings, T0));
    }

    [Fact]
    public void The_PIN_survives_a_new_lock_on_the_same_settings()
    {
        var settings = new AppSettings();
        new OperatorLock(settings).SetPin("97531", T0);
        var again = new OperatorLock(settings);
        Assert.True(again.Blocks(OperatorArea.Settings, T0));      // (a new start of the player begins locked)
        Assert.True(again.TryPin("97531", T0).Ok);
    }

    [Fact]
    public void The_exit_code_and_the_PIN_are_kept_apart()
    {
        var settings = new AppSettings();
        new ExitLock(settings).SetCode("exit-code");
        Assert.False(new OperatorLock(settings).IsEnabled);
        new OperatorLock(settings).SetPin("1234", T0);
        Assert.True(new ExitLock(settings).Verify("exit-code").Ok);
    }
}
