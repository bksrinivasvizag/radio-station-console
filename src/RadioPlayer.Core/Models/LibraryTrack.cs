using System.Text.Json;

namespace RadioPlayer.Core.Models;

/// <summary>What a library file is used for. Each kind has its own categories.</summary>
public enum TrackKind
{
    Song = 0,
    Jingle = 1,
    Sweeper = 2,
    VoiceTrack = 3
}

/// <summary>Stops a track from being scheduled at certain days and hours (e.g. a morning prayer only before 9).</summary>
public sealed class TimeBlock
{
    public DayFlags Days { get; set; } = DayFlags.All;
    /// <summary>First blocked hour (0–23).</summary>
    public int FromHour { get; set; }
    /// <summary>Hour at which the block ends (exclusive, 1–24). If smaller than <see cref="FromHour"/> the block wraps past midnight.</summary>
    public int ToHour { get; set; } = 24;

    public bool Covers(DateTime when)
    {
        var flag = (DayFlags)(1 << (((int)when.DayOfWeek + 6) % 7));   // Monday = bit 0
        if (!Days.HasFlag(flag)) return false;
        int h = when.Hour;
        return FromHour <= ToHour ? h >= FromHour && h < ToHour : h >= FromHour || h < ToHour;
    }

    public override string ToString() => $"{Days} {FromHour:00}:00–{ToHour:00}:00";
}

/// <summary>
/// A category value ("Hindi", "Festival", "Station ID"). Songs have four lists of them (Type, Language, Mood, Voice by default);
/// jingles, sweepers and voice tracks have one list per kind. A track can carry values from every list.
/// </summary>
public sealed class Category
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public TrackKind Kind { get; set; }
    public string Color { get; set; } = "";
    /// <summary>Which list the value belongs to: 1–4 for songs, always 1 for the other kinds.</summary>
    public int List { get; set; } = 1;
    /// <summary>The category this one is a subcategory of; 0 = a main category.</summary>
    public int ParentId { get; set; }
    /// <summary>Position among the categories beside it.</summary>
    public int Order { get; set; }
    /// <summary>The value the import wizard offers first for new tracks.</summary>
    public bool IsDefault { get; set; }
    public override string ToString() => Name;
}

/// <summary>
/// A folder that fills a category: files that appear in it later get the category too. <paramref name="Levels"/> = how many levels of
/// the folders under it become subcategories (0 = none: all its files go into the category itself).
/// </summary>
public sealed record CategoryFolder(string Folder, int CategoryId, int Levels)
{
    public const int AllLevels = 99;
}

/// <summary>One of the four song lists: its name and how many values one track may have from it.</summary>
public sealed class CategoryList
{
    public const int Count = 4;
    public int List { get; set; }
    public string Name { get; set; } = "";
    /// <summary>1 = one per track; more = that many.</summary>
    public int MaxPerTrack { get; set; } = 1;
    public override string ToString() => Name;

    public static string DefaultName(int list) => list switch { 1 => "Type", 2 => "Language", 3 => "Mood", _ => "Voice" };
}

/// <summary>A category of a track as it is shown: its name, colour and list.</summary>
public sealed record CategoryTag(int Id, string Name, string Color, int List);

/// <summary>A track in the music library: tags plus everything the auto scheduler needs to know about it.</summary>
public sealed class LibraryTrack : TrackInfo
{
    public TrackKind Kind { get; set; }
    /// <summary>The main category (the first Type of a song, else its first category). 0 = not categorised.</summary>
    public int CategoryId { get; set; }
    public string CategoryName { get; set; } = "";
    /// <summary>Every category of the track, from all lists.</summary>
    public List<int> CategoryIds { get; set; } = new();
    /// <summary>Name, colour and list of each category (filled when the track is read from the library).</summary>
    public List<CategoryTag> Tags { get; set; } = new();
    /// <summary>Disabled ("frozen") tracks are never picked by the auto scheduler, and are greyed in the Library.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Off = AUTO and the clocks never pick it; it can still be played by hand.</summary>
    public bool AutoPick { get; set; } = true;
    public bool Bookmarked { get; set; }
    /// <summary>Least repetition: block this track for this many hours + days after it plays. Both 0 = automatic.</summary>
    public int RepeatHours { get; set; }
    public int RepeatDays { get; set; }
    /// <summary>Only schedulable between these dates (null = no limit).</summary>
    public DateTime? AvailableFrom { get; set; }
    public DateTime? AvailableTo { get; set; }
    public List<TimeBlock> Blocks { get; set; } = new();
    public string Comment { get; set; } = "";
    public int PlayCount { get; set; }
    public DateTime? LastPlayed { get; set; }
    public DateTime Added { get; set; }
    /// <summary>Random order key; candidates with equal last-played times are taken in this order.</summary>
    public double ShuffleKey { get; set; }

    public bool IsAvailableOn(DateTime when)
        => (AvailableFrom == null || when.Date >= AvailableFrom.Value.Date)
        && (AvailableTo == null || when.Date <= AvailableTo.Value.Date);

    public bool IsBlockedAt(DateTime when) => Blocks.Any(b => b.Covers(when));

    /// <summary>Played this many minutes ago or less = shown red in the Library. 0 = off.</summary>
    public static int RecentMinutes { get; set; } = 60;
    public bool PlayedRecently => RecentMinutes > 0 && LastPlayed is { } lp && DateTime.Now - lp < TimeSpan.FromMinutes(RecentMinutes) && lp <= DateTime.Now.AddMinutes(1);

    public IReadOnlyList<CategoryTag> TagsOf(int list) => Tags.Where(t => t.List == list).ToList();
    public string ListText(int list) => string.Join(", ", Tags.Where(t => t.List == list).Select(t => t.Name));
    public IReadOnlyList<CategoryTag> List1Tags => TagsOf(1);
    public string List1Text => ListText(1);
    public string List2Text => ListText(2);
    public string List3Text => ListText(3);
    public string List4Text => ListText(4);
    /// <summary>Colour of the row's dot ("Colour rows by"), set by the Library tab. "" = none.</summary>
    public string RowColor { get; set; } = "";

    /// <summary>The same track counted as another kind (a clock line for jingles that takes its files from a folder).</summary>
    public LibraryTrack As(TrackKind kind)
    {
        var t = (LibraryTrack)MemberwiseClone();
        t.Kind = kind;
        return t;
    }

    public static string SerializeBlocks(IEnumerable<TimeBlock> blocks)
        => JsonSerializer.Serialize(blocks.ToList());

    public static List<TimeBlock> ParseBlocks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<List<TimeBlock>>(json) ?? new(); }
        catch { return new(); }
    }
}

/// <summary>Changes applied to many tracks at once. Null = leave as it is.</summary>
public sealed class TrackPatch
{
    public TrackKind? Kind { get; set; }
    /// <summary>Replaces every category of the track with this one (0 = none).</summary>
    public int? CategoryId { get; set; }
    /// <summary>Replaces the values of these lists (list number → its new values; an empty list clears it).</summary>
    public Dictionary<int, List<int>>? SetLists { get; set; }
    /// <summary>Adds these categories and keeps the ones the track has.</summary>
    public List<int>? AddCategories { get; set; }
    public bool? AutoPick { get; set; }
    public bool? Enabled { get; set; }
    public bool? Bookmarked { get; set; }
    public int? RepeatHours { get; set; }
    public int? RepeatDays { get; set; }
}

public sealed class LibraryQuery
{
    public string? Text { get; set; }
    public TrackKind? Kind { get; set; }
    /// <summary>null = any category; 0 = only tracks without any category; else tracks that have this category or one of its subcategories.</summary>
    public int? CategoryId { get; set; }
    /// <summary>List number → the category (or a subcategory of it) the track must have from it (0 = tracks with nothing from that list).</summary>
    public Dictionary<int, int>? Lists { get; set; }
    public bool OnlyBookmarked { get; set; }
    public bool IncludeDisabled { get; set; } = true;
    /// <summary>Leave out tracks that are inside these folders (or their subfolders).</summary>
    public IReadOnlyList<string>? ExcludeFolders { get; set; }
    /// <summary>Only tracks inside this folder (or its subfolders). Null = anywhere.</summary>
    public string? InFolder { get; set; }
    public int Limit { get; set; } = 2000;
}

public enum CategorizeBy
{
    /// <summary>Every new track gets the chosen category.</summary>
    Fixed,
    /// <summary>Category = name of the first sub-folder under the scanned folder.</summary>
    SubfolderName,
    /// <summary>Category = the genre tag of the file.</summary>
    GenreTag,
    /// <summary>Nothing from this list.</summary>
    Leave
}

/// <summary>How the import sets one list for the new tracks.</summary>
public sealed class ListImport
{
    public CategorizeBy By { get; set; } = CategorizeBy.Leave;
    /// <summary>The value for <see cref="CategorizeBy.Fixed"/> (0 = none).</summary>
    public int CategoryId { get; set; }
    /// <summary>A subfolder or genre name that is not a value yet becomes one; off = such tracks stay empty in this list.</summary>
    public bool AddNewValues { get; set; } = true;
}

public sealed class ImportOptions
{
    public TrackKind Kind { get; set; } = TrackKind.Song;
    public int CategoryId { get; set; }
    public CategorizeBy By { get; set; } = CategorizeBy.Fixed;
    /// <summary>One choice per list (list number → choice). When set it is used instead of <see cref="CategoryId"/> and <see cref="By"/>.</summary>
    public Dictionary<int, ListImport>? Lists { get; set; }
    /// <summary>New tracks may be picked by AUTO and the clocks.</summary>
    public bool AutoPick { get; set; } = true;
    /// <summary>Bookmark the new tracks.</summary>
    public bool Bookmark { get; set; }
    /// <summary>Leave tracks that are already in the library exactly as they are (no tag refresh).</summary>
    public bool SkipKnown { get; set; }
    /// <summary>Only these files (null = every audio file of the folders).</summary>
    public IReadOnlyCollection<string>? OnlyFiles { get; set; }
    /// <summary>Told (on the scan's thread) which audio files a folder holds, before their tags are read, which can take long.</summary>
    public Action<string, IReadOnlyCollection<string>>? Listed { get; set; }
}

public enum MatchMode
{
    /// <summary>Any value of the list, or none.</summary>
    Any,
    /// <summary>The track has at least one of the values.</summary>
    OneOf,
    /// <summary>The track has none of the values.</summary>
    Not
}

/// <summary>What a clock line asks of one list.</summary>
public sealed class ListMatch
{
    public int List { get; set; } = 1;
    public MatchMode Mode { get; set; }
    public List<int> Ids { get; set; } = new();

    public bool Matches(IReadOnlyCollection<int> cats) => Mode switch
    {
        MatchMode.OneOf when Ids.Count > 0 => Ids.Any(cats.Contains),
        MatchMode.Not when Ids.Count > 0 => !Ids.Any(cats.Contains),
        _ => true
    };
}

/// <summary>
/// "A song from the database or a folder": one condition per category list and one for the folder the file is in, all of which must hold.
/// </summary>
public sealed class CategoryMatch
{
    public List<ListMatch> Lists { get; set; } = new();
    /// <summary>What the line asks of the file's folder.</summary>
    public MatchMode FolderMode { get; set; }
    /// <summary>Folders, each with everything under it.</summary>
    public List<string> Folders { get; set; } = new();

    /// <summary>The line takes its files from chosen folders.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FromFolders => FolderMode == MatchMode.OneOf && Folders.Count > 0;

    /// <param name="cats">The track's categories with every category above them (<see cref="Services.CategoryTree.WithAbove"/>).</param>
    /// <param name="path">The track's file.</param>
    public bool Matches(IReadOnlyCollection<int> cats, string path) => Lists.All(l => l.Matches(cats)) && FolderMode switch
    {
        MatchMode.OneOf when Folders.Count > 0 => Folders.Any(f => IsIn(f, path)),
        MatchMode.Not when Folders.Count > 0 => !Folders.Any(f => IsIn(f, path)),
        _ => true
    };

    /// <summary>True when the file is in the folder or in a folder under it.</summary>
    public static bool IsIn(string folder, string path)
    {
        folder = folder.TrimEnd('\\', '/');
        return path.Length > folder.Length && path[folder.Length] is '\\' or '/' && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
    }

    public ListMatch For(int list)
    {
        var m = Lists.FirstOrDefault(l => l.List == list);
        if (m == null) Lists.Add(m = new ListMatch { List = list });
        return m;
    }

    public bool IsAny => Lists.All(l => l.Mode == MatchMode.Any || l.Ids.Count == 0) && (FolderMode == MatchMode.Any || Folders.Count == 0);

    public CategoryMatch Copy() => new()
    {
        Lists = Lists.Select(l => new ListMatch { List = l.List, Mode = l.Mode, Ids = l.Ids.ToList() }).ToList(),
        FolderMode = FolderMode,
        Folders = Folders.ToList()
    };

    /// <summary>A match that asks for one category (as the old "track from a category" lines did).</summary>
    public static CategoryMatch Of(int list, int categoryId)
    {
        var m = new CategoryMatch();
        if (categoryId != 0) m.Lists.Add(new ListMatch { List = list, Mode = MatchMode.OneOf, Ids = { categoryId } });
        return m;
    }
}

public sealed record CategoryStats(int CategoryId, TrackKind Kind, int Count, double TotalSeconds);

public sealed record PlayRecord(string Path, string Artist, DateTime PlayedAt);
