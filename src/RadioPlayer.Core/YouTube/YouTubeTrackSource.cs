using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.YouTube;

/// <summary>
/// Turns a YouTube video into a <see cref="TrackInfo"/> the playlist can queue.
///
/// The audio engine (TrackVoice / NAudio AudioFileReader) opens files, not URLs, and a YouTube address expires and needs headers,
/// so the supported route is: save the audio as an MP3 in the <see cref="YouTubeCache"/> folder, then enqueue that file.
/// <see cref="PrepareAsync(YouTubeVideo, IProgress{YouTubeProgress}?, CancellationToken)"/> does exactly that and returns a TrackInfo whose
/// <c>Path</c> is the cached file, ready for <c>PlaylistController.AddTracks(new[] { track })</c> (tags are already known, so no file read).
/// For "play next" use <c>InsertAfterCurrentAsync(new[] { track.Path })</c> (that reads the file, whose title falls back to the file name).
/// </summary>
public sealed class YouTubeTrackSource
{
    private readonly YouTubeService _service;
    private readonly Func<IEnumerable<string>>? _protectedPaths;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public YouTubeCache Cache { get; }

    /// <summary>Run <see cref="YouTubeCache.Cleanup"/> after every new download (default true).</summary>
    public bool CleanupAfterDownload { get; set; } = true;

    /// <param name="protectedPaths">Called at cleanup time; return the file paths that are queued or on air so they are never deleted
    /// (for example <c>() =&gt; controller.Items.Select(i =&gt; i.Path)</c>; call it on the thread that owns the list, or return a snapshot).</param>
    public YouTubeTrackSource(YouTubeService service, YouTubeCache cache, Func<IEnumerable<string>>? protectedPaths = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        Cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _protectedPaths = protectedPaths;
    }

    /// <summary>Metadata for the link, then <see cref="PrepareAsync(YouTubeVideo, IProgress{YouTubeProgress}?, CancellationToken)"/>.</summary>
    public async Task<TrackInfo> PrepareAsync(string url, IProgress<YouTubeProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var video = await _service.GetVideoAsync(url, cancellationToken).ConfigureAwait(false);
        return await PrepareAsync(video, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Makes sure the video's MP3 is in the cache (downloading it if needed) and returns the TrackInfo for it.
    /// Live streams, premieres and private/deleted entries throw <see cref="YouTubeErrorKind.Unavailable"/>.
    /// </summary>
    public async Task<TrackInfo> PrepareAsync(YouTubeVideo video, IProgress<YouTubeProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(video);
        if (!video.CanSave)
            throw new YouTubeException(YouTubeErrorKind.Unavailable,
                video.IsLive || video.IsUpcoming
                    ? "Live streams and upcoming premieres cannot be saved. Try again when it has finished."
                    : "This video is not available.");

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            throw new YouTubeException(YouTubeErrorKind.Cancelled, "Cancelled.", inner: ex);
        }

        try
        {
            var path = Cache.TryGet(video.Id);
            if (path != null)
            {
                progress?.Report(new YouTubeProgress(YouTubeProgressStage.Done, 100));
            }
            else
            {
                path = await _service.SaveAudioAsync(video.WebPageUrl, Cache.Folder, progress, cancellationToken).ConfigureAwait(false);
                if (CleanupAfterDownload) RunCleanup(path);
            }

            // the real length comes from the file; fall back to YouTube's figure when it cannot be read
            var read = await Task.Run(() => TrackInfo.Read(path), CancellationToken.None).ConfigureAwait(false);
            var track = ToTrackInfo(video, path);
            if (read.Duration > TimeSpan.Zero) track.Duration = read.Duration;
            return track;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Maps YouTube metadata onto the app's track record: title, channel as artist, "YouTube" as album, YouTube's duration.</summary>
    public static TrackInfo ToTrackInfo(YouTubeVideo video, string filePath) => new()
    {
        Path = filePath,
        Title = string.IsNullOrWhiteSpace(video.Title) ? video.Id : video.Title,
        Artist = video.Channel,
        Album = "YouTube",
        Duration = video.Duration
    };

    private void RunCleanup(string justDownloaded)
    {
        try
        {
            var keep = new List<string> { justDownloaded };
            if (_protectedPaths != null) keep.AddRange(_protectedPaths());
            Cache.Cleanup(keep);
        }
        catch
        {
            // housekeeping must never fail a download that succeeded
        }
    }
}
