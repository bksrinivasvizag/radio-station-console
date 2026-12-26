using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Controls;

/// <summary>
/// The ⓘ in the top right corner of a sub-window: what can be done in the window and how each of its options works
/// (<see cref="WindowHelp"/>, the same words on both computers). A click or F1 opens it; a click elsewhere, F1 or Esc closes it.
/// It lies over the corner, so the window needs no more room for it.
/// </summary>
public static class CornerHelp
{
    private const double PanelWidth = 470;

    private sealed class Help { public required Action Toggle; public Popup? Popup; }
    private static readonly ConditionalWeakTable<Window, Help> Windows = new();

    static CornerHelp()
    {
        // (a class handler comes before the window's own ones: Esc closes the help first, not the window under it)
        EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyDownEvent, new KeyEventHandler((s, e) =>
        {
            if (s is not Window w || !Windows.TryGetValue(w, out var help)) return;
            if (e.Key == Key.F1) { help.Toggle(); e.Handled = true; }
            else if (e.Key == Key.Escape && help.Popup is { IsOpen: true } open) { open.IsOpen = false; e.Handled = true; }
        }));
    }

    /// <summary>
    /// Puts the ⓘ on <paramref name="window"/> (its content is set already). A key without words: nothing.
    /// <paramref name="row"/>: the window has something else in that corner — the ⓘ goes at the right end of this row.
    /// </summary>
    public static T Attach<T>(T window, string key, Panel? row = null) where T : Window
    {
        string words = WindowHelp.For(key);
        if (words.Length == 0) return window;
        var (button, help) = Make(() => window.Title, words);
        button.Margin = new Thickness(0, 5, 18, 0);
        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.VerticalAlignment = VerticalAlignment.Top;
        button.ToolTip = "What you can do in this window, and how its options work (F1)";
        AutomationProperties.SetName(button, "Help for this window");
        if (row != null) PutIn(row, button);
        else if (window.Content is UIElement content)
        {
            Panel.SetZIndex(button, 1000);
            window.Content = null;
            var root = new Grid();
            root.Children.Add(content);
            root.Children.Add(button);
            window.Content = root;
        }
        else return window;
        Windows.AddOrUpdate(window, help);
        window.Closed += (_, _) => { if (help.Popup != null) help.Popup.IsOpen = false; };
        return window;
    }

    /// <summary>The same ⓘ for a page of the player's window (the Auto program in a tab). Without F1: there it is a jingle pad.</summary>
    public static Button For(string title, string key)
    {
        var (button, _) = Make(() => title, WindowHelp.For(key));
        button.ToolTip = "What you can do here, and how its options work";
        AutomationProperties.SetName(button, "Help");
        return button;
    }

    private static (Button Button, Help Help) Make(Func<string> title, string words)
    {
        var icon = new Icon { Kind = "info", Width = 17, Height = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Icon.ForegroundProperty, "InfoBrush");
        var button = new Button { Content = icon, Style = Ui.Style("BkIcon"), Width = 26, Height = 26, Focusable = false };
        Popup? popup = null;
        Help? help = null;
        DateTime closed = default;
        help = new Help { Toggle = Toggle };
        void Toggle()
        {
            if (popup is { IsOpen: true }) { popup.IsOpen = false; return; }
            if (popup == null)
            {
                popup = new Popup { PlacementTarget = button, Placement = PlacementMode.Bottom, HorizontalOffset = 26 - PanelWidth, VerticalOffset = 3, StaysOpen = false, AllowsTransparency = true, Child = Page(title(), words) };
                popup.Closed += (_, _) => closed = DateTime.UtcNow;
                help!.Popup = popup;
            }
            ((FrameworkElement)popup.Child).MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height * 0.7, 240, 640);
            popup.IsOpen = true;
        }
        button.Click += (_, _) => { if ((DateTime.UtcNow - closed).TotalMilliseconds >= 250) Toggle(); };             // (else: the click that closed it)
        return (button, help);
    }

    /// <summary>The first words of a window with the ⓘ over its corner: they stop before it.</summary>
    public static TextBlock Room(TextBlock first)
    {
        var m = first.Margin;
        first.Margin = new Thickness(m.Left, m.Top, m.Right + 30, m.Bottom);
        return first;
    }

    private static void PutIn(Panel row, Button button)
    {
        button.Margin = new Thickness(6, 0, 0, 0);
        button.VerticalAlignment = VerticalAlignment.Center;
        if (row is DockPanel) { DockPanel.SetDock(button, Dock.Right); row.Children.Insert(0, button); }
        else if (row is Grid grid)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(button, grid.ColumnDefinitions.Count - 1);
            grid.Children.Add(button);
        }
        else row.Children.Add(button);
    }

    private static Border Page(string title, string words)
    {
        var page = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
        page.Children.Add(Words(title, 15, FontWeights.SemiBold, "TextBrush", 0));
        foreach (var line in HelpLine.Parse(words))
        {
            if (line.Kind == HelpKind.Heading) { page.Children.Add(Words(line.Text, 13, FontWeights.SemiBold, "InfoBrush", 12)); continue; }
            var t = Words("", 12.5, FontWeights.Normal, "TextBrush", 6);
            if (line.Kind == HelpKind.Option)
            {
                t.Inlines.Add(new Run(line.Name) { FontWeight = FontWeights.SemiBold });
                t.Inlines.Add(new Run(line.Text.Length > 0 ? "  —  " + line.Text : ""));
            }
            else t.Text = line.Text;
            page.Children.Add(t);
        }
        var box = new Border
        {
            Width = PanelWidth, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page, Focusable = false },
        };
        box.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
        box.SetResourceReference(Border.BorderBrushProperty, "InfoBrush");
        return box;
    }

    private static TextBlock Words(string text, double size, FontWeight weight, string brush, double top)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.42, Margin = new Thickness(0, top, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }
}
