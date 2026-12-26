using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace RadioPlayer;

/// <summary>Tiny "type a value" dialog, built in code.</summary>
public static class PromptWindow
{
    public static string? Ask(Window owner, string title, string label, string initial = "")
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 6, 0, 16) };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        if (Ui.Theme("PrimaryButton") is { } primary) ok.Theme = primary;
        else ok.Classes.Add("accent");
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
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        Ui.WindowLook(win);
        DarkTitleBar.Apply(win);
        CornerHelp.Attach(win, WindowHelp.Prompt);
        ok.Click += (_, _) => win.Close(true);
        cancel.Click += (_, _) => win.Close(false);      // (Esc clicks Cancel)
        win.Opened += (_, _) => Dispatcher.UIThread.Post(() => { box.Focus(); box.SelectAll(); });
        return Ui.ShowDialog(win, owner) == true ? box.Text ?? "" : null;
    }
}
