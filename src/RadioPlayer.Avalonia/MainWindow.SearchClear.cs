using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using IconControl = RadioPlayer.Controls.Icon;

namespace RadioPlayer;

/// <summary>
/// The × at the right end of a search box (as in Settings' "Find a setting"): it shows while words are typed and clears them;
/// Esc in the box does the same. It takes the box's colour (red while a search is on). Hideable: Settings › Show / hide › Search boxes.
/// </summary>
public partial class MainWindow
{
    private const string SearchClearGroup = "Search boxes", SearchClearLabel = "Clear (×) button in search boxes";

    /// <summary>Puts the × over the right end of <paramref name="box"/>, in <paramref name="host"/> (the grid that holds the box).</summary>
    private void AddSearchClear(TextBox box, Grid host)
    {
        string key = _vis.AddExtra(SearchClearGroup, SearchClearLabel);
        var glyph = new IconControl { Kind = "x", Width = 11, Height = 11 };
        glyph.Bind(IconControl.ForegroundProperty, box.GetObservable(TemplatedControl.ForegroundProperty));
        var button = new Button
        {
            Theme = Ui.Theme("IconButton"),
            Width = 26, Height = 26,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
            Content = glyph,
            Focusable = false,
            IsVisible = false,
        };
        ToolTip.SetTip(button, "Clear the search (Esc)");
        Grid.SetRow(button, Grid.GetRow(box));
        Grid.SetColumn(button, Grid.GetColumn(box));
        Grid.SetRowSpan(button, Grid.GetRowSpan(box));
        Grid.SetColumnSpan(button, Grid.GetColumnSpan(box));
        host.Children.Add(button);

        // the words stop before the ×
        var pad = box.Padding;
        box.Padding = new Thickness(pad.Left, pad.Top, Math.Max(pad.Right, 30), pad.Bottom);

        void Update() => button.IsVisible = (box.Text ?? "").Length > 0 && !_vis.Visibility.IsHidden(key);
        box.TextChanged += (_, _) => Update();
        _vis.Visibility.Changed += Update;
        button.Click += (_, _) => { box.Clear(); box.Focus(); };
        // (WPF's PreviewKeyDown: a tunnelling handler)
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || (box.Text ?? "").Length == 0) return;
            box.Clear();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Update();
    }
}
