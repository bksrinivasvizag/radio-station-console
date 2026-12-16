using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The order of the tabs in box 1 and box 2, left to right: drag a tab sideways in its row (a line shows where it goes; into the
/// other box's row puts it at that place there), right-click a tab (Move left / right / to the start / to the end), the ⋯ menu of
/// a box (the open tab), or Settings › Layout › Tab order.
/// </summary>
public partial class MainWindow
{
    private TabLineAdorner? _tabLine;

    /// <summary>Puts <paramref name="tab"/> at place <paramref name="index"/> (0 = first) in the tabs of <paramref name="box"/>.</summary>
    private void PlaceTab(string tab, string box, int index)
    {
        var from = BoxOfTab(tab);
        var list = TabsOf(box);
        int old = list.IndexOf(tab);
        if (from == box && Math.Clamp(index, 0, list.Count - 1) == old) return;           // (no change)
        if (from != null && from != box)
        {
            var fromList = TabsOf(from);
            fromList.Remove(tab);
            if (ActiveOf(from) == tab) SetActive(from, fromList.FirstOrDefault());
        }
        if (old >= 0) list.RemoveAt(old);
        index = Math.Clamp(index, 0, list.Count);
        list.Insert(index, tab);
        if (from != box) SetActive(box, tab);
        _settings.Save();
        ApplyLayout();
        SetStatus($"{BoxName(box)}, left to right: {string.Join(" · ", list.Select(t => _pages[t].Name))}.");
    }

    /// <summary>Right-click a tab: its place in the row, or another box.</summary>
    private void ShowTabMenu(string box, string tab, Control button)
    {
        var list = TabsOf(box);
        int i = list.IndexOf(tab), n = list.Count;
        if (i < 0) return;
        if (!OpOk(OperatorArea.Layout, "The layout is locked. Type the PIN to open it.")) return;
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        menu.Items.Add(MenuTitle($"“{_pages[tab].Name.ToUpperInvariant()}” · PLACE IN THE ROW"));
        menu.Items.Add(MenuAction("◀  Move left", i > 0, () => PlaceTab(tab, box, i - 1)));
        menu.Items.Add(MenuAction("Move right  ▶", i < n - 1, () => PlaceTab(tab, box, i + 1)));
        menu.Items.Add(MenuAction("Move to the start (first)", i > 0, () => PlaceTab(tab, box, 0)));
        menu.Items.Add(MenuAction("Move to the end (last)", i < n - 1, () => PlaceTab(tab, box, n - 1)));
        menu.Items.Add(new Separator());
        string other = box == "box1" ? "box2" : "box1";
        menu.Items.Add(MenuAction($"Move to {BoxName(other)}", true, () => MoveTab(tab, other)));
        menu.Items.Add(MenuAction(tab == "playlist" ? "Put it back in the player box" : "Hide this tab", true, () => MoveTab(tab, null)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction("Layout settings…", true, () => OpenSettings("layout")));
        menu.Open(button);
    }

    /// <summary>
    /// A tab dragged over the row of tabs of <paramref name="box"/>: the place it would take (before the tab now at that index; the
    /// count: at the end), and where the line goes. Null: the mouse is not over the row.
    /// </summary>
    private (int Index, Rect Line)? StripSlot(string box, DragEventArgs e)
    {
        var strip = box == "box1" ? Box1Strip : Box2Strip;
        var head = strip.Parent as Control ?? strip;
        var ph = e.GetPosition(head);
        if (ph.X < 0 || ph.X > head.Bounds.Width || ph.Y < -2 || ph.Y > head.Bounds.Height + 2) return null;
        var p = e.GetPosition(strip);
        // (the buttons are children of the row, so their Bounds are already in the row's coordinates)
        var rects = strip.Children.OfType<Button>().Where(b => b.IsVisible).Select(b => b.Bounds).ToList();
        if (rects.Count == 0) return (0, new Rect(0, 2, 3, Math.Max(16, strip.Bounds.Height - 4)));
        for (int i = 0; i < rects.Count; i++)
        {
            var r = rects[i];
            if (p.Y >= r.Bottom) continue;                                         // (a row further down)
            if (p.Y < r.Top && i > 0)                                              // right of the last tab of the row above
                return (i, new Rect(rects[i - 1].Right - 1, rects[i - 1].Top + 3, 3, rects[i - 1].Height - 6));
            if (p.Y < r.Top || p.X < r.Left + r.Width / 2) return (i, new Rect(r.Left - 2, r.Top + 3, 3, r.Height - 6));
        }
        var last = rects[^1];
        return (rects.Count, new Rect(last.Right - 1, last.Top + 3, 3, last.Height - 6));
    }

    /// <summary>What a drop at <paramref name="slot"/> does, in words (null: nothing changes).</summary>
    private string? TabSlotWords(string tab, string box, int slot, out int index)
    {
        var list = TabsOf(box);
        int old = list.IndexOf(tab);
        index = old >= 0 && slot > old ? slot - 1 : slot;                          // (its own place counts no more once it is lifted)
        if (old >= 0 && index == old) return null;
        var rest = list.Where(t => t != tab).ToList();
        int at = Math.Clamp(index, 0, rest.Count);
        string place = rest.Count == 0 ? "" : at == 0 ? " first" : at >= rest.Count ? " last"
                     : $" between “{_pages[rest[at - 1]].Name}” and “{_pages[rest[at]].Name}”";
        return old >= 0 ? $"Drop to put “{_pages[tab].Name}”{place}" : $"Drop to move “{_pages[tab].Name}” into {BoxName(box)}{place}";
    }

    private void ShowTabLine(string? box, Rect line)
    {
        var strip = box == "box1" ? Box1Strip : box == "box2" ? Box2Strip : null;
        if (_tabLine != null && (strip == null || !ReferenceEquals(_tabLine.AdornedElement, strip)))
        {
            _tabLine.Layer.Children.Remove(_tabLine);
            _tabLine = null;
        }
        if (strip == null) return;
        if (_tabLine == null)
        {
            if (AdornerLayer.GetAdornerLayer(strip) is not { } layer) return;
            _tabLine = new TabLineAdorner(strip, layer);
            AdornerLayer.SetAdornedElement(_tabLine, strip);
            AdornerLayer.SetIsClipEnabled(_tabLine, false);
            layer.Children.Add(_tabLine);
        }
        _tabLine.Line = line;
    }

    /// <summary>The line in a row of tabs where a dragged tab would go (drawn in the window's adorner layer, over the row).</summary>
    private sealed class TabLineAdorner : Control
    {
        private Rect _line;

        public TabLineAdorner(Control strip, AdornerLayer layer)
        {
            AdornedElement = strip;
            Layer = layer;
            IsHitTestVisible = false;
        }

        public Control AdornedElement { get; }
        public AdornerLayer Layer { get; }
        public Rect Line { set { _line = value; InvalidateVisual(); } }

        public override void Render(DrawingContext dc)
        {
            var brush = AdornedElement.TryFindResource("AccentBrush") as IBrush ?? Brushes.DodgerBlue;
            dc.DrawRectangle(brush, null, _line, 1.5, 1.5);
        }
    }
}
