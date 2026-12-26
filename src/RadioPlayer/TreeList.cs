using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
    public ListBox Box { get; } = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    /// <summary>Another row was chosen (not a tick).</summary>
    public event Action? Picked;
    public event Action? TicksChanged;

    public TreeList(bool ticks = false)
    {
        _ticks = ticks;
        ScrollViewer.SetHorizontalScrollBarVisibility(Box, ScrollBarVisibility.Disabled);
        Box.SelectionChanged += (_, _) => { if (!_drawing) Picked?.Invoke(); };
        Box.PreviewKeyDown += Keys;
        Box.MouseDoubleClick += (_, e) =>
        {
            if (LineOf(e.OriginalSource) is { HasArrow: true } l) Toggle(l);
        };
    }

    public TreeRow? Selected => ((Box.SelectedItem as FrameworkElement)?.Tag as TreeLine)?.Row;

    /// <summary>The row under the mouse.</summary>
    public static TreeLine? LineOf(object? source)
    {
        for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement { Tag: TreeLine l }) return l;
            if (d is ListBoxItem { Content: FrameworkElement { Tag: TreeLine inner } }) return inner;
        }
        return null;
    }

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
        var scroll = ScrollOf(Box);
        double at = scroll?.VerticalOffset ?? 0;
        var (lines, more) = Model.Visible();

        _drawing = true;
        Box.Items.Clear();
        FrameworkElement? chosen = null;
        foreach (var l in lines)
        {
            var row = Row(l);
            Box.Items.Add(row);
            if (string.Equals(l.Row.Id, select, StringComparison.OrdinalIgnoreCase)) chosen = row;
        }
        if (more > 0) Box.Items.Add(new ListBoxItem { IsEnabled = false, Content = CategoryUi.Text($"… and {more:N0} more: type another word to find them", muted: true, size: 12) });
        Box.SelectedItem = chosen;
        _drawing = false;

        Box.UpdateLayout();
        scroll?.ScrollToVerticalOffset(at);
        if (chosen != null && select != was) Box.ScrollIntoView(chosen);
        if (focus && chosen != null) (Box.ItemContainerGenerator.ContainerFromItem(chosen) as ListBoxItem)?.Focus();
        if (Selected?.Id != was) Picked?.Invoke();
    }

    private FrameworkElement Row(TreeLine l)
    {
        var row = new DockPanel { Tag = l, LastChildFill = true, Background = Brushes.Transparent, ToolTip = l.Row.Tip.Length > 0 ? l.Row.Tip : null };
        void Left(UIElement e) { DockPanel.SetDock(e, Dock.Left); row.Children.Add(e); }

        var icon = new Icon { Kind = l.IsOpen ? "chevronDown" : "chevronRight", Width = 12, Height = 12, Visibility = l.HasArrow ? Visibility.Visible : Visibility.Hidden };
        icon.SetResourceReference(Icon.ForegroundProperty, "MutedBrush");
        var arrow = new Border { Child = icon, Background = Brushes.Transparent, Padding = new Thickness(2, 3, 5, 3), Margin = new Thickness(l.Depth * 16, 0, 0, 0), Cursor = l.HasArrow ? Cursors.Hand : null };
        if (l.HasArrow) arrow.MouseLeftButtonDown += (_, e) => { e.Handled = true; Toggle(l); };
        Left(arrow);

        if (_ticks)
        {
            var tick = new CheckBox { IsChecked = l.Ticked, IsEnabled = !l.ByParent, Focusable = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            if (l.ByParent) tick.ToolTip = "Part of the ticked one above it";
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

    private void Keys(object sender, KeyEventArgs e)
    {
        if ((Box.SelectedItem as FrameworkElement)?.Tag is not TreeLine l) return;
        if (e.Key == Key.Space && _ticks) { if (!l.ByParent) Tick(l, !l.Ticked); }
        else if (e.Key == Key.Right && l is { HasArrow: true, IsOpen: false }) Toggle(l);
        else if (e.Key == Key.Left && l is { HasArrow: true, IsOpen: true }) Toggle(l);
        else return;
        e.Handled = true;
    }

    private static ScrollViewer? ScrollOf(DependencyObject d)
    {
        if (d is ScrollViewer s) return s;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (ScrollOf(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }
}
