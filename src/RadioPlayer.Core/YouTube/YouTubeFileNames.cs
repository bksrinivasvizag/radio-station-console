using System.Globalization;
using System.Text;

namespace RadioPlayer.Core.YouTube;

/// <summary>File-name rules for saved audio: safe on Windows, macOS and Linux; the video id stays recoverable from the name.</summary>
public static class YouTubeFileNames
{
    public const int DefaultMaxLength = 150;

    /// <summary>The yt-dlp output template matching <see cref="BuildBaseName"/> (<c>%(title)s [%(id)s]</c>, title cut at 150 bytes).</summary>
    public const string OutputTemplate = "%(title).150B [%(id)s].%(ext)s";

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private const string IllegalChars = "<>:\"/\\|?*";

    /// <summary>
    /// Make <paramref name="name"/> usable as a single file-name component (no extension handling): illegal and control characters
    /// become "_", invisible direction/format characters are dropped, whitespace is collapsed, leading dots and trailing dots/spaces
    /// are removed, Windows device names (CON, NUL, COM1...) are defused, and the result is cut to <paramref name="maxLength"/> characters.
    /// Never returns an empty string and can never contain a path separator, so it cannot escape its folder.
    /// </summary>
    public static string Sanitize(string? name, int maxLength = DefaultMaxLength)
    {
        if (maxLength < 1) maxLength = 1;
        if (string.IsNullOrWhiteSpace(name)) return "untitled";

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        bool lastWasSpace = false;
        foreach (var c in name)
        {
            var cat = char.GetUnicodeCategory(c);
            if (cat == UnicodeCategory.Format) continue;                       // zero-width / RTL-override tricks
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                if (!lastWasSpace && sb.Length > 0) sb.Append(' ');
                lastWasSpace = true;
                continue;
            }
            lastWasSpace = false;
            sb.Append(IllegalChars.Contains(c) || Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }

        var s = sb.ToString().Trim();

        // leading dots would make hidden files / "..": replace them
        int lead = 0;
        while (lead < s.Length && s[lead] == '.') lead++;
        if (lead > 0) s = new string('_', lead) + s[lead..];

        if (s.Length > maxLength)
        {
            s = s[..maxLength];
            if (s.Length > 0 && char.IsHighSurrogate(s[^1])) s = s[..^1];      // don't cut an emoji in half
        }

        s = s.TrimEnd('.', ' ');
        if (s.Length == 0) return "untitled";

        var stem = s;
        int dot = s.IndexOf('.');
        if (dot >= 0) stem = s[..dot];
        if (ReservedWindowsNames.Contains(stem.TrimEnd())) s = "_" + s;

        return s;
    }

    /// <summary>"Title [id]" with a sanitised title. The id must be valid.</summary>
    public static string BuildBaseName(string? title, string videoId)
    {
        if (!YouTubeUrl.IsValidId(videoId)) throw new ArgumentException("Invalid YouTube video id.", nameof(videoId));
        return Sanitize(title, DefaultMaxLength) + " [" + videoId + "]";
    }

    /// <summary>Recovers the video id from a name like "Title [abc123XYZ_-].mp3"; null when the name has none.</summary>
    public static string? TryGetVideoId(string? fileNameOrPath)
    {
        if (string.IsNullOrEmpty(fileNameOrPath)) return null;
        var stem = Path.GetFileNameWithoutExtension(fileNameOrPath);
        if (stem.Length < MinBracketed || stem[^1] != ']') return null;
        int open = stem.LastIndexOf('[');
        if (open < 0) return null;
        if (open > 0 && stem[open - 1] != ' ') return null;
        var id = stem.Substring(open + 1, stem.Length - open - 2);
        return YouTubeUrl.IsValidId(id) ? id : null;
    }

    private const int MinBracketed = 8; // "[" + 6 id chars + "]"

    /// <summary>folder\baseName.ext, or "baseName (2).ext", "(3)"... when that already exists. Never overwrites.</summary>
    public static string UniquePath(string folder, string baseName, string extension)
    {
        var ext = extension.StartsWith('.') ? extension : "." + extension;
        var path = Path.Combine(folder, baseName + ext);
        for (int n = 2; File.Exists(path) && n < 10_000; n++)
            path = Path.Combine(folder, $"{baseName} ({n}){ext}");
        return path;
    }

    /// <summary>True when <paramref name="path"/> resolves to a location inside <paramref name="folder"/> (not the folder itself).</summary>
    public static bool IsInside(string folder, string path)
    {
        var root = Path.GetFullPath(folder);
        if (!root.EndsWith(Path.DirectorySeparatorChar) && !root.EndsWith(Path.AltDirectorySeparatorChar))
            root += Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        return full.StartsWith(root, ToolPlatform.Current.PathComparison) && full.Length > root.Length;
    }
}
