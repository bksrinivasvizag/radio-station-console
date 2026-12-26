using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>A row of a tree to choose from: a category or a folder of the library.</summary>
/// <param name="Id">The category's number, or the folder's full path.</param>
/// <param name="Path">The whole name ("Telugu › Old"), for the search.</param>
/// <param name="Count">How many tracks it holds, with everything under it.</param>
public sealed record TreeRow(string Id, string Name, string Path, int Depth, bool HasChildren, int Count)
{
    /// <summary>The colour of a category's dot; null for a folder.</summary>
    public string? Color { get; init; }
    public string Tip { get; init; } = "";
}

/// <summary>A row as it is drawn now.</summary>
/// <param name="ByParent">Ticked because a row above it is ticked: it cannot be taken off by itself.</param>
public sealed record TreeLine(TreeRow Row, string Text, int Depth, bool HasArrow, bool IsOpen, bool Ticked, bool ByParent);

/// <summary>What a tree on the screen shows: which rows are open, which are ticked and what is searched for. Both apps draw it.</summary>
public sealed class TreeModel
{
    /// <summary>No more rows than this are drawn for a search; the search is to be made narrower.</summary>
    public const int Most = 400;

    public IReadOnlyList<TreeRow> Rows { get; private set; } = Array.Empty<TreeRow>();
    public HashSet<string> Open { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Ticked { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string Filter { get; set; } = "";

    /// <summary>The rows in tree order: each row is followed by the rows under it.</summary>
    public void Set(IReadOnlyList<TreeRow> rows) => Rows = rows;

    /// <summary>The rows to draw, and how many a search left out because there are too many.</summary>
    public (IReadOnlyList<TreeLine> Lines, int More) Visible()
    {
        var words = Filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<TreeLine>();
        int closed = int.MaxValue, tickedAt = int.MaxValue, more = 0;
        foreach (var r in Rows)
        {
            if (r.Depth <= tickedAt) tickedAt = int.MaxValue;
            bool byParent = tickedAt != int.MaxValue, ticked = byParent || Ticked.Contains(r.Id);
            if (ticked && !byParent) tickedAt = r.Depth;
            if (words.Length > 0)
            {
                if (!words.All(w => r.Path.Contains(w, StringComparison.CurrentCultureIgnoreCase))) continue;
                if (lines.Count >= Most) more++;
                else lines.Add(new TreeLine(r, r.Path, 0, false, false, ticked, byParent));
                continue;
            }
            if (r.Depth > closed) continue;
            bool open = r.HasChildren && Open.Contains(r.Id);
            closed = r.HasChildren && !open ? r.Depth : int.MaxValue;
            lines.Add(new TreeLine(r, r.Name, r.Depth, r.HasChildren, open, ticked, byParent));
        }
        return (lines, more);
    }

    public void SetOpen(string id, bool open)
    {
        if (open) Open.Add(id); else Open.Remove(id);
    }

    public void Tick(string id, bool on)
    {
        if (on) Ticked.Add(id); else Ticked.Remove(id);
    }

    /// <summary>Opens the rows above a row, so that it shows.</summary>
    public void Reveal(string id)
    {
        int at = -1;
        for (int i = 0; i < Rows.Count && at < 0; i++) if (string.Equals(Rows[i].Id, id, StringComparison.OrdinalIgnoreCase)) at = i;
        if (at < 0) return;
        for (int i = at - 1, depth = Rows[at].Depth; i >= 0 && depth > 0; i--)
            if (Rows[i].Depth < depth) { depth = Rows[i].Depth; Open.Add(Rows[i].Id); }
    }

    /// <summary>The ticked rows in tree order, without the ones that stand under another ticked row.</summary>
    public IReadOnlyList<string> Chosen()
    {
        var list = new List<string>();
        int tickedAt = int.MaxValue;
        foreach (var r in Rows)
        {
            if (r.Depth <= tickedAt) tickedAt = int.MaxValue;
            if (tickedAt != int.MaxValue || !Ticked.Contains(r.Id)) continue;
            tickedAt = r.Depth;
            list.Add(r.Id);
        }
        return list;
    }

    // ------------------------------------------------------------------ the two trees

    /// <summary>The categories of one list with their subcategories and how many tracks each holds.</summary>
    public static List<TreeRow> Categories(IEnumerable<Category> categories, IReadOnlyDictionary<int, int> counts, TrackKind kind, int list)
        => new CategoryTree(categories.Where(c => c.Kind == kind && (kind != TrackKind.Song || c.List == list))).Rows
            .Select(r =>
            {
                int n = counts.GetValueOrDefault(r.Category.Id);
                return new TreeRow(r.Category.Id.ToString(), r.Category.Name, r.Path, r.Depth, r.HasChildren, n)
                {
                    Color = r.Category.Color, Tip = $"{r.Path}: {n:N0} track{(n == 1 ? "" : "s")}"
                };
            }).ToList();

    /// <summary>The library's folders with their subfolders and how many tracks each holds.</summary>
    /// <param name="also">Folders to show even when they are in none of the library folders (or hold no songs now).</param>
    public static List<TreeRow> Folders(IEnumerable<string> roots, IEnumerable<string> songs, IEnumerable<string>? also = null)
    {
        var rows = new List<TreeRow>();
        var names = roots.ToList();
        var trees = LibraryFolderTree.Build(names, songs);
        foreach (var root in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!trees.TryGetValue(root, out var tree)) continue;
            string top = LibraryFolderTree.NameOf(root);
            void Add(LibraryFolder f, int depth, string above)
            {
                string name = depth == 0 ? top : f.Name, path = above.Length == 0 ? name : above + CategoryTree.Separator + name;
                string full = f.Key.Length == 0 ? root : Path.Combine(root, f.Key.Replace('/', Path.DirectorySeparatorChar));
                rows.Add(new TreeRow(full, name, path, depth, f.Folders.Count > 0, f.Count) { Tip = full });
                foreach (var kid in f.Folders) Add(kid, depth + 1, path);
            }
            Add(tree, 0, "");
        }
        var there = new HashSet<string>(rows.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
        int at = 0;
        foreach (var f in also ?? Array.Empty<string>())
            if (there.Add(f)) rows.Insert(at++, new TreeRow(f, LibraryFolderTree.NameOf(f), f, 0, false, 0) { Tip = f });
        return rows;
    }
}
