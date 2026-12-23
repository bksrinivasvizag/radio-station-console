using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;

namespace RadioPlayer.Controls;

/// <summary>
/// The small ⓘ beside a title, a tick box or a list: <c>&lt;c:Info Text="…"/&gt;</c>. A help line stands behind it instead of
/// taking room on the page: it shows while the mouse is on the icon, and stays open after a click (a click elsewhere closes it).
/// Warnings and live words (a missing sound card, a count) never go in here: they stay on the page.
/// </summary>
public sealed class Info : Button
{
    public static readonly StyledProperty<string> TextProperty = AvaloniaProperty.Register<Info, string>(nameof(Text), "");

    private readonly TextBlock _tip = Words(), _words = Words();
    private readonly Icon _icon = new() { Kind = "info", Width = 15, Height = 15 };
    private Popup? _popup;

    /// <summary>The help words (Ctrl shortcuts are shown as the Mac's).</summary>
    public string Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }

    protected override Type StyleKeyOverride => typeof(Button);

    public Info()
    {
        Template = new FuncControlTemplate<Info>((_, _) => new Border
        {
            Background = Brushes.Transparent,
            Child = new ContentPresenter { Name = "PART_ContentPresenter", Content = _icon },
        });
        Padding = new Thickness(0);
        MinWidth = MinHeight = 0;
        Width = Height = 20;
        Margin = new Thickness(4, -3, 0, -3);             // (no taller than the words it stands beside)
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Left;
        Cursor = new Cursor(StandardCursorType.Help);
        _icon.SetResourceReference(Icon.ForegroundProperty, "InfoBrush");
        ToolTip.SetTip(this, _tip);
        ToolTip.SetShowDelay(this, 250);
        AutomationProperties.SetName(this, "Help");
        Click += (_, _) => Open();
    }

    /// <summary>A title, a tick box or a line with its ⓘ right after it (the title's margin goes to the two of them).</summary>
    public static StackPanel Beside(Control title, string text)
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
        if (panel.Children.Count == 0 || panel.Children[^1] is not Control last) return;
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

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TextProperty) return;
        string words = Ui.KeyText((Text ?? "").Replace("Ctrl + ", "Ctrl+"));
        _tip.Text = _words.Text = words;
        AutomationProperties.SetHelpText(this, words);
    }

    private void Open()
    {
        ToolTip.SetIsOpen(this, false);
        if (_popup == null)
        {
            var box = new Border { Child = _words, Padding = new Thickness(12, 9), CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1) };
            box.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
            box.SetResourceReference(Border.BorderBrushProperty, "InfoBrush");
            _popup = new Popup
            {
                Child = box, PlacementTarget = this, Placement = PlacementMode.BottomEdgeAlignedLeft, VerticalOffset = 2, IsLightDismissEnabled = true,
            };
            ((ISetLogicalParent)_popup).SetParent(this);
        }
        _popup.IsOpen = !_popup.IsOpen;
    }

    private static TextBlock Words()
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 400, FontSize = 12.5, FontWeight = FontWeight.Normal };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        return t;
    }
}
