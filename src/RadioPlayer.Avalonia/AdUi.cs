using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>Small parts the ad windows share. What differs between Windows and the Mac is here, so the windows themselves are the same.</summary>
internal static class AdUi
{
    /// <summary>A window with its ⓘ; Esc closes it.</summary>
    public static Window Win(Window owner, string title, double width, double height, Control content, string help, Panel? helpRow = null)
    {
        var win = Ui.Dialog(owner, title, width, height, content);
        CornerHelp.Attach(win, help, helpRow);
        // (bubbling: an open list or calendar takes Esc first)
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) { e.Handled = true; win.Close(); } };
        return win;
    }

    public static void ShowDialog(Window win) => Ui.ShowDialog(win);
    public static Window WindowOf(Control e) => (TopLevel.GetTopLevel(e) as Window)!;

    public static T Tip<T>(T e, string? tip) where T : Control
    {
        ToolTip.SetTip(e, string.IsNullOrEmpty(tip) ? null : tip);
        return e;
    }

    public static T Colour<T>(T e, string brush) where T : Control
    {
        e.SetResourceReference(e is TextBlock ? TextBlock.ForegroundProperty : e is Icon ? Icon.ForegroundProperty : TemplatedControl.ForegroundProperty, brush);
        return e;
    }

    public static void Back(Border b, string brush) => b.SetResourceReference(Border.BackgroundProperty, brush);
    public static void Edge(Border b, string brush) => b.SetResourceReference(Border.BorderBrushProperty, brush);

    public static Button Small(string text, string tip, Action click, string? icon = null)
    {
        object content = text;
        if (icon != null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Icon { Kind = icon, Width = 13, Height = 13, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = text, Margin = new Thickness(6, 0, 0, 0) });
            content = row;
        }
        var b = new Button { Content = content, Theme = Ui.Theme("SmallButton"), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => click();
        return Tip(b, tip);
    }

    public static Button IconBtn(string kind, string tip, Action click)
    {
        var b = new Button { Content = kind == "more" ? "⋯" : new Icon { Kind = kind, Width = 13, Height = 13 }, Theme = Ui.Theme("BkIcon"), Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => click();
        return Tip(b, tip);
    }

    public static ToggleButton Toggle(string text, string tip, bool on, Action<bool> click)
    {
        var b = new ToggleButton { Content = text, Theme = Ui.Theme("ModeToggle"), IsChecked = on, Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(0, 0, 4, 0) };
        b.Click += (_, _) => click(b.IsChecked == true);
        return Tip(b, tip);
    }

    public static CheckBox Check(string text, string tip, bool on, Action<bool> click)
    {
        var b = new CheckBox { Content = text.Length > 0 ? text : null, IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => click(b.IsChecked == true);
        return Tip(b, tip);
    }

    public static RadioButton Radio(string text, string group, string tip, bool on, Action click)
    {
        var b = new RadioButton { Content = text, GroupName = group, IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => click();
        return Tip(b, tip);
    }

    public static TextBox Box(string text, double width = double.NaN, int most = 0)
        => new() { Text = text, Width = width, MaxLength = most, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>A box for a number or a time: small, its text in the middle.</summary>
    public static TextBox Short(string text, double width = 54)
        => new() { Text = text, Width = width, MinWidth = 0, MaxLength = 7, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    public static TextBox Lines(string text, double height)
        => new() { Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = height, MaxHeight = height * 2.5, VerticalContentAlignment = VerticalAlignment.Top };

    public static CalendarDatePicker Date(DateTime? day, double width = 140)
    {
        var d = new CalendarDatePicker { SelectedDate = day, Width = width, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        d.SetResourceReference(TemplatedControl.BackgroundProperty, "Panel2Brush");           // (as the text boxes beside it)
        d.SetResourceReference(TemplatedControl.BorderBrushProperty, "BorderBrush");
        return d;
    }

    public static StackPanel Line(params Control[] parts)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var x in parts) p.Children.Add(x);
        return p;
    }

    /// <summary>Words between two boxes of a line.</summary>
    public static TextBlock Word(string text, double left = 8, double right = 8)
    {
        var t = Ui.Text(text, wrap: false);
        t.Margin = new Thickness(left, 0, right, 0);
        return t;
    }

    /// <summary>
    /// A box to type in, with a list of names behind its ▾. While typing, the rest of the first name that fits is filled in
    /// (selected, so typing on replaces it).
    /// </summary>
    public static Grid WithList(TextBox box, Func<IEnumerable<string>> names, string tip)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(box);
        var open = new Button { Content = "▾", Theme = Ui.Theme("SmallButton"), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(3, 0, 0, 0), Focusable = false };
        Tip(open, tip);
        Grid.SetColumn(open, 1);
        g.Children.Add(open);
        string last = box.Text ?? "";
        string? filled = null;                                   // (TextChanged comes later here: this one is not typed)
        open.Click += (_, _) =>
        {
            var list = names().ToList();
            Menu(open, list.Count == 0 ? new (string Text, Action? Do)[] { ("Nothing here yet: type a name", null) } : list.Select(n => new ValueTuple<string, Action?>(n, () =>
            {
                last = filled = n;
                box.Text = n;
                box.CaretIndex = n.Length;
                box.Focus();
            })));
        };
        box.TextChanged += (_, _) =>
        {
            string now = box.Text ?? "";
            bool own = now == filled;
            filled = null;
            if (own) return;
            bool grew = now.Length > last.Length && now.StartsWith(last, StringComparison.CurrentCultureIgnoreCase);
            last = now;
            if (!grew || !box.IsFocused || box.CaretIndex != now.Length || now.Trim().Length < 2) return;
            if (names().FirstOrDefault(n => n.Length > now.Length && n.StartsWith(now, StringComparison.CurrentCultureIgnoreCase)) is not { } hit) return;
            filled = now + hit[now.Length..];
            box.Text = filled;
            box.SelectionStart = now.Length;
            box.SelectionEnd = now.Length + hit[now.Length..].Length;
        };
        return g;
    }

    public static void Menu(Control at, IEnumerable<(string Text, Action? Do)> items)
    {
        var menu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedLeft, MaxHeight = 420 };
        foreach (var (text, act) in items)
        {
            if (text == "-") { menu.Items.Add(new Separator()); continue; }
            var item = new MenuItem { Header = new TextBlock { Text = text }, IsEnabled = act != null };
            if (act != null) item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
        menu.Open(at);
    }

    public static void OnClick(Control e, Action click) => e.PointerPressed += (_, a) =>
    {
        if (!a.GetCurrentPoint(e).Properties.IsLeftButtonPressed) return;
        a.Handled = true;
        click();
    };

    public static void OnEnter(TextBox box, Action act)
        => box.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key is Key.Enter or Key.Return) { e.Handled = true; act(); } }, RoutingStrategies.Tunnel);

    public static void Hand(Control e) => e.Cursor = new Cursor(StandardCursorType.Hand);

    // ---------------------------------------------------------------- files

    public static string[] OpenSounds(Window owner, string title, bool many)
    {
        var sounds = ("Sound files", new[] { "mp3", "wav", "flac", "ogg", "m4a", "aac", "wma", "opus", "aif", "aiff" });
        var all = ("All files", new[] { "*" });
        return many ? Ui.OpenFiles(owner, title, sounds, all) ?? Array.Empty<string>() : Ui.OpenFile(owner, title, sounds, all) is { } one ? new[] { one } : Array.Empty<string>();
    }

    public static string? SaveAs(Window owner, string title, string name, string kind, string ext) => Ui.SaveFile(owner, title, $"{name}.{ext}", (kind, new[] { ext }));

    public static void Open(string path) => Ui.OpenPath(path);

    public static Control? Picture(byte[]? png, double height)
    {
        if (png is not { Length: > 0 }) return null;
        try { return new Image { Source = new Bitmap(new MemoryStream(png)), MaxHeight = height, MaxWidth = height * 2.6, Stretch = Stretch.Uniform }; }
        catch { return null; }
    }

    // ---------------------------------------------------------------- the same everywhere

    /// <summary>"12 – 0:35": how long a sound is, read from the file (not on the window's thread: a network drive can be slow).</summary>
    public static async Task<double> LengthOf(string path)
        => await Task.Run(() => { try { return TrackInfo.Read(path).Duration.TotalSeconds; } catch { return 0; } });

    /// <summary>"1:05", "65", "12.5" as seconds; "" is 0; null when it is no time.</summary>
    public static double? Seconds(string? text)
    {
        text = (text ?? "").Trim().Replace(',', '.');
        if (text.Length == 0) return 0;
        var p = text.Split(':');
        double all = 0;
        foreach (var x in p)
        {
            if (p.Length > 3 || !double.TryParse(x, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out double v)) return null;
            all = all * 60 + v;
        }
        return all;
    }

    /// <summary>12.5 → "0:12.5"; 0 → "".</summary>
    public static string SecondsText(double s)
        => s <= 0 ? "" : $"{(int)(s / 60)}:{(s % 60).ToString(Math.Abs(s % 1) < 0.05 ? "00" : "00.0", System.Globalization.CultureInfo.InvariantCulture)}";

    public static int Number(TextBox box, int least, int most, int otherwise)
        => int.TryParse(box.Text?.Trim(), out int n) ? Math.Clamp(n, least, most) : otherwise;

    public static string StateBrush(AdState s) => s switch
    {
        AdState.On => "AccentBrush", AdState.EndsSoon => "WarnBrush", AdState.Waiting => "InfoBrush", AdState.Problem => "DangerBrush", _ => "MutedBrush",
    };
}
