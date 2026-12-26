using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Shape = Avalonia.Controls.Shapes.Shape;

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

    /// <summary>A fixed brush of a "#RRGGBB" colour (or a colour name), or null for an empty or unreadable one.</summary>
    public static IBrush? HexBrush(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        return Color.TryParse(hex.Trim(), out var color) ? new ImmutableSolidColorBrush(color) : null;
    }

    /// <summary>Text whose colour follows the theme.</summary>
    public static TextBlock Text(string text, bool muted = false, double size = 13, bool bold = false, bool wrap = true)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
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
        t.Theme = Ui.Theme("SectionTitle");
        return t;
    }

    /// <summary>A drop-down that may hold hundreds of categories: a higher list (Avalonia makes only the rows that show).</summary>
    public static ComboBox Long(ComboBox box)
    {
        box.MaxDropDownHeight = 460;
        return box;
    }

    /// <summary>A round colour dot; an empty colour draws a hollow ring.</summary>
    public static Control Dot(string? hex, double size = 9)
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
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = new Cursor(StandardCursorType.Hand),
                VerticalAlignment = VerticalAlignment.Center, Focusable = false
            };
            ToolTip.SetTip(x, $"Take “{name}” off");
            x.SetResourceReference(TemplatedControl.ForegroundProperty, "MutedBrush");
            x.Template = FlatTemplate();
            x.Click += (_, _) => remove();
            row.Children.Add(x);
        }
        var chip = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 6), Child = row };
        if (tip != null) ToolTip.SetTip(chip, tip);
        chip.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
        chip.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        chip.BorderThickness = new Thickness(1);
        return chip;
    }

    /// <summary>A button that is only its content (no frame, no hover colour): the ✕ of a chip.</summary>
    private static IControlTemplate FlatTemplate()
        => new FuncControlTemplate<Button>((b, _) => new ContentPresenter
        {
            Name = "PART_ContentPresenter",
            Background = Brushes.Transparent,
            [!ContentPresenter.ContentProperty] = b[!ContentControl.ContentProperty],
            [!ContentPresenter.ContentTemplateProperty] = b[!ContentControl.ContentTemplateProperty],
            [!ContentPresenter.PaddingProperty] = b[!TemplatedControl.PaddingProperty],
        });

    /// <summary>A small button in the app's SmallButton look.</summary>
    public static Button Small(string text, EventHandler<RoutedEventArgs> click, string? tip = null)
    {
        var b = new Button { Content = text, Theme = Ui.Theme("SmallButton") };
        if (tip != null) ToolTip.SetTip(b, tip);
        b.Click += click;
        return b;
    }

    /// <summary>The ⋯ button of a narrow place: its menu does what the buttons do that have no room there.</summary>
    public static Button MoreButton(Func<IEnumerable<Button>> buttons)
    {
        var more = new Button { Content = "⋯", Padding = new Thickness(11, 6, 11, 6), Margin = new Thickness(0, 0, 8, 4) };
        ToolTip.SetTip(more, "More");
        more.Click += (_, _) =>
        {
            var menu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedLeft };
            foreach (var b in buttons())
            {
                var item = new MenuItem { Header = b.Content, IsEnabled = b.IsEnabled };
                if (ToolTip.GetTip(b) is { } tip) ToolTip.SetTip(item, tip);
                item.Click += (_, _) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, b));
                menu.Items.Add(item);
            }
            menu.Open(more);
        };
        return more;
    }

    /// <summary>Something wider than a narrow box: it scrolls sideways (the mouse wheel still scrolls the page it stands on).</summary>
    public static ScrollViewer Sideways(Control wide)
        => new() { Content = wide, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

    /// <summary>A toggle that turns bright yellow with a ring when on (the app's "on" look).</summary>
    public static ToggleButton OnToggle(string text, bool on, string? tip = null)
    {
        var t = new ToggleButton { Content = text, IsChecked = on, Theme = Ui.Theme("ModeToggle"), Padding = new Thickness(10, 0, 10, 0), Height = 26 };
        if (tip != null) ToolTip.SetTip(t, tip);
        return t;
    }

    /// <summary>A card in the Settings look.</summary>
    public static Border Card(Control child, Thickness? margin = null)
        => new() { Theme = Ui.Theme("Card"), Child = child, Margin = margin ?? new Thickness(0, 0, 10, 10), Padding = new Thickness(12, 10, 12, 10) };

    /// <summary>"Colour" submenu: the palette and "No colour".</summary>
    public static MenuItem ColorMenu(string current, Action<string> pick)
    {
        var menu = new MenuItem { Header = "Colour" };
        foreach (var hex in Palette)
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(Dot(hex, 12));
            head.Children.Add(new TextBlock { Text = hex });
            var item = new MenuItem
            {
                Header = head, ToggleType = MenuItemToggleType.CheckBox, IsChecked = string.Equals(current, hex, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) => pick(hex);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var none = new MenuItem { Header = "No colour", ToggleType = MenuItemToggleType.CheckBox, IsChecked = string.IsNullOrWhiteSpace(current) };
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
