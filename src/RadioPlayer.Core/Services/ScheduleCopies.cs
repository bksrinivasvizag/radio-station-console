using System.Text.Json;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.YouTube;

namespace RadioPlayer.Core.Services;

/// <summary>Where a schedule's song plays from (the badges in the Scheduler).</summary>
public enum SongWhere
{
    /// <summary>On this computer.</summary>
    Here,
    /// <summary>On a network or USB drive: copied to this computer when the schedule is saved.</summary>
    Remote,
    /// <summary>To be copied to this computer (its drive is not there now).</summary>
    Waiting,
    /// <summary>A YouTube video (needs the internet).</summary>
    YouTube,
    /// <summary>A YouTube channel's live page (plays what is live then).</summary>
    YouTubeLive,
    /// <summary>The file is not found.</summary>
    Gone
}

/// <summary>
/// Songs of schedules that are on a network drive (a NAS) or a USB drive are copied to this computer (Music › Radio Station Console
/// Scheduled), so they play even when the NAS is off or the pendrive is out (BK Audio Player's). A drive that can't be reached is tried
/// again every minute; copies no schedule uses any more are removed (only while their drive is there).
/// </summary>
public sealed class ScheduleCopies
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _mapFile;
    private Dictionary<string, string> _map;          // the copy here → where it came from
    private Task<SyncResult>? _syncing;
    private bool _again;

    public sealed record SyncResult(int Copied, int Waiting, int Failed, int Removed);

    public string Folder { get; }

    /// <summary>Is this path on a network or USB drive? (Tests give their own.)</summary>
    public Func<string, bool> IsRemote { get; set; } = DefaultIsRemote;

    /// <summary>Lines for the schedule log and messages for the status bar.</summary>
    public event Action<string>? Log;
    public event Action<string>? Message;

    public ScheduleCopies(string? folder = null, string? mapFile = null)
    {
        Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Radio Station Console Scheduled");
        _mapFile = mapFile ?? Path.Combine(AppSettings.DataDir, "schedule-copies.json");
        try { _map = File.Exists(_mapFile) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_mapFile)) ?? new() : new(); }
        catch { _map = new(); }
    }

    // ---------------------------------------------------------------- what is where

    /// <summary>Windows: \\server\share paths, and drive letters that are network (mapped) or removable (pendrives, card readers), or not there now.
    /// Mac: other volumes under /Volumes. Linux: /media, /mnt, /run/media.</summary>
    public static bool DefaultIsRemote(string p)
    {
        if (string.IsNullOrEmpty(p) || IsYouTube(p) || !Path.IsPathFullyQualified(p)) return false;
        if (OperatingSystem.IsWindows())
        {
            if (p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith("//", StringComparison.Ordinal)) return true;
            try
            {
                var d = new DriveInfo(p[..1]);
                return d.DriveType is DriveType.Network or DriveType.Removable or DriveType.NoRootDirectory;
            }
            catch { return true; }
        }
        if (OperatingSystem.IsMacOS())
        {
            if (!p.StartsWith("/Volumes/", StringComparison.Ordinal)) return false;
            var rest = p["/Volumes/".Length..];
            var name = rest.Contains('/') ? rest[..rest.IndexOf('/')] : rest;
            try
            {
                var info = new DirectoryInfo("/Volumes/" + name);
                if (!info.Exists) return true;
                return info.LinkTarget is not ("/" or "/System/Volumes/Data");       // the boot disk is a link to /
            }
            catch { return true; }
        }
        return p.StartsWith("/media/", StringComparison.Ordinal) || p.StartsWith("/mnt/", StringComparison.Ordinal) || p.StartsWith("/run/media/", StringComparison.Ordinal);
    }

    public static bool IsYouTube(string? p) => YouTubeUrl.TryParse(p, out _) && p!.StartsWith("http", StringComparison.OrdinalIgnoreCase);
    public static bool IsYouTubeLive(string? p) => YouTubeUrl.TryParse(p, out var i) && i.ChannelPath != null;

    public bool NeedsCopy(string? p) => !string.IsNullOrEmpty(p) && !IsYouTube(p) && Path.IsPathFullyQualified(p) && IsRemote(p);

    private static bool Exists(string p) { try { return File.Exists(p); } catch { return false; } }

    /// <summary>The copy here of <paramref name="src"/>, or null.</summary>
    public string? CopyOf(string src)
    {
        lock (_map) foreach (var kv in _map) if (string.Equals(kv.Value, src, StringComparison.OrdinalIgnoreCase)) return kv.Key;
        return null;
    }

    /// <summary>The song to copy for this schedule song, or null.</summary>
    public string? CopySource(ScheduleSong s)
    {
        if (NeedsCopy(s.Path) && TrackInfo.IsAudioFile(s.Path)) return s.Path;          // (a folder or a playlist file plays from where it is)
        if (s.From != null && NeedsCopy(s.From) && !Exists(s.Path)) return s.From;      // its copy was deleted
        return null;
    }

    /// <summary>Where a schedule song plays from now (the list's badge).</summary>
    public SongWhere Where(ScheduleSong s)
    {
        if (IsYouTubeLive(s.Path)) return SongWhere.YouTubeLive;
        if (IsYouTube(s.Path)) return SongWhere.YouTube;
        if (CategorySource.Is(s.Path)) return InDatabase(s.Path);
        if (NeedsCopy(s.Path)) return TrackInfo.IsAudioFile(s.Path) ? SongWhere.Waiting : SongWhere.Remote;
        if (Exists(s.Path) || Directory.Exists(s.Path)) return SongWhere.Here;
        return s.From != null && NeedsCopy(s.From) ? SongWhere.Waiting : SongWhere.Gone;
    }

    /// <summary>For the editor: a song just added (a network / USB song is copied when the schedule is saved).</summary>
    public SongWhere WhereInEditor(ScheduleSong s)
    {
        if (IsYouTubeLive(s.Path)) return SongWhere.YouTubeLive;
        if (IsYouTube(s.Path)) return SongWhere.YouTube;
        if (CategorySource.Is(s.Path)) return InDatabase(s.Path);
        if (NeedsCopy(s.Path)) return SongWhere.Remote;
        return Exists(s.Path) || Directory.Exists(s.Path) ? SongWhere.Here : s.From != null ? SongWhere.Waiting : SongWhere.Gone;
    }

    private static SongWhere InDatabase(string category)
    {
        try { return CategorySource.Songs == null || CategorySource.Songs(category) != null ? SongWhere.Here : SongWhere.Gone; }
        catch { return SongWhere.Here; }            // (the library is busy: that says nothing about the category)
    }

    public static string Words(SongWhere w) => w switch
    {
        SongWhere.Here => "On this computer",
        SongWhere.Remote => "Copied to this computer when you save",
        SongWhere.Waiting => "Waiting to be copied to this computer",
        SongWhere.YouTube => "YouTube",
        SongWhere.YouTubeLive => "YouTube live",
        _ => "Not found"
    };

    /// <summary>Where a song of a folder plays from: its copy on this computer (a network / USB folder), else the folder.</summary>
    public string FolderPath(string folder, string rel)
    {
        var abs = Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar));
        var local = CopyOf(abs);
        return local != null && Exists(local) ? local : abs;
    }

    /// <summary>The songs of its folders to copy here (the next) and to keep (also the last: they may still be playing).</summary>
    public IEnumerable<string> FolderSources(ScheduledEvent ev, bool withLast = false)
    {
        var all = new List<string>();
        if (!ev.HasFolders) return all;
        foreach (var line in ev.Songs)
        {
            bool category = CategorySource.Is(line.Path);             // (its songs may be on several drives: each is asked for itself)
            if (line.Turn?.Rot is not { } rot || string.IsNullOrEmpty(line.Path) || (!category && !NeedsCopy(Path.Combine(line.Path, "x")))) continue;
            all.AddRange(rot.Next.Concat(withLast ? rot.Last : Enumerable.Empty<string>()).Distinct().Select(r => SchedulePlan.FullPath(line, r)).Where(f => !category || NeedsCopy(f)));
        }
        return all;
    }

    public int WaitingCount(IEnumerable<ScheduledEvent> events)
    {
        var src = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ev in events)
        {
            foreach (var s in ev.Songs) { try { if (CopySource(s) is { } c) src.Add(c); } catch { } }
            foreach (var f in FolderSources(ev)) if (CopyOf(f) is not { } l || !Exists(l)) src.Add(f);
        }
        return src.Count;
    }

    public (int Count, long Bytes) Info()
    {
        int count = 0;
        long bytes = 0;
        lock (_map)
            foreach (var f in _map.Keys)
                try { var fi = new FileInfo(f); if (fi.Exists) { count++; bytes += fi.Length; } } catch { }
        return (count, bytes);
    }

    // ---------------------------------------------------------------- copying

    /// <summary>
    /// Network / USB songs → this computer; every schedule with such a song plays the copy from then on; unused copies go. One at a
    /// time; asked again while running: runs once more at the end. Call on the UI thread (the schedules' songs are changed there).
    /// </summary>
    public Task<SyncResult> SyncAsync(Func<IReadOnlyList<ScheduledEvent>> events, bool announce = false)
    {
        if (_syncing is { IsCompleted: false }) { _again = true; return _syncing; }       // (one with nothing to do is over before it is noted below)
        _syncing = RunAsync(events, announce);
        return _syncing;
    }

    private async Task<SyncResult> RunAsync(Func<IReadOnlyList<ScheduledEvent>> events, bool announce)
    {
        try
        {
            SyncResult r;
            do
            {
                _again = false;
                r = await DoSyncAsync(events(), announce);
            } while (_again);
            return r;
        }
        finally { _syncing = null; }
    }

    private async Task<SyncResult> DoSyncAsync(IReadOnlyList<ScheduledEvent> events, bool announce)
    {
        var bySrc = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        lock (_map) foreach (var kv in _map) if (Exists(kv.Key)) bySrc[kv.Value] = kv.Key;
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ev in events)
        {
            foreach (var s in ev.Songs) { try { if (CopySource(s) is { } c) sources.Add(c); } catch { } }
            foreach (var f in FolderSources(ev)) sources.Add(f);
        }
        int copied = 0, waiting = 0, failed = 0, removed = 0;
        foreach (var src in sources)
        {
            if (!bySrc.TryGetValue(src, out var local))
            {
                if (!await ReachableAsync(src)) { waiting++; continue; }
                try
                {
                    local = await Task.Run(() => CopyIn(src));
                    lock (_map) _map[local] = src;
                    bySrc[src] = local;
                    copied++;
                    SaveMap();
                }
                catch (Exception ex)
                {
                    failed++;
                    Log?.Invoke($"·  could not copy {src} to this computer: {ex.Message}");
                    continue;
                }
            }
            // every schedule with this song plays the copy from now on
            foreach (var ev in events)
                foreach (var s in ev.Songs)
                {
                    string? c;
                    try { c = CopySource(s); } catch { continue; }
                    if (c != null && string.Equals(c, src, StringComparison.OrdinalIgnoreCase)) { s.Path = local; s.From = src; }
                }
        }

        // copies no schedule uses any more — never while their drive is not there (then the copy is all there is to play)
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ev in events)
        {
            foreach (var s in ev.Songs) used.Add(s.Path);
            foreach (var f in FolderSources(ev, withLast: true)) if (CopyOf(f) is { } l) used.Add(l);
        }
        List<KeyValuePair<string, string>> all;
        lock (_map) all = _map.ToList();
        var rootUp = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (local, src) in all)
        {
            if (used.Contains(local) || !IsInside(local, Folder)) continue;
            var root = Path.GetPathRoot(src) ?? src;
            if (!rootUp.TryGetValue(root, out var up)) rootUp[root] = up = await ReachableAsync(root, dir: true);
            if (!up) continue;
            try { if (File.Exists(local)) File.Delete(local); } catch { continue; }
            lock (_map) _map.Remove(local);
            removed++;
        }
        lock (_map) foreach (var k in _map.Keys.Where(k => !Exists(k) && !used.Contains(k)).ToList()) _map.Remove(k);
        if (removed > 0 || copied > 0) SaveMap();

        if (copied > 0)
        {
            string what = copied == 1 ? "1 song" : $"{copied} songs";
            Message?.Invoke($"Scheduler: {what} copied to this computer ({Path.GetFileName(Folder)}) — {(copied == 1 ? "it plays" : "they play")} even when the network or USB drive is not there");
            Log?.Invoke($"·  {what} copied to this computer ({Folder})");
        }
        if (announce && waiting + failed > 0)
            Message?.Invoke($"Scheduler: {(waiting + failed == 1 ? "1 song" : $"{waiting + failed} songs")} could not be copied to this computer yet — is the drive connected? Trying again every minute");
        return new SyncResult(copied, waiting, failed, removed);
    }

    private static async Task<bool> ReachableAsync(string p, bool dir = false)
    {
        var check = Task.Run(() => { try { return dir ? Directory.Exists(p) : File.Exists(p); } catch { return false; } });
        var done = await Task.WhenAny(check, Task.Delay(TimeSpan.FromSeconds(10)));
        return done == check && check.Result;
    }

    private string CopyIn(string src)
    {
        Directory.CreateDirectory(Folder);
        string ext = Path.GetExtension(src), stem = Path.GetFileNameWithoutExtension(src);
        string to = Path.Combine(Folder, stem + ext);
        for (int n = 2; File.Exists(to); n++) to = Path.Combine(Folder, $"{stem} ({n}){ext}");
        string part = Path.Combine(Folder, $".{Path.GetFileName(to)}.copying");
        try
        {
            File.Copy(src, part, overwrite: true);
            File.Move(part, to);
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
        return to;
    }

    private void SaveMap()
    {
        try
        {
            Dictionary<string, string> copy;
            lock (_map) copy = new(_map);
            Directory.CreateDirectory(Path.GetDirectoryName(_mapFile)!);
            File.WriteAllText(_mapFile, JsonSerializer.Serialize(copy, Json));
        }
        catch { }
    }

    public static bool IsInside(string file, string folder)
    {
        try
        {
            var f = Path.GetFullPath(file);
            var d = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return f.StartsWith(d, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch { return false; }
    }
}
