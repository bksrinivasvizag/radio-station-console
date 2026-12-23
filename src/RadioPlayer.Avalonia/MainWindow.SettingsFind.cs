using RadioPlayer.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RadioPlayer;

/// <summary>
/// Settings › "Find a setting…" (the box above the list of sections): while a word is typed, only the sections that hold it stay
/// in the list, every line, tick box, button or list that has it is outlined, and Enter goes from one match to the next
/// (Shift+Enter back). Ctrl+F (⌘F on a Mac) in the Settings window goes to the box; Esc empties it.
/// </summary>
public partial class MainWindow
{
    private readonly List<(string Tag, Control Element)> _findHits = new();
    private readonly List<(AdornerLayer Layer, Control Mark)> _findMarks = new();
    private Control? _findCurrent;
    private int _findAt = -1;
    private bool _findQueued;

    private string FindQuery => (SettingsFind.Text ?? "").Trim();

    /// <summary>Called once from InitLayout.</summary>
    private void InitSettingsFind()
    {
        // WPF had PreviewKeyDown here: a TextBox takes some keys (Down, Enter…) for itself before a bubbling KeyDown, so the box's
        // keys are also taken while they tunnel. (The handler marks what it does as handled, so the bubbling call never repeats it.)
        SettingsFind.AddHandler(KeyDownEvent, SettingsFind_KeyDown, RoutingStrategies.Tunnel);
        if (ToolTip.GetTip(SettingsFind) is string tip) ToolTip.SetTip(SettingsFind, Ui.KeyText(tip));      // (⌘F on a Mac)
        // the outlines are clipped to the part of the page that is on screen: drawn again when the page scrolls or changes size
        SettingsScroll.ScrollChanged += (_, _) => RedrawFindMarks();
        SettingsScroll.SizeChanged += (_, _) => RedrawFindMarks();
    }

    private void SettingsFind_TextChanged(object? sender, TextChangedEventArgs e)
    {
        bool any = !string.IsNullOrEmpty(SettingsFind.Text);
        SettingsFindHint.IsVisible = !any;
        SettingsFindClear.IsVisible = any;
        MarkSearch(SettingsFind, SettingsFindGlyph, FindQuery.Length > 0);
        RunSettingsFind();
    }

    private void SettingsFindClear_Click(object? sender, RoutedEventArgs e)
    {
        SettingsFind.Clear();
        SettingsFind.Focus();
    }

    private void SettingsFind_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(SettingsFind.Text))
        {
            SettingsFind.Clear();             // (Esc in an empty box closes the window, as before)
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _findHits.Count > 0)
        {
            GoToFindHit(_findAt + (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1));
            e.Handled = true;
        }
        else if (e.Key == Key.Down && SettingsNav.ItemCount > 0)
        {
            SettingsNav.Focus();
            e.Handled = true;
        }
    }

    /// <summary>Ctrl+F (⌘F on a Mac) in the Settings window: to the find box.</summary>
    private void SettingsWindow_PreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && e.KeyModifiers == Ui.CmdKey)
        {
            SettingsFind.Focus();
            SettingsFind.SelectAll();
            e.Handled = true;
        }
    }

    private void RunSettingsFind()
    {
        string[] words = FindQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _findHits.Clear();
        _findCurrent = null;
        _findAt = -1;

        int sections = 0;
        foreach (var item in SettingsNav.Items.OfType<ListBoxItem>())
        {
            if (words.Length == 0) { item.IsVisible = true; continue; }
            string tag = item.Tag as string ?? "";
            var page = SettingsPages.Children.OfType<Control>().FirstOrDefault(p => Equals(p.Tag, tag));
            var hits = new List<Control>();
            if (page != null)
                foreach (var child in page.GetLogicalChildren().OfType<AvaloniaObject>())
                    CollectFindHits(child, words, hits);
            bool titleHit = Matches(string.Join(" ", item.FindTexts()), words);
            item.IsVisible = hits.Count > 0 || titleHit;
            if (item.IsVisible) sections++;
            foreach (var h in hits) _findHits.Add((tag, h));
        }

        if (words.Length == 0)
        {
            SettingsFindInfo.IsVisible = false;
            ClearFindMarks();
            return;
        }

        SettingsFindInfo.IsVisible = true;
        if (_findHits.Count == 0 && sections == 0)
        {
            SettingsFindInfo.Text = "Nothing found — try another word.";
            ClearFindMarks();
            return;
        }

        // the section shown now keeps its place when it has a match; otherwise the first section that has one
        string? shown = (SettingsNav.SelectedItem as ListBoxItem)?.Tag as string;
        int first = _findHits.FindIndex(h => h.Tag == shown);
        if (first < 0) first = 0;
        if (_findHits.Count > 0) GoToFindHit(first);
        else
        {
            SettingsFindInfo.Text = $"Found in the name of {sections} section{(sections == 1 ? "" : "s")}.";
            if (SettingsNav.SelectedItem is ListBoxItem { IsVisible: false })
                SettingsNav.SelectedItem = SettingsNav.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.IsVisible);
            QueueFindMarks();
        }
    }

    private void GoToFindHit(int index)
    {
        int count = _findHits.Count;
        if (count == 0) return;
        _findAt = ((index % count) + count) % count;
        var (tag, element) = _findHits[_findAt];
        _findCurrent = element;
        int sections = _findHits.Select(h => h.Tag).Distinct().Count();
        SettingsFindInfo.Text = $"{_findAt + 1} of {count}, in {sections} section{(sections == 1 ? "" : "s")}"
                                + (count > 1 ? " · Enter: the next" : "");
        if ((SettingsNav.SelectedItem as ListBoxItem)?.Tag as string != tag) ShowSettingsPage(tag);    // (its page then outlines the matches)
        else QueueFindMarks();
    }

    /// <summary>Called when a section is shown: while a word is being looked for, its matches are outlined.</summary>
    private void SettingsFindPageShown(string tag)
    {
        if (FindQuery.Length == 0) return;
        if (_findCurrent == null || _findHits.All(h => h.Element != _findCurrent || h.Tag != tag))
        {
            _findAt = _findHits.FindIndex(h => h.Tag == tag);
            _findCurrent = _findAt >= 0 ? _findHits[_findAt].Element : null;
            if (_findAt >= 0)
                SettingsFindInfo.Text = $"{_findAt + 1} of {_findHits.Count}" + (_findHits.Count > 1 ? " · Enter: the next" : "");
        }
        QueueFindMarks();
    }

    /// <summary>The outlines are drawn once the page has its size (after it was switched to).</summary>
    private void QueueFindMarks()
    {
        if (_findQueued) return;
        _findQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _findQueued = false;
            ClearFindMarks();
            if (FindQuery.Length == 0) return;
            string? tag = (SettingsNav.SelectedItem as ListBoxItem)?.Tag as string;
            foreach (var (t, element) in _findHits)
            {
                if (t != tag || !element.IsEffectivelyVisible) continue;
                if (AdornerLayer.GetAdornerLayer(element) is not { } layer) continue;
                var mark = new FindMark(element, element == _findCurrent);
                AdornerLayer.SetAdornedElement(mark, element);
                AdornerLayer.SetIsClipEnabled(mark, false);      // (the outline stands a little outside the element; FindMark clips it itself)
                layer.Children.Add(mark);
                _findMarks.Add((layer, mark));
            }
            if (_findCurrent is { } current)
                current.BringIntoView(new Rect(-8, -40, Math.Max(1, current.Bounds.Width) + 16, Math.Max(1, current.Bounds.Height) + 80));
        }, DispatcherPriority.Background);
    }

    private void ClearFindMarks()
    {
        foreach (var (layer, mark) in _findMarks)
        {
            try { layer.Children.Remove(mark); }
            catch { /* the page went away */ }
        }
        _findMarks.Clear();
    }

    private void RedrawFindMarks()
    {
        foreach (var (_, mark) in _findMarks) mark.InvalidateVisual();
    }

    /// <summary>The settings window closed: the next time it opens without a search.</summary>
    private void ResetSettingsFind()
    {
        if (!string.IsNullOrEmpty(SettingsFind.Text)) SettingsFind.Clear();
        ClearFindMarks();
    }

    // ----------------------------------------------------------------- what counts as a match

    private static bool Matches(string? text, string[] words)
        => !string.IsNullOrWhiteSpace(text) && words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>
    /// The shown lines of a page that have every word: texts, tick boxes, buttons and the choices of a list box (with their tooltips).
    /// Parts that are hidden (Show / hide, or not used now) are passed over.
    /// </summary>
    private static void CollectFindHits(AvaloniaObject node, string[] words, List<Control> hits)
    {
        if (node is Visual { IsVisible: false }) return;
        if (node is TextBox) return;                        // (what the user typed is not a setting's name; a password box is a TextBox too)

        switch (node)
        {
            case Info info:
                if (Matches(info.Text, words)) hits.Add(info);
                return;
            case TextBlock tb:
                if (Matches(FindTextExtensions.TextOf(tb), words) || Matches(ToolTip.GetTip(tb) as string, words)) hits.Add(tb);
                return;
            case ComboBox combo:
                {
                    var texts = combo.Items.Cast<object?>().Select(i => i is ContentControl cc ? cc.Content as string : i?.ToString());
                    if (Matches(string.Join(" ", texts), words) || Matches(ToolTip.GetTip(combo) as string, words)) hits.Add(combo);
                    return;
                }
            case ContentControl { Content: string s } cc:
                if (Matches(s, words) || Matches(ToolTip.GetTip(cc) as string, words)) hits.Add(cc);
                return;
            case ContentControl cc when Matches(ToolTip.GetTip(cc) as string, words) && cc.Content is not null:
                hits.Add(cc);
                return;
        }
        if (node is ILogical logical)
            foreach (var child in logical.GetLogicalChildren().OfType<AvaloniaObject>())
                CollectFindHits(child, words, hits);
    }

    /// <summary>
    /// The outline around a match (the one Enter went to is drawn bolder, in the "on" colour). It lives in the window's adorner
    /// layer, over the element, and is clipped to the part of the settings page that is on screen.
    /// </summary>
    private sealed class FindMark : Control
    {
        private readonly bool _current;

        static FindMark() => AffectsRender<FindMark>(BoundsProperty);

        public FindMark(Control element, bool current)
        {
            Element = element;
            _current = current;
            IsHitTestVisible = false;
        }

        public Control Element { get; }

        public override void Render(DrawingContext dc)
        {
            var el = Element;
            var line = (el.TryFindResource(_current ? "OnBrush" : "SearchOnBrush") as IBrush) ?? Brushes.OrangeRed;
            var fill = (el.TryFindResource(_current ? "OnBgBrush" : "SearchOnBgBrush") as IBrush) ?? Brushes.Transparent;
            var r = new Rect(-4, -2, el.Bounds.Width + 8, el.Bounds.Height + 4);
            var pen = new Pen(line, _current ? 2 : 1.2);
            // (WPF drew it in the scroll viewer's own adorner layer, so it never showed outside the page)
            if (el.FindAncestorOfType<ScrollViewer>() is { } scroll && scroll.TranslatePoint(default, el) is { } origin)
            {
                using (dc.PushClip(new Rect(origin, scroll.Bounds.Size)))
                    dc.DrawRectangle(fill, pen, r, 5, 5);
            }
            else dc.DrawRectangle(fill, pen, r, 5, 5);
        }
    }
}

internal static class FindTextExtensions
{
    /// <summary>Every text of the tick boxes, buttons and lines under this element (for a section's own name in the list).</summary>
    public static IEnumerable<string> FindTexts(this AvaloniaObject node)
    {
        if (node is TextBlock tb) { yield return TextOf(tb) ?? ""; yield break; }
        if (node is ContentControl { Content: string s }) { yield return s; yield break; }
        if (node is not ILogical logical) yield break;
        foreach (var child in logical.GetLogicalChildren().OfType<AvaloniaObject>())
            foreach (var t in child.FindTexts())
                yield return t;
    }

    /// <summary>A TextBlock's words, also when they are runs (WPF's TextBlock.Text gave those too).</summary>
    public static string? TextOf(TextBlock tb)
    {
        if (!string.IsNullOrEmpty(tb.Text) || tb.Inlines is not { Count: > 0 } inlines) return tb.Text;
        var sb = new System.Text.StringBuilder();
        void Add(IEnumerable<Inline> list)
        {
            foreach (var inline in list)
            {
                if (inline is Run run) sb.Append(run.Text);
                else if (inline is LineBreak) sb.Append(' ');
                else if (inline is Span span) Add(span.Inlines);
            }
        }
        Add(inlines);
        return sb.ToString();
    }
}
