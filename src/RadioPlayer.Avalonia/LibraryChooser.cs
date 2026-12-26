using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The windows to choose from the library: categories with their subcategories (a clock line), and folders with their subfolders
/// (a clock line, or folders that fill a category of the database). Several can be ticked; a box finds a name.
/// </summary>
public static class LibraryChooser
{
    /// <summary>What "Add a folder" in the database asks for.</summary>
    /// <param name="Where">Into the chosen category itself, a new subcategory of it for each folder, or a new main category for each.</param>
    public sealed record FolderPlan(IReadOnlyList<string> Folders, Place Where, int Levels);
    public enum Place { Itself, NewSub, NewMain }

    /// <summary>Categories used like folders: a row of the playlist, or a line of a schedule, for each.</summary>
    /// <param name="Sources">What stands for the folder's path (<see cref="CategorySource"/>).</param>
    /// <param name="AllSongs">Not a row that plays some songs in turn, but every song by itself.</param>
    public sealed record SourcePlan(IReadOnlyList<string> Sources, FolderEntryOptions Options, bool AllSongs);

    /// <summary>"From the database": categories of any kind for the playlist (with <paramref name="options"/>: how they play) or for a schedule. Null = cancelled.</summary>
    public static SourcePlan? FromDatabase(Window owner, LibraryService lib, string title, FolderEntryOptions? options, Action? openDatabase)
    {
        var all = lib.GetCategoryTree();
        var counts = lib.CountInTree();
        var lists = lib.GetCategoryLists();
        var tree = new TreeList(ticks: true);
        var places = lists.Select(l => (Kind: TrackKind.Song, l.List, Text: $"Songs: {l.Name}")).Concat(CategoryUi.ElementKinds.Select(k => (Kind: k, List: 1, Text: CategoryUi.KindPlural(k))))
                          .Where(p => p is { Kind: TrackKind.Song, List: 1 } || all.Rows.Any(r => r.Category.Kind == p.Kind && r.Category.List == p.List)).ToList();
        void Fill((TrackKind Kind, int List, string Text) p)
            => tree.Set(TreeModel.Categories(all.Rows.Select(r => r.Category), counts, p.Kind, p.List));
        Fill(places[0]);

        var what = Ui.Combo(places, places[0], p => p.Text);
        ToolTip.SetTip(what, "Which part of the database");
        what.Margin = new Thickness(0, 0, 10, 0);
        what.IsVisible = places.Count > 1;

        StackPanel? play = null;
        ComboBox? how = null, order = null;
        if (options != null)
        {
            play = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var numbers = new[] { 1, 2, 3, 4, 5, 6, 8, 10, 15, 20, 0, -1 };
            how = Ui.Combo(numbers, options.How == "count" && numbers.Contains(options.N) ? options.N : 1, n => n switch
            {
                0 => "All its songs, each time",
                -1 => "Every song as a row of its own",
                _ => $"{n} song{(n == 1 ? "" : "s")} each time"
            });
            order = Ui.Combo(new[] { "random", "name" }, options.Order == "name" ? "name" : "random", o => o == "name" ? "By name (1, 2, 3…)" : "At random");
            play.Children.Add(Ui.Row("Play", how, 110, 6));
            play.Children.Add(Ui.Row("Order", order, 110, 0));
        }

        bool toDatabase = false;
        Window? win = null;
        var db = Ui.Button("Open the database…", (_, _) => { toDatabase = true; win!.Close(false); });
        ToolTip.SetTip(db, "Make categories and subcategories there, and put songs into them");
        if (openDatabase == null) db.IsVisible = false;
        win = Build(owner, title, options == null ? WindowHelp.FromDatabaseLine : WindowHelp.FromDatabase, tree, "Find a category", play, db,
                    "The database has no categories yet.\n\nMake them in Auto program › Database, and put songs into them.", needOne: true, before: what);
        what.SelectionChanged += (_, _) => Dispatcher.UIThread.Post(() => { Fill(Ui.Picked<(TrackKind, int, string)>(what)); tree.RaiseTicks(); });
        bool ok = Ui.ShowDialog(win, owner) == true;
        if (toDatabase) openDatabase?.Invoke();
        if (!ok) return null;

        // (ticks of every part count, also of the ones not shown now; a ticked one covers what is under it)
        var picked = new List<string>();
        foreach (var p in places)
        {
            Fill(p);
            picked.AddRange(tree.Model.Chosen().Select(id => CategorySource.Make(all.Get(int.Parse(id))!, all)));
        }
        var own = (options ?? new FolderEntryOptions()).Copy();
        int k = how == null ? 1 : Ui.Picked<int>(how);
        own.How = k > 0 ? "count" : "all";
        if (k > 0) own.N = k;
        own.Order = order == null ? "random" : Ui.Picked<string>(order) ?? "random";
        return new SourcePlan(picked, own.Clean(), k < 0);
    }

    /// <summary>The categories of one list. Null = cancelled (or the Database tab was opened instead).</summary>
    /// <param name="openDatabase">Shows the Database tab; null: the window has no button for it.</param>
    /// <param name="make">Makes a new category under the given one (0: a main category) and returns its number (0: not made); null: no buttons for it.</param>
    public static List<int>? Categories(Window owner, LibraryService lib, TrackKind kind, int list, string listName, IEnumerable<int> chosen, Action? openDatabase,
        Func<Window, int, int>? make = null)
    {
        var tree = new TreeList(ticks: true);
        foreach (int id in chosen) tree.Model.Ticked.Add(id.ToString());
        tree.Set(TreeModel.Categories(lib.GetCategories(), lib.CountInTree(), kind, list));
        Start(tree);

        bool toDatabase = false;
        Window? win = null;
        var db = Ui.Button("Open the database…", (_, _) => { toDatabase = true; win!.Close(false); });
        ToolTip.SetTip(db, "Make categories and subcategories there, and fill them with folders and files");
        if (openDatabase == null) db.IsVisible = false;
        string what = LibraryDialogs.KindName(kind).ToLowerInvariant();
        Control left = db;
        if (make != null)
        {
            void Make(int parent)
            {
                int id = make(win!, parent);
                if (id == 0) return;
                tree.Model.Ticked.Add(id.ToString());
                tree.Set(TreeModel.Categories(lib.GetCategories(), lib.CountInTree(), kind, list), id.ToString());
                tree.RaiseTicks();
            }
            var sub = Ui.Button("+ Subcategory", (_, _) => Make(int.Parse(tree.Selected!.Id)));
            ToolTip.SetTip(sub, "Make a category inside the chosen one");
            sub.IsEnabled = false;
            tree.Picked += () => sub.IsEnabled = tree.Selected != null;
            var both = new StackPanel { Orientation = Orientation.Horizontal };
            both.Children.Add(Ui.Button("+ Category", (_, _) => Make(0)));
            both.Children.Add(sub);
            left = both;
        }
        win = Build(owner, make != null ? $"Put {what} into categories" : kind == TrackKind.Song ? $"Choose {what}: {listName}" : $"Choose {what}",
                    make != null ? WindowHelp.PutInCategory : WindowHelp.ChooseCategory, tree, "Find a category", null, left,
                    $"The database has no {(kind == TrackKind.Song ? $"“{listName}” " : CategoryUi.KindOne(kind).ToLowerInvariant() + " ")}categories yet.\n\n" +
                    (make != null ? "Press “+ Category” and type a name." : "Open the database to make them and to put songs into them."), needOne: make != null);
        bool ok = Ui.ShowDialog(win, owner) == true;
        if (toDatabase) openDatabase?.Invoke();
        return ok ? tree.Model.Chosen().Select(int.Parse).ToList() : null;
    }

    /// <summary>Folders of the library, for a clock line. Null = cancelled.</summary>
    public static List<string>? Folders(Window owner, LibraryService lib, IReadOnlyList<string> roots, IEnumerable<string> chosen)
    {
        var (tree, other) = FolderTree(owner, lib, roots, chosen);
        var win = Build(owner, "Choose folders", WindowHelp.ChooseFolder, tree, "Find a folder", null, other,
                        "The library has no folders yet. Add a music folder in the Library tab, or press “Another folder…”.");
        return Ui.ShowDialog(win, owner) == true ? tree.Model.Chosen().ToList() : null;
    }

    /// <summary>Folders that fill the database. <paramref name="category"/> = the category chosen there now ("" = none).</summary>
    public static FolderPlan? ForDatabase(Window owner, LibraryService lib, IReadOnlyList<string> roots, TrackKind kind, string category)
    {
        var (tree, other) = FolderTree(owner, lib, roots, Array.Empty<string>());
        var places = category.Length == 0 ? new[] { Place.NewMain } : new[] { Place.Itself, Place.NewSub, Place.NewMain };
        var where = Ui.Combo(places, places[0], p => p switch
        {
            Place.Itself => $"“{category}” itself",
            Place.NewSub => $"A new subcategory of “{category}” for each folder",
            _ => "A new category for each folder"
        });
        var levels = Ui.Combo(new[] { CategoryFolder.AllLevels, 1, 0 }, CategoryFolder.AllLevels, l => l switch
        {
            CategoryFolder.AllLevels => "Become subcategories, on every level",
            1 => "Become subcategories, only the first level",
            _ => "No subcategories: all files go into the category"
        });
        var options = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        options.Children.Add(Ui.Row("Put them in", where, 110, 6));
        options.Children.Add(Ui.Row("Their subfolders", levels, 110, 0));
        if (kind != TrackKind.Song)
            options.Children.Add(CategoryUi.Help($"Files the library counts as songs become {LibraryDialogs.KindName(kind).ToLowerInvariant()}.", 8));
        var win = Build(owner, $"Add folders to the database: {LibraryDialogs.KindName(kind).ToLowerInvariant()}", WindowHelp.DatabaseFolder, tree, "Find a folder", options, other,
                        "The library has no folders yet. Press “Another folder…”.", needOne: true);
        return Ui.ShowDialog(win, owner) == true ? new FolderPlan(tree.Model.Chosen(), Ui.Picked<Place>(where), Ui.Picked<int>(levels)) : null;
    }

    private static (TreeList Tree, Button Other) FolderTree(Window owner, LibraryService lib, IReadOnlyList<string> roots, IEnumerable<string> chosen)
    {
        var tree = new TreeList(ticks: true);
        foreach (var f in chosen) tree.Model.Ticked.Add(f);
        var songs = lib.AllPaths();
        tree.Set(TreeModel.Folders(roots, songs, tree.Model.Ticked.ToList()));
        if (roots.Count == 1) tree.Model.Open.Add(roots[0]);
        Start(tree);
        var other = Ui.Button("Another folder…", (s, _) =>
        {
            if (Ui.PickFolders(TopLevel.GetTopLevel((Control)s!) as Window, "Choose a folder") is not { Length: > 0 } picked) return;
            foreach (var f in picked) tree.Model.Ticked.Add(System.IO.Path.TrimEndingDirectorySeparator(f));
            tree.Set(TreeModel.Folders(roots, songs, tree.Model.Ticked.ToList()), System.IO.Path.TrimEndingDirectorySeparator(picked[0]));
            tree.RaiseTicks();
        });
        ToolTip.SetTip(other, "A folder that is not in this list");
        return (tree, other);
    }

    /// <summary>The ticked rows show when the window opens.</summary>
    private static void Start(TreeList tree)
    {
        foreach (var id in tree.Model.Ticked) tree.Model.Reveal(id);
        tree.Draw();
    }

    private static Window Build(Window owner, string title, string help, TreeList tree, string find, Control? options, Control left, string empty, bool needOne = false,
        Control? before = null)
    {
        var search = new TextBox { MinHeight = 26, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(search, find + ": type a part of its name");
        search.TextChanged += (_, _) => { tree.Model.Filter = search.Text ?? ""; tree.Draw(); };
        var icon = new Icon { Kind = "search", Width = 15, Height = 15, Margin = new Thickness(2, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Icon.ForegroundProperty, "MutedBrush");
        var top = new DockPanel { Margin = new Thickness(0, 0, 34, 8) };                 // (the ⓘ stands in the corner)
        if (before != null)
        {
            DockPanel.SetDock(before, Dock.Left);
            top.Children.Add(before);
        }
        DockPanel.SetDock(icon, Dock.Left);
        top.Children.Add(icon);
        top.Children.Add(search);

        var ok = Ui.Button("OK", null, primary: true, minWidth: 80);
        ok.IsDefault = true;
        var cancel = Ui.Button("Cancel", null, minWidth: 80);
        cancel.IsCancel = true;
        var chosen = CategoryUi.Text("", size: 12, wrap: false);
        chosen.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
        chosen.Margin = new Thickness(10, 0, 0, 0);
        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        DockPanel.SetDock(left, Dock.Left);
        bar.Children.Add(left);
        DockPanel.SetDock(chosen, Dock.Left);
        bar.Children.Add(chosen);
        ok.Margin = new Thickness(0);
        DockPanel.SetDock(ok, Dock.Right);
        bar.Children.Add(ok);
        DockPanel.SetDock(cancel, Dock.Right);
        bar.Children.Add(cancel);

        var none = CategoryUi.Text(empty, muted: true);
        none.TextAlignment = TextAlignment.Center;
        none.HorizontalAlignment = HorizontalAlignment.Center;
        none.Margin = new Thickness(36, 0, 36, 0);
        none.IsHitTestVisible = false;
        var middle = new Grid();
        middle.Children.Add(tree.Box);
        middle.Children.Add(none);

        var root = new DockPanel { Margin = new Thickness(16, 12, 16, 14) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        if (options != null)
        {
            DockPanel.SetDock(options, Dock.Bottom);
            root.Children.Add(options);
        }
        root.Children.Add(middle);

        void Count()
        {
            int n = before == null ? tree.Model.Chosen().Count : tree.Model.Ticked.Count;      // (with several parts, the ticks of all of them)
            chosen.Text = n == 0 ? "" : $"{n} chosen";
            ok.IsEnabled = !needOne || n > 0;
            none.IsVisible = tree.Model.Rows.Count == 0;
        }
        tree.TicksChanged += Count;
        Count();

        var win = Ui.Dialog(owner, title, 560, 600, root);
        win.MinHeight = 380;
        win.MinWidth = 440;
        CornerHelp.Attach(win, help);
        ok.Click += (_, _) => win.Close(true);
        cancel.Click += (_, _) => win.Close(false);
        win.Loaded += (_, _) => search.Focus();
        return win;
    }
}
