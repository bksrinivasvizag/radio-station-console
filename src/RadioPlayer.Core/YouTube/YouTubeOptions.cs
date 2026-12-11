namespace RadioPlayer.Core.YouTube;

/// <summary>
/// Settings for <see cref="YouTubeService"/>. Immutable on purpose: when the user changes a setting, build a new options
/// object (<c>options with { CookiesBrowser = "firefox" }</c>) and a new service. There is deliberately no "extra arguments"
/// property: user-controlled text never reaches yt-dlp's command line except as a validated URL or a search term.
/// </summary>
public sealed record YouTubeOptions
{
    /// <summary>Folder searched first for yt-dlp / ffmpeg / a JS runtime, and where <see cref="YtDlpInstaller"/> installs yt-dlp.</summary>
    public string ToolsDirectory { get; init; } = "";

    /// <summary>Read login cookies from this browser (chrome, edge, firefox, brave, chromium, opera, vivaldi, safari, whale). Optional.</summary>
    public string? CookiesBrowser { get; init; }

    /// <summary>A Netscape-format cookies.txt (full path). Takes precedence over <see cref="CookiesBrowser"/>. Optional.</summary>
    public string? CookiesFile { get; init; }

    /// <summary>MP3 bitrate for saved audio: 128, 192, 256 or 320 (anything else becomes 192).</summary>
    public int AudioQualityKbps { get; init; } = 192;

    /// <summary>Longest a metadata / search / stream-URL command may run before it is killed.</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Longest a download + MP3 conversion may run before it is killed (as BK Audio Player: 3 hours — a long recording).</summary>
    public TimeSpan SaveTimeout { get; init; } = TimeSpan.FromHours(3);

    /// <summary>A download that prints nothing for this long is stuck and is stopped (as BK Audio Player: 5 minutes).</summary>
    public TimeSpan SaveStallTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Let yt-dlp fetch its YouTube JavaScript challenge solver from GitHub when it needs one (<c>--remote-components ejs:github</c>).
    /// Off by default: the official yt-dlp release binaries already bundle the solver, and this makes yt-dlp download code at run time.
    /// </summary>
    public bool AllowRemoteComponents { get; init; }

    internal static readonly string[] AllowedBrowsers =
        { "brave", "chrome", "chromium", "edge", "firefox", "opera", "safari", "vivaldi", "whale" };

    internal int NormalizedQuality => AudioQualityKbps is 128 or 192 or 256 or 320 ? AudioQualityKbps : 192;

    /// <summary>The quality that means "Original sound — M4A, no conversion" (BK Audio Player's "original").</summary>
    public const int OriginalQuality = 0;
}
