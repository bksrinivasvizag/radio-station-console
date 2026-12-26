#if RSC_TESTHOOK
// Test builds only (dotnet build/publish -p:RscTestHook=true); the released app does not contain this code.
// Lets a test session on another computer look at the app's windows and press its buttons without the Mac's
// screen-recording or accessibility permissions: put commands, one per line, in <RSC_TESTHOOK_DIR>/cmd.txt; the app reads
// the file ten times a second, deletes it, runs the commands and writes what happened to <dir>/done.txt.
//   snap <name>            pictures of every open window: <name>-0.png, <name>-1.png… (list in <name>.txt)
//   click <x:Name>         presses a button (toggles a toggle button / check box)
//   select <x:Name> <n>    selects item n of a list, tab control or combo box
//   text <x:Name> <text>   types text into a text box
//   tree <x:Name> <file>   writes the control tree under a named control (types, names, texts, visible) to <dir>/<file>
//   info [words]           lists the ⓘ icons on screen, or clicks the one with these words
//   help <name>            opens the ⓘ in the corner of the newest window: a picture of its words (<name>.png), then closes it with a click
//   open <window>          opens a window that no method of the main window opens by itself (showhide, prompt, code, …)
//   size <w> <h>           sets the size of the newest window
//   close                  closes the newest window that is not the main window
//   press <words>          presses the button with these words in the newest window (or the first that starts with them)
//   rows | row <name> | arrow <name> | tick <name>   the tree of the newest window: its rows; chooses one; presses its arrow; ticks it
//   sel 0,1,2              selects rows of the first grid of the newest window
//   ask <text>             types into the newest window's text box and presses OK
//   combo <k> <n>          selects item n of the k-th drop-down of the newest window
//   item <words>|<words>   presses an item of the menu opened last (and of its submenu)
//   playlist               the rows of the playlist
//   queue                  the playlist as it is on the screen, its start times, and whether that is the player's own order
//   dragsong 7,5 <n> [end] drags these rows of the playlist onto row n (its lower half, or below the last row)
//   box2 <percent>         the width of box 2
//   boxmenu <box>          opens the ⋯ menu of a box, says what is in it and makes a picture of it (menu.png)
//   boxitem <words>        presses an item of it
//   field <n> <text>       goes into the n-th text box of the Auto program on screen and types, without leaving it
//   key <K>                presses a key in the first list on screen of the newest window's Auto program (or of the window)
//   pin <digits>           sets the operator lock's PIN and locks
//   scroll <y>             scrolls the first page that can scroll in the newest window
//   drag <day> <hour> <day> <hour>   the pointer goes down in the week grid there (hours may be 8.25), moves and is let go
//   program <n>            a press on the n-th program block of the week
//   programs               the programs and dates of the week as they are saved
// With RSC_TESTHOOK_PLACE=x,y the player's window opens there (a test beside someone's work: off the screen).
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
        if (Environment.GetEnvironmentVariable("RSC_TESTHOOK_PLACE")?.Split(',') is { Length: 2 } place)
            Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => { if (w.Owner == null) { w.WindowState = WindowState.Normal; w.Position = new PixelPoint(int.Parse(place[0]), int.Parse(place[1])); } });
        MenuBase.OpenedEvent.AddClassHandler<ContextMenu>((m, _) => _menu = m);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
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

    private static AutoProgramView Week() => Windows.Last().GetVisualDescendants().OfType<AutoProgramView>().First(x => x.IsEffectivelyVisible);

    /// <summary>One pointer event, as the system gives it: to the element that holds the pointer, or to the one under it.</summary>
    private static void Point(Interactive? on, RoutedEvent kind, Point at, Avalonia.Input.Pointer pointer)
    {
        var w = Windows.Last();
        var target = pointer.Captured as Interactive ?? on ?? Avalonia.Input.InputExtensions.InputHitTest(w, at) as Interactive ?? w;
        bool down = kind == Avalonia.Input.InputElement.PointerPressedEvent, up = kind == Avalonia.Input.InputElement.PointerReleasedEvent;
        var props = new Avalonia.Input.PointerPointProperties(up ? Avalonia.Input.RawInputModifiers.None : Avalonia.Input.RawInputModifiers.LeftMouseButton,
            down ? Avalonia.Input.PointerUpdateKind.LeftButtonPressed : up ? Avalonia.Input.PointerUpdateKind.LeftButtonReleased : Avalonia.Input.PointerUpdateKind.Other);
#pragma warning disable CS0618
        target.RaiseEvent(down ? new Avalonia.Input.PointerPressedEventArgs(target, pointer, w, at, 0, props, Avalonia.Input.KeyModifiers.None)
            : up ? new Avalonia.Input.PointerReleasedEventArgs(target, pointer, w, at, 0, props, Avalonia.Input.KeyModifiers.None, Avalonia.Input.MouseButton.Left)
            : new Avalonia.Input.PointerEventArgs(kind, target, pointer, w, at, 0, props, Avalonia.Input.KeyModifiers.None));
#pragma warning restore CS0618
    }

    // ---------------------------------------------------------------- the schedule calendar

    private static ContextMenu? _lastMenu;

    /// <summary>cal seed | heads | at day hour clicks (0: only moved there, r: right button) | on words|clicks | menu [item] | new day hour | scroll hour</summary>
    private static string Cal(string what)
    {
        var main = Ui.MainWindow ?? throw new InvalidOperationException("no main window");
        var sched = Of<Core.Services.SchedulerService>(main, "_scheduler");
        var a = what.Split(' ');
        if (a[0] == "seed") return CalSeed(sched);
        var w = Windows.OfType<ScheduleCalendarWindow>().Last();
        _lastMenu = _lastMenu is { IsOpen: true } ? _lastMenu : null;
        MenuBase.OpenedEvent.AddClassHandler<ContextMenu>((m, _) => _lastMenu = m);
        switch (a[0])
        {
            case "heads": return $"{Of<TextBlock>(w, "_title").Text} | {Of<TextBlock>(w, "_count").Text} | {Of<TextBlock>(w, "_note").Text} | scrolled to {Of<ScrollViewer>(w, "_weekScroll").Offset.Y / 48:0.0} h";
            case "scroll": Of<ScrollViewer>(w, "_weekScroll").Offset = new Vector(0, 48 * double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture)); return "scrolled";
            case "menu":
                if (_lastMenu == null) return "ERROR no menu";
                if (a.Length == 1) return string.Join(" | ", _lastMenu.Items.Select(i => i is MenuItem m ? m.Header + (m.IsEnabled ? "" : " (title)") : "—"));
                _lastMenu.Items.OfType<MenuItem>().First(i => ((string)i.Header!).StartsWith(what[5..])).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                _lastMenu.Close();
                return "chosen";
        }
        Control target;
        Point at;
        string clicks;
        if (a[0] == "on")
        {
            var p = what[3..].Split('|');
            clicks = p[1];
            target = w.GetVisualDescendants().OfType<Control>().First(c => c.IsEffectivelyVisible && ToolTip.GetTip(c) is TextBlock t && t.Text!.Contains(p[0]));
            at = target.TranslatePoint(new Point(3, 5), w)!.Value;
        }
        else
        {
            target = Of<Canvas>(w, "_week");
            clicks = a[3];
            at = target.TranslatePoint(new Point(50 + (target.Bounds.Width - 50) / 7 * (int.Parse(a[1]) + 0.5), 48 * double.Parse(a[2], System.Globalization.CultureInfo.InvariantCulture) + 5), w)!.Value;
        }
        var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), Avalonia.Input.PointerType.Mouse, true);
        if (clicks == "r") target.RaiseEvent(new ContextRequestedEventArgs(new Avalonia.Input.PointerEventArgs(Avalonia.Input.InputElement.PointerMovedEvent, target, pointer, w, at, 0, new Avalonia.Input.PointerPointProperties(), Avalonia.Input.KeyModifiers.None)));
#pragma warning disable CS0618
        else if (clicks == "0") Point(target, Avalonia.Input.InputElement.PointerMovedEvent, at, pointer);
        else for (int n = 1; n <= int.Parse(clicks); n++)
            target.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(target, pointer, w, at, 0, new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.LeftMouseButton, Avalonia.Input.PointerUpdateKind.LeftButtonPressed), Avalonia.Input.KeyModifiers.None, n));
#pragma warning restore CS0618
        return $"done on {target.GetType().Name}; ghost {(Of<Border>(w, "_ghost").IsVisible ? Of<TextBlock>(w, "_ghostText").Text : "hidden")}";
    }

    private static string CalSeed(Core.Services.SchedulerService s)
    {
        var data = Environment.GetEnvironmentVariable("RADIOPLAYER_DATA") ?? throw new InvalidOperationException("only with test data");
        Core.Models.ScheduledEvent Ev(string name, string folder, int songs, string times, Core.Models.ScheduleRepeat rep, Core.Models.DayFlags days = Core.Models.DayFlags.All, DateTime? date = null, Core.Models.FolderTurn? turn = null)
        {
            var dir = Path.Combine(data, "prog", folder);
            Directory.CreateDirectory(dir);
            for (int i = 1; i <= songs; i++) File.WriteAllBytes(Path.Combine(dir, $"{folder} {i}.mp3"), new byte[16]);
            return new Core.Models.ScheduledEvent
            {
                Enabled = true, Name = name, Repeat = rep, Days = days, Date = date, Songs = { new Core.Models.ScheduleSong { Path = dir, Turn = turn } },
                Times = times.Split(',').Select(x => x.Split('-')).Select(x => new Core.Models.ScheduleTime { At = TimeSpan.Parse(x[0]), Until = x.Length > 1 ? TimeSpan.Parse(x[1]) : null }).ToList()
            };
        }
        s.Measure = p => p.Contains("Closing") ? 40 : p.Contains("News") ? 95.5 : p.Contains("Time ") ? 12 : 372;
        s.Events.Clear();
        const Core.Models.ScheduleRepeat Date = Core.Models.ScheduleRepeat.Date, Days = Core.Models.ScheduleRepeat.Days, Daily = Core.Models.ScheduleRepeat.Daily;
        for (int d = 0; d < 28; d++)
        {
            var day = Core.Services.ScheduleCalendar.MondayOf(DateTime.Today).AddDays(d - 21);
            s.Events.Add(Ev($"Shubha Sankalpam {day:ddd} {d + 1:000}", "Sankalpam", 10, "07:00", Date, date: day));
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                s.Events.Add(Ev($"IH {day:dd-MM-yyyy}", "IH", 15, "09:00", Date, date: day));
                s.Events.Add(Ev($"GKGM {day:dd-MM-yyyy}", "GKGM", 9, "10:30", Date, date: day));
                continue;
            }
            s.Events.Add(Ev($"Vijjakka Muchhatlu {d + 70:000}", "Muchhatlu", 3, "09:00", Date, date: day));
            s.Events.Add(Ev($"NCERT {day:dd-MM-yyyy}", "NCERT", 4, "09:30", Date, date: day));
            s.Events.Add(Ev($"Chinky Pinky Chatar Patar {d + 80:000}", "Chinky", 9, "10:00", Date, date: day));
        }
        s.Events.Add(Ev("Closing Working days", "Closing", 1, "11:00", Days, Core.Models.DayFlags.Weekdays));
        s.Events.Add(Ev("Closing Weekends", "Closing", 1, "13:00", Days, Core.Models.DayFlags.Saturday | Core.Models.DayFlags.Sunday));
        s.Events.Add(Ev("News", "News", 1, "06:55,13:05,19:05", Daily));
        s.Events.Add(Ev("Telugu hour", "Telugu", 30, "20:00", Days, Core.Models.DayFlags.Friday | Core.Models.DayFlags.Saturday, turn: new Core.Models.FolderTurn { Limit = "time", Minutes = 60 }));
        s.Events.Add(Ev("Night bhajans", "Bhajans", 30, "22:30-01:00", Daily));
        var off = Ev("Old programme", "Old", 2, "15:00", Daily);
        off.Enabled = false;
        s.Events.Add(off);
        s.Events.Add(new Core.Models.ScheduledEvent { Enabled = true, Name = "Stop at night", Source = Core.Models.ScheduleSource.Stop, Repeat = Daily, Times = { new Core.Models.ScheduleTime { At = new TimeSpan(1, 0, 0) } } });
        s.RefreshTexts(DateTime.Now);
        return $"{s.Events.Count} schedules";
    }

    private static string Drag(double[] a)
    {
        var grid = Of<Grid>(Week(), "_weekGrid");
        double hour = Of<double>(Week(), "_hourWidth"), left = grid.ColumnDefinitions[0].ActualWidth;
        Point At(double day, double h) => grid.TranslatePoint(new Point(left + h * hour + 1, 24 + day * 34 + 12), Windows.Last())!.Value;
        var pointer = new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), Avalonia.Input.PointerType.Mouse, true);
        Point(null, Avalonia.Input.InputElement.PointerPressedEvent, At(a[0], a[1]), pointer);
        string held = pointer.Captured?.GetType().Name ?? "nothing";
        for (int i = 1; i <= 10; i++) Point(null, Avalonia.Input.InputElement.PointerMovedEvent, At(a[0] + (a[2] - a[0]) * i / 10, a[1] + (a[3] - a[1]) * i / 10), pointer);
        string note = Of<TextBlock>(Week(), "_weekNote").Text ?? "";
        Point(null, Avalonia.Input.InputElement.PointerReleasedEvent, At(a[2], a[3]), pointer);
        return $"held by {held}, said \"{note}\", after it {pointer.Captured?.GetType().Name ?? "free"}";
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
                if (c is DataGrid g) { g.SelectedIndex = n; return $"selected row {g.SelectedIndex}"; }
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
                      : p.ParameterType == typeof(double) ? double.Parse(given[i], System.Globalization.CultureInfo.InvariantCulture)
                      : p.ParameterType.IsEnum ? Enum.Parse(p.ParameterType, given[i])
                      : p.ParameterType == typeof(Core.Models.PlaylistItem) ? Of<Core.Services.PlaylistController>(main, "_playlist").Items[int.Parse(given[i])]
                      : p.ParameterType == typeof(List<Core.Models.PlaylistItem>) ? new List<Core.Models.PlaylistItem> { Of<Core.Services.PlaylistController>(main, "_playlist").Items[int.Parse(given[i])] }
                      : p.ParameterType == typeof(Core.Models.ScheduledEvent) ? Of<Core.Services.SchedulerService>(main, "_scheduler").Events[int.Parse(given[i])]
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
            case "help":
            {
                var w = Windows.Last();
                var b = w.GetVisualDescendants().OfType<Button>().FirstOrDefault(x => Avalonia.Automation.AutomationProperties.GetName(x) == "Help for this window" && x.IsEffectivelyVisible);
                if (b == null) return $"no control: the corner ⓘ of “{w.Title}”";
                b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                string name = Arg(1).Length > 0 ? Arg(1) : "help";
                Dispatcher.UIThread.Post(() =>
                {
                    if (Controls.CornerHelp.OpenPage(w) is { } page)
                    {
                        page.UpdateLayout();
                        var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(page.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(page.Bounds.Height)));
                        using var bmp = new RenderTargetBitmap(size, new Vector(96, 96));
                        bmp.Render(page);
                        bmp.Save(Path.Combine(_dir, name + ".png"));
                        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        File.AppendAllText(Path.Combine(_dir, "done.txt"), $"help “{w.Title}”: {size.Width}x{size.Height}, closed again {Controls.CornerHelp.OpenPage(w) == null}, icon at {b.TranslatePoint(new Point(0, 0), w)}\n");
                    }
                    else File.AppendAllText(Path.Combine(_dir, "done.txt"), $"help “{w.Title}” -> ERROR it did not open\n");
                }, DispatcherPriority.Background);
                return "opened";
            }
            case "box2":
            {
                var main = Ui.MainWindow!;
                Of<Core.Models.AppSettings>(main, "_settings").Box2Width = double.Parse(Arg(1));
                main.GetType().GetMethod("ApplyLayout", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, null);
                return "box 2: " + main.GetVisualDescendants().OfType<Border>().First(b => b.Name == "Box2").Bounds.Width;
            }
            case "quiet":                                // quiet <folder>: plays its songs one after the other, near their ends, and writes where each began and ended
            {
                var main = Ui.MainWindow!;
                var list = Of<Core.Services.PlaylistController>(main, "_playlist");
                var engine = Of<Core.Audio.PlayerEngine>(main, "_engine");
                engine.CrossfadeSeconds = 0;
                string log = Path.Combine(Environment.GetEnvironmentVariable("RSC_TESTHOOK_DIR")!, "quiet.txt");
                void Say(string t) => File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.ff} {t}\n");
                engine.TrackStarted += v => { Say($"start {Path.GetFileName(v.Path)} at {v.Position.TotalSeconds:0.00}, plays to {v.PlayLength.TotalSeconds:0.00}"); };
                list.SongFinished += (i, at) => Say($"end   {i.Title} at {at.TotalSeconds:0.00}");
                list.NowPlayingChanged += async i =>
                {
                    await Task.Delay(1500);
                    if (engine.Current is not { } v || v.Tag != i) return;
                    Say($"      {i.Title} at {v.Position.TotalSeconds:0.00} of {v.PlayLength.TotalSeconds:0.00}");
                    if (v.Length > TimeSpan.Zero) engine.Seek(v.PlayLength - TimeSpan.FromSeconds(3));
                };
                list.Items.Clear();
                list.AddTracks(Directory.GetFiles(line[6..]).OrderBy(x => x).Select(Core.Models.TrackInfo.Read));
                list.Play();
                return $"{list.Items.Count} songs";
            }
            case "ad":                                   // ad list | open <n> | menu <n> | log | set <Option> <value>
            {
                var main = Ui.MainWindow!;
                var grid = main.FindControl<DataGrid>("AdsGrid")!;
                var ads = Of<Core.Services.AdService>(main, "_ads");
                if (Arg(1) == "log") return string.Join(" / ", ads.Log.All.TakeLast(6).Select(e => $"{e.Title} {e.Planned:HH:mm} {e.Result} {e.Started:HH:mm:ss} heard {e.Heard:0.0} of {e.Length:0.0} {e.Why}"));
                if (Arg(1) == "ways") return string.Join(" / ", ads.Ads.Select(x => x.Name + ": " + string.Join(", ", x.Files.Select(f => f.Path))));
                if (Arg(1) == "list")
                    return string.Join(" / ", grid.ItemsSource!.Cast<object>().Select(r => string.Join(" · ", new[] { "Title", "Under", "Today", "All", "Words" }.Select(p => r.GetType().GetProperty(p)!.GetValue(r)))))
                        + $" || {main.FindControl<TextBlock>("AdsNextText")!.Text} || {main.FindControl<TextBlock>("AdsWarnText")!.Text} || {main.FindControl<TextBlock>("NextEventText")!.Text} || columns {string.Join(" ", grid.Columns.Select(c => $"{c.ActualWidth:0}"))} of {grid.Bounds.Width:0}";
                grid.SelectedIndex = int.Parse(Arg(2));
                if (Arg(1) == "open")
                {
                    var ad = main.GetType().GetProperty("ChosenAd", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main);
                    main.GetType().GetMethod("EditAd", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, new[] { ad });
                    return "opened";
                }
                grid.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent, Source = grid });
                return string.Join(" / ", grid.ContextMenu!.Items.OfType<MenuItem>().Select(x => HeaderWords(x) + (x.IsEnabled ? "" : " (off)")));
            }
            case "boxmenu":
            {
                var main = Ui.MainWindow!;
                var b = main.GetVisualDescendants().OfType<Button>().First(x => x.Tag as string == Arg(1) && x.IsEffectivelyVisible && x.ContextMenu == null);
                main.GetType().GetMethod("BoxMenu_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, new object?[] { b, new RoutedEventArgs() });
                if (_menu is not { IsOpen: true } menu) return "ERROR it did not open";
                Dispatcher.UIThread.Post(() =>
                {
                    var root = (Visual)menu.GetVisualRoot()!;
                    using var bmp = new RenderTargetBitmap(new PixelSize(Math.Max(1, (int)root.Bounds.Width), Math.Max(1, (int)root.Bounds.Height)), new Vector(96, 96));
                    bmp.Render(root);
                    bmp.Save(Path.Combine(_dir, "menu.png"));
                }, DispatcherPriority.Background);
                return string.Join(" / ", menu.Items.OfType<MenuItem>().Select(x => (x.IsChecked ? "[x] " : "") + HeaderWords(x)));
            }
            case "boxitem":
            {
                if (_menu is not { IsOpen: true } menu) return "ERROR no menu is open";
                var item = menu.Items.OfType<MenuItem>().First(x => HeaderWords(x).StartsWith(line[8..]));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                return "pressed " + HeaderWords(item);
            }
            case "field":
            {
                var w = Windows.Last();
                var view = w.GetVisualDescendants().OfType<AutoProgramView>().First(x => x.IsEffectivelyVisible);
                var box = view.GetVisualDescendants().OfType<TextBox>().Where(x => x.IsEffectivelyVisible).ElementAt(int.Parse(Arg(1)));
                box.Focus();
                box.Text = Arg(2);
                return $"typed; in the box {box.IsFocused}, in the view {view.IsKeyboardFocusWithin}, the window's {ReferenceEquals(w.FocusManager?.GetFocusedElement(), box)}, active {w.IsActive}";
            }
            case "key":
            {
                var w = Windows.Last();
                var from = w.GetVisualDescendants().OfType<AutoProgramView>().FirstOrDefault(x => x.IsEffectivelyVisible) as Visual ?? w;
                var list = from.GetVisualDescendants().OfType<ListBox>().First(x => x.IsEffectivelyVisible);
                (list.ContainerFromIndex(0) as Avalonia.Input.InputElement ?? list).Focus();       // (a list itself cannot have the focus, its rows can)
                var at = w.FocusManager?.GetFocusedElement() as Interactive ?? list;
                at.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Enum.Parse<Avalonia.Input.Key>(Arg(1)), Source = at });
                return $"in {at.GetType().Name}, focus in the view {(from as Avalonia.Input.InputElement)?.IsKeyboardFocusWithin}, active {w.IsActive}; shuffle {Of<ToggleButton>(Ui.MainWindow!, "ShuffleToggle").IsChecked}";
            }
            case "pin":
            {
                var op = Of<Core.Services.OperatorLock>(Ui.MainWindow!, "_opLock");
                op.SetPin(Arg(1), DateTime.Now);
                op.LockNow();
                return "locked";
            }
            case "scroll":
            {
                var s = Windows.Last().GetVisualDescendants().OfType<ScrollViewer>().First(x => x.IsEffectivelyVisible && x.Content is StackPanel && x.Extent.Height > x.Viewport.Height + 60);
                s.Offset = new Vector(0, double.Parse(Arg(1)));
                return $"at {s.Offset.Y} of {s.Extent.Height}, wide {s.Extent.Width} in {s.Viewport.Width}";
            }
            case "drag": return Drag(line.Split(' ').Skip(1).Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray());
            case "program":
            {
                var layer = Of<Canvas>(Week(), "_programBlocks");
                var block = layer.Children.OfType<Border>().ElementAt(int.Parse(Arg(1)));
                Point(block, Avalonia.Input.InputElement.PointerPressedEvent, block.TranslatePoint(new Point(2, 10), Windows.Last())!.Value, new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), Avalonia.Input.PointerType.Mouse, true));
                return "pressed " + ToolTip.GetTip(block);
            }
            case "programs":
            {
                var s = Of<Core.Services.ProgramStore>(Week(), "_store").Data.Schedule;
                return string.Join(" | ", s.Programs.Select(p => $"{Core.Models.DayTime.Text(p.Days)} {p.Times} {(p.OnTime ? "T" : "-")}")) + " // " + string.Join(" | ", s.Overrides.Select(o => $"{o.Date:yyyy-MM-dd} {Core.Models.DayTime.Text(o.From)}-{Core.Models.DayTime.Text(o.To)}"));
            }
            case "open": return Open(Arg(1));
            case "menu": return Menu(Arg(1), Arg(2));
            case "list":
            {
                // list <k> <n>: selects item n of the k-th list box of the newest window
                var box = Windows.Last().GetVisualDescendants().OfType<ListBox>().Where(x => x.IsEffectivelyVisible).ElementAt(int.Parse(Arg(1)));
                box.SelectedIndex = int.Parse(Arg(2));
                return $"selected {box.SelectedIndex} of {box.ItemCount}: {box.SelectedItem}";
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
            case "press":
            {
                string words = line[6..];
                var all = Windows.Last().GetVisualDescendants().OfType<Button>().Where(x => x.IsEffectivelyVisible).ToList();
                var b = all.FirstOrDefault(x => x.Content as string == words) ?? all.FirstOrDefault(x => (x.Content as string)?.StartsWith(words) == true);
                if (b == null) return "ERROR no button " + words;
                if (!b.IsEffectivelyEnabled) return "ERROR the button is off";
                if (b is Avalonia.Controls.Primitives.ToggleButton toggle) toggle.IsChecked = toggle.IsChecked != true;
                Dispatcher.UIThread.Post(() => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                return "pressed";
            }
            case "tip":                                  // tip <n> <words>: presses the n-th button whose tip begins so
            {
                string words = line[(5 + Arg(1).Length)..];
                var b = Windows.Last().GetVisualDescendants().OfType<Button>().Where(x => x.IsEffectivelyVisible && (ToolTip.GetTip(x) as string)?.StartsWith(words) == true).ElementAtOrDefault(int.Parse(Arg(1)));
                if (b == null) return "ERROR no such button";
                Dispatcher.UIThread.Post(() => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                return "pressed";
            }
            case "type":                                 // type <n> <words>: into the n-th text box
            {
                Windows.Last().GetVisualDescendants().OfType<TextBox>().Where(x => x.IsEffectivelyVisible).ElementAt(int.Parse(Arg(1))).Text = line[(6 + Arg(1).Length)..];
                return "typed";
            }
            case "words": return Windows.Last().Title + ": " + string.Join(" | ", Windows.Last().GetVisualDescendants().OfType<TextBlock>().Where(x => x.IsEffectivelyVisible && x.Text?.Length > 0).Select(x => x.Text!.Replace('\n', ' ')));
            case "rows": return Windows.Last().Title + ": " + string.Join(" / ", Tree().Items.OfType<Control>().Select(x => x.Tag).OfType<Core.Services.TreeLine>().Select(l => $"{new string('.', l.Depth)}{l.Text} {l.Row.Count}{(l.Ticked ? "*" : "")}"));
            case "row": { var box = Tree(); box.SelectedItem = RowOf(box, line[4..]); return "chosen"; }
            case "arrow":
            case "tick":
            {
                var row = RowOf(Tree(), line[(parts[0].Length + 1)..]);
                if (parts[0] == "tick")
                {
                    var tick = row.GetVisualDescendants().OfType<CheckBox>().First();
                    tick.IsChecked = tick.IsChecked != true;
                    tick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return "ticked " + tick.IsChecked;
                }
                var arrow = row.GetVisualDescendants().OfType<Controls.Icon>().First(i => i.Kind.StartsWith("chevron")).Parent as Control;
                var props = new Avalonia.Input.PointerPointProperties(Avalonia.Input.RawInputModifiers.LeftMouseButton, Avalonia.Input.PointerUpdateKind.LeftButtonPressed);
                arrow!.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(arrow, new Avalonia.Input.Pointer(Avalonia.Input.Pointer.GetNextFreeId(), Avalonia.Input.PointerType.Mouse, true), Windows.Last(), default, 0, props, Avalonia.Input.KeyModifiers.None));
                return "pressed its arrow";
            }
            case "sel":
            {
                var g = Windows.Last().GetVisualDescendants().OfType<DataGrid>().First(x => x.IsEffectivelyVisible);
                var items = g.ItemsSource.Cast<object>().ToList();
                g.SelectedItems.Clear();
                foreach (var i in Arg(1).Split(',')) g.SelectedItems.Add(items[int.Parse(i)]);
                return $"{g.SelectedItems.Count} of {items.Count} selected";
            }
            case "ask":
            {
                var w = Windows.Last();
                w.GetVisualDescendants().OfType<TextBox>().First().Text = line[4..];
                Dispatcher.UIThread.Post(() => w.GetVisualDescendants().OfType<Button>().First(x => x.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                return w.Title + ": typed";
            }
            case "combo":
            {
                var c = Windows.Last().GetVisualDescendants().OfType<ComboBox>().Where(x => x.IsEffectivelyVisible).ElementAt(int.Parse(Arg(1)));
                c.SelectedIndex = int.Parse(Arg(2));
                return "chosen: " + string.Join(" | ", c.Items.Select((x, i) => (i == c.SelectedIndex ? ">" : "") + x?.GetType().GetProperty("Text")?.GetValue(x)));
            }
            case "item":
            {
                if (_menu is not { IsOpen: true } menu) return "ERROR no menu is open";
                string all = string.Join(" / ", menu.Items.OfType<MenuItem>().Select(x => x.Header));
                ItemsControl level = menu;
                foreach (var words in line[5..].Split('|')) level = level.Items.OfType<MenuItem>().First(x => (x.Header as string)?.StartsWith(words) == true);
                ((MenuItem)level).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                return "pressed " + ((MenuItem)level).Header + " of: " + all;
            }
            case "playlist":
                return string.Join(" / ", Of<Core.Services.PlaylistController>(Ui.MainWindow!, "_playlist").Items.Select(i => $"{(i.FromFolder != null ? "> " : "")}{i.Title} [{i.Artist}]{(i.IsCurrent ? " (on air)" : "")}{(i.IsFolder ? " " + i.FolderInfo : "")}"));
            case "queue": return Queue();
            case "cal": return Cal(line[4..]);
            case "dragsong":
            {
                var main = Ui.MainWindow!;
                var grid = Of<DataGrid>(main, "PlaylistGrid");
                var list = Of<Core.Services.PlaylistController>(main, "_playlist").Items;
                var songs = Arg(1).Split(',').Select(x => list[int.Parse(x)]).ToList();
                grid.SelectedItems.Clear();
                foreach (var s in songs) grid.SelectedItems.Add(s);
                grid.UpdateLayout();
                var at = Arg(2).Split(' ');
                Control target = at.Length > 1 ? grid : QueueRows(grid)[int.Parse(at[0])];
                var held = main.GetType().GetField("_plDragRows", BindingFlags.Instance | BindingFlags.NonPublic)!;
                held.SetValue(main, songs);                     // (what the press and the first move of the mouse do)
                var data = new Avalonia.Input.DataTransfer();
                data.Add(Avalonia.Input.DataTransferItem.Create(Avalonia.Input.DataFormat.CreateStringApplicationFormat("RSC.PlaylistRows"), "rows"));
                var place = new Point(60, target.Bounds.Height - 3);
#pragma warning disable CS0618
                var over = new Avalonia.Input.DragEventArgs(Avalonia.Input.DragDrop.DragOverEvent, data, target, place, Avalonia.Input.KeyModifiers.None) { Source = target };
                target.RaiseEvent(over);
                target.RaiseEvent(new Avalonia.Input.DragEventArgs(Avalonia.Input.DragDrop.DropEvent, data, target, place, Avalonia.Input.KeyModifiers.None) { Source = target });
#pragma warning restore CS0618
                held.SetValue(main, null);
                return $"over: {over.DragEffects}; " + Queue();
            }
            default: return "unknown command";
        }
    }

    private static List<DataGridRow> QueueRows(DataGrid grid) => grid.GetVisualDescendants().OfType<DataGridRow>()
        .Where(r => r.IsVisible && r.DataContext is Core.Models.PlaylistItem && r.Bounds.Y >= 0).OrderBy(r => r.Bounds.Y).ToList();

    private static string Queue()
    {
        var grid = Of<DataGrid>(Ui.MainWindow!, "PlaylistGrid");
        grid.UpdateLayout();
        var list = Of<Core.Services.PlaylistController>(Ui.MainWindow!, "_playlist").Items;
        var shown = QueueRows(grid).Select(r => (Core.Models.PlaylistItem)r.DataContext!).ToList();
        int from = shown.Count == 0 ? 0 : list.IndexOf(shown[0]);
        return $"{(shown.SequenceEqual(list.Skip(from).Take(shown.Count)) ? "RIGHT" : "WRONG ORDER")}: "
            + string.Join(" / ", shown.Select(i => $"{(i.Title.Length > 14 ? i.Title[..14] : i.Title)} {i.EstimatedStart:HH:mm:ss}{(grid.SelectedItems.Contains(i) ? "*" : "")}"));
    }

    private static ContextMenu? _menu;
    private static ListBox Tree() => Windows.Last().GetVisualDescendants().OfType<ListBox>().First(b => b.IsEffectivelyVisible && b.Items.OfType<Control>().Any(x => x.Tag is Core.Services.TreeLine));
    private static ListBoxItem RowOf(ListBox box, string name) => box.Items.OfType<ListBoxItem>().First(x => x.Tag is Core.Services.TreeLine l && (l.Row.Name == name || l.Text == name));

    private static T Of<T>(object main, string field)
        => (T)main.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;

    /// <summary>
    /// menu &lt;name&gt; row 0|Songs each time|4 songs — the right-click menu of playlist row 0; menu &lt;name&gt; drop /a/folder|Add as|3 songs — the question
    /// of a dropped folder. Takes a picture of the menu and of the submenu that starts with the second part, then presses the third part in it.
    /// </summary>
    private static string HeaderWords(MenuItem x)
        => x.Header as string ?? (x.Header as TextBlock)?.Text ?? string.Join(" · ", (x.Header as Panel)?.Children.OfType<TextBlock>().Select(t => t.Text) ?? Array.Empty<string>());

    private static string Menu(string name, string what)
    {
        var main = Ui.MainWindow ?? throw new InvalidOperationException("no main window");
        var p = what.Split('|');
        object Call(string method, params object?[] args) => main.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, args)!;
        ContextMenu? menu = null;
        if (p[0].StartsWith("row "))
        {
            menu = new ContextMenu();
            Call("FillFolderMenu", menu, Of<Core.Services.PlaylistController>(main, "_playlist").Items[int.Parse(p[0][4..])]);
            menu.Open((Control)Find("PlaylistGrid"));
        }
        else
        {
            using var watch = MenuBase.OpenedEvent.AddClassHandler<ContextMenu>((m, _) => menu = m);
            if (!(bool)Call("AskFolderDrop", new[] { p[0][5..] }, -1, "Drop", null) || menu == null) return "ERROR no question";
        }
        string Words(ItemsControl of) => string.Join(" / ", of.Items.OfType<MenuItem>().Select(x => x.Header as string ?? (x.Header as TextBlock)?.Text ?? "?"));
        var sub = menu.Items.OfType<MenuItem>().First(x => (x.Header as string ?? "").StartsWith(p[1]));
        void Picture(Visual of, string file)
        {
            var root = (of.GetVisualRoot() as Visual)!;
            using var bmp = new RenderTargetBitmap(new PixelSize(Math.Max(1, (int)root.Bounds.Width), Math.Max(1, (int)root.Bounds.Height)), new Vector(96, 96));
            bmp.Render(root);
            bmp.Save(Path.Combine(_dir, file + ".png"));
        }
        DispatcherTimer.RunOnce(() =>
        {
            var log = new StringBuilder($"menu {name}: {Words(menu)}\n   {sub.Header}: {Words(sub)}\n");
            try
            {
                Picture(menu, name);
                sub.IsSubMenuOpen = true;
                sub.UpdateLayout();
                var item = sub.Items.OfType<MenuItem>().First(x => (x.Header as string) == p[2]);
                DispatcherTimer.RunOnce(() =>
                {
                    try { Picture(item, name + "_sub"); } catch (Exception ex) { File.AppendAllText(Path.Combine(_dir, "done.txt"), "ERROR " + ex.Message + "\n"); }
                    item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    menu.Close();
                    File.AppendAllText(Path.Combine(_dir, "done.txt"), $"menu {name}: pressed {p[2]}, closed {!menu.IsOpen}\n");
                }, TimeSpan.FromMilliseconds(300));
            }
            catch (Exception ex) { log.AppendLine("ERROR " + ex.Message); }
            File.AppendAllText(Path.Combine(_dir, "done.txt"), log.ToString());
        }, TimeSpan.FromMilliseconds(300));
        return "opened";
    }

    /// <summary>The windows that no method of the main window opens by itself.</summary>
    private static string Open(string what)
    {
        var main = Ui.MainWindow ?? throw new InvalidOperationException("no main window");
        void Go(Action open) => Dispatcher.UIThread.Post(open);
        switch (what)
        {
            case "showhide": { var w = new ShowHideWindow(Of<VisibilityManager>(main, "_vis")); Ui.Show(w, main); break; }
            case "prompt": Go(() => PromptWindow.Ask(main, "Rename pad", "Pad label", "Jingle 1")); break;
            case "code": Go(() => CodeDialog.Verify(main, new Core.Services.ExitLock(new Core.Models.AppSettings { ExitCodeHash = "x" }), "Close the player", "Type the exit code to close the player.", "Close", _ => { })); break;
            case "codeset": Go(() => CodeDialog.AskNew(main, "Set the exit code", "Choose a code.")); break;
            case "oplock": Go(() => CodeDialog.Unlock(main, Of<Core.Services.OperatorLock>(main, "_opLock"), "The Scheduler is locked. Type the PIN to change it.", _ => { })); break;
            case "setlist": Go(() => LibraryDialogs.SetList(main, Of<Core.Services.LibraryService>(main, "_library"), 1, 3)); break;
            case "backupline":
            {
                var auto = Windows.OfType<AutoProgramWindow>().First();
                var m = typeof(AutoProgramWindow).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic).First(x => x.Name.Contains("Backup") && x.ReturnType == typeof(Core.Models.CategoryMatch));
                Go(() => m.Invoke(auto, m.GetParameters().Select(p => p.ParameterType == typeof(Core.Models.ClockSlot) ? new Core.Models.ClockSlot() : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray()));
                break;
            }
            default: return "unknown window";
        }
        return "opened " + what;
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
