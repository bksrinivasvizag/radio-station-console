#if RSC_TESTHOOK
// Test builds only (dotnet build/publish -p:RscTestHook=true); the released app does not contain this code.
// Lets a test session on another computer look at the app's windows and press its buttons without the Mac's
// screen-recording or accessibility permissions: put commands, one per line, in <RSC_TESTHOOK_DIR>/cmd.txt; the app reads
// the file about once a second, deletes it, runs the commands and writes what happened to <dir>/done.txt.
//   snap <name>            pictures of every open window: <name>-0.png, <name>-1.png… (list in <name>.txt)
//   click <x:Name>         presses a button (toggles a toggle button / check box)
//   select <x:Name> <n>    selects item n of a list, tab control or combo box
//   text <x:Name> <text>   types text into a text box
//   tree <x:Name> <file>   writes the control tree under a named control (types, names, texts, visible) to <dir>/<file>
//   info [words]           lists the ⓘ icons on screen, or clicks the one with these words
//   size <w> <h>           sets the size of the newest window
//   close                  closes the newest window that is not the main window
using Avalonia.VisualTree;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace RadioPlayer;

internal static class TestHook
{
    private static string _dir = "";

    public static void Start()
    {
        _dir = Environment.GetEnvironmentVariable("RSC_TESTHOOK_DIR") ?? "";
        if (_dir.Length == 0) return;
        Directory.CreateDirectory(_dir);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Check();
        timer.Start();
    }

    private static IReadOnlyList<Window> Windows
        => Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life
            ? life.Windows.Where(w => w.IsVisible).ToList()
            : Array.Empty<Window>();

    private static void Check()
    {
        var file = Path.Combine(_dir, "cmd.txt");
        if (!File.Exists(file)) return;
        string[] lines;
        try { lines = File.ReadAllLines(file); File.Delete(file); } catch { return; }
        var log = new StringBuilder();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            try { log.AppendLine(line + " -> " + Run(line)); }
            catch (Exception ex) { log.AppendLine(line + " -> ERROR " + ex.GetType().Name + ": " + ex.Message); }
        }
        File.AppendAllText(Path.Combine(_dir, "done.txt"), log.ToString());
    }

    private static string Run(string line)
    {
        var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        string Arg(int i) => parts.Length > i ? parts[i] : "";
        switch (parts[0])
        {
            case "snap":
            {
                var name = Arg(1).Length > 0 ? Arg(1) : "snap";
                var list = new List<string>();
                int i = 0;
                foreach (var w in Windows)
                {
                    var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(w.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(w.Bounds.Height)));
                    using var bmp = new RenderTargetBitmap(size, new Vector(96, 96));
                    bmp.Render(w);
                    var png = Path.Combine(_dir, $"{name}-{i++}.png");
                    bmp.Save(png);
                    list.Add($"{Path.GetFileName(png)}\t{w.Title}\t{w.Bounds.Width:0}x{w.Bounds.Height:0}");
                }
                File.WriteAllLines(Path.Combine(_dir, name + ".txt"), list);
                return $"{list.Count} window(s)";
            }
            case "click":
            {
                var c = Find(Arg(1));
                switch (c)
                {
                    case ToggleButton t: t.IsChecked = !(t.IsChecked ?? false); return "toggled to " + t.IsChecked;
                    // posted: a button that opens a dialog would otherwise hold this timer until the dialog closes
                    case Button b: Dispatcher.UIThread.Post(() => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))); return "clicked";
                    default: return "not a button: " + c.GetType().Name;
                }
            }
            case "select":
            {
                var c = Find(Arg(1));
                int n = int.Parse(Arg(2));
                if (c is SelectingItemsControl s) { s.SelectedIndex = n; return $"selected {s.SelectedIndex}: {s.SelectedItem}"; }
                return "not a list: " + c.GetType().Name;
            }
            case "tab":
            {
                // tab <n> [k]: selects tab n of the k-th tab control (default 0) in the newest window
                var w = Windows.Last();
                var tabs = w.GetLogicalDescendants().OfType<TabControl>().ToList();
                var t = tabs[Arg(2).Length > 0 ? int.Parse(Arg(2)) : 0];
                t.SelectedIndex = int.Parse(Arg(1));
                return $"{w.Title}: tab {t.SelectedIndex} of {tabs.Count} tab control(s)";
            }
            case "items":
            {
                if (Find(Arg(1)) is ItemsControl ic)
                    return string.Join(" | ", ic.Items.Cast<object?>().Select((x, i) => $"{i}={x}"));
                return "not a list";
            }
            case "invoke":
            {
                // invoke <MainWindow method> <a,b,…>: the method's parameters get the texts split at "," in order
                // (a list parameter gets its text split at "|", an int is parsed), the others their default values
                var main = Ui.MainWindow ?? throw new InvalidOperationException("no main window");
                var m = main.GetType().GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                    .First(x => x.Name == Arg(1));
                var ps = m.GetParameters();
                var given = Arg(2).Length > 0 ? Arg(2).Split(',') : Array.Empty<string>();
                var args = ps.Select((p, i) => i < given.Length
                    ? p.ParameterType == typeof(string) ? given[i]
                      : p.ParameterType == typeof(int) ? int.Parse(given[i])
                      : (object)given[i].Split('|')
                    : p.HasDefaultValue ? p.DefaultValue : null).ToArray();
                Dispatcher.UIThread.Post(() =>
                {
                    try { m.Invoke(main, args); }
                    catch (Exception ex) { File.AppendAllText(Path.Combine(_dir, "done.txt"), $"invoke {m.Name} -> ERROR {ex.InnerException?.Message ?? ex.Message}\n"); }
                });
                return "invoked " + m.Name;
            }
            case "text":
            {
                if (Find(Arg(1)) is TextBox box) { box.Text = Arg(2); return "typed"; }
                return "not a text box";
            }
            case "tree":
            {
                var c = Find(Arg(1));
                var sb = new StringBuilder();
                Dump(c, 0, sb);
                File.WriteAllText(Path.Combine(_dir, Arg(2).Length > 0 ? Arg(2) : "tree.txt"), sb.ToString());
                return "written";
            }
            case "info":
            {
                // clicks the ⓘ whose words hold the text given, and says what its popup shows
                var all = Windows.SelectMany(w => w.GetVisualDescendants()).OfType<Controls.Info>().Where(i => i.IsEffectivelyVisible).ToList();
                string find = string.Join(' ', line.Split(' ').Skip(1));
                if (find.Length == 0) return $"{all.Count} icons: " + string.Join(" | ", all.Select(i => i.Text.Length > 24 ? i.Text[..24] : i.Text));
                var hit = all.FirstOrDefault(i => i.Text.Contains(find, StringComparison.OrdinalIgnoreCase));
                if (hit == null) return "no control: ⓘ with " + find;
                hit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var pop = (Popup?)typeof(Controls.Info).GetField("_popup", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(hit);
                var words = ((pop?.Child as Border)?.Child as TextBlock)?.Text;
                bool open = pop?.IsOpen == true;
                hit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return $"popup open {open}, closed again {pop?.IsOpen == false}: {words}";
            }
            case "size":
            {
                var w = Windows.Last();
                w.Width = int.Parse(Arg(1));
                w.Height = int.Parse(Arg(2));
                return $"{w.Title}: {w.Width}x{w.Height}";
            }
            case "close":
            {
                var w = Windows.LastOrDefault(x => x != Ui.MainWindow);
                if (w == null) return "no other window";
                w.Close();
                return "closed " + w.Title;
            }
            default: return "unknown command";
        }
    }

    private static Control Find(string name)
    {
        foreach (var w in Windows.Reverse())
        {
            if (w.Name == name) return w;
            var c = w.GetLogicalDescendants().OfType<Control>().FirstOrDefault(x => x.Name == name);
            if (c != null) return c;
        }
        throw new InvalidOperationException("no control named " + name);
    }

    private static void Dump(ILogical node, int depth, StringBuilder sb)
    {
        if (node is Control c)
        {
            string text = c switch
            {
                TextBlock t => " \"" + t.Text + "\"",
                ContentControl { Content: string s } => " \"" + s + "\"",
                TextBox tb => " [" + tb.Text + "]",
                _ => ""
            };
            sb.Append(' ', depth * 2).Append(c.GetType().Name)
              .Append(string.IsNullOrEmpty(c.Name) ? "" : " #" + c.Name)
              .Append(text).Append(c.IsVisible ? "" : " (hidden)")
              .Append($" {c.Bounds.Width:0}x{c.Bounds.Height:0}").AppendLine();
        }
        if (depth > 40) return;
        foreach (var child in node.LogicalChildren) Dump(child, depth + 1, sb);
    }
}
#endif
