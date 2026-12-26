using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The category fields of a track: for songs one row per list (chips with ✕ and "+ Add" for a list that takes several values,
/// a drop-down with "(none)" for a list that takes one); for jingles, sweepers and voice tracks one row of chips.
/// With ticks (mass change) each row has a tick box: only ticked lists are changed.
/// </summary>
public sealed class CategoryPicker
{
    private readonly LibraryService _lib;
    private readonly bool _ticks;
    private readonly int? _onlyList;
    private IReadOnlyList<CategoryList> _lists = Array.Empty<CategoryList>();
    private List<Category> _cats = new();
    private CategoryTree _tree = new(Array.Empty<Category>());
    private readonly Dictionary<int, List<int>> _chosen = new();
    private readonly Dictionary<int, bool> _ticked = new();
    private readonly Dictionary<int, bool> _addMode = new();

    public StackPanel Panel { get; } = new();
    public TrackKind Kind { get; private set; }
    public double LabelWidth { get; set; } = 130;
    public event Action? Changed;

    public CategoryPicker(LibraryService lib, bool ticks = false, int? onlyList = null)
    {
        _lib = lib;
        _ticks = ticks;
        _onlyList = onlyList;
    }

    public void Load(TrackKind kind, IEnumerable<int> ids)
    {
        Kind = kind;
        _lists = _lib.GetCategoryLists();
        _tree = _lib.GetCategoryTree(kind);
        _cats = _tree.Rows.Select(r => r.Category).ToList();
        _chosen.Clear();
        foreach (var id in ids)
            if (_cats.FirstOrDefault(c => c.Id == id) is { } c)
            {
                var l = ListOf(c);
                if (!_chosen.TryGetValue(l, out var list)) _chosen[l] = list = new List<int>();
                if (!list.Contains(id)) list.Add(id);
            }
        Build();
    }

    private int ListOf(Category c) => Kind == TrackKind.Song ? c.List : 1;

    private IEnumerable<int> ListNumbers
        => Kind != TrackKind.Song ? new[] { 1 } : _onlyList is { } only ? new[] { only } : Enumerable.Range(1, CategoryList.Count);

    public int MaxOf(int list) => Kind == TrackKind.Song ? Math.Max(1, _lists.FirstOrDefault(l => l.List == list)?.MaxPerTrack ?? 1) : int.MaxValue;

    public string NameOf(int list) => Kind == TrackKind.Song ? CategoryUi.ListName(_lists, list) : "Categories";

    private List<int> Chosen(int list)
    {
        if (!_chosen.TryGetValue(list, out var l)) _chosen[list] = l = new List<int>();
        return l;
    }

    private void Build()
    {
        Panel.Children.Clear();
        foreach (var list in ListNumbers)
        {
            var values = _cats.Where(c => ListOf(c) == list).ToList();
            var field = MaxOf(list) > 1 ? ChipField(list, values) : ComboField(list, values);
            Control label;
            if (_ticks)
            {
                int l = list;
                var cb = new CheckBox { Content = NameOf(list), IsChecked = _ticked.TryGetValue(list, out var t) && t, VerticalAlignment = VerticalAlignment.Center };
                cb.Click += (_, _) => { _ticked[l] = cb.IsChecked == true; Changed?.Invoke(); };
                label = cb;
            }
            else
            {
                var tb = CategoryUi.Text(NameOf(list), muted: true, wrap: false);
                tb.VerticalAlignment = MaxOf(list) > 1 ? VerticalAlignment.Top : VerticalAlignment.Center;
                tb.Margin = new Thickness(0, MaxOf(list) > 1 ? 3 : 0, 0, 0);
                label = tb;
            }
            var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(label);
            Grid.SetColumn(field, 1);
            g.Children.Add(field);
            Panel.Children.Add(g);
        }
    }

    private void Touch(int list)
    {
        if (_ticks) _ticked[list] = true;
        Build();
        Changed?.Invoke();
    }

    private Control ChipField(int list, List<Category> values)
    {
        var wrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var chosen = Chosen(list);
        foreach (var id in chosen.ToList())
        {
            var c = values.FirstOrDefault(v => v.Id == id);
            if (c == null) continue;
            wrap.Children.Add(CategoryUi.Chip(_tree.PathOf(id), c.Color, () => { chosen.Remove(id); Touch(list); }));
        }
        int max = MaxOf(list);
        var rest = values.Where(v => !chosen.Contains(v.Id)).ToList();
        if (values.Count == 0)
            wrap.Children.Add(Hint("No values yet: add them in Auto program › Database."));
        else if (chosen.Count < max && rest.Count > 0)
        {
            var add = new Button { Content = "+ Add", Theme = Ui.Theme("SmallButton"), Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 6, 6) };
            add.Click += (_, _) =>
            {
                if (values.Count > 20 || values.Any(v => v.ParentId != 0))        // (too many for a menu: the tree, with a search)
                {
                    var over = (TopLevel.GetTopLevel(add) as Window)!;
                    var ids = LibraryChooser.Categories(over, _lib, Kind, list, NameOf(list), chosen, null);
                    if (ids == null) return;
                    if (ids.Count > max) Ui.Warn(over, $"Up to {max} can be chosen here. Taken: {string.Join(", ", ids.Take(max).Select(_tree.PathOf))}.");
                    chosen.Clear();
                    chosen.AddRange(ids.Take(max));
                    Touch(list);
                    return;
                }
                var menu = new ContextMenu();
                foreach (var v in rest)
                {
                    var head = new StackPanel { Orientation = Orientation.Horizontal };
                    head.Children.Add(CategoryUi.Dot(v.Color));
                    head.Children.Add(new TextBlock { Text = v.Name });
                    var item = new MenuItem { Header = head };
                    item.Click += (_, _) => { chosen.Add(v.Id); Touch(list); };
                    menu.Items.Add(item);
                }
                menu.Open(add);
            };
            wrap.Children.Add(add);
        }
        if (max != int.MaxValue) wrap.Children.Add(Hint(max > 1 ? $"up to {max}" : "one"));
        if (_ticks && max > 1)
        {
            var mode = Ui.Combo(new[] { false, true }, _addMode.TryGetValue(list, out var a) && a, v => v ? "add to theirs" : "replace theirs");
            mode.Margin = new Thickness(10, 0, 0, 6);
            mode.MinWidth = 120;
            mode.SelectionChanged += (_, _) => { _addMode[list] = Ui.Picked<bool>(mode); if (_ticks) _ticked[list] = true; Build(); Changed?.Invoke(); };
            wrap.Children.Add(mode);
        }
        return wrap;
    }

    private static TextBlock Hint(string text)
    {
        var t = CategoryUi.Text(text, muted: true, size: 11, wrap: false);
        t.Margin = new Thickness(4, 0, 0, 6);
        return t;
    }

    private Control ComboField(int list, List<Category> values)
    {
        var box = new ComboBox { DisplayMemberBinding = new Binding(nameof(ComboItem<int>.Text)) };
        box.Items.Add(new ComboItem<int>(0, "(none)"));
        foreach (var v in values) box.Items.Add(new ComboItem<int>(v.Id, _tree.PathOf(v.Id)));
        int sel = Chosen(list).FirstOrDefault();
        box.SelectedItem = box.Items.OfType<ComboItem<int>>().FirstOrDefault(i => i.Value == sel) ?? box.Items[0];
        if (values.Count == 0) ToolTip.SetTip(box, "No values yet: add them in Auto program › Database.");
        box.SelectionChanged += (_, _) =>
        {
            int id = (box.SelectedItem as ComboItem<int>)?.Value ?? 0;
            var chosen = Chosen(list);
            chosen.Clear();
            if (id != 0) chosen.Add(id);
            if (_ticks) _ticked[list] = true;
            Changed?.Invoke();
            // (no rebuild: the drop-down keeps its own state)
            if (_ticks) foreach (var cb in Panel.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<CheckBox>()).Where(c => Equals(c.Content, NameOf(list)))) cb.IsChecked = true;
        };
        return box;
    }

    /// <summary>Every chosen category (all lists).</summary>
    public List<int> Selected => ListNumbers.SelectMany(Chosen).ToList();

    public bool AnyTicked => _ticks && ListNumbers.Any(l => _ticked.TryGetValue(l, out var t) && t);

    /// <summary>Puts the ticked lists into a mass change.</summary>
    public void FillPatch(TrackPatch p, bool all = false)
    {
        foreach (var list in ListNumbers)
        {
            if (_ticks && !all && !(_ticked.TryGetValue(list, out var t) && t)) continue;
            var ids = Chosen(list).ToList();
            if (_addMode.TryGetValue(list, out var add) && add && MaxOf(list) > 1)
            {
                (p.AddCategories ??= new List<int>()).AddRange(ids);
                continue;
            }
            (p.SetLists ??= new Dictionary<int, List<int>>())[list] = ids;
        }
    }
}
