using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;

namespace RadioPlayer;

/// <summary>
/// The Week page: the hours of the week, the programs with their own times (08:00 to 08:30, 08:05 to 08:25…) over them, and the dates.
/// Hours are painted as always; with "30 min" or "15 min" chosen, painting makes programs. Any other time is typed under the week.
/// </summary>
public sealed partial class AutoProgramView
{
    private const double DayHeight = 34;
    private WrapPanel _palettePanel = null!;
    private Grid _weekGrid = null!;
    /// <summary>The programs, over the hours.</summary>
    private readonly Canvas _programBlocks = new();
    /// <summary>Takes the mouse while half or quarter hours are painted.</summary>
    private readonly Canvas _fine = new() { Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Cross) };
    private readonly Border?[,] _cells = new Border?[7, 24];
    private (int Day, int Hour)? _lastPainted;
    private readonly TextBlock _weekNote = Ui.Text("", size: 12, wrap: false);
    private ToggleButton[] _stepButtons = Array.Empty<ToggleButton>();
    private double _hourWidth = 38;
    private Guid? _brush;
    private bool _painting;
    /// <summary>What one step of painting is, in minutes: 60 (the hours of the week), 30 or 15 (programs).</summary>
    private int _step = 60;
    private (int Day, int At)? _dragFrom;
    private (int Day, int At) _dragTo;
    private Border? _dragBox;

    private Grid _weekLists = null!;
    private ListBox _programList = null!;
    private TextBox _prFrom = null!, _prTo = null!;
    private ComboBox _prClock = null!;
    private CheckBox _prOnTime = null!;
    private Button _prChange = null!, _prRemove = null!;
    private ToggleButton[] _prDays = Array.Empty<ToggleButton>();
    private bool _fillingPrograms;

    private ListBox _overrideList = null!;
    private TextBox _ovDate = null!, _ovFrom = null!, _ovTo = null!;
    private ComboBox _ovClock = null!;
    private CheckBox _ovOnTime = null!;

    private const string OnTimeTip = "Ticked: at its start the song on air fades out. Not ticked: it starts when that song ends.";
    private const string TimeWords = "Write the time with 24 hours, for example 8:05 or 17:30.";

    private Control BuildWeekTab()
    {
        _palettePanel = new WrapPanel();
        // (a see-through background: the 1-pixel gaps between the cells belong to the grid, so the pointer does not leave it there)
        _weekGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0), Background = Brushes.Transparent };
        // painting by click and drag: the grid holds the pointer while the button is down and finds the cell under it
        // (Avalonia does not tell the other cells the pointer came in while the grid holds it)
        _weekGrid.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(_weekGrid).Properties.IsLeftButtonPressed) return;
            if (HourAt(e.GetPosition(_weekGrid)) is not { } hit) return;
            e.Pointer.Capture(_weekGrid);
            _painting = true;
            _lastPainted = hit;
            PaintCell(hit.Day, hit.Hour);
            e.Handled = true;
        };
        _weekGrid.PointerMoved += (_, e) =>
        {
            if (!_painting || !e.GetCurrentPoint(_weekGrid).Properties.IsLeftButtonPressed) return;
            if (HourAt(e.GetPosition(_weekGrid)) is not { } hit || hit == _lastPainted) return;
            _lastPainted = hit;
            PaintCell(hit.Day, hit.Hour);
        };
        _weekGrid.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left || !_painting) return;
            EndPaint();
            if (ReferenceEquals(e.Pointer.Captured, _weekGrid)) e.Pointer.Capture(null);
        }, RoutingStrategies.Tunnel);
        _weekGrid.PointerCaptureLost += (_, _) => { if (_painting) EndPaint(); };
        _weekGrid.PointerExited += (_, e) => { if (_painting && !e.GetCurrentPoint(_weekGrid).Properties.IsLeftButtonPressed) EndPaint(); };

        _fine.PointerPressed += Fine_Down;
        _fine.PointerMoved += Fine_Move;
        _fine.PointerReleased += Fine_Up;
        _fine.PointerCaptureLost += (_, _) => EndDrag();
        _fine.PointerExited += (_, _) => { if (_dragFrom == null) _weekNote.Text = ""; };

        // ---- the first row: what to do, and how finely to paint
        var top = new WrapPanel();
        var how = Info.Beside(Ui.Text("Pick a clock, then paint the hours", muted: true, size: 12, wrap: false),
            "Pick a clock below, then click or drag over the hours to give them that clock. Click an hour number or a day name to paint a whole column or row.\n\n" +
            "A program that starts or ends inside an hour, for example 8:00 to 8:30: choose “30 min” or “15 min”, then drag over its times (and over more days at once). " +
            "Any other time, for example 8:05 to 8:25, is typed under the week.\n\n" +
            "Programs lie over the hours. Click one to change it, or right-click it to remove it. “Empty” clears what you paint over.");
        how.Margin = new Thickness(0, 4, 18, 4);
        top.Children.Add(how);
        var by = Ui.Text("Paint by", muted: true, size: 12, wrap: false);
        by.VerticalAlignment = VerticalAlignment.Center;
        by.Margin = new Thickness(0, 0, 6, 0);
        top.Children.Add(by);
        _stepButtons = new[] { (60, "1 hour"), (30, "30 min"), (15, "15 min") }.Select(x =>
        {
            var b = CategoryUi.OnToggle(x.Item2, x.Item1 == _step, x.Item1 == 60 ? "Paint whole hours" : $"Paint programs in steps of {x.Item1} minutes");
            b.Tag = x.Item1;
            b.Margin = new Thickness(0, 2, 4, 2);
            b.Click += (_, _) => { _step = x.Item1; ShowStep(); };
            top.Children.Add(b);
            return b;
        }).ToArray();
        _weekNote.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
        _weekNote.VerticalAlignment = VerticalAlignment.Center;
        _weekNote.Margin = new Thickness(10, 0, 0, 0);
        top.Children.Add(_weekNote);

        var panel = new StackPanel { Margin = new Thickness(10) };
        panel.Children.Add(top);
        panel.Children.Add(new Border { Height = 4 });
        panel.Children.Add(_palettePanel);
        panel.Children.Add(_inTab ? CategoryUi.Sideways(_weekGrid) : _weekGrid);

        panel.Children.Add(BuildDefaultFolder());

        _weekLists = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        _weekLists.Children.Add(BuildPrograms());
        _weekLists.Children.Add(BuildDates());
        StackWeekLists(_narrow);
        panel.Children.Add(_weekLists);

        RebuildWeek();
        RefreshPrograms();
        RefreshOverrides();
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private readonly TextBlock _defaultText = Ui.Text("", size: 12, wrap: false);
    private Button _defaultPick = null!, _defaultNone = null!;

    /// <summary>"When no clock runs, play from …": with a default folder AUTO is never silent.</summary>
    private Control BuildDefaultFolder()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var label = Info.Beside(Ui.Text("When no clock runs, play from", muted: true, size: 12, wrap: false),
            "The default folder. While AUTO is on, its songs play whenever no clock is planned, and when a clock has nothing more to play, until the next clock starts. So AUTO is never silent.\n\n" +
            "The songs are chosen by the same rules as in the clocks: a song or an artist does not come back too soon. They show in the playlist and in the Timeline as “Default folder”.\n\n" +
            "AUTO chooses them while it is on. The day log has only the times you gave a clock.\n\n" +
            "Without a default folder it stays silent until the next clock.");
        label.Margin = new Thickness(0, 4, 8, 4);
        row.Children.Add(label);
        _defaultText.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
        _defaultText.VerticalAlignment = VerticalAlignment.Center;
        _defaultText.TextTrimming = TextTrimming.CharacterEllipsis;
        _defaultText.MaxWidth = 420;
        _defaultText.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(_defaultText);
        _defaultPick = CategoryUi.Small("Choose folder…", async (_, _) => await ChooseDefaultFolderAsync(), "Choose the folder (or more than one) whose songs play when no clock runs");
        _defaultNone = CategoryUi.Small("✕", (_, _) => SetDefaultFolders(null), "No default folder: silence when no clock runs");
        row.Children.Add(_defaultPick);
        row.Children.Add(_defaultNone);
        ShowDefaultFolder();
        return row;
    }

    private async Task ChooseDefaultFolderAsync()
    {
        if (LibraryChooser.Folders(Win, _lib, _folders(), Data.Settings.DefaultFolders ?? new()) is not { } folders) return;
        // (a folder the library does not know yet is read into it first: AUTO plans with what is in the library)
        var unknown = folders.Where(f => SongsIn(f) == 0).ToList();
        if (unknown.Count > 0 && _database?.ReadFolder is { } read)
        {
            _defaultPick.IsEnabled = false;
            try
            {
                foreach (var f in unknown) await read(f, new Progress<string>(t => Say(t)));
            }
            catch (Exception ex) { Say("The folder could not be read: " + ex.Message, true); }
            finally { _defaultPick.IsEnabled = true; }
        }
        SetDefaultFolders(folders);
    }

    private int SongsIn(string folder)
    {
        try { return _lib.Summary(new LibraryQuery { InFolder = folder }).Count; }
        catch { return 0; }
    }

    private void SetDefaultFolders(List<string>? folders)
    {
        Data.Settings.DefaultFolders = folders is { Count: > 0 } ? folders : null;
        Save();
        ShowDefaultFolder();
        Say(folders is { Count: > 0 } ? (_runner.Enabled ? "AUTO plays from this folder whenever no clock runs. The coming hours are planned again in a few seconds." : "AUTO will play from this folder whenever no clock runs.")
                                      : "No default folder: silence when no clock runs.");
    }

    private void ShowDefaultFolder()
    {
        var folders = Data.Settings.DefaultFolders ?? new();
        string Name(string f) => System.IO.Path.GetFileName(f.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : f;
        int songs = folders.Sum(SongsIn);
        _defaultText.Text = folders.Count == 0 ? "nothing (silence)" : $"{string.Join(", ", folders.Select(Name))} · {(songs == 0 ? "no songs found" : $"{songs:N0} song{(songs == 1 ? "" : "s")}")}";
        ToolTip.SetTip(_defaultText, folders.Count == 0 ? null : string.Join("\n", folders));
        _defaultNone.IsVisible = folders.Count > 0;
    }

    /// <summary>The programs and the dates stand side by side, or one above the other in a narrow box.</summary>
    private void StackWeekLists(bool above)
    {
        _weekLists.ColumnDefinitions.Clear();
        _weekLists.RowDefinitions.Clear();
        for (int i = 0; i < 2; i++)
        {
            if (above) _weekLists.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            else _weekLists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(i == 0 ? 1.12 : 1, GridUnitType.Star) });   // (the programs have a button more)
            var part = (Control)_weekLists.Children[i];
            Grid.SetRow(part, above ? i : 0);
            Grid.SetColumn(part, above ? 0 : i);
            part.Margin = new Thickness(!above && i == 1 ? 9 : 0, 0, !above && i == 0 ? 9 : 0, 0);
        }
    }

    private static TextBlock Word(string text)
    {
        var t = Ui.Text(text, muted: true, wrap: false);
        t.VerticalAlignment = VerticalAlignment.Center;
        t.Margin = new Thickness(0, 0, 6, 4);
        return t;
    }

    /// <summary>"from … to …" stays together when the row has no room for it.</summary>
    private static StackPanel Times(TextBox from, TextBox to)
    {
        var both = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var part in new Control[] { Word("from"), from, Word("to"), to }) both.Children.Add(part);
        return both;
    }

    private static T Spaced<T>(T el, double right = 8) where T : Control
    {
        el.Margin = new Thickness(0, 0, right, 4);
        el.VerticalAlignment = VerticalAlignment.Center;
        return el;
    }

    // ---------------------------------------------------------------- the week

    /// <summary>The hour cell at a point of the week grid (its margin counts as part of it), or null.</summary>
    private (int Day, int Hour)? HourAt(Point p)
    {
        for (int d = 0; d < 7; d++)
            for (int h = 0; h < 24; h++)
                if (_cells[d, h] is { } c && c.Bounds.Inflate(c.Margin).Contains(p)) return (d, h);
        return null;
    }

    private void RebuildWeek()
    {
        if (_palettePanel == null || _weekGrid == null) return;
        if (_brush != null && Data.FindClock(_brush) == null) _brush = null;

        // palette: one button per clock plus an eraser
        _palettePanel.Children.Clear();
        Button Brush(string text, Guid? id, string? color)
        {
            var b = new Button { Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 6, 0), Content = text, Tag = id };
            // the eraser follows the colour theme; clocks use their own colour with white text
            if (color == null)
            {
                b.SetResourceReference(Button.BackgroundProperty, "Panel2Brush");
                b.SetResourceReference(Button.ForegroundProperty, "TextBrush");
            }
            else
            {
                b.Background = Hex(color);
                b.Foreground = Brushes.White;
            }
            b.BorderThickness = new Thickness(_brush == id ? 3 : 1);
            b.SetResourceReference(Button.BorderBrushProperty, _brush == id ? "TextBrush" : "BorderBrush");
            b.Click += (_, _) => { _brush = id; RebuildWeek(); };
            return b;
        }
        _palettePanel.Children.Add(Brush("Empty", null, null));
        foreach (var c in Data.Clocks) _palettePanel.Children.Add(Brush(c.Name, c.Id, c.Color));

        // grid: hours across, days down
        _lastPainted = null;
        _weekGrid.Children.Clear();
        _weekGrid.RowDefinitions.Clear();
        _weekGrid.ColumnDefinitions.Clear();
        _weekGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int h = 0; h < 24; h++) _weekGrid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int d = 0; d < 8; d++) _weekGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(d == 0 ? 24 : DayHeight) });

        var hand = new Cursor(StandardCursorType.Hand);
        for (int h = 0; h < 24; h++)
        {
            int hour = h;
            var head = new TextBlock { Text = h.ToString("00"), FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Cursor = hand, Background = Brushes.Transparent };
            head.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            ToolTip.SetTip(head, "Paint this hour on every day");
            head.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(head).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                for (int d = 0; d < 7; d++) Data.Schedule.Set(d, hour, _brush);
                EndPaint();
            };
            InCell(_weekGrid, head, h + 1, 0);
        }
        for (int d = 0; d < 7; d++)
        {
            int day = d;
            var name = new TextBlock { Text = DayNames[d], VerticalAlignment = VerticalAlignment.Center, Cursor = hand, Background = Brushes.Transparent };
            name.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            ToolTip.SetTip(name, "Paint the whole day");
            name.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(name).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                for (int h = 0; h < 24; h++) Data.Schedule.Set(day, h, _brush);
                EndPaint();
            };
            InCell(_weekGrid, name, 0, d + 1);
            for (int h = 0; h < 24; h++)
            {
                var clock = Data.FindClock(Data.Schedule.Get(d, h));
                var cell = new Border
                {
                    Margin = new Thickness(1),
                    CornerRadius = new CornerRadius(3),
                    Child = new TextBlock
                    {
                        Text = clock == null ? "" : Short(clock.Name),
                        FontSize = 10, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
                    }
                };
                Colour(cell, clock?.Color);
                ToolTip.SetTip(cell, clock?.Name ?? "no clock");
                _cells[d, h] = InCell(_weekGrid, cell, h + 1, d + 1);
            }
        }
        foreach (var over in new[] { _programBlocks, _fine })
        {
            Grid.SetRowSpan(over, 7);
            Grid.SetColumnSpan(over, 24);
            InCell(_weekGrid, over, 1, 1);
        }
        ShowStep();
        SizeWeek();
    }

    /// <summary>The hours are as wide as the place allows; narrow ones show their clock by its colour alone (its name is in the tooltip).</summary>
    private void SizeWeek()
    {
        if (_weekGrid == null || _weekGrid.ColumnDefinitions.Count < 25) return;
        _weekGrid.ColumnDefinitions[0].Width = new GridLength(_hourWidth < 38 ? 34 : 46);
        for (int h = 1; h <= 24; h++) _weekGrid.ColumnDefinitions[h].Width = new GridLength(_hourWidth);
        foreach (var child in _weekGrid.Children)
            if (child is Border { Child: TextBlock words }) words.IsVisible = _hourWidth >= 26;
            else if (child is TextBlock head && Grid.GetRow(head) == 0) head.FontSize = _hourWidth < 18 ? 9.5 : 11;
        DrawPrograms();
        DrawSteps();
    }

    /// <summary>The clock's own colour, or (no clock) the panel colour of the theme.</summary>
    private static void Colour(Border cell, string? color)
    {
        if (color == null) cell.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
        else cell.Background = Hex(color);
    }

    private void PaintCell(int day, int hour)
    {
        if (_cells[day, hour] is not { } cell) return;
        Data.Schedule.Set(day, hour, _brush);
        var clock = Data.FindClock(_brush);
        Colour(cell, clock?.Color);
        ToolTip.SetTip(cell, clock?.Name ?? "no clock");
        ((TextBlock)cell.Child!).Text = clock == null ? "" : Short(clock.Name);
    }

    private void EndPaint()
    {
        _painting = false;
        Save();
        RebuildWeek();
    }

    // ---------------------------------------------------------------- the programs over the hours

    private string ClockName(Guid? id) => Data.FindClock(id)?.Name ?? "no programming";

    private string Describe(TimedProgram p)
        => $"{ClockName(p.ClockId)} · {p.Times} · {DayTime.Text(p.Days)}{(p.ClockId == null ? "" : p.OnTime ? " · exactly on time" : " · after the song on air")}";

    private DaySegment PieceAt(int day, int minute) => Data.Schedule.WeekDay(day).First(s => s.To > minute);

    private TimedProgram? CurrentProgram => (_programList?.SelectedItem as ComboItem<TimedProgram>)?.Value;

    private void DrawPrograms()
    {
        _programBlocks.Children.Clear();
        var chosen = CurrentProgram;
        for (int d = 0; d < 7; d++)
        {
            foreach (var s in Data.Schedule.WeekDay(d).Where(s => s.Timed))
            {
                if (Data.Schedule.ProgramOf(s, d) is not { } of) continue;
                var (p, startDay) = of;
                double left = s.From * _hourWidth / 60, width = Math.Max(5, (s.To - s.From) * _hourWidth / 60 - 1);      // (a few minutes are still seen)
                var clock = Data.FindClock(p.ClockId);
                string name = clock == null ? "" : Short(clock.Name);
                var block = new Border
                {
                    Width = width, Height = DayHeight - 2, CornerRadius = new CornerRadius(width < 10 ? 1 : 3), Cursor = new Cursor(StandardCursorType.Hand),
                    BorderThickness = new Thickness(p == chosen ? 2 : width < 10 ? 0 : 1),
                    Child = new TextBlock
                    {
                        Text = width >= 24 ? name : width >= 14 ? new string(name.Take(2).ToArray()) : "",
                        FontSize = width >= 24 ? 10 : 9, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
                    }
                };
                Colour(block, clock?.Color);
                block.SetResourceReference(Border.BorderBrushProperty, p == chosen ? "TextBrush" : clock == null ? "MutedBrush" : "BgBrush");
                ToolTip.SetTip(block, Describe(p) + "\nClick to change it, right-click to remove it");
                block.PointerPressed += (_, e) =>
                {
                    var button = e.GetCurrentPoint(block).Properties;
                    if (!button.IsLeftButtonPressed && !button.IsRightButtonPressed) return;
                    e.Handled = true;
                    if (button.IsRightButtonPressed) ProgramMenu(p, startDay);
                    else if (_brush == null) { Data.Schedule.TakeOff(p, startDay); ProgramsChanged(null); Say($"Removed on {DayNames[startDay]}: {ClockName(p.ClockId)}, {p.Times}."); }
                    else ChooseProgram(p);
                };
                Canvas.SetLeft(block, left + 0.5);
                Canvas.SetTop(block, d * DayHeight + 1);
                _programBlocks.Children.Add(block);
            }
            NameHours(d);
        }
    }

    /// <summary>An hour with a program over it has its name in the part that is left of it.</summary>
    private void NameHours(int day)
    {
        var hours = Data.Schedule.WeekDay(day).Where(s => !s.Timed).ToList();
        for (int h = 0; h < 24; h++)
        {
            if (_cells[day, h]?.Child is not TextBlock words) continue;
            bool whole = hours.Any(s => s.From == h * 60 && s.Whole);
            words.Opacity = whole ? 1 : 0;
            if (whole || string.IsNullOrEmpty(words.Text) || hours.Where(s => s.From / 60 == h).MaxBy(s => s.To - s.From) is not { } part) continue;
            double width = (part.To - part.From) * _hourWidth / 60;
            if (width < 14) continue;
            var name = new TextBlock
            {
                Text = width >= 24 ? words.Text : new string(words.Text.Take(2).ToArray()), FontSize = width >= 24 ? 10 : 9, Foreground = Brushes.White,
                Width = width, TextAlignment = TextAlignment.Center, IsHitTestVisible = false
            };
            Canvas.SetLeft(name, part.From * _hourWidth / 60);
            Canvas.SetTop(name, day * DayHeight + 10);
            _programBlocks.Children.Add(name);
        }
    }

    private void ProgramMenu(TimedProgram p, int day)
    {
        ChooseProgram(p);
        var menu = new ContextMenu();
        var words = new MenuItem { Header = $"{ClockName(p.ClockId)} · {p.Times}", IsEnabled = false };
        var one = new MenuItem { Header = $"Remove on {DayNames[day]} only" };
        one.Click += (_, _) => { Data.Schedule.TakeOff(p, day); ProgramsChanged(null); };
        var all = new MenuItem { Header = $"Remove ({DayTime.Text(p.Days)})" };
        all.Click += (_, _) => { Data.Schedule.Programs.Remove(p); ProgramsChanged(null); };
        menu.Items.Add(words);
        menu.Items.Add(new Separator());
        if (p.Days != DayTime.Flag(day)) menu.Items.Add(one);
        menu.Items.Add(all);
        menu.Open(_weekGrid);
    }

    /// <summary>Saves, and shows the programs as they are now; <paramref name="chosen"/> is the one to go on with.</summary>
    private void ProgramsChanged(TimedProgram? chosen)
    {
        Save();
        RefreshPrograms(chosen);
        DrawPrograms();
    }

    // ---------------------------------------------------------------- painting half and quarter hours

    private void ShowStep()
    {
        foreach (var b in _stepButtons) b.IsChecked = (int)b.Tag! == _step;
        _fine.IsVisible = !(_step == 60);
        _weekNote.Text = "";
        DrawSteps();
    }

    /// <summary>Thin lines at the half hours (and quarter hours) that can be painted.</summary>
    private void DrawSteps()
    {
        _fine.Children.Clear();
        _dragBox = null;
        if (_step == 60) return;
        for (int m = _step; m < DayTime.Day; m += _step)
        {
            if (m % 60 == 0) continue;
            var line = new Rectangle { Width = 1, Height = 7 * DayHeight, Opacity = m % 30 == 0 ? 0.45 : 0.22, IsHitTestVisible = false };
            line.SetResourceReference(Shape.FillProperty, "MutedBrush");
            Canvas.SetLeft(line, m * _hourWidth / 60);
            _fine.Children.Add(line);
        }
    }

    /// <summary>The day and the time (in minutes, at a step of <paramref name="step"/>) under the mouse.</summary>
    private (int Day, int At) FineAt(Point p, int step)
        => (Math.Clamp((int)(p.Y / DayHeight), 0, 6), Math.Clamp((int)(p.X / _hourWidth * 60 / step), 0, DayTime.Day / step - 1) * step);

    private (DayFlags Days, int From, int To) Dragged((int Day, int At) a, (int Day, int At) b)
    {
        var days = DayFlags.None;
        for (int d = Math.Min(a.Day, b.Day); d <= Math.Max(a.Day, b.Day); d++) days |= DayTime.Flag(d);
        return (days, Math.Min(a.At, b.At), Math.Max(a.At, b.At) + _step);
    }

    private void Fine_Down(object? sender, PointerPressedEventArgs e)
    {
        var button = e.GetCurrentPoint(_fine).Properties;
        e.Handled = true;
        if (button.IsRightButtonPressed)
        {
            var (day, at) = FineAt(e.GetPosition(_fine), 1);
            if (PieceAt(day, at) is { Timed: true } s && Data.Schedule.ProgramOf(s, day) is { } p) ProgramMenu(p.Program, p.Day);
        }
        if (!button.IsLeftButtonPressed) return;
        _dragFrom = _dragTo = FineAt(e.GetPosition(_fine), _step);
        e.Pointer.Capture(_fine);
        ShowDrag();
    }

    private void Fine_Move(object? sender, PointerEventArgs e)
    {
        var p = e.GetPosition(_fine);
        if (_dragFrom != null)
        {
            _dragTo = FineAt(p, _step);
            ShowDrag();
            return;
        }
        var (day, at) = FineAt(p, 1);
        var s = PieceAt(day, at);
        _weekNote.Text = Data.Schedule.ProgramOf(s, day) is { } of ? Describe(of.Program)
                       : $"{DayNames[day]} {DayTime.Text(FineAt(p, _step).At)} · {(s.ClockId == null ? "no clock" : ClockName(s.ClockId))}";
    }

    private void ShowDrag()
    {
        if (_dragFrom is not { } a) return;
        var (days, from, to) = Dragged(a, _dragTo);
        if (_dragBox == null)
        {
            _dragBox = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(3), Opacity = 0.85, IsHitTestVisible = false };
            _dragBox.SetResourceReference(Border.BorderBrushProperty, "TextBrush");
            Colour(_dragBox, Data.FindClock(_brush)?.Color);
            _fine.Children.Add(_dragBox);
        }
        Canvas.SetLeft(_dragBox, from * _hourWidth / 60);
        Canvas.SetTop(_dragBox, Math.Min(a.Day, _dragTo.Day) * DayHeight);
        _dragBox.Width = (to - from) * _hourWidth / 60;
        _dragBox.Height = (Math.Abs(a.Day - _dragTo.Day) + 1) * DayHeight;
        _weekNote.Text = $"{(_brush == null ? "Empty" : ClockName(_brush))} · {DayTime.Text(from)} to {DayTime.Text(to)} · {DayTime.Text(days)}";
    }

    private void Fine_Up(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragFrom is not { } a) return;
        var (days, from, to) = Dragged(a, _dragTo);
        EndDrag();
        e.Pointer.Capture(null);
        ProgramsChanged(Data.Schedule.Paint(days, from, to, _brush, onTime: true));
    }

    private void EndDrag()
    {
        _dragFrom = null;
        if (_dragBox != null) _fine.Children.Remove(_dragBox);
        _dragBox = null;
    }

    // ---------------------------------------------------------------- programs at any time

    private Control BuildPrograms()
    {
        _programList = new ListBox { MinHeight = 70, MaxHeight = 120 };
        _programList.SelectionChanged += (_, _) => { if (!_fillingPrograms) { ShowProgram(); DrawPrograms(); } };

        var days = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        _prDays = DayNames.Select(n =>
        {
            var b = CategoryUi.OnToggle(n, true);
            b.Padding = new Thickness(7, 0, 7, 0);
            b.Margin = new Thickness(0, 0, 4, 4);
            days.Children.Add(b);
            return b;
        }).ToArray();
        days.Children.Add(new Border { Width = 6 });
        days.Children.Add(Times(_prFrom = Spaced(Num("8:00", 54), 6), _prTo = Spaced(Num("8:30", 54), 0)));

        var row = new WrapPanel();
        row.Children.Add(Word("use"));
        row.Children.Add(_prClock = Spaced(new ComboBox { MinWidth = 140, DisplayMemberBinding = new Binding(nameof(ComboItem<Guid?>.Text)) }));
        _prOnTime = Spaced(new CheckBox { Content = "Exactly on time", IsChecked = true }, 10);
        ToolTip.SetTip(_prOnTime, OnTimeTip);
        row.Children.Add(_prOnTime);
        var add = Spaced(Ui.Button("Add program", (_, _) => AddProgram(), primary: true), 6);
        _prChange = Spaced(Ui.Button("Change", (_, _) => ChangeProgram()), 6);
        ToolTip.SetTip(_prChange, "Gives the chosen program the days, times and clock written here");
        _prRemove = Spaced(Ui.Button("Remove", (_, _) =>
        {
            if (CurrentProgram is not { } p) return;
            Data.Schedule.Programs.Remove(p);
            ProgramsChanged(null);
        }), 0);
        row.Children.Add(add);
        row.Children.Add(_prChange);
        row.Children.Add(_prRemove);

        var panel = new StackPanel();
        var title = Ui.Caption("Programs at any time", 6);
        if (_inTab) title.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(Info.Beside(title,
            "These win over the hours of the week. A program has its own start and end, to the minute: 8:05 to 8:25, 8:15 to 8:19, 23:30 to 0:45. Choose the days, write the times, choose the clock and press Add program.\n\n" +
            "The hour under it goes on when the program ends, with the next line of its clock. Of two programs at the same time, the one that started last plays; then the other goes on.\n\n" +
            "Exactly on time — " + OnTimeTip + " A program ends when its last song ends; to end it to the minute, let the next program start exactly on time.\n\n" +
            "Click a program in the list or in the week to change it."));
        panel.Children.Add(_programList);
        panel.Children.Add(days);
        panel.Children.Add(row);
        return panel;
    }

    private void FillClocks(ComboBox box, Guid? chosen, bool keep)
    {
        box.Items.Clear();
        box.Items.Add(new ComboItem<Guid?>(null, "(no programming)"));
        foreach (var c in Data.Clocks) box.Items.Add(new ComboItem<Guid?>(c.Id, c.Name));
        box.SelectedItem = keep ? box.Items.Cast<ComboItem<Guid?>>().FirstOrDefault(i => i.Value == chosen) : null;
        if (box.SelectedItem == null) box.SelectedIndex = Math.Min(1, box.Items.Count - 1);
    }

    private static Guid? ClockOf(ComboBox box) => (box.SelectedItem as ComboItem<Guid?>)?.Value;

    private void RefreshPrograms(TimedProgram? chosen = null)
    {
        chosen ??= CurrentProgram;
        _fillingPrograms = true;
        FillClocks(_prClock, ClockOf(_prClock), keep: _prClock.SelectedItem != null);
        _programList.Items.Clear();
        foreach (var p in Data.Schedule.Programs.OrderBy(p => p.From).ThenBy(p => p.End).ThenBy(p => (int)p.Days & -(int)p.Days))
            _programList.Items.Add(new ComboItem<TimedProgram>(p, $"{p.Times}  ·  {DayTime.Text(p.Days)}  →  {ClockName(p.ClockId)}{(p.OnTime || p.ClockId == null ? "" : "  ·  after the song on air")}"));
        _programList.SelectedItem = _programList.Items.Cast<ComboItem<TimedProgram>>().FirstOrDefault(i => i.Value == chosen);
        _fillingPrograms = false;
        ShowProgram();
    }

    private void ChooseProgram(TimedProgram p)
    {
        _programList.SelectedItem = _programList.Items.Cast<ComboItem<TimedProgram>>().FirstOrDefault(i => i.Value == p);
        if (_programList.SelectedItem != null) _programList.ScrollIntoView(_programList.SelectedItem);
    }

    /// <summary>The chosen program in the fields below the list.</summary>
    private void ShowProgram()
    {
        var p = CurrentProgram;
        _prChange.IsEnabled = _prRemove.IsEnabled = p != null;
        if (p == null) return;
        for (int d = 0; d < 7; d++) _prDays[d].IsChecked = p.IsOn(d);
        _prFrom.Text = DayTime.Text(p.From);
        _prTo.Text = DayTime.Text(p.To);
        _prClock.SelectedItem = _prClock.Items.Cast<ComboItem<Guid?>>().FirstOrDefault(i => i.Value == p.ClockId);
        _prOnTime.IsChecked = p.OnTime;
    }

    /// <summary>What is written in the fields; null (and a word about it) when it can't be a program.</summary>
    private TimedProgram? WrittenProgram()
    {
        var days = DayFlags.None;
        for (int d = 0; d < 7; d++) if (_prDays[d].IsChecked == true) days |= DayTime.Flag(d);
        if (days == DayFlags.None) { Ui.Warn(Win, "Choose at least one day."); return null; }
        if (DayTime.Parse(_prFrom.Text) is not (>= 0 and < DayTime.Day and var from) || DayTime.Parse(_prTo.Text) is not { } to) { Ui.Warn(Win, TimeWords); return null; }
        if (to == 0) to = DayTime.Day;
        if (from == to) { Ui.Warn(Win, "The program starts and ends at the same time."); return null; }
        return new TimedProgram { Days = days, From = from, To = to, ClockId = ClockOf(_prClock), OnTime = _prOnTime.IsChecked == true };
    }

    private void AddProgram()
    {
        if (WrittenProgram() is not { } p) return;
        ProgramsChanged(Data.Schedule.Add(p));
        Say($"Added: {Describe(p)}.");
    }

    private void ChangeProgram()
    {
        if (CurrentProgram is not { } old || WrittenProgram() is not { } p) return;
        Data.Schedule.Programs.Remove(old);
        p.Id = old.Id;
        ProgramsChanged(Data.Schedule.Add(p));
        Say($"Changed: {Describe(p)}.");
    }

    // ---------------------------------------------------------------- specific dates

    private Control BuildDates()
    {
        _overrideList = new ListBox { MinHeight = 70, MaxHeight = 120 };
        _ovDate = Spaced(new TextBox { Text = DateTime.Today.ToString("yyyy-MM-dd"), Width = 104 }, 10);
        _ovFrom = Spaced(Num("0:00", 54), 6);
        _ovTo = Spaced(Num("24:00", 54), 0);
        _ovClock = Spaced(new ComboBox { MinWidth = 140, DisplayMemberBinding = new Binding(nameof(ComboItem<Guid?>.Text)) });
        _ovOnTime = Spaced(new CheckBox { Content = "Exactly on time", IsChecked = true }, 10);
        ToolTip.SetTip(_ovOnTime, OnTimeTip);
        var addOv = Spaced(Ui.Button("Add override", (_, _) => AddOverride(), primary: true), 6);
        var delOv = Spaced(Ui.Button("Remove", (_, _) =>
        {
            int i = _overrideList.SelectedIndex;
            if (i < 0 || i >= Data.Schedule.Overrides.Count) return;
            Data.Schedule.Overrides.RemoveAt(i);
            Save();
            RefreshOverrides();
        }), 0);
        var when = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        when.Children.Add(Word("date"));
        when.Children.Add(_ovDate);
        when.Children.Add(Times(_ovFrom, _ovTo));
        var row = new WrapPanel();
        row.Children.Add(Word("use"));
        row.Children.Add(_ovClock);
        row.Children.Add(_ovOnTime);
        row.Children.Add(addOv);
        row.Children.Add(delOv);

        var panel = new StackPanel();
        var dates = Ui.Caption("Specific dates", 6);
        if (_inTab) dates.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(Info.Beside(dates, "These win over the week. On that date this clock plays from one time to the other, whatever the week says. Whole hours (0:00 to 24:00) or any time (8:05 to 8:25)."));
        panel.Children.Add(_overrideList);
        panel.Children.Add(when);
        panel.Children.Add(row);
        return panel;
    }

    private void RefreshOverrides()
    {
        FillClocks(_ovClock, null, keep: false);
        _overrideList.Items.Clear();
        foreach (var o in Data.Schedule.Overrides)
            _overrideList.Items.Add($"{o.Date:yyyy-MM-dd}  {DayTime.Text(o.From)} to {DayTime.Text(o.To)}  →  {ClockName(o.ClockId)}");
    }

    private void AddOverride()
    {
        if (!DateTime.TryParseExact((_ovDate.Text ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        { Ui.Warn(Win, "The date is written yyyy-mm-dd."); return; }
        if (DayTime.Parse(_ovFrom.Text) is not { } from || DayTime.Parse(_ovTo.Text) is not { } to) { Ui.Warn(Win, TimeWords); return; }
        if (to <= from) { Ui.Warn(Win, "The end must be after the start. The day ends at 24:00."); return; }
        Data.Schedule.Overrides.Add(new DateOverride
        {
            Date = date, FromHour = from / 60, FromMinute = from % 60, ToHour = to / 60, ToMinute = to % 60, ClockId = ClockOf(_ovClock), OnTime = _ovOnTime.IsChecked == true
        });
        Save();
        RefreshOverrides();
    }
}
