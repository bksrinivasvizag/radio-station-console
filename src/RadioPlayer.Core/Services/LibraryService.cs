using Microsoft.Data.Sqlite;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>
/// SQLite-backed music library: categories, per-track scheduling properties (least repetition, availability,
/// time-slot blocking), mass import / mass change, play history and artist links.
/// The file path identifies a track.
/// </summary>
public sealed class LibraryService
{
    private const int SchemaVersion = 4;

    private const string TrackColumns =
        "t.path, t.title, t.artist, t.album, t.genre, t.year, t.duration_ms, t.kind, t.category_id, COALESCE(c.name, ''), " +
        "t.enabled, t.bookmarked, t.rep_hours, t.rep_days, t.avail_from, t.avail_to, t.blocked, t.comment, " +
        "t.play_count, t.last_played, t.added, t.shuffle_key, t.cats, t.auto_ok";

    private const string CategoriesTable = """
        CREATE TABLE IF NOT EXISTS {0} (
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            name       TEXT NOT NULL,
            kind       INTEGER NOT NULL,
            list       INTEGER NOT NULL DEFAULT 1,
            color      TEXT NOT NULL DEFAULT '',
            sort       INTEGER NOT NULL DEFAULT 0,
            is_default INTEGER NOT NULL DEFAULT 0,
            parent_id  INTEGER NOT NULL DEFAULT 0,
            UNIQUE(name, kind, list, parent_id)
        );
        """;

    private const string TrackFrom = "FROM tracks t LEFT JOIN categories c ON c.id = t.category_id";

    private readonly string _connString;

    public LibraryService(string? dbPath = null)
    {
        dbPath ??= Path.Combine(AppSettings.DataDir, "library.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        _connString = new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString();
        using var c = Open();
        Migrate(c);
    }

    // ------------------------------------------------------------------ plumbing

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connString);
        c.Open();
        return c;
    }

    private static void Exec(SqliteConnection c, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static long ScalarLong(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0);
    }

    private static bool HasColumn(SqliteConnection c, string table, string column)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $n";
        cmd.Parameters.AddWithValue("$n", column);
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }

    private static void Migrate(SqliteConnection c)
    {
        Exec(c, """
            CREATE TABLE IF NOT EXISTS tracks (
                path        TEXT PRIMARY KEY,
                title       TEXT NOT NULL,
                artist      TEXT NOT NULL,
                album       TEXT NOT NULL,
                genre       TEXT NOT NULL,
                year        INTEGER NOT NULL,
                duration_ms INTEGER NOT NULL,
                mtime       INTEGER NOT NULL,
                added       INTEGER NOT NULL,
                last_played INTEGER NOT NULL DEFAULT 0,
                play_count  INTEGER NOT NULL DEFAULT 0
            );
            """);

        var newColumns = new (string Name, string Def)[]
        {
            ("kind",        "INTEGER NOT NULL DEFAULT 0"),
            ("category_id", "INTEGER NOT NULL DEFAULT 0"),
            ("enabled",     "INTEGER NOT NULL DEFAULT 1"),
            ("bookmarked",  "INTEGER NOT NULL DEFAULT 0"),
            ("rep_hours",   "INTEGER NOT NULL DEFAULT 0"),
            ("rep_days",    "INTEGER NOT NULL DEFAULT 0"),
            ("avail_from",  "INTEGER NOT NULL DEFAULT 0"),     // yyyyMMdd, 0 = no limit
            ("avail_to",    "INTEGER NOT NULL DEFAULT 0"),
            ("blocked",     "TEXT NOT NULL DEFAULT ''"),
            ("comment",     "TEXT NOT NULL DEFAULT ''"),
            ("edited",      "INTEGER NOT NULL DEFAULT 0"),     // tags changed by the user: rescans must not overwrite them
            ("shuffle_key", "REAL NOT NULL DEFAULT 0"),
            ("cats",        "TEXT NOT NULL DEFAULT ''"),       // every category of the track: "|3|7|12|"
            ("auto_ok",     "INTEGER NOT NULL DEFAULT 1"),     // 0 = AUTO and the clocks never pick it
        };
        bool addedShuffle = false;
        foreach (var (name, def) in newColumns)
        {
            if (HasColumn(c, "tracks", name)) continue;
            Exec(c, $"ALTER TABLE tracks ADD COLUMN {name} {def}");
            if (name == "shuffle_key") addedShuffle = true;
        }
        if (addedShuffle) ReshuffleAllCore(c);
        // (every start: also mends a database where the program stopped between adding the column and filling it)
        Exec(c, "UPDATE tracks SET cats = '|' || category_id || '|' WHERE cats = '' AND category_id <> 0");

        // categories: songs have four lists (Type, Language, Mood, Voice); the other kinds one list each
        Exec(c, string.Format(CategoriesTable, "categories"));
        // (version 4: subcategories — the same name may stand under two categories, so the table is made again with its new rule)
        bool hadLists = HasColumn(c, "categories", "list");
        if (!hadLists || !HasColumn(c, "categories", "parent_id"))
        {
            string Old(string column, string none) => HasColumn(c, "categories", column) ? column : none;
            string old = $"id, name, kind, {Old("list", "1")}, {Old("color", "''")}, {Old("sort", "0")}, {Old("is_default", "0")}";
            // keep the id counter, so ids of deleted categories are never given out again
            long lastId = ScalarLong(c, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'sqlite_sequence'") > 0
                ? ScalarLong(c, "SELECT COALESCE(MAX(seq), 0) FROM sqlite_sequence WHERE name = 'categories'") : 0;
            using var tx = c.BeginTransaction();
            Exec(c, "DROP TABLE IF EXISTS categories_new", tx);
            Exec(c, string.Format(CategoriesTable, "categories_new"), tx);
            Exec(c, $"INSERT INTO categories_new (id, name, kind, list, color, sort, is_default) SELECT {old} FROM categories", tx);
            Exec(c, "DROP TABLE categories", tx);
            Exec(c, "ALTER TABLE categories_new RENAME TO categories", tx);
            if (lastId > 0)
            {
                Exec(c, $"UPDATE sqlite_sequence SET seq = MAX(seq, {lastId}) WHERE name = 'categories'", tx);
                Exec(c, $"INSERT INTO sqlite_sequence (name, seq) SELECT 'categories', {lastId} WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = 'categories')", tx);
            }
            if (!hadLists)
                Exec(c, "UPDATE categories SET sort = (SELECT COUNT(*) FROM categories o WHERE o.kind = categories.kind AND o.list = categories.list " +
                        "AND o.name COLLATE NOCASE < categories.name COLLATE NOCASE)", tx);
            tx.Commit();
        }

        Exec(c, """
            CREATE TABLE IF NOT EXISTS category_lists (
                list          INTEGER PRIMARY KEY,
                name          TEXT NOT NULL,
                max_per_track INTEGER NOT NULL DEFAULT 1
            );
            INSERT OR IGNORE INTO category_lists (list, name, max_per_track) VALUES (1, 'Type', 3), (2, 'Language', 1), (3, 'Mood', 1), (4, 'Voice', 1);
            CREATE TABLE IF NOT EXISTS category_folders (
                folder      TEXT NOT NULL COLLATE NOCASE,
                category_id INTEGER NOT NULL,
                levels      INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (folder, category_id)
            );
            CREATE TABLE IF NOT EXISTS plays (
                id        INTEGER PRIMARY KEY AUTOINCREMENT,
                path      TEXT NOT NULL,
                played_at INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS artist_links (
                a TEXT NOT NULL COLLATE NOCASE,
                b TEXT NOT NULL COLLATE NOCASE,
                PRIMARY KEY (a, b)
            );
            CREATE INDEX IF NOT EXISTS ix_tracks_artist ON tracks(artist);
            CREATE INDEX IF NOT EXISTS ix_tracks_title ON tracks(title);
            CREATE INDEX IF NOT EXISTS ix_tracks_cat ON tracks(kind, category_id);
            CREATE INDEX IF NOT EXISTS ix_plays_time ON plays(played_at);
            CREATE INDEX IF NOT EXISTS ix_plays_path ON plays(path);
            """);
        Exec(c, $"PRAGMA user_version = {SchemaVersion}");
    }

    private static void ReshuffleAllCore(SqliteConnection c)
        => Exec(c, "UPDATE tracks SET shuffle_key = (random() / 18446744073709551616.0 + 0.5)");

    // ------------------------------------------------------------------ counts

    public int Count()
    {
        using var c = Open();
        return (int)ScalarLong(c, "SELECT COUNT(*) FROM tracks");
    }

    // ------------------------------------------------------------------ categories

    /// <summary>The four song lists: their names and how many values one track may have from each.</summary>
    public IReadOnlyList<CategoryList> GetCategoryLists()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT list, name, max_per_track FROM category_lists WHERE list BETWEEN 1 AND 4 ORDER BY list";
        var map = new Dictionary<int, CategoryList>();
        using (var r = cmd.ExecuteReader())
            while (r.Read()) map[r.GetInt32(0)] = new CategoryList { List = r.GetInt32(0), Name = r.GetString(1), MaxPerTrack = Math.Max(1, r.GetInt32(2)) };
        return Enumerable.Range(1, CategoryList.Count)
            .Select(i => map.TryGetValue(i, out var l) ? l : new CategoryList { List = i, Name = CategoryList.DefaultName(i), MaxPerTrack = i == 1 ? 3 : 1 })
            .ToList();
    }

    public void SaveCategoryList(CategoryList list)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO category_lists (list, name, max_per_track) VALUES ($l, $n, $m) " +
                          "ON CONFLICT(list) DO UPDATE SET name = $n, max_per_track = $m";
        cmd.Parameters.AddWithValue("$l", list.List);
        cmd.Parameters.AddWithValue("$n", string.IsNullOrWhiteSpace(list.Name) ? CategoryList.DefaultName(list.List) : list.Name.Trim());
        cmd.Parameters.AddWithValue("$m", Math.Max(1, list.MaxPerTrack));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<Category> GetCategories(TrackKind? kind = null)
    {
        using var c = Open();
        return ReadCategories(c, kind);
    }

    private static List<Category> ReadCategories(SqliteConnection c, TrackKind? kind = null, SqliteTransaction? tx = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, name, kind, color, list, sort, is_default, parent_id FROM categories" + (kind != null ? " WHERE kind = $k" : "") +
                          " ORDER BY kind, list, sort, name COLLATE NOCASE";
        if (kind != null) cmd.Parameters.AddWithValue("$k", (int)kind);
        var list = new List<Category>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new Category
            {
                Id = r.GetInt32(0), Name = r.GetString(1), Kind = (TrackKind)r.GetInt32(2), Color = r.GetString(3),
                List = r.GetInt32(4), Order = r.GetInt32(5), IsDefault = r.GetInt32(6) != 0, ParentId = r.GetInt32(7)
            });
        return list;
    }

    private static Dictionary<int, Category> CategoryMap(SqliteConnection c, SqliteTransaction? tx = null)
        => ReadCategories(c, null, tx).ToDictionary(x => x.Id);

    /// <summary>The categories with their subcategories.</summary>
    public CategoryTree GetCategoryTree(TrackKind? kind = null) => new(GetCategories(kind));

    /// <summary>The songs of a category used like a folder (<see cref="CategorySource"/>), with its subcategories, without the ones switched off. Null: it is not there.</summary>
    public IReadOnlyList<string>? SongsOfCategory(string source)
    {
        var tree = GetCategoryTree();
        if (CategorySource.Find(source, tree) is not { } cat) return null;
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT path FROM tracks t WHERE t.kind = $kind AND t.enabled = 1 AND {HasAny(c, tree.WithBelow(cat.Id))}";
        cmd.Parameters.AddWithValue("$kind", (int)cat.Kind);
        var paths = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) paths.Add(r.GetString(0));
        return paths;
    }

    /// <summary>Creates the category (under <paramref name="parentId"/>, 0 = a main category), or returns the one that is there with this name.</summary>
    public Category AddCategory(string name, TrackKind kind, string color = "", int list = 1, int parentId = 0)
    {
        using var c = Open();
        return GetOrCreateCategory(c, null, name, kind, color, list, parentId);
    }

    private static Category GetOrCreateCategory(SqliteConnection c, SqliteTransaction? tx, string name, TrackKind kind, string color = "", int list = 1,
        int parentId = 0)
    {
        name = name.Trim();
        if (kind != TrackKind.Song) list = 1;
        list = Math.Clamp(list, 1, CategoryList.Count);
        using (var q = c.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "SELECT id, color, sort, is_default FROM categories WHERE name = $n COLLATE NOCASE AND kind = $k AND list = $l AND parent_id = $p";
            q.Parameters.AddWithValue("$n", name);
            q.Parameters.AddWithValue("$k", (int)kind);
            q.Parameters.AddWithValue("$l", list);
            q.Parameters.AddWithValue("$p", parentId);
            using var r = q.ExecuteReader();
            if (r.Read())
                return new Category
                {
                    Id = r.GetInt32(0), Name = name, Kind = kind, Color = r.GetString(1), List = list, Order = r.GetInt32(2), IsDefault = r.GetInt32(3) != 0,
                    ParentId = parentId
                };
        }
        using var ins = c.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = "INSERT INTO categories (name, kind, list, color, parent_id, sort) " +
                          "VALUES ($n, $k, $l, $c, $p, (SELECT COALESCE(MAX(sort), -1) + 1 FROM categories WHERE kind = $k AND list = $l AND parent_id = $p)); " +
                          "SELECT id, sort FROM categories WHERE rowid = last_insert_rowid();";
        ins.Parameters.AddWithValue("$n", name);
        ins.Parameters.AddWithValue("$k", (int)kind);
        ins.Parameters.AddWithValue("$l", list);
        ins.Parameters.AddWithValue("$c", color);
        ins.Parameters.AddWithValue("$p", parentId);
        using var rr = ins.ExecuteReader();
        rr.Read();
        return new Category { Id = rr.GetInt32(0), Name = name, Kind = kind, Color = color, List = list, Order = rr.GetInt32(1), ParentId = parentId };
    }

    public void RenameCategory(int id, string name)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE categories SET name = $n WHERE id = $id";
        cmd.Parameters.AddWithValue("$n", name.Trim());
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>True when another category of the same list, under the same parent, already has this name.</summary>
    public bool CategoryNameTaken(string name, TrackKind kind, int list, int exceptId = 0, int parentId = 0)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM categories WHERE name = $n COLLATE NOCASE AND kind = $k AND list = $l AND id <> $id AND parent_id = $p";
        cmd.Parameters.AddWithValue("$p", parentId);
        cmd.Parameters.AddWithValue("$n", name.Trim());
        cmd.Parameters.AddWithValue("$k", (int)kind);
        cmd.Parameters.AddWithValue("$l", kind == TrackKind.Song ? list : 1);
        cmd.Parameters.AddWithValue("$id", exceptId);
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }

    public void SetCategoryColor(int id, string color)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE categories SET color = $c WHERE id = $id";
        cmd.Parameters.AddWithValue("$c", color.Trim());
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Makes the value its list's default (the one the import offers first), or takes the default away.</summary>
    public void SetDefaultCategory(int id, bool isDefault)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        using (var clear = c.CreateCommand())
        {
            clear.Transaction = tx;
            clear.CommandText = "UPDATE categories SET is_default = 0 WHERE id = $id OR (" +
                                "kind = (SELECT kind FROM categories WHERE id = $id) AND list = (SELECT list FROM categories WHERE id = $id))";
            clear.Parameters.AddWithValue("$id", id);
            clear.ExecuteNonQuery();
        }
        if (isDefault)
        {
            using var set = c.CreateCommand();
            set.Transaction = tx;
            set.CommandText = "UPDATE categories SET is_default = 1 WHERE id = $id";
            set.Parameters.AddWithValue("$id", id);
            set.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Moves a category up (-1) or down (+1) among the ones beside it.</summary>
    public void MoveCategory(int id, int delta)
    {
        using var c = Open();
        var all = ReadCategories(c);
        var me = all.FirstOrDefault(x => x.Id == id);
        if (me == null) return;
        var list = new CategoryTree(all).Rows.Select(r => r.Category).Where(x => x.Kind == me.Kind && x.List == me.List && x.ParentId == me.ParentId).ToList();
        int i = list.FindIndex(x => x.Id == id), j = i + delta;
        if (j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        using var tx = c.BeginTransaction();
        for (int k = 0; k < list.Count; k++)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE categories SET sort = $s WHERE id = $id";
            cmd.Parameters.AddWithValue("$s", k);
            cmd.Parameters.AddWithValue("$id", list[k].Id);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Deletes a category with its subcategories and takes them off every track (the tracks stay in the library).</summary>
    public void DeleteCategory(int id)
    {
        using var c = Open();
        var map = CategoryMap(c);
        var gone = new CategoryTree(map.Values).WithBelow(id);
        using var tx = c.BeginTransaction();
        var changes = new List<(string Path, List<int> Ids)>();
        using (var q = c.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = $"SELECT path, cats FROM tracks WHERE {HasAny(c, gone, "")}";
            using var r = q.ExecuteReader();
            while (r.Read()) changes.Add((r.GetString(0), ParseCats(r.GetString(1)).Where(x => !gone.Contains(x)).ToList()));
        }
        foreach (var x in gone) map.Remove(x);
        foreach (var (path, ids) in changes) WriteCats(c, tx, path, ids, map);
        string all = string.Join(", ", gone);
        Exec(c, $"DELETE FROM categories WHERE id IN ({all})", tx);
        Exec(c, $"DELETE FROM category_folders WHERE category_id IN ({all})", tx);
        tx.Commit();
    }

    private static int _sets;

    /// <summary>
    /// The condition "the track has one of these categories", asked with a function of our own: a category may have thousands of
    /// subcategories (a folder for each film), more than SQLite takes in one chain of ORs.
    /// </summary>
    private static string HasAny(SqliteConnection c, HashSet<int> ids, string t = "t.")
    {
        string name = $"has_any_{Interlocked.Increment(ref _sets)}";
        c.CreateFunction(name, (string? cats, int main) => ids.Contains(main) || ParseCats(cats).Any(ids.Contains), isDeterministic: true);
        return $"{name}({t}cats, {t}category_id)";
    }

    /// <summary>How many tracks (enabled or not) have each category.</summary>
    public IReadOnlyDictionary<int, int> CountByCategory()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT cats FROM tracks WHERE cats <> ''";
        var counts = new Dictionary<int, int>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            foreach (var id in ParseCats(r.GetString(0)))
                counts[id] = counts.TryGetValue(id, out var n) ? n + 1 : 1;
        return counts;
    }

    /// <summary>How many tracks (enabled or not) each category holds together with its subcategories; a track counts once.</summary>
    public IReadOnlyDictionary<int, int> CountInTree()
    {
        using var c = Open();
        var tree = new CategoryTree(ReadCategories(c));
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT cats, COUNT(*) FROM tracks WHERE cats <> '' GROUP BY cats";
        var counts = new Dictionary<int, int>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            foreach (var id in tree.WithAbove(ParseCats(r.GetString(0))))
                counts[id] = counts.GetValueOrDefault(id) + r.GetInt32(1);
        return counts;
    }

    /// <summary>How many tracks of each kind there are, and how many of them are in no category.</summary>
    public IReadOnlyDictionary<TrackKind, (int All, int Loose)> CountByKind()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT kind, COUNT(*), SUM(cats = '') FROM tracks GROUP BY kind";
        var counts = new Dictionary<TrackKind, (int, int)>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) counts[(TrackKind)r.GetInt32(0)] = (r.GetInt32(1), r.GetInt32(2));
        return counts;
    }

    /// <summary>Number and total length of the enabled tracks of each category (a track counts for every category it has; 0 = none).</summary>
    public IReadOnlyList<CategoryStats> GetCategoryStats()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT kind, cats, category_id, duration_ms FROM tracks WHERE enabled = 1";
        var sums = new Dictionary<(int, TrackKind), (int Count, long Ms)>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var kind = (TrackKind)r.GetInt32(0);
            var ids = ParseCats(r.GetString(1));
            if (ids.Count == 0 && r.GetInt32(2) != 0) ids.Add(r.GetInt32(2));
            if (ids.Count == 0) ids.Add(0);
            long ms = r.GetInt64(3);
            foreach (var id in ids)
            {
                sums.TryGetValue((id, kind), out var s);
                sums[(id, kind)] = (s.Count + 1, s.Ms + ms);
            }
        }
        return sums.Select(kv => new CategoryStats(kv.Key.Item1, kv.Key.Item2, kv.Value.Count, kv.Value.Ms / 1000.0)).ToList();
    }

    /// <summary>Every track's categories, by path (for the scheduler's rules).</summary>
    public IReadOnlyDictionary<string, int[]> GetAllCategorySets()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT path, cats, category_id FROM tracks";
        var map = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var ids = ParseCats(r.GetString(1));
            if (ids.Count == 0 && r.GetInt32(2) != 0) ids.Add(r.GetInt32(2));
            map[r.GetString(0)] = ids.ToArray();
        }
        return map;
    }

    // ---- the cats column: "|3|7|12|", Type values first

    internal static List<int> ParseCats(string? cats)
    {
        var list = new List<int>();
        if (string.IsNullOrEmpty(cats)) return list;
        foreach (var part in cats.Split('|', StringSplitOptions.RemoveEmptyEntries))
            if (int.TryParse(part, out var id) && id > 0 && !list.Contains(id)) list.Add(id);
        return list;
    }

    private static string CatsText(IReadOnlyCollection<int> ids) => ids.Count == 0 ? "" : "|" + string.Join("|", ids) + "|";

    /// <summary>Known categories only, each once, list 1 first; order inside a list is kept.</summary>
    private static List<int> NormalizeCats(IEnumerable<int> ids, IReadOnlyDictionary<int, Category> map)
        => ids.Distinct().Where(map.ContainsKey).Select((id, i) => (id, i)).OrderBy(x => map[x.id].List).ThenBy(x => x.i).Select(x => x.id).ToList();

    private static void WriteCats(SqliteConnection c, SqliteTransaction tx, string path, IEnumerable<int> ids, IReadOnlyDictionary<int, Category> map)
    {
        var list = NormalizeCats(ids, map);
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE tracks SET cats = $cats, category_id = $cat WHERE path = $p";
        cmd.Parameters.AddWithValue("$cats", CatsText(list));
        cmd.Parameters.AddWithValue("$cat", list.FirstOrDefault());
        cmd.Parameters.AddWithValue("$p", path);
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ filling the database: folders and files into a category

    /// <summary>The folders that fill categories.</summary>
    public IReadOnlyList<CategoryFolder> GetCategoryFolders()
    {
        using var c = Open();
        return ReadFolders(c);
    }

    private static List<CategoryFolder> ReadFolders(SqliteConnection c, SqliteTransaction? tx = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT folder, category_id, levels FROM category_folders ORDER BY folder COLLATE NOCASE";
        var list = new List<CategoryFolder>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new CategoryFolder(r.GetString(0), r.GetInt32(1), r.GetInt32(2)));
        return list;
    }

    /// <summary>
    /// Makes a folder fill a category: its tracks that are in the library get the category (and its kind) now, and the files a scan finds
    /// in it from now on get it too. <paramref name="levels"/> = how many levels of its subfolders become subcategories.
    /// Returns how many tracks changed.
    /// </summary>
    public int AddFolderToCategory(string folder, int categoryId, int levels = CategoryFolder.AllLevels)
    {
        folder = Path.TrimEndingDirectorySeparator(folder.Trim());
        using var c = Open();
        using (var ins = c.CreateCommand())
        {
            ins.CommandText = "INSERT INTO category_folders (folder, category_id, levels) VALUES ($f, $c, $l) ON CONFLICT(folder, category_id) DO UPDATE SET levels = $l";
            ins.Parameters.AddWithValue("$f", folder);
            ins.Parameters.AddWithValue("$c", categoryId);
            ins.Parameters.AddWithValue("$l", Math.Max(0, levels));
            ins.ExecuteNonQuery();
        }
        var paths = new List<string>();
        using (var q = c.CreateCommand())
        {
            q.CommandText = "SELECT path FROM tracks WHERE path LIKE $in ESCAPE '\\' ORDER BY path COLLATE NOCASE";
            q.Parameters.AddWithValue("$in", EscapeLike(folder + Path.DirectorySeparatorChar) + "%");
            using var r = q.ExecuteReader();
            while (r.Read()) paths.Add(r.GetString(0));
        }
        var link = new CategoryFolder(folder, categoryId, levels);
        var subs = new Dictionary<(int, string), Category>();
        return PutAll(c, paths, (tx, path, map) => PlaceIn(c, tx, link, path, map, subs));
    }

    /// <summary>New files of the folder no longer get the category; the tracks that have it keep it.</summary>
    public void RemoveCategoryFolder(string folder, int categoryId)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM category_folders WHERE folder = $f AND category_id = $c";
        cmd.Parameters.AddWithValue("$f", folder);
        cmd.Parameters.AddWithValue("$c", categoryId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Puts audio files into a category; files that are not in the library yet are added to it. Returns how many tracks changed.</summary>
    public int AddFilesToCategory(IEnumerable<string> files, int categoryId, IProgress<string>? progress = null)
    {
        using var c = Open();
        var list = files.Where(f => TrackInfo.IsAudioFile(f) && File.Exists(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0 || CategoryMap(c).GetValueOrDefault(categoryId) is not { } cat) return 0;
        var known = new HashSet<string>(AllPaths(), StringComparer.OrdinalIgnoreCase);
        // (reading a file's tags can take long: outside the transaction, which locks the database for the songs going on air)
        var fresh = new List<(TrackInfo Info, long Mtime)>();
        foreach (var f in list.Where(f => !known.Contains(f)))
        {
            progress?.Report(f);
            fresh.Add((TrackInfo.Read(f), File.GetLastWriteTimeUtc(f).Ticks));
        }
        using (var tx = c.BeginTransaction())
        {
            foreach (var (info, mtime) in fresh) Upsert(c, tx, info, mtime, cat.Kind, new[] { categoryId });
            tx.Commit();
        }
        return fresh.Count + PutAll(c, list.Where(known.Contains).ToList(), (_, _, _) => categoryId);
    }

    /// <summary>Takes tracks out of a category and its subcategories (they stay in the library). Returns how many tracks changed.</summary>
    public int TakeOutOfCategory(IEnumerable<string> paths, int categoryId)
    {
        using var c = Open();
        var map = CategoryMap(c);
        var those = new CategoryTree(map.Values).WithBelow(categoryId);
        int n = 0;
        using var tx = c.BeginTransaction();
        foreach (var path in paths)
        {
            var (ids, _) = PlaceOf(c, tx, path);
            if (ids == null || ids.RemoveAll(those.Contains) == 0) continue;
            WriteCats(c, tx, path, ids, map);
            n++;
        }
        tx.Commit();
        return n;
    }

    /// <summary>Gives each track the category that <paramref name="place"/> names, a thousand tracks at a time (each time locks the database shortly).</summary>
    private static int PutAll(SqliteConnection c, IReadOnlyList<string> paths, Func<SqliteTransaction, string, Dictionary<int, Category>, int> place)
    {
        var max = MaxPerList(c);
        int n = 0;
        foreach (var batch in paths.Chunk(1000))
        {
            using var tx = c.BeginTransaction();
            var map = CategoryMap(c, tx);
            foreach (var path in batch)
            {
                int id = place(tx, path, map);
                if (!map.TryGetValue(id, out var cat)) continue;
                var (ids, kind) = PlaceOf(c, tx, path);
                if (ids == null) continue;
                var before = ids.ToList();
                if (kind != cat.Kind)
                {
                    ids.Clear();                      // (the old kind's categories do not fit the new kind)
                    using var k = c.CreateCommand();
                    k.Transaction = tx;
                    k.CommandText = "UPDATE tracks SET kind = $k WHERE path = $p";
                    k.Parameters.AddWithValue("$k", (int)cat.Kind);
                    k.Parameters.AddWithValue("$p", path);
                    k.ExecuteNonQuery();
                }
                ids = PutIn(ids, cat, map, max);
                if (kind == cat.Kind && ids.SequenceEqual(before)) continue;
                WriteCats(c, tx, path, ids, map);
                n++;
            }
            tx.Commit();
        }
        return n;
    }

    private static (List<int>? Ids, TrackKind Kind) PlaceOf(SqliteConnection c, SqliteTransaction tx, string path)
    {
        using var q = c.CreateCommand();
        q.Transaction = tx;
        q.CommandText = "SELECT cats, category_id, kind FROM tracks WHERE path = $p";
        q.Parameters.AddWithValue("$p", path);
        using var r = q.ExecuteReader();
        if (!r.Read()) return (null, TrackKind.Song);
        var ids = ParseCats(r.GetString(0));
        if (ids.Count == 0 && r.GetInt32(1) != 0) ids.Add(r.GetInt32(1));
        return (ids, (TrackKind)r.GetInt32(2));
    }

    /// <summary>
    /// Adds a category to a track's own. It replaces a category above it ("Telugu" when it goes into "Telugu › Old"); a list that takes
    /// one value takes the new one, and a list that takes a few drops the oldest when it is full.
    /// </summary>
    private static List<int> PutIn(List<int> ids, Category cat, Dictionary<int, Category> map, IReadOnlyDictionary<int, int> maxPerList)
    {
        var above = new HashSet<int>();
        for (var p = cat; p.ParentId != 0 && map.TryGetValue(p.ParentId, out var up) && above.Add(up.Id); p = up) { }
        bool Under(int id)
        {
            int steps = 0;
            for (var p = map.GetValueOrDefault(id); p != null && steps++ <= map.Count; p = map.GetValueOrDefault(p.ParentId)) if (p.Id == cat.Id) return true;
            return false;
        }
        if (ids.Any(Under)) return ids;                                   // (already in it, or in a subcategory of it)
        var list = ids.Where(id => !above.Contains(id)).ToList();
        if (cat.Kind == TrackKind.Song)
        {
            var same = list.Where(id => map.TryGetValue(id, out var x) && x.List == cat.List).ToList();
            foreach (var extra in same.Take(same.Count + 1 - Math.Max(1, maxPerList.GetValueOrDefault(cat.List, 1)))) list.Remove(extra);
        }
        list.Add(cat.Id);
        return list;
    }

    private static Dictionary<int, int> MaxPerList(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT list, max_per_track FROM category_lists";
        var max = new Dictionary<int, int>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) max[r.GetInt32(0)] = Math.Max(1, r.GetInt32(1));
        return max;
    }

    /// <summary>The category a file of a linked folder belongs to; the subcategories of its subfolders are made when they are not there.</summary>
    /// <param name="subs">The subcategories found or made so far, by their parent and name.</param>
    private static int PlaceIn(SqliteConnection c, SqliteTransaction tx, CategoryFolder link, string file, Dictionary<int, Category> map,
        Dictionary<(int, string), Category> subs)
    {
        if (!map.TryGetValue(link.CategoryId, out var cat)) return 0;
        var parts = file[(link.Folder.Length + 1)..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < Math.Min(parts.Length - 1, link.Levels); i++)
        {
            string name = parts[i].Trim();
            if (!subs.TryGetValue((cat.Id, name.ToLowerInvariant()), out var sub))
            {
                sub = GetOrCreateCategory(c, tx, name, cat.Kind, cat.Color, cat.List, cat.Id);
                map[sub.Id] = sub;
                subs[(cat.Id, name.ToLowerInvariant())] = sub;
            }
            cat = sub;
        }
        return cat.Id;
    }

    /// <summary>Kind and categories of a new file that lies in linked folders (the nearest folder counts, one for each list); null when it lies in none.</summary>
    private static (TrackKind Kind, List<int> Ids)? PlaceNew(SqliteConnection c, SqliteTransaction tx, IReadOnlyList<CategoryFolder> links, string file,
        Dictionary<int, Category> map, Dictionary<(int, string), Category> subs)
    {
        var here = links.Where(l => map.ContainsKey(l.CategoryId) && CategoryMatch.IsIn(l.Folder, file)).OrderByDescending(l => l.Folder.Length).ToList();
        if (here.Count == 0) return null;
        var kind = map[here[0].CategoryId].Kind;
        var ids = here.Where(l => map[l.CategoryId].Kind == kind).GroupBy(l => map[l.CategoryId].List)
                      .Select(g => PlaceIn(c, tx, g.First(), file, map, subs)).ToList();
        return (kind, ids.OrderBy(id => map[id].List).ToList());
    }

    // ------------------------------------------------------------------ scanning / mass import

    public Task<int> ScanAsync(IEnumerable<string> folders, IProgress<string>? progress = null, CancellationToken ct = default)
        => ScanAsync(folders, new ImportOptions(), progress, ct);

    /// <summary>
    /// Scan folders (recursively): add new / changed files and drop files that no longer exist.
    /// <paramref name="options"/> decides kind and category for files that are new to the library.
    /// </summary>
    public Task<int> ScanAsync(IEnumerable<string> folders, ImportOptions options, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var roots = folders.Where(Directory.Exists).ToList();
        return Task.Run(() =>
        {
            int changed = 0;
            using var c = Open();
            var known = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            using (var q = c.CreateCommand())
            {
                q.CommandText = "SELECT path, mtime FROM tracks";
                using var r = q.ExecuteReader();
                while (r.Read()) known[r.GetString(0)] = r.GetInt64(1);
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var only = options.OnlyFiles == null ? null : new HashSet<string>(options.OnlyFiles, StringComparer.OrdinalIgnoreCase);
            var categoryCache = new Dictionary<(string, TrackKind, int), int>();
            // Reading a song's tags is slow (a network drive), and a transaction locks the database for the songs going on air:
            // so the songs are read first, and each batch is then written in one short go.
            var read = new List<(string Root, string File, TrackInfo Info, long Mtime, bool IsNew)>();
            void WriteBatch()
            {
                if (read.Count == 0) return;
                using var tx = c.BeginTransaction();
                // a plain scan (no kind or category asked for): the files of a folder that fills a category go into it
                bool plain = options is { Kind: TrackKind.Song, Lists: null, By: CategorizeBy.Fixed or CategorizeBy.Leave, CategoryId: 0 };
                var links = plain ? ReadFolders(c, tx) : new List<CategoryFolder>();
                var map = links.Count > 0 ? CategoryMap(c, tx) : new Dictionary<int, Category>();
                var subs = new Dictionary<(int, string), Category>();
                foreach (var (root, file, info, mtime, isNew) in read)
                {
                    var linked = isNew && links.Count > 0 ? PlaceNew(c, tx, links, file, map, subs) : null;
                    var categories = linked?.Ids ?? (isNew ? ResolveCategories(c, tx, options, root, file, info, categoryCache) : new List<int>());
                    Upsert(c, tx, info, mtime, linked?.Kind ?? options.Kind, categories, options.AutoPick, options.Bookmark);
                }
                tx.Commit();
                read.Clear();
            }
            foreach (var root in roots)
            {
                var files = new List<string>();
                foreach (var file in EnumerateAudio(root))
                {
                    ct.ThrowIfCancellationRequested();
                    files.Add(file);
                }
                options.Listed?.Invoke(root, files);
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    seen.Add(file);
                    if (only != null && !only.Contains(file)) continue;
                    long mtime = File.GetLastWriteTimeUtc(file).Ticks;
                    bool isNew = !known.TryGetValue(file, out var old);
                    if (!isNew && (old == mtime || options.SkipKnown)) continue;

                    progress?.Report(file);
                    read.Add((root, file, TrackInfo.Read(file), mtime, isNew));
                    changed++;
                    if (read.Count >= 200) WriteBatch();
                }
            }
            WriteBatch();

            // Remove entries that vanished, but only inside the scanned roots.
            var gone = new List<string>();
            foreach (var path in known.Keys)
            {
                if (seen.Contains(path)) continue;
                if (!roots.Any(r => path.StartsWith(Path.EndsInDirectorySeparator(r) ? r : r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) continue;
                if (File.Exists(path)) continue;      // (skipped by the scan, e.g. a folder it could not list, but still there)
                gone.Add(path);
            }
            if (gone.Count > 0)
            {
                using var tx = c.BeginTransaction();
                foreach (var path in gone)
                {
                    using var del = c.CreateCommand();
                    del.Transaction = tx;
                    del.CommandText = "DELETE FROM tracks WHERE path = $p";
                    del.Parameters.AddWithValue("$p", path);
                    del.ExecuteNonQuery();
                    changed++;
                }
                tx.Commit();
            }
            return changed;
        }, ct);
    }

    /// <summary>The categories of a new track, list 1 first: one value per list from its choice in the import.</summary>
    private static List<int> ResolveCategories(SqliteConnection c, SqliteTransaction tx, ImportOptions o, string root, string file, TrackInfo info,
        Dictionary<(string, TrackKind, int), int> cache)
    {
        var lists = o.Lists ?? new Dictionary<int, ListImport> { [1] = new ListImport { By = o.By, CategoryId = o.CategoryId } };
        var ids = new List<int>();
        foreach (var (list, choice) in lists.OrderBy(kv => kv.Key))
        {
            int id = ResolveOne(c, tx, o.Kind, list, choice, root, file, info, cache);
            if (id != 0 && !ids.Contains(id)) ids.Add(id);
        }
        return ids;
    }

    private static int ResolveOne(SqliteConnection c, SqliteTransaction tx, TrackKind kind, int list, ListImport choice, string root, string file, TrackInfo info,
        Dictionary<(string, TrackKind, int), int> cache)
    {
        if (choice.By == CategorizeBy.Leave) return 0;
        string? name = choice.By switch
        {
            CategorizeBy.SubfolderName => FirstSubfolder(root, file),
            CategorizeBy.GenreTag => GenreName(info.Genre),
            _ => null
        };
        if (choice.By == CategorizeBy.Fixed || string.IsNullOrWhiteSpace(name)) return choice.CategoryId;

        if (cache.TryGetValue((name!, kind, list), out var id)) return id;
        id = choice.AddNewValues ? GetOrCreateCategory(c, tx, name!, kind, "", list).Id : FindCategory(c, tx, name!, kind, list);
        cache[(name!, kind, list)] = id;
        return id;
    }

    private static int FindCategory(SqliteConnection c, SqliteTransaction tx, string name, TrackKind kind, int list)
    {
        using var q = c.CreateCommand();
        q.Transaction = tx;
        q.CommandText = "SELECT id FROM categories WHERE name = $n COLLATE NOCASE AND kind = $k AND list = $l ORDER BY parent_id LIMIT 1";
        q.Parameters.AddWithValue("$n", name.Trim());
        q.Parameters.AddWithValue("$k", (int)kind);
        q.Parameters.AddWithValue("$l", kind == TrackKind.Song ? list : 1);
        return Convert.ToInt32(q.ExecuteScalar() ?? 0);
    }

    /// <summary>The value the import makes from a genre tag ("" = none).</summary>
    public static string? GenreName(string? genre) => string.IsNullOrWhiteSpace(genre) ? null : genre.Trim();

    /// <summary>The first subfolder under the import folder that holds the file (null when the file sits in the folder itself).</summary>
    public static string? FirstSubfolder(string root, string file)
    {
        var rel = Path.GetRelativePath(root, file);
        var parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Length > 1 ? parts[0] : null;
    }

    /// <summary>False when the system does not let the player look into the folder (macOS asks the user first) or the drive went away.</summary>
    public static bool CanRead(string folder)
    {
        try
        {
            using var e = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            e.MoveNext();
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return false; }
    }

    /// <summary>Every audio file in the folder and its subfolders.</summary>
    public static IEnumerable<string> EnumerateAudio(string root)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        return Directory.EnumerateFiles(root, "*", opts).Where(TrackInfo.IsAudioFile);
    }

    private static void Upsert(SqliteConnection c, SqliteTransaction tx, TrackInfo t, long mtime, TrackKind kind, IReadOnlyCollection<int> categories,
        bool autoPick = true, bool bookmark = false)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO tracks (path, title, artist, album, genre, year, duration_ms, mtime, added, kind, category_id, cats, auto_ok, bookmarked, shuffle_key)
            VALUES ($path, $title, $artist, $album, $genre, $year, $dur, $mtime, $added, $kind, $cat, $cats, $auto, $bm, abs(random() / 18446744073709551616.0 + 0.5))
            ON CONFLICT(path) DO UPDATE SET
                title  = CASE WHEN edited = 1 THEN title  ELSE $title  END,
                artist = CASE WHEN edited = 1 THEN artist ELSE $artist END,
                album  = CASE WHEN edited = 1 THEN album  ELSE $album  END,
                genre  = CASE WHEN edited = 1 THEN genre  ELSE $genre  END,
                year   = CASE WHEN edited = 1 THEN year   ELSE $year   END,
                duration_ms = $dur, mtime = $mtime;
            """;
        cmd.Parameters.AddWithValue("$path", t.Path);
        cmd.Parameters.AddWithValue("$title", t.Title);
        cmd.Parameters.AddWithValue("$artist", t.Artist);
        cmd.Parameters.AddWithValue("$album", t.Album);
        cmd.Parameters.AddWithValue("$genre", t.Genre);
        cmd.Parameters.AddWithValue("$year", (long)t.Year);
        cmd.Parameters.AddWithValue("$dur", (long)t.Duration.TotalMilliseconds);
        cmd.Parameters.AddWithValue("$mtime", mtime);
        cmd.Parameters.AddWithValue("$added", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$kind", (int)kind);
        cmd.Parameters.AddWithValue("$cat", categories.FirstOrDefault());
        cmd.Parameters.AddWithValue("$cats", CatsText(categories));
        cmd.Parameters.AddWithValue("$auto", autoPick ? 1 : 0);
        cmd.Parameters.AddWithValue("$bm", bookmark ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ querying

    public IReadOnlyList<LibraryTrack> Search(string? text, int limit = 1000)
        => Search(new LibraryQuery { Text = text, Limit = limit });

    /// <summary>Every word of the text must appear in title, artist, album or genre.</summary>
    public IReadOnlyList<LibraryTrack> Search(LibraryQuery q)
    {
        using var c = Open();
        var map = CategoryMap(c);
        using var cmd = c.CreateCommand();
        var where = Where(cmd, q, map);
        cmd.CommandText = $"SELECT {TrackColumns} {TrackFrom}" +
            (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") +
            " ORDER BY t.artist COLLATE NOCASE, t.title COLLATE NOCASE LIMIT $limit";
        cmd.Parameters.AddWithValue("$limit", q.Limit);
        return ReadTracks(cmd, map);
    }

    /// <summary>How many tracks the query finds (without its limit) and their total length in seconds.</summary>
    public (int Count, double Seconds) Summary(LibraryQuery q)
    {
        using var c = Open();
        var map = CategoryMap(c);
        using var cmd = c.CreateCommand();
        var where = Where(cmd, q, map);
        cmd.CommandText = "SELECT COUNT(*), COALESCE(SUM(t.duration_ms), 0) FROM tracks t" + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "");
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetInt32(0), r.GetInt64(1) / 1000.0) : (0, 0);
    }

    private static List<string> Where(SqliteCommand cmd, LibraryQuery q, IReadOnlyDictionary<int, Category> map)
    {
        var terms = (q.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var where = new List<string>();
        for (int i = 0; i < terms.Length; i++)
        {
            where.Add($"(t.title LIKE $t{i} ESCAPE '\\' OR t.artist LIKE $t{i} ESCAPE '\\' OR t.album LIKE $t{i} ESCAPE '\\' OR t.genre LIKE $t{i} ESCAPE '\\')");
            cmd.Parameters.AddWithValue($"$t{i}", "%" + EscapeLike(terms[i]) + "%");
        }
        if (q.Kind != null) { where.Add("t.kind = $kind"); cmd.Parameters.AddWithValue("$kind", (int)q.Kind); }
        string In(int id) => HasAny(cmd.Connection!, new CategoryTree(map.Values).WithBelow(id));
        if (q.CategoryId == 0) where.Add("t.cats = ''");
        else if (q.CategoryId != null) where.Add(In(q.CategoryId.Value));
        if (q.Lists != null)
            foreach (var (list, id) in q.Lists)
            {
                if (id > 0) { where.Add(In(id)); continue; }
                // nothing from this list: none of its values
                var ids = map.Values.Where(x => x.List == list && (q.Kind == null || x.Kind == q.Kind)).Select(x => x.Id).ToHashSet();
                if (ids.Count > 0) where.Add("NOT " + HasAny(cmd.Connection!, ids));
            }
        if (q.OnlyBookmarked) where.Add("t.bookmarked = 1");
        if (!string.IsNullOrWhiteSpace(q.InFolder))
        {
            var prefix = q.InFolder.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
            where.Add("t.path LIKE $in ESCAPE '\\'");
            cmd.Parameters.AddWithValue("$in", EscapeLike(prefix) + "%");
        }
        if (!q.IncludeDisabled) where.Add("t.enabled = 1");
        if (q.ExcludeFolders != null)
        {
            int n = 0;
            foreach (var folder in q.ExcludeFolders.Where(f => !string.IsNullOrWhiteSpace(f)))
            {
                var prefix = folder.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
                where.Add($"t.path NOT LIKE $x{n} ESCAPE '\\'");
                cmd.Parameters.AddWithValue($"$x{n}", EscapeLike(prefix) + "%");
                n++;
            }
        }
        return where;
    }

    /// <summary>The path of every song in the library (for the folder tree and its counts).</summary>
    public IReadOnlyList<string> AllPaths()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT path FROM tracks";
        var list = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    /// <summary>How many songs are favourites (bookmarked).</summary>
    public int CountBookmarked()
    {
        using var c = Open();
        return (int)ScalarLong(c, "SELECT COUNT(*) FROM tracks WHERE bookmarked = 1");
    }

    /// <summary>Songs of the library that played, the last played first (each once).</summary>
    public IReadOnlyList<LibraryTrack> RecentlyPlayed(int limit = 300)
        => PlayedTracks("MAX(played_at)", limit);

    /// <summary>Songs of the library that played most often, the most played first.</summary>
    public IReadOnlyList<LibraryTrack> MostPlayed(int limit = 300)
        => PlayedTracks("COUNT(*)", limit);

    private IReadOnlyList<LibraryTrack> PlayedTracks(string measure, int limit)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {TrackColumns} {TrackFrom} " +
                          $"JOIN (SELECT path AS pp, {measure} AS m FROM plays GROUP BY path) x ON x.pp = t.path " +
                          "ORDER BY x.m DESC LIMIT $limit";
        cmd.Parameters.AddWithValue("$limit", limit);
        return ReadTracks(cmd, CategoryMap(c));
    }

    /// <summary>How many songs of the library have played at least once.</summary>
    public int CountPlayed()
    {
        using var c = Open();
        return (int)ScalarLong(c, "SELECT COUNT(DISTINCT p.path) FROM plays p JOIN tracks t ON t.path = p.path");
    }

    public LibraryTrack? Get(string path)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {TrackColumns} {TrackFrom} WHERE t.path = $p";
        cmd.Parameters.AddWithValue("$p", path);
        return ReadTracks(cmd, CategoryMap(c)).FirstOrDefault();
    }

    /// <summary>
    /// Tracks the auto scheduler may pick from: enabled and allowed for AUTO.
    /// Category 0 = any category of that kind; otherwise tracks that have the category or a subcategory of it.
    /// </summary>
    public IReadOnlyList<LibraryTrack> GetCandidates(TrackKind kind, int categoryId = 0, string? artist = null)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        var where = new List<string> { "t.kind = $kind", "t.enabled = 1", "t.auto_ok = 1" };
        cmd.Parameters.AddWithValue("$kind", (int)kind);
        if (categoryId != 0) where.Add(HasAny(c, new CategoryTree(CategoryMap(c).Values).WithBelow(categoryId)));
        if (!string.IsNullOrWhiteSpace(artist)) { where.Add("t.artist = $artist COLLATE NOCASE"); cmd.Parameters.AddWithValue("$artist", artist.Trim()); }
        cmd.CommandText = $"SELECT {TrackColumns} {TrackFrom} WHERE {string.Join(" AND ", where)}";
        return ReadTracks(cmd, CategoryMap(c));
    }

    private static List<LibraryTrack> ReadTracks(SqliteCommand cmd, IReadOnlyDictionary<int, Category> map)
    {
        var list = new List<LibraryTrack>();
        var tree = new CategoryTree(map.Values);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            long lastPlayed = r.GetInt64(19);
            var ids = ParseCats(r.GetString(22));
            if (ids.Count == 0 && r.GetInt32(8) != 0) ids.Add(r.GetInt32(8));
            var tags = new List<CategoryTag>();
            foreach (var id in ids)
                if (map.TryGetValue(id, out var cat)) tags.Add(new CategoryTag(id, tree.PathOf(id), cat.Color, cat.List));
            list.Add(new LibraryTrack
            {
                CategoryIds = ids,
                Tags = tags.OrderBy(t => t.List).ToList(),
                AutoPick = r.GetInt32(23) != 0,
                Path = r.GetString(0),
                Title = r.GetString(1),
                Artist = r.GetString(2),
                Album = r.GetString(3),
                Genre = r.GetString(4),
                Year = (uint)r.GetInt64(5),
                Duration = TimeSpan.FromMilliseconds(r.GetInt64(6)),
                Kind = (TrackKind)r.GetInt32(7),
                CategoryId = r.GetInt32(8),
                CategoryName = r.GetString(9),
                Enabled = r.GetInt32(10) != 0,
                Bookmarked = r.GetInt32(11) != 0,
                RepeatHours = r.GetInt32(12),
                RepeatDays = r.GetInt32(13),
                AvailableFrom = FromYmd(r.GetInt32(14)),
                AvailableTo = FromYmd(r.GetInt32(15)),
                Blocks = LibraryTrack.ParseBlocks(r.GetString(16)),
                Comment = r.GetString(17),
                PlayCount = r.GetInt32(18),
                LastPlayed = lastPlayed == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(lastPlayed).LocalDateTime,
                Added = DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(20)).LocalDateTime,
                ShuffleKey = r.GetDouble(21)
            });
        }
        return list;
    }

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static int ToYmd(DateTime? d) => d == null ? 0 : d.Value.Year * 10000 + d.Value.Month * 100 + d.Value.Day;

    private static DateTime? FromYmd(int v)
        => v == 0 ? null : new DateTime(v / 10000, v / 100 % 100, v % 100);

    // ------------------------------------------------------------------ editing

    /// <summary>Save every editable field of one track (tags are then protected from being overwritten by rescans).</summary>
    public void Update(LibraryTrack t)
    {
        using var c = Open();
        var map = CategoryMap(c);
        var ids = NormalizeCats(t.CategoryIds.Count > 0 ? t.CategoryIds : t.CategoryId != 0 ? new List<int> { t.CategoryId } : new List<int>(), map);
        t.CategoryIds = ids;
        t.CategoryId = ids.FirstOrDefault();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            UPDATE tracks SET title=$title, artist=$artist, album=$album, genre=$genre, year=$year,
                kind=$kind, category_id=$cat, cats=$cats, enabled=$en, auto_ok=$auto, bookmarked=$bm, rep_hours=$rh, rep_days=$rd,
                avail_from=$af, avail_to=$at, blocked=$blocked, comment=$comment, edited=1
            WHERE path=$path
            """;
        cmd.Parameters.AddWithValue("$path", t.Path);
        cmd.Parameters.AddWithValue("$title", t.Title);
        cmd.Parameters.AddWithValue("$artist", t.Artist);
        cmd.Parameters.AddWithValue("$album", t.Album);
        cmd.Parameters.AddWithValue("$genre", t.Genre);
        cmd.Parameters.AddWithValue("$year", (long)t.Year);
        cmd.Parameters.AddWithValue("$kind", (int)t.Kind);
        cmd.Parameters.AddWithValue("$cat", t.CategoryId);
        cmd.Parameters.AddWithValue("$cats", CatsText(ids));
        cmd.Parameters.AddWithValue("$auto", t.AutoPick ? 1 : 0);
        cmd.Parameters.AddWithValue("$en", t.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$bm", t.Bookmarked ? 1 : 0);
        cmd.Parameters.AddWithValue("$rh", t.RepeatHours);
        cmd.Parameters.AddWithValue("$rd", t.RepeatDays);
        cmd.Parameters.AddWithValue("$af", ToYmd(t.AvailableFrom));
        cmd.Parameters.AddWithValue("$at", ToYmd(t.AvailableTo));
        cmd.Parameters.AddWithValue("$blocked", LibraryTrack.SerializeBlocks(t.Blocks));
        cmd.Parameters.AddWithValue("$comment", t.Comment);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Apply the same change to many tracks. Returns how many rows were touched.</summary>
    public int MassUpdate(IEnumerable<string> paths, TrackPatch patch)
    {
        var sets = new List<string>();
        var values = new List<(string, object)>();
        if (patch.Kind != null) { sets.Add("kind = $kind"); values.Add(("$kind", (int)patch.Kind)); }
        if (patch.CategoryId != null)
        {
            sets.Add("category_id = $cat, cats = $cats");
            values.Add(("$cat", patch.CategoryId.Value));
            values.Add(("$cats", patch.CategoryId.Value == 0 ? "" : $"|{patch.CategoryId.Value}|"));
        }
        if (patch.Enabled != null) { sets.Add("enabled = $en"); values.Add(("$en", patch.Enabled.Value ? 1 : 0)); }
        if (patch.AutoPick != null) { sets.Add("auto_ok = $auto"); values.Add(("$auto", patch.AutoPick.Value ? 1 : 0)); }
        if (patch.Bookmarked != null) { sets.Add("bookmarked = $bm"); values.Add(("$bm", patch.Bookmarked.Value ? 1 : 0)); }
        if (patch.RepeatHours != null) { sets.Add("rep_hours = $rh"); values.Add(("$rh", patch.RepeatHours.Value)); }
        if (patch.RepeatDays != null) { sets.Add("rep_days = $rd"); values.Add(("$rd", patch.RepeatDays.Value)); }
        bool listChange = patch.SetLists is { Count: > 0 } || patch.AddCategories is { Count: > 0 } || patch.Kind != null;
        if (sets.Count == 0 && !listChange) return 0;

        var touchedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var maxPerList = listChange ? GetCategoryLists().ToDictionary(l => l.List, l => l.MaxPerTrack) : new Dictionary<int, int>();
        using var c = Open();
        var map = CategoryMap(c);
        using var tx = c.BeginTransaction();
        foreach (var path in paths)
        {
            if (sets.Count > 0)
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"UPDATE tracks SET {string.Join(", ", sets)} WHERE path = $path";
                foreach (var (k, v) in values) cmd.Parameters.AddWithValue(k, v);
                cmd.Parameters.AddWithValue("$path", path);
                if (cmd.ExecuteNonQuery() > 0) touchedPaths.Add(path);
            }
            if (!listChange) continue;

            List<int>? ids = null;
            var kind = TrackKind.Song;
            using (var q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT cats, category_id, kind FROM tracks WHERE path = $path";
                q.Parameters.AddWithValue("$path", path);
                using var r = q.ExecuteReader();
                if (r.Read())
                {
                    ids = ParseCats(r.GetString(0));
                    if (ids.Count == 0 && r.GetInt32(1) != 0) ids.Add(r.GetInt32(1));
                    kind = (TrackKind)r.GetInt32(2);
                }
            }
            if (ids == null) continue;
            var before = ids.ToList();
            if (patch.Kind != null && patch.Kind != kind) ids.Clear();       // the old kind's categories do not fit the new kind
            if (patch.SetLists != null)
                foreach (var (list, newIds) in patch.SetLists)
                {
                    ids.RemoveAll(id => map.TryGetValue(id, out var cat) && cat.List == list);
                    ids.AddRange(newIds);
                }
            if (patch.AddCategories != null) ids.AddRange(patch.AddCategories.Where(id => !ids.Contains(id)));
            ids = ids.Distinct().ToList();
            if ((patch.Kind ?? kind) == TrackKind.Song)
            {
                // in the lists changed here, a song keeps at most the list's number of values (the ones it had come first);
                // other lists stay as they are, even above a lowered maximum
                var changedLists = new HashSet<int>(patch.SetLists?.Keys ?? Enumerable.Empty<int>());
                foreach (var id in patch.AddCategories ?? new List<int>())
                    if (map.TryGetValue(id, out var added)) changedLists.Add(added.List);
                foreach (var (list, max) in maxPerList)
                {
                    if (!changedLists.Contains(list)) continue;
                    var inList = ids.Where(id => map.TryGetValue(id, out var cat) && cat.List == list).ToList();
                    foreach (var extra in inList.Skip(Math.Max(1, max))) ids.Remove(extra);
                }
            }
            if (ids.SequenceEqual(before)) continue;
            WriteCats(c, tx, path, ids, map);
            touchedPaths.Add(path);
        }
        tx.Commit();
        return touchedPaths.Count;
    }

    public int Delete(IEnumerable<string> paths)
    {
        int n = 0;
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var path in paths)
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM tracks WHERE path = $p";
            cmd.Parameters.AddWithValue("$p", path);
            n += cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return n;
    }

    /// <summary>Give every track a new random order key (the auto scheduler takes equal candidates in this order).</summary>
    public void ReshuffleAll()
    {
        using var c = Open();
        ReshuffleAllCore(c);
    }

    // ------------------------------------------------------------------ play history

    public void RecordPlayed(string path, DateTime? at = null)
    {
        long ts = new DateTimeOffset(at ?? DateTime.Now).ToUnixTimeSeconds();
        using var c = Open();
        using var tx = c.BeginTransaction();
        using (var u = c.CreateCommand())
        {
            u.Transaction = tx;
            u.CommandText = "UPDATE tracks SET last_played = $t, play_count = play_count + 1 WHERE path = $p";
            u.Parameters.AddWithValue("$t", ts);
            u.Parameters.AddWithValue("$p", path);
            u.ExecuteNonQuery();
        }
        using (var i = c.CreateCommand())
        {
            i.Transaction = tx;
            i.CommandText = "INSERT INTO plays (path, played_at) VALUES ($p, $t)";
            i.Parameters.AddWithValue("$p", path);
            i.Parameters.AddWithValue("$t", ts);
            i.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>The longest "rest after playing" of any track, in hours (0: none has one).</summary>
    public long LongestRestHours()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(MAX(rep_hours + 24 * rep_days), 0) FROM tracks";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    /// <summary>Everything that played in [from, to), oldest first, with the artist of each track.</summary>
    public IReadOnlyList<PlayRecord> GetPlays(DateTime from, DateTime to)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT p.path, COALESCE(t.artist, ''), p.played_at
            FROM plays p LEFT JOIN tracks t ON t.path = p.path
            WHERE p.played_at >= $f AND p.played_at < $t
            ORDER BY p.played_at
            """;
        cmd.Parameters.AddWithValue("$f", new DateTimeOffset(from).ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$t", new DateTimeOffset(to).ToUnixTimeSeconds());
        var list = new List<PlayRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new PlayRecord(r.GetString(0), r.GetString(1), DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(2)).LocalDateTime));
        return list;
    }

    // ------------------------------------------------------------------ linked artists

    /// <summary>Linked artists (e.g. a singer and their band) are kept apart by the scheduler like one artist.</summary>
    public void LinkArtists(string a, string b)
    {
        a = a.Trim(); b = b.Trim();
        if (a.Length == 0 || b.Length == 0 || string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return;
        using var c = Open();
        foreach (var (x, y) in new[] { (a, b), (b, a) })
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO artist_links (a, b) VALUES ($a, $b)";
            cmd.Parameters.AddWithValue("$a", x);
            cmd.Parameters.AddWithValue("$b", y);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Replace the set of artists linked to <paramref name="artist"/>.</summary>
    public void SetLinkedArtists(string artist, IEnumerable<string> linked)
    {
        artist = artist.Trim();
        if (artist.Length == 0) return;
        using (var c = Open())
        {
            using var del = c.CreateCommand();
            del.CommandText = "DELETE FROM artist_links WHERE a = $a OR b = $a";
            del.Parameters.AddWithValue("$a", artist);
            del.ExecuteNonQuery();
        }
        foreach (var l in linked) LinkArtists(artist, l);
    }

    public IReadOnlyList<string> GetLinkedArtists(string artist)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT b FROM artist_links WHERE a = $a ORDER BY b";
        cmd.Parameters.AddWithValue("$a", artist.Trim());
        var list = new List<string>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public IReadOnlyDictionary<string, HashSet<string>> GetAllLinks()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT a, b FROM artist_links";
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var a = r.GetString(0);
            if (!map.TryGetValue(a, out var set)) map[a] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(r.GetString(1));
        }
        return map;
    }
}
