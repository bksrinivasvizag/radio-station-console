using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;

namespace RadioPlayer;

/// <summary>Colour theme, the pre-listen (cue) sound card and the sound-card test beeps.</summary>
public partial class MainWindow
{
    private CuePlayer? _cue;
    private readonly DispatcherTimer _cueTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _cueFinished;

    private void InitLook()
    {
        // theme first, so every window created after this one starts in the chosen colours (App does not apply it: this does)
        ThemeManager.Apply(_settings.Theme);
        ThemeCombo.ItemsSource = ThemePalette.All;
        ThemeCombo.SelectedItem = ThemeManager.Current;

        CueVolumeBar.Value = _settings.CueVolume;
        CueVolumeText.Text = $"{(int)Math.Round(_settings.CueVolume * 100)}%";
        CueVolumeBar.ValueChanged += SetCueVolume;               // (the pre-listen bar's volume follows: MainWindow.Cue.cs)
        CueVolumeBar.AddHandler(PointerReleasedEvent, (_, _) => _settings.Save(), RoutingStrategies.Tunnel, handledEventsToo: true);

        _cue = new CuePlayer { Volume = (float)_settings.CueVolume };
        _cue.Finished += () => _cueFinished = true;            // audio thread: only set a flag, the timer does the UI work
        _cueTimer.Tick += (_, _) => CueTick();
        _cueTimer.Start();
        InitCueBar();
    }

    /// <summary>Fills the pre-listen card list. Called once the sound cards have been listed (OnLoaded).</summary>
    private void InitCueDevices()
    {
        // pre-listen card: "not used" plus every active output
        var cueDevices = new[] { new AudioDevice("", "Not used (pre-listen off)") }.Concat(_devices.Where(d => d.Id != "")).ToList();
        CueCombo.ItemsSource = cueDevices;
        var wanted = cueDevices.FirstOrDefault(d => d.Id == (_settings.CueDeviceId ?? ""));
        if (wanted == null && !string.IsNullOrEmpty(_settings.CueDeviceId))
        {
            // the saved card is not plugged in: keep the choice, show it by id, never move pre-listen to another card
            wanted = new AudioDevice(_settings.CueDeviceId!, "(missing sound card)");
            cueDevices.Add(wanted);
            CueCombo.ItemsSource = null;
            CueCombo.ItemsSource = cueDevices;
        }
        CueCombo.SelectedItem = wanted ?? cueDevices[0];
        StartCueOutput();
    }

    private void StartCueOutput()
    {
        if (_cue == null) return;
        if (string.IsNullOrEmpty(_settings.CueDeviceId))
        {
            _cue.CloseOutput();
            CueStatus.Text = "Pre-listen is off. Choose a sound card to turn it on.";
            if (_cuePath != null) CueClose();
        }
        else if (_cue.Start(_settings.CueDeviceId))
        {
            CueStatus.Text = "Pre-listen is ready.";
        }
        else
        {
            CueStatus.Text = "Pre-listen card not available: " + _cue.Error;
        }
        UpdateCueButton();
    }

    private void CueDevice_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || CueCombo.SelectedItem is not AudioDevice dev) return;
        _settings.CueDeviceId = string.IsNullOrEmpty(dev.Id) ? null : dev.Id;
        _settings.Save();
        StartCueOutput();
    }

    private void Theme_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (ThemeCombo.SelectedItem is not ThemePalette p || p.Id == _settings.Theme) return;
        _settings.Theme = p.Id;
        ThemeManager.Apply(p);
        if (!_loadingSettings) _settings.Save();
    }

    // ----------------------------------------------------------------------------- pre-listen button

    /// <summary>The Library's Pre-listen: the selected song in the pre-listen bar; pressed again on the same song, the bar closes.</summary>
    private void LibraryCue_Click(object? sender, RoutedEventArgs e)
    {
        if (_cue == null) return;
        if (LibraryGrid.SelectedItem is not LibraryTrack t)
        {
            if (_cuePath != null) { CueClose(); return; }
            SetStatus("Select a track in the library to pre-listen.");
            return;
        }
        if (_cue.HasTrack && string.Equals(_cuePath, t.Path, StringComparison.OrdinalIgnoreCase)) { CueClose(); return; }
        PrelistenFile(t.Path, string.IsNullOrWhiteSpace(t.Artist) ? t.Title : $"{t.Artist} — {t.Title}");
    }

    private void CueTick()
    {
        if (_cue == null) return;
        // played to its end: back to the start, the bar stays (Play starts it again)
        if (_cueFinished) { _cueFinished = false; if (!_cue.HasTrack) _cueFrom = TimeSpan.Zero; UpdateCueButton(); CueBarUi(); return; }
        if (_cue.HasTrack) UpdateCueButton();
        if (_cuePath != null) CueBarUi();
    }

    private void UpdateCueButton()
    {
        if (_cue == null) return;
        CueButton.Content = _cue.HasTrack
            ? $"■ {FormatTime(_cue.Position)} / {FormatTime(_cue.Length)}"
            : "Pre-listen";
    }

    // ----------------------------------------------------------------------------- test beeps

    private async void TestBeepMain_Click(object? sender, RoutedEventArgs e)
    {
        // (asked over the Settings window, where the button is)
        if (_engine.HasTrack && !Ui.Confirm(DialogOwner, "Music is playing on air. The beep goes to the same sound card and will be heard by listeners.\n\nPlay it anyway?")) return;
        DeviceStatus.Text = "Playing the test beep on the on-air card…";
        var error = await AudioDevices.TestBeepAsync(_settings.OutputDeviceId, allowDefault: true);
        DeviceStatus.Text = error ?? "The test beep was played on the on-air sound card.";
    }

    private async void TestBeepCue_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_settings.CueDeviceId))
        {
            CueStatus.Text = "Choose a pre-listen sound card first.";
            return;
        }
        CueStatus.Text = "Playing the test beep on the pre-listen card…";
        var error = await AudioDevices.TestBeepAsync(_settings.CueDeviceId, allowDefault: false);
        CueStatus.Text = error ?? "The test beep was played on the pre-listen sound card.";
    }
}
