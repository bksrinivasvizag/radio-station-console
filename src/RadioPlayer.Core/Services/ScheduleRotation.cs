using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>
/// "Songs from a folder, in turn" (BK Audio Player's scheduler rotation): each time some songs of the folder — a number, or as many
/// whole songs as fit in some minutes; at random or by name — and no song plays again until every song of the folder (and its
/// subfolders) has played. The next songs are chosen ahead (Coming up shows them and can swap one); they count as played when their
/// time comes. Pure: the folder's songs are given (paths relative to the folder, with "/").
/// </summary>
public static class ScheduleRotation
{
    /// <summary>K songs, or (Secs &gt; 0) songs that fit in Secs together (Len: each song's length in seconds).</summary>
    public sealed record Limit(int K, double Secs, IReadOnlyDictionary<string, double> Len)
    {
        public static Limit Of(ScheduledEvent ev, IReadOnlyDictionary<string, double> len)
            => ev.Limit == "time" ? new Limit(0, Math.Clamp(ev.Minutes, 1, ScheduledEvent.MinutesMax) * 60.0, len)
                                  : new Limit(Math.Clamp(ev.PerRun, 1, ScheduledEvent.PerRunMax), 0, len);
    }

    /// <summary>
    /// The songs for the next time: from the songs not played in this round (not the ones that just played first); when they run out,
    /// the first of a new round. By a time: at random any that still fit; by name, in order until the next one does not fit.
    /// <paramref name="exclude"/>: not these ("play another song").
    /// </summary>
    public static List<string> Pick(IReadOnlyList<string> files, ScheduleRot rot, Limit limit, string order, Random rand, IEnumerable<string>? exclude = null)
    {
        double secs = limit.Secs;
        int k = secs > 0 ? int.MaxValue : Math.Min(Math.Max(1, limit.K), files.Count);
        var played = rot.Played.ToHashSet(StringComparer.Ordinal);
        var ex = (exclude ?? Array.Empty<string>()).ToHashSet(StringComparer.Ordinal);
        var last = rot.Last.ToHashSet(StringComparer.Ordinal);
        var outList = new List<string>();
        double left = secs;
        bool stopped = false;
        bool Full() => secs > 0 ? stopped : outList.Count >= k;
        double L(string f) => limit.Len.TryGetValue(f, out var l) && l > 0 ? l : double.MaxValue;

        void Take(List<string> pool)
        {
            while (!Full() && pool.Count > 0)
            {
                if (secs <= 0)
                {
                    int at = order == "name" ? 0 : rand.Next(pool.Count);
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
                    var f = fit[rand.Next(fit.Count)];
                    pool.Remove(f);
                    outList.Add(f);
                    left -= L(f);
                }
            }
        }

        var unplayed = files.Where(f => !played.Contains(f) && !ex.Contains(f)).ToList();
        Take(unplayed.Where(f => !last.Contains(f)).ToList());             // (a round that just began: not the songs that just played)
        Take(unplayed.Where(f => last.Contains(f) && !outList.Contains(f)).ToList());
        // a new round only once every song of this one is in (a song never plays twice in a round)
        if (!Full() && unplayed.All(outList.Contains))
        {
            var chosen = outList.ToHashSet(StringComparer.Ordinal);
            var pool = files.Where(f => !chosen.Contains(f) && !ex.Contains(f)).ToList();
            var fresh = pool.Where(f => !last.Contains(f)).ToList();
            Take(secs > 0 || fresh.Count >= k - outList.Count ? fresh : pool);
        }
        if (outList.Count == 0 || (secs <= 0 && outList.Count < k)) Take(files.Where(f => !outList.Contains(f)).ToList());   // (only when exclude leaves too few)
        return outList;
    }

    /// <summary>Are the next songs still right? (All still in the folder, as many as wanted / fitting in the time; a played one only once the round has no unplayed song left out of them.)</summary>
    public static bool NextValid(IReadOnlyList<string> files, ScheduleRot rot, Limit limit)
    {
        var next = rot.Next;
        var have = files.ToHashSet(StringComparer.Ordinal);
        var played = rot.Played.ToHashSet(StringComparer.Ordinal);
        if (next.Count == 0 || next.Distinct().Count() != next.Count || !next.All(have.Contains)) return false;
        if (limit.Secs > 0)
        {
            if (next.Sum(f => limit.Len.TryGetValue(f, out var l) && l > 0 ? l : double.MaxValue / 1e6) > limit.Secs) return false;
        }
        else if (next.Count != Math.Min(limit.K, files.Count)) return false;
        if (next.Any(played.Contains)) return files.All(f => played.Contains(f) || next.Contains(f));
        return true;
    }

    /// <summary>After picks: they count as played; when every song of the folder has played, a new round (with the picks that were already from it).</summary>
    public static void Advance(IReadOnlyList<string> files, ScheduleRot rot, IReadOnlyList<string> picks)
    {
        var old = rot.Played.ToHashSet(StringComparer.Ordinal);
        var merged = new HashSet<string>(old, StringComparer.Ordinal);
        merged.UnionWith(picks);
        if (files.Count > 0 && files.All(merged.Contains))
        {
            rot.Played = picks.Where(old.Contains).ToList();
            rot.Round = Math.Max(1, rot.Round) + 1;
        }
        else rot.Played = files.Where(merged.Contains).ToList();
        rot.Last = picks.ToList();
    }

    /// <summary>
    /// The folder read again: songs added or taken out, the next songs chosen when needed. <paramref name="another"/>: other songs for the
    /// next time. <paramref name="len"/>: the lengths known (only used with "minutes"; songs not measured yet are left out).
    /// Returns the songs that can play (the pool).
    /// </summary>
    public static List<string> Refresh(ScheduledEvent ev, IReadOnlyList<string> files, IReadOnlyDictionary<string, double> len, Random rand, bool another = false)
    {
        var rot = ev.Rot ??= new ScheduleRot();
        var limit = Limit.Of(ev, len);
        rot.Len = len.Where(kv => kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        var pool = limit.Secs > 0 ? files.Where(f => len.TryGetValue(f, out var l) && l > 0 && l <= limit.Secs).ToList() : files.ToList();
        var inPool = pool.ToHashSet(StringComparer.Ordinal);
        rot.Played = rot.Played.Where(inPool.Contains).ToList();
        rot.Total = pool.Count;
        rot.Long = limit.Secs > 0 ? files.Count(f => len.TryGetValue(f, out var l) && l > limit.Secs) : 0;
        if (pool.Count > 0 && rot.Played.Count >= pool.Count)
        {
            rot.Played = new();
            rot.Round = Math.Max(1, rot.Round) + 1;
        }
        if (pool.Count == 0) rot.Next = new();
        else if (another) rot.Next = Pick(pool, rot, limit, ev.Order, rand, rot.Next);
        else if (!NextValid(pool, rot, limit)) rot.Next = Pick(pool, rot, limit, ev.Order, rand);
        return pool;
    }

    /// <summary>
    /// One of the next songs swapped for another (with a time: as many as fit in its place). Not the song itself, nor the other next songs;
    /// by name the next songs stay in name order. Returns the songs put in, or an empty list (none fits / no other song).
    /// </summary>
    public static List<string> Swap(ScheduledEvent ev, IReadOnlyList<string> pool, string song, Random rand)
    {
        var rot = ev.Rot ??= new ScheduleRot();
        var next = rot.Next;
        int at = next.IndexOf(song);
        if (at < 0) return new();
        var others = next.Where(f => f != song).ToList();
        var full = Limit.Of(ev, rot.Len);
        var limit = full.Secs > 0 ? new Limit(0, full.Secs - others.Sum(f => rot.Len.GetValueOrDefault(f)), rot.Len) : new Limit(1, 0, rot.Len);
        var candidates = pool.Where(f => f != song && !others.Contains(f)).ToList();
        var put = candidates.Count > 0 && (full.Secs <= 0 || limit.Secs > 0) ? Pick(candidates, rot, limit, ev.Order, rand) : new List<string>();
        put = put.Where(f => f != song && !others.Contains(f)).ToList();
        if (put.Count == 0) return put;
        var nn = next.Take(at).Concat(put).Concat(next.Skip(at + 1)).ToList();
        if (ev.Order == "name")
        {
            var pos = pool.Select((f, i) => (f, i)).ToDictionary(x => x.f, x => x.i, StringComparer.Ordinal);
            nn = nn.OrderBy(f => pos.GetValueOrDefault(f, int.MaxValue)).ToList();
        }
        rot.Next = nn;
        return put;
    }
}
