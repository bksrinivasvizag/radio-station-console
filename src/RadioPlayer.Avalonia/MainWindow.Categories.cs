using RadioPlayer.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// Settings › Categories: the four song lists (Type, Language, Mood, Voice by default, renamable) with their values,
/// and one list per kind for jingles, sweepers and voice tracks.
/// </summary>
public partial class MainWindow
{
    /// <summary>Builds the page again from the library (names, values, counts).</summary>
    private void FillCategoriesPage()
    {
        if (CategoriesHost == null) return;
        IReadOnlyList<CategoryList> lists;
        CategoryTree tree;
        IReadOnlyDictionary<int, int> counts;
        try
        {
            lists = _library.GetCategoryLists();
            tree = _library.GetCategoryTree();
            counts = _library.CountInTree();
        }
        catch (Exception ex)
        {
            CategoriesHost.Children.Clear();
            CategoriesHost.Children.Add(CategoryUi.Warn("The library could not be read: " + ex.Message));
            return;
        }

        CategoriesHost.Children.Clear();
        var grid = new UniformGrid { Columns = 2 };
        foreach (var l in lists)
            grid.Children.Add(BuildListCard(l, tree.Rows.Where(r => r.Category.Kind == TrackKind.Song && r.Category.List == l.List).ToList(), counts));
        CategoriesHost.Children.Add(grid);

        CategoriesHost.Children.Add(CategoryUi.Section("Jingles, sweepers and voice tracks", 14));
        Info.AddTo(CategoriesHost, "One list per kind. A jingle can be in several categories. Right-click a value to rename it, give it a colour or delete it.\n\n" +
                                   "To fill categories with whole folders or with files, open Auto program › Database.");
        foreach (var kind in CategoryUi.ElementKinds)
            CategoriesHost.Children.Add(BuildKindRow(kind, tree.Rows.Where(r => r.Category.Kind == kind).ToList(), counts));
    }

    private static int CountOf(IReadOnlyDictionary<int, int> counts, int id) => counts.TryGetValue(id, out var n) ? n : 0;

    private Control BuildListCard(CategoryList list, List<CategoryRow> rows, IReadOnlyDictionary<int, int> counts)
    {
        var values = rows.Select(r => r.Category).ToList();
        var panel = new StackPanel();

        // name of the list, and how many values a track may have from it
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        Control per;
        if (list.List == 1)
        {
            var multi = new CheckBox { Content = "Up to 3 per track", IsChecked = list.MaxPerTrack > 1, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(multi, "Ticked: a track can have up to three values of this list (a song can be a Festival song and a Meditation). Tracks that already have more keep them.");
            multi.Click += (_, _) =>
            {
                list.MaxPerTrack = multi.IsChecked == true ? 3 : 1;
                _library.SaveCategoryList(list);
                CategoriesChanged();
            };
            per = multi;
        }
        else per = CategoryUi.Text("One per track", muted: true, size: 12);
        DockPanel.SetDock(per, Dock.Right);
        head.Children.Add(per);
        var name = new TextBox { Text = list.Name, FontWeight = FontWeight.SemiBold, MinWidth = 120, Margin = new Thickness(0, 0, 10, 0) };
        ToolTip.SetTip(name, $"List {list.List} name: rename it to suit the station");
        void SaveName()
        {
            var n = (name.Text ?? "").Trim();
            if (n.Length == 0) { name.Text = list.Name; return; }
            if (n == list.Name) return;
            list.Name = n;
            _library.SaveCategoryList(list);
            CategoriesChanged(refreshPage: false);
        }
        name.LostFocus += (_, _) => SaveName();
        name.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            SaveName();
            TopLevel.GetTopLevel(name)?.FocusManager?.ClearFocus();      // (WPF: Keyboard.ClearFocus)
        }, RoutingStrategies.Tunnel);
        head.Children.Add(name);
        panel.Children.Add(CategoryUi.Text($"List {list.List} name", muted: true, size: 11));
        panel.Children.Add(head);

        // the values
        var box = new ListBox { Height = 150 };
        foreach (var r in rows) box.Items.Add(ValueItem(r, CountOf(counts, r.Category.Id)));
        panel.Children.Add(box);

        var warn = CategoryUi.Warn("");
        warn.IsVisible = false;
        panel.Children.Add(warn);
        if (values.Count == 0 || values.All(v => CountOf(counts, v.Id) == 0))
            panel.Children.Add(CategoryUi.Help(values.Count == 0
                ? "No values yet. Press + Add. Clocks treat an empty list as “any”."
                : "Not set on any track yet. Clocks treat an empty list as “any”.", 6));

        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        Category? Picked() => (box.SelectedItem as Control)?.Tag as Category;
        var add = CategoryUi.Small("+ Add", (_, _) => AddCategoryValue(TrackKind.Song, list.List, list.Name, values));
        var rename = CategoryUi.Small("Rename", (_, _) => { if (Picked() is { } c) RenameCategoryValue(c); });
        var del = CategoryUi.Small("Delete", (_, _) => { if (Picked() is { } c) DeleteCategoryValue(c, CountOf(counts, c.Id)); });
        var up = CategoryUi.Small("↑", (_, _) => { if (Picked() is { } c) MoveCategoryValue(c, -1); }, "Move up");
        var down = CategoryUi.Small("↓", (_, _) => { if (Picked() is { } c) MoveCategoryValue(c, 1); }, "Move down");
        foreach (var b in new[] { add, rename, del, up, down }) buttons.Children.Add(b);
        panel.Children.Add(buttons);

        void Selected()
        {
            var c = Picked();
            rename.IsEnabled = up.IsEnabled = down.IsEnabled = c != null;
            int used = c == null ? 0 : CountOf(counts, c.Id);
            del.IsEnabled = c != null && used == 0;
            warn.Text = c != null && used > 0 ? $"“{c.Name}” can't be deleted: {used:N0} track{(used == 1 ? "" : "s")} use{(used == 1 ? "s" : "")} it. Give them another value first." : "";
            warn.IsVisible = (warn.Text ?? "").Length > 0;
        }
        box.SelectionChanged += (_, _) => Selected();
        box.DoubleTapped += (_, _) => { if (Picked() is { } c) RenameCategoryValue(c); };
        var menu = new ContextMenu();
        menu.Opening += (_, e) =>
        {
            if (Picked() is not { } c) { e.Cancel = true; return; }
            FillValueMenu(menu, c, CountOf(counts, c.Id));
        };
        box.ContextMenu = menu;
        Selected();
        if (_categoriesSelect is { } sel && values.FirstOrDefault(v => v.Id == sel) is { } again)
            box.SelectedItem = box.Items.OfType<Control>().FirstOrDefault(i => i.Tag == again);
        return CategoryUi.Card(panel);
    }

    /// <summary>A value as a line of its list (the list box's item, its Tag the value): the row stretches across the list.</summary>
    private static ListBoxItem ValueItem(CategoryRow r, int count)
        => new() { Content = ValueRow(r, count), Tag = r.Category, HorizontalContentAlignment = HorizontalAlignment.Stretch };

    private static Control ValueRow(CategoryRow r, int count)
    {
        var c = r.Category;
        var row = new DockPanel { Tag = c, LastChildFill = true };
        var n = CategoryUi.Text(count.ToString("N0"), muted: true, size: 12, wrap: false);
        DockPanel.SetDock(n, Dock.Right);
        row.Children.Add(n);
        var dot = CategoryUi.Dot(c.Color);
        dot.Margin = new Thickness(r.Depth * 16, 0, 7, 0);          // (a subcategory stands under its category)
        row.Children.Add(dot);
        var name = CategoryUi.Text(c.Name, wrap: false);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        if (c.IsDefault)
        {
            var star = CategoryUi.Text(" ★", size: 12, wrap: false);
            star.SetResourceReference(TextBlock.ForegroundProperty, "OnBrush");
            ToolTip.SetTip(star, "The default: the import offers it first for new tracks");
            DockPanel.SetDock(star, Dock.Right);
            row.Children.Add(star);
        }
        row.Children.Add(name);
        ToolTip.SetTip(row, $"{r.Path}: {count:N0} track{(count == 1 ? "" : "s")}");
        return row;
    }

    private const int MostChips = 40;

    private Control BuildKindRow(TrackKind kind, List<CategoryRow> rows, IReadOnlyDictionary<int, int> counts)
    {
        var values = rows.Select(r => r.Category).ToList();
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var label = CategoryUi.Text(CategoryUi.KindPlural(kind), muted: true, wrap: false);
        label.Width = 110;
        label.VerticalAlignment = VerticalAlignment.Top;
        label.Margin = new Thickness(0, 3, 0, 0);
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        var chips = new WrapPanel();
        foreach (var r in rows.Take(MostChips))
        {
            var c = r.Category;
            int used = CountOf(counts, c.Id);
            var chip = CategoryUi.Chip(r.Path + (c.IsDefault ? " ★" : ""), c.Color, tip: $"{r.Path}: {used:N0} track{(used == 1 ? "" : "s")}. Right-click for more.");
            chip.Cursor = new Cursor(StandardCursorType.Hand);
            var chipMenu = new ContextMenu();
            chipMenu.Opening += (_, _) => FillValueMenu(chipMenu, c, used, withRename: true);
            chip.ContextMenu = chipMenu;
            // a click opens the same menu
            chip.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                FillValueMenu(chipMenu, c, used, withRename: true);
                chipMenu.Open(chip);
            };
            chips.Children.Add(chip);
        }
        var add = CategoryUi.Small("+ Add", (_, _) => AddCategoryValue(kind, 1, CategoryUi.KindPlural(kind), values));
        add.Padding = new Thickness(8, 1, 8, 1);
        add.Margin = new Thickness(0, 0, 0, 6);
        if (rows.Count > MostChips)
        {
            var more = CategoryUi.Text($"and {rows.Count - MostChips:N0} more, in Auto program › Database", muted: true, size: 12, wrap: false);
            more.Margin = new Thickness(0, 0, 8, 6);
            chips.Children.Add(more);
        }
        chips.Children.Add(add);
        row.Children.Add(chips);
        return row;
    }

    private void FillValueMenu(ContextMenu menu, Category c, int used, bool withRename = false)
    {
        menu.Items.Clear();
        if (withRename)
        {
            var rename = new MenuItem { Header = "Rename…" };
            rename.Click += (_, _) => RenameCategoryValue(c);
            menu.Items.Add(rename);
        }
        var sub = new MenuItem { Header = "New subcategory…" };
        ToolTip.SetTip(sub, "A value inside this one: whoever asks for this one gets its subcategories too");
        sub.Click += (_, _) => AddCategoryValue(c.Kind, c.List, c.Name, Array.Empty<Category>(), c);
        menu.Items.Add(sub);
        var def = new MenuItem { Header = "Default for new tracks", ToggleType = MenuItemToggleType.CheckBox, IsChecked = c.IsDefault };
        ToolTip.SetTip(def, "The import offers this value first");
        def.Click += (_, _) => { _library.SetDefaultCategory(c.Id, !c.IsDefault); _categoriesSelect = c.Id; CategoriesChanged(); };
        menu.Items.Add(def);
        menu.Items.Add(CategoryUi.ColorMenu(c.Color, hex => { _library.SetCategoryColor(c.Id, hex); _categoriesSelect = c.Id; CategoriesChanged(); }));
        var show = new MenuItem { Header = $"Show its tracks in the Library ({used:N0})", IsEnabled = used > 0 };
        show.Click += (_, _) => ShowCategoryInLibrary(c);
        menu.Items.Add(show);
        if (withRename)
        {
            menu.Items.Add(new Separator());
            var del = new MenuItem
            {
                Header = used > 0 ? $"Delete (not while {used:N0} track{(used == 1 ? "" : "s")} use it)" : "Delete",
                IsEnabled = used == 0
            };
            del.Click += (_, _) => DeleteCategoryValue(c, used);
            menu.Items.Add(del);
        }
    }

    private int? _categoriesSelect;

    private void AddCategoryValue(TrackKind kind, int list, string listName, IReadOnlyList<Category> values, Category? under = null)
    {
        var name = CategoryUi.AskName(DialogOwner, _library, under == null ? "Add a value" : "New subcategory",
            under == null ? $"New value for “{listName}”:" : $"Name of the new subcategory of “{listName}”:", kind, list, parentId: under?.Id ?? 0);
        if (name == null) return;
        var c = _library.AddCategory(name, kind, under?.Color ?? CategoryUi.NextColor(values.Where(v => v.ParentId == 0)), list, under?.Id ?? 0);
        _categoriesSelect = c.Id;
        CategoriesChanged();
    }

    private void RenameCategoryValue(Category c)
    {
        var name = CategoryUi.AskName(DialogOwner, _library, "Rename", $"New name for “{c.Name}”:", c.Kind, c.List, c.Name, c.Id, c.ParentId);
        if (name == null || name == c.Name) return;
        _library.RenameCategory(c.Id, name);
        _categoriesSelect = c.Id;
        CategoriesChanged();
    }

    private void MoveCategoryValue(Category c, int delta)
    {
        _library.MoveCategory(c.Id, delta);
        _categoriesSelect = c.Id;
        CategoriesChanged();
    }

    private void DeleteCategoryValue(Category c, int used)
    {
        // counted again: the page may have been open while the Library or an import changed tracks
        used = CountOf(_library.CountInTree(), c.Id);
        var gone = _library.GetCategoryTree(c.Kind).WithBelow(c.Id);
        if (used > 0)
        {
            Ui.Warn(DialogOwner, $"“{c.Name}” can't be deleted: {used:N0} track{(used == 1 ? "" : "s")} use{(used == 1 ? "s" : "")} it. Give them another value first.");
            return;
        }
        string msg = $"Delete “{c.Name}”" + (gone.Count == 1 ? "?" : $" with its {gone.Count - 1:N0} subcategor{(gone.Count == 2 ? "y" : "ies")}?");
        if (_program.Data.Uses(gone)) msg += "\nClock lines or category rules use it; they will then ignore it.";
        if (!Ui.Confirm(DialogOwner, msg)) return;
        _library.DeleteCategory(c.Id);
        _categoriesSelect = null;
        CategoriesChanged();
    }

    /// <summary>Something about the categories changed: the page, the Library's filters and columns and an open Auto program window follow.</summary>
    private void CategoriesChanged(bool refreshPage = true)
    {
        if (refreshPage) FillCategoriesPage();
        RefreshCategoryFilter();
        RunSearch();
        _autoWindow?.CategoriesChanged();
        _autoView?.CategoriesChanged();
    }
}
