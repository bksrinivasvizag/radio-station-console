namespace RadioPlayer.Core.YouTube;

public enum ToolSource { ToolsDirectory, Path }

/// <summary>An executable that was found, and where it was found.</summary>
public sealed record ToolLocation(string Path, ToolSource Source);

/// <summary>A JavaScript runtime yt-dlp can use. <see cref="Name"/> is yt-dlp's runtime id (deno, node, quickjs, bun).</summary>
public sealed record JsRuntimeInfo(string Name, string Path);

/// <summary>
/// Finds yt-dlp, ffmpeg and a JavaScript runtime. Search order: the app's tools folder first, then the folders on PATH.
/// File names differ per OS (yt-dlp.exe on Windows; yt-dlp or the release name yt-dlp_macos / yt-dlp_linux elsewhere).
/// Looks only; never downloads or starts anything.
/// </summary>
public sealed class YtDlpLocator
{
    /// <summary>In yt-dlp's own priority order: (runtime id, executable base name).</summary>
    private static readonly (string Id, string Exe)[] JsRuntimes =
    {
        ("deno", "deno"), ("node", "node"), ("quickjs", "qjs"), ("bun", "bun")
    };

    private readonly string? _toolsDirectory;
    private readonly string _pathEnvironment;

    public ToolPlatform Platform { get; }

    /// <param name="toolsDirectory">The app's own tools folder (where <see cref="YtDlpInstaller"/> puts yt-dlp); may be null.</param>
    /// <param name="pathEnvironment">The PATH to search; null = this process's PATH. Pass "" to ignore PATH (tests).</param>
    /// <param name="platform">Null = the current OS.</param>
    public YtDlpLocator(string? toolsDirectory, string? pathEnvironment = null, ToolPlatform? platform = null)
    {
        Platform = platform ?? ToolPlatform.Current;
        _toolsDirectory = string.IsNullOrWhiteSpace(toolsDirectory) ? null : toolsDirectory;
        _pathEnvironment = pathEnvironment ?? Environment.GetEnvironmentVariable("PATH") ?? "";
        // A Mac app opened from Finder gets a short PATH (/usr/bin:/bin:/usr/sbin:/sbin), without Homebrew's folders
        // (Apple Silicon /opt/homebrew/bin, Intel /usr/local/bin), where ffmpeg and deno are usually installed.
        if (pathEnvironment == null && Platform.Os == ToolOs.MacOS)
            _pathEnvironment = string.Join(Platform.PathSeparator,
                new[] { _pathEnvironment, "/opt/homebrew/bin", "/usr/local/bin" }.Where(p => p.Length > 0));
    }

    /// <summary>File names tried for yt-dlp, best first.</summary>
    public IReadOnlyList<string> YtDlpFileNames => Platform.Os switch
    {
        ToolOs.Windows => new[] { "yt-dlp.exe" },
        ToolOs.MacOS => new[] { "yt-dlp", "yt-dlp_macos" },
        _ => new[] { "yt-dlp", Platform.YtDlpAssetName }
    };

    public ToolLocation? FindYtDlp() => Find(YtDlpFileNames, subfolders: false);

    /// <summary>ffmpeg in the tools folder (or its ffmpeg\ and ffmpeg\bin\ subfolders, the usual unzip layouts), then PATH.</summary>
    public ToolLocation? FindFfmpeg() => Find(new[] { Platform.FfmpegName }, subfolders: true);

    /// <summary>The first JavaScript runtime found (deno, node, quickjs, bun in yt-dlp's order), or null.</summary>
    public JsRuntimeInfo? FindJsRuntime()
    {
        foreach (var (id, exe) in JsRuntimes)
        {
            var found = Find(new[] { exe + Platform.ExeSuffix }, subfolders: false);
            if (found != null) return new JsRuntimeInfo(id, found.Path);
        }
        return null;
    }

    private ToolLocation? Find(IReadOnlyList<string> names, bool subfolders)
    {
        if (_toolsDirectory != null && System.IO.Path.IsPathFullyQualified(_toolsDirectory))
        {
            var dirs = subfolders
                ? new[] { _toolsDirectory, System.IO.Path.Combine(_toolsDirectory, "ffmpeg"), System.IO.Path.Combine(_toolsDirectory, "ffmpeg", "bin") }
                : new[] { _toolsDirectory };
            foreach (var dir in dirs)
                foreach (var name in names)
                {
                    var candidate = System.IO.Path.Combine(dir, name);
                    if (File.Exists(candidate)) return new ToolLocation(candidate, ToolSource.ToolsDirectory);
                }
        }

        foreach (var raw in _pathEnvironment.Split(Platform.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = raw.Trim().Trim('"');
            // only absolute entries: a relative PATH entry (".") would make the result depend on the current directory
            if (dir.Length == 0 || !System.IO.Path.IsPathFullyQualified(dir)) continue;
            foreach (var name in names)
            {
                string candidate;
                try { candidate = System.IO.Path.Combine(dir, name); }
                catch (ArgumentException) { continue; } // illegal characters in a PATH entry
                if (File.Exists(candidate)) return new ToolLocation(candidate, ToolSource.Path);
            }
        }
        return null;
    }
}
