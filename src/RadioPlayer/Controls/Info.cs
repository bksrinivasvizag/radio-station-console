using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace RadioPlayer.Controls;

/// <summary>
/// The small ⓘ beside a title, a tick box or a list: <c>&lt;c:Info Text="…"/&gt;</c>. A help line stands behind it instead of
/// taking room on the page: it shows while the mouse is on the icon, and stays open after a click (a click elsewhere closes it).
/// Warnings and live words (a missing sound card, a count) never go in here: they stay on the page.
/// </summary>
public sealed class Info : Button
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(Info),
        new PropertyMetadata("", (d, _) => ((Info)d).TextChanged()));

    private readonly TextBlock _tip = Words(), _words = Words();
    private Popup? _popup;
    private DateTime _closedAt;

    /// <summary>The help words.</summary>
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public Info()
    {
        var back = new FrameworkElementFactory(typeof(Border));
        back.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        back.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        Template = new ControlTemplate(typeof(Button)) { VisualTree = back };
        var icon = new Icon { Kind = "info", Width = 15, Height = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(Icon.ForegroundProperty, "InfoBrush");
        Content = icon;
        Width = Height = 20;
        Margin = new Thickness(4, -3, 0, -3);             // (no taller than the words it stands beside)
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Left;
        Cursor = Cursors.Help;
        FocusVisualStyle = null;
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 250);
        ToolTipService.SetShowDuration(this, 60000);
        AutomationProperties.SetName(this, "Help");
        Click += (_, _) => Open();
    }

    /// <summary>A title, a tick box or a line with its ⓘ right after it (the title's margin goes to the two of them).</summary>
    public static StackPanel Beside(FrameworkElement title, string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = title.Margin, HorizontalAlignment = HorizontalAlignment.Left };
        title.Margin = new Thickness(0);
        title.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(title);
        row.Children.Add(new Info { Text = text });
        return row;
    }

    /// <summary>Puts an ⓘ on the last thing added to a panel: at the end of a line, right after a title or a tick box, or at the right of a row.</summary>
    public static void AddTo(Panel panel, string text)
    {
        if (panel.Children.Count == 0 || panel.Children[panel.Children.Count - 1] is not FrameworkElement last) return;
        if (last is WrapPanel or StackPanel { Orientation: Orientation.Horizontal })
        {
            ((Panel)last).Children.Add(new Info { Text = text });
            return;
        }
        panel.Children.Remove(last);
        if (last is TextBlock or CheckBox)
        {
            panel.Children.Add(Beside(last, text));
            return;
        }
        var row = new DockPanel { Margin = last.Margin };
        last.Margin = new Thickness(0);
        var info = new Info { Text = text };
        DockPanel.SetDock(info, Dock.Right);
        row.Children.Add(info);
        row.Children.Add(last);
        panel.Children.Add(row);
    }

    private void TextChanged()
    {
        _tip.Text = _words.Text = Text ?? "";
        AutomationProperties.SetHelpText(this, Text ?? "");
    }

    private void Open()
    {
        if (_popup == null)
        {
            var box = new Border { Child = _words, Padding = new Thickness(12, 9, 12, 9), CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1) };
            box.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
            box.SetResourceReference(Border.BorderBrushProperty, "InfoBrush");
            _popup = new Popup
            {
                Child = box, PlacementTarget = this, Placement = PlacementMode.Bottom, VerticalOffset = 2, StaysOpen = false, AllowsTransparency = true,
            };
            _popup.Closed += (_, _) => { _closedAt = DateTime.UtcNow; ToolTipService.SetIsEnabled(this, true); };
        }
        // (a click on the icon while the words are open has already closed them: it must not open them again)
        if ((DateTime.UtcNow - _closedAt).TotalMilliseconds < 250) return;
        ToolTipService.SetIsEnabled(this, false);          // (the same words are not shown twice)
        _popup.IsOpen = true;
    }

    private static TextBlock Words()
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 400, FontSize = 12.5, FontWeight = FontWeights.Normal };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        return t;
    }
}
