using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>Asks for the exit code or the operator lock's PIN (hidden typing) and runs the check/retry loop around them.</summary>
public static class CodeDialog
{
    /// <summary>A box whose typing is hidden (WPF's PasswordBox).</summary>
    private static TextBox PasswordBox(Thickness margin) => new() { PasswordChar = '•', RevealPassword = false, Margin = margin };

    /// <summary>One password box. Returns null when cancelled.</summary>
    public static string? Ask(Window? owner, string title, string message, string okText = "OK")
    {
        var box = PasswordBox(new Thickness(0, 8, 0, 0));
        var ok = Ui.Button(okText, null, primary: true, minWidth: 90);
        ok.IsDefault = true;
        ok.Margin = new Thickness(0);
        var cancel = Ui.Button("Cancel", null, minWidth: 80);
        cancel.IsCancel = true;

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(CornerHelp.Room(Ui.Text(message)));
        panel.Children.Add(box);
        panel.Children.Add(Ui.ButtonBar(cancel, ok));

        var win = Ui.Dialog(owner, title, 420, 190, panel, resizable: false);
        CornerHelp.Attach(win, WindowHelp.Code);
        win.SizeToContent = SizeToContent.Height;
        ok.Click += (_, _) => win.Close(true);
        cancel.Click += (_, _) => win.Close(false);      // (Esc clicks Cancel)
        win.Opened += (_, _) => Dispatcher.UIThread.Post(() => box.Focus());
        return Ui.ShowDialog(win, owner) == true ? box.Text ?? "" : null;
    }

    /// <summary>Two boxes (code and repeat). Returns null when cancelled; keeps asking until the two match.</summary>
    public static string? AskNew(Window? owner, string title, string message)
    {
        var first = PasswordBox(new Thickness(0, 8, 0, 8));
        var second = PasswordBox(new Thickness(0));
        var error = Ui.Text("", size: 12);
        error.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        error.Margin = new Thickness(0, 8, 0, 0);
        var ok = Ui.Button("Set code", null, primary: true, minWidth: 90);
        ok.IsDefault = true;
        ok.Margin = new Thickness(0);
        var cancel = Ui.Button("Cancel", null, minWidth: 80);
        cancel.IsCancel = true;

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(CornerHelp.Room(Ui.Text(message)));
        panel.Children.Add(Ui.Text($"New code (at least {ExitLock.MinLength} characters)", muted: true, size: 12));
        panel.Children.Add(first);
        panel.Children.Add(Ui.Text("Type it again", muted: true, size: 12));
        panel.Children.Add(second);
        panel.Children.Add(error);
        panel.Children.Add(Ui.ButtonBar(cancel, ok));

        var win = Ui.Dialog(owner, title, 440, 300, panel, resizable: false);
        CornerHelp.Attach(win, WindowHelp.CodeSet);
        win.SizeToContent = SizeToContent.Height;
        ok.Click += (_, _) =>
        {
            string a = first.Text ?? "", b = second.Text ?? "";
            if (a.Length < ExitLock.MinLength) { error.Text = $"The code needs at least {ExitLock.MinLength} characters."; return; }
            if (a != b) { error.Text = "The two codes are not the same."; return; }
            win.Close(true);
        };
        cancel.Click += (_, _) => win.Close(false);
        win.Opened += (_, _) => Dispatcher.UIThread.Post(() => first.Focus());
        return Ui.ShowDialog(win, owner) == true ? first.Text ?? "" : null;
    }

    /// <summary>
    /// Ask for the code until it is right or the user gives up. Returns true when the code was right
    /// (or no lock is set). <paramref name="onRefused"/> is told about every wrong try, for the log.
    /// </summary>
    public static bool Verify(Window? owner, CodeLock gate, string title, string message, string okText = "OK", Action<string>? onRefused = null)
    {
        while (true)
        {
            if (!gate.IsEnabled) return true;
            var code = Ask(owner, title, message, okText);
            if (code == null) return false;

            var result = gate.Verify(code);
            if (result.Ok) return true;

            if (result.LockedOut)
            {
                onRefused?.Invoke($"Wrong exit code, locked for {result.Wait.TotalSeconds:0} s");
                Ui.Warn(owner, $"That is not the code, and there have been too many tries.\nWait {result.Wait.TotalSeconds:0} seconds before trying again.", title);
            }
            else
            {
                onRefused?.Invoke("Wrong exit code");
                Ui.Warn(owner, $"That is not the code. {result.TriesLeft} more {(result.TriesLeft == 1 ? "try" : "tries")} before a waiting time.", title);
            }
        }
    }

    /// <summary>
    /// The operator lock's PIN box ("Settings is locked. Type the PIN to open it."). A wrong PIN is said in the box itself; after
    /// five, the box says how long to wait. True when the right PIN was typed (the lock is then open for a while).
    /// <paramref name="check"/>: another way to check the PIN (the volume's padlock, which opens only the volume).
    /// </summary>
    public static bool Unlock(Window? owner, OperatorLock gate, string message, Action<string>? onRefused = null,
                              Func<string, DateTime, ExitAttempt>? check = null)
    {
        var box = PasswordBox(new Thickness(0, 10, 0, 0));
        box.MaxLength = OperatorLock.PinMax;
        var note = Ui.Text("", size: 12);
        note.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        note.Margin = new Thickness(0, 6, 0, 0);
        var ok = Ui.Button("Unlock", null, primary: true, minWidth: 90);
        ok.IsDefault = true;
        ok.Margin = new Thickness(0);
        var cancel = Ui.Button("Cancel", null, minWidth: 80);
        cancel.IsCancel = true;

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(CornerHelp.Room(Ui.Text(message)));
        panel.Children.Add(box);
        panel.Children.Add(note);
        panel.Children.Add(Ui.ButtonBar(cancel, ok));

        var win = Ui.Dialog(owner, "Operator lock", 400, 200, panel, resizable: false);
        CornerHelp.Attach(win, WindowHelp.OperatorLock);
        win.SizeToContent = SizeToContent.Height;
        ok.Click += (_, _) =>
        {
            string pin = (box.Text ?? "").Trim();
            if (pin.Length == 0) { note.Text = "Type the PIN first."; box.Focus(); return; }
            var r = (check ?? gate.TryPin)(pin, DateTime.Now);
            if (r.Ok) { win.Close(true); return; }
            box.Text = "";
            box.Focus();
            if (r.LockedOut)
            {
                note.Text = $"Too many wrong tries: wait {Math.Ceiling(r.Wait.TotalSeconds):0} s.";
                onRefused?.Invoke($"Operator lock: wrong PIN, locked for {Math.Ceiling(r.Wait.TotalSeconds):0} s");
            }
            else
            {
                note.Text = "Wrong PIN.";
                onRefused?.Invoke("Operator lock: wrong PIN");
            }
        };
        cancel.Click += (_, _) => win.Close(false);      // (Esc clicks Cancel)
        win.Opened += (_, _) => Dispatcher.UIThread.Post(() => box.Focus());
        return Ui.ShowDialog(win, owner) == true;
    }
}
