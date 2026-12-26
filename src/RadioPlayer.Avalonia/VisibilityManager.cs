using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// Hides and shows the controls the user chose (Core <see cref="ControlVisibility"/>) and offers the ways to change it:
/// right-click a control, right-click the header of a list (its columns), Ctrl+Shift+H (⇧⌘H on a Mac), or Settings › Show / hide.
/// </summary>
public sealed class VisibilityManager
{
    public sealed record Entry(string Key, string Group, string Label, Control Element);
    /// <summary>One line of the show / hide list: a control or a list column.</summary>
    public sealed record Option(string Key, string Group, string Label);

    private sealed class GridInfo
    {
        public string Key = "";
        public string Group = "";
        public readonly List<(string Key, string Label)> Columns = new();
        public WeakReference<DataGrid>? Grid;
        /// <summary>The columns that have no room now (see <see cref="NoRoomFor"/>).</summary>
        public readonly HashSet<string> Away = new();
        /// <summary>Each column's width and place as made (for "Reset the widths and order").</summary>
        public readonly List<(DataGridLength Width, int Order)> Made = new();
    }

    /// <summary>Groups that stay visible in the "Simple view" preset.</summary>
    private static readonly HashSet<string> SimpleGroups = new(StringComparer.OrdinalIgnoreCase)
        { "Now playing", "Transport", "Playlist", "Levels", "Station" };

    private readonly Window _window;
    private readonly ControlVisibility _vis;
    private readonly List<Entry> _entries = new();
    private readonly Dictionary<string, GridInfo> _grids = new();
    private readonly List<Option> _extras = new();
    /// <summary>The grids whose header menu and column tracking are hooked up: which manager has each, and the list it shows now.</summary>
    private sealed class GridHook
    {
        public required VisibilityManager Owner;
        public required GridInfo Info;
    }

    private static readonly ConditionalWeakTable<DataGrid, GridHook> Hooks = new();

    // WPF gave every column header of a list this menu (its ColumnHeaderStyle). Here every column header passes a right-click to
    // its list's manager first, before the list's own menu (a class handler runs on the header, before the list sees the event).
    static VisibilityManager()
        => Control.ContextRequestedEvent.AddClassHandler<DataGridColumnHeader>((header, e) => OnHeaderContext(header, e));

    public IReadOnlyList<Entry> Entries => _entries;
    public ControlVisibility Visibility => _vis;

    /// <summary>Opens the show / hide list (the main window points it at its Settings page). Null: a window of its own.</summary>
    public Action? OpenOptions { get; set; }

    /// <summary>
    /// The operator lock: true when showing or hiding something has to ask for the PIN first (null: never).
    /// <see cref="Unlock"/> then asks it: true when the right PIN was typed.
    /// </summary>
    public Func<bool>? Locked { get; set; }
    public Func<bool>? Unlock { get; set; }

    /// <summary>Not locked, or unlocked now with the PIN.</summary>
    private bool Allowed() => Locked?.Invoke() != true || Unlock?.Invoke() == true;

    /// <summary>A short message for the status line ("… hidden — bring it back in Settings › Show / hide").</summary>
    public event Action<string>? Message;

    /// <summary>A list column was made wider or narrower or moved (the window saves the settings).</summary>
    public event Action? ColumnLayoutChanged;

    public VisibilityManager(Window window, ControlVisibility vis)
    {
        _window = window;
        _vis = vis;
        Collect(window);
        _vis.Changed += Apply;
        window.AddHandler(InputElement.PointerReleasedEvent, OnRightClick, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.H && e.KeyModifiers == (Ui.CmdKey | KeyModifiers.Shift))
            {
                ShowOptions();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        Apply();
    }

    /// <summary>Takes in the marked controls of a part made in code after the window was made, and applies the saved choices to them.</summary>
    public void CollectFrom(AvaloniaObject root)
    {
        Collect(root);
        Apply();
    }

    private void Collect(AvaloniaObject root)
    {
        if (Vis.Describe(root) is { } d && root is Control c)
            _entries.Add(new Entry(d.Key, d.Group, d.Label, c));
        if (root is ILogical logical)
            foreach (var child in logical.GetLogicalChildren().OfType<AvaloniaObject>().ToList())
                Collect(child);
    }

    /// <summary>Every line of the show / hide list, controls first (each key once), then the columns of each list.</summary>
    public IReadOnlyList<Option> Options()
    {
        var list = new List<Option>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in _entries)
            if (seen.Add(e.Key)) list.Add(new Option(e.Key, e.Group, e.Label));
        foreach (var o in _extras)
            if (seen.Add(o.Key)) list.Add(o);
        foreach (var g in _grids.Values)
            foreach (var (key, label) in g.Columns)
                if (seen.Add(key)) list.Add(new Option(key, g.Group, label));
        return list;
    }

    /// <summary>
    /// A part the window draws itself (not a control marked with <c>Vis.Option</c>, for example a row of a list): it is listed in
    /// Settings › Show / hide, and the window asks <see cref="ControlVisibility.IsHidden"/> for it. Returns its key.
    /// </summary>
    public string AddExtra(string group, string label)
    {
        string key = $"{Vis.Slug(group)}.{Vis.Slug(label)}";
        if (_extras.All(o => o.Key != key)) _extras.Add(new Option(key, group, label));
        return key;
    }

    private readonly HashSet<Control> _notNeeded = new();

    /// <summary>
    /// A marked part that is only there now and then (a list with nothing in it is not shown): it shows when it is needed and the
    /// user did not hide it.
    /// </summary>
    public void SetNeeded(Control element, bool needed)
    {
        if (needed) _notNeeded.Remove(element); else _notNeeded.Add(element);
        foreach (var e in _entries)
            if (ReferenceEquals(e.Element, element)) Show(e);
    }

    private void Show(Entry entry)
    {
        bool shown = !_vis.IsHidden(entry.Key) && !_notNeeded.Contains(entry.Element);
        entry.Element.IsVisible = shown;
    }

    public void Apply()
    {
        foreach (var e in _entries) Show(e);
        foreach (var g in _grids.Values) ApplyColumns(g);
    }

    // ----------------------------------------------------------------- list columns

    /// <summary>
    /// Lets the user choose the columns of <paramref name="grid"/>: right-click its header for a tick list, and the columns are
    /// listed in Settings › Show / hide under <paramref name="group"/>. Columns without a header text always stay.
    /// Calling it again with the same key (a window opened again) takes the new grid.
    /// </summary>
    public void AddGrid(DataGrid grid, string gridKey, string group)
    {
        var info = new GridInfo { Key = gridKey, Group = group, Grid = new WeakReference<DataGrid>(grid) };
        foreach (var col in grid.Columns)
            if (KeyText(col) is { Length: > 0 } name)
                info.Columns.Add(($"col.{gridKey}.{Vis.Slug(name)}", HeaderText(col) ?? name));
        _grids[gridKey] = info;

        bool first = !Hooks.TryGetValue(grid, out var hook);
        if (first) Hooks.Add(grid, new GridHook { Owner = this, Info = info });
        else { hook!.Owner = this; hook.Info = info; }

        ApplyColumns(info);
        TrackColumnLayout(info, grid, hook: first);
    }

    private static void OnHeaderContext(DataGridColumnHeader header, ContextRequestedEventArgs e)
    {
        if (e.Handled || header.FindAncestorOfType<DataGrid>() is not { } grid || !Hooks.TryGetValue(grid, out var hook)) return;
        if (!hook.Owner.Allowed()) { e.Handled = true; return; }      // (the operator lock: the PIN first, then the menu)
        var menu = new ContextMenu();
        hook.Owner.FillColumnMenu(menu, hook.Info);
        if (e.TryGetPosition(header, out var at))
        {
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
            menu.PlacementRect = new Rect(at, new Size(1, 1));
        }
        else menu.Placement = PlacementMode.Bottom;
        menu.Open(header);
        e.Handled = true;
    }

    // ----------------------------------------------------------------- column widths and order, kept between sessions

    private string ColumnStateKey(GridInfo g, DataGrid grid, DataGridColumn col)
        => KeyText(col) is { Length: > 0 } h ? $"{g.Key}.{Vis.Slug(h)}" : $"{g.Key}.#{grid.Columns.IndexOf(col)}";

    /// <summary>Puts back the widths and order the user left, and keeps them whenever a column is resized (dragged or double-clicked) or moved.</summary>
    private void TrackColumnLayout(GridInfo info, DataGrid grid, bool hook)
    {
        // a column that shares the room never gets narrower than this: when the list is too narrow, a scroll bar appears under it instead
        foreach (var col in grid.Columns)
            if (col.Width.IsStar && col.MinWidth < StarMinWidth) col.MinWidth = StarMinWidth;
            // the others keep their room too (a narrow list squeezed them to 20: no play mark, no start time, no length)
            else if (col.Width.IsAbsolute && col.MinWidth < Math.Min(col.Width.Value, StarMinWidth)) col.MinWidth = Math.Min(col.Width.Value, StarMinWidth);
        foreach (var col in grid.Columns) info.Made.Add((col.Width, col.DisplayIndex));
        RestoreColumnLayout(info, grid);
        if (!hook) return;

        // taking hold of a divider: every column keeps the width it has now, so the one dragged can grow past the edge of the list
        // (then the list scrolls sideways) instead of squeezing the others
        grid.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (FindUp<DataGridColumnHeader>(e.Source as StyledElement) is { } h && e.GetCurrentPoint(h).Properties.IsLeftButtonPressed
                && IsOnDivider(h, e.GetPosition(h)))
                PinColumnWidths(grid);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (Hooks.TryGetValue(grid, out var hook) && ReferenceEquals(hook.Owner, this)) KeepColumnLayout(hook.Info, grid);
        };
        void Later() { timer.Stop(); timer.Start(); }
        grid.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (FindUp<DataGridColumnHeader>(e.Source as StyledElement) != null) Later();     // (a resize or a move ends on a column name)
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        grid.ColumnReordered += (_, _) => Later();
    }

    /// <summary>The strip at each side of a column name where the pointer resizes the column (as the Avalonia DataGrid has it).</summary>
    private const double DividerGrip = 5;

    private static bool IsOnDivider(DataGridColumnHeader h, Point p) => p.X <= DividerGrip || p.X >= h.Bounds.Width - DividerGrip;

    private const double StarMinWidth = 90;

    /// <summary>Every column at the width it has now, in pixels (no longer sharing the room).</summary>
    private static void PinColumnWidths(DataGrid grid)
    {
        foreach (var col in grid.Columns)
            if (!col.Width.IsAbsolute && col.ActualWidth > 0 && col.IsVisible)
                col.Width = new DataGridLength(col.ActualWidth);
    }

    private static T? FindUp<T>(StyledElement? d) where T : class
    {
        for (; d != null; d = ParentOf(d))
            if (d is T t) return t;
        return null;
    }

    private static StyledElement? ParentOf(StyledElement d)
        => (d as Visual)?.GetVisualParent() as StyledElement ?? d.Parent;

    private void KeepColumnLayout(GridInfo info, DataGrid grid)
    {
        foreach (var col in grid.Columns)
        {
            bool star = col.Width.IsStar;
            double w = star ? col.Width.Value : col.ActualWidth;
            if (double.IsNaN(w) || w <= 0) continue;
            _vis.SetColumn(ColumnStateKey(info, grid, col), new ColumnState { Width = Math.Round(w, 3), Star = star, Order = col.DisplayIndex });
        }
        ColumnLayoutChanged?.Invoke();
    }

    private void RestoreColumnLayout(GridInfo info, DataGrid grid)
    {
        try
        {
            var cols = grid.Columns.ToList();
            bool any = false;
            foreach (var col in cols)
            {
                if (_vis.ColumnOf(ColumnStateKey(info, grid, col)) is not { } s || s.Width <= 0) continue;
                any = true;
                if (col.CanUserResize)
                    col.Width = s.Star ? new DataGridLength(s.Width, DataGridLengthUnitType.Star) : new DataGridLength(Math.Max(24, s.Width));
            }
            if (!any) return;
            // the order: the places kept, then any column that is new since, where it was made
            var order = cols.Select((c, i) => (Col: c, Made: i, Kept: _vis.ColumnOf(ColumnStateKey(info, grid, c))?.Order ?? -1))
                            .OrderBy(x => x.Kept >= 0 ? x.Kept : x.Made).ThenBy(x => x.Made).ToList();
            for (int i = 0; i < order.Count; i++) order[i].Col.DisplayIndex = i;
        }
        catch { /* a list that changed shape since: it stays as made */ }
    }

    private void ResetColumnLayout(GridInfo info)
    {
        if (info.Grid == null || !info.Grid.TryGetTarget(out var grid)) return;
        try
        {
            var cols = grid.Columns.ToList();
            for (int i = 0; i < cols.Count && i < info.Made.Count; i++)
            {
                _vis.SetColumn(ColumnStateKey(info, grid, cols[i]), null);
                cols[i].Width = info.Made[i].Width;
            }
            var order = cols.Select((c, i) => (Col: c, Order: i < info.Made.Count ? info.Made[i].Order : i)).OrderBy(x => x.Order).ToList();
            for (int i = 0; i < order.Count; i++) order[i].Col.DisplayIndex = i;
        }
        catch { /* (left as it is) */ }
        ColumnLayoutChanged?.Invoke();
        Message?.Invoke("The columns are back to their first widths and order.");
    }

    /// <summary>False for the last shown column of a list (one column always stays).</summary>
    public bool CanHide(string key)
    {
        foreach (var g in _grids.Values)
            if (g.Columns.Any(c => c.Key == key))
                return g.Columns.Any(c => c.Key != key && !_vis.IsHidden(c.Key));
        return true;
    }

    private static string? HeaderText(DataGridColumn col) => col.Header switch
    {
        string s => s.Trim(),
        TextBlock t => t.Text?.Trim(),
        _ => null,
    };

    /// <summary>What a column's key is made from: its header's Tag when the header is a TextBlock with one (a header whose words the user can change), else its words.</summary>
    private static string? KeyText(DataGridColumn col) => col.Header is TextBlock { Tag: string tag } && tag.Length > 0 ? tag : HeaderText(col);

    private string? KeyOf(GridInfo g, DataGridColumn col)
        => KeyText(col) is { Length: > 0 } h ? $"col.{g.Key}.{Vis.Slug(h)}" : null;

    /// <summary>The column names of a list changed (a category list was renamed): its header menu and Settings › Show / hide follow.</summary>
    public void RelabelGrid(string gridKey)
    {
        if (!_grids.TryGetValue(gridKey, out var info) || info.Grid == null || !info.Grid.TryGetTarget(out var grid)) return;
        for (int i = 0; i < info.Columns.Count; i++)
        {
            var col = grid.Columns.FirstOrDefault(c => KeyOf(info, c) == info.Columns[i].Key);
            if (col != null && HeaderText(col) is { Length: > 0 } label) info.Columns[i] = (info.Columns[i].Key, label);
        }
    }

    /// <summary>True when the column is hidden by Show / hide.</summary>
    public bool ColumnHidden(string gridKey, DataGridColumn col)
        => _grids.TryGetValue(gridKey, out var info) && KeyOf(info, col) is { } key && _vis.IsHidden(key);

    /// <summary>
    /// The columns of a list that have no room now (their header texts): they are left out until this is called again without them.
    /// The user's own ticks stay as they are.
    /// </summary>
    public void NoRoomFor(string gridKey, params string[] headers)
    {
        if (!_grids.TryGetValue(gridKey, out var g)) return;
        g.Away.Clear();
        foreach (var h in headers) g.Away.Add($"col.{gridKey}.{Vis.Slug(h)}");
        ApplyColumns(g);
    }

    private void ApplyColumns(GridInfo g)
    {
        if (g.Grid == null || !g.Grid.TryGetTarget(out var grid)) return;
        foreach (var col in grid.Columns)
            if (KeyOf(g, col) is { } key)
                col.IsVisible = !(_vis.IsHidden(key) || g.Away.Contains(key));
    }

    private void FillColumnMenu(ContextMenu menu, GridInfo info)
    {
        menu.Items.Clear();
        menu.Items.Add(MenuTitle("COLUMNS"));
        foreach (var (key, label) in info.Columns)
        {
            var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.CheckBox, IsChecked = !_vis.IsHidden(key), StaysOpenOnClick = true };
            var k = key;
            item.Click += (_, _) =>
            {
                bool show = _vis.IsHidden(k);          // (the tick turns on for a hidden column, off for a shown one)
                if (!show && info.Columns.Count(c => !_vis.IsHidden(c.Key)) <= 1)
                {
                    Dispatcher.UIThread.Post(() => item.IsChecked = true);      // one column always stays
                    return;
                }
                _vis.SetHidden(k, !show);
                Dispatcher.UIThread.Post(() => item.IsChecked = !_vis.IsHidden(k));
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var all = new MenuItem { Header = "Show all columns", IsEnabled = info.Columns.Any(c => _vis.IsHidden(c.Key)) };
        all.Click += (_, _) => _vis.SetHidden(info.Columns.Select(c => c.Key), false);
        menu.Items.Add(all);
        var reset = new MenuItem { Header = "Reset the widths and order" };
        ToolTip.SetTip(reset, "Drag the line between two column names to change a width (double-click it to fit the words); drag a column name to move it");
        reset.Click += (_, _) => ResetColumnLayout(info);
        menu.Items.Add(reset);
        var options = new MenuItem { Header = "Show / hide options…" };
        options.Click += (_, _) => ShowOptions();
        menu.Items.Add(options);
    }

    /// <summary>A small heading inside a menu: not an item, so it cannot be clicked or highlighted.</summary>
    private static MenuItem MenuTitle(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeight.Bold };
        label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return new MenuItem { Header = label, IsHitTestVisible = false, Focusable = false, Padding = new Thickness(6, 8, 12, 3) };
    }

    // ----------------------------------------------------------------- right-click menu

    private void OnRightClick(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Right || e.Source is not StyledElement src) return;
        for (StyledElement? d = src; d != null; d = ParentOf(d))
        {
            if (d is Control { ContextMenu: not null } or Control { ContextFlyout: not null }) return;      // that control has its own menu
            if (d is DataGridColumnHeader h && h.FindAncestorOfType<DataGrid>() is { } g && Hooks.TryGetValue(g, out _)) return;  // the column menu
            var entry = _entries.FirstOrDefault(x => ReferenceEquals(x.Element, d));
            if (entry == null) continue;
            e.Handled = true;
            var at = e.GetPosition(entry.Element);
            if (!Allowed()) return;          // (the operator lock)
            ShowMenu(entry, at);
            return;
        }
    }

    private void ShowMenu(Entry entry, Point at)
    {
        var menu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedLeft, PlacementRect = new Rect(at, new Size(1, 1)) };
        var hide = new MenuItem { Header = $"Hide \"{entry.Label}\"" };
        hide.Click += (_, _) =>
        {
            _vis.SetHidden(entry.Key, true);
            Message?.Invoke(Ui.KeyText($"“{entry.Label}” hidden — bring it back in Settings › Show / hide (Ctrl+Shift+H)."));
        };
        var options = new MenuItem { Header = "Show / hide options…" };
        options.Click += (_, _) => ShowOptions();
        menu.Items.Add(hide);
        menu.Items.Add(new Separator());
        menu.Items.Add(options);
        menu.Open(entry.Element);
    }

    public void ShowOptions()
    {
        if (OpenOptions != null) { OpenOptions(); return; }
        if (!Allowed()) return;
        var win = new ShowHideWindow(this);
        Ui.Show(win, _window);
    }

    /// <summary>Only the playlist, the player buttons and the levels (the columns the user hid stay hidden).</summary>
    public void ShowSimpleView()
    {
        var hiddenColumns = _grids.Values.SelectMany(g => g.Columns).Select(c => c.Key).Where(_vis.IsHidden);
        _vis.ShowOnly(_entries.Where(e => SimpleGroups.Contains(e.Group)).Select(e => e.Key),
                      _entries.Select(e => e.Key).Concat(hiddenColumns));
    }
}

/// <summary>Checklist of every control that can be hidden. Changes apply at once.</summary>
public sealed class ShowHideWindow : Window
{
    public ShowHideWindow(VisibilityManager manager)
    {
        var vis = manager.Visibility;
        var boxes = new List<(CheckBox Box, string Key)>();

        var list = new StackPanel { Margin = new Thickness(2, 0, 10, 0) };
        foreach (var group in manager.Options().GroupBy(e => e.Group))
        {
            list.Children.Add(Ui.Caption(group.Key, topMargin: 12));
            foreach (var entry in group)
            {
                var box = new CheckBox { Content = entry.Label, IsChecked = !vis.IsHidden(entry.Key), Margin = new Thickness(0, 2, 0, 2) };
                var key = entry.Key;
                box.Click += (_, _) => vis.SetHidden(key, box.IsChecked != true);
                boxes.Add((box, key));
                list.Children.Add(box);
            }
        }

        void Refresh() { foreach (var (box, key) in boxes) box.IsChecked = !vis.IsHidden(key); }

        var all = Ui.Button("Show everything", (_, _) => { vis.ShowAll(); Refresh(); });
        var simple = Ui.Button("Simple view", (_, _) => { manager.ShowSimpleView(); Refresh(); });
        var close = Ui.Button("Close", (_, _) => Close(), primary: true, minWidth: 80);
        close.IsDefault = true;
        close.Margin = new Thickness(0);

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(CornerHelp.Room(Ui.Text(Ui.KeyText("Untick what you do not need on screen. You can also right-click any control and choose Hide, " +
                                  "and press Ctrl+Shift+H to come back to this list. The Settings button always stays."), muted: true, size: 12)));
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 4, 0, 0) };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        var bar = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(all);
        left.Children.Add(simple);
        bar.Children.Add(left);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        bar.Children.Add(close);
        Grid.SetRow(bar, 2);
        root.Children.Add(bar);

        Title = "Show / hide";
        Content = root;
        CornerHelp.Attach(this, WindowHelp.ShowHide);
        Width = 430;
        Height = 620;
        MinWidth = 340;
        Ui.WindowLook(this);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        DarkTitleBar.Apply(this);
    }
}
