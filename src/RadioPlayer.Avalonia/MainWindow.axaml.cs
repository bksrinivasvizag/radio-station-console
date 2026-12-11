using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly PlayerEngine _engine;
    private readonly PlaylistController _playlist;
    private readonly LibraryService _library;
    private readonly SchedulerService _scheduler;
    private readonly ScheduleRunner _runner;
    private readonly CartWallService _cart;
    private readonly BroadcastLog _log;

    private readonly DispatcherTimer _uiTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Dictionary<CartPad, TrackVoice> _padVoices = new();
    private IReadOnlyList<AudioDevice> _devices = Array.Empty<AudioDevice>();
    private bool _loadingSettings = true;
    private int _tick;
    private Point _dragStart;
    private bool _dragCandidate;
    private bool _shuttingDown;

    private static string AutosavePath => System.IO.Path.Combine(AppSettings.DataDir, "autosave.m3u8");

    public MainWindow()
    {
        InitializeComponent();

        _settings = AppSettings.Load();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        var ui = SynchronizationContext.Current ?? new AvaloniaSynchronizationContext();

        _engine = new PlayerEngine
        {
            CrossfadeSeconds = _settings.CrossfadeSeconds,
            DuckForCarts = _settings.DuckPlaylistForCarts,
            DuckLevel = (float)_settings.DuckLevel,
            MasterVolume = (float)_settings.MasterVolume
        };
        _playlist = new PlaylistController(_engine, _settings, ui);
        _playlist.Folders = new FolderQueue(System.IO.Path.Combine(AppSettings.DataDir, "folder-rounds.json"));   // folders in the playlist (their rounds)
        _library = new LibraryService();
        _scheduler = new SchedulerService(ui);
        _runner = new ScheduleRunner(_playlist, _engine);
        _cart = new CartWallService();
        _log = new BroadcastLog(_settings);

        PlaylistGrid.ItemsSource = _playlist.Items;
        StylePlaylistRows();                       // (WPF's RowStyle: played, missing and on-air rows — MainWindow.Playlist.cs)
        ScheduleGrid.ItemsSource = _scheduler.Events;
        PadItems.ItemsSource = _cart.Pads;
        _playlist.Items.CollectionChanged += (_, _) => UpdatePlaylistSummary();

        WireEvents(ui);
        WireBars();
        WireGridPointers();
        LoadSettingsIntoUi();
        InitProgram(ui);
        InitLook();
        InitExtras();
        InitRemote(ui);
        InitYouTube();
        InitLayout();
        InitStrip();
        InitPlayerBar();
        InitLogs();
        InitLevels();
        InitRecorder();
        AddSearchClear(SearchBox, SearchBoxHost);
        AddSearchClear(YtBox, YtBoxHost);
        InitFolderEntries();

        Title = _settings.DisplayName;
        DarkTitleBar.Apply(this);
        Loaded += OnLoaded;
        Closing += OnClosing;
        // WPF's PreviewKeyDown on the window: a tunnelling handler (it sees the keys before the focused control does)
        AddHandler(KeyDownEvent, Window_PreviewKeyDown, RoutingStrategies.Tunnel);
    }

    // =================================================================== startup / shutdown

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        // First entry = whatever Windows currently uses as its default output.
        // MAC: the backend names it ("Mac default output" on a Mac, "Windows default output" on Windows)
        _devices = new[] { new AudioDevice("", AudioBackend.Current.DefaultDeviceName) }.Concat(PlayerEngine.GetOutputDevices()).ToList();
        DeviceCombo.ItemsSource = _devices;
        DeviceCombo.SelectedItem = _devices.FirstOrDefault(d => d.Id == (_settings.OutputDeviceId ?? "")) ?? _devices[0];
        InitCueDevices();
        _loadingSettings = false;
        ApplyGlobalShortcuts();
        RefreshRemote();
        StartOutput();
#if !WINDOWS_AUDIO
        // MAC: a card that was playing went away (unplugged, switched off): CoreAudio says so, and the same words as when a card cannot be opened are shown
        if (AudioBackend.Current is RadioPlayer.MacAudio.MacAudioBackend mac) mac.OutputDeviceLost += OnOutputDeviceLost;
#endif

        _uiTimer.Tick += UiTimer_Tick;
        _uiTimer.Start();
        _searchDebounce.Tick += (_, _) => { _searchDebounce.Stop(); RunSearch(); };
        _scheduler.Start();

        RunSearch();
        UpdatePlaylistSummary();
        RefreshPlanned();
        RefreshAutoToday();
        SetStatus("Ready.");

        if (File.Exists(AutosavePath))
        {
            try { await _playlist.AddAsync(new[] { AutosavePath }, source: "Playlist from the last session"); }
            catch (Exception ex) { SetStatus("Could not restore the last playlist: " + ex.Message, true); }
        }
        _log.LogSystem($"{_settings.DisplayName} started");
        StartUnattended();
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // With the exit lock on, nothing closes the player until the code has been typed (Alt+F4, the X button, the taskbar...).
        // MAC: Cmd+Q, the red close button and the Dock's Quit come here too
        if (_exitLock.IsEnabled && !_exitAuthorized)
        {
            e.Cancel = true;
            AskToExit();
            return;
        }

        if (_engine.HasTrack && !_exitAuthorized && !_rec.IsRecording)     // a typed code is the confirmation, no second question
        {
            if (!Ui.Confirm(this, $"Audio is playing. Close {AppSettings.AppName} and stop the broadcast?")) { e.Cancel = true; return; }
        }
        if (!RecAllowClose()) { e.Cancel = true; return; }      // a recording is running: "Keep recording" / "Stop the recording and close"

        _shuttingDown = true;       // from here on the Settings window closing (it closes with us) must not save or restart anything
        try
        {
            StationName_LostFocus(this, new RoutedEventArgs());
            ReadSettingsFromUi();
            _settings.Save();
            _scheduler.Save();
            Directory.CreateDirectory(AppSettings.DataDir);
            if (_playlist.Items.Count > 0) _playlist.Save(AutosavePath);
            else if (File.Exists(AutosavePath)) File.Delete(AutosavePath);
        }
        catch { /* never block shutdown on a save problem */ }

        _log.WriteNowPlaying(null);
        if (_playlist.CurrentItem is { } onAir && _engine.Current is { } voice) LogSongEnd(onAir, voice.Position, "The player was closed");
        _log.LogSystem($"{_settings.DisplayName} closed");
        _uiTimer.Stop();
        _autoTimer.Stop();
        _auto.Disable();
        _scheduler.Dispose();
        _cueTimer.Stop();
        _sleepTimer.Stop();
        ReleaseGlobalShortcuts();
        CloseYouTube();
        RecShutdown();
#if !WINDOWS_AUDIO
        if (AudioBackend.Current is RadioPlayer.MacAudio.MacAudioBackend mac) mac.OutputDeviceLost -= OnOutputDeviceLost;
#endif
        _remote?.Dispose();
        _remoteHost?.Dispose();
        _cue?.Dispose();
        _engine.Dispose();
    }

    private void StartOutput()
    {
        try
        {
            _engine.StartOutput(_settings.OutputDeviceId);
            var name = _devices.FirstOrDefault(d => d.Id == (_settings.OutputDeviceId ?? ""))?.Name ?? AudioBackend.Current.DefaultDeviceName;
            OutputText.Text = "Output: " + name;
            DeviceStatus.Text = "";
        }
        catch (Exception ex)
        {
            OutputText.Text = "No audio output";
            DeviceStatus.Text = "Could not open this sound card: " + ex.Message;
            SetStatus("Could not open the sound card: " + ex.Message, true);
        }
    }

    /// <summary>
    /// The Mac backend's word that a sound card in use went away (on a thread-pool thread; "" = the default output). Its output is
    /// silent from then on, as on Windows: the same words are shown as when a card cannot be opened. (The pre-listen card never
    /// falls back to the default output, so "" is always the on-air output.)
    /// </summary>
    private void OnOutputDeviceLost(string id) => Dispatcher.UIThread.Post(() =>
    {
        if (_shuttingDown) return;
        string why = AudioDeviceUnavailableException.DefaultMessage;
        if (id.Length > 0 && string.Equals(id, _settings.CueDeviceId, StringComparison.OrdinalIgnoreCase))
            SetStatus("The pre-listen sound card is not available: " + why, true);
        if (id.Length == 0 || string.Equals(id, _settings.OutputDeviceId ?? "", StringComparison.OrdinalIgnoreCase))
        {
            OutputText.Text = "No audio output";
            DeviceStatus.Text = "Could not open this sound card: " + why;
            SetStatus("Could not open the sound card: " + why, true);
        }
    });

    // =================================================================== wiring

    private void WireEvents(SynchronizationContext ui)
    {
        _playlist.NowPlayingChanged += item =>
        {
            ShowNowPlaying(item);
            _log.LogTrack(item.Info, "music", SourceText(item));
            _log.WriteNowPlaying(item.Info);
            try { _library.RecordPlayed(item.Path); } catch { /* statistics only */ }
            RefreshRedRows(item.Path);                // (the Library shows it red at once)
            QueueCollectionsRefresh();
            if (AutoScrollCheck.IsChecked == true) PlaylistGrid.ScrollIntoView(item, null);
            RefreshLog();
            RefreshPlanned();
        };
        _playlist.Idle += () =>
        {
            ShowIdle();
            _log.WriteNowPlaying(null);
        };
        _playlist.Error += msg => { SetStatus(msg, true); _log.LogSystem(msg); RefreshLog(); };

        _engine.CartStarted += v => ui.Post(_ =>
        {
            if (v.Tag is CartPad pad) pad.IsPlaying = true;
            CartText.Text = "♪ " + System.IO.Path.GetFileNameWithoutExtension(v.Path);
        }, null);
        _engine.CartEnded += v => ui.Post(_ =>
        {
            if (v.Tag is CartPad pad) { pad.IsPlaying = false; _padVoices.Remove(pad); }
            if (_engine.ActiveCarts == 0) CartText.Text = "";
        }, null);

        _scheduler.EventDue += ev =>
        {
            _log.LogSystem($"Schedule: {ev.Name}");
            _runner.Run(ev);
        };
        _runner.Message += msg => { SetStatus(msg); RefreshLog(); };
    }

    private void WireBars()
    {
        SeekBar.Committed += v =>
        {
            var cur = _engine.Current;
            if (cur != null && cur.PlayLength > TimeSpan.Zero) _engine.Seek(TimeSpan.FromSeconds(cur.PlayLength.TotalSeconds * v));
        };
        VolumeBar.ValueChanged += _ => ClearMute();     // sets the engine volume and the text; moving the slider also unmutes
        CrossfadeBar.ValueChanged += v =>
        {
            _engine.CrossfadeSeconds = Math.Round(v * 12 * 2) / 2;   // 0–12 s in 0.5 s steps
            CrossfadeText.Text = $"{_engine.CrossfadeSeconds:0.#} s";
            UpdateTransButton();
        };
        DuckBar.ValueChanged += v =>
        {
            _engine.DuckLevel = (float)Math.Max(0.02, v);
            DuckText.Text = $"{(int)Math.Round(v * 100)}%";
        };
    }

    /// <summary>
    /// WPF's PreviewMouseLeftButtonDown / PreviewMouseMove / PreviewMouseLeftButtonUp / PreviewKeyDown of the playlist and the Library
    /// list. Avalonia's lists take the press of a row (and Enter) for themselves, so these handlers are wired here as tunnelling ones,
    /// which see the press first. (Each handler ignores a bubbling call, should the XAML also name it.)
    /// </summary>
    private void WireGridPointers()
    {
        PlaylistGrid.AddHandler(PointerPressedEvent, Playlist_PreviewMouseDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        PlaylistGrid.AddHandler(PointerMovedEvent, Playlist_PreviewMouseMove, RoutingStrategies.Tunnel, handledEventsToo: true);
        PlaylistGrid.AddHandler(PointerReleasedEvent, Playlist_PreviewMouseUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        PlaylistGrid.AddHandler(KeyDownEvent, Playlist_KeyDown, RoutingStrategies.Tunnel);
        LibraryGrid.AddHandler(PointerPressedEvent, Library_MouseDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        LibraryGrid.AddHandler(PointerMovedEvent, Library_MouseMove, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void LoadSettingsIntoUi()
    {
        VolumeBar.Value = Math.Min(1, _settings.MasterVolume);
        VolumeText.Text = $"{(int)Math.Round(_settings.MasterVolume * 100)}%";
        CrossfadeBar.Value = _settings.CrossfadeSeconds / 12;
        CrossfadeText.Text = $"{_settings.CrossfadeSeconds:0.#} s";
        DuckBar.Value = _settings.DuckLevel;
        DuckText.Text = $"{(int)Math.Round(_settings.DuckLevel * 100)}%";
        DuckCheck.IsChecked = _settings.DuckPlaylistForCarts;
        RepeatCheck.IsChecked = _settings.RepeatPlaylist;
        QueueCheck.IsChecked = _settings.QueueMode;
        NowPlayingFileBox.Text = _settings.NowPlayingFile ?? "";
        NowPlayingFormatBox.Text = _settings.NowPlayingFormat;
        FolderList.ItemsSource = _settings.LibraryFolders.ToList();
        StationNameBox.Text = _settings.StationName;
        ExitBlockShutdownCheck.IsChecked = _settings.ExitLockBlocksShutdown;
        StartAutoCheck.IsChecked = _settings.StartAutoOnLaunch;
        StartPlayCheck.IsChecked = _settings.StartPlayingOnLaunch;
        StartWithWindowsCheck.IsChecked = StartupRegistration.IsEnabled();      // (MAC: on a Mac this is the LaunchAgent that opens the app at login)
    }

    private void ReadSettingsFromUi()
    {
        _settings.ExitLockBlocksShutdown = ExitBlockShutdownCheck.IsChecked == true;
        _settings.StartAutoOnLaunch = StartAutoCheck.IsChecked == true;
        _settings.StartPlayingOnLaunch = StartPlayCheck.IsChecked == true;
        _settings.MasterVolume = VolumeBar.Value;
        _settings.CrossfadeSeconds = _engine.CrossfadeSeconds;
        _settings.DuckLevel = DuckBar.Value;
        _settings.DuckPlaylistForCarts = DuckCheck.IsChecked == true;
        _settings.RepeatPlaylist = RepeatCheck.IsChecked == true;
        _settings.QueueMode = QueueCheck.IsChecked == true;
        _settings.NowPlayingFile = (NowPlayingFileBox.Text ?? "").Trim();
        _settings.NowPlayingFormat = string.IsNullOrWhiteSpace(NowPlayingFormatBox.Text) ? "{artist} - {title}" : NowPlayingFormatBox.Text;
        _settings.LibraryFolders = FolderList.Items.Cast<string>().ToList();
    }

    // =================================================================== UI refresh

    private void UiTimer_Tick(object? sender, EventArgs e)
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("HH:mm:ss");

        var (l, r) = _engine.Peaks;
        if (MetersBeside) { MeterVL.Push(l); MeterVR.Push(r); }
        else { MeterL.Push(l); MeterR.Push(r); }

        var cur = _engine.Current;
        if (cur != null)
        {
            var pos = cur.Position;
            var len = cur.PlayLength;                    // (a song set to play only part: that part)
            double part = len > TimeSpan.Zero ? pos.TotalSeconds / len.TotalSeconds : 0;
            if (!SeekBar.IsScrubbing && len > TimeSpan.Zero) SeekBar.Value = part;
            OnAirProgress.Value = part;
            OnAirElapsed.Text = FormatTime(pos);
            OnAirRemaining.Text = "-" + FormatTime(len - pos);
            if (!SeekBar.IsScrubbing) ShowPlayerTimes(pos, len);
            SetOnAirState(_engine.IsPaused ? "PAUSED" : "ON AIR", _engine.IsPaused ? "WarnBrush" : "DangerBrush");
            PlayIcon.Kind = _engine.IsPlaying ? "pause" : "play";
        }

        _tick++;
        if (_tick % 6 == 0) PlayerBarTick(now);                  // about twice a second: Stop at, the silence note, the sleep timer
        if (_tick % 3 == 0) UpdateComingUp(now);                 // a few times a second: the "in 2:31" countdown
        if (_tick % 12 == 0) RefreshStrip(now);                  // about every second
        if (_tick % 60 == 0)                                     // about every 5 s
        {
            _playlist.RecalculateTimes();
            RefreshNextHour();
            RefreshTimeline();
        }
        if (_tick % 750 == 0) RefreshAutoToday();               // about every minute
    }

    private static string FormatTime(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : t.ToString(@"m\:ss");
    }

    private void ShowNowPlaying(PlaylistItem item)
    {
        NoteOnAir(item);
        UpdatePlayerTrack(item);
        TitleText.Text = PlayerTitleText.Text = item.Title;
        PlayerArtistText.Text = string.IsNullOrWhiteSpace(item.Album) ? item.Artist : $"{item.Artist}  ·  {item.Album}";
        ShowOnAirCard(item);
        SetOnAirState("ON AIR", "DangerBrush");
        PlayIcon.Kind = "pause";
        Title = $"{item.Info.DisplayName} — {_settings.DisplayName}";
    }

    private void ShowIdle()
    {
        NoteOnAir(null);
        UpdatePlayerTrack(null);
        TitleText.Text = PlayerTitleText.Text = "Nothing playing";
        ArtistText.Text = PlayerArtistText.Text = _playlist.Items.Count == 0 ? "Add songs from the left to start" : "Press play to start the playlist";
        ShowOnAirCard(null);
        OnAirElapsed.Text = "0:00";
        OnAirRemaining.Text = "-0:00";
        ShowPlayerTimes(TimeSpan.Zero, TimeSpan.Zero);
        SeekBar.Value = OnAirProgress.Value = 0;
        UpdateComingUp(DateTime.Now);
        RefreshPlanned();
        SetOnAirState("STOPPED", "MutedBrush");
        PlayIcon.Kind = "play";
        Title = _settings.DisplayName;
    }

    /// <summary>The red dot and ON AIR (yellow PAUSED, grey STOPPED) at the top of the On-air card.</summary>
    private void SetOnAirState(string text, string brushKey)
    {
        if (OnAirText.Text == text) return;
        OnAirText.Text = text;
        OnAirText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        OnAirDot.SetResourceReference(Avalonia.Controls.Shapes.Shape.FillProperty, brushKey);
    }

    /// <summary>An error the program caught at the last moment (App.CatchErrors): shown, the player goes on.</summary>
    internal void ReportError(string message) => SetStatus(message, true);

    private void SetStatus(string message, bool error = false)
    {
        StatusText.Text = $"{DateTime.Now:HH:mm:ss}  {message}";
        StatusText.Foreground = Ui.Brush(error ? "DangerBrush" : "MutedBrush");
    }

    private void UpdatePlaylistSummary()
    {
        int n = _playlist.Items.Count;
        int folders = _playlist.Items.Count(i => i.IsFolder);
        PlaylistSummary.Text = n == 0 ? "empty"
            : $"{n - folders} track{(n - folders == 1 ? "" : "s")}{(folders > 0 ? $" + {folders} folder{(folders == 1 ? "" : "s")}" : "")} · {FormatTime(_playlist.TotalDuration)}";
        PlaylistHint.IsVisible = n == 0;
    }


    // =================================================================== transport

    private void PlayPause_Click(object? sender, RoutedEventArgs e)
    {
        if (_playlist.GapUntil != null) { _log.LogAction("Play pressed during the silence: the next song starts now"); _playlist.Play(); return; }
        if (_engine.IsPlaying) { _log.LogAction($"Pause{OnAirWords()}"); _playlist.Pause(); }
        else if (_engine.IsPaused) { _log.LogAction($"Resume{OnAirWords()}"); _engine.Resume(); }
        else { _log.LogAction("Play pressed"); _playlist.Play(PlaylistGrid.SelectedItem as PlaylistItem); }
        RefreshLog();
    }

    private void Stop_Click(object? sender, RoutedEventArgs e)
    {
        if (_engine.HasTrack) _log.LogAction($"Stop pressed{OnAirWords()}");
        SwitchAutoOffForStop();
        _playlist.Stop();
        RefreshLog();
    }

    private void Next_Click(object? sender, RoutedEventArgs e)
    {
        _log.LogAction(_engine.HasTrack ? $"Next pressed: skipped{OnAirWords()}" : "Next pressed");
        _playlist.Next();
        RefreshLog();
    }

    private void Prev_Click(object? sender, RoutedEventArgs e)
    {
        _log.LogAction("Previous pressed");
        _playlist.Previous();
        RefreshLog();
    }

    /// <summary>" “Title”" of the song on air, for the player log.</summary>
    private string OnAirWords() => _playlist.CurrentItem is { } c && _engine.HasTrack ? $" “{c.Title}”" : "";

    // =================================================================== playlist

    private async void AddFiles_Click(object? sender, RoutedEventArgs e)
    {
        var files = Ui.OpenFiles(this, null,
            ("Audio files", new[] { "mp3", "wav", "flac", "ogg", "m4a", "aac", "wma", "aif", "aiff", "opus" }),
            ("Playlists", new[] { "m3u", "m3u8" }),
            ("All files", new[] { "*" }));
        if (files != null) await AddPaths(files, source: "Add files");
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e)
    {
        var folders = Ui.PickFolders(this, null);
        if (folders != null) await AddPaths(folders, source: "Add folder");
    }

    /// <param name="source">Where the songs were picked from, in words (kept with each song for the logs and the On-air card).</param>
    private async Task AddPaths(IEnumerable<string> paths, int index = -1, string source = "")
    {
        SetStatus("Adding tracks…");
        try
        {
            int before = _playlist.Items.Count;
            await _playlist.AddAsync(paths, index, source);
            SetStatus($"Added {_playlist.Items.Count - before} tracks.");
        }
        catch (Exception ex) { SetStatus("Could not add tracks: " + ex.Message, true); }
    }

    private void Playlist_DoubleClick(object? sender, TappedEventArgs e)
    {
        if (FindAncestor<DataGridRow>(e.Source) != null && PlaylistGrid.SelectedItem is PlaylistItem item)
            _playlist.PlayItem(item);
    }

    private void Playlist_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Route != RoutingStrategies.Tunnel) return;          // (wired as a tunnelling handler: WireGridPointers)
        // MAC: a Mac keyboard's "delete" key is Backspace: it removes the selected songs too
        if (e.Key == Key.Delete || (Ui.IsMac && e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None)) { Remove_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Enter && PlaylistGrid.SelectedItem is PlaylistItem item) { _playlist.PlayItem(item); e.Handled = true; }
    }


    private void Remove_Click(object? sender, RoutedEventArgs e)
    {
        var selected = PlaylistGrid.SelectedItems.Cast<PlaylistItem>().Where(i => !i.IsCurrent).ToList();
        RemoveFromPlaylist(selected);
    }

    private void Clear_Click(object? sender, RoutedEventArgs e)
    {
        if (_playlist.Items.Count == 0) return;
        if (!Ui.Confirm(this, "Remove all tracks from the playlist?")) return;
        RememberRemoval();
        _playlist.Clear();
        AfterRemoval("The playlist was cleared");
    }

    private void MoveUp_Click(object? sender, RoutedEventArgs e) => MoveSelected(-1);
    private void MoveDown_Click(object? sender, RoutedEventArgs e) => MoveSelected(+1);

    private void MoveSelected(int delta)
    {
        if (PlaylistGrid.SelectedItem is not PlaylistItem item) return;
        int from = _playlist.Items.IndexOf(item);
        _playlist.Move(from, from + delta);
        PlaylistGrid.SelectedItem = item;
        PlaylistGrid.ScrollIntoView(item, null);
    }

    private async void OpenPlaylist_Click(object? sender, RoutedEventArgs e)
    {
        var file = Ui.OpenFile(this, null, ("Playlists", new[] { "m3u", "m3u8" }));
        if (file == null) return;
        _playlist.Stop();
        _playlist.Clear();
        await AddPaths(new[] { file }, source: $"Playlist file “{System.IO.Path.GetFileName(file)}”");
    }

    private void SavePlaylist_Click(object? sender, RoutedEventArgs e)
    {
        var file = Ui.SaveFile(this, null, "playlist.m3u8", ("M3U playlist", new[] { "m3u8" }));
        if (file == null) return;
        try { _playlist.Save(file); SetStatus("Playlist saved."); }
        catch (Exception ex) { SetStatus("Could not save: " + ex.Message, true); }
    }

    // =================================================================== library

    private void Search_TextChanged(object? sender, TextChangedEventArgs e)
    {
        int length = (SearchBox.Text ?? "").Length;
        SearchHint.IsVisible = length == 0;
        MarkSearch(SearchBox, SearchGlyph, length > 0);
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    /// <summary>The Fluent text box's own colours while it is focused or under the mouse (they would hide the red of a search).</summary>
    private static readonly (string Key, string Brush)[] SearchOnKeys =
    {
        ("TextControlBorderBrushFocused", "SearchOnBrush"), ("TextControlBorderBrushPointerOver", "SearchOnBrush"),
        ("TextControlBackgroundFocused", "SearchOnBgBrush"), ("TextControlBackgroundPointerOver", "SearchOnBgBrush"),
        ("TextControlForegroundFocused", "SearchOnBrush"), ("TextControlForegroundPointerOver", "SearchOnBrush"),
    };

    /// <summary>
    /// A search box with words in it turns red, with bold words and a red magnifier (as in BK Audio Player), so it is seen at once
    /// that the list below shows only what matches. <paramref name="icon"/>: the magnifier (an Icon) or a TextBlock.
    /// </summary>
    internal static void MarkSearch(TextBox box, Control? icon, bool on)
    {
        if (on)
        {
            box.SetResourceReference(BorderBrushProperty, "SearchOnBrush");
            box.SetResourceReference(BackgroundProperty, "SearchOnBgBrush");
            box.SetResourceReference(ForegroundProperty, "SearchOnBrush");
            box.FontWeight = FontWeight.SemiBold;
            // (also while typing in it: the focused / hover colours of the box are the search colours, as WPF's own did)
            SetSearchOnKeys(box);
            SearchMarked.AddOrUpdate(box, SearchMarked);
            if (!_searchThemeHooked)
            {
                _searchThemeHooked = true;
                ThemeManager.Changed += _ => { foreach (var (marked, _) in SearchMarked) SetSearchOnKeys(marked); };   // (the new theme's red)
            }
        }
        else
        {
            box.ClearValue(BorderBrushProperty);
            box.ClearValue(BackgroundProperty);
            box.ClearValue(ForegroundProperty);
            box.ClearValue(FontWeightProperty);
            foreach (var (key, _) in SearchOnKeys) box.Resources.Remove(key);
            SearchMarked.Remove(box);
        }
        // (an Icon's and a TextBlock's Foreground are both the text colour property)
        icon?.SetResourceReference(TextElement.ForegroundProperty, on ? "SearchOnBrush" : "MutedBrush");
    }

    /// <summary>The search boxes marked now (their focused / hover colours are set again when the theme changes).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, object> SearchMarked = new();
    private static bool _searchThemeHooked;

    private static void SetSearchOnKeys(TextBox box)
    {
        foreach (var (key, brush) in SearchOnKeys) box.Resources[key] = Ui.Brush(brush);
    }

    private void RunSearch()
    {
        try
        {
            var q = BuildQuery();
            IReadOnlyList<LibraryTrack> results;
            bool history = ScopeColl is "recent" or "most";
            if (history)
            {
                // the play history keeps its own order; the search words and filters still apply
                var terms = (q.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
                results = CollTracks(ScopeColl).Where(t =>
                    (q.Kind == null || t.Kind == q.Kind) && PassesListFilters(t, q, _catById) && (!q.OnlyBookmarked || t.Bookmarked) &&
                    terms.All(w => $"{t.Title} {t.Artist} {t.Album} {t.Genre}".Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList();
            }
            else results = _library.Search(q);
            ColorRows(results);
            NoteRedRows(results);
            LibraryGrid.ItemsSource = results;
            ShowLibraryHints(q, results.Count, history);
            int total = _library.Count();
            int unticked = _settings.LibraryUntickedFolders.Count;
            LibraryStatus.Text = total == 0
                ? "The library is empty. Press + Add folder, or Import…"
                : $"{results.Count} shown · {total} in library" + (unticked > 0 ? $" · {unticked} folder(s) unticked" : "");
            ReloadFolderTreeIfChanged(total);
            UpdateScopeChip();
        }
        catch (Exception ex) { LibraryStatus.Text = "Library error: " + ex.Message; }
        QueueCollectionsRefresh();                 // (Favourites, Recent and Most played follow the Library)
    }

    private IEnumerable<string> SelectedLibraryPaths()
        => LibraryGrid.SelectedItems.Cast<TrackInfo>().Select(t => t.Path);

    private async void LibraryAdd_Click(object? sender, RoutedEventArgs e) => await AddPaths(SelectedLibraryPaths().ToList(), source: LibrarySource());

    private async void LibraryPlayNext_Click(object? sender, RoutedEventArgs e)
    {
        var paths = SelectedLibraryPaths().ToList();
        if (paths.Count == 0) return;
        await _playlist.InsertAfterCurrentAsync(paths, LibrarySource());
        SetStatus($"Queued {paths.Count} track(s) to play next.");
    }

    private async void Library_DoubleClick(object? sender, TappedEventArgs e)
    {
        if (FindAncestor<DataGridRow>(e.Source) == null) return;
        await AddPaths(SelectedLibraryPaths().ToList(), source: LibrarySource());
    }

    private void Library_MouseDown(object? sender, PointerPressedEventArgs e)
    {
        if (e.Route != RoutingStrategies.Tunnel) return;          // (wired as a tunnelling handler: WireGridPointers)
        _dragCandidate = e.GetCurrentPoint(LibraryGrid).Properties.IsLeftButtonPressed && FindAncestor<DataGridRow>(e.Source) != null;
        _dragStart = e.GetPosition(this);
    }

    private async void Library_MouseMove(object? sender, PointerEventArgs e)
    {
        if (e.Route != RoutingStrategies.Tunnel) return;
        if (!_dragCandidate || !e.GetCurrentPoint(LibraryGrid).Properties.IsLeftButtonPressed) { _dragCandidate = false; return; }
        var d = e.GetPosition(this) - _dragStart;
        if (Math.Abs(d.X) < DragDistance && Math.Abs(d.Y) < DragDistance) return;
        _dragCandidate = false;
        var paths = SelectedLibraryPaths().ToArray();
        if (paths.Length == 0) return;
        await DragPaths(e, paths, LibrarySource());
    }

    // =================================================================== cart wall

    private void Pad_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CartPad pad) TriggerPad(pad);
    }

    private void TriggerPad(CartPad pad)
    {
        if (pad.IsEmpty) return;
        if (_padVoices.TryGetValue(pad, out var running))
        {
            _engine.StopCart(running);        // second press stops it
            return;
        }
        try
        {
            var voice = _engine.PlayCart(pad.Path, 1f, pad);
            _padVoices[pad] = voice;
            _log.LogTrack(TrackInfo.Read(pad.Path), "jingle", "Jingle pad");
        }
        catch (Exception ex) { SetStatus($"Cannot play {pad.Title}: {ex.Message}", true); }
    }

    private void Pad_Drop(object? sender, DragEventArgs e)
    {
        if ((sender as Control)?.DataContext is CartPad pad && DroppedPaths(e) is { Length: > 0 } files && TrackInfo.IsAudioFile(files[0]))
            _cart.Assign(pad, files[0]);
    }

    private void PadAssign_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not CartPad pad) return;
        var file = Ui.OpenFile(this, null,
            ("Audio files", new[] { "mp3", "wav", "flac", "ogg", "m4a", "aac", "wma" }),
            ("All files", new[] { "*" }));
        if (file != null) _cart.Assign(pad, file);
    }

    private void PadRename_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not CartPad pad || pad.IsEmpty) return;
        var name = PromptWindow.Ask(this, "Rename pad", "Pad label", pad.Title);
        if (name != null) { pad.Title = name.Trim(); _cart.Save(); }
    }

    private void PadClear_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CartPad pad) _cart.Clear(pad);
    }

    private void Window_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is TextBox) return;
        // Ctrl+V (Cmd+V on a Mac) with YouTube links copied: the YouTube tab reads them (as BK Audio Player's "Add from YouTube")
        if (e.Key == Key.V && e.KeyModifiers == Ui.CmdKey && YtPasteFromClipboard()) { e.Handled = true; return; }
        // MAC: F1–F12 reach the app when the Mac's keyboard setting "Use F1, F2, etc. keys as standard function keys" is on, or with Fn
        if (e.Key is >= Key.F1 and <= Key.F12)
        {
            int index = (e.Key - Key.F1) + (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 12 : 0);
            if (index < _cart.Pads.Count) { TriggerPad(_cart.Pads[index]); e.Handled = true; }
        }
    }

    // =================================================================== scheduler

    private void ScheduleAdd_Click(object? sender, RoutedEventArgs e)
    {
        var ev = new ScheduledEvent();
        var dlg = new EventEditorWindow(ev);
        if (Ui.ShowDialog(dlg, this) == true) { _scheduler.Events.Add(ev); _scheduler.Save(); }
    }

    private void ScheduleEdit_Click(object? sender, RoutedEventArgs e)
    {
        if (ScheduleGrid.SelectedItem is not ScheduledEvent ev) return;
        var dlg = new EventEditorWindow(ev);
        if (Ui.ShowDialog(dlg, this) == true) { ev.LastRun = null; _scheduler.Save(); }
    }

    private void Schedule_DoubleClick(object? sender, TappedEventArgs e)
    {
        if (FindAncestor<DataGridRow>(e.Source) != null) ScheduleEdit_Click(sender, e);
    }

    private void ScheduleDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (ScheduleGrid.SelectedItem is not ScheduledEvent ev) return;
        if (!Ui.Confirm(this, $"Delete \"{ev.Name}\"?")) return;
        _scheduler.Events.Remove(ev);
        _scheduler.Save();
    }

    private void ScheduleRun_Click(object? sender, RoutedEventArgs e)
    {
        if (ScheduleGrid.SelectedItem is ScheduledEvent ev) _runner.Run(ev);
    }

    private void ScheduleEnabled_Click(object? sender, RoutedEventArgs e) => _scheduler.Save();

    // =================================================================== settings

    private void Device_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || DeviceCombo.SelectedItem is not AudioDevice dev) return;
        _settings.OutputDeviceId = string.IsNullOrEmpty(dev.Id) ? null : dev.Id;
        StartOutput();
    }

    private void Options_Click(object? sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        ReadSettingsFromUi();
        _engine.DuckForCarts = _settings.DuckPlaylistForCarts;
        _settings.Save();
    }

    private void Options_LostFocus(object? sender, RoutedEventArgs e) => Options_Click(sender, e);

    private void NowPlayingBrowse_Click(object? sender, RoutedEventArgs e)
    {
        var file = Ui.SaveFile(this, null, "nowplaying.txt", ("Text file", new[] { "txt" }), ("All files", new[] { "*" }));
        if (file == null) return;
        NowPlayingFileBox.Text = file;
        Options_Click(sender, e);
    }

    private void NowPlayingOff_Click(object? sender, RoutedEventArgs e)
    {
        NowPlayingFileBox.Text = "";
        Options_Click(sender, e);
    }

    private void LibFolderAdd_Click(object? sender, RoutedEventArgs e)
    {
        var folder = Ui.PickFolder(this, null);
        if (folder == null) return;
        var folders = FolderList.Items.Cast<string>().ToList();
        if (!folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) folders.Add(folder);
        FolderList.ItemsSource = folders;
        Options_Click(sender, e);
        RefreshFolderChecks();
        SetStatus($"Folder added: {folder}. Press Rescan (the round arrow in the Library tab) to read its songs.");
    }

    private void LibFolderRemove_Click(object? sender, RoutedEventArgs e)
    {
        if (FolderList.SelectedItem is not string folder) return;
        FolderList.ItemsSource = FolderList.Items.Cast<string>().Where(f => f != folder).ToList();
        _settings.LibraryUntickedFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
        Options_Click(sender, e);
        RefreshFolderChecks();
        RunSearch();
    }

    private async void Scan_Click(object? sender, RoutedEventArgs e)
    {
        var folders = FolderList.Items.Cast<string>().ToList();
        if (folders.Count == 0) { SetStatus("Add a music folder first.", true); return; }
        ScanButton.IsEnabled = LibRescanButton.IsEnabled = false;
        var progress = new Progress<string>(f => LibraryStatus.Text = "Scanning… " + System.IO.Path.GetFileName(f));
        try
        {
            SetStatus("Scanning the music library…");
            int changed = await _library.ScanAsync(folders, progress);
            SetStatus($"Library scan finished: {changed} track(s) added, updated or removed.");
            RefreshFolderChecks();
            RunSearch();
        }
        catch (Exception ex) { SetStatus("Library scan failed: " + ex.Message, true); }
        finally { ScanButton.IsEnabled = LibRescanButton.IsEnabled = true; }
    }

    private void OpenLogs_Click(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppSettings.LogDir);
        Ui.OpenPath(AppSettings.LogDir);          // (the folder opens in Finder on a Mac, in Explorer on Windows)
    }

    // =================================================================== helpers

    /// <summary>How far the pointer moves with the button down before a drag starts (WPF's minimum drag distance).</summary>
    private const double DragDistance = 4;

    /// <summary>The nearest <typeparamref name="T"/> at or above <paramref name="d"/> (an event's Source): up the visual tree, else the logical one.</summary>
    private static T? FindAncestor<T>(object? d) where T : class
    {
        for (var e = d as StyledElement; e != null; e = (e as Visual)?.GetVisualParent() as StyledElement ?? e.Parent)
            if (e is T t) return t;
        return null;
    }
}
