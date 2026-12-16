using System.IO.Compression;
using System.Text.Json;

namespace RadioPlayer.Core.Services;

/// <summary>
/// Backup and restore of everything the player keeps: settings, library database, clocks and week, cart wall, timed events, day logs.
/// A restore is not applied while the player runs (it would be overwritten when the player saves on exit): it is unpacked into a
/// "restore-pending" folder and swapped in the next time the player starts, before anything is loaded.
/// </summary>
public static class BackupService
{
    public const string Extension = ".rscbackup";
    private const string MarkerName = "backup.json";
    private const string PendingFolder = "restore-pending";

    /// <summary>Files and folders that are part of a backup, relative to the data folder.</summary>
    private static readonly string[] IncludedFiles = { "settings.json", "library.db", "program.json", "schedule.json", "cartwall.json", "autosave.m3u8", "folder-rounds.json", StationBrand.LogoFileName };
    private const string DayLogFolder = "Schedules";

    public sealed record BackupInfo(string AppName, DateTime CreatedAt, int Files);

    public static BackupInfo Create(string dataDir, string zipPath, string appName)
    {
        var tmp = zipPath + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        int count = 0;
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            foreach (var name in IncludedFiles)
            {
                var path = Path.Combine(dataDir, name);
                if (!File.Exists(path)) continue;
                AddFile(zip, path, name);
                count++;
            }
            var logs = Path.Combine(dataDir, DayLogFolder);
            if (Directory.Exists(logs))
                foreach (var f in Directory.EnumerateFiles(logs, "*.json"))
                {
                    AddFile(zip, f, DayLogFolder + "/" + Path.GetFileName(f));
                    count++;
                }
            var info = new BackupInfo(appName, DateTime.Now, count);
            var marker = zip.CreateEntry(MarkerName);
            using var w = new StreamWriter(marker.Open());
            w.Write(JsonSerializer.Serialize(info));
        }
        File.Move(tmp, zipPath, overwrite: true);
        return new BackupInfo(appName, DateTime.Now, count);
    }

    private static void AddFile(ZipArchive zip, string path, string entryName)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);   // the player may still have the file open
        using var dst = entry.Open();
        src.CopyTo(dst);
    }

    /// <summary>Reads the marker of a backup file. Returns null when it is not one of our backups.</summary>
    public static BackupInfo? Inspect(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var marker = zip.GetEntry(MarkerName);
            if (marker == null) return null;
            using var r = new StreamReader(marker.Open());
            return JsonSerializer.Deserialize<BackupInfo>(r.ReadToEnd());
        }
        catch { return null; }
    }

    /// <summary>
    /// Unpacks a backup into the pending folder so that it replaces the current data at the next start.
    /// Returns the number of files, or throws InvalidDataException when the file is not a backup of this player.
    /// </summary>
    public static int StageRestore(string dataDir, string zipPath)
    {
        if (Inspect(zipPath) == null) throw new InvalidDataException("This file is not a backup made by this player.");
        var pending = Path.Combine(dataDir, PendingFolder);
        if (Directory.Exists(pending)) Directory.Delete(pending, true);
        Directory.CreateDirectory(pending);
        int count = 0;
        var root = Path.GetFullPath(pending) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName == MarkerName || entry.Name.Length == 0) continue;
            var target = Path.GetFullPath(Path.Combine(pending, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))     // "../" tricks: never write outside the pending folder
                throw new InvalidDataException("The backup contains an unsafe file name.");
            if (!IsKnown(entry.FullName)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
            count++;
        }
        if (count == 0) { Directory.Delete(pending, true); throw new InvalidDataException("The backup is empty."); }
        return count;
    }

    private static bool IsKnown(string entryName)
    {
        entryName = entryName.Replace('\\', '/');
        if (IncludedFiles.Contains(entryName)) return true;
        return entryName.StartsWith(DayLogFolder + "/", StringComparison.Ordinal) && entryName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
               && entryName.IndexOf('/', DayLogFolder.Length + 1) < 0;
    }

    public static bool HasPendingRestore(string dataDir) => Directory.Exists(Path.Combine(dataDir, PendingFolder));

    /// <summary>
    /// Called at start-up, before anything is loaded: swaps a staged restore in. The data it replaces is first kept as
    /// "before-restore-yyyyMMdd-HHmmss.rscbackup" in the same folder. Returns true when a restore was applied.
    /// </summary>
    public static bool ApplyPendingRestore(string dataDir, string appName)
    {
        var pending = Path.Combine(dataDir, PendingFolder);
        if (!Directory.Exists(pending)) return false;
        try
        {
            var safety = Path.Combine(dataDir, $"before-restore-{DateTime.Now:yyyyMMdd-HHmmss}{Extension}");
            Create(dataDir, safety, appName);

            foreach (var name in IncludedFiles)
            {
                var current = Path.Combine(dataDir, name);
                if (File.Exists(current)) File.Delete(current);
            }
            var logs = Path.Combine(dataDir, DayLogFolder);
            if (Directory.Exists(logs)) foreach (var f in Directory.EnumerateFiles(logs, "*.json")) File.Delete(f);

            foreach (var file in Directory.EnumerateFiles(pending, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(pending, file);
                var dest = Path.Combine(dataDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(file, dest, overwrite: true);
            }
            return true;
        }
        finally
        {
            try { Directory.Delete(pending, true); } catch { /* leftover is harmless: it is cleared next time */ }
        }
    }
}
