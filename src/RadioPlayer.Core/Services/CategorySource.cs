using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>
/// A category of the database used like a folder: a row of the playlist or a line of a schedule that plays some of its songs in turn.
/// It is written where a folder's path stands, as "database:12:0:1:Telugu › Old" (number, kind, list, name). The name is looked for first —
/// it is also right on another computer with the same categories — then the number, which stays when the category gets another name.
/// </summary>
public static class CategorySource
{
    public const string Prefix = "database:";

    /// <summary>Finds the songs of a category (null: there is no such category). The app sets it: <see cref="LibraryService.SongsOfCategory"/>.</summary>
    public static Func<string, IReadOnlyList<string>?>? Songs { get; set; }

    public static bool Is(string? path) => path != null && path.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Make(Category c, CategoryTree tree) => $"{Prefix}{c.Id}:{(int)c.Kind}:{c.List}:{tree.PathOf(c.Id)}";

    /// <summary>What a source says; null: not one.</summary>
    public static (int Id, TrackKind Kind, int List, string Name)? Parse(string? path)
    {
        if (!Is(path)) return null;
        var p = path![Prefix.Length..].Split(':', 4);
        return p.Length == 4 && int.TryParse(p[0], out int id) && int.TryParse(p[1], out int kind) && Enum.IsDefined((TrackKind)kind) && int.TryParse(p[2], out int list) && p[3].Length > 0
            ? (id, (TrackKind)kind, list, p[3]) : null;
    }

    /// <summary>The category a source means now, or null.</summary>
    public static Category? Find(string? path, CategoryTree tree)
    {
        if (Parse(path) is not { } s) return null;
        var byId = tree.Get(s.Id) is { } c && c.Kind == s.Kind && c.List == s.List ? c : null;
        if (byId != null && tree.PathOf(byId.Id) == s.Name) return byId;
        return tree.Rows.FirstOrDefault(r => r.Category.Kind == s.Kind && r.Category.List == s.List && string.Equals(r.Path, s.Name, StringComparison.OrdinalIgnoreCase))?.Category ?? byId;
    }

    /// <summary>The name of a source: the category's whole name, or a folder's own name.</summary>
    public static string NameOf(string path) => Parse(path) is { } s ? s.Name : LibraryFolderTree.NameOf(path);

    /// <summary>"category" or "folder", for the texts.</summary>
    public static string Word(string? path) => Is(path) ? "category" : "folder";
}
