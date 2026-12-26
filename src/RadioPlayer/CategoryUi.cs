using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// Small pieces shared by the category screens (Settings › Categories, Edit track, the Library filters, the import,
/// clock lines and rules): colour dots, chips, theme-following text and the yellow "on" toggles.
/// </summary>
public static class CategoryUi
{
    /// <summary>Colours offered for a category value; they read on the dark and the light themes.</summary>
    public static readonly string[] Palette =
    {
        "#5CC8B0", "#6FA8FF", "#F2B14A", "#F0646A", "#B48CF2", "#7BC67B", "#F28CC0", "#4FC1E9", "#C9A26B", "#9AA5B1"
    };

    public static readonly TrackKind[] ElementKinds = { TrackKind.Jingle, TrackKind.Sweeper, TrackKind.VoiceTrack };

    public static Brush? HexBrush(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try
        {
            var b = (Brush)new BrushConverter().ConvertFromString(hex.Trim())!;
            b.Freeze();
            return b;
        }
        catch { return null; }
    }

    /// <summary>Text whose colour follows the theme.</summary>
    public static TextBlock Text(string text, bool muted = false, double size = 13, bool bold = false, bool wrap = true)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, muted ? "MutedBrush" : "TextBrush");
        return t;
    }

    public static TextBlock Help(string text, double top = 4)
    {
        var t = Text(text, muted: true, size: 12);
        t.Margin = new Thickness(0, top, 0, 0);
        return t;
    }

    public static TextBlock Warn(string text)
    {
        var t = Text(text, size: 12);
        t.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
        t.Margin = new Thickness(0, 6, 0, 0);
        return t;
    }

    public static TextBlock Section(string text, double top = 18)
    {
        var t = new TextBlock { Text = text.ToUpperInvariant(), Margin = new Thickness(0, top, 0, 6) };
        t.Style = Ui.Style("SectionTitle");
        return t;
    }

    /// <summary>A drop-down that may hold hundreds of categories: it makes only the rows that show, so it opens at once.</summary>
    public static ComboBox Long(ComboBox box)
    {
        var panel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        panel.Seal();
        box.ItemsPanel = panel;
        box.MaxDropDownHeight = 460;
        return box;
    }

    /// <summary>A round colour dot; an empty colour draws a hollow ring.</summary>
    public static FrameworkElement Dot(string? hex, double size = 9)
    {
        var e = new Ellipse { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
        var b = HexBrush(hex);
        if (b != null) e.Fill = b;
        else
        {
            e.StrokeThickness = 1;
            e.SetResourceReference(Shape.StrokeProperty, "MutedBrush");
        }
        return e;
    }

    /// <summary>A category chip: dot and name, with a ✕ when it can be taken off.</summary>
    public static Border Chip(string name, string? hex, Action? remove = null, string? tip = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Dot(hex, 8));
        row.Children.Add(Text(name, size: 12, wrap: false));
        if (remove != null)
        {
            var x = new Button
            {
                Content = "✕", FontSize = 10, Padding = new Thickness(5, 0, 2, 0), Margin = new Thickness(4, 0, 0, 0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"Take “{name}” off", VerticalAlignment = VerticalAlignment.Center, Focusable = false
            };
            x.SetResourceReference(Control.ForegroundProperty, "MutedBrush");
            x.Template = FlatTemplate();
            x.Click += (_, _) => remove();
            row.Children.Add(x);
        }
        var chip = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 6), Child = row, ToolTip = tip };
        chip.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
        chip.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        chip.BorderThickness = new Thickness(1);
        return chip;
    }

    private static ControlTemplate FlatTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        bd.AppendChild(cp);
        t.VisualTree = bd;
        return t;
    }

    /// <summary>A small button in the app's SmallButton look.</summary>
    public static Button Small(string text, RoutedEventHandler click, string? tip = null)
    {
        var b = new Button { Content = text, ToolTip = tip, Style = Ui.Style("SmallButton") };
        b.Click += click;
        return b;
    }

    /// <summary>The ⋯ button of a narrow place: its menu does what the buttons do that have no room there.</summary>
    public static Button MoreButton(Func<IEnumerable<Button>> buttons)
    {
        var more = new Button { Content = "⋯", ToolTip = "More", Padding = new Thickness(11, 6, 11, 6), Margin = new Thickness(0, 0, 8, 4) };
        more.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = more, Placement = PlacementMode.Bottom };
            foreach (var b in buttons())
            {
                var item = new MenuItem { Header = b.Content, IsEnabled = b.IsEnabled, ToolTip = b.ToolTip };
                item.Click += (_, _) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };
        return more;
    }

    /// <summary>Something wider than a narrow box: it scrolls sideways, and the mouse wheel still scrolls the page it stands on.</summary>
    public static ScrollViewer Sideways(FrameworkElement wide)
    {
        var s = new ScrollViewer { Content = wide, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        s.PreviewMouseWheel += (_, e) =>
        {
            if (VisualTreeHelper.GetParent(s) is not UIElement page) return;
            e.Handled = true;
            page.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = s });
        };
        return s;
    }

    /// <summary>A toggle that turns bright yellow with a ring when on (the app's "on" look).</summary>
    public static ToggleButton OnToggle(string text, bool on, string? tip = null)
        => new() { Content = text, IsChecked = on, Style = Ui.Style("ModeToggle"), Padding = new Thickness(10, 0, 10, 0), Height = 26, ToolTip = tip };

    /// <summary>A card in the Settings look.</summary>
    public static Border Card(UIElement child, Thickness? margin = null)
        => new() { Style = Ui.Style("Card"), Child = child, Margin = margin ?? new Thickness(0, 0, 10, 10), Padding = new Thickness(12, 10, 12, 10) };

    /// <summary>"Colour" submenu: the palette and "No colour".</summary>
    public static MenuItem ColorMenu(string current, Action<string> pick)
    {
        var menu = new MenuItem { Header = "Colour" };
        foreach (var hex in Palette)
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(Dot(hex, 12));
            head.Children.Add(new TextBlock { Text = hex });
            var item = new MenuItem { Header = head, IsCheckable = true, IsChecked = string.Equals(current, hex, StringComparison.OrdinalIgnoreCase) };
            item.Click += (_, _) => pick(hex);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var none = new MenuItem { Header = "No colour", IsCheckable = true, IsChecked = string.IsNullOrWhiteSpace(current) };
        none.Click += (_, _) => pick("");
        menu.Items.Add(none);
        return menu;
    }

    /// <summary>The next colour of the palette that the list does not use yet.</summary>
    public static string NextColor(IEnumerable<Category> siblings)
    {
        var used = new HashSet<string>(siblings.Select(c => c.Color), StringComparer.OrdinalIgnoreCase);
        return Palette.FirstOrDefault(p => !used.Contains(p)) ?? Palette[used.Count % Palette.Length];
    }

    /// <summary>The name of a list for songs ("Type"), or the kind's own name for the other kinds.</summary>
    public static string ListName(IReadOnlyList<CategoryList> lists, int list)
        => lists.FirstOrDefault(l => l.List == list)?.Name ?? CategoryList.DefaultName(list);

    public static string KindPlural(TrackKind k) => k switch
    {
        TrackKind.Song => "Songs",
        TrackKind.Jingle => "Jingles",
        TrackKind.Sweeper => "Sweepers",
        _ => "Voice tracks"
    };

    public static string KindOne(TrackKind k) => k switch
    {
        TrackKind.Song => "Song",
        TrackKind.Jingle => "Jingle",
        TrackKind.Sweeper => "Sweeper",
        _ => "Voice track"
    };

    /// <summary>Asks for a new value's name; checks that the list has no value of that name yet. Null = cancelled.</summary>
    public static string? AskName(Window owner, LibraryService lib, string title, string prompt, TrackKind kind, int list, string start = "", int exceptId = 0,
        int parentId = 0)
    {
        string text = start;
        while (true)
        {
            var name = PromptWindow.Ask(owner, title, prompt, text);
            if (name == null) return null;
            name = name.Trim();
            if (name.Length == 0) return null;
            if (!lib.CategoryNameTaken(name, kind, list, exceptId, parentId)) return name;
            Ui.Warn(owner, $"“{name}” is already there.");
            text = name;
        }
    }
}
