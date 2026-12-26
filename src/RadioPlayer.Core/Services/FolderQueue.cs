using System.Text.Json;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>
/// A folder in the playlist (as BK Audio Player's folder-queue): when the folder's turn comes, <see cref="Pick"/> chooses
/// some of its songs — a number, as many as fit in a time, or all; at random or by name — and remembers which songs have
/// played, so a song plays again only once every song of the folder has played (kept in folder-rounds.json, also after a
/// restart). Thread-safe: picks run on a background thread.
/// </summary>
public sealed class FolderQueue
{
    public sealed record PickResult(bool Ok, string Error, bool Done, IReadOnlyList<string> Paths, int Played, int Total, int Round, int Long, double Secs)
    {
        public static PickResult Fail(string error, bool done = false) => new(false, error, done, Array.Empty<string>(), 0, 0, 0, 0, 0);
    }

    public sealed record InfoResult(bool Ok, string Error, int Played, int Total, int Round, bool Done);

    private sealed class Rot
    {
        public List<string> Played { get; set; } = new();
        public List<string> Last { get; set; } = new();
        public List<string> Seen { get; set; } = new();
        public int Round { get; set; } = 1;
        public Dictionary<string, double> Len { get; set; } = new();
        public long At { get; set; }

        public Rot Copy() => new() { Played = new(Played), Last = new(Last), Seen = new(Seen), Round = Round, Len = new(Len), At = At };
    }

    private const int Keep = 300, MaxFiles = 20000, SubDepth = 6;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly string _file;
    private readonly object _sync = new();
    private Dictionary<string, Rot>? _store;
    private readonly Random _rand = new();

    public FolderQueue(string file) { _file = file; }

    // ---------------------------------------------------------------- the store

    private Dictionary<string, Rot> Store()
    {
        if (_store != null) return _store;
        try { _store = File.Exists(_file) ? JsonSerializer.Deserialize<Dictionary<string, Rot>>(File.ReadAllText(_file)) : null; }
        catch { _store = null; }
        return _store ??= new Dictionary<string, Rot>();
    }

    private static string Key(string folder, FolderEntryOptions o)
        => CategorySource.Parse(folder) is { } c ? $"{CategorySource.Prefix}{c.Id}"            // (its round goes on when it gets another name)
                                                 : $"{folder.TrimEnd('\\', '/').ToLowerInvariant()}|{(o.Sub ? "sub" : "top")}";

    private Rot GetRot(string key) => Store().TryGetValue(key, out var r) ? r : new Rot();

    private void SetRot(string key, Rot rot)
    {
        var all = Store();
        rot.At = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        all[key] = rot;
        if (all.Count > Keep)
            foreach (var old in all.OrderBy(kv => kv.Value.At).Take(all.Count - Keep).Select(kv => kv.Key).ToList()) all.Remove(old);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(all, Json));
            File.Move(tmp, _file, overwrite: true);
        }
        catch { /* the round is kept in memory; it is written again next time */ }
    }

    // ---------------------------------------------------------------- reading the folder

    /// <summary>
    /// The songs of the folder (paths relative to it, with "/"), by the song's own name (1, 2, 3…) then by subfolder. Null: it cannot be read.
    /// A category of the database (<see cref="CategorySource"/>) gives whole paths: put together with the "folder", they stay as they are.
    /// </summary>
    public static List<string>? Scan(string folder, bool sub)
    {
        if (CategorySource.Is(folder))
        {
            IReadOnlyList<string>? songs;
            try { songs = CategorySource.Songs?.Invoke(folder); } catch { return null; }
            return songs?.Select(p => p.Replace(Path.DirectorySeparatorChar, '/'))
                         .OrderBy(r => r[(r.LastIndexOf('/') + 1)..], NaturalComparer.Instance).ThenBy(r => r, NaturalComparer.Instance).ToList();
        }
        if (!Directory.Exists(folder)) return null;
        var outList = new List<string>();
        try { Walk(folder, "", 0); }
        catch { return null; }
        return outList.OrderBy(r => r[(r.LastIndexOf('/') + 1)..], NaturalComparer.Instance).ThenBy(r => r, NaturalComparer.Instance).ToList();

        void Walk(string dir, string rel, int depth)
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (outList.Count >= MaxFiles) return;
                if (TrackInfo.IsAudioFile(f)) outList.Add(rel + Path.GetFileName(f));
            }
            if (!sub || depth >= SubDepth) return;
            foreach (var d in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(d);
                if (name.StartsWith('.') || (File.GetAttributes(d) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                try { Walk(d, rel + name + "/", depth + 1); } catch { /* a subfolder that cannot be read is left out */ }
            }
        }
    }

    private static string Full(string folder, string rel) => Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar));

    // ---------------------------------------------------------------- picking

    /// <summary>The songs to play now (counted at once as played; <paramref name="count"/> false: only to try it, nothing is counted).</summary>
    public PickResult Pick(string folder, FolderEntryOptions options, bool count = true)
    {
        var o = options.Clean();
        string name = CategorySource.NameOf(folder), what = CategorySource.Word(folder);
        var files = Scan(folder, o.Sub);
        if (files == null) return PickResult.Fail(what == "folder" ? $"The folder “{name}” can’t be read now" : $"The category “{name}” is not in the database");
        if (files.Count == 0) return PickResult.Fail($"No songs in the {what} “{name}”");

        lock (_sync)
        {
            var key = Key(folder, o);
            var rot = count ? GetRot(key) : GetRot(key).Copy();
            var have = files.ToHashSet(StringComparer.Ordinal);

            // lengths (only for "as many as fit in a time"): measured once, kept with the round
            var raw = rot.Len.Where(kv => have.Contains(kv.Key) && kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
            if (o.How == "time")
                foreach (var f in files)
                {
                    if (raw.ContainsKey(f)) continue;
                    double d = 0;
                    try { d = TrackInfo.Read(Full(folder, f)).Duration.TotalSeconds; } catch { }
                    if (d > 0) raw[f] = Math.Round(d * 10) / 10;
                }
            double secs = o.How == "time" ? o.Min * 60 : 0;
            var len = o.Cut == "cut" ? raw.ToDictionary(kv => kv.Key, kv => Math.Min(kv.Value, o.CutMin * 60.0)) : raw;
            var pool = secs > 0 ? files.Where(f => len.TryGetValue(f, out var l) && l <= secs).ToList() : files;
            int tooLong = secs > 0 ? files.Count(f => len.TryGetValue(f, out var l) && l > secs) : 0;
            if (pool.Count == 0) return PickResult.Fail($"No song in “{name}” is {o.Min} min or shorter");
            var inPool = pool.ToHashSet(StringComparer.Ordinal);
            var limit = new Limit(o.How == "count" ? o.N : 0, secs, len);

            List<string> picks;
            if (o.Rep == "fresh")
            {
                // chosen afresh: any song (not the ones that just played, while there are others)
                picks = o.How == "all"
                    ? (o.Order == "name" ? pool.ToList() : Shuffle(pool.ToList()))
                    : PickRotation(pool, new List<string>(), rot.Last, limit, o.Order);
                rot.Last = picks;
            }
            else
            {
                rot.Played = rot.Played.Where(inPool.Contains).ToList();
                if (rot.Played.Count >= pool.Count)
                {
                    if (o.Done == "skip") return PickResult.Fail($"Every song of “{name}” has played — start its round again to play it again", done: true);
                    rot.Played = new List<string>();
                    rot.Round++;
                }
                var playedSet = rot.Played.ToHashSet(StringComparer.Ordinal);
                var unplayed = pool.Where(f => !playedSet.Contains(f)).ToList();
                var lim = o.How == "all" ? new Limit(unplayed.Count, 0, len) : limit;   // all: every song not played yet in this round
                var seen = rot.Seen.ToHashSet(StringComparer.Ordinal);
                var fresh = o.NewSongs == "first" && seen.Count > 0 ? unplayed.Where(f => !seen.Contains(f)).ToList() : new List<string>();
                if (fresh.Count > 0)
                {
                    // songs new to the folder first, then the rest of the round
                    picks = PickRotation(fresh, new List<string>(), new List<string>(), lim, o.Order);
                    double used = picks.Sum(f => len.GetValueOrDefault(f));
                    var more = lim.Secs > 0 ? new Limit(0, lim.Secs - used, len) : new Limit(lim.K - picks.Count, 0, len);
                    if (more.Secs > 0 || more.K > 0)
                    {
                        var rest = PickRotation(pool, rot.Played.Concat(picks).ToList(), rot.Last, more, o.Order).Where(f => !picks.Contains(f)).ToList();
                        double left = more.Secs > 0 ? more.Secs : double.MaxValue;
                        foreach (var f in rest)
                        {
                            if (more.Secs > 0) { double l = len.GetValueOrDefault(f); if (l > left) continue; left -= l; }
                            picks.Add(f);
                        }
                    }
                }
                else if (o.Done == "skip") picks = PickRotation(unplayed, new List<string>(), new List<string>(), lim, o.Order);   // (never into a new round)
                else picks = PickRotation(pool, rot.Played, rot.Last, lim, o.Order);

                if (o.Done == "skip")
                {
                    // the round stays full: the folder is passed over until it is started again
                    rot.Played = rot.Played.Concat(picks).Distinct().ToList();
                    rot.Last = picks;
                }
                else AdvanceRotation(pool, rot, picks);
            }
            rot.Len = raw;
            rot.Seen = files;
            if (count) SetRot(key, rot);
            return new PickResult(true, "", false, picks.Select(f => Full(folder, f)).ToList(), rot.Played.Count, pool.Count, rot.Round, tooLong,
                                  Math.Round(picks.Sum(f => len.GetValueOrDefault(f))));
        }
    }

    /// <summary>How far its round is (the playlist row, the options) — without reading song lengths.</summary>
    public InfoResult Info(string folder, FolderEntryOptions options)
    {
        var o = options.Clean();
        var files = Scan(folder, o.Sub);
        if (files == null) return new InfoResult(false, CategorySource.Is(folder) ? "is not in the database" : "can’t be read now", 0, 0, 1, false);
        lock (_sync)
        {
            var rot = GetRot(Key(folder, o));
            var have = files.ToHashSet(StringComparer.Ordinal);
            int played = rot.Played.Count(have.Contains);
            return new InfoResult(true, "", played, files.Count, rot.Round, o.Rep == "round" && o.Done == "skip" && files.Count > 0 && played >= files.Count);
        }
    }

    /// <summary>A new round: every song of the folder can play again.</summary>
    public void Reset(string folder, FolderEntryOptions options)
    {
        var o = options.Clean();
        lock (_sync)
        {
            var key = Key(folder, o);
            var rot = GetRot(key);
            rot.Played = new List<string>();
            rot.Last = new List<string>();
            rot.Round++;
            SetRot(key, rot);
        }
    }

    // ---------------------------------------------------------------- the rotation (BK's pickRotation / advanceRotation)

    /// <summary>K songs, or (Secs &gt; 0) songs that fit in Secs together (Len: each song's length).</summary>
    private sealed record Limit(int K, double Secs, Dictionary<string, double> Len);

    /// <summary>
    /// The songs for this time: from the songs not played in this round (not the ones that just played first); when they run
    /// out, the first of a new round. By a time: at random any that still fit; by name, in order until the next one does not fit.
    /// </summary>
    private List<string> PickRotation(List<string> files, List<string> played, List<string> last, Limit limit, string order)
    {
        double secs = limit.Secs;
        int k = secs > 0 ? int.MaxValue : Math.Min(Math.Max(1, limit.K), files.Count);
        var playedSet = played.ToHashSet(StringComparer.Ordinal);
        var lastSet = last.ToHashSet(StringComparer.Ordinal);
        var outList = new List<string>();
        double left = secs;
        bool stopped = false;
        bool Full() => secs > 0 ? stopped : outList.Count >= k;
        double L(string f) => limit.Len.TryGetValue(f, out var l) ? l : double.MaxValue;

        void Take(List<string> pool)
        {
            while (!Full() && pool.Count > 0)
            {
                if (secs <= 0)
                {
                    int at = order == "name" ? 0 : _rand.Next(pool.Count);
                    outList.Add(pool[at]);
                    pool.RemoveAt(at);
                    continue;
                }
                if (order == "name")
                {
                    if (!(L(pool[0]) <= left)) { stopped = true; break; }
                    var f = pool[0];
                    pool.RemoveAt(0);
                    outList.Add(f);
                    left -= L(f);
                }
                else
                {
                    var fit = pool.Where(f => L(f) <= left).ToList();
                    if (fit.Count == 0) break;
                    var f = fit[_rand.Next(fit.Count)];
                    pool.Remove(f);
                    outList.Add(f);
                    left -= L(f);
                }
            }
        }

        var unplayed = files.Where(f => !playedSet.Contains(f)).ToList();
        Take(unplayed.Where(f => !lastSet.Contains(f)).ToList());          // (a round that just began: not the songs that just played)
        Take(unplayed.Where(f => lastSet.Contains(f) && !outList.Contains(f)).ToList());
        // a new round only once every song of this one is in (a song never plays twice in a round)
        if (!Full() && unplayed.All(outList.Contains))
        {
            var chosen = outList.ToHashSet(StringComparer.Ordinal);
            var pool = files.Where(f => !chosen.Contains(f)).ToList();
            var fresh = pool.Where(f => !lastSet.Contains(f)).ToList();
            Take(secs > 0 || fresh.Count >= k - outList.Count ? fresh : pool);
        }
        if (outList.Count == 0) Take(files.Where(f => !outList.Contains(f)).ToList());
        return outList;
    }

    /// <summary>After picks: they count as played; when every song of the folder has played, a new round (with the picks that were already from it).</summary>
    private static void AdvanceRotation(List<string> files, Rot rot, List<string> picks)
    {
        var old = rot.Played.ToHashSet(StringComparer.Ordinal);
        var merged = new HashSet<string>(old, StringComparer.Ordinal);
        merged.UnionWith(picks);
        if (files.Count > 0 && files.All(merged.Contains))
        {
            rot.Played = picks.Where(old.Contains).ToList();
            rot.Round++;
        }
        else rot.Played = files.Where(merged.Contains).ToList();
        rot.Last = picks;
    }

    private List<string> Shuffle(List<string> a)
    {
        for (int i = a.Count - 1; i > 0; i--)
        {
            int j = _rand.Next(i + 1);
            (a[i], a[j]) = (a[j], a[i]);
        }
        return a;
    }
}

/// <summary>Compares names as people read them: "2 song" before "10 song"; case does not matter.</summary>
public sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? a, string? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a == null) return -1;
        if (b == null) return 1;
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0');
                var nb = b[sj..j].TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                int c = string.CompareOrdinal(na, nb);
                if (c != 0) return c;
                continue;
            }
            int cc = string.Compare(a[i].ToString(), b[j].ToString(), StringComparison.CurrentCultureIgnoreCase);
            if (cc != 0) return cc;
            i++;
            j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
