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
    private const string AdsFile = "ads.json", AdsLogFolder = "Ads log";
    private const string PendingFolder = "restore-pending";

    /// <summary>Files and folders that are part of a backup, relative to the data folder.</summary>
    private static readonly string[] IncludedFiles = { "settings.json", "library.db", "program.json", "schedule.json", AdsFile, "cartwall.json", "autosave.m3u8", "folder-rounds.json", StationBrand.LogoFileName };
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
            var ads = Path.Combine(dataDir, AdsLogFolder);
            if (Directory.Exists(ads))
                foreach (var f in Directory.EnumerateFiles(ads, "*.csv"))
                {
                    AddFile(zip, f, AdsLogFolder + "/" + Path.GetFileName(f));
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
        // unpacked and checked beside it first: the pending folder only ever holds a whole backup
        var pending = Path.Combine(dataDir, PendingFolder);
        var part = pending + ".part";
        if (Directory.Exists(pending)) Directory.Delete(pending, true);
        if (Directory.Exists(part)) Directory.Delete(part, true);
        try
        {
            int count = Unpack(zipPath, part);
            Directory.Move(part, pending);
            return count;
        }
        catch
        {
            try { if (Directory.Exists(part)) Directory.Delete(part, true); } catch { /* cleared next time */ }
            throw;
        }
    }

    /// <summary>Unpacks the known files of a backup into <paramref name="folder"/>; throws when any of them is damaged.</summary>
    private static int Unpack(string zipPath, string folder)
    {
        Directory.CreateDirectory(folder);
        int count = 0;
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName == MarkerName || entry.Name.Length == 0) continue;
            var target = Path.GetFullPath(Path.Combine(folder, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))     // "../" tricks: never write outside the pending folder
                throw new InvalidDataException("The backup contains an unsafe file name.");
            if (!IsKnown(entry.FullName)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
            if (Crc32Of(target) != entry.Crc32) throw new InvalidDataException($"The backup is damaged ({entry.FullName}).");
            count++;
        }
        if (count == 0) throw new InvalidDataException("The backup is empty.");
        return count;
    }

    /// <summary>The check sum a zip file keeps of each file (.NET does not compare it when it unpacks).</summary>
    private static uint Crc32Of(string file)
    {
        uint crc = 0xFFFFFFFF;
        var buffer = new byte[1 << 16];
        using var s = File.OpenRead(file);
        int n;
        while ((n = s.Read(buffer, 0, buffer.Length)) > 0)
            for (int i = 0; i < n; i++) crc = CrcTable[(crc ^ buffer[i]) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        uint c = (uint)i;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static bool IsKnown(string entryName)
    {
        entryName = entryName.Replace('\\', '/');
        if (IncludedFiles.Contains(entryName)) return true;
        bool In(string folder, string ending) => entryName.StartsWith(folder + "/", StringComparison.Ordinal) && entryName.EndsWith(ending, StringComparison.OrdinalIgnoreCase)
                                                 && entryName.IndexOf('/', folder.Length + 1) < 0;
        return In(DayLogFolder, ".json") || In(AdsLogFolder, ".csv");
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
            try { Replace(dataDir, pending); }
            catch
            {
                // (a file in use, a full disk…) half of each would be worse than either: what was there goes back
                var back = pending + ".undo";
                try
                {
                    if (Directory.Exists(back)) Directory.Delete(back, true);
                    Unpack(safety, back);
                    Replace(dataDir, back);
                }
                catch { /* the before-restore backup still has it all */ }
                finally { try { if (Directory.Exists(back)) Directory.Delete(back, true); } catch { } }
                throw;
            }
            return true;
        }
        finally
        {
            try { Directory.Delete(pending, true); } catch { /* leftover is harmless: it is cleared next time */ }
        }
    }

    /// <summary>The data files become the ones in <paramref name="from"/> (files that are not in it go).</summary>
    private static void Replace(string dataDir, string from)
    {
        foreach (var name in IncludedFiles)
        {
            var current = Path.Combine(dataDir, name);
            if (name == AdsFile && !File.Exists(Path.Combine(from, name))) continue;         // (a backup from before there were ads: they stay)
            if (File.Exists(current)) File.Delete(current);
            if (File.Exists(current + SafeFile.BackupSuffix)) File.Delete(current + SafeFile.BackupSuffix);     // (the last good copy of the old data)
        }
        var logs = Path.Combine(dataDir, DayLogFolder);
        if (Directory.Exists(logs)) foreach (var f in Directory.EnumerateFiles(logs, "*.json")) File.Delete(f);

        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(dataDir, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            // the ads log is the proof of what was broadcast, and it only grows: the longer one stays
            if (Path.GetFileName(Path.GetDirectoryName(dest)) == AdsLogFolder && File.Exists(dest) && new FileInfo(dest).Length >= new FileInfo(file).Length) continue;
            File.Move(file, dest, overwrite: true);
        }
    }
}
