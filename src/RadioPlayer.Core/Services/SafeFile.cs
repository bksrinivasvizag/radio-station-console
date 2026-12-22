using System.Text.Json;

namespace RadioPlayer.Core.Services;

/// <summary>
/// The player's own JSON files (settings, schedules, clocks, jingle pads). They are written whole to a side file first and the last good
/// one is kept beside it (".bak"). A file that can't be read is never simply replaced by an empty one: it is kept as
/// "name.damaged-…", the last good one is used, and the user is told (<see cref="TakeNotices"/>).
/// </summary>
public static class SafeFile
{
    public const string BackupSuffix = ".bak";

    private static readonly List<string> Notices = new();

    /// <summary>What went wrong with the files read since the last call, in words for the user.</summary>
    public static IReadOnlyList<string> TakeNotices()
    {
        lock (Notices)
        {
            var all = Notices.ToList();
            Notices.Clear();
            return all;
        }
    }

    /// <summary>Reads <paramref name="file"/>; null when there is none (or nothing of it can be used).</summary>
    /// <param name="what">What the file holds, as the user knows it ("The schedules").</param>
    public static T? Load<T>(string file, string what, Func<string, T?> parse) where T : class
    {
        if (!File.Exists(file)) return null;
        if (TryRead(file, parse, out var value, out var problem)) return value;

        string kept = $"{file}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}";
        try { File.Copy(file, kept, overwrite: true); }
        catch { kept = ""; }
        bool usedLast = TryRead(file + BackupSuffix, parse, out value, out _) && value != null;
        // the damaged file must not become the "last good one" at the next save
        if (usedLast && kept.Length > 0) { try { File.Copy(file + BackupSuffix, file, overwrite: true); } catch { } }
        else if (kept.Length > 0) { try { File.Delete(file); } catch { } }

        string text = $"{what} could not be read ({Path.GetFileName(file)}: {problem}). " +
                      (usedLast ? "The last good copy is used." : "The player starts without them.") +
                      (kept.Length > 0 ? $" The damaged file was kept as {Path.GetFileName(kept)}." : "");
        lock (Notices) Notices.Add(text);
        return usedLast ? value : null;
    }

    private static bool TryRead<T>(string file, Func<string, T?> parse, out T? value, out string problem) where T : class
    {
        value = null;
        problem = "it is missing";
        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0) Thread.Sleep(100);
            try
            {
                if (!File.Exists(file)) return false;
                value = parse(File.ReadAllText(file));
                if (value != null) return true;
                problem = "it is empty";
                return false;
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException) { problem = "it is damaged"; return false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem = ex.Message.TrimEnd('.'); }      // in use for a moment: again
        }
        return false;
    }

    /// <summary>Writes the file whole, then puts it in place; the one it replaces stays as ".bak" (with <paramref name="keepLast"/>).</summary>
    public static void Write(string file, string text, bool keepLast = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, text);
        if (keepLast && File.Exists(file)) { try { File.Copy(file, file + BackupSuffix, overwrite: true); } catch { /* the save itself matters more */ } }
        File.Move(tmp, file, overwrite: true);
    }
}
