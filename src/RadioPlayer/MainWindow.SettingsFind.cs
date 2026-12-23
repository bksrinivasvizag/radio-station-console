using RadioPlayer.Controls;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RadioPlayer;

/// <summary>
/// Settings › "Find a setting…" (the box above the list of sections): while a word is typed, only the sections that hold it stay
/// in the list, every line, tick box, button or list that has it is outlined, and Enter goes from one match to the next
/// (Shift+Enter back). Ctrl+F in the Settings window goes to the box; Esc empties it.
/// </summary>
public partial class MainWindow
{
    private readonly List<(string Tag, FrameworkElement Element)> _findHits = new();
    private readonly List<(AdornerLayer Layer, Adorner Adorner)> _findMarks = new();
    private FrameworkElement? _findCurrent;
    private int _findAt = -1;
    private bool _findQueued;

    private string FindQuery => SettingsFind.Text.Trim();

    private void SettingsFind_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool any = SettingsFind.Text.Length > 0;
        SettingsFindHint.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        SettingsFindClear.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        MarkSearch(SettingsFind, SettingsFindGlyph, FindQuery.Length > 0);
        RunSettingsFind();
    }

    private void SettingsFindClear_Click(object sender, RoutedEventArgs e)
    {
        SettingsFind.Clear();
        SettingsFind.Focus();
    }

    private void SettingsFind_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SettingsFind.Text.Length > 0)
        {
            SettingsFind.Clear();             // (Esc in an empty box closes the window, as before)
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _findHits.Count > 0)
        {
            GoToFindHit(_findAt + ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1));
            e.Handled = true;
        }
        else if (e.Key == Key.Down && SettingsNav.Items.Count > 0)
        {
            SettingsNav.Focus();
            e.Handled = true;
        }
    }

    /// <summary>Ctrl+F in the Settings window: to the find box.</summary>
    private void SettingsWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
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
            if (words.Length == 0) { item.Visibility = Visibility.Visible; continue; }
            string tag = item.Tag as string ?? "";
            var page = SettingsPages.Children.OfType<FrameworkElement>().FirstOrDefault(p => Equals(p.Tag, tag));
            var hits = new List<FrameworkElement>();
            if (page != null)
                foreach (var child in LogicalTreeHelper.GetChildren(page).OfType<DependencyObject>())
                    CollectFindHits(child, words, hits);
            bool titleHit = Matches(string.Join(" ", ((DependencyObject)item).FindTexts()), words);
            item.Visibility = hits.Count > 0 || titleHit ? Visibility.Visible : Visibility.Collapsed;
            if (item.Visibility == Visibility.Visible) sections++;
            foreach (var h in hits) _findHits.Add((tag, h));
        }

        if (words.Length == 0)
        {
            SettingsFindInfo.Visibility = Visibility.Collapsed;
            ClearFindMarks();
            return;
        }

        SettingsFindInfo.Visibility = Visibility.Visible;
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
            if (SettingsNav.SelectedItem is ListBoxItem { Visibility: not Visibility.Visible })
                SettingsNav.SelectedItem = SettingsNav.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Visibility == Visibility.Visible);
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
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _findQueued = false;
            ClearFindMarks();
            if (FindQuery.Length == 0) return;
            string? tag = (SettingsNav.SelectedItem as ListBoxItem)?.Tag as string;
            foreach (var (t, element) in _findHits)
            {
                if (t != tag || !element.IsVisible) continue;
                if (AdornerLayer.GetAdornerLayer(element) is not { } layer) continue;
                var mark = new FindMark(element, element == _findCurrent);
                layer.Add(mark);
                _findMarks.Add((layer, mark));
            }
            _findCurrent?.BringIntoView(new Rect(-8, -40, Math.Max(1, _findCurrent.ActualWidth) + 16, Math.Max(1, _findCurrent.ActualHeight) + 80));
        }));
    }

    private void ClearFindMarks()
    {
        foreach (var (layer, mark) in _findMarks)
        {
            try { layer.Remove(mark); }
            catch { /* the page went away */ }
        }
        _findMarks.Clear();
    }

    /// <summary>The settings window closed: the next time it opens without a search.</summary>
    private void ResetSettingsFind()
    {
        if (SettingsFind.Text.Length > 0) SettingsFind.Clear();
        ClearFindMarks();
    }

    // ----------------------------------------------------------------- what counts as a match

    private static bool Matches(string? text, string[] words)
        => !string.IsNullOrWhiteSpace(text) && words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>
    /// The shown lines of a page that have every word: texts, tick boxes, buttons and the choices of a list box (with their tooltips).
    /// Parts that are hidden (Show / hide, or not used now) are passed over.
    /// </summary>
    private static void CollectFindHits(DependencyObject node, string[] words, List<FrameworkElement> hits)
    {
        if (node is UIElement { Visibility: not Visibility.Visible }) return;
        if (node is TextBox or PasswordBox) return;                        // (what the user typed is not a setting's name)

        switch (node)
        {
            case Info info:
                if (Matches(info.Text, words)) hits.Add(info);
                return;
            case TextBlock tb:
                if (Matches(tb.Text, words) || Matches(tb.ToolTip as string, words)) hits.Add(tb);
                return;
            case ComboBox combo:
                {
                    var texts = combo.Items.Cast<object>().Select(i => i is ContentControl cc ? cc.Content as string : i?.ToString());
                    if (Matches(string.Join(" ", texts), words) || Matches(combo.ToolTip as string, words)) hits.Add(combo);
                    return;
                }
            case ContentControl { Content: string s } cc:
                if (Matches(s, words) || Matches(cc.ToolTip as string, words)) hits.Add(cc);
                return;
            case ContentControl cc when Matches(cc.ToolTip as string, words) && cc.Content is not null:
                hits.Add(cc);
                return;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            CollectFindHits(child, words, hits);
    }

    /// <summary>The outline around a match (the one Enter went to is drawn bolder, in the "on" colour).</summary>
    private sealed class FindMark : Adorner
    {
        private readonly bool _current;

        public FindMark(UIElement element, bool current) : base(element)
        {
            _current = current;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var el = (FrameworkElement)AdornedElement;
            var line = (el.TryFindResource(_current ? "OnBrush" : "SearchOnBrush") as Brush) ?? Brushes.OrangeRed;
            var fill = (el.TryFindResource(_current ? "OnBgBrush" : "SearchOnBgBrush") as Brush) ?? Brushes.Transparent;
            var r = new Rect(-4, -2, el.ActualWidth + 8, el.ActualHeight + 4);
            dc.DrawRoundedRectangle(fill, new Pen(line, _current ? 2 : 1.2), r, 5, 5);
        }
    }
}

internal static class FindTextExtensions
{
    /// <summary>Every text of the tick boxes, buttons and lines under this element (for a section's own name in the list).</summary>
    public static IEnumerable<string> FindTexts(this DependencyObject node)
    {
        if (node is TextBlock tb) { yield return tb.Text; yield break; }
        if (node is ContentControl { Content: string s }) { yield return s; yield break; }
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var t in child.FindTexts())
                yield return t;
    }
}
