using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>
/// A song a schedule is going to play: its key (what "Skip" keeps; "" = not known yet, <paramref name="Title"/> says it in words),
/// the line of the running order it comes from, and (a folder's) its path in the folder.
/// </summary>
public sealed record PlannedSong(string Key, string Title, ScheduleSong? Line, string Rel)
{
    public bool IsKnown => Key.Length > 0;
    public bool FromFolder => Rel.Length > 0;
}

/// <summary>
/// What a time of a schedule plays, song by song, from its running order: every line (in their order, or all their songs shuffled), or
/// one line each time (in turn, or at random). Coming up shows it, and the time plays the same. Pure: it reads the schedule only.
/// </summary>
public static class SchedulePlan
{
    /// <summary>The whole path of a song of a folder line (<paramref name="rel"/>: its path in the folder, with "/").</summary>
    public static string FullPath(ScheduleSong line, string rel) => Path.Combine(line.Path, rel.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The path in a key (a song that is there a second time has its number behind it).</summary>
    public static string PathOf(string key) => key.IndexOf('\t') is >= 0 and var i ? key[..i] : key;

    /// <summary>
    /// The songs of the next time (<paramref name="ahead"/> = 0), or of the time after it (1, 2…): a folder's songs are chosen for the
    /// next time only, so later its line stands there in words.
    /// </summary>
    public static IReadOnlyList<PlannedSong> Songs(ScheduledEvent ev, int ahead = 0)
    {
        var list = new List<PlannedSong>();
        if (ev.Source == ScheduleSource.Stop || ev.Songs.Count == 0) return list;
        if (ev.Mix == ScheduleMix.Random && ahead > 0 && ev.Songs.Count > 1)
        {
            list.Add(new PlannedSong("", $"one of its {ev.Songs.Count} lines, at random", null, ""));
            return list;
        }
        IEnumerable<ScheduleSong> lines = ev.OnePerTime ? new[] { ev.Songs[(Math.Max(0, ev.NextLine) + ahead) % ev.Songs.Count] } : ev.Songs;

        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string Key(string path)
        {
            int n = seen[path] = seen.GetValueOrDefault(path) + 1;
            return n == 1 ? path : $"{path}\t{n}";
        }
        foreach (var line in lines)
        {
            if (line.Turn is not { } turn) list.Add(new PlannedSong(Key(line.From ?? line.Path), line.Title, line, ""));
            else if (ahead > 0 || turn.Rot is not { Next.Count: > 0 }) list.Add(new PlannedSong("", LineWords(line), line, ""));
            else foreach (var rel in turn.Rot.Next) list.Add(new PlannedSong(Key(FullPath(line, rel)), ScheduledEvent.SongName(rel), line, rel));
        }
        if (ev.Mix == ScheduleMix.Shuffle && ahead == 0)
        {
            var rand = new Random(ev.Seed);
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = rand.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }
        return list;
    }

    /// <summary>After a time: the line that plays next, or the next order of the songs.</summary>
    public static void Advance(ScheduledEvent ev, Random rand)
    {
        int n = ev.Songs.Count;
        if (ev.Mix == ScheduleMix.Shuffle) ev.Seed = rand.Next();
        else if (n < 2) ev.NextLine = 0;
        else if (ev.Mix == ScheduleMix.Turn) ev.NextLine = (ev.NextLine + 1) % n;
        else if (ev.Mix == ScheduleMix.Random)
        {
            int next = rand.Next(n - 1);                 // (not the same line twice in a row)
            ev.NextLine = next >= ev.NextLine ? next + 1 : next;
        }
    }

    // ---------------------------------------------------------------- words

    /// <summary>A line in words: "Station jingle", "2 songs from “Telugu”".</summary>
    public static string LineWords(ScheduleSong line) => line.Turn is { } t ? $"{t.HowMany} from “{line.Title}”" : line.Title;

    /// <summary>"3 songs", "2 songs from the folder", "3 lines, shuffled" (Coming up).</summary>
    public static string CountWords(ScheduledEvent ev)
    {
        int n = ev.Songs.Count;
        if (ev.Source == ScheduleSource.Stop) return "";
        if (n == 1 && ev.Songs[0].Turn is { } only) return $"{only.HowMany} from the {CategorySource.Word(ev.Songs[0].Path)}";
        string what = ev.HasFolders ? "line" : "song";
        return $"{n} {what}{(n == 1 ? "" : "s")}{(n > 1 ? MixWords(ev.Mix) : "")}";
    }

    /// <summary>"" (all in order), ", shuffled", ", one each time in turn", ", one each time at random".</summary>
    public static string MixWords(ScheduleMix mix) => mix switch
    {
        ScheduleMix.Shuffle => ", shuffled",
        ScheduleMix.Turn => ", one each time in turn",
        ScheduleMix.Random => ", one each time at random",
        _ => ""
    };
}
