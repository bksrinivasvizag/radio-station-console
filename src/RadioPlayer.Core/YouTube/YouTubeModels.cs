namespace RadioPlayer.Core.YouTube;

/// <summary>One video as listed by yt-dlp (search result, playlist entry, or a single video's metadata).</summary>
/// <param name="Id">The validated video id.</param>
/// <param name="DurationSeconds">Whole seconds; 0 when unknown (live streams, premieres).</param>
/// <param name="ThumbnailUrl">An https image URL (falls back to i.ytimg.com/vi/ID/hqdefault.jpg), or null.</param>
/// <param name="WebPageUrl">Canonical https://www.youtube.com/watch?v=ID.</param>
public sealed record YouTubeVideo(
    string Id,
    string Title,
    string Channel,
    int DurationSeconds,
    string? ThumbnailUrl,
    string WebPageUrl)
{
    public bool IsLive { get; init; }
    /// <summary>A live stream or premiere that has not started yet.</summary>
    public bool IsUpcoming { get; init; }
    /// <summary>A private or deleted playlist entry ("[Private video]" / "[Deleted video]").</summary>
    public bool IsUnavailable { get; init; }

    public TimeSpan Duration => TimeSpan.FromSeconds(DurationSeconds);

    /// <summary>Can be downloaded as an MP3 (a finished, available video; not a live stream).</summary>
    public bool CanSave => !IsLive && !IsUpcoming && !IsUnavailable;
}

public sealed record YouTubePlaylist(string Id, string Title, string Channel, string WebPageUrl, IReadOnlyList<YouTubeVideo> Entries)
{
    /// <summary>Entries that can actually be saved / queued (skips private, deleted, live and upcoming ones).</summary>
    public IEnumerable<YouTubeVideo> PlayableEntries => Entries.Where(e => e.CanSave);
}

/// <summary>A direct audio address for a video. These expire (see <see cref="ExpiresAt"/>) and may need <see cref="Headers"/>.</summary>
public sealed record YouTubeStream(
    string VideoId,
    string Url,
    double DurationSeconds,
    bool IsLive,
    IReadOnlyDictionary<string, string> Headers,
    DateTimeOffset ExpiresAt);

public enum YouTubeProgressStage { Starting, Downloading, Converting, Done }

/// <param name="Percent">0-100. While Downloading it stays at 99 or below; Done is 100.</param>
public sealed record YouTubeProgress(YouTubeProgressStage Stage, double Percent);

/// <summary>A non-fatal problem the tool reported while the call still succeeded (e.g. "no JavaScript runtime: some formats may be missing").</summary>
public sealed record YouTubeWarning(YouTubeErrorKind Kind, string Message);

/// <summary>What is installed, for a settings / status screen.</summary>
public sealed record YouTubeToolStatus(ToolLocation? YtDlp, ToolLocation? Ffmpeg, JsRuntimeInfo? JsRuntime)
{
    public bool YtDlpInstalled => YtDlp != null;
    /// <summary>MP3 saving and audio extraction need ffmpeg.</summary>
    public bool CanConvertAudio => Ffmpeg != null;
    /// <summary>Without a JS runtime YouTube may hide some formats; yt-dlp still works for many videos.</summary>
    public bool HasJsRuntime => JsRuntime != null;
}
