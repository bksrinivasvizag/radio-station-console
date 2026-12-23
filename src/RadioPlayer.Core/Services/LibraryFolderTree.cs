using System.Text.RegularExpressions;

namespace RadioPlayer.Core.Services;

/// <summary>A folder of the Library's folder tree, with how many songs are in it and in the folders under it.</summary>
public sealed class LibraryFolder
{
    /// <summary>The folder's own name (the whole path for a library folder).</summary>
    public string Name { get; init; } = "";
    /// <summary>Where it is under the library folder ("Telugu/Old"); "" = the library folder itself.</summary>
    public string Key { get; init; } = "";
    public int Count { get; internal set; }
    /// <summary>The folders in it, by name ("2 …" comes before "10 …").</summary>
    public IReadOnlyList<LibraryFolder> Folders { get; internal set; } = Array.Empty<LibraryFolder>();

    internal readonly Dictionary<string, LibraryFolder> ByName = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>The Library's folder tree, as BK Audio Player's: made from the paths of the songs, so only folders with songs are in it.</summary>
public static class LibraryFolderTree
{
    /// <summary>Folder names in the order people expect: numbers count as numbers, capitals don't matter.</summary>
    public static int CompareNames(string? a, string? b)
    {
        int c = string.Compare(SortKey(a), SortKey(b), StringComparison.CurrentCultureIgnoreCase);
        return c != 0 ? c : string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
    }

    private static string SortKey(string? name) => Regex.Replace(name ?? "", "[0-9]+", m => m.Value.PadLeft(20, '0'));

    /// <summary>One tree for each library folder. A song inside two of them (one within the other) counts in both.</summary>
    public static Dictionary<string, LibraryFolder> Build(IEnumerable<string> roots, IEnumerable<string> songs)
    {
        var trees = new Dictionary<string, LibraryFolder>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots) trees[root] = new LibraryFolder { Name = root };
        var prefixes = trees.Select(t => (Prefix: t.Key.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, Tree: t.Value)).ToList();
        foreach (var song in songs)
            foreach (var (prefix, tree) in prefixes)
            {
                if (!song.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var node = tree;
                node.Count++;
                var parts = song[prefix.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length - 1; i++)          // (the last part is the song's file)
                {
                    if (!node.ByName.TryGetValue(parts[i], out var kid))
                        node.ByName[parts[i]] = kid = new LibraryFolder { Name = parts[i], Key = node.Key.Length == 0 ? parts[i] : node.Key + "/" + parts[i] };
                    node = kid;
                    node.Count++;
                }
            }
        foreach (var tree in trees.Values) Sort(tree);
        return trees;
    }

    private static void Sort(LibraryFolder folder)
    {
        folder.Folders = folder.ByName.Values.OrderBy(f => f.Name, Comparer<string>.Create(CompareNames)).ToList();
        foreach (var kid in folder.Folders) Sort(kid);
    }
}
