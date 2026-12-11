namespace RadioPlayer.Core.YouTube;

/// <summary>What went wrong, in terms the UI can act on.</summary>
public enum YouTubeErrorKind
{
    /// <summary>yt-dlp is not installed (or could not be started). The UI should offer <see cref="YtDlpInstaller"/>.</summary>
    ToolMissing,
    /// <summary>ffmpeg is needed (MP3 conversion / extracting audio from a video file) and was not found.</summary>
    NeedsFfmpeg,
    /// <summary>YouTube needs a JavaScript runtime (deno, node, bun or quickjs) that yt-dlp cannot find.</summary>
    NeedsJsRuntime,
    /// <summary>No connection, a time-out, or YouTube is refusing / rate-limiting the requests.</summary>
    Network,
    /// <summary>The video or playlist is private, removed, age-restricted, geo-blocked, not live yet, or has no audio.</summary>
    Unavailable,
    /// <summary>The caller cancelled. Every cancelled service call surfaces as this kind (never as a raw OperationCanceledException).</summary>
    Cancelled,
    Other
}

/// <summary>
/// The only exception type the YouTube service layer throws for expected failures.
/// <see cref="Exception.Message"/> is a short, human-readable sentence that is safe to show to the user;
/// <see cref="Detail"/> keeps the raw tool output line for logs.
/// </summary>
public class YouTubeException : Exception
{
    public YouTubeErrorKind Kind { get; }

    /// <summary>The raw line the tool printed (e.g. yt-dlp's "ERROR: ..." line), for logging. Not for display.</summary>
    public string? Detail { get; }

    public YouTubeException(YouTubeErrorKind kind, string message, string? detail = null, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
        Detail = detail;
    }
}

/// <summary>A downloaded file did not match the checksum published with the release; nothing was installed.</summary>
public sealed class ChecksumMismatchException : YouTubeException
{
    public string Expected { get; }
    public string Actual { get; }

    public ChecksumMismatchException(string expected, string actual)
        : base(YouTubeErrorKind.Other,
               "The download was damaged or tampered with (checksum mismatch), so it was not installed. Please try again.",
               $"expected {expected}, got {actual}")
    {
        Expected = expected;
        Actual = actual;
    }
}
