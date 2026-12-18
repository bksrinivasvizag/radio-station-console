using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer.Core.Tests;

public class ExitLockTests
{
    private static readonly DateTime T0 = new(2026, 12, 8, 12, 0, 0);

    [Fact]
    public void Without_a_code_anything_may_close_the_player()
    {
        var gate = new ExitLock(new AppSettings());
        Assert.False(gate.IsEnabled);
        Assert.True(gate.Verify(null).Ok);
        Assert.True(gate.Verify("whatever").Ok);
    }

    [Fact]
    public void The_right_code_opens_and_a_wrong_one_does_not()
    {
        var settings = new AppSettings();
        var gate = new ExitLock(settings);
        gate.SetCode("Om-Shanti-108");

        Assert.True(gate.IsEnabled);
        Assert.True(gate.Verify("Om-Shanti-108", T0).Ok);
        Assert.False(gate.Verify("om-shanti-108", T0).Ok);       // case matters
        Assert.False(gate.Verify("", T0).Ok);
        Assert.False(gate.Verify(null, T0).Ok);
    }

    [Fact]
    public void The_code_is_never_stored_as_text_and_is_salted()
    {
        var a = new AppSettings();
        var b = new AppSettings();
        new ExitLock(a).SetCode("secret-code");
        new ExitLock(b).SetCode("secret-code");

        Assert.DoesNotContain("secret-code", a.ExitCodeHash);
        Assert.StartsWith("v1:", a.ExitCodeHash);
        Assert.NotEqual(a.ExitCodeHash, b.ExitCodeHash);          // different salts

        // survives being saved and loaded again (as AppSettings.Save and Load do it: a number that is not set, such as the Recorder
        // window's place before it was first opened, is NaN and is written as "NaN")
        var options = new System.Text.Json.JsonSerializerOptions
        {
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };
        var json = System.Text.Json.JsonSerializer.Serialize(a, options);
        var back = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json, options)!;
        Assert.True(new ExitLock(back).Verify("secret-code").Ok);
    }

    [Fact]
    public void Short_codes_are_refused()
    {
        var gate = new ExitLock(new AppSettings());
        Assert.Throws<ArgumentException>(() => gate.SetCode("abc"));
        Assert.False(gate.IsEnabled);
    }

    [Fact]
    public void Guessing_is_slowed_down_after_three_misses_and_the_wait_grows()
    {
        var gate = new ExitLock(new AppSettings());
        gate.SetCode("1234");

        var r1 = gate.Verify("0000", T0);
        Assert.Equal(2, r1.TriesLeft);
        var r2 = gate.Verify("0001", T0);
        Assert.Equal(1, r2.TriesLeft);
        var r3 = gate.Verify("0002", T0);
        Assert.True(r3.LockedOut);
        Assert.Equal(TimeSpan.FromSeconds(30), r3.Wait);

        // during the wait even the right code is refused
        var blocked = gate.Verify("1234", T0.AddSeconds(10));
        Assert.False(blocked.Ok);
        Assert.Equal(TimeSpan.FromSeconds(20), blocked.Wait);

        // afterwards the right code works and resets the counter
        Assert.True(gate.Verify("1234", T0.AddSeconds(31)).Ok);
        Assert.Equal(2, gate.Verify("9999", T0.AddMinutes(5)).TriesLeft);

        // keep missing: 6th miss waits a minute
        gate.Verify("9998", T0.AddMinutes(5));
        var third = gate.Verify("9997", T0.AddMinutes(5));
        Assert.Equal(TimeSpan.FromSeconds(30), third.Wait);
        gate.Verify("x", T0.AddMinutes(6)); gate.Verify("x", T0.AddMinutes(6));
        Assert.Equal(TimeSpan.FromSeconds(60), gate.Verify("x", T0.AddMinutes(6)).Wait);
    }

    [Fact]
    public void Clearing_the_lock_lets_the_player_close_again()
    {
        var settings = new AppSettings();
        var gate = new ExitLock(settings);
        gate.SetCode("1234");
        gate.Clear();
        Assert.False(gate.IsEnabled);
        Assert.Null(settings.ExitCodeHash);
        Assert.True(gate.Verify("anything").Ok);
    }

    [Fact]
    public void A_damaged_hash_never_lets_anyone_in()
    {
        var gate = new ExitLock(new AppSettings { ExitCodeHash = "v1:100000:!!!:???" });
        Assert.True(gate.IsEnabled);
        Assert.False(gate.Verify("1234").Ok);
        Assert.False(new ExitLock(new AppSettings { ExitCodeHash = "garbage" }).Verify("garbage").Ok);
    }
}

public class ControlVisibilityTests
{
    [Fact]
    public void Hiding_and_showing_a_control_is_remembered_and_announced()
    {
        var settings = new AppSettings();
        var vis = new ControlVisibility(settings);
        int changes = 0;
        vis.Changed += () => changes++;

        vis.SetHidden("transport.stop", true);
        Assert.True(vis.IsHidden("transport.stop"));
        Assert.True(vis.IsHidden("TRANSPORT.STOP"));             // keys are case-insensitive
        Assert.Equal(new[] { "transport.stop" }, settings.HiddenControls);

        vis.SetHidden("transport.stop", true);                   // no change, no event
        Assert.Equal(1, changes);

        vis.SetHidden("transport.stop", false);
        Assert.False(vis.IsHidden("transport.stop"));
        Assert.Empty(settings.HiddenControls);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Show_all_and_the_simple_preset()
    {
        var settings = new AppSettings();
        var vis = new ControlVisibility(settings);
        var all = new[] { "a", "b", "c", "d" };

        vis.ShowOnly(new[] { "a", "c" }, all);
        Assert.False(vis.IsHidden("a"));
        Assert.True(vis.IsHidden("b"));
        Assert.True(vis.IsHidden("d"));

        int changes = 0;
        vis.Changed += () => changes++;
        vis.ShowAll();
        Assert.Empty(settings.HiddenControls);
        vis.ShowAll();                                           // already empty: nothing to announce
        Assert.Equal(1, changes);
    }
}
