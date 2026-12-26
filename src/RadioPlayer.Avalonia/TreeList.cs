using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// A tree drawn in a list (categories with their subcategories, folders with their subfolders): an arrow opens a row, a tick chooses it.
/// Left / Right close and open, Space ticks. What is open, ticked and searched for is in <see cref="Model"/>.
/// </summary>
public sealed class TreeList
{
    private readonly bool _ticks;
    private bool _drawing;

    public TreeModel Model { get; } = new();
    public ListBox Box { get; } = new();
    /// <summary>Another row was chosen (not a tick).</summary>
    public event Action? Picked;
    public event Action? TicksChanged;

    public TreeList(bool ticks = false)
    {
        _ticks = ticks;
        ScrollViewer.SetHorizontalScrollBarVisibility(Box, ScrollBarVisibility.Disabled);
        Box.SelectionChanged += (_, _) => { if (!_drawing) Picked?.Invoke(); };
        Box.AddHandler(InputElement.KeyDownEvent, Keys, RoutingStrategies.Tunnel);
        Box.DoubleTapped += (_, e) =>
        {
            if (LineOf(e.Source) is { HasArrow: true } l) Toggle(l);
        };
    }

    public TreeRow? Selected => ((Box.SelectedItem as Control)?.Tag as TreeLine)?.Row;

    /// <summary>The row under the mouse.</summary>
    public static TreeLine? LineOf(object? source)
        => (source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.Tag as TreeLine).FirstOrDefault(l => l != null);

    public void Set(IReadOnlyList<TreeRow> rows, string? select = null)
    {
        Model.Set(rows);
        if (select != null) Model.Reveal(select);
        Draw(select);
    }

    /// <summary>Draws the rows again; the chosen row and the place in the list stay.</summary>
    public void Draw(string? select = null)
    {
        string? was = Selected?.Id;
        select ??= was;
        bool focus = Box.IsKeyboardFocusWithin;
        var at = Box.Scroll?.Offset ?? default;
        var (lines, more) = Model.Visible();

        _drawing = true;
        Box.Items.Clear();
        ListBoxItem? chosen = null;
        foreach (var l in lines)
        {
            var row = new ListBoxItem { Content = Row(l), Tag = l, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Box.Items.Add(row);
            if (string.Equals(l.Row.Id, select, StringComparison.OrdinalIgnoreCase)) chosen = row;
        }
        if (more > 0) Box.Items.Add(new ListBoxItem { IsEnabled = false, Content = CategoryUi.Text($"… and {more:N0} more: type another word to find them", muted: true, size: 12) });
        Box.SelectedItem = chosen;
        _drawing = false;

        Box.UpdateLayout();
        if (Box.Scroll is { } scroll) scroll.Offset = at;
        if (chosen != null && select != was) Box.ScrollIntoView(chosen);
        if (focus && chosen != null) chosen.Focus();
        if (Selected?.Id != was) Picked?.Invoke();
    }

    private Control Row(TreeLine l)
    {
        var row = new DockPanel { LastChildFill = true, Background = Brushes.Transparent };
        if (l.Row.Tip.Length > 0) ToolTip.SetTip(row, l.Row.Tip);
        void Left(Control e) { DockPanel.SetDock(e, Dock.Left); row.Children.Add(e); }

        var icon = new Icon { Kind = l.IsOpen ? "chevronDown" : "chevronRight", Width = 12, Height = 12, Opacity = l.HasArrow ? 1 : 0 };
        icon.SetResourceReference(Icon.ForegroundProperty, "MutedBrush");
        var arrow = new Border { Child = icon, Background = Brushes.Transparent, Padding = new Thickness(2, 3, 5, 3), Margin = new Thickness(l.Depth * 16, 0, 0, 0) };
        if (l.HasArrow)
        {
            arrow.Cursor = new Cursor(StandardCursorType.Hand);
            arrow.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(arrow).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                Toggle(l);
            };
        }
        Left(arrow);

        if (_ticks)
        {
            var tick = new CheckBox { IsChecked = l.Ticked, IsEnabled = !l.ByParent, Focusable = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), MinWidth = 0, MinHeight = 0 };
            if (l.ByParent) ToolTip.SetTip(tick, "Part of the ticked one above it");
            tick.Click += (_, _) => Tick(l, tick.IsChecked == true);
            Left(tick);
        }
        if (l.Row.Color != null) Left(CategoryUi.Dot(l.Row.Color));
        else
        {
            var folder = new Icon { Kind = "folder", Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            folder.SetResourceReference(Icon.ForegroundProperty, "MutedBrush");
            Left(folder);
        }
        var count = CategoryUi.Text(l.Row.Count.ToString("N0"), size: 12, wrap: false);
        count.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
        count.Margin = new Thickness(8, 0, 2, 0);
        DockPanel.SetDock(count, Dock.Right);
        row.Children.Add(count);
        var name = CategoryUi.Text(l.Text, wrap: false);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        row.Children.Add(name);
        return row;
    }

    private void Toggle(TreeLine l)
    {
        Model.SetOpen(l.Row.Id, !l.IsOpen);
        Draw(l.IsOpen && Selected is { } s && s.Id != l.Row.Id && s.Path.StartsWith(l.Row.Path + CategoryTree.Separator, StringComparison.Ordinal) ? l.Row.Id : null);
    }

    private void Tick(TreeLine l, bool on)
    {
        Model.Tick(l.Row.Id, on);
        Draw();
        TicksChanged?.Invoke();
    }

    /// <summary>The ticks were changed from outside (a folder added to the list).</summary>
    public void RaiseTicks() => TicksChanged?.Invoke();

    private void Keys(object? sender, KeyEventArgs e)
    {
        if ((Box.SelectedItem as Control)?.Tag is not TreeLine l) return;
        if (e.Key == Key.Space && _ticks) { if (!l.ByParent) Tick(l, !l.Ticked); }
        else if (e.Key == Key.Right && l is { HasArrow: true, IsOpen: false }) Toggle(l);
        else if (e.Key == Key.Left && l is { HasArrow: true, IsOpen: true }) Toggle(l);
        else return;
        e.Handled = true;
    }
}
