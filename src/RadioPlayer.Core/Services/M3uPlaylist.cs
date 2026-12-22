using System.Text;

namespace RadioPlayer.Core.Services;

/// <summary>Minimal M3U / M3U8 reader and writer.</summary>
public static class M3uPlaylist
{
    public static IReadOnlyList<string> Read(string file)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(file)) ?? "";
        var result = new List<string>();
        foreach (var raw in File.ReadLines(file, Encoding.UTF8))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { result.Add(line); continue; }    // a YouTube live link
            if (Models.FolderLine.IsLine(line)) { result.Add(line); continue; }                                     // a folder that plays some songs in turn
            // a playlist written on Windows: on a Mac "\" is not a folder mark but part of a name ("sub\song.mp3" was never found)
            if (Path.DirectorySeparatorChar == '/' && line.Contains('\\') && !File.Exists(Path.Combine(dir, line))) line = line.Replace('\\', '/');
            var path = Path.IsPathRooted(line) ? line : Path.GetFullPath(Path.Combine(dir, line));
            result.Add(path);
        }
        return result;
    }

    public static void Write(string file, IEnumerable<(string Path, string Display, TimeSpan Duration)> items)
    {
        var sb = new StringBuilder("#EXTM3U\r\n");
        foreach (var (path, display, duration) in items)
        {
            sb.Append("#EXTINF:").Append((int)duration.TotalSeconds).Append(',').Append(display).Append("\r\n");
            sb.Append(path).Append("\r\n");
        }
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
    }
}
