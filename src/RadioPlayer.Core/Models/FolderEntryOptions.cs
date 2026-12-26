using System.Text.Json;

namespace RadioPlayer.Core.Models;

/// <summary>
/// How a folder in the playlist plays when its turn comes (as BK Audio Player's "folder in the queue"). The names and values
/// are BK's, so a playlist with folders moves between the two players.
/// </summary>
public sealed class FolderEntryOptions
{
    /// <summary>"count" (<see cref="N"/> songs), "time" (as many whole songs as fit in <see cref="Min"/> minutes) or "all".</summary>
    public string How { get; set; } = "count";
    public int N { get; set; } = 4;
    public int Min { get; set; } = 10;
    /// <summary>"whole" (each song plays to its end) or "cut" (each song plays at most <see cref="CutMin"/> minutes).</summary>
    public string Cut { get; set; } = "whole";
    public int CutMin { get; set; } = 3;
    /// <summary>"random" or "name" (1, 2, 3…).</summary>
    public string Order { get; set; } = "random";
    /// <summary>"round": a song plays again only once every song of the folder has played; "fresh": chosen afresh each time.</summary>
    public string Rep { get; set; } = "round";
    /// <summary>Songs added to the folder later: "join" in, or play "first".</summary>
    public string NewSongs { get; set; } = "join";
    /// <summary>When every song has played: "again" (a new round) or "skip" (the folder is passed over until its round starts again).</summary>
    public string Done { get; set; } = "again";
    /// <summary>After the folder's songs: "next" (the playlist goes on), "again" (this folder again) or "stop".</summary>
    public string Then { get; set; } = "next";
    /// <summary>With its subfolders.</summary>
    public bool Sub { get; set; } = true;

    public const int NMax = 200, MinMax = 600;

    public FolderEntryOptions Copy() => (FolderEntryOptions)MemberwiseClone();

    /// <summary>The same options with every value inside what it may be (a hand-edited or older file).</summary>
    public FolderEntryOptions Clean()
    {
        static string One(string? v, string[] ok) => v != null && ok.Contains(v) ? v : ok[0];
        return new FolderEntryOptions
        {
            How = One(How, new[] { "count", "time", "all" }),
            N = Math.Clamp(N < 1 ? 4 : N, 1, NMax),
            Min = Math.Clamp(Min < 1 ? 10 : Min, 1, MinMax),
            Cut = One(Cut, new[] { "whole", "cut" }),
            CutMin = Math.Clamp(CutMin < 1 ? 3 : CutMin, 1, MinMax),
            Order = One(Order, new[] { "random", "name" }),
            Rep = One(Rep, new[] { "round", "fresh" }),
            NewSongs = One(NewSongs, new[] { "join", "first" }),
            Done = One(Done, new[] { "again", "skip" }),
            Then = One(Then, new[] { "next", "again", "stop" }),
            Sub = Sub,
        };
    }

    public bool SameAs(FolderEntryOptions o)
        => How == o.How && N == o.N && Min == o.Min && Cut == o.Cut && CutMin == o.CutMin && Order == o.Order && Rep == o.Rep
           && NewSongs == o.NewSongs && Done == o.Done && Then == o.Then && Sub == o.Sub;

    /// <summary>"4 songs at random", "10 min of songs by name, each at most 3 min, no subfolders"… (the playlist row).</summary>
    public string Words()
    {
        string how = How == "all" ? "all songs" : How == "time" ? $"{Min} min of songs" : $"{N} song{(N == 1 ? "" : "s")}";
        return $"{how} {(Order == "name" ? "by name" : "at random")}{(Cut == "cut" ? $", each at most {CutMin} min" : "")}"
               + $"{(Rep == "fresh" ? ", may repeat" : "")}{(!Sub ? ", no subfolders" : "")}";
    }

    /// <summary>What happens when its turn comes, in full (the options form).</summary>
    public string Note()
    {
        string how = How == "all"
            ? (Rep == "round" ? "all its songs not played yet in this round play" : "all its songs play")
            : How == "time"
                ? (Cut == "cut"
                    ? $"as many songs as fit in {Min} min play (each counts as at most {CutMin} min{(Order == "name" ? "; by name it stops before a song that would go over" : "")})"
                    : $"as many whole songs as fit in {Min} min play (none is cut off; songs longer than {Min} min are left out{(Order == "name" ? "; by name it stops before a song that would go over, so it is often a little less" : "")})")
                : N == 1 ? "1 song plays" : $"{N} songs play";
        return $"When its turn comes, {how}, {(Order == "name" ? "in name order (going on from where it stopped last time)" : "chosen at random")}. "
               + (Rep == "round"
                   ? $"A song plays again only once every song of the folder has played (remembered, also after a restart){(NewSongs == "first" ? "; songs added to the folder play first" : "")}. "
                     + $"When every song has played: {(Done == "skip" ? "the folder is passed over until you start its round again" : "a new round starts")}. "
                   : "Any song may come again. ")
               + (Cut == "cut" ? $"Each song plays at most {CutMin} min, then fades out to the next (a shorter one plays to its end). " : "")
               + Then switch
               {
                   "again" => "Then this folder plays again (it never moves on by itself).",
                   "stop" => "Then the music stops.",
                   _ => "Then the playlist goes on.",
               };
    }
}

/// <summary>
/// A folder in a playlist file: one line, "bkfolder:" + {"p": the folder, "o": its own options} (none: the defaults of
/// Settings) — BK Audio Player's line, so playlists with folders open in either player.
/// </summary>
public static class FolderLine
{
    public const string Prefix = "bkfolder:";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static bool IsLine(string? s) => s != null && s.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Make(string folder, FolderEntryOptions? options)
        => Prefix + (options == null
            ? JsonSerializer.Serialize(new { p = folder }, Json)
            : JsonSerializer.Serialize(new { p = folder, o = options.Clean() }, Json));

    /// <summary>The folder and its own options (null: not a folder line, or not a whole path).</summary>
    public static (string Folder, FolderEntryOptions? Options)? Parse(string line)
    {
        if (!IsLine(line)) return null;
        try
        {
            using var doc = JsonDocument.Parse(line[Prefix.Length..]);
            if (!doc.RootElement.TryGetProperty("p", out var p) || p.GetString() is not { } folder) return null;
            if (Services.CategorySource.Is(folder) ? Services.CategorySource.Parse(folder) == null : !Path.IsPathRooted(folder)) return null;
            FolderEntryOptions? o = null;
            if (doc.RootElement.TryGetProperty("o", out var oe) && oe.ValueKind == JsonValueKind.Object)
                o = oe.Deserialize<FolderEntryOptions>(Json)?.Clean();
            return (folder, o);
        }
        catch { return null; }
    }
}
