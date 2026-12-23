using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using RadioPlayer.Core.Models;

namespace RadioPlayer;

/// <summary>Small helpers for building dialogs in code with the app's look.</summary>
public static class Ui
{
    // ===================================================================== resources

    /// <summary>
    /// A control theme or brush by its key: the app's own (App.axaml), else the main window's.
    /// Never throws: a key that is nowhere gives the plain look (null theme) or a grey brush, instead of ending the program
    /// (opening the Recorder used to crash on "SmallButton").
    /// </summary>
    public static object? Find(string key)
    {
        var app = Application.Current;
        if (app == null) return null;
        if (app.TryGetResource(key, app.ActualThemeVariant, out var value)) return value;
        if (MainWindow is { } main && main.TryFindResource(key, main.ActualThemeVariant, out var local)) return local;
        return null;
    }

    /// <summary>The <see cref="ControlTheme"/> with that key (the WPF keyed styles became control themes with the same keys): <c>x.Theme = Ui.Theme("SmallButton")</c>.</summary>
    public static ControlTheme? Theme(string key) => Find(key) as ControlTheme;

    /// <summary>The theme's brush right now (a one-off value; <c>el.SetResourceReference(prop, key)</c> follows later theme changes).</summary>
    public static IBrush Brush(string key) => Find(key) as IBrush ?? Brushes.Gray;

    // ===================================================================== windows

    private static readonly ConditionalWeakTable<Window, Window> Owners = new();
    private static WindowIcon? _icon;
    private static bool _iconTried;

    /// <summary>The app's logo as a window icon (Assets/logo-256.png), or null when it cannot be read.</summary>
    public static WindowIcon? AppIcon
    {
        get
        {
            if (_iconTried) return _icon;
            _iconTried = true;
            try
            {
                using var s = AssetLoader.Open(new Uri("avares://RadioStationConsole/Assets/logo-256.png"));
                _icon = new WindowIcon(s);
            }
            catch { /* no icon: the platform's default */ }
            return _icon;
        }
    }

    /// <summary>The app's window look for a window made in code (WPF's AppWindow style): theme background and text colours, and the logo.</summary>
    public static void WindowLook(Window w)
    {
        // the app's window theme when App.axaml has one built on the normal window look (a theme without it would leave the window empty)
        if (Theme("AppWindow") is { TargetType: { } type, BasedOn: not null } theme && type.IsAssignableFrom(typeof(Window))) w.Theme = theme;
        w.SetResourceReference(TemplatedControl.BackgroundProperty, "BgBrush");
        w.SetResourceReference(TemplatedControl.ForegroundProperty, "TextBrush");
        if (AppIcon is { } icon) w.Icon = icon;
    }

    /// <summary>
    /// A themed window, centred on its owner. Avalonia gives a window its owner when it is shown: <see cref="ShowDialog"/> and
    /// <see cref="Show"/> use the <paramref name="owner"/> given here when they are not given one.
    /// Setting <c>SizeToContent</c> afterwards works as in WPF (the given height or width then no longer counts).
    /// </summary>
    public static Window Dialog(Window? owner, string title, double width, double height, Control content, bool resizable = true)
    {
        var w = new Window
        {
            Title = title,
            Content = content,
            Width = width,
            Height = height,
            MinWidth = Math.Min(width, 360),
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
            CanResize = resizable,
        };
        WindowLook(w);
        // WPF: SizeToContent wins over a set Width / Height; Avalonia keeps a set size, so it is let go here
        w.PropertyChanged += (_, e) =>
        {
            if (e.Property != Window.SizeToContentProperty) return;
            if (w.SizeToContent.HasFlag(SizeToContent.Height)) w.Height = double.NaN;
            if (w.SizeToContent.HasFlag(SizeToContent.Width)) w.Width = double.NaN;
        };
        if (owner != null) Owners.AddOrUpdate(w, owner);
        DarkTitleBar.Apply(w);
        return w;
    }

    /// <summary>The app's main window (null before it is made).</summary>
    public static Window? MainWindow
        => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    /// <summary>The window the user is working in: the active one, else the main window.</summary>
    public static Window? ActiveWindow
        => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault(x => x.IsActive)
           ?? MainWindow;

    private static Window? OwnerFor(Window w)
    {
        if (Owners.TryGetValue(w, out var o) && o.IsVisible) return o;
        var active = ActiveWindow;
        return active != null && !ReferenceEquals(active, w) && active.IsVisible ? active : null;
    }

    /// <summary>
    /// Shows <paramref name="w"/> as a dialog and waits (the rest of the app keeps running) until it closes. The result is what
    /// the window passed to <c>Close(true / false)</c> (WPF's DialogResult): <c>if (Ui.ShowDialog(win, owner) == true)</c>.
    /// With no owner it is owned by the window the user works in. With no window on screen at all it is shown on its own
    /// and the result is null.
    /// </summary>
    public static bool? ShowDialog(Window w, Window? owner = null)
    {
        if (owner == null || !owner.IsVisible || ReferenceEquals(owner, w)) owner = OwnerFor(w);
        Task<object?> shown;
        if (owner != null)
            shown = w.ShowDialog<object?>(owner);
        else
        {
            if (w.WindowStartupLocation == WindowStartupLocation.CenterOwner) w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var done = new TaskCompletionSource<object?>();
            w.Closed += (_, _) => done.TrySetResult(null);
            w.Show();
            shown = done.Task;
        }
        return Wait(shown) as bool?;
    }

    /// <summary>Shows a window that is not a dialog, above its owner (the one given to <see cref="Dialog"/> when none is given here).</summary>
    public static void Show(Window w, Window? owner = null)
    {
        if (owner == null || !owner.IsVisible || ReferenceEquals(owner, w)) owner = Owners.TryGetValue(w, out var o) && o.IsVisible ? o : null;
        if (owner != null) w.Show(owner);
        else w.Show();
    }

    /// <summary>
    /// Runs <paramref name="task"/> to its end without freezing the window (a nested dispatcher frame), for Avalonia's
    /// asynchronous APIs where the WPF code was synchronous. Errors of the task are thrown here.
    /// </summary>
    public static void Wait(Task task)
    {
        if (!task.IsCompleted && Dispatcher.UIThread.CheckAccess())
        {
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false, DispatcherPriority.Send), TaskScheduler.Default);
            Dispatcher.UIThread.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }

    /// <inheritdoc cref="Wait(Task)"/>
    public static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.GetAwaiter().GetResult();
    }

    // ===================================================================== building blocks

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

    /// <summary>Small bold caption above a group of fields.</summary>
    public static TextBlock Caption(string text, double topMargin = 14)
    {
        var t = new TextBlock
        {
            Text = text.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(0, topMargin, 0, 6)
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        return t;
    }

    public static Button Button(string text, EventHandler<RoutedEventArgs>? click = null, bool primary = false, double minWidth = 0)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0), MinWidth = minWidth };
        if (primary)
        {
            if (Theme("PrimaryButton") is { } theme) b.Theme = theme;
            else b.Classes.Add("accent");          // (Fluent's accent button while the app's own look is missing)
        }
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
    public static Grid Row(string label, Control field, double labelWidth = 150, double bottom = 8)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, bottom) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var t = Text(label, muted: true);
        t.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(t);
        Grid.SetColumn(field, 1);
        g.Children.Add(field);
        return g;
    }

    public static ComboBox Combo<T>(IEnumerable<T> items, T? selected = default, Func<T, string>? display = null) where T : notnull
    {
        var c = new ComboBox { DisplayMemberBinding = new Binding(nameof(ComboItem<T>.Text)) };
        foreach (var i in items) c.Items.Add(new ComboItem<T>(i, display?.Invoke(i) ?? i.ToString() ?? ""));
        if (selected != null)
            foreach (var o in c.Items)
                if (o is ComboItem<T> ci && EqualityComparer<T>.Default.Equals(ci.Value, selected)) { c.SelectedItem = ci; break; }
        if (c.SelectedItem == null && c.Items.Count > 0) c.SelectedIndex = 0;
        return c;
    }

    public static T? Picked<T>(ComboBox c) => c.SelectedItem is ComboItem<T> ci ? ci.Value : default;

    // ===================================================================== message boxes (synchronous)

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
        int enter = defaultIndex >= 0 ? defaultIndex : primary;
        if (enter >= 0 && enter < bar.Length) bar[enter].IsDefault = true;

        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(Text(message));
        root.Children.Add(ButtonBar(bar));
        win = Dialog(owner, title, 480, 200, root, resizable: false);
        win.SizeToContent = SizeToContent.Height;
        win.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            win.Close();
        }, RoutingStrategies.Tunnel);
        win.Opened += (_, _) => Dispatcher.UIThread.Post(() => (enter >= 0 && enter < bar.Length ? bar[enter] : null)?.Focus());
        ShowDialog(win, owner);
        return result;
    }

    /// <summary>Yes/No question. "No" is the default answer (Enter), so a stray key press never confirms.</summary>
    public static bool Confirm(Window? owner, string message, string title = AppSettings.AppName)
        => Choose(owner, message, new[] { "Yes", "No" }, 0, title, defaultIndex: 1) == 0;

    // ===================================================================== files and folders (synchronous pickers)

    /// <summary>One file to open, or null. Filters: <c>("Audio files", new[] { "mp3", "wav" })</c> ("*" or "*.*" = all files).</summary>
    public static string? OpenFile(Window? owner, string? title, params (string Name, string[] Extensions)[] filters)
        => Open(owner, title, false, filters)?.FirstOrDefault();

    /// <summary>Several files to open, or null when cancelled.</summary>
    public static string[]? OpenFiles(Window? owner, string? title, params (string Name, string[] Extensions)[] filters)
        => Open(owner, title, true, filters);

    private static string[]? Open(Window? owner, string? title, bool many, (string Name, string[] Extensions)[]? filters)
    {
        if (StorageOf(owner) is not { CanOpen: true } sp) return null;
        var files = Wait(sp.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = many, FileTypeFilter = Types(filters) }));
        var paths = Paths(files);
        return paths.Length > 0 ? paths : null;
    }

    /// <summary>Where to save a file, or null. The first filter's first extension is added when the name has none.</summary>
    public static string? SaveFile(Window? owner, string? title, string? suggestedName, params (string Name, string[] Extensions)[] filters)
    {
        if (StorageOf(owner) is not { CanSave: true } sp) return null;
        string? ext = filters is { Length: > 0 } && filters[0].Extensions is { Length: > 0 } e0 && Pattern(e0[0]) != "*"
            ? Pattern(e0[0])[2..] : null;
        using var file = Wait(sp.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            FileTypeChoices = Types(filters),
            DefaultExtension = ext,
            ShowOverwritePrompt = true,
        }));
        return file?.TryGetLocalPath();
    }

    /// <summary>One folder, or null.</summary>
    public static string? PickFolder(Window? owner, string? title, string? startFolder = null)
        => PickFolders(owner, title, startFolder, many: false)?.FirstOrDefault();

    /// <summary>Several folders, or null when cancelled.</summary>
    public static string[]? PickFolders(Window? owner, string? title, string? startFolder = null)
        => PickFolders(owner, title, startFolder, many: true);

    private static string[]? PickFolders(Window? owner, string? title, string? startFolder, bool many)
    {
        if (StorageOf(owner) is not { CanPickFolder: true } sp) return null;
        IStorageFolder? start = null;
        try
        {
            if (!string.IsNullOrEmpty(startFolder) && Directory.Exists(startFolder)) start = Wait(sp.TryGetFolderFromPathAsync(startFolder));
        }
        catch { /* (opens wherever the system likes) */ }
        var folders = Wait(sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = many, SuggestedStartLocation = start }));
        var paths = Paths(folders);
        return paths.Length > 0 ? paths : null;
    }

    private static IStorageProvider? StorageOf(Window? owner) => TopLevel.GetTopLevel(owner ?? ActiveWindow)?.StorageProvider;

    private static string[] Paths(IEnumerable<IStorageItem> items)
    {
        var list = new List<string>();
        foreach (var item in items)
        {
            if (item.TryGetLocalPath() is { Length: > 0 } p) list.Add(Path.TrimEndingDirectorySeparator(p));      // (a Mac gives folders as "/Music/")
            item.Dispose();
        }
        return list.ToArray();
    }

    private static List<FilePickerFileType>? Types((string Name, string[] Extensions)[]? filters)
    {
        if (filters is not { Length: > 0 }) return null;
        return filters.Select(f => new FilePickerFileType(f.Name) { Patterns = (f.Extensions ?? Array.Empty<string>()).Select(Pattern).Distinct().ToList() }).ToList();
    }

    /// <summary>"mp3", ".mp3", "*.mp3" -> "*.mp3"; "*", "*.*" -> "*".</summary>
    private static string Pattern(string ext)
    {
        ext = ext.Trim();
        if (ext is "" or "*" or "*.*" or ".*") return "*";
        return ext.StartsWith("*.", StringComparison.Ordinal) ? ext : "*." + ext.TrimStart('*', '.');
    }

    /// <summary>Shows the file (or folder) selected in Finder / Explorer. Throws when the file manager cannot be started.</summary>
    public static void RevealInFinder(string path)
    {
        if (IsMac) Run("open", "-R", path);
        else if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else Run("xdg-open", Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path);
    }

    /// <summary>Opens a file, a folder or a web link with the program the system uses for it. Throws when that fails.</summary>
    public static void OpenPath(string pathOrUrl)
    {
        if (IsMac) Run("open", pathOrUrl);
        else if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(pathOrUrl) { UseShellExecute = true });
        else Run("xdg-open", pathOrUrl);
    }

    private static void Run(string program, params string[] args)
    {
        var psi = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var _ = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {program}.");
    }

    // ===================================================================== clipboard

    private static IClipboard? Clipboard => TopLevel.GetTopLevel(ActiveWindow)?.Clipboard;

    /// <summary>Puts text on the clipboard. Throws when there is no clipboard.</summary>
    public static void CopyText(string text)
    {
        var cb = Clipboard ?? throw new InvalidOperationException("The clipboard is not available.");
        Wait(ClipboardExtensions.SetTextAsync(cb, text));
    }

    /// <summary>The text on the clipboard, or null when it holds none.</summary>
    public static string? GetClipboardText()
    {
        var cb = Clipboard;
        return cb == null ? null : Wait(ClipboardExtensions.TryGetTextAsync(cb));
    }

    // ===================================================================== keys

    public static bool IsMac => OperatingSystem.IsMacOS();

    /// <summary>The key for shortcuts written "Ctrl+…" in WPF: Cmd on a Mac, Ctrl elsewhere.</summary>
    public static KeyModifiers CmdKey => IsMac ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>True when Cmd (on a Mac) / Ctrl (elsewhere) is among the held keys.</summary>
    public static bool IsCmd(KeyModifiers modifiers) => (modifiers & CmdKey) != 0;

    private static readonly Regex Shortcut = new(@"\b((?:Ctrl|Alt|Shift)\+)+([A-Za-z][A-Za-z0-9]*|[^\sA-Za-z0-9])", RegexOptions.Compiled);

    /// <summary>
    /// A shortcut as written in WPF ("Ctrl+Shift+H", also inside a sentence such as "Settings (Ctrl+,)") as a Mac shows it
    /// ("⇧⌘H": Ctrl becomes Cmd, Alt Option). Unchanged on Windows.
    /// </summary>
    public static string KeyText(string wpfShortcutText)
    {
        if (!IsMac || string.IsNullOrEmpty(wpfShortcutText)) return wpfShortcutText;
        return Shortcut.Replace(wpfShortcutText, m =>
        {
            var mods = m.Groups[1].Captures.Select(c => c.Value.TrimEnd('+')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder();
            if (mods.Contains("Alt")) sb.Append('⌥');
            if (mods.Contains("Shift")) sb.Append('⇧');
            if (mods.Contains("Ctrl")) sb.Append('⌘');
            sb.Append(MacKey(m.Groups[2].Value));
            return sb.ToString();
        });
    }

    private static string MacKey(string key) => key.ToLowerInvariant() switch
    {
        "enter" or "return" => "↩",
        "esc" or "escape" => "⎋",
        "tab" => "⇥",
        "back" or "backspace" => "⌫",
        "del" or "delete" => "⌦",
        "up" => "↑",
        "down" => "↓",
        "left" => "←",
        "right" => "→",
        "pageup" or "pgup" => "⇞",
        "pagedown" or "pgdn" => "⇟",
        "home" => "↖",
        "end" => "↘",
        _ => key.Length == 1 ? key.ToUpperInvariant() : key,
    };
}

public sealed record ComboItem<T>(T Value, string Text)
{
    public override string ToString() => Text;
}
