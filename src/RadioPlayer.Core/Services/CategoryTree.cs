using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>A category as a row of the tree: how deep it stands and its whole name ("Telugu › Old").</summary>
public sealed record CategoryRow(Category Category, int Depth, string Path, bool HasChildren);

/// <summary>
/// The categories with their subcategories. A track of a subcategory counts for every category above it: a clock line that asks for
/// "Telugu" also plays the songs of "Telugu › Old".
/// </summary>
public sealed class CategoryTree
{
    public const string Separator = " › ";

    private readonly Dictionary<int, Category> _byId;
    private readonly ILookup<int, Category> _below;
    private readonly Dictionary<int, int[]> _above = new();

    /// <summary>Every category in the order it is shown: a category, then its subcategories, then the next one.</summary>
    public IReadOnlyList<CategoryRow> Rows { get; }

    public CategoryTree(IEnumerable<Category> categories)
    {
        var all = categories.ToList();
        _byId = all.ToDictionary(c => c.Id);
        _below = all.Where(c => ParentOf(c) != null).ToLookup(c => c.ParentId);
        var rows = new List<CategoryRow>();
        void Add(Category c, int depth, string above)
        {
            string path = above.Length == 0 ? c.Name : above + Separator + c.Name;
            rows.Add(new CategoryRow(c, depth, path, _below[c.Id].Any()));
            foreach (var kid in Sorted(_below[c.Id])) Add(kid, depth + 1, path);
        }
        foreach (var c in Sorted(all.Where(c => ParentOf(c) == null))) Add(c, 0, "");
        Rows = rows;
        foreach (var c in all)
        {
            var above = new List<int>();
            for (var p = ParentOf(c); p != null; p = ParentOf(p)) above.Add(p.Id);
            _above[c.Id] = above.ToArray();
        }
    }

    private static IEnumerable<Category> Sorted(IEnumerable<Category> cats)
        => cats.OrderBy(c => c.Kind).ThenBy(c => c.List).ThenBy(c => c.Order).ThenBy(c => c.Name, Comparer<string>.Create(LibraryFolderTree.CompareNames));

    public Category? Get(int id) => _byId.GetValueOrDefault(id);

    /// <summary>The category this one stands in; null for a main category (also when its parent is gone or would make a circle).</summary>
    private Category? ParentOf(Category c)
    {
        if (c.ParentId == 0 || !_byId.TryGetValue(c.ParentId, out var parent) || parent.Kind != c.Kind || parent.List != c.List) return null;
        int steps = 0;
        for (var p = parent; p != null; p = p.ParentId != 0 ? _byId.GetValueOrDefault(p.ParentId) : null)
            if (p.Id == c.Id || ++steps > _byId.Count) return null;
        return parent;
    }

    /// <summary>The categories above this one, the nearest first.</summary>
    public IReadOnlyList<int> Above(int id) => _above.GetValueOrDefault(id) ?? Array.Empty<int>();

    /// <summary>These categories and every category above them, each once.</summary>
    public int[] WithAbove(IReadOnlyCollection<int> ids)
        => ids.Count == 0 ? Array.Empty<int>() : ids.Concat(ids.SelectMany(Above)).Distinct().ToArray();

    /// <summary>This category and all its subcategories.</summary>
    public HashSet<int> WithBelow(int id)
    {
        var set = new HashSet<int> { id };
        void Add(int of) { foreach (var kid in _below[of]) if (set.Add(kid.Id)) Add(kid.Id); }
        Add(id);
        return set;
    }

    /// <summary>"Telugu › Old", or "" for an unknown category.</summary>
    public string PathOf(int id)
        => _byId.TryGetValue(id, out var c) ? string.Join(Separator, Above(id).Reverse().Select(a => _byId[a].Name).Append(c.Name)) : "";
}
