using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RadioPlayer.Core.Models;

namespace RadioPlayer;

/// <summary>Small helpers for building dialogs in code with the app's look.</summary>
public static class Ui
{
    /// <summary>
    /// A style or brush by its key: the app's own (App.xaml), else the main window's (MainWindow.xaml keeps SmallButton, BkIcon…).
    /// Never throws: a key that is nowhere gives the plain look (null style) or a grey brush, instead of ending the program
    /// (opening the Recorder used to crash on "SmallButton").
    /// </summary>
    public static object? Find(string key)
    {
        var app = Application.Current;
        if (app == null) return null;
        return app.TryFindResource(key)
               ?? app.Windows.OfType<MainWindow>().FirstOrDefault()?.TryFindResource(key)
               ?? app.MainWindow?.TryFindResource(key);
    }

    public static Style Style(string key) => (Find(key) as Style)!;
    public static Brush Brush(string key) => Find(key) as Brush ?? Brushes.Gray;

    /// <summary>A themed window with the dark title bar, centred on its owner.</summary>
    public static Window Dialog(Window? owner, string title, double width, double height, UIElement content, bool resizable = true)
    {
        var w = new Window
        {
            Title = title,
            Content = content,
            Width = width,
            Height = height,
            MinWidth = Math.Min(width, 360),
            Owner = owner,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
            ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize,
            Style = Style("AppWindow")
        };
        DarkTitleBar.Apply(w);
        return w;
    }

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
        t.SetResourceReference(TextBlock.ForegroundProperty, muted ? "MutedBrush" : "TextBrush");      // (follows the colour theme)
        return t;
    }

    /// <summary>Small bold caption above a group of fields.</summary>
    public static TextBlock Caption(string text, double topMargin = 14)
    {
        var t = new TextBlock
        {
            Text = text.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, topMargin, 0, 6)
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return t;
    }

    public static Button Button(string text, RoutedEventHandler? click = null, bool primary = false, double minWidth = 0)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0), MinWidth = minWidth };
        if (primary) b.Style = Style("PrimaryButton");
        if (click != null) b.Click += click;
        return b;
    }

    public static StackPanel ButtonBar(params Button[] buttons)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var b in buttons) p.Children.Add(b);
        return p;
    }

    /// <summary>One "label ... field" line.</summary>
    public static Grid Row(string label, UIElement field, double labelWidth = 150, double bottom = 8)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, bottom) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var t = Text(label, muted: true);
        t.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(t);
        Grid.SetColumn((FrameworkElement)field, 1);
        g.Children.Add(field);
        return g;
    }

    public static ComboBox Combo<T>(IEnumerable<T> items, T? selected = default, Func<T, string>? display = null) where T : notnull
    {
        var c = new ComboBox();
        foreach (var i in items) c.Items.Add(new ComboItem<T>(i, display?.Invoke(i) ?? i.ToString() ?? ""));
        c.DisplayMemberPath = nameof(ComboItem<T>.Text);
        if (selected != null)
            foreach (ComboItem<T> ci in c.Items)
                if (EqualityComparer<T>.Default.Equals(ci.Value, selected)) { c.SelectedItem = ci; break; }
        if (c.SelectedItem == null && c.Items.Count > 0) c.SelectedIndex = 0;
        return c;
    }

    public static T? Picked<T>(ComboBox c) => c.SelectedItem is ComboItem<T> ci ? ci.Value : default;

    public static void Info(Window? owner, string message, string title = AppSettings.AppName)
        => Choose(owner, message, new[] { "OK" }, 0, title);

    public static void Warn(Window? owner, string message, string title = AppSettings.AppName)
        => Choose(owner, message, new[] { "OK" }, 0, title);

    /// <summary>A themed question with several answers. Returns the index of the clicked button, or -1 when the window is closed (Esc, the X).</summary>
    public static int Choose(Window? owner, string message, string[] buttons, int primary = 0, string title = AppSettings.AppName, int defaultIndex = -1)
    {
        int result = -1;
        Window? win = null;
        var bar = new Button[buttons.Length];
        for (int i = 0; i < buttons.Length; i++)
        {
            int index = i;
            bar[i] = Button(buttons[i], (_, _) => { result = index; win?.Close(); }, primary: i == primary, minWidth: 90);
        }
        bar[defaultIndex >= 0 ? defaultIndex : primary].IsDefault = true;

        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(Text(message));
        root.Children.Add(ButtonBar(bar));
        win = Dialog(owner, title, 480, 200, root, resizable: false);
        win.SizeToContent = SizeToContent.Height;
        win.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) win.Close(); };
        win.ShowDialog();
        return result;
    }

    /// <summary>Yes/No question. "No" is the default answer (Enter), so a stray key press never confirms.</summary>
    public static bool Confirm(Window? owner, string message, string title = AppSettings.AppName)
        => Choose(owner, message, new[] { "Yes", "No" }, 0, title, defaultIndex: 1) == 0;
}

public sealed record ComboItem<T>(T Value, string Text)
{
    public override string ToString() => Text;
}
