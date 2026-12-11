using System.Text.RegularExpressions;

namespace RadioPlayer.Core.YouTube;

/// <summary>What a valid YouTube link points at: a video, a playlist, or (<see cref="ChannelPath"/>) a channel's live page.</summary>
public sealed record YouTubeUrlInfo(string? VideoId, string? PlaylistId)
{
    /// <summary>A channel's live page (BK Audio Player's "live channel"): "@name", "channel/UC…", "c/name" or "user/name" — it always
    /// plays what the channel streams live now, while a live stream's own watch link stops working when that broadcast ends.</summary>
    public string? ChannelPath { get; init; }

    /// <summary>Canonical https://www.youtube.com/&lt;channel&gt;/live, rebuilt from the validated parts.</summary>
    public string? LiveUrl => ChannelPath == null ? null : "https://www.youtube.com/" + ChannelPath + "/live";

    /// <summary>One key per thing linked (to drop the same link pasted twice).</summary>
    public string Key => ChannelPath != null ? "ch:" + ChannelPath.ToLowerInvariant() : VideoId != null ? "v:" + VideoId : "l:" + PlaylistId;

    /// <summary>Canonical watch URL rebuilt from the validated id (never the text the user typed).</summary>
    public string? VideoUrl => VideoId == null ? null : YouTubeUrl.WatchUrl(VideoId);

    /// <summary>Canonical playlist URL rebuilt from the validated id.</summary>
    public string? PlaylistUrl => PlaylistId == null ? null : YouTubeUrl.PlaylistUrl(PlaylistId);
}

/// <summary>
/// Strict validation of user-supplied YouTube links. Only https links on youtube.com, www./m./music.youtube.com and
/// youtu.be are accepted, with ids made of [A-Za-z0-9_-]. Callers (and the service) never hand the original text to
/// yt-dlp: they use the canonical URLs rebuilt from the validated ids, so nothing else in the link can reach a command line.
/// </summary>
public static class YouTubeUrl
{
    private const int MaxUrlLength = 2048;
    private const int MinIdLength = 6;
    private const int MaxIdLength = 128;

    private static readonly HashSet<string> AllowedHosts = new(StringComparer.Ordinal)
    {
        "youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com", "youtu.be"
    };

    // every YouTube link in a piece of text (as BK Audio Player: with or without https://, any sub-domain); each is then validated by TryParse
    private static readonly Regex AnyLink = new(@"(?:https?://)?(?:[A-Za-z0-9-]+\.)?(?:youtube(?:-nocookie)?\.com|youtu\.be)/[^\s""'<>]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// All the YouTube links in <paramref name="text"/> (pasted text, a dropped link, a message), each once, in order. As BK Audio Player,
    /// a link written without https://, with http:// or on youtube-nocookie.com is taken here: it is turned into the plain https form first,
    /// and that is checked by the strict <see cref="TryParse"/> (only the address rebuilt from the checked parts is ever used).
    /// </summary>
    public static IReadOnlyList<YouTubeUrlInfo> FindAll(string? text)
    {
        var found = new List<YouTubeUrlInfo>();
        if (string.IsNullOrWhiteSpace(text) || text.Length > 200_000) return found;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (Match m in AnyLink.Matches(text))
            {
                string s = m.Value.TrimEnd('.', ',', ';', ')', ']', '!', '?');
                if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) s = "https://" + s[7..];
                else if (!s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) s = "https://" + s;
                s = Regex.Replace(s, @"^https://(?:www\.)?youtube-nocookie\.com/", "https://www.youtube.com/", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
                if (TryParse(s, out var info) && seen.Add(info.Key)) found.Add(info);
            }
        }
        catch (RegexMatchTimeoutException) { }
        return found;
    }

    /// <summary>A path in the playlist that is a YouTube address (a live stream played from the internet), not a file.</summary>
    public static bool IsStreamPath(string? path)
        => path != null && path.StartsWith("https://www.youtube.com/", StringComparison.Ordinal) && TryParse(path, out var i)
           && (i.ChannelPath != null ? i.LiveUrl == path : i.VideoId != null && i.VideoUrl == path);

    /// <summary>"@name" / "channel UC…" — what a channel's live page is called until its name is known.</summary>
    public static string ChannelLabel(string? path)
        => TryParse(path, out var i) && i.ChannelPath is { } c ? (c.StartsWith('@') ? c : c.Replace('/', ' ')) : "YouTube live";

    private static bool IsHandleText(string s, bool allowDot)
    {
        if (s.Length is < 1 or > 100) return false;
        foreach (var c in s)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || (allowDot && c == '.');
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>True when <paramref name="id"/> is 6-128 characters of [A-Za-z0-9_-] (no regex: "$" would accept a trailing newline).</summary>
    public static bool IsValidId(string? id)
    {
        if (id is null || id.Length < MinIdLength || id.Length > MaxIdLength) return false;
        foreach (var c in id)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-';
            if (!ok) return false;
        }
        return true;
    }

    public static string WatchUrl(string videoId)
        => IsValidId(videoId) ? "https://www.youtube.com/watch?v=" + videoId : throw new ArgumentException("Invalid YouTube video id.", nameof(videoId));

    public static string PlaylistUrl(string playlistId)
        => IsValidId(playlistId) ? "https://www.youtube.com/playlist?list=" + playlistId : throw new ArgumentException("Invalid YouTube playlist id.", nameof(playlistId));

    /// <summary>Validate and parse; false for anything that is not a plain https YouTube video / playlist link or a channel's live page
    /// (youtube.com/@name/live, /channel/UC…/live, /c/name/live, /user/name/live). <see cref="FindAll"/> is the lenient one, for pasted text.</summary>
    public static bool TryParse(string? input, out YouTubeUrlInfo info)
    {
        info = null!;
        if (string.IsNullOrWhiteSpace(input)) return false;
        var s = input.Trim();
        if (s.Length > MaxUrlLength) return false;
        foreach (var c in s)
            if (char.IsControl(c) || char.IsWhiteSpace(c)) return false;

        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)) return false; // not http:, javascript:, file:, data: ...
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;                                      // https://youtube.com@evil.com/
        if (!uri.IsDefaultPort) return false;
        var host = uri.IdnHost;                                                                      // punycode for look-alike unicode hosts
        if (!AllowedHosts.Contains(host)) return false;                                              // exact match: youtube.com.evil.com fails

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = ParseQuery(uri.Query);
        query.TryGetValue("v", out var v);
        query.TryGetValue("list", out var list);

        string? videoId = null, playlistId = null;

        if (host == "youtu.be")
        {
            if (segments.Length != 1) return false;
            videoId = segments[0];
            playlistId = list;
        }
        else if (segments.Length == 1 && segments[0] == "watch")
        {
            videoId = v;
            playlistId = list;
            if (videoId == null && playlistId == null) return false;
        }
        else if (segments.Length == 1 && segments[0] == "playlist")
        {
            playlistId = list;
            if (playlistId == null) return false;
        }
        else if (segments.Length == 2 && (segments[0] is "shorts" or "embed" or "live" or "v"))
        {
            videoId = segments[1];
            playlistId = list;
        }
        else if (host != "youtu.be"
                 && ((segments.Length == 2 && segments[1] == "live" && segments[0].StartsWith('@') && IsHandleText(segments[0][1..], allowDot: true))
                     || (segments.Length == 3 && segments[2] == "live"
                         && ((segments[0] == "channel" && IsValidId(segments[1]))
                             || (segments[0] is "c" or "user" && IsHandleText(segments[1], allowDot: true))))))
        {
            info = new YouTubeUrlInfo(null, null) { ChannelPath = segments.Length == 2 ? segments[0] : segments[0] + "/" + segments[1] };
            return true;
        }
        else
        {
            return false;
        }

        // A parameter that is present but malformed rejects the whole link (no silent fallbacks).
        if (videoId != null && !IsValidId(videoId)) return false;
        if (playlistId != null && !IsValidId(playlistId)) return false;

        info = new YouTubeUrlInfo(videoId, playlistId);
        return true;
    }

    /// <summary>Like <see cref="TryParse"/> but throws a <see cref="YouTubeException"/> with a friendly message.</summary>
    public static YouTubeUrlInfo Parse(string? input)
    {
        if (TryParse(input, out var info)) return info;
        throw new YouTubeException(YouTubeErrorKind.Other,
            "That is not a valid YouTube link. Use a full https://www.youtube.com/... or https://youtu.be/... address.");
    }

    // first occurrence of each key wins
    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(query)) return result;
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            var key = eq < 0 ? pair : pair[..eq];
            var value = eq < 0 ? "" : pair[(eq + 1)..];
            try
            {
                key = Uri.UnescapeDataString(key.Replace('+', ' '));
                value = Uri.UnescapeDataString(value.Replace('+', ' '));
            }
            catch (UriFormatException)
            {
                continue;
            }
            result.TryAdd(key, value);
        }
        return result;
    }
}
