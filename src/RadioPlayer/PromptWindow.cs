using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using System.Windows;
using System.Windows.Controls;

namespace RadioPlayer;

/// <summary>Tiny "type a value" dialog, built in code.</summary>
public static class PromptWindow
{
    public static string? Ask(Window owner, string title, string label, string initial = "")
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 6, 0, 16) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, Style = Ui.Style("PrimaryButton") };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(box);
        panel.Children.Add(buttons);

        var win = new Window
        {
            Title = title,
            Content = panel,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        DarkTitleBar.Apply(win);
        CornerHelp.Attach(win, WindowHelp.Prompt);
        ok.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return win.ShowDialog() == true ? box.Text : null;
    }
}
