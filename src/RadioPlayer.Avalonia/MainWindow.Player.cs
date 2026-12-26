using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using IconControl = RadioPlayer.Controls.Icon;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The player bar under the playlist, made the same as BK Audio Player's: shuffle, loop all / loop one, stop after each song,
/// clear at end, remove played, Fade with its fade-time box, "Between songs", Announcement, mute, the time display,
/// "Stop at…", favourite, sound output, speed and the sleep timer. The level meters and the volume are this console's own.
/// </summary>
public partial class MainWindow
{
    private static readonly int[] FadeTimes = { 1, 2, 3, 5, 8, 10, 15, 20, 30 };
    private static readonly double[] SpeedChoices = { 0.5, 0.75, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2 };
    private static readonly double[] CrossfadeChoices = { 2, 3, 4, 5, 6, 8, 10, 12 };
    private static readonly int[] GapChoices = { 2, 5, 10, 30 };
    private static readonly IBrush DefaultYellow = Frozen(Color.FromRgb(0xFF, 0xD4, 0x3B));
    private static readonly IBrush FavPink = Frozen(Color.FromRgb(0xFF, 0x5C, 0x9A));

    private StopAtSchedule _stopAt = null!;
    private StopAtWindow? _stopAtWindow;
    private int _fadeChoice;               // a fade time chosen in the box beside Fade for the moment (0 = the default from Settings)
    private bool _muted;
    private bool _annOn;
    private double _annMul = 1, _annFrom = 1, _annTo = 1, _annMs = 500;
    private DateTime _annStart;
    private readonly DispatcherTimer _annTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private bool _stopAtFlash;
    private bool _settingBetween;
    private string? _favPath;              // the playing file, while it is in the library (only those can be favourites)

    private int FadeNow => _fadeChoice > 0 ? _fadeChoice : Math.Max(1, _settings.FadeOutSeconds);

    private static IBrush Frozen(Color c) => new ImmutableSolidColorBrush(c);

    // =================================================================== start

    private void InitPlayerBar()
    {
        _stopAt = new StopAtSchedule(_settings);
        _stopAt.Changed += () => { _settings.Save(); UpdateStopAtButton(); };

        SpeedCombo.ItemsSource = SpeedChoices.Select(v => new ComboItem<double>(v, $"{v:0.##}×")).ToList();
        SelectValue(SpeedCombo, SpeedChoices.OrderBy(v => Math.Abs(v - _settings.Speed)).First());

        if (!FadeTimes.Contains(_settings.FadeOutSeconds)) _settings.FadeOutSeconds = 3;
        FadeLenCombo.ItemsSource = FadeTimes.Select(s => new ComboItem<int>(s, s == 1 ? "1 second" : $"{s} seconds")).ToList();
        SelectValue(FadeLenCombo, _settings.FadeOutSeconds);

        if (_settings.GapSeconds > 0 && !GapChoices.Contains((int)_settings.GapSeconds)) _settings.GapSeconds = 5;
        GapCombo.ItemsSource = new[] { new ComboItem<int>(0, "Off — crossfade (or straight on)") }
            .Concat(GapChoices.Select(s => new ComboItem<int>(s, $"{s} seconds of silence"))).ToList();
        SelectValue(GapCombo, (int)_settings.GapSeconds);

        AnnounceLevelCombo.ItemsSource = new[] { 10, 20, 30, 40, 50 }.Select(v => new ComboItem<int>(v, $"{v}%")).ToList();
        if (_settings.AnnouncementLevel is < 10 or > 50) _settings.AnnouncementLevel = 20;
        SelectValue(AnnounceLevelCombo, _settings.AnnouncementLevel);
        AnnounceCheck.IsChecked = _settings.AnnouncementEnabled;

        if (_settings.LoopOne && _settings.RepeatPlaylist) { _settings.RepeatPlaylist = false; RepeatCheck.IsChecked = false; }
        StopEachCheck.IsChecked = _settings.StopAfterEach;
        ClearEndCheck.IsChecked = _settings.ClearAtEnd;
        SkipSilenceCheck.IsChecked = _settings.SkipSilence;
        LoopOneToggle.IsChecked = _settings.LoopOne;
        ShuffleToggle.IsChecked = _settings.ShuffleMode;
        ToolTip.SetShowOnDisabled(FavButton, true);

        _annTimer.Tick += (_, _) => AnnounceStep();
        _playlist.Notice += m => SetStatus(m);
        _playlist.GapChanged += UpdateGapNote;
        _playlist.StoppedAfterSong += () => { if (Ui.Picked<int>(SleepCombo) == -1) SleepCombo.SelectedIndex = 0; };
        SeekBar.ValueChanged += v =>
        {
            if (SeekBar.IsScrubbing && _engine.Current is { } cur) ShowPlayerTimes(TimeSpan.FromSeconds(cur.PlayLength.TotalSeconds * v), cur.PlayLength);
        };

        // show / hide: the Settings page, the columns of every list, and BK's rules for hidden parts
        _vis.OpenOptions = () => OpenSettings("showhide");
        _vis.Message += m => SetStatus(m);
        _vis.ColumnLayoutChanged += () => _settings.Save();              // (list column widths and order, kept between sessions)
        _vis.AddGrid(PlaylistGrid, "playlist", "Columns — playlist");
        _vis.AddGrid(LibraryGrid, "library", "Columns — Library songs");
        _vis.AddGrid(ScheduleGrid, "scheduler", "Columns — Scheduler");
        _vis.AddGrid(AdsGrid, "ads", "Columns — Ads");
        _vis.AddGrid(YtGrid, "youtube", "Columns — YouTube");
        foreach (var o in AutoProgramView.ShowHideOptions) _vis.AddExtra("Auto program", o);
        var dialogKeys = LibraryDialogs.ShowHideOptions.ToDictionary(o => o, o => _vis.AddExtra("Library dialogs", o));
        LibraryDialogs.Hidden = o => dialogKeys.TryGetValue(o, out var k) && _vis.Visibility.IsHidden(k);
        _vis.Visibility.Changed += () => { _settings.Save(); ApplyShowHideRules(); };
        ApplyShowHideRules();
        BuildShowHidePanel();

        // fit the player rows again when a part shows, hides or grows (Between songs, Announcement, the fade time, the sleep countdown)
        _vis.Visibility.Changed += QueueFitPlayerControls;
        foreach (var g in new Control[] { TransportGroup, VolGroup, SpeedMini, SleepMini })
            g.SizeChanged += (_, e) => { if (e.WidthChanged) QueueFitPlayerControls(); };
        QueueFitPlayerControls();

        PlaylistGrid.ContextMenu = new ContextMenu();         // filled when it opens (MainWindow.Playlist.cs)
        AddHandler(KeyDownEvent, PlaylistKeys, RoutingStrategies.Tunnel);      // (WPF's PreviewKeyDown)

        UpdateFadeLen();
        UpdateTransButton();
        UpdateAnnounceButton();
        ApplyVolume();
        UpdateStopAtButton();
        ShowPlayerTimes(TimeSpan.Zero, TimeSpan.Zero);
        UpdatePlayerTrack(null);
        AddHandler(KeyDownEvent, PlayerKeys, RoutingStrategies.Tunnel);
    }

    private static void SelectValue<T>(ComboBox combo, T value)
    {
        foreach (var item in combo.Items)
            if (item is ComboItem<T> ci && EqualityComparer<T>.Default.Equals(ci.Value, value)) { combo.SelectedItem = ci; return; }
    }

    /// <summary>Called about twice a second by the UI timer.</summary>
    private void PlayerBarTick(DateTime now)
    {
        if (_stopAt.Tick(now) is { } due) StopAtDue(due.Item, due.FadeSeconds);
        _playlist.Tick(now);                                  // songs with a set time ("Play at a specific time")
        UpdateStopAtButton();
        UpdateGapNote();
        UpdateSleepLeft();
    }

    // =================================================================== now playing

    /// <summary>Art colour, format tag and favourite heart for the song on air (null: nothing plays).</summary>
    private void UpdatePlayerTrack(PlaylistItem? item)
    {
        if (item == null) ArtTile.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        else
        {
            // as in BK Audio Player: each song has a colour of its own
            int h = Hue(item.Title + "|" + item.Path);
            // (WPF's LinearGradientBrush(from, to, 45°): from the top left corner, along 45°)
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(Math.Cos(Math.PI / 4), Math.Sin(Math.PI / 4), RelativeUnit.Relative),
                GradientStops = { new GradientStop(Hsl(h, 0.75, 0.62), 0), new GradientStop(Hsl((h + 60) % 360, 0.80, 0.60), 1) },
            };
            ArtTile.Background = brush.ToImmutable();
        }
        string ext = item == null ? "" : Path.GetExtension(item.Path).TrimStart('.').ToUpperInvariant();
        FormatText.Text = ext;
        FormatChip.IsVisible = ext.Length > 0;
        UpdateFav(item);
    }

    private static int Hue(string s)
    {
        int h = 0;
        foreach (char ch in s) h = unchecked(h * 31 + ch);
        return (int)((uint)h % 360);
    }

    private static Color Hsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        (double r, double g, double b) = h < 60 ? (c, x, 0d) : h < 120 ? (x, c, 0d) : h < 180 ? (0d, c, x)
                                       : h < 240 ? (0d, x, c) : h < 300 ? (x, 0d, c) : (c, 0d, x);
        static byte B(double v) => (byte)Math.Clamp(Math.Round(v * 255), 0, 255);
        return Color.FromRgb(B(r + m), B(g + m), B(b + m));
    }

    private void UpdateFav(PlaylistItem? item)
    {
        LibraryTrack? t = null;
        if (item != null)
        {
            try { t = _library.Get(item.Path); } catch { /* the library cannot be read: no heart */ }
        }
        _favPath = t?.Path;
        bool on = t?.Bookmarked == true;
        FavButton.IsEnabled = t != null;
        FavIcon.Kind = on ? "heartFill" : "heart";
        if (on) FavButton.Foreground = FavPink; else FavButton.ClearValue(ForegroundProperty);
        ToolTip.SetTip(FavButton, item == null ? "Favourite (F)"
            : t == null ? "Favourite (F) — only songs of the Library can be favourites"
            : on ? "Favourite (F) — click to take it out of the favourites"
            : "Favourite (F) — favourites are the Library's bookmarks");
    }

    private void Fav_Click(object? sender, RoutedEventArgs e)
    {
        if (_favPath == null) return;
        LibraryTrack? t;
        try { t = _library.Get(_favPath); } catch { t = null; }
        if (t == null) return;
        bool on = !t.Bookmarked;
        _library.MassUpdate(new[] { _favPath }, new TrackPatch { Bookmarked = on });
        SetStatus(on ? $"Added “{t.Title}” to the favourites (the Library's bookmarks)." : $"“{t.Title}” is no longer a favourite.");
        UpdateFav(_playlist.CurrentItem);
        RunSearch();
    }

    // =================================================================== times

    /// <summary>The two times beside the position bar, as the time mode says (BK Audio Player's three modes).</summary>
    private void ShowPlayerTimes(TimeSpan pos, TimeSpan len)
    {
        string mode = _settings.TimeMode;
        bool known = len > TimeSpan.Zero;
        ElapsedText.Text = FormatTime(pos) + (mode == "both" && known ? " / " + FormatTime(len) : "");
        RemainingText.Text = !known ? "0:00" : mode == "total" ? FormatTime(len) : "−" + FormatTime(len - pos);
    }

    /// <summary>(WPF's MouseLeftButtonUp on the times.)</summary>
    private void TimeMode_Click(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        _settings.TimeMode = _settings.TimeMode switch { "left" => "both", "both" => "total", _ => "left" };
        _settings.Save();
        if (_engine.Current is { } cur) ShowPlayerTimes(cur.Position, cur.PlayLength);
        else ShowPlayerTimes(TimeSpan.Zero, TimeSpan.Zero);
        SetStatus(_settings.TimeMode switch
        {
            "both" => "Showing played / full length and time left.",
            "total" => "Showing played and full length.",
            _ => "Showing played and time left.",
        });
    }

    // =================================================================== modes

    private void Shuffle_Click(object? sender, RoutedEventArgs e)
    {
        bool on = ShuffleToggle.IsChecked == true;
        _playlist.SetShuffle(on);
        SaveModes(on ? "Shuffle: on — the songs not played yet are mixed, and mixed again at every new round." : "Shuffle: off.");
    }

    private void LoopAll_Click(object? sender, RoutedEventArgs e)
    {
        bool on = RepeatCheck.IsChecked == true;
        _settings.RepeatPlaylist = on;
        if (on && _settings.LoopOne) { _settings.LoopOne = false; LoopOneToggle.IsChecked = false; }
        SaveModes(on ? "Loop all: on." : "Loop: off.");
    }

    private void LoopOne_Click(object? sender, RoutedEventArgs e)
    {
        bool on = LoopOneToggle.IsChecked == true;
        _settings.LoopOne = on;
        if (on && _settings.RepeatPlaylist) { _settings.RepeatPlaylist = false; RepeatCheck.IsChecked = false; }
        SaveModes(on ? "Loop one: on — the playing song starts again when it ends (Next still moves on)." : "Loop: off.");
    }

    private void StopEach_Click(object? sender, RoutedEventArgs e)
    {
        _settings.StopAfterEach = StopEachCheck.IsChecked == true;
        SaveModes(_settings.StopAfterEach ? "Stop after each song: on — press Play for the next one." : "Stop after each song: off.");
    }

    private void ClearEnd_Click(object? sender, RoutedEventArgs e)
    {
        _settings.ClearAtEnd = ClearEndCheck.IsChecked == true;
        SaveModes(_settings.ClearAtEnd ? "Clear at end: on — the playlist is cleared after its last song." : "Clear at end: off — the playlist stays.");
    }

    private void SkipSilence_Click(object? sender, RoutedEventArgs e)
    {
        _settings.SkipSilence = SkipSilenceCheck.IsChecked == true;
        SaveModes(_settings.SkipSilence ? "Skip silence: on — songs start at their first sound and end after their last one." : "Skip silence: off — songs play from the start to the end of their file.");
        _playlist.SkipSilenceChanged();
    }

    private void RemovePlayed_Click(object? sender, RoutedEventArgs e)
    {
        _settings.QueueMode = QueueCheck.IsChecked == true;
        SaveModes(_settings.QueueMode
            ? "Remove played: on — each song leaves the playlist after it has played (or when Next skips it)."
            : "Remove played: off — songs stay in the playlist.");
    }

    private void SaveModes(string message)
    {
        if (!_loadingSettings) _settings.Save();
        _playlist.RefreshNext();
        UpdateComingUp(DateTime.Now);
        RefreshPlanned();
        SetStatus(message);
    }

    // =================================================================== fade

    private void FadeOut_Click(object? sender, RoutedEventArgs e)
    {
        if (_playlist.GapUntil != null)
        {
            _playlist.CancelGap();
            SetStatus("The silence was ended — the music stays stopped.");
            return;
        }
        if (!_engine.HasTrack) return;
        _log.LogAction($"Fade out and stop ({FadeNow} s){OnAirWords()}");
        SwitchAutoOffForStop();
        _playlist.FadeOutAndStop(FadeNow);
        SetStatus($"Fading out over {FadeNow} s and stopping…");
        RefreshLog();
    }

    private void UpdateFadeLen()
    {
        int v = FadeNow, def = _settings.FadeOutSeconds;
        FadeLenText.Text = $"{v}s";
        FadeLenButton.Tag = v == def ? "def" : null;
        ToolTip.SetTip(FadeLenButton, $"Fade-out: {v} s{(v == def ? " (the default)" : $" — the default is {def} s")} — click to choose");
        ToolTip.SetTip(FadeButton, $"Fade out and stop ({v} s)");
    }

    private void FadeLen_Click(object? sender, RoutedEventArgs e)
    {
        int now = FadeNow, def = _settings.FadeOutSeconds;
        var menu = new ContextMenu { PlacementTarget = FadeLenButton };
        menu.Items.Add(MenuTitle("FADE-OUT TIME"));
        foreach (var s in FadeTimes)
        {
            var header = new TextBlock { Text = s == def ? $"{s} s  — default" : $"{s} s" };
            if (s == def) header.Foreground = DefaultYellow;
            var item = new MenuItem { Header = header, IsChecked = s == now };
            int secs = s;
            item.Click += (_, _) =>
            {
                _fadeChoice = secs == _settings.FadeOutSeconds ? 0 : secs;
                UpdateFadeLen();
                SetStatus($"Fade-out: {secs} s{(secs == _settings.FadeOutSeconds ? " (the default)" : "")}.");
            };
            menu.Items.Add(item);
        }
        if (now != def)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuAction($"Make {now} s the default", true, () =>
            {
                _settings.FadeOutSeconds = now;
                _fadeChoice = 0;
                SelectValue(FadeLenCombo, now);
                _settings.Save();
                UpdateFadeLen();
                SetStatus($"Default fade-out: {now} s.");
            }));
        }
        menu.Open(FadeLenButton);
    }

    private void FadeLenDefault_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || FadeLenCombo.SelectedItem is not ComboItem<int> c) return;
        _settings.FadeOutSeconds = c.Value;
        if (_fadeChoice == c.Value) _fadeChoice = 0;
        _settings.Save();
        UpdateFadeLen();
    }

    // =================================================================== between songs

    private void UpdateTransButton()
    {
        double gap = _settings.GapSeconds, xf = _engine.CrossfadeSeconds;
        bool on = gap > 0 || xf > 0;
        TransButton.IsVisible = on;
        if (!on) return;
        bool isGap = gap > 0;
        double secs = isGap ? gap : xf;
        TransIcon.Kind = isGap ? "silence" : "between";
        TransText.Text = $"{secs:0.#}s";
        TransButton.Tag = isGap ? "gap" : null;
        ToolTip.SetTip(TransButton, $"Between songs: {(isGap ? $"{secs:0.#} seconds of silence" : $"crossfade ({secs:0.#} s)")} — click to change or turn off");
    }

    private void Trans_Click(object? sender, RoutedEventArgs e)
    {
        double gap = _settings.GapSeconds, xf = _engine.CrossfadeSeconds;
        var menu = new ContextMenu { PlacementTarget = TransButton };
        menu.Items.Add(MenuTitle("BETWEEN SONGS"));
        foreach (var s in CrossfadeChoices)
        {
            double secs = s;
            var item = MenuAction($"Crossfade ({s:0.#} s)", true, () => SetBetween(0, secs));
            item.IsChecked = gap <= 0 && Math.Abs(xf - s) < 0.01;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        foreach (var s in GapChoices)
        {
            int secs = s;
            var item = MenuAction($"{s} seconds of silence", true, () => SetBetween(secs, null));
            item.IsChecked = Math.Abs(gap - s) < 0.01;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var off = MenuAction("Play straight on (turn this off)", true, () => SetBetween(0, 0));
        MarkReset(off);     // (this button only shows while a crossfade or a silence is set, so the way to turn it off stands out)
        menu.Items.Add(off);
        menu.Items.Add(MenuAction("Settings…", true, () => OpenSettings("playback")));
        menu.Open(TransButton);
    }

    private void Gap_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || _settingBetween || GapCombo.SelectedItem is not ComboItem<int> c) return;
        SetBetween(c.Value, null);
    }

    /// <summary>Silence between songs (0 = none) and, when given, the crossfade length.</summary>
    private void SetBetween(double gap, double? crossfade)
    {
        _settingBetween = true;
        try
        {
            _settings.GapSeconds = gap;
            SelectValue(GapCombo, (int)gap);
            if (crossfade is { } xf)
            {
                _engine.CrossfadeSeconds = xf;
                _settings.CrossfadeSeconds = xf;
                CrossfadeBar.Value = xf / 12;
                CrossfadeText.Text = $"{xf:0.#} s";
            }
        }
        finally { _settingBetween = false; }
        _settings.Save();
        UpdateTransButton();
        _playlist.RefreshNext();
        UpdateComingUp(DateTime.Now);
        SetStatus(gap > 0 ? $"Between songs: {gap:0.#} seconds of silence."
                 : _engine.CrossfadeSeconds > 0 ? $"Between songs: crossfade ({_engine.CrossfadeSeconds:0.#} s)."
                 : "Between songs: play straight on.");
    }

    private void UpdateGapNote()
    {
        if (_playlist.GapUntil is not { } until)
        {
            GapNote.IsVisible = false;
            return;
        }
        int left = Math.Max(1, (int)Math.Ceiling((until - DateTime.Now).TotalSeconds));
        string what = _playlist.GapNext is { } n ? $"“{n.Title}”" : "the next song";
        GapNote.Text = $"Silence between songs — {what} starts in {(left >= 60 ? FormatTime(TimeSpan.FromSeconds(left)) : left + " s")} — press Play to start it now";
        GapNote.IsVisible = true;
    }

    // =================================================================== volume, mute, announcement

    /// <summary>Puts the volume, mute and announcement together into the engine and the button.</summary>
    private void ApplyVolume()
    {
        double v = VolumeBar.Value;
        _engine.MasterVolume = _muted ? 0f : (float)(v * _annMul);
        VolumeText.Text = _muted ? "muted" : $"{(int)Math.Round(v * 100)}%";
        MuteIcon.Kind = _muted || v <= 0.001 ? "mute" : v < 0.5 ? "volLow" : "vol";
        // muted: both mute buttons turn red and flash (BkMute style), and "muted" is written in red
        object? tag = _muted ? "muted" : null;
        if (!Equals(MuteButton.Tag, tag))
        {
            MuteButton.Tag = SideMuteButton.Tag = tag;
            string tip = _muted ? "Muted — click (or press M) to bring the sound back" : "Mute (M)";
            ToolTip.SetTip(MuteButton, tip);
            ToolTip.SetTip(SideMuteButton, tip);
            foreach (var text in new[] { VolumeText, SideVolumeText })
            {
                if (_muted) text.SetResourceReference(TextBlock.ForegroundProperty, "MuteOnBrush");
                else text.ClearValue(TextBlock.ForegroundProperty);
            }
        }
        SyncSideVolume();
    }

    private void Mute_Click(object? sender, RoutedEventArgs e)
    {
        if (VolumeHeld()) return;
        _muted = !_muted;
        ApplyVolume();
        SetStatus(_muted ? "The on-air output is muted. Press the speaker button (or M) again to bring the sound back." : "The sound is back.");
    }

    /// <summary>Unmutes (the volume slider, a shortcut or the remote changed the volume).</summary>
    private void ClearMute()
    {
        _muted = false;
        ApplyVolume();
        if (_loadingSettings) return;
        _volumeSave.Stop();
        _volumeSave.Start();
    }

    private void UpdateAnnounceButton()
    {
        AnnounceToggle.IsVisible = _settings.AnnouncementEnabled;
        if (!_settings.AnnouncementEnabled && _annOn) SetAnnounce(false, quiet: true);
    }

    private void Announce_Click(object? sender, RoutedEventArgs e) => SetAnnounce(AnnounceToggle.IsChecked == true);

    /// <summary>Lowers the music while someone speaks (down quickly, back up gently), as BK Audio Player's Announcement button.</summary>
    private void SetAnnounce(bool on, bool quiet = false)
    {
        on = on && _settings.AnnouncementEnabled;
        AnnounceToggle.IsChecked = on;
        if (on == _annOn) return;
        _annOn = on;
        int level = Math.Clamp(_settings.AnnouncementLevel, 5, 80);
        _annFrom = _annMul;
        _annTo = on ? Math.Pow(level / 100.0, 2) : 1;
        _annMs = on ? 500 : 1500;
        _annStart = DateTime.Now;
        _annTimer.Start();
        if (quiet) return;
        string msg = on ? $"Announcement: the music is lowered to {level}% — press the button (or A) again to bring it back."
                        : "Announcement over: the music is back.";
        SetStatus(msg);
        _log.LogSystem(on ? "Announcement: the music was lowered" : "Announcement over: the music came back");
        RefreshLog();
    }

    private void AnnounceStep()
    {
        double k = Math.Min(1, (DateTime.Now - _annStart).TotalMilliseconds / _annMs);
        _annMul = _annFrom + (_annTo - _annFrom) * k;
        ApplyVolume();
        if (k >= 1) _annTimer.Stop();
    }

    private void AnnounceSetting_Click(object? sender, RoutedEventArgs e)
    {
        _settings.AnnouncementEnabled = AnnounceCheck.IsChecked == true;
        _settings.Save();
        UpdateAnnounceButton();
    }

    private void AnnounceLevel_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || AnnounceLevelCombo.SelectedItem is not ComboItem<int> c) return;
        _settings.AnnouncementLevel = c.Value;
        _settings.Save();
        if (_annOn)
        {
            _annFrom = _annMul;
            _annTo = Math.Pow(c.Value / 100.0, 2);
            _annMs = 500;
            _annStart = DateTime.Now;
            _annTimer.Start();
        }
    }

    // =================================================================== stop at a time

    private void StopAt_Click(object? sender, RoutedEventArgs e)
    {
        if (_stopAtWindow != null) { _stopAtWindow.Activate(); return; }
        _stopAtWindow = new StopAtWindow(this, _stopAt, m => SetStatus(m));
        _stopAtWindow.Closed += (_, _) => _stopAtWindow = null;
        _stopAtWindow.Show();
    }

    private void UpdateStopAtButton()
    {
        var now = DateTime.Now;
        if (_stopAt.Next(now) is not { } next)
        {
            StopAtText.Text = "Stop at…";
            StopAtButton.Tag = null;
            StopAtButton.Opacity = 1;
            ToolTip.SetTip(StopAtButton, "Stop the music at a time of day — click to set a time (several can be set)");
            return;
        }
        var left = next.At - now;
        bool soon = left < TimeSpan.FromMinutes(1);
        int more = _stopAt.Items.Count - 1;
        StopAtText.Text = next.Item.Time + (soon ? $" · {Math.Max(0, (int)Math.Ceiling(left.TotalSeconds))}s" : more > 0 ? $" +{more}" : "");
        StopAtButton.Tag = "on";
        _stopAtFlash = soon && !_stopAtFlash;
        StopAtButton.Opacity = _stopAtFlash ? 0.45 : 1;
        var others = _stopAt.Items.Where(x => x != next.Item).Select(x => $"{x.Time}{(x.Daily ? " every day" : " once")}").ToList();
        ToolTip.SetTip(StopAtButton, $"The music stops at {next.Item.Time} — in {StopAtWindow.In(left)} ({StopAtWindow.Words(_stopAt, next.Item, now)})"
                                     + (others.Count > 0 ? ". Also set: " + string.Join(", ", others) : "")
                                     + ". Click to add a time, change one or turn them off");
    }

    private void StopAtDue(StopAtTime item, double fadeSeconds)
    {
        if (_engine.HasTrack)
        {
            SwitchAutoOffForStop();
            _playlist.FadeOutAndStop(fadeSeconds);
            SetStatus($"Stop at {item.Time}: the music fades out and stops.");
            _log.LogSystem($"Stop at {item.Time}: the music was faded out and stopped");
            RefreshLog();
        }
        else if (_playlist.GapUntil != null)
        {
            _playlist.CancelGap();
            SetStatus($"Stop at {item.Time}: the next song does not start.");
        }
    }

    // =================================================================== speed, sleep, sound output

    private void Speed_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (SpeedCombo.SelectedItem is not ComboItem<double> c) return;
        _engine.Speed = c.Value;
        bool changed = Math.Abs(_settings.Speed - c.Value) > 0.001;
        _settings.Speed = c.Value;
        SetMini(SpeedIcon, SpeedCombo, null, Math.Abs(c.Value - 1) > 0.001);
        if (!changed || _loadingSettings) return;
        _settings.Save();
        _playlist.RecalculateTimes();
        SetStatus($"Speed: {c.Value:0.##}×{(Math.Abs(c.Value - 1) > 0.001 ? " (the pitch stays the same; jingles play at normal speed)" : "")}.");
    }

    private void UpdateSleepLeft()
    {
        bool after = _playlist.StopAfterCurrent;
        SleepLeft.Text = _sleepAt is { } at ? FormatTime(at - DateTime.Now) : after ? "after song" : "";
        SetMini(SleepIcon, PlayerSleepCombo, SleepLeft, _sleepAt != null || after);
    }

    /// <summary>A small choice of the bottom row lights up while it is not at its normal value (as BK's speed and sleep).</summary>
    private static void SetMini(IconControl icon, Control combo, TextBlock? text, bool on)
    {
        icon.SetResourceReference(IconControl.ForegroundProperty, on ? "AccentBrush" : "MutedBrush");
        if (on) combo.SetResourceReference(ForegroundProperty, "AccentBrush");
        else combo.ClearValue(ForegroundProperty);
        text?.SetResourceReference(TextBlock.ForegroundProperty, on ? "AccentBrush" : "MutedBrush");
    }

    /// <summary>
    /// The list of sound cards, with the one of <paramref name="keepId"/> chosen. First entry: whatever the system uses as its default.
    /// A chosen card that is not connected now stays chosen (the sound goes to the default card meanwhile).
    /// </summary>
    private void FillDevices(string keepId)
    {
        bool was = _loadingSettings;
        _loadingSettings = true;
        try
        {
            var list = new[] { new AudioDevice("", AudioBackend.Current.DefaultDeviceName) }.Concat(PlayerEngine.GetOutputDevices()).ToList();
            var keep = list.FirstOrDefault(d => d.Id == keepId);
            if (keep == null)
            {
                keep = new AudioDevice(keepId, "(not connected) chosen sound card");
                list.Add(keep);
            }
            _devices = list;
            DeviceCombo.ItemsSource = _devices;
            DeviceCombo.SelectedItem = keep;
        }
        finally { _loadingSettings = was; }
    }

    private void RefreshDevices_Click(object? sender, RoutedEventArgs e)
    {
        FillDevices((DeviceCombo.SelectedItem as AudioDevice)?.Id ?? _settings.OutputDeviceId ?? "");
        bool was = _loadingSettings;
        _loadingSettings = true;
        try { InitCueDevices(); }
        finally { _loadingSettings = was; }
        if (_outputOnDefault && DeviceCombo.SelectedItem is AudioDevice card && !NotConnected(card)) StartOutput();     // the chosen card is there now
        SetStatus($"Sound cards looked up again: {_devices.Count(d => d.Id != "" && !NotConnected(d))} found.");
    }

    // =================================================================== fit to the width

    private bool _fitQueued;
    private string _fitDone = "";

    /// <summary>The player box changed width, or a part of its rows appeared, went or grew: fit them again (once, after layout).</summary>
    /// <remarks>
    /// Background priority: below mouse and keys, so even if fitting ever kept going round, the window would still answer
    /// (it once went round for ever and froze the clock and the buttons).
    /// </remarks>
    private void QueueFitPlayerControls()
    {
        if (_fitQueued) return;
        _fitQueued = true;
        Dispatcher.UIThread.Post(() => { _fitQueued = false; FitPlayerControls(); }, DispatcherPriority.Background);
    }

    /// <summary>Only a change of width matters (the rows themselves change the height when they go to two lines).</summary>
    private void PlayerControls_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) QueueFitPlayerControls();
    }

    /// <summary>
    /// The width a part wants with all the room in the world. Everything inside it is measured afresh: WPF would otherwise
    /// give back the size from before a word was shown or hidden, and the rows would flip between one and two lines for ever.
    /// </summary>
    private static double NaturalWidth(Control e)
    {
        InvalidateMeasureDeep(e);
        e.Measure(Size.Infinity);
        return e.DesiredSize.Width;
    }

    private static void InvalidateMeasureDeep(Visual d)
    {
        if (d is Layoutable u) u.InvalidateMeasure();
        foreach (var c in d.GetVisualChildren()) InvalidateMeasureDeep(c);
    }

    /// <summary>
    /// As BK Audio Player does, the first layout that fits wins: the mode buttons with their words, then without them,
    /// then the side groups at their own width, then the transport buttons on a line of their own (nothing wraps or overlaps).
    /// Under it, the playing sound card and the pre-listen sound card each have their own line, with speed and sleep beside them.
    /// </summary>
    private void FitPlayerControls()
    {
        double w = ButtonRow.Bounds.Width;
        if (w <= 0) return;
        VolumeBar.Width = w >= 700 ? 96 : 64;
        VolumeText.IsVisible = w >= 640;

        // the widths each part wants: the mode buttons with and without their words, the transport, the volume
        var labels = new Control[] { LoopAllLabel, LoopOneLabel, ClearEndLabel, RemovePlayedLabel };
        var wasShown = labels.Select(l => l.IsVisible).ToArray();
        foreach (var l in labels) l.IsVisible = true;
        double modeWords = NaturalWidth(ModeGroup);
        foreach (var l in labels) l.IsVisible = false;
        double modeIcons = NaturalWidth(ModeGroup), trans = NaturalWidth(TransportGroup), vol = NaturalWidth(VolGroup);

        int step = 2 * Math.Max(modeWords, vol) + trans <= w ? 0
                 : 2 * Math.Max(modeIcons, vol) + trans <= w ? 1
                 : modeIcons + trans + vol + 8 <= w ? 2
                 : 3;
        for (int i = 0; i < labels.Length; i++) labels[i].IsVisible = step == 0;

        static bool Shown(Control e) => e.IsVisible;
        bool dev = Shown(OutDev), cue = Shown(OutCue), speed = Shown(SpeedMini), sleep = Shown(SleepMini);
        double minis = speed || sleep ? Math.Max(NaturalWidth(SpeedMini), NaturalWidth(SleepMini)) + 21 : 0;

        // nothing to do if the same widths give the same answer as last time (fitting must never feed itself)
        string done = $"{w:0}|{modeWords:0}|{modeIcons:0}|{trans:0}|{vol:0}|{minis:0}|{step}|{dev}{cue}{speed}{sleep}";
        if (done == _fitDone && labels.Select(l => l.IsVisible).SequenceEqual(wasShown)) return;
        _fitDone = done;
        bool equalSides = step < 2, twoLines = step == 3;
        var star = new GridLength(1, GridUnitType.Star);
        ButtonRow.ColumnDefinitions[0].Width = ButtonRow.ColumnDefinitions[2].Width = equalSides ? star : GridLength.Auto;
        ButtonRow.ColumnDefinitions[1].Width = equalSides ? GridLength.Auto : star;
        Grid.SetColumn(TransportGroup, twoLines ? 0 : 1);
        Grid.SetColumnSpan(TransportGroup, twoLines ? 3 : 1);
        Grid.SetRow(ModeGroup, twoLines ? 1 : 0);
        Grid.SetRow(VolGroup, twoLines ? 1 : 0);
        ModeGroup.Margin = VolGroup.Margin = twoLines ? new Thickness(0, 6, 0, 0) : new Thickness(0);

        // the sound cards (one line each), with speed and the sleep timer beside them after a divider
        OutRow.IsVisible = OutRowLine.IsVisible = dev || cue || speed || sleep;
        OutSep.IsVisible = (dev || cue) && (speed || sleep);
        OutCue.Margin = SleepMini.Margin = dev || speed ? new Thickness(0, 6, 0, 0) : new Thickness(0);
        OutLabel.IsVisible = CueLabel.IsVisible = w - minis >= 300;
    }

    // =================================================================== show / hide

    private static string OptionKey(string option)
    {
        var parts = option.Split('|', 2);
        return $"{Vis.Slug(parts[0])}.{Vis.Slug(parts.Length > 1 ? parts[1] : parts[0])}";
    }

    /// <summary>As in BK Audio Player: a hidden speed control means normal speed, a hidden sleep timer is off, and a hidden "Stop at" has no times.</summary>
    private void ApplyShowHideRules()
    {
        var v = _vis.Visibility;
        if (v.IsHidden(OptionKey("Player|Speed")) && Math.Abs(_engine.Speed - 1) > 0.001) SelectValue(SpeedCombo, 1.0);
        if (v.IsHidden(OptionKey("Player|Sleep timer")) && SleepCombo.SelectedIndex > 0) SleepCombo.SelectedIndex = 0;
        if (v.IsHidden(OptionKey("Player|Stop the music at a time button")) && _stopAt.Items.Count > 0) _stopAt.Clear();
    }

    /// <summary>Settings › Show / hide: every control and every list column, grouped, each with a tick box.</summary>
    private void BuildShowHidePanel()
    {
        var p = ShowHidePanel;
        p.Children.Clear();
        AddViewProfilesBox(p);
        foreach (var group in _vis.Options().GroupBy(o => o.Group))
        {
            p.Children.Add(Ui.Caption(group.Key, topMargin: 16));
            var wrap = new WrapPanel();
            foreach (var o in group)
            {
                var check = new CheckBox { Content = o.Label, IsChecked = !_vis.Visibility.IsHidden(o.Key), Width = 340, Margin = new Thickness(0, 3, 0, 3) };
                var key = o.Key;
                check.Click += (_, _) =>
                {
                    bool show = check.IsChecked == true;
                    if (!show && !_vis.CanHide(key))
                    {
                        check.IsChecked = true;
                        SetStatus("One column of each list always stays.");
                        return;
                    }
                    _vis.Visibility.SetHidden(key, !show);
                };
                wrap.Children.Add(check);
            }
            p.Children.Add(wrap);
        }
    }

    private void ShowAll_Click(object? sender, RoutedEventArgs e)
    {
        _vis.Visibility.ShowAll();
        SetStatus("Everything is shown again.");
    }

    private void SimpleView_Click(object? sender, RoutedEventArgs e) => _vis.ShowSimpleView();

    // =================================================================== keys

    /// <summary>BK Audio Player's single keys: S shuffle, M mute, F favourite, A announcement, Shift+K clear at end.</summary>
    private void PlayerKeys(object? sender, KeyEventArgs e)
    {
        if (e.Handled || FocusManager?.GetFocusedElement() is TextBox or ComboBox or ComboBoxItem) return;
        if (_autoTab.IsKeyboardFocusWithin) return;         // (a letter typed in a list of the Auto program must not mute the air)
        var mods = e.KeyModifiers;
        // BK Audio Player's pre-listen keys: P play / pause, Shift+P stop (back to the start), N the next song
        if ((mods == KeyModifiers.None || mods == KeyModifiers.Shift) && CueKey(e.Key, mods == KeyModifiers.Shift)) { e.Handled = true; return; }
        if (mods == KeyModifiers.Shift && e.Key == Key.K)
        {
            ClearEndCheck.IsChecked = ClearEndCheck.IsChecked != true;
            ClearEnd_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }
        if (mods != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.S:
                ShuffleToggle.IsChecked = ShuffleToggle.IsChecked != true;
                Shuffle_Click(this, new RoutedEventArgs());
                break;
            case Key.M:
                Mute_Click(this, new RoutedEventArgs());
                break;
            case Key.F:
                if (!FavButton.IsEnabled) return;
                Fav_Click(this, new RoutedEventArgs());
                break;
            case Key.A:
                if (!_settings.AnnouncementEnabled) return;
                SetAnnounce(!_annOn);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
