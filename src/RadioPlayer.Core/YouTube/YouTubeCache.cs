using System.Text.RegularExpressions;

namespace RadioPlayer.Core.YouTube;

/// <param name="FilesDeleted">How many files were removed.</param>
/// <param name="BytesFreed">Their combined size.</param>
/// <param name="BytesRemaining">Size of the cached audio left after cleanup.</param>
/// <param name="Skipped">Files that should have gone but could not be deleted (for example because they are playing).</param>
public sealed record CacheCleanupResult(int FilesDeleted, long BytesFreed, long BytesRemaining, int Skipped);

/// <summary>
/// The folder where YouTube audio is saved as MP3 before it is played (the engine plays files, not URLs).
/// Files are named <c>Title [id].mp3</c> by <see cref="YouTubeService.SaveAudioAsync"/>; the id in the name is how a video
/// is found again, so a repeat request is a cache hit and never runs yt-dlp.
///
/// <see cref="Cleanup"/> keeps the folder under a size cap (least recently used first) and removes stale partial downloads.
/// It only ever touches files that match the cache's own naming pattern, so pointing the cache at a folder that also holds other
/// files is safe, and it never deletes the paths the caller marks as protected (what is on air or queued).
/// </summary>
public sealed class YouTubeCache
{
    public const long DefaultMaxBytes = 2L * 1024 * 1024 * 1024;

    // "Title [id].mp3" is a cached song; "Title [id].webm.part", "Title [id].f251.webm", "Title [id].temp.mp3" ... are download leftovers.
    // (\z, not $: "$" would also match before a trailing newline.)
    private static readonly Regex SongName = new(@"^.+ \[[A-Za-z0-9_-]{6,128}\]\.(?:mp3|m4a)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex LeftoverName = new(
        @"^.+ \[[A-Za-z0-9_-]{6,128}\](\.f\d+\.\w+|\.temp\.\w+|\.\w+\.part|\.\w+\.ytdl|\.part|\.ytdl)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly TimeSpan LeftoverGrace = TimeSpan.FromHours(1);

    private readonly TimeProvider _clock;

    public string Folder { get; }
    public long MaxBytes { get; }
    /// <summary>Audio not used for this long is removed by <see cref="Cleanup"/>. Null = no age limit.</summary>
    public TimeSpan? MaxAge { get; }

    public YouTubeCache(string folder, long maxBytes = DefaultMaxBytes, TimeSpan? maxAge = null, TimeProvider? clock = null)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
            throw new ArgumentException("The cache folder must be a full path.", nameof(folder));
        if (maxBytes < 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        Folder = Path.GetFullPath(folder);
        MaxBytes = maxBytes;
        MaxAge = maxAge;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The cached MP3 for the video, or null. A hit marks the file as just used so cleanup keeps it longest.</summary>
    public string? TryGet(string videoId)
    {
        if (!YouTubeUrl.IsValidId(videoId) || !Directory.Exists(Folder)) return null;
        string[] matches;
        try
        {
            matches = Directory.GetFiles(Folder, "* [" + videoId + "].mp3", SearchOption.TopDirectoryOnly)
                .Concat(Directory.GetFiles(Folder, "* [" + videoId + "].m4a", SearchOption.TopDirectoryOnly)).ToArray();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }

        foreach (var file in matches.OrderByDescending(f => LastUse(new FileInfo(f))))
        {
            var info = new FileInfo(file);
            if (!SongName.IsMatch(info.Name) || info.Length == 0) continue;   // an empty file is a failed write, not a hit
            Touch(info);
            return file;
        }
        return null;
    }

    /// <summary>Total size of the cached audio files (leftovers not counted).</summary>
    public long TotalBytes()
    {
        long total = 0;
        foreach (var f in EnumerateSongs()) total += f.Length;
        return total;
    }

    /// <summary>All cached songs, most recently used first.</summary>
    public IReadOnlyList<FileInfo> EnumerateSongs()
    {
        if (!Directory.Exists(Folder)) return Array.Empty<FileInfo>();
        try
        {
            return new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                .Where(f => SongName.IsMatch(f.Name))
                .OrderByDescending(LastUse)
                .ToList();
        }
        catch (IOException) { return Array.Empty<FileInfo>(); }
        catch (UnauthorizedAccessException) { return Array.Empty<FileInfo>(); }
    }

    /// <summary>
    /// Removes stale download leftovers, anything older than <see cref="MaxAge"/>, then the least recently used songs until the
    /// folder is within <see cref="MaxBytes"/>. Files in <paramref name="protectedPaths"/> are never deleted (even if that leaves the folder over the cap).
    /// </summary>
    public CacheCleanupResult Cleanup(IEnumerable<string>? protectedPaths = null)
    {
        var protectedSet = new HashSet<string>(
            (protectedPaths ?? Enumerable.Empty<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(SafeFullPath),
            ToolPlatform.Current.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        int deleted = 0, skipped = 0;
        long freed = 0;
        var now = _clock.GetUtcNow();

        bool TryDelete(FileInfo file)
        {
            long size = file.Length;
            try
            {
                file.Delete();
                deleted++;
                freed += size;
                return true;
            }
            catch (IOException) { skipped++; return false; }                // in use (for example playing)
            catch (UnauthorizedAccessException) { skipped++; return false; }
        }

        if (!Directory.Exists(Folder)) return new CacheCleanupResult(0, 0, 0, 0);

        // 1. leftovers of crashed / interrupted downloads (not recent: one may be in progress right now)
        foreach (var f in SafeEnumerate())
        {
            if (SongName.IsMatch(f.Name) || !LeftoverName.IsMatch(f.Name)) continue;
            if (now - new DateTimeOffset(LastUse(f), TimeSpan.Zero) < LeftoverGrace) continue;
            TryDelete(f);
        }

        // 2. songs: age limit, then size cap (oldest use first)
        var songs = EnumerateSongs().ToList();   // newest first
        if (MaxAge is { } maxAge)
        {
            foreach (var s in songs.ToList())
            {
                if (protectedSet.Contains(SafeFullPath(s.FullName))) continue;
                if (now - new DateTimeOffset(LastUse(s), TimeSpan.Zero) > maxAge && TryDelete(s)) songs.Remove(s);
            }
        }

        long total = songs.Sum(s => s.Length);
        for (int i = songs.Count - 1; i >= 0 && total > MaxBytes; i--)   // from the least recently used
        {
            var s = songs[i];
            if (protectedSet.Contains(SafeFullPath(s.FullName))) continue;
            long size = s.Length;
            if (TryDelete(s)) total -= size;
        }

        return new CacheCleanupResult(deleted, freed, Math.Max(0, total), skipped);
    }

    private IEnumerable<FileInfo> SafeEnumerate()
    {
        try { return new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.TopDirectoryOnly).ToList(); }
        catch (IOException) { return Array.Empty<FileInfo>(); }
        catch (UnauthorizedAccessException) { return Array.Empty<FileInfo>(); }
    }

    // the later of last write and last access: NTFS often has last-access updates switched off, so Touch() sets it explicitly
    private static DateTime LastUse(FileInfo f)
    {
        var w = f.LastWriteTimeUtc;
        var a = f.LastAccessTimeUtc;
        return a > w ? a : w;
    }

    private void Touch(FileInfo f)
    {
        try { File.SetLastAccessTimeUtc(f.FullName, _clock.GetUtcNow().UtcDateTime); }
        catch (IOException) { /* best effort */ }
        catch (UnauthorizedAccessException) { /* best effort */ }
    }

    private static string SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (ArgumentException) { return path; }
        catch (NotSupportedException) { return path; }
    }
}
