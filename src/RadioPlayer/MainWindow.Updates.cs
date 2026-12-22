using System.IO;
using System.Windows;
using System.Windows.Threading;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// Settings › Updates: new versions from the player's GitHub page. The player looks by itself when it starts and every few hours,
/// downloads a new version by itself, and installs it when the player is closed (never while it plays); Install now closes the
/// player, installs, and opens it again.
/// </summary>
public partial class MainWindow
{
    private UpdateInfo? _update;            // the newest version found, when it is newer than this one
    private string? _updateFile;            // its file, fetched whole
    private string? _updateError;
    private string? _updateProgress;
    private bool _updateBusy;
    private string? _updateInstallNow;      // Install now: installed as the player closes, then the player opens again
    private bool _windowClosed;
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromMinutes(30) };

    private void InitUpdates()
    {
        Closed += (_, _) =>
        {
            _windowClosed = true;
            _updateTimer.Stop();
            StartUpdateOnClose();
        };
        _updateTimer.Tick += (_, _) =>
        {
            if (_settings.UpdateCheck && AppUpdater.CanInstallHere(out _) && (_settings.UpdateLastCheck is not { } last || DateTime.Now - last >= AppUpdater.CheckEvery))
                _ = CheckForUpdateAsync(byHand: false);
        };
        _updateTimer.Start();
        // the first look a little after the start (the player and the music first)
        var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        first.Tick += (_, _) =>
        {
            first.Stop();
            if (_settings.UpdateCheck && AppUpdater.CanInstallHere(out _)) _ = CheckForUpdateAsync(byHand: false);
        };
        first.Start();
        ShowUpdateState();
    }

    private async Task CheckForUpdateAsync(bool byHand)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        _updateError = null;
        _updateProgress = "Looking for a new version…";
        ShowUpdateState();
        try
        {
            var info = await AppUpdater.LatestAsync();
            _settings.UpdateLastCheck = DateTime.Now;
            _settings.Save();
            if (info == null || !AppUpdater.IsNewer(info))
            {
                _update = null;
                _updateFile = null;
                if (byHand) SetStatus($"This is the newest version ({AppUpdater.CurrentText}).");
                return;
            }
            bool news = _update?.Version != info.Version;
            _update = info;
            _updateFile = AppUpdater.ReadyFile(info);
            if (news) _log.LogSystem($"Version {info.VersionText} is out on GitHub (this is {AppUpdater.CurrentText})");
            if (_updateFile == null && _settings.UpdateInstallOnClose && AppUpdater.CanInstallHere(out _)) await DownloadUpdateAsync();
            else if (_updateFile != null && news) SetStatus(ReadyWords(info));
            else if (news || byHand) SetStatus($"Version {info.VersionText} is out — Settings › Updates.");
        }
        catch (Exception ex)
        {
            _updateError = ex.Message;
            if (byHand) SetStatus("Could not look for a new version: " + ex.Message, true);
        }
        finally
        {
            _updateBusy = false;
            _updateProgress = null;
            ShowUpdateState();
        }
    }

    private string ReadyWords(UpdateInfo info) => _settings.UpdateInstallOnClose
        ? $"Version {info.VersionText} is ready: it installs when you close the player (or Settings › Updates › Install now)."
        : $"Version {info.VersionText} is ready: Settings › Updates › Install now.";

    /// <summary>Fetches the new version's file (the progress on the Updates page). False when it failed (said in the status line).</summary>
    private async Task<bool> DownloadUpdateAsync()
    {
        if (_update is not { } info) return false;
        var progress = new Progress<double>(p =>
        {
            _updateProgress = $"Downloading version {info.VersionText}… {p:P0}";
            ShowUpdateState();
        });
        try
        {
            _updateFile = await AppUpdater.DownloadAsync(info, progress);
            _log.LogSystem($"Version {info.VersionText} downloaded ({Path.GetFileName(_updateFile)})");
            SetStatus(ReadyWords(info));
            return true;
        }
        catch (Exception ex)
        {
            _updateError = $"Could not download version {info.VersionText}: {ex.Message}";
            _log.LogSystem(_updateError);
            SetStatus(_updateError, true);
            return false;
        }
        finally { _updateProgress = null; }
    }

    /// <summary>The Updates page: this version, what was found, and the buttons and ticks.</summary>
    private void ShowUpdateState()
    {
        UpdateVersionText.Text = $"This is version {AppUpdater.CurrentText}.";
        bool canInstall = AppUpdater.CanInstallHere(out var why);
        string text;
        if (_updateProgress != null) text = _updateProgress;
        else if (_update is { } u)
        {
            string when = u.Published is { } p ? $" ({p:d MMM yyyy})" : "";
            text = _updateFile != null ? $"Version {u.VersionText}{when} is ready to install. " + (_settings.UpdateInstallOnClose ? "It installs when you close the player." : "Press Install now.")
                 : $"Version {u.VersionText}{when} is out." + (canInstall ? " Install now downloads it and installs it." : "");
            if (!canInstall) text += " " + why;
        }
        else
        {
            text = _settings.UpdateLastCheck is { } last ? $"Last looked {last:d MMM yyyy, HH:mm}: this is the newest version." : "Not looked yet.";
            if (!canInstall) text += " " + why;
        }
        if (_updateError != null && _updateProgress == null) text += $"\nLast problem: {_updateError}";
        UpdateStatusText.Text = text;
        UpdateCheckButton.IsEnabled = !_updateBusy;
        UpdateInstallButton.Visibility = _update != null && canInstall ? Visibility.Visible : Visibility.Collapsed;
        UpdateInstallButton.IsEnabled = !_updateBusy;
        UpdateInstallButton.Content = _update is { } v ? $"Install version {v.VersionText} now" : "Install now";
        UpdateCheckTick.IsChecked = _settings.UpdateCheck;
        UpdateInstallTick.IsChecked = _settings.UpdateInstallOnClose;
    }

    private void UpdateCheckNow_Click(object sender, RoutedEventArgs e) => _ = CheckForUpdateAsync(byHand: true);

    private void UpdateTicks_Click(object sender, RoutedEventArgs e)
    {
        _settings.UpdateCheck = UpdateCheckTick.IsChecked == true;
        _settings.UpdateInstallOnClose = UpdateInstallTick.IsChecked == true;
        _settings.Save();
        ShowUpdateState();
        // a version that was found earlier: fetched now when downloading by itself was just turned on
        if (_settings.UpdateInstallOnClose && _update != null && _updateFile == null && !_updateBusy && AppUpdater.CanInstallHere(out _))
            _ = DownloadWhenAskedAsync();
    }

    private async Task DownloadWhenAskedAsync()
    {
        _updateBusy = true;
        try { await DownloadUpdateAsync(); }
        finally
        {
            _updateBusy = false;
            ShowUpdateState();
        }
    }

    private async void UpdateInstallNow_Click(object sender, RoutedEventArgs e)
    {
        if (_update is not { } info || _updateBusy) return;
        if (!AppUpdater.CanInstallHere(out var why))
        {
            SetStatus(why, true);
            return;
        }
        if (_updateFile == null)
        {
            _updateBusy = true;
            ShowUpdateState();
            bool ok;
            try { ok = await DownloadUpdateAsync(); }
            finally
            {
                _updateBusy = false;
                ShowUpdateState();
            }
            if (!ok) return;
        }
        if (!Ui.Confirm(DialogOwner, $"Install version {info.VersionText} now?\n\nThe player closes, the new version is put in its place, and the player opens again by itself."
                                     + (_engine.HasTrack ? " The sound stops for a moment." : ""))) return;
        _updateInstallNow = _updateFile;
        _log.LogAction($"Install now: version {info.VersionText}");
        Close();
        if (!_windowClosed && !_exitPromptOpen) InstallNowDropped();      // (the exit lock asks for its code first: AskToExit)
    }

    /// <summary>The player was not closed after Install now: nothing is installed.</summary>
    private void InstallNowDropped()
    {
        if (_updateInstallNow == null) return;
        _updateInstallNow = null;
        SetStatus($"Version {_update?.VersionText} was not installed: the player stayed open.");
    }

    private void UpdateNotes_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_update?.PageUrl is { Length: > 0 } page ? page : AppUpdater.ReleasesPage) { UseShellExecute = true }); }
        catch (Exception ex) { SetStatus("Could not open the releases page: " + ex.Message, true); }
    }

    /// <summary>As the player closes: Install now's version (then the player opens again), or a downloaded one when it installs on closing.</summary>
    private void StartUpdateOnClose()
    {
        bool now = _updateInstallNow != null;
        string? file = _updateInstallNow
                       ?? (_settings.UpdateInstallOnClose && _update != null && AppUpdater.IsNewer(_update) ? _updateFile : null);
        if (file == null || !File.Exists(file) || !AppUpdater.CanInstallHere(out _)) return;
        try
        {
            AppUpdater.StartInstall(file, restart: now);
            _log.LogSystem($"Installing {Path.GetFileName(file)}" + (now ? " — the player opens again afterwards" : ""));
        }
        catch (Exception ex) { _log.LogSystem("Could not start installing the new version: " + ex.Message); }
    }
}
