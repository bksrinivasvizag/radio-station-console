using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RadioPlayer.Core.YouTube;

/// <summary>
/// Turns yt-dlp's error / warning output into a <see cref="YouTubeException"/> with a friendly message and the right
/// <see cref="YouTubeErrorKind"/>. Ported from BK Audio Player's <c>explain()</c>, extended with ffmpeg and JavaScript-runtime detection.
/// </summary>
public static class YouTubeErrorClassifier
{
    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex ErrorPrefix = new(@"^ERROR:\s*(\[[^\]]+\]\s*)?([\w-]{6,}:\s*)?", Opts);
    private static readonly Regex Private = new(@"private video|this video is private|sign in if you.ve been granted access", Opts);
    private static readonly Regex AgeRestricted = new(@"confirm your age|age-restricted|age restricted|inappropriate for some users", Opts);
    private static readonly Regex BotCheck = new(@"confirm you.?re not a bot|not a bot", Opts);
    private static readonly Regex NotYetLive = new(@"not (yet )?started|will begin in|premieres? in|live event will begin|upcoming", Opts);
    private static readonly Regex Members = new(@"members-only|join this channel|available to this channel.s members", Opts);
    private static readonly Regex Geo = new(@"not available in your country|blocked it in your country|geo.?restrict|uploader has not made this video available", Opts);
    private static readonly Regex Gone = new(@"video unavailable|is not available|has been removed|removed by the uploader|account associated with this video has been terminated|no longer available|copyright|does not exist|http error 404|this video is unavailable|has been deleted", Opts);
    private static readonly Regex NoFormat = new(@"requested format is not available|no video formats found|only images are available|no audio formats", Opts);
    private static readonly Regex FfmpegMissing = new(@"(ffmpeg|ffprobe|avconv|avprobe)[^\r\n]{0,40}not (found|installed|available)|please install or provide the path using --ffmpeg-location|ffprobe and ffmpeg not found", Opts);
    private static readonly Regex Postprocess = new(@"postprocessing|ffmpeg|ffprobe|conversion failed|audioconvert", Opts);
    private static readonly Regex JsRuntime = new(@"javascript runtime|js runtime|js-runtimes|challenge solving failed|signature solving failed|\bEJS\b|challenge solver|jsc provider", Opts);
    private static readonly Regex NetworkError = new(@"unable to download|getaddrinfo|network is unreachable|name or service not known|temporary failure in name resolution|timed out|timeout|connection (reset|refused|aborted|error)|remote end closed|ssl|certificate|http error (403|429|5\d\d)|too many requests|urlopen error|failed to resolve|no route to host|connection", Opts);

    /// <summary>True for a yt-dlp warning line about the missing JavaScript runtime / challenge solver.</summary>
    public static bool IsJsRuntimeWarning(string line) => JsRuntime.IsMatch(line);

    /// <summary>True for a yt-dlp line saying ffmpeg / ffprobe could not be found.</summary>
    public static bool IsFfmpegMissing(string line) => FfmpegMissing.IsMatch(line);

    /// <summary>The first "ERROR:" line, else the last non-empty line; with the "ERROR: [youtube] id:" prefix removed.</summary>
    public static string ExtractMessage(IEnumerable<string> lines)
    {
        var list = lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (list.Count == 0) return "";
        var line = list.FirstOrDefault(l => l.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase)) ?? list[^1];
        return ErrorPrefix.Replace(line, "").Trim();
    }

    /// <summary>Build the exception for a failed yt-dlp / ffmpeg run from its stderr (and stdout, which sometimes carries the message).</summary>
    public static YouTubeException Classify(IEnumerable<string> stderrLines, IEnumerable<string>? stdoutLines = null)
    {
        var err = stderrLines.ToList();
        var all = err.Concat(stdoutLines ?? Enumerable.Empty<string>()).ToList();
        var raw = ExtractMessage(err.Count > 0 ? err : all);
        var rawLine = (err.Count > 0 ? err : all).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase)) ?? raw;
        var msg = raw;
        bool jsWarning = all.Any(l => JsRuntime.IsMatch(l));

        YouTubeException Make(YouTubeErrorKind kind, string text) => new(kind, text, rawLine);

        if (Private.IsMatch(msg)) return Make(YouTubeErrorKind.Unavailable, "This video is private.");
        if (Members.IsMatch(msg)) return Make(YouTubeErrorKind.Unavailable, "This video is for channel members only.");
        if (AgeRestricted.IsMatch(msg)) return Make(YouTubeErrorKind.Unavailable, "This video is age-restricted. Choose a signed-in browser for cookies in the YouTube settings and try again.");
        if (BotCheck.IsMatch(msg)) return Make(YouTubeErrorKind.Other, "YouTube is asking for a sign-in check. Try again later, or choose a signed-in browser for cookies in the YouTube settings.");
        if (NotYetLive.IsMatch(msg)) return Make(YouTubeErrorKind.Unavailable, "This live stream or premiere has not started yet.");
        if (Geo.IsMatch(msg)) return Make(YouTubeErrorKind.Unavailable, "This video is not available in your country.");
        if (FfmpegMissing.IsMatch(msg) || (err.Count == 0 && all.Any(l => FfmpegMissing.IsMatch(l))))
            return Make(YouTubeErrorKind.NeedsFfmpeg, "ffmpeg is needed to convert the sound to MP3 but was not found. Install ffmpeg or put it in the tools folder.");
        if (JsRuntime.IsMatch(msg) || (jsWarning && NoFormat.IsMatch(msg)))
            return Make(YouTubeErrorKind.NeedsJsRuntime, "YouTube needs a JavaScript runtime that was not found. Install Deno (or Node.js) and try again.");
        if (NoFormat.IsMatch(msg)) return Make(YouTubeErrorKind.Unavailable, "No audio is available for this video.");
        if (Gone.IsMatch(msg)) return Make(YouTubeErrorKind.Unavailable, "This video is not available.");
        if (Regex.IsMatch(msg, @"http error 429|too many requests", Opts))
            return Make(YouTubeErrorKind.Network, "YouTube is limiting requests right now. Wait a few minutes and try again.");
        if (NetworkError.IsMatch(msg)) return Make(YouTubeErrorKind.Network, "No connection to YouTube. Check the internet and try again.");
        if (Postprocess.IsMatch(msg)) return Make(YouTubeErrorKind.Other, "Converting the sound failed.");

        var text = msg.Length == 0 ? "YouTube did not answer." : (msg.Length > 200 ? msg[..200] : msg);
        return Make(YouTubeErrorKind.Other, text);
    }
}

/// <summary>Parsers for the JSON yt-dlp prints (<c>-J</c>, <c>--flat-playlist -J</c>, <c>-O</c> templates).</summary>
internal static class YtDlpJson
{
    private static readonly Regex Hidden = new(@"^\[(private|deleted) video\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The first stdout line that looks like a JSON object, parsed; null when there is none or it is malformed.</summary>
    public static JsonDocument? ParseFirstObject(IEnumerable<string> stdoutLines)
    {
        foreach (var raw in stdoutLines)
        {
            var line = raw.TrimStart();
            if (!line.StartsWith('{')) continue;
            try { return JsonDocument.Parse(line); }
            catch (JsonException) { return null; }
        }
        return null;
    }

    public static string? Str(JsonElement e, string name)
        => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    public static double? Num(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var p)) return null;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d) && !double.IsNaN(d) && !double.IsInfinity(d)) return d;
        if (p.ValueKind == JsonValueKind.String && double.TryParse(p.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s)) return s;
        return null;
    }

    /// <summary>Parses one video object (a flat playlist entry or a full -J document). Null when it has no valid id.</summary>
    public static YouTubeVideo? ParseVideo(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var id = Str(e, "id");
        if (!YouTubeUrl.IsValidId(id)) return null;

        var title = Str(e, "title") ?? "";
        var duration = Num(e, "duration");
        int seconds = duration is > 0 ? (int)Math.Min(Math.Round(duration.Value), int.MaxValue) : 0;
        var channel = Str(e, "channel") ?? Str(e, "uploader") ?? Str(e, "playlist_uploader") ?? "";
        var liveStatus = Str(e, "live_status");
        bool live = liveStatus == "is_live" || (e.TryGetProperty("is_live", out var il) && il.ValueKind == JsonValueKind.True);

        return new YouTubeVideo(id!, title, channel, seconds, Thumbnail(e, id!), YouTubeUrl.WatchUrl(id!))
        {
            IsLive = live,
            IsUpcoming = liveStatus == "is_upcoming",
            IsUnavailable = Hidden.IsMatch(title.Trim())
        };
    }

    private static string? Thumbnail(JsonElement e, string id)
    {
        var single = Str(e, "thumbnail");
        if (IsHttps(single)) return single;
        if (e.TryGetProperty("thumbnails", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            string? best = null;
            foreach (var t in list.EnumerateArray())   // yt-dlp lists them from worst to best
            {
                var url = Str(t, "url");
                if (IsHttps(url)) best = url;
            }
            if (best != null) return best;
        }
        return "https://i.ytimg.com/vi/" + id + "/hqdefault.jpg";
    }

    private static bool IsHttps(string? url) => url != null && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>The valid videos of a playlist / search document's "entries" array (null and id-less entries are skipped).</summary>
    public static List<YouTubeVideo> ParseEntries(JsonElement root)
    {
        var result = new List<YouTubeVideo>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var entry in entries.EnumerateArray())
        {
            var v = ParseVideo(entry);
            if (v != null) result.Add(v);
        }
        return result;
    }
}
