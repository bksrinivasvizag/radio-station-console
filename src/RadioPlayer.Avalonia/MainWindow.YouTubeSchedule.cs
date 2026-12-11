using Avalonia.Controls;
using Avalonia.Threading;
using RadioPlayer.Core.YouTube;

namespace RadioPlayer;

/// <summary>
/// YouTube beyond the tab: timed events that play a YouTube video or a live channel (with "until"), the video downloaded ahead of its
/// time while the player runs; and the phone remote's YouTube pane (BK Audio Player's /api/q/youtube).
/// </summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _ytAheadTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly HashSet<string> _ytAheadDone = new(StringComparer.Ordinal);

    private void InitYouTubeSchedule()
    {
        EventEditorWindow.LiveChannels = () => _settings.YouTubeChannels.Select(c => (c.Name, c.Url)).ToList();

        // at its time: a video's sound is downloaded (or found, when it was downloaded ahead); a live stream stays a link
        _runner.PrepareYouTube = async url =>
        {
            var v = await Yt().GetVideoAsync(url);
            if (v.IsLive || v.IsUpcoming)
            {
                YtRememberTitle(v.WebPageUrl, v.Title, v.Channel.Length > 0 ? v.Channel + " · LIVE" : "YouTube live");
                return v.WebPageUrl;
            }
            var track = await YtPrepareAsync(v, null, null, CancellationToken.None);
            return track.Path;
        };

        _ytAheadTimer.Tick += (_, _) => YtDownloadAhead();
        _ytAheadTimer.Start();
    }

    /// <summary>A timed event with a YouTube video in the next 30 minutes: its sound is downloaded now, so it starts on time.</summary>
    private void YtDownloadAhead()
    {
        var now = DateTime.Now;
        foreach (var ev in _scheduler.Events)
        {
            if (!ev.Enabled || !YouTubeUrl.TryParse(ev.Path, out var link) || link.VideoId == null) continue;
            bool today = ev.Date is { } d ? d.Date == now.Date : ev.Days.HasFlag((Core.Models.DayFlags)(1 << (((int)now.DayOfWeek + 6) % 7)));
            var until = ev.Time - now.TimeOfDay;
            if (!today || until <= TimeSpan.Zero || until > TimeSpan.FromMinutes(30)) continue;
            if (!_ytAheadDone.Add($"{link.VideoId}|{now:yyyy-MM-dd}")) continue;
            _ = YtAheadOneAsync(link.VideoUrl!, ev.Name);
        }
        if (_ytAheadDone.Count > 200) _ytAheadDone.Clear();
    }

    private async Task YtAheadOneAsync(string url, string name)
    {
        try
        {
            var v = await Yt().GetVideoAsync(url);
            if (!v.CanSave || YtCache().Cache.TryGet(v.Id) != null) return;
            SetStatus($"Scheduler: downloading “{v.Title}” for “{name}”…");
            await YtPrepareAsync(v, null, null, CancellationToken.None);
            SetStatus($"Scheduler: “{v.Title}” is ready for “{name}”");
        }
        catch (YouTubeException ex) when (ex.Kind != YouTubeErrorKind.Cancelled)
        {
            SetStatus($"Scheduler: the YouTube video for “{name}” could not be downloaded ahead ({ex.Message.TrimEnd('.')}) — it is tried again at its time", true);
        }
    }

    // =================================================================== the phone remote's YouTube pane

    /// <summary>(On the UI thread.) The links are read in the background; how it went comes to the phones as a message.</summary>
    private (bool Ok, string Message) YtRemoteAdd(string text, string mode, string where)
    {
        var links = YouTubeUrl.FindAll(text);
        if (links.Count == 0) return (false, "That doesn’t look like a YouTube link");
        if (!Yt().GetToolStatus().YtDlpInstalled) return (false, "The YouTube tool (yt-dlp) is not installed on the player yet");
        _ = YtRemoteAsync(links, mode == "download" ? "download" : "play", where == "next");
        return (true, links.Count == 1 ? "Reading the link…" : $"Reading {links.Count} links…");
    }

    private async Task YtRemoteAsync(IReadOnlyList<YouTubeUrlInfo> links, string kind, bool next)
    {
        var yt = Yt();
        var rows = new List<YouTubeVideo>();
        var problems = new List<string>();
        foreach (var link in links)
        {
            try
            {
                if (link.ChannelPath != null)
                {
                    var v = await yt.LiveNowAsync(link.LiveUrl!);
                    if (!v.IsLive) { problems.Add(v.IsUpcoming ? "This live stream has not started yet" : "The channel is not live now"); continue; }
                    string name = _settings.YouTubeChannels.FirstOrDefault(c => c.Url == link.LiveUrl)?.Name ?? (v.Channel.Length > 0 ? v.Channel : YouTubeUrl.ChannelLabel(link.LiveUrl));
                    rows.Add(v with { WebPageUrl = link.LiveUrl!, Title = $"{name} — live: {v.Title}" });
                }
                else if (link.VideoId != null) rows.Add(await yt.GetVideoAsync(link.VideoUrl!));
                else rows.AddRange((await yt.GetPlaylistAsync(link.PlaylistUrl!)).Entries.Where(e => !e.IsUnavailable));
            }
            catch (YouTubeException ex) { problems.Add(ex.Kind == YouTubeErrorKind.Other ? "Could not read that link" : ex.Message.TrimEnd('.')); }
        }
        string summary = rows.Count > 0 ? YtEnqueue(rows, kind, next, "Remote · YouTube") : "Nothing that can be played was found.";
        if (problems.Count > 0) summary = summary.TrimEnd('.') + " · " + string.Join(" · ", problems.Distinct().Take(2)) + ".";
        _remoteHost?.Say(summary);
        SetStatus("Remote · YouTube: " + summary, rows.Count == 0);
    }
}

public partial class MainWindow
{
    /// <summary>
    /// A YouTube song's own lines in the playlist's right-click menu (BK Audio Player's): Open on YouTube; and for a song played from the
    /// downloads folder, "Keep it in the save folder" (it would otherwise be removed after a while).
    /// (<paramref name="menu"/>: the playlist's ContextMenu — any menu that takes items.)
    /// </summary>
    private void YtPlaylistItems(ItemsControl menu, Core.Models.PlaylistItem t)
    {
        string? url = YouTubeUrl.IsStreamPath(t.Path) ? t.Path
            : YouTubeFileNames.TryGetVideoId(t.Path) is { } id && YouTubeUrl.IsValidId(id) ? YouTubeUrl.WatchUrl(id) : null;
        if (url == null) return;
        menu.Items.Add(PlItem("Open on YouTube", "reveal", () => YtOpenOnYouTube(url)));
        bool inDownloads = System.IO.File.Exists(t.Path) && YouTubeFileNames.IsInside(YtCacheDir, System.IO.Path.GetFullPath(t.Path));
        if (inDownloads) menu.Items.Add(PlItem("Keep it in the save folder", "save", () => YtKeepFile(t.Path)));
    }

    private void YtKeepFile(string file)
    {
        try
        {
            System.IO.Directory.CreateDirectory(YtSaveFolder);
            string target = System.IO.Path.Combine(YtSaveFolder, System.IO.Path.GetFileName(file));
            if (!System.IO.File.Exists(target)) System.IO.File.Copy(file, target);
            if (_settings.YouTubeAddToLibrary)
            {
                YtLibraryFolder();
                _ = YtRunJobsAsync();            // (the library is scanned when the downloads list is done — at once when it is empty)
            }
            SetStatus($"Kept “{System.IO.Path.GetFileName(target)}” in {YtSaveFolder}");
        }
        catch (Exception ex) { SetStatus("Could not keep the file: " + ex.Message, true); }
    }
}
