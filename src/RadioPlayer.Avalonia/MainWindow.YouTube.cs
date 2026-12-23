using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.YouTube;

namespace RadioPlayer;

/// <summary>
/// The YouTube tab (with BK Audio Player's YouTube options): search, or paste links — one or many: videos, Shorts, playlists, a channel's
/// live page (also Ctrl+V anywhere in the player, or a link dragged onto it). A video added is "Played" (downloaded into the downloads
/// folder, removed after a while) or "Downloaded" (kept in the save folder); "Save only" keeps it without adding it. The downloads run one
/// at a time in the background, each song going into the playlist when it is ready. A live stream is played from the internet (ffmpeg),
/// never saved; a channel's live page follows the channel's new broadcasts. Nothing is downloaded (not even yt-dlp) until Install is pressed.
/// </summary>
public partial class MainWindow
{
    private static string YtToolsDir => Path.Combine(AppSettings.DataDir, "tools");
    private static string YtCacheDir => Path.Combine(AppSettings.DataDir, "YouTubeCache");
    private const string YtSource = "YouTube";

    /// <summary>ffmpeg's file name in the words the app shows: ffmpeg.exe on Windows, ffmpeg on a Mac.</summary>
    // MAC: the WPF text says "ffmpeg.exe"; a Mac's ffmpeg has no ".exe", so the name comes from Core's ToolPlatform.
    private static string YtFfmpegFile => ToolPlatform.Current.FfmpegName;

    private readonly ObservableCollection<YouTubeVideo> _ytResults = new();
    private readonly ObservableCollection<YtJob> _ytJobs = new();
    private YouTubeService? _yt;
    private YouTubeTrackSource? _ytSource;
    private volatile string[] _ytQueued = Array.Empty<string>();   // snapshot for the cache cleanup: files that must not be deleted
    private CancellationTokenSource? _ytCts;
    private CancellationTokenSource _ytJobsCts = new();
    private bool _ytBusy, _ytJobsRunning, _ytScanAfter;
    private bool _ytLoading = true;

    /// <summary>One song in the downloads list.</summary>
    private sealed class YtJob : INotifyPropertyChanged
    {
        public required YouTubeVideo Video { get; init; }
        public required string Kind { get; init; }          // play · download · save
        public required YtPlace Place { get; init; }
        public string Title => Video.Title.Length > 0 ? Video.Title : Video.Id;
        public bool Waiting { get; set; } = true;
        public bool Finished { get; private set; }
        private string _state = "Waiting…";
        private string _brush = "MutedBrush";
        public string State => _state;
        public IBrush StateBrush => Ui.Brush(_brush);

        public void Set(string state, string brush = "MutedBrush", bool finished = false)
        {
            _state = state;
            _brush = brush;
            Finished |= finished;
            Changed(nameof(State));
            Changed(nameof(StateBrush));
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>Where the songs of one "add" go: the end of the playlist, or after the song on air (in their order, as they get ready).</summary>
    private sealed class YtPlace
    {
        public bool Next;
        public PlaylistItem? Anchor;
        public string Source = YtSource;
    }

    private void InitYouTube()
    {
        var quality = new[]
        {
            new ComboItem<int>(128, "MP3 128 kbps (smaller files)"), new ComboItem<int>(192, "MP3 192 kbps (recommended)"),
            new ComboItem<int>(256, "MP3 256 kbps"), new ComboItem<int>(320, "MP3 320 kbps"),
            new ComboItem<int>(YouTubeOptions.OriginalQuality, "Original sound — M4A, no conversion (fastest, best)"),
        };
        YtQualityCombo.ItemsSource = quality;
        YtQualityCombo.SelectedItem = quality.FirstOrDefault(q => q.Value == _settings.YouTubeQuality) ?? quality[1];

        var modes = new[]
        {
            new ComboItem<string>("play", "Played — kept in the downloads for a while, then removed"),
            new ComboItem<string>("download", "Downloaded — kept in the save folder, and played from there"),
        };
        YtModeCombo.ItemsSource = modes;
        YtModeCombo.SelectedItem = modes.FirstOrDefault(m => m.Value == _settings.YouTubeMode) ?? modes[0];
        var wheres = new[] { new ComboItem<string>("end", "The end of the playlist"), new ComboItem<string>("next", "After the song on air") };
        YtWhereCombo.ItemsSource = wheres;
        YtWhereCombo.SelectedItem = wheres.FirstOrDefault(w => w.Value == _settings.YouTubeWhere) ?? wheres[0];

        var browsers = new[]
        {
            new ComboItem<string>("", "Nobody (recommended)"), new ComboItem<string>("chrome", "Chrome"),
            new ComboItem<string>("edge", "Microsoft Edge"), new ComboItem<string>("firefox", "Firefox"),
            new ComboItem<string>("brave", "Brave"), new ComboItem<string>("opera", "Opera"),
            new ComboItem<string>("vivaldi", "Vivaldi"), new ComboItem<string>("chromium", "Chromium"),
        };
        YtCookiesCombo.ItemsSource = browsers;
        var chosen = (_settings.YouTubeCookiesBrowser ?? "").Trim().ToLowerInvariant();
        YtCookiesCombo.SelectedItem = browsers.FirstOrDefault(b => b.Value == chosen) ?? browsers[0];

        var sizes = new[]
        {
            new ComboItem<int>(512, "0.5 GB"), new ComboItem<int>(1024, "1 GB"), new ComboItem<int>(2048, "2 GB"),
            new ComboItem<int>(5120, "5 GB"), new ComboItem<int>(10240, "10 GB"),
        };
        YtCacheCombo.ItemsSource = sizes;
        YtCacheCombo.SelectedItem = sizes.FirstOrDefault(s => s.Value == _settings.YouTubeCacheMaxMb) ?? sizes[2];
        YtAddLibCheck.IsChecked = _settings.YouTubeAddToLibrary;

        YtGrid.ItemsSource = _ytResults;
        // WPF's row DataTrigger: a result that can't be saved (a live stream, an unavailable video) is grey and italic
        GridRowStyler.Attach(YtGrid, o => o is YouTubeVideo { CanSave: false } ? new[] { "disabled" } : Array.Empty<string>());
        YtJobsList.ItemsSource = _ytJobs;
        _playlist.Items.CollectionChanged += (_, _) => RefreshYtQueued();
        RefreshYtQueued();

        // a YouTube live stream in the playlist is played from the internet (ffmpeg), and keeps its name
        AudioBackend.StreamOpener = url =>
        {
            if (!YouTubeUrl.IsStreamPath(url)) return null;
            var yt = Yt();
            var ffmpeg = yt.Locator.FindFfmpeg()
                ?? throw new InvalidOperationException($"A YouTube live stream needs ffmpeg. Install ffmpeg yourself and put {YtFfmpegFile} in the tools folder (Settings › YouTube).");
            return new LiveStreamReader(yt, url, ffmpeg.Path);
        };
        TrackInfo.StreamInfo = url =>
        {
            lock (_settings.YouTubeTitles)
                if (_settings.YouTubeTitles.TryGetValue(url, out var s))
                {
                    var parts = s.Split('\t');
                    return (parts[0], parts.Length > 1 && parts[1].Length > 0 ? parts[1] : "YouTube live");
                }
            var ch = _settings.YouTubeChannels.FirstOrDefault(c => c.Url == url);
            return ch != null ? (ch.Name + " — live", "YouTube live") : (YouTubeUrl.ChannelLabel(url) + " — live", "YouTube live");
        };
        LiveStreamReader.StatusChanged += (url, text, problem) => Dispatcher.UIThread.Post(() =>
            SetStatus($"YouTube live “{YtLiveName(url)}”: {text}", problem));

        _ytLoading = false;
        if (Ui.IsMac) YtMacWording();
        YtModeUi();
        YtFolderUi();
        YtChannelsUi();
        UpdateYtToolStatus();
        _vis.SetNeeded(YtJobsBox, false);                   // (no downloads yet: its box takes no room)
        InitYouTubeSchedule();
    }

    /// <summary>
    /// MAC: the YouTube tab's and Settings › YouTube's fixed words that name Windows things get the Mac's (the Windows words stay
    /// on Windows): "Ctrl+V" becomes ⌘V, "ffmpeg.exe" / "deno.exe" lose the ".exe", and "on this PC" becomes "on this Mac".
    /// (The texts are in the XAML, partly without names: they are found under the named parts.)
    /// </summary>
    private void YtMacWording()
    {
        static string Mac(string s) => Ui.KeyText(s).Replace("ffmpeg.exe", "ffmpeg").Replace("deno.exe", "deno").Replace("on this PC", "on this Mac");
        var roots = new List<Control> { YouTubePanel };
        if (YtToolStatus.Parent is Control settingsPage) roots.Add(settingsPage);           // the StackPanel of Settings › YouTube
        foreach (var root in roots)
            foreach (var el in root.GetSelfAndLogicalDescendants().OfType<Control>())
            {
                if (el is TextBlock { Text: { Length: > 0 } text } tb && Mac(text) is var mac && mac != text) tb.Text = mac;
                if (ToolTip.GetTip(el) is string tip && Mac(tip) is var macTip && macTip != tip) ToolTip.SetTip(el, macTip);
            }
    }

    private void RefreshYtQueued() => _ytQueued = _playlist.Items.Select(i => i.Path).ToArray();

    /// <summary>The service is built from the settings on first use and rebuilt after they change.</summary>
    private YouTubeService Yt()
    {
        if (_yt != null) return _yt;
        var yt = new YouTubeService(new YouTubeOptions
        {
            ToolsDirectory = YtToolsDir,
            CookiesBrowser = string.IsNullOrWhiteSpace(_settings.YouTubeCookiesBrowser) ? null : _settings.YouTubeCookiesBrowser.Trim().ToLowerInvariant(),
            AudioQualityKbps = _settings.YouTubeQuality is 128 or 192 or 256 or 320 ? _settings.YouTubeQuality : 192,
        });
        yt.Warning += w => Dispatcher.UIThread.Post(() => SetStatus("YouTube: " + w.Message));
        var cache = new YouTubeCache(YtCacheDir, Math.Max(256, _settings.YouTubeCacheMaxMb) * 1024L * 1024, TimeSpan.FromDays(30));
        _ytSource = new YouTubeTrackSource(yt, cache, () => _ytQueued);
        _yt = yt;
        return yt;
    }

    private YouTubeTrackSource YtCache()
    {
        Yt();
        return _ytSource!;
    }

    private void CloseYouTube()
    {
        try { _ytCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _ytJobsCts.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>The save folder of "Downloaded" and "Save only" (BK Audio Player's): Music\Radio Station Console YouTube unless chosen.</summary>
    private string YtSaveFolder => !string.IsNullOrWhiteSpace(_settings.YouTubeFolder) ? _settings.YouTubeFolder
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Radio Station Console YouTube");

    private string YtLiveName(string url)
    {
        lock (_settings.YouTubeTitles)
            if (_settings.YouTubeTitles.TryGetValue(url, out var s)) return s.Split('\t')[0];
        return _settings.YouTubeChannels.FirstOrDefault(c => c.Url == url)?.Name ?? YouTubeUrl.ChannelLabel(url);
    }

    /// <summary>The window a question of Settings › YouTube is asked over: the Settings window when it is open, else the player.</summary>
    private Window YtOwner => _settingsWindow is { IsVisible: true } w ? w : this;

    // =================================================================== status and busy state

    private void YtSetStatus(string text, bool error = false)
    {
        YtStatus.Text = text;
        YtStatus.IsVisible = text.Length > 0;
        YtStatus.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerBrush" : "MutedBrush");
    }

    private CancellationToken YtBegin(string message)
    {
        _ytBusy = true;
        _ytCts?.Dispose();
        _ytCts = new CancellationTokenSource();
        YtCancelButton.IsVisible = true;
        YtSetStatus(message);
        return _ytCts.Token;
    }

    private void YtEnd()
    {
        _ytBusy = false;
        YtCancelButton.IsVisible = _ytJobsRunning;
    }

    private bool YtRefuseIfBusy()
    {
        if (!_ytBusy) return false;
        YtSetStatus("Please wait for the search to finish, or press Cancel.");
        return true;
    }

    private void YtFail(YouTubeException ex)
    {
        string text = ex.Message;
        if (ex.Kind == YouTubeErrorKind.ToolMissing) text += " Press Install yt-dlp… on the right (or Settings › YouTube).";
        YtSetStatus(text, error: ex.Kind != YouTubeErrorKind.Cancelled);
        UpdateYtToolStatus();
    }

    private void YtUnexpected(Exception ex)
        => YtSetStatus(ex is OperationCanceledException ? "Cancelled." : "Something went wrong: " + ex.Message, error: ex is not OperationCanceledException);

    /// <summary>Cancel: the search or reading of links, and the downloads that have not finished.</summary>
    private void YtCancel_Click(object? sender, RoutedEventArgs e)
    {
        try { _ytCts?.Cancel(); } catch (ObjectDisposedException) { }
        if (_ytJobsRunning || _ytJobs.Any(j => j.Waiting))
        {
            foreach (var j in _ytJobs.Where(j => j.Waiting)) { j.Waiting = false; j.Set("Cancelled", "MutedBrush", true); }
            try { _ytJobsCts.Cancel(); } catch (ObjectDisposedException) { }
        }
        YtJobsUi();
    }

    // =================================================================== tools

    private void UpdateYtToolStatus()
    {
        YouTubeToolStatus s;
        try { s = Yt().GetToolStatus(); }
        catch (Exception ex) { YtToolStatus.Text = "Could not check the tools: " + ex.Message; return; }

        var lines = new List<string>
        {
            s.YtDlpInstalled ? $"yt-dlp: found ({s.YtDlp!.Path})." : "yt-dlp: not installed.",
            s.CanConvertAudio
                ? $"ffmpeg: found ({s.Ffmpeg!.Path}) — MP3 files and live streams work."
                : $"ffmpeg: not found. Without it the sound is kept as the original M4A (no MP3), and live streams can’t play. Install ffmpeg yourself and put {YtFfmpegFile} in the tools folder or on the PATH.",
            s.HasJsRuntime ? $"JavaScript runtime: {s.JsRuntime!.Name}." : "JavaScript runtime: none found (some videos need deno or node).",
            "Tools folder: " + YtToolsDir,
        };
        YtToolStatus.Text = string.Join("\n", lines);
        YtInstallButton.Content = s.YtDlpInstalled ? "Update yt-dlp…" : "Install yt-dlp…";

        // YouTube changes often: an old yt-dlp is pointed out (BK Audio Player updates it by itself every day; here it is always asked first)
        int? days = _settings.YouTubeToolUpdated is { } at ? (int)(DateTime.Now - at).TotalDays
                  : s.YtDlp is { } y && File.Exists(y.Path) ? (int)(DateTime.Now - File.GetLastWriteTime(y.Path)).TotalDays : null;
        bool old = s.YtDlpInstalled && days >= 14;
        YtToolAge.Text = old ? $"yt-dlp is {days} days old. YouTube changes often: if videos stop working, press Update yt-dlp… (it asks first)." : "";
        YtToolAge.IsVisible = old;

        string? note = !s.YtDlpInstalled
            ? "yt-dlp is not installed yet: press Install yt-dlp… (it asks first). It is also in Settings › YouTube."
            : !s.CanConvertAudio
                ? "ffmpeg was not found: songs are kept as the original M4A sound (no MP3), and live streams can’t play. See Settings › YouTube."
                : null;
        YtToolNote.Text = note ?? "";
        YtToolInstall.IsVisible = !s.YtDlpInstalled;
        YtToolBar.IsVisible = note != null;
    }

    /// <summary>The YouTube tab's note › Open Settings: straight to Settings › YouTube.</summary>
    private void YtToolSettings_Click(object? sender, RoutedEventArgs e) => OpenSettings("youtube");

    private void YtCheckTools_Click(object? sender, RoutedEventArgs e)
    {
        UpdateYtToolStatus();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _ = YtShowVersionAsync(cts);
    }

    private async Task YtShowVersionAsync(CancellationTokenSource cts)
    {
        try
        {
            if (!Yt().GetToolStatus().YtDlpInstalled) return;
            string version = await Yt().GetYtDlpVersionAsync(cts.Token);
            YtToolStatus.Text += $"\nyt-dlp version: {version}";
        }
        catch (YouTubeException) { }
        finally { cts.Dispose(); }
    }

    private void YtOpenTools_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(YtToolsDir);
            Ui.OpenPath(YtToolsDir);
        }
        catch (Exception ex) { SetStatus("Could not open the tools folder: " + ex.Message, true); }
    }

    /// <summary>
    /// Install / Update yt-dlp: only when pressed, and only after the question (nothing is ever downloaded by itself; ffmpeg never).
    /// Core's installer picks this system's release file (yt-dlp_macos on a Mac, made executable after its checksum matched).
    /// </summary>
    private async void YtInstall_Click(object? sender, RoutedEventArgs e)
    {
        if (YtRefuseIfBusy()) return;
        var installer = new YtDlpInstaller(YtToolsDir);
        if (!Ui.Confirm(YtOwner,
                $"Download {installer.AssetName} from the official yt-dlp release page?\n\n" +
                YtDlpInstaller.DefaultReleaseBaseUrl + "\n\n" +
                "It is checked against the checksum published with the release before it is installed, and saved in:\n" + YtToolsDir + "\n\n" +
                "ffmpeg is not downloaded; you install that yourself."))
            return;

        var ct = YtBegin("Downloading yt-dlp…");
        try
        {
            var progress = new Progress<InstallProgress>(p => YtSetStatus(p.Stage switch
            {
                InstallStage.FetchingChecksums => "Fetching the checksum list…",
                InstallStage.Downloading => p.Fraction is { } f ? $"Downloading yt-dlp… {(int)(f * 100)}%" : "Downloading yt-dlp…",
                InstallStage.Verifying => "Checking the checksum…",
                InstallStage.Installing => "Installing…",
                _ => "Done.",
            }));
            await installer.InstallAsync(progress, ct);
            _settings.YouTubeToolUpdated = DateTime.Now;
            _settings.Save();
            YtSetStatus("yt-dlp is installed. You can search or paste links now.");
            SetStatus("yt-dlp installed.");
        }
        catch (YouTubeException ex) { YtFail(ex); }
        finally
        {
            YtEnd();
            _yt = null;                // pick up the new file
            UpdateYtToolStatus();
        }
    }

    // =================================================================== Settings › YouTube

    private void YtSettings_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_ytLoading) return;
        if (YtQualityCombo.SelectedItem is ComboItem<int> q) _settings.YouTubeQuality = q.Value;
        if (YtCookiesCombo.SelectedItem is ComboItem<string> c) _settings.YouTubeCookiesBrowser = string.IsNullOrEmpty(c.Value) ? null : c.Value;
        if (YtCacheCombo.SelectedItem is ComboItem<int> m) _settings.YouTubeCacheMaxMb = m.Value;
        if (YtModeCombo.SelectedItem is ComboItem<string> mode) _settings.YouTubeMode = mode.Value;
        if (YtWhereCombo.SelectedItem is ComboItem<string> where) _settings.YouTubeWhere = where.Value;
        _settings.Save();
        _yt = null;                    // rebuilt with the new options on next use
        _ytSource = null;
        YtModeUi();
    }

    /// <summary>The tab's Played / Downloaded switch and the notes follow the settings.</summary>
    private void YtModeUi()
    {
        bool download = _settings.YouTubeMode == "download";
        YtModePlay.Tag = download ? "" : "active";
        YtModeDownload.Tag = download ? "active" : "";
        string quality = _settings.YouTubeQuality == YouTubeOptions.OriginalQuality ? "original sound (M4A)" : $"MP3 {_settings.YouTubeQuality} kbps";
        YtModeText.Text = download ? $"{quality} · in {Path.GetFileName(YtSaveFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}" : quality;
        YtModeNote.Text = "Played: the sound is downloaded into the downloads folder first, so it plays like any song (no gaps when the internet is slow), "
                          + "and is removed after a while (never while it is in the playlist). Downloaded: it is kept in the save folder. "
                          + "A live stream is always played from the internet: it can’t be saved. Without ffmpeg an MP3 is kept as the original M4A sound.";
        if (_ytLoading) return;
        _ytLoading = true;
        try
        {
            YtModeCombo.SelectedItem = YtModeCombo.Items.OfType<ComboItem<string>>().FirstOrDefault(m => m.Value == _settings.YouTubeMode);
        }
        finally { _ytLoading = false; }
    }

    private void YtMode_Click(object? sender, RoutedEventArgs e)
    {
        _settings.YouTubeMode = sender == YtModeDownload ? "download" : "play";
        _settings.Save();
        YtModeUi();
    }

    private void YtFolderUi()
    {
        YtFolderText.Text = YtSaveFolder;
        YtModeUi();
    }

    private void YtChooseFolder_Click(object? sender, RoutedEventArgs e)
    {
        var folder = Ui.PickFolder(YtOwner, "Folder for sound saved from YouTube", Directory.Exists(YtSaveFolder) ? YtSaveFolder : null);
        if (folder == null) return;
        _settings.YouTubeFolder = folder;
        _settings.Save();
        YtFolderUi();
    }

    private void YtOpenFolder_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(YtSaveFolder);
            Ui.OpenPath(YtSaveFolder);
        }
        catch (Exception ex) { SetStatus("Could not open the save folder: " + ex.Message, true); }
    }

    private void YtAddLib_Click(object? sender, RoutedEventArgs e)
    {
        _settings.YouTubeAddToLibrary = YtAddLibCheck.IsChecked == true;
        _settings.Save();
        SetStatus(_settings.YouTubeAddToLibrary ? "The save folder is added to the library" : "The save folder is not added to the library");
    }

    private void YtClearCache_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var cache = YtCache().Cache;
            long before = cache.TotalBytes();
            var result = new YouTubeCache(cache.Folder, maxBytes: 0, maxAge: null).Cleanup(_ytQueued);
            YtCacheText.Text = $"Removed {result.FilesDeleted} song(s), {result.BytesFreed / (1024 * 1024)} MB. " +
                               (result.Skipped > 0 ? $"{result.Skipped} kept because they are in the playlist. " : "") +
                               $"{result.BytesRemaining / (1024 * 1024)} MB left (was {before / (1024 * 1024)} MB).";
        }
        catch (Exception ex) { YtCacheText.Text = "Could not clear the downloads: " + ex.Message; }
    }

    // =================================================================== search, and reading pasted links

    private void YtBox_TextChanged(object? sender, TextChangedEventArgs e)
        => YtHint.IsVisible = string.IsNullOrEmpty(YtBox.Text);

    private async void YtBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await YtSearchAsync();
    }

    private async void YtSearch_Click(object? sender, RoutedEventArgs e) => await YtSearchAsync();

    /// <summary>
    /// Several links pasted into the box (one line or many): they are read at once (as BK Audio Player).
    /// (WPF's DataObject.Pasting; here the text box's PastingFromClipboard: Handled = the box keeps its text.)
    /// </summary>
    private void YtBox_Pasting(object? sender, RoutedEventArgs e)
    {
        string? text;
        try { text = Ui.GetClipboardText(); }
        catch { return; }
        if (string.IsNullOrEmpty(text)) return;
        var links = YouTubeUrl.FindAll(text);
        if (links.Count < 2 && !text.Contains('\n')) return;      // one link: it goes into the box (Enter reads it)
        if (links.Count == 0) return;
        e.Handled = true;
        _ = YtReadLinksAsync(links);
    }

    private async Task YtSearchAsync()
    {
        if (YtRefuseIfBusy()) return;
        string text = (YtBox.Text ?? "").Trim();
        if (text.Length == 0) return;
        var links = YouTubeUrl.FindAll(text);
        if (links.Count > 0) { await YtReadLinksAsync(links); return; }

        var ct = YtBegin("Searching…");
        try
        {
            var found = await Yt().SearchAsync(text, 15, ct);
            _ytResults.Clear();
            foreach (var v in found) _ytResults.Add(v);
            YtSetStatus(found.Count == 0 ? "Nothing found." : $"{found.Count} results. Select songs and add them (double-click adds one).");
        }
        catch (YouTubeException ex) { YtFail(ex); }
        catch (Exception ex) { YtUnexpected(ex); }
        finally { YtEnd(); }
    }

    /// <summary>
    /// Reads links (pasted, dropped, Ctrl+V): videos, whole playlists, and channels' live pages (what is live there now). They are listed
    /// and all selected; Add to playlist / Play next / Save only does the rest — as BK Audio Player's "Add from YouTube" window.
    /// </summary>
    private async Task YtReadLinksAsync(IReadOnlyList<YouTubeUrlInfo> links)
    {
        if (YtRefuseIfBusy() || links.Count == 0) return;
        YtShowTab();
        var ct = YtBegin(links.Count == 1 ? "Reading the link…" : $"Reading {links.Count} links…");
        var rows = new List<YouTubeVideo>();
        var problems = new List<string>();
        int lists = 0;
        try
        {
            var yt = Yt();
            for (int i = 0; i < links.Count; i++)
            {
                var link = links[i];
                if (links.Count > 1) YtSetStatus($"Reading the links… {i + 1} of {links.Count}");
                try
                {
                    if (link.ChannelPath != null)
                    {
                        var v = await yt.LiveNowAsync(link.LiveUrl!, ct);
                        if (v.IsUpcoming) { problems.Add($"{YouTubeUrl.ChannelLabel(link.LiveUrl)}: this live stream has not started yet"); continue; }
                        if (!v.IsLive) { problems.Add($"{YouTubeUrl.ChannelLabel(link.LiveUrl)}: the channel is not live now"); continue; }
                        // kept as the channel's live page: it follows the channel when a new broadcast starts
                        string name = _settings.YouTubeChannels.FirstOrDefault(c => c.Url == link.LiveUrl)?.Name ?? (v.Channel.Length > 0 ? v.Channel : YouTubeUrl.ChannelLabel(link.LiveUrl));
                        rows.Add(v with { WebPageUrl = link.LiveUrl!, Title = $"{name} — live: {v.Title}" });
                    }
                    else if (link.VideoId != null)
                    {
                        rows.Add(await yt.GetVideoAsync(link.VideoUrl!, ct));
                    }
                    else
                    {
                        var list = await yt.GetPlaylistAsync(link.PlaylistUrl!, ct);
                        rows.AddRange(list.Entries.Where(e => !e.IsUnavailable));
                        lists++;
                    }
                }
                catch (YouTubeException ex) when (ex.Kind is YouTubeErrorKind.Unavailable or YouTubeErrorKind.Other)
                {
                    problems.Add(ex.Message.TrimEnd('.'));
                }
            }
            var seen = new HashSet<string>();
            _ytResults.Clear();
            foreach (var v in rows.Where(v => seen.Add(v.WebPageUrl))) _ytResults.Add(v);
            YtGrid.SelectAll();
            int live = _ytResults.Count(v => v.IsLive);
            string note = _ytResults.Count == 0 ? "Nothing that can be played was found."
                : $"{links.Count} link{(links.Count == 1 ? "" : "s")} · {_ytResults.Count} video{(_ytResults.Count == 1 ? "" : "s")}"
                  + (lists > 0 ? $" (from {lists} playlist{(lists == 1 ? "" : "s")})" : "")
                  + (live > 0 ? $" · {live} live" : "")
                  + " — all selected: press Add to playlist, Play next or Save only.";
            if (problems.Count > 0) note += " Not added: " + string.Join("; ", problems.Take(3)) + (problems.Count > 3 ? $" (and {problems.Count - 3} more)" : "") + ".";
            YtSetStatus(note, error: _ytResults.Count == 0);
        }
        catch (YouTubeException ex) { YtFail(ex); }
        catch (Exception ex) { YtUnexpected(ex); }
        finally { YtEnd(); }
    }

    /// <summary>Brings the YouTube tab to the front (when it is in one of the boxes).</summary>
    private void YtShowTab()
    {
        if (BoxOfTab("youtube") is { } box) OpenTab(box, "youtube");
    }

    /// <summary>Ctrl+V (Cmd+V on a Mac) outside a text box with YouTube links copied: the YouTube tab opens and reads them. False: nothing to do.</summary>
    private bool YtPasteFromClipboard()
    {
        string text;
        try { text = Ui.GetClipboardText() ?? ""; }
        catch { return false; }
        var links = YouTubeUrl.FindAll(text);
        if (links.Count == 0) return false;
        if (BoxOfTab("youtube") == null) { SetStatus("YouTube links were copied, but the YouTube tab is hidden (Settings › Look › Layout)."); return true; }
        _ = YtReadLinksAsync(links);
        return true;
    }

    /// <summary>A link dragged from the browser onto the YouTube tab.</summary>
    private void YtPanel_DragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(DataFormat.File)) return;
        e.DragEffects = YtLinksOf(e.DataTransfer).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void YtPanel_Drop(object? sender, DragEventArgs e)
    {
        var links = YtLinksOf(e.DataTransfer);
        if (links.Count == 0) return;
        e.Handled = true;
        _ = YtReadLinksAsync(links);
    }

    /// <summary>
    /// The links in what is dragged: its text, else a link format of the system (Windows' UniformResourceLocator(W), the Mac's
    /// public.url, text/uri-list…).
    /// </summary>
    private static IReadOnlyList<YouTubeUrlInfo> YtLinksOf(IDataTransfer data)
    {
        try
        {
            var links = YouTubeUrl.FindAll(data.TryGetText()?.TrimEnd('\0'));
            if (links.Count > 0) return links;
            foreach (var format in data.Formats)
            {
                string id = format.ToString() ?? "";
                if (id.IndexOf("url", StringComparison.OrdinalIgnoreCase) < 0 && id.IndexOf("uri", StringComparison.OrdinalIgnoreCase) < 0) continue;
                foreach (var item in data.Items)
                {
                    string? text = item.TryGetRaw(format) switch
                    {
                        string s => s,
                        byte[] b => (id.EndsWith('W') ? System.Text.Encoding.Unicode : System.Text.Encoding.UTF8).GetString(b),
                        MemoryStream ms => (id.EndsWith('W') ? System.Text.Encoding.Unicode : System.Text.Encoding.UTF8).GetString(ms.ToArray()),
                        _ => null,
                    };
                    links = YouTubeUrl.FindAll(text?.TrimEnd('\0'));
                    if (links.Count > 0) return links;
                }
            }
        }
        catch { }
        return Array.Empty<YouTubeUrlInfo>();
    }

    // =================================================================== adding: the downloads list

    private List<YouTubeVideo> YtSelectedVideos() => YtGrid.SelectedItems.OfType<YouTubeVideo>().ToList();

    private static string Shorten(string s, int max = 48) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private void YtAdd_Click(object? sender, RoutedEventArgs e) => YtAddSelected(next: _settings.YouTubeWhere == "next", saveOnly: false);
    private void YtPlayNext_Click(object? sender, RoutedEventArgs e) => YtAddSelected(next: true, saveOnly: false);
    private void YtSaveOnly_Click(object? sender, RoutedEventArgs e) => YtAddSelected(next: false, saveOnly: true);

    /// <summary>A double-click on a row adds it (not on the column headers).</summary>
    private void YtGrid_DoubleClick(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<DataGridRow>(includeSelf: true) == null) return;
        YtAddSelected(next: _settings.YouTubeWhere == "next", saveOnly: false);
    }

    private void YtAddSelected(bool next, bool saveOnly)
    {
        var videos = YtSelectedVideos();
        if (videos.Count == 0) { YtSetStatus("Select one or more songs first."); return; }
        string summary = YtEnqueue(videos, saveOnly ? "save" : _settings.YouTubeMode == "download" ? "download" : "play", next, YtSource);
        YtSetStatus(summary);
        SetStatus("YouTube: " + summary);
    }

    /// <summary>
    /// The videos go into the downloads list (one at a time in the background); a live stream goes into the playlist at once
    /// (it is played from the internet, never saved). Returns the words for the status line.
    /// </summary>
    private string YtEnqueue(IReadOnlyList<YouTubeVideo> videos, string kind, bool next, string source)
    {
        var place = new YtPlace { Next = next, Source = source };
        int queued = 0, live = 0, skipped = 0, liveNoSave = 0, already = 0;
        string? liveProblem = null;
        foreach (var v in videos)
        {
            if (v.IsUpcoming || v.IsUnavailable) { skipped++; continue; }
            if (v.IsLive)
            {
                if (kind == "save") { liveNoSave++; continue; }
                liveProblem ??= YtQueueLive(v, place);
                if (liveProblem == null) live++;
                continue;
            }
            if (_ytJobs.Any(j => !j.Finished && j.Video.Id == v.Id && j.Kind == kind)) { already++; continue; }
            _ytJobs.Add(new YtJob { Video = v, Kind = kind, Place = place });
            queued++;
        }
        YtJobsUi();
        if (queued > 0) _ = YtRunJobsAsync();

        var parts = new List<string>();
        if (queued > 0)
            parts.Add(kind == "save" ? $"saving {queued} in the save folder"
                : $"{queued} song{(queued == 1 ? "" : "s")} downloading — {(kind == "download" ? "kept in the save folder, " : "")}each goes {(next ? "after the song on air" : "to the end of the playlist")} when it is ready");
        if (live > 0) parts.Add($"{live} live stream{(live == 1 ? "" : "s")} added — played from the internet");
        if (liveProblem != null) parts.Add(liveProblem);
        if (liveNoSave > 0) parts.Add("a live stream can only be played, not saved");
        if (already > 0) parts.Add($"{already} already in the downloads list");
        if (skipped > 0) parts.Add($"{skipped} skipped (private, removed, or a live stream that has not started)");
        return parts.Count == 0 ? "Nothing was added." : char.ToUpper(parts[0][0]) + string.Join(" · ", parts)[1..] + ".";
    }

    /// <summary>A live stream into the playlist (its name kept). Null = added; else why not.</summary>
    private string? YtQueueLive(YouTubeVideo v, YtPlace place)
    {
        if (Yt().Locator.FindFfmpeg() == null)
            return "a live stream needs ffmpeg (install it yourself; see Settings › YouTube)";
        string url = v.WebPageUrl;
        YtRememberTitle(url, v.Title, v.Channel.Length > 0 ? v.Channel + " · LIVE" : "YouTube live");
        YtPlaceTrack(place, new TrackInfo { Path = url, Title = v.Title, Artist = v.Channel.Length > 0 ? v.Channel + " · LIVE" : "YouTube live", Album = "YouTube" });
        return null;
    }

    private void YtRememberTitle(string url, string title, string artist)
    {
        lock (_settings.YouTubeTitles)
        {
            _settings.YouTubeTitles[url] = title.Replace('\t', ' ') + "\t" + artist.Replace('\t', ' ');
            if (_settings.YouTubeTitles.Count > 500)            // (the oldest names go; the playlist's own stay)
                foreach (var k in _settings.YouTubeTitles.Keys.Where(k => !_ytQueued.Contains(k)).Take(_settings.YouTubeTitles.Count - 400).ToList())
                    _settings.YouTubeTitles.Remove(k);
        }
        try { _settings.Save(); } catch { }
    }

    private void YtPlaceTrack(YtPlace place, TrackInfo track)
    {
        if (place.Next)
        {
            var added = _playlist.InsertTracksAfter(place.Anchor, new[] { track }, place.Source);
            if (added.Count > 0) place.Anchor = added[^1];
        }
        else _playlist.AddTracks(new[] { track }, place.Source);
    }

    private void YtJobsUi()
    {
        int running = _ytJobs.Count(j => !j.Finished && !j.Waiting), waiting = _ytJobs.Count(j => j.Waiting);
        int saved = _ytJobs.Count(j => j.Finished && j.State.StartsWith("Saved", StringComparison.Ordinal));
        int failed = _ytJobs.Count(j => j.Finished && j.State.StartsWith("Not saved", StringComparison.Ordinal));
        _vis.SetNeeded(YtJobsBox, _ytJobs.Count > 0);        // (and only when Show / hide shows it)
        var parts = new List<string>();
        if (running + waiting > 0) parts.Add($"{running + waiting} in progress");
        if (saved > 0) parts.Add($"{saved} saved");
        if (failed > 0) parts.Add($"{failed} failed");
        YtJobsTitle.Text = "DOWNLOADS" + (parts.Count > 0 ? " · " + string.Join(", ", parts) : "");
        YtCancelButton.IsVisible = _ytBusy || running + waiting > 0;
    }

    private void YtClearJobs_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var j in _ytJobs.Where(j => j.Finished).ToList()) _ytJobs.Remove(j);
        YtJobsUi();
    }

    /// <summary>One download at a time, until the list is done. A missing tool stops the rest (with the reason on each).</summary>
    private async Task YtRunJobsAsync()
    {
        if (_ytJobsRunning) return;
        _ytJobsRunning = true;
        if (_ytJobsCts.IsCancellationRequested) { _ytJobsCts.Dispose(); _ytJobsCts = new CancellationTokenSource(); }
        var ct = _ytJobsCts.Token;
        try
        {
            while (_ytJobs.FirstOrDefault(j => j.Waiting) is { } job)
            {
                job.Waiting = false;
                job.Set("Starting…", "OnBrush");
                YtJobsUi();
                var progress = new Progress<YouTubeProgress>(p => job.Set(
                    p.Stage == YouTubeProgressStage.Converting ? "Making the file…" : p.Stage == YouTubeProgressStage.Done ? "Saved" : $"Saving… {(int)p.Percent}%",
                    "OnBrush"));
                try
                {
                    var track = await YtPrepareAsync(job.Video, job.Kind == "play" ? null : YtSaveFolder, progress, ct);
                    if (job.Kind != "save") YtPlaceTrack(job.Place, track);
                    job.Set($"Saved — {Path.GetFileName(track.Path)}{(job.Kind == "save" ? "" : " (in the playlist)")}", "AccentBrush", true);
                    if (job.Kind != "play" && _settings.YouTubeAddToLibrary) YtLibraryFolder();
                }
                catch (YouTubeException ex) when (ex.Kind == YouTubeErrorKind.Cancelled)
                {
                    job.Set("Cancelled", "MutedBrush", true);
                }
                catch (YouTubeException ex) when (ex.Kind == YouTubeErrorKind.ToolMissing)
                {
                    job.Set("Not saved: " + ex.Message, "DangerBrush", true);
                    foreach (var j in _ytJobs.Where(j => j.Waiting)) { j.Waiting = false; j.Set("Not saved: " + ex.Message, "DangerBrush", true); }
                    YtFail(ex);
                }
                catch (YouTubeException ex) { job.Set("Not saved: " + ex.Message, "DangerBrush", true); }
                catch (Exception ex) { job.Set("Not saved: " + ex.Message, "DangerBrush", true); }
                YtJobsUi();
            }
            if (_ytScanAfter)
            {
                _ytScanAfter = false;
                try
                {
                    await _library.ScanAsync(new[] { YtSaveFolder }, progress: null, ct: CancellationToken.None);
                    RunSearch();
                }
                catch { /* the library is scanned again next time */ }
            }
        }
        finally
        {
            _ytJobsRunning = false;
            YtJobsUi();
        }
    }

    /// <summary>The save folder goes into the library (once), and is scanned when the downloads are done.</summary>
    private void YtLibraryFolder()
    {
        _ytScanAfter = true;
        string folder = YtSaveFolder;
        if (_settings.LibraryFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) return;
        _settings.LibraryFolders.Add(folder);
        FolderList.ItemsSource = _settings.LibraryFolders.ToList();
        _settings.Save();
    }

    /// <summary>
    /// The video's sound as a song: from the downloads folder (<paramref name="folder"/> null; found there when it was played before) or
    /// the save folder (found there when it was saved before: not downloaded twice). MP3 or, without ffmpeg / when chosen, the original M4A.
    /// </summary>
    private async Task<TrackInfo> YtPrepareAsync(YouTubeVideo video, string? folder, IProgress<YouTubeProgress>? progress, CancellationToken ct)
    {
        if (!video.CanSave)
            throw new YouTubeException(YouTubeErrorKind.Unavailable,
                video.IsLive || video.IsUpcoming ? "A live stream can only be played, not saved." : "This video is not available.");
        var yt = Yt();
        string path;
        if (folder == null)
        {
            var cache = YtCache().Cache;
            path = cache.TryGet(video.Id) ?? await yt.SaveSoundAsync(video.WebPageUrl, cache.Folder, _settings.YouTubeQuality, true, progress, ct);
            try { cache.Cleanup(_ytQueued.Append(path)); } catch { /* housekeeping never fails a download */ }
        }
        else
        {
            path = YtAlreadySaved(folder, video.Id) ?? await yt.SaveSoundAsync(video.WebPageUrl, folder, _settings.YouTubeQuality, true, progress, ct);
        }
        var read = await Task.Run(() => TrackInfo.Read(path), CancellationToken.None);
        var track = YouTubeTrackSource.ToTrackInfo(video, path);
        if (read.Duration > TimeSpan.Zero) track.Duration = read.Duration;
        return track;
    }

    /// <summary>"Title [id].mp3" / ".m4a" already in the folder (BK Audio Player's "already saved").</summary>
    private static string? YtAlreadySaved(string folder, string id)
    {
        if (!YouTubeUrl.IsValidId(id) || !Directory.Exists(folder)) return null;
        try
        {
            return Directory.EnumerateFiles(folder, "* [" + id + "].*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(f => (f.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase))
                                     && new FileInfo(f).Length > 0);
        }
        catch { return null; }
    }

    /// <summary>Save to library…: the selected songs into a folder you choose (asked each time), which goes into the library.</summary>
    private async void YtSaveToLibrary_Click(object? sender, RoutedEventArgs e)
    {
        if (YtRefuseIfBusy()) return;
        var videos = YtSelectedVideos().Where(v => v.CanSave).ToList();
        if (videos.Count == 0) { YtSetStatus("Select one or more songs first (a live stream can't be saved)."); return; }

        var folder = Ui.PickFolder(this, "Choose the folder to save the songs in",
                                   !string.IsNullOrEmpty(_settings.LibraryFolders.FirstOrDefault()) ? _settings.LibraryFolders[0] : null);
        if (folder == null) return;

        var ct = YtBegin("Getting the songs…");
        int done = 0, failed = 0;
        string? lastError = null;
        try
        {
            for (int i = 0; i < videos.Count; i++)
            {
                var v = videos[i];
                string prefix = videos.Count > 1 ? $"({i + 1}/{videos.Count}) " : "";
                var progress = new Progress<YouTubeProgress>(p => YtSetStatus(
                    $"{prefix}{(p.Stage == YouTubeProgressStage.Converting ? "Making the file" : "Downloading")} {(int)p.Percent}%: {Shorten(v.Title)}"));
                try
                {
                    await YtPrepareAsync(v, folder, progress, ct);
                    done++;
                }
                catch (YouTubeException ex) when (ex.Kind is YouTubeErrorKind.Unavailable or YouTubeErrorKind.Other or YouTubeErrorKind.Network)
                {
                    failed++;
                    lastError = $"{Shorten(v.Title)}: {ex.Message}";
                }
            }
            if (done > 0)
            {
                YtSetStatus("Adding the songs to the library…");
                await _library.ScanAsync(new[] { folder }, progress: null, ct: ct);
                if (!_settings.LibraryFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                {
                    _settings.LibraryFolders.Add(folder);
                    FolderList.ItemsSource = _settings.LibraryFolders.ToList();
                    _settings.Save();
                }
                RunSearch();
            }
            string summary = $"Saved {done} song(s)." + (failed > 0 ? $" {failed} failed. Last problem: {lastError}" : "") + (done > 0 ? " They are in the library." : "");
            YtSetStatus(summary, error: done == 0 && failed > 0);
            if (done > 0) SetStatus(summary);
        }
        catch (YouTubeException ex) { YtFail(ex); }
        catch (Exception ex) { YtUnexpected(ex); }
        finally { YtEnd(); }
    }

    // =================================================================== right-click a result

    /// <summary>The rows' menu, made as it opens (WPF's ContextMenuOpening; here ContextRequested). Nothing selected: no menu.</summary>
    private void YtGrid_ContextMenuOpening(object? sender, ContextRequestedEventArgs e)
    {
        // the columns' own menu (ticks): a right-click on a column header
        if ((e.Source as Visual)?.FindAncestorOfType<DataGridColumnHeader>(includeSelf: true) != null) return;
        if (!YtFillMenu()) e.Handled = true;
    }

    /// <summary>Fills the rows' menu for the selected results. False: nothing is selected (no menu).</summary>
    private bool YtFillMenu()
    {
        if (YtGrid.ContextMenu is not { } menu) return false;
        menu.Items.Clear();
        var sel = YtSelectedVideos();
        if (sel.Count == 0) return false;
        menu.Items.Add(MenuAction("Add to playlist", true, () => YtAddSelected(false, false)));
        menu.Items.Add(MenuAction("Play next", true, () => YtAddSelected(true, false)));
        menu.Items.Add(MenuAction(sel.Count == 1 ? "Save only (in the save folder)" : $"Save only — {sel.Count} songs", sel.Any(v => v.CanSave), () => YtAddSelected(false, true)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction("Open on YouTube", sel.Count == 1, () => YtOpenOnYouTube(sel[0].WebPageUrl)));
        if (sel.Count == 1 && sel[0].IsLive && YouTubeUrl.TryParse(sel[0].WebPageUrl, out var i) && i.ChannelPath != null
            && _settings.YouTubeChannels.All(c => c.Url != sel[0].WebPageUrl))
            menu.Items.Add(MenuAction("Keep this channel in the live channels", true, () => YtChannelKeep(sel[0].WebPageUrl, sel[0].Channel)));
        return true;
    }

    /// <summary>Opens the video (or channel page) in the browser: only an address rebuilt from a checked link.</summary>
    private void YtOpenOnYouTube(string url)
    {
        if (!YouTubeUrl.TryParse(url, out var info)) return;
        string safe = info.LiveUrl ?? info.VideoUrl ?? info.PlaylistUrl!;
        try { Ui.OpenPath(safe); }
        catch (Exception ex) { SetStatus("Could not open the browser: " + ex.Message, true); }
    }
}
