using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;

namespace RadioPlayer;

/// <summary>
/// The pre-listen bar (BK Audio Player's), in the player under the sound cards. It shows while a song is pre-listened on the
/// headphones card:
/// <list type="bullet">
/// <item>The song's whole name.</item>
/// <item>Top line: time, position, speed, volume, + (to the playlist) and ×.</item>
/// <item>Second line: the pre-listen sound card (in red), back / forward 10 s, play, pause, stop, the next song, and "Play in main".</item>
/// </list>
/// Stop goes back to the start and the bar stays; × closes it. Keys: P play / pause, Shift+P stop, N the next song.
/// </summary>
public partial class MainWindow
{
    private static readonly double[] CueSpeeds = { 0.5, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2 };

    private string? _cuePath;              // the song in the bar (null: the bar is closed)
    private string _cueTitle = "";
    private PlaylistItem? _cueItem;        // pre-listened from the playlist: "next" goes on from there
    private TimeSpan _cueLength;           // kept after Stop
    private TimeSpan _cueFrom;             // stopped: where Play starts (the start, or where the bar was clicked)
    private bool _cueWarnedSame;
    private bool _cueFilling;

    private void InitCueBar()
    {
        _cueFilling = true;
        var speeds = CueSpeeds.Select(s => new ComboItem<double>(s, s.ToString("0.##", CultureInfo.InvariantCulture) + "×")).ToList();
        CueSpeedCombo.ItemsSource = speeds;
        double speed = CueSpeeds.Contains(_settings.CueSpeed) ? _settings.CueSpeed : 1;
        CueSpeedCombo.SelectedItem = speeds.First(s => s.Value == speed);
        if (_cue != null) _cue.Speed = speed;
        CueSpeedUi(speed);
        _cueFilling = false;

        CueVolBar.Value = _settings.CueVolume;
        CueVolBar.ValueChanged += v => SetCueVolume(v);
        CueVolBar.Committed += _ => _settings.Save();
        CueSeekBar.Committed += CueSeekTo;
        CueBarUi();
    }

    /// <summary>The pre-listen volume, from the bar or from Settings › Sound cards (each follows the other).</summary>
    private void SetCueVolume(double v)
    {
        _settings.CueVolume = v;
        if (_cue != null) _cue.Volume = (float)v;
        if (Math.Abs(CueVolBar.Value - v) > 0.001) CueVolBar.Value = v;
        if (Math.Abs(CueVolumeBar.Value - v) > 0.001) CueVolumeBar.Value = v;
        CueVolumeText.Text = $"{(int)Math.Round(v * 100)}%";
    }

    /// <summary>Plays a file on the pre-listen sound card (not on air) and shows the pre-listen bar.</summary>
    private void PrelistenFile(string path, string title, PlaylistItem? item = null)
    {
        if (_cue == null) return;
        if (string.IsNullOrEmpty(_settings.CueDeviceId))
        {
            Ui.Info(this, "Choose the pre-listen sound card first: in the row under the player buttons, or in Settings, Sound cards.");
            return;
        }
        if (!AudioBackend.IsStream(path) && !File.Exists(path)) { SetStatus("That file is missing.", true); return; }
        if (!_cue.OutputOn && !_cue.Start(_settings.CueDeviceId))
        {
            Ui.Warn(this, "The pre-listen sound card is not available: " + _cue.Error + "\n\nThe song was not played anywhere else.");
            StartCueOutput();
            return;
        }
        if (!_cue.Play(path)) { Ui.Warn(this, _cue.Error ?? "Could not play the file."); return; }
        _cuePath = path;
        _cueTitle = title.Length > 0 ? title : Path.GetFileNameWithoutExtension(path);
        _cueItem = item;
        _cueLength = _cue.Length;
        _cueFrom = TimeSpan.Zero;
        CueName.Text = _cueTitle;
        CueName.ToolTip = path;
        SetStatus($"Pre-listening: {_cueTitle}");
        if (CueSameCard() && !_cueWarnedSame)
        {
            _cueWarnedSame = true;
            SetStatus("Pre-listen is using the same speakers as the main player — pick your headphones in the pre-listen bar", true);
        }
        CueBarUi();
        UpdateCueButton();
    }

    private bool CueSameCard()
        => !string.IsNullOrEmpty(_settings.CueDeviceId)
           && string.Equals(_settings.CueDeviceId, _settings.OutputDeviceId, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ the buttons

    private void CuePlay_Click(object sender, RoutedEventArgs e) => CuePlay();
    private void CuePause_Click(object sender, RoutedEventArgs e) { if (_cue is { HasTrack: true, IsPaused: false }) _cue.Pause(); CueBarUi(); }
    private void CueStop_Click(object sender, RoutedEventArgs e) => CueStopToStart();
    private void CueBack_Click(object sender, RoutedEventArgs e) => CueJump(-10);
    private void CueFwd_Click(object sender, RoutedEventArgs e) => CueJump(10);
    private void CueNext_Click(object sender, RoutedEventArgs e) => CuePrelistenNext();
    private void CueClose_Click(object sender, RoutedEventArgs e) => CueClose();

    private void CuePlay()
    {
        if (_cue == null || _cuePath == null) return;
        if (_cue.HasTrack)
        {
            if (_cue.IsPaused) _cue.Resume();
        }
        else
        {
            // stopped (or played to its end): again from the start, or from where the bar was clicked
            if (!_cue.OutputOn && !_cue.Start(_settings.CueDeviceId))
            {
                SetStatus("The pre-listen sound card is not available: " + _cue.Error, true);
                StartCueOutput();
                return;
            }
            if (!_cue.Play(_cuePath, _cueFrom)) { SetStatus(_cue.Error ?? "Could not play the file.", true); return; }
            _cueFrom = TimeSpan.Zero;
        }
        CueBarUi();
        UpdateCueButton();
    }

    /// <summary>Stop: back to the start; the bar stays (Play starts it again).</summary>
    private void CueStopToStart()
    {
        if (_cue == null || _cuePath == null) return;
        _cue.Stop();
        _cueFrom = TimeSpan.Zero;
        CueBarUi();
        UpdateCueButton();
    }

    private void CueClose()
    {
        _cue?.Stop();
        _cuePath = null;
        _cueItem = null;
        CueBarUi();
        UpdateCueButton();
    }

    private void CueJump(double seconds)
    {
        if (_cue == null || _cuePath == null) return;
        var len = CueLen();
        if (_cue.HasTrack)
        {
            double to = Math.Clamp(_cue.Position.TotalSeconds + seconds, 0, Math.Max(0, (len > TimeSpan.Zero ? len.TotalSeconds : double.MaxValue) - 0.5));
            _cue.Seek(TimeSpan.FromSeconds(to));
        }
        else
            _cueFrom = TimeSpan.FromSeconds(Math.Clamp(_cueFrom.TotalSeconds + seconds, 0, Math.Max(0, len.TotalSeconds - 0.5)));
        CueBarUi();
    }

    private void CueSeekTo(double fraction)
    {
        if (_cue == null || _cuePath == null) return;
        var len = CueLen();
        if (len <= TimeSpan.Zero) return;
        var at = TimeSpan.FromSeconds(Math.Clamp(fraction, 0, 1) * len.TotalSeconds);
        if (_cue.HasTrack) _cue.Seek(at);
        else _cueFrom = at;
        CueBarUi();
    }

    private TimeSpan CueLen()
    {
        if (_cue is { HasTrack: true } && _cue.Length > TimeSpan.Zero) _cueLength = _cue.Length;
        return _cueLength;
    }

    /// <summary>The next song to pre-listen: the one after the pre-listened playlist song, or else after the song on air.</summary>
    private void CuePrelistenNext()
    {
        if (string.IsNullOrEmpty(_settings.CueDeviceId)) { SetStatus("Pre-listen is off — choose its sound card under the player buttons or in Settings › Sound cards."); return; }
        var items = _playlist.Items;
        int from = _cueItem != null && items.Contains(_cueItem) ? items.IndexOf(_cueItem)
                 : _playlist.CurrentItem != null ? items.IndexOf(_playlist.CurrentItem) : -1;
        var next = from + 1 < items.Count ? items[from + 1] : null;
        if (next == null) { SetStatus(items.Count > 0 ? "There is no next song in the playlist to pre-listen." : "The playlist is empty."); return; }
        PrelistenFile(next.Path, CueTitleOf(next), next);
    }

    private static string CueTitleOf(PlaylistItem t) => string.IsNullOrWhiteSpace(t.Artist) ? t.Title : $"{t.Artist} — {t.Title}";

    /// <summary>+ : the pre-listened song goes to the end of the playlist.</summary>
    private async void CueAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_cuePath == null) return;
        await AddPaths(new[] { _cuePath }, source: "Pre-listen");
        SetStatus($"“{_cueTitle}” is added to the end of the playlist.");
    }

    /// <summary>"Play in main": the pre-listened song goes on air, from where the pre-listen is (already in the playlist: that entry).</summary>
    private async void CueToMain_Click(object sender, RoutedEventArgs e)
    {
        if (_cue == null || _cuePath == null) return;
        var at = _cue.HasTrack ? _cue.Position : _cueFrom;
        string path = _cuePath, title = _cueTitle;
        var item = _cueItem != null && _playlist.Items.Contains(_cueItem) ? _cueItem : null;
        CueClose();
        if (item == null)
        {
            var added = await _playlist.InsertAfterCurrentAsync(new[] { path }, "Pre-listen (played in the main player)");
            item = added.FirstOrDefault();
            if (item == null) { SetStatus($"Could not put “{title}” in the playlist.", true); return; }
        }
        _playlist.PlayItem(item);
        if (at >= TimeSpan.FromSeconds(1) && _engine.Current?.Tag == item) _engine.Seek(at);
        SetStatus($"Playing “{title}” in the main player" + (at >= TimeSpan.FromSeconds(1) ? $" from {FormatTime(at)}" : ""));
    }

    private void CueSpeed_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_cueFilling || CueSpeedCombo.SelectedItem is not ComboItem<double> s) return;
        _settings.CueSpeed = s.Value;
        if (_cue != null) _cue.Speed = s.Value;
        CueSpeedUi(s.Value);
        _settings.Save();
    }

    /// <summary>A speed other than 1× stands out, as the main player's does.</summary>
    private void CueSpeedUi(double speed) => SetMini(CueSpeedIcon, CueSpeedCombo, null, Math.Abs(speed - 1) > 0.001);

    /// <summary>P / Shift+P / N (BK Audio Player's keys). False when there is nothing to do, so the key goes on to others.</summary>
    private bool CueKey(System.Windows.Input.Key key, bool shift)
    {
        if (key == System.Windows.Input.Key.N && !shift)
        {
            if (string.IsNullOrEmpty(_settings.CueDeviceId)) return false;
            CuePrelistenNext();
            return true;
        }
        if (key != System.Windows.Input.Key.P || _cue == null || _cuePath == null) return false;
        if (shift) CueStopToStart();
        else if (!_cue.HasTrack || _cue.IsPaused) CuePlay();
        else { _cue.Pause(); CueBarUi(); }
        return true;
    }

    // ------------------------------------------------------------------ what the bar shows

    /// <summary>Shows or hides the bar and brings its time, position and buttons up to date (the cue timer calls it 4 times a second).</summary>
    private void CueBarUi()
    {
        bool open = _cuePath != null && _cue != null;
        CueBar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open) return;
        var len = CueLen();
        var pos = _cue!.HasTrack ? _cue.Position : _cueFrom;
        CueTime.Text = FormatTime(pos) + " / " + (len > TimeSpan.Zero ? FormatTime(len) : "–:––");
        if (!CueSeekBar.IsScrubbing) CueSeekBar.Value = len > TimeSpan.Zero ? pos.TotalSeconds / len.TotalSeconds : 0;
        bool playing = _cue.HasTrack && !_cue.IsPaused;
        CuePlayBtn.Tag = playing ? "on" : "";
        CuePauseBtn.Tag = _cue.HasTrack && _cue.IsPaused ? "on" : "";
        bool same = CueSameCard();
        CueBarCombo.BorderThickness = new Thickness(same ? 1.5 : 1);
        if (same) CueBarCombo.SetResourceReference(Control.BorderBrushProperty, "DangerBrush");
        else CueBarCombo.ClearValue(Control.BorderBrushProperty);
        CueBarCombo.ToolTip = same
            ? "Pre-listen plays on the same sound card as the main player — pick your headphones here"
            : "The sound card the pre-listen plays on (shown in red, so it stands apart from the main player’s)";
    }
}
