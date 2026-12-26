using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Recording;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Shape = Avalonia.Controls.Shapes.Shape;

namespace RadioPlayer;

/// <summary>
/// The window "Recorders 1, 2, 3": one row for each, with what it does now, its time, its level and its file, Record / Stop, its folder and its
/// settings. The recorders themselves are Core's <see cref="RecorderRack"/>; they go on when this window is closed.
/// </summary>
public sealed class RecordersWindow
{
    private sealed record Row(RecorderUnit Unit, Ellipse Dot, TextBlock Name, TextBlock State, TextBlock Clock, TextBlock What, LevelMeter Meter, Button Go, Icon GoIcon, TextBlock GoText);

    private readonly List<Row> _rows = new();
    private readonly Painter _paint = new();
    public Window Window { get; }

    public RecordersWindow(Window owner, RecorderRack rack, Action<RecorderUnit> settings, Action<RecorderUnit> folder)
    {
        var list = new StackPanel { Margin = new Thickness(16, 6, 40, 10) };                      // (the ⓘ stands in the corner)
        foreach (var u in rack.Units)
        {
            var row = MakeRow(u, settings, folder);
            if (u.Number > 1) row.BorderThickness = new Thickness(0, 1, 0, 0);
            list.Children.Add(row);
        }
        Window = Ui.Dialog(owner, "Recorders 1, 2, 3", 740, 240, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });
        CornerHelp.Attach(Window, WindowHelp.Recorders);
        Window.MinWidth = 600;
        Window.SizeToContent = SizeToContent.Height;
        Window.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (e.Key == Key.Escape) Window.Close(); }, RoutingStrategies.Tunnel);
        Refresh();
    }

    private Border MakeRow(RecorderUnit u, Action<RecorderUnit> settings, Action<RecorderUnit> folder)
    {
        var dot = new Ellipse { Width = 11, Height = 11, StrokeThickness = 1.5, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        var name = Ui.Text("", bold: true, wrap: false);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var state = Ui.Text("", size: 12);
        state.MaxHeight = 34;
        state.TextTrimming = TextTrimming.CharacterEllipsis;
        state.Margin = new Thickness(0, 2, 0, 0);
        var clock = Ui.Text("", size: 17, wrap: false);
        clock.FontFamily = new FontFamily("Menlo, Consolas, monospace");
        var what = Ui.Text("", size: 12, wrap: false);
        what.TextTrimming = TextTrimming.CharacterEllipsis;
        what.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
        var meter = new LevelMeter { Height = 6, Margin = new Thickness(0, 6, 0, 0), [ToolTip.TipProperty] = "How loud the sound comes in. Red is too loud: turn its recording volume down in the settings." };

        var goIcon = new Icon { Kind = "rec", Width = 11, Height = 11, VerticalAlignment = VerticalAlignment.Center };
        var goText = new TextBlock { Text = "Record", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var goBox = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        goBox.Children.Add(goIcon);
        goBox.Children.Add(goText);
        var go = new Button { Content = goBox, Width = 88, Height = 30, Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(10, 0, 6, 0) };
        go.Click += async (_, _) =>
        {
            if (!u.IsRecording) await u.StartAsync(DateTime.Now);
            else if (Ui.Confirm(Window, $"Stop “{u.Name}”?\n\nWhat it has recorded is saved." + (u.EndsAt is { } end ? $" It would stop by itself at {RecordingSchedules.Hm(end)}; stopped now, it does not start again for this time." : "")))
                await u.StopAsync();
        };

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        words.Children.Add(name);
        words.Children.Add(state);
        var file = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        file.Children.Add(what);
        file.Children.Add(meter);

        var g = new Grid();
        foreach (var w in new[] { new GridLength(22), new GridLength(1.5, GridUnitType.Star), GridLength.Auto, new GridLength(1.25, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var cells = new Control[] { dot, words, clock, file, go, Small("folder", "Open its folder", () => folder(u)), Small("gear", "Settings: its name, times, sound, format and folder", () => settings(u)) };
        for (int i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn(cells[i], i);
            g.Children.Add(cells[i]);
        }
        _rows.Add(new Row(u, dot, name, state, clock, what, meter, go, goIcon, goText));
        var box = new Border { Child = g, Padding = new Thickness(0, 10, 0, 10) };
        box.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return box;
    }

    private static Button Small(string icon, string tip, Action click)
    {
        var b = new Button { Theme = Ui.Theme("BkIcon"), Width = 28, Height = 28, Content = new Icon { Kind = icon, Width = 15, Height = 15 }, [ToolTip.TipProperty] = tip };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>What the rows say (also called a few times a second while one records).</summary>
    public void Refresh()
    {
        var now = DateTime.Now;
        foreach (var r in _rows)
        {
            var u = r.Unit;
            bool on = u.IsRecording;
            var (words, warn) = u.State(now);
            string times = u.TimesWords(now);
            r.Name.Text = u.Settings.Name.Length > 0 ? $"{u.Number} · {u.Name}" : u.Name;
            r.State.Text = words;
            _paint.Set(r.State, TextBlock.ForegroundProperty, warn ? "WarnBrush" : on ? "InfoBrush" : "MutedBrush");
            ToolTip.SetTip(r.State, (warn ? words + "\n" : "") + (times.Length > 0 ? times : "It records only when you press Record. Its times are in its settings (the gear)."));
            _paint.Set(r.Dot, Shape.StrokeProperty, on ? "MuteOnBrush" : warn ? "WarnBrush" : "MutedBrush");
            _paint.Set(r.Dot, Shape.FillProperty, on ? "MuteOnBrush" : "");
            r.Dot.Opacity = on && now.Millisecond >= 500 ? 0.35 : 1;                              // (it blinks while it records)
            r.Clock.Text = on ? RecordingNames.Clock(u.Recorder.Seconds) : "--:--:--";
            _paint.Set(r.Clock, TextBlock.ForegroundProperty, on ? "MuteOnBrush" : "MutedBrush");
            r.What.Text = $"{RecordingChoices.FormatWords(u.Settings.Options)} · {System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(u.Folder))}";
            ToolTip.SetTip(r.What, $"Records {RecordingChoices.SourceWords(u.Settings.Options)}\nSaves in {u.Folder}" + (on ? $"\nNow: {System.IO.Path.GetFileName(u.Recorder.File)}" : u.LastSaved is { } last ? $"\nLast: {System.IO.Path.GetFileName(last.File)}" : ""));
            r.GoIcon.Kind = on ? "stop" : "rec";
            _paint.Set(r.GoIcon, Icon.ForegroundProperty, on ? "TextBrush" : "MuteOnBrush");
            r.GoText.Text = on ? "Stop" : "Record";
            ToolTip.SetTip(r.Go, on ? "Stop and save" : "Record now, until you press Stop");
        }
    }

    /// <summary>The level bars (every 60 ms).</summary>
    public void Meters()
    {
        foreach (var r in _rows)
        {
            var (left, right) = r.Unit.IsRecording ? r.Unit.Recorder.TakePeaks() : (0f, 0f);
            r.Meter.Push(Math.Max(left, right));
        }
    }
}

/// <summary>Theme colours that change while something runs: set again only when it is another one than before.</summary>
internal sealed class Painter
{
    private readonly Dictionary<(object, object), string> _last = new();

    /// <param name="key">The brush of the theme; "" = none.</param>
    public void Set(Control e, AvaloniaProperty property, string key)
    {
        if (_last.TryGetValue((e, property), out string? was) && was == key) return;
        _last[(e, property)] = key;
        if (key.Length > 0) e.SetResourceReference(property, key);
        else e.SetValue(property, Brushes.Transparent);
    }
}

/// <summary>The settings of one recorder: its name, its times and days, what it records from, the format and the folder.</summary>
public static class RecorderSettingsWindow
{
    /// <summary>Shows the window; returns the new settings, or null (Cancel).</summary>
    public static RecorderUnitSettings? Show(Window owner, RecorderUnit unit, object? tag = null)
    {
        var s = unit.Settings.Copy();
        var o = s.Options;
        var plan = s.Plan;
        const double Label = 104;
        Action refresh = () => { };
        void Say() => refresh();                         // (what follows the choices: set when all the fields are made)
        var root = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };

        var name = new TextBox { Text = s.Name, MaxLength = 40, Margin = new Thickness(0, 0, 30, 0), [ToolTip.TipProperty] = "For example: Talk show. Its files start with this name." };         // (the ⓘ)
        root.Children.Add(Ui.Row("Name", name, Label));

        // ---- its times: start – end, as many as needed
        var times = new StackPanel();
        var boxes = new List<(TextBox From, TextBox To, TextBlock Note)>();
        void AddTime(string from, string to)
        {
            TextBox Box(string text, string tip) => new() { Text = text, Width = 62, MaxLength = 5, TextAlignment = TextAlignment.Center, [ToolTip.TipProperty] = tip };
            var a = Box(from, "The time it starts (HH:MM)");
            var b = Box(to, "The time it ends and saves (HH:MM). Earlier than the start: the next day.");
            var note = Ui.Text("", size: 12, wrap: false);
            note.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
            note.Margin = new Thickness(6, 0, 0, 0);
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var entry = (a, b, note);
            var x = new Button { Theme = Ui.Theme("BkIcon"), Width = 24, Height = 24, Margin = new Thickness(4, 0, 0, 0), Content = new Icon { Kind = "x", Width = 12, Height = 12 }, [ToolTip.TipProperty] = "Take this time out" };
            x.Click += (_, _) => { boxes.Remove(entry); times.Children.Remove(line); Say(); };
            line.Children.Add(a);
            line.Children.Add(Ui.Text("  to  ", muted: true));
            line.Children.Add(b);
            line.Children.Add(x);
            line.Children.Add(note);
            a.TextChanged += (_, _) => Say();
            b.TextChanged += (_, _) => Say();
            boxes.Add(entry);
            times.Children.Add(line);
        }
        // (the tick is there for its times: it comes with the first one, and ticked without a time it opens one)
        var auto = new CheckBox { Content = "Record by itself at these times", IsChecked = plan.Enabled && boxes.Count > 0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        void MoreTime()
        {
            if (boxes.Count == 0) auto.IsChecked = true;
            // (the next one starts where the last ends)
            string from = boxes.Count > 0 && RecordingSchedules.TypedTime(boxes[^1].To.Text) is { } last ? last : "18:00";
            AddTime(from, DateTime.ParseExact(from, "HH:mm", CultureInfo.InvariantCulture).AddMinutes(30).ToString("HH:mm", CultureInfo.InvariantCulture));
            Say();
            boxes[^1].From.Focus();
            boxes[^1].From.SelectAll();
        }
        auto.Click += (_, _) => { if (auto.IsChecked == true && boxes.Count == 0) MoreTime(); else Say(); };
        var more = Ui.Button("+ Time", (_, _) => MoreTime());
        ToolTip.SetTip(more, "Another time of the day. One recorder makes one recording at a time.");
        var moreLine = new StackPanel { Orientation = Orientation.Horizontal };
        moreLine.Children.Add(more);
        moreLine.Children.Add(auto);
        var timeBox = new StackPanel();
        timeBox.Children.Add(times);
        timeBox.Children.Add(moreLine);
        var timeRow = Ui.Row("Starts and ends", timeBox, Label);
        ((Control)timeRow.Children[0]).VerticalAlignment = VerticalAlignment.Top;
        ((Control)timeRow.Children[0]).Margin = new Thickness(0, 5, 0, 0);
        root.Children.Add(timeRow);

        // ---- its days
        var repeat = Ui.Combo(new[] { "daily", "days", "date" }, plan.Repeat, k => k switch { "daily" => "Every day", "days" => "Chosen days", _ => "One date" });
        repeat.Width = 130;
        var days = new HashSet<int>(plan.Days);
        var dayBox = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
        foreach (var (d, label) in new[] { (1, "Mon"), (2, "Tue"), (3, "Wed"), (4, "Thu"), (5, "Fri"), (6, "Sat"), (0, "Sun") })
        {
            var t = new ToggleButton { Content = label, IsChecked = days.Contains(d), Theme = Ui.Theme("ModeToggle"), Width = 42, Height = 28, Margin = new Thickness(0, 0, 3, 0) };
            t.Click += (_, _) => { if (t.IsChecked == true) days.Add(d); else days.Remove(d); Say(); };
            dayBox.Children.Add(t);
        }
        var date = new CalendarDatePicker { Width = 150, Margin = new Thickness(8, 0, 0, 0), SelectedDate = DateTime.TryParseExact(plan.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var on) ? on : DateTime.Today };
        date.SelectedDateChanged += (_, _) => Say();
        repeat.SelectionChanged += (_, _) => Say();
        var dayLine = new StackPanel { Orientation = Orientation.Horizontal };
        dayLine.Children.Add(repeat);
        dayLine.Children.Add(dayBox);
        dayLine.Children.Add(date);
        root.Children.Add(Ui.Row("Days", dayLine, Label));

        // ---- what it records, and how
        // (the player's own output, or a sound card: then which one, on a line of its own)
        bool fromPlayer = o.Source == RecordingOptions.PlayerSource;
        var cards = RecordingChoices.Cards(o);
        var card = Ui.Combo(cards.Select(x => x.Id), fromPlayer ? RecordingChoices.FirstCard : RecordingChoices.Resolve(o), id => cards.First(x => x.Id == id).Text);
        card.Margin = new Thickness(0, 6, 0, 0);
        card.HorizontalAlignment = HorizontalAlignment.Stretch;
        card.SelectionChanged += (_, _) => Say();
        var ofPlayer = new ToggleButton { Content = "Player output", Theme = Ui.Theme("ModeToggle"), Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 3, 0) };
        var ofCard = new ToggleButton { Content = "Sound card", Theme = Ui.Theme("ModeToggle"), Height = 28, Padding = new Thickness(12, 0, 12, 0) };
        ToolTip.SetTip(ofPlayer, "The music of this player as it goes on air: volume, fades and jingles included");
        ToolTip.SetTip(ofCard, "All that a sound card plays, from every program, or what comes into its input");
        void From(bool player)
        {
            fromPlayer = player;
            ofPlayer.IsChecked = player;
            ofCard.IsChecked = !player;
            card.IsVisible = !player;
            Say();
        }
        ofPlayer.Click += (_, _) => From(true);
        ofCard.Click += (_, _) => From(false);
        var fromLine = new StackPanel { Orientation = Orientation.Horizontal };
        fromLine.Children.Add(ofPlayer);
        fromLine.Children.Add(ofCard);
        var fromBox = new StackPanel();
        fromBox.Children.Add(fromLine);
        fromBox.Children.Add(card);
        var fromRow = Ui.Row("Record from", fromBox, Label);
        ((Control)fromRow.Children[0]).VerticalAlignment = VerticalAlignment.Top;
        ((Control)fromRow.Children[0]).Margin = new Thickness(0, 5, 0, 0);
        root.Children.Add(fromRow);

        var volume = new ScrubBar { Height = 6, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Value = o.Gain / 200.0, [ToolTip.TipProperty] = "100% is the sound as it comes in. Double-click for 100%." };
        volume.SetResourceReference(ScrubBar.FillProperty, "Accent2Brush");
        var volumeText = Ui.Text("", bold: true, wrap: false);
        volume.ValueChanged += v => { o.Gain = (int)Math.Round(v * 200); Say(); };
        volume.AddHandler(InputElement.PointerPressedEvent, (_, e) => { if (e.ClickCount == 2) { o.Gain = 100; volume.Value = 0.5; Say(); e.Handled = true; } }, RoutingStrategies.Tunnel);
        var volumeLine = new DockPanel();
        DockPanel.SetDock(volumeText, Dock.Right);
        volumeLine.Children.Add(volumeText);
        volumeLine.Children.Add(volume);
        root.Children.Add(Ui.Row("Volume", volumeLine, Label));

        var formats = RecordingChoices.Formats();
        var format = Ui.Combo(formats.Select(x => x.Id), RecordingChoices.FormatId(o), id => formats.First(x => x.Id == id).Text);
        format.SelectionChanged += (_, _) => Say();
        var mono = new CheckBox { Content = "Mono", IsChecked = o.Mono, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), [ToolTip.TipProperty] = "One channel: enough for speech, half as large in WAV and FLAC" };
        mono.Click += (_, _) => Say();
        var formatLine = new DockPanel();
        DockPanel.SetDock(mono, Dock.Right);
        formatLine.Children.Add(mono);
        formatLine.Children.Add(format);
        root.Children.Add(Ui.Row("Format", formatLine, Label));

        var folder = Ui.Text("", wrap: false);
        folder.TextTrimming = TextTrimming.CharacterEllipsis;
        var choose = Ui.Button("Choose…", null);
        choose.Margin = new Thickness(10, 0, 0, 0);
        var folderLine = new DockPanel();
        DockPanel.SetDock(choose, Dock.Right);
        folderLine.Children.Add(choose);
        folderLine.Children.Add(folder);
        root.Children.Add(Ui.Row("Save in", folderLine, Label));

        // ---- long recordings, and no sound
        var split = Ui.Combo(new[] { 0, 15, 30, 60, 120 }.Append(o.SplitMinutes).Distinct(), o.SplitMinutes, m => m switch { 0 => "One file", 60 => "Every hour", 120 => "Every 2 hours", _ => $"Every {m} min" });
        split.Width = 130;
        ToolTip.SetTip(split, "A new file on the clock: every hour on the hour");
        var silence = Ui.Combo(new[] { 0, 30, 60, 120, 300 }.Append(o.SilenceAlarmSeconds).Distinct(), o.SilenceAlarmSeconds, n => n == 0 ? "Never" : n < 60 ? $"{n} seconds" : n == 60 ? "1 minute" : $"{n / 60} minutes");
        silence.Width = 110;
        ToolTip.SetTip(silence, "A warning when no sound comes in for this long while it records");
        var lastLine = new StackPanel { Orientation = Orientation.Horizontal };
        lastLine.Children.Add(split);
        lastLine.Children.Add(Ui.Text("     No sound: warn after  ", muted: true, wrap: false));
        lastLine.Children.Add(silence);
        root.Children.Add(Ui.Row("New file", lastLine, Label));

        var info = Ui.Text("", size: 12);
        info.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
        root.Children.Add(info);
        var problem = Ui.Text("", size: 12);
        problem.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
        problem.Margin = new Thickness(0, 6, 0, 0);
        root.Children.Add(problem);

        // ---- what is chosen, put into the settings; what is wrong with it, or null
        string? Read()
        {
            s.Name = name.Text ?? "";
            o.Source = fromPlayer ? RecordingOptions.PlayerSource : Ui.Picked<string>(card) ?? "";
            o.SourceName = RecordingChoices.NameOf(o.Source) is { Length: > 0 } known ? known : o.Source == unit.Settings.Options.Source ? unit.Settings.Options.SourceName : "";
            RecordingChoices.SetFormat(o, Ui.Picked<string>(format) ?? "wav");
            o.Mono = mono.IsChecked == true;
            o.SplitMinutes = Ui.Picked<int>(split);
            o.SilenceAlarmSeconds = Ui.Picked<int>(silence);
            plan.Enabled = auto.IsChecked == true;
            plan.Repeat = Ui.Picked<string>(repeat) ?? "daily";
            plan.Days = days.ToList();
            plan.Date = date.SelectedDate is { } d ? RecordingSchedules.Ymd(d) : "";
            plan.Times = boxes.Select(b => new RecordingTime { T = RecordingSchedules.TypedTime(b.From.Text) ?? "", Stop = "time", Until = RecordingSchedules.TypedTime(b.To.Text) ?? "" }).ToList();
            return RecorderUnitSettings.Problem(plan);
        }
        bool tried = false;
        refresh = () =>
        {
            if (boxes.Count == 0) auto.IsChecked = false;
            string? wrong = Read();
            foreach (var (from, to, note) in boxes)
                note.Text = RecordingSchedules.TypedTime(from.Text) is { } a && RecordingSchedules.TypedTime(to.Text) is { } b && string.CompareOrdinal(b, a) < 0 ? "the next day" : "";
            dayBox.IsVisible = plan.Repeat == "days";
            date.IsVisible = plan.Repeat == "date";
            volumeText.Text = $"{o.Gain}%";
            string dir = Recorder.FolderOf(o);
            folder.Text = dir;
            ToolTip.SetTip(folder, dir);
            string called = RecordingSchedules.OneLine(name.Text, 40) is { Length: > 0 } n ? n : $"Recorder {unit.Number}";
            info.Text = $"A file: {RecordingNames.FileName(called, DateTime.Now)}.{RecordingChoices.Written(o.Format)}. One hour is about {RecordingNames.Size(o.BytesPerHour())}."
                        + (boxes.Count == 0 ? " Without a time it records only when you press Record." : "")
                        + (RecordingOptions.IsOutput(o.Source) && RecordingBackend.Current.OutputPermission is { Length: > 0 } allow ? $" {allow}." : "");
            // (while a time is being typed nothing is said about it: only after Save was pressed, or when the times are complete)
            problem.Text = wrong != null && (tried || plan.Times.All(t => t.T.Length > 0 && t.Until.Length > 0)) ? wrong : "";
            problem.IsVisible = problem.Text.Length > 0;
        };
        name.TextChanged += (_, _) => Say();

        Window win = null!;
        choose.Click += (_, _) =>
        {
            string now = Recorder.FolderOf(o);
            if (Ui.PickFolder(win, "Folder for its recordings", Directory.Exists(now) ? now : null) is not { } pick) return;
            o.Folder = pick;
            Say();
        };
        RecorderUnitSettings? result = null;
        var save = Ui.Button("Save", (_, _) =>
        {
            tried = true;
            if (Read() != null) { Say(); return; }
            result = s;
            if (RecordingOptions.IsOutput(o.Source) && !RecordingOptions.IsOutput(unit.Settings.Options.Source)) RecordingBackend.Current.AskForOutput();      // (the system's question comes now, not when it records)
            win.Close();
        }, primary: true, minWidth: 90);
        save.IsDefault = true;
        var cancel = Ui.Button("Cancel", (_, _) => win.Close(), minWidth: 90);
        cancel.IsCancel = true;
        root.Children.Add(Ui.ButtonBar(cancel, save));

        foreach (var t in plan.Times.ToList())
        {
            var o1 = RecordingSchedules.Occurrence(plan, t, DateTime.Today);
            AddTime(t.T, RecordingSchedules.Hm(o1.End ?? o1.Start.AddHours(1)));
        }
        From(fromPlayer);
        win = Ui.Dialog(owner, $"{(s.Name.Length > 0 ? $"Recorder {unit.Number}: {s.Name}" : $"Recorder {unit.Number}")}", 600, 520, new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root });
        CornerHelp.Attach(win, WindowHelp.RecorderSettings);
        win.SizeToContent = SizeToContent.Height;
        win.MaxHeight = (owner.Screens.ScreenFromWindow(owner) is { } screen ? screen.WorkingArea.Height / Math.Max(0.1, screen.Scaling) : 900) - 40;
        win.Tag = tag;
        win.Loaded += (_, _) => name.Focus();
        Ui.ShowDialog(win, owner);
        return result;
    }
}
