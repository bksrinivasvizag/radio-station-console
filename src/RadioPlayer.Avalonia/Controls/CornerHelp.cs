using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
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
        InputElement.KeyDownEvent.AddClassHandler<Window>((w, e) =>
        {
            if (!Windows.TryGetValue(w, out var help)) return;
            if (e.Key == Key.F1) { help.Toggle(); e.Handled = true; }
            else if (e.Key == Key.Escape && help.Popup is { IsOpen: true } open) { open.IsOpen = false; e.Handled = true; }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// Puts the ⓘ on <paramref name="window"/> (its content is set already). A key without words: nothing.
    /// <paramref name="row"/>: the window has something else in that corner — the ⓘ goes at the right end of this row.
    /// </summary>
    public static T Attach<T>(T window, string key, Panel? row = null) where T : Window
    {
        string words = WindowHelp.For(key);
        if (words.Length == 0) return window;
        var (button, help) = Make(() => window.Title ?? "", words);
        button.Margin = new Thickness(0, 5, 18, 0);
        button.ZIndex = 1000;
        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.VerticalAlignment = VerticalAlignment.Top;
        ToolTip.SetTip(button, "What you can do in this window, and how its options work (F1)");
        AutomationProperties.SetName(button, "Help for this window");
        if (row != null) PutIn(row, button);
        else if (window.Content is Control content)
        {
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
        ToolTip.SetTip(button, "What you can do here, and how its options work");
        AutomationProperties.SetName(button, "Help");
        return button;
    }

    private static (Button Button, Help Help) Make(Func<string> title, string words)
    {
        var icon = new Icon { Kind = "info", Width = 17, Height = 17 };
        icon.SetResourceReference(Icon.ForegroundProperty, "InfoBrush");
        var button = new Button { Content = icon, Theme = Ui.Theme("BkIcon"), Width = 26, Height = 26, Focusable = false };
        Popup? popup = null;
        Help? help = null;
        help = new Help { Toggle = Toggle };
        void Toggle()
        {
            if (popup is { IsOpen: true }) { popup.IsOpen = false; return; }
            if (popup == null)
            {
                popup = new Popup { PlacementTarget = button, Placement = PlacementMode.BottomEdgeAlignedRight, VerticalOffset = 3, IsLightDismissEnabled = true, Child = Page(title(), words) };
                ((ISetLogicalParent)popup).SetParent(button);
                help!.Popup = popup;
            }
            var screens = (TopLevel.GetTopLevel(button) as Window)?.Screens;
            var screen = screens?.ScreenFromVisual(button) ?? screens?.Primary;
            double high = screen == null ? 800 : screen.WorkingArea.Height / Math.Max(0.1, screen.Scaling);
            popup.Child!.MaxHeight = Math.Clamp(high * 0.7, 240, 640);
            ToolTip.SetIsOpen(button, false);
            popup.IsOpen = true;
        }
        button.Click += (_, _) => Toggle();
        return (button, help);
    }

    /// <summary>The help of a window while it is open (null: closed, or the window has none).</summary>
    internal static Control? OpenPage(Window window)
        => Windows.TryGetValue(window, out var help) && help.Popup is { IsOpen: true, Child: { } page } ? page : null;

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
        page.Children.Add(Words(title, 15, FontWeight.SemiBold, "TextBrush", 0));
        foreach (var line in HelpLine.Parse(Ui.KeyText(words.Replace("Ctrl + ", "Ctrl+"))))
        {
            if (line.Kind == HelpKind.Heading) { page.Children.Add(Words(line.Text, 13, FontWeight.SemiBold, "InfoBrush", 12)); continue; }
            var t = Words("", 12.5, FontWeight.Normal, "TextBrush", 6);
            if (line.Kind == HelpKind.Option)
            {
                t.Inlines!.Add(new Run(line.Name) { FontWeight = FontWeight.SemiBold });
                t.Inlines.Add(new Run(line.Text.Length > 0 ? "  —  " + line.Text : ""));
            }
            else t.Text = line.Text;
            page.Children.Add(t);
        }
        var box = new Border
        {
            Width = PanelWidth, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page },
        };
        box.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
        box.SetResourceReference(Border.BorderBrushProperty, "InfoBrush");
        return box;
    }

    private static TextBlock Words(string text, double size, FontWeight weight, string brush, double top)
    {
        var t = new TextBlock { FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.42, Margin = new Thickness(0, top, 0, 0) };
        if (text.Length > 0) t.Text = text;
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }
}
