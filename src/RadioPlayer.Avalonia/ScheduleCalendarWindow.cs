using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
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
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>What the schedule calendar needs of the main window.</summary>
public sealed class ScheduleCalendarHost
{
    public required SchedulerService Scheduler { get; init; }
    public required ScheduleLengths Lengths { get; init; }
    /// <summary>Opens the editor over the calendar: a schedule, or a new one with its day (and time) filled in.</summary>
    public required Action<ScheduledEvent?, SchedulePreset?, Window> Edit { get; init; }
    public required Action<ScheduledEvent> Play { get; init; }
    public required Action<ScheduledEvent> History { get; init; }
    /// <summary>Does a change when the operator lock allows it, and says what was done in the status bar.</summary>
    public required Action<Func<string>> Change { get; init; }
    public bool Month { get; init; }
    public required Action<bool> MonthChanged { get; init; }
}

/// <summary>
/// The schedules on a calendar: a week (the hours down the side, a block for each time, as long as it plays) or a month (the times in
/// short in each day's box). At the left two small months, and the schedules with how many days and times they play. What falls on which
/// day is worked out in the Core (<see cref="ScheduleCalendar"/>); here it is only drawn. A double click makes or edits a schedule.
/// </summary>
public sealed class ScheduleCalendarWindow : Window
{
    private const double HourHeight = 48, HourWidth = 50, LineHeight = 18, SideWidth = 206;
    private static readonly CultureInfo En = CultureInfo.InvariantCulture;
    private static readonly Cursor Hand = new(StandardCursorType.Hand);
    private static readonly string[] DayNames = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };

    private readonly Window _owner;
    private readonly ScheduleCalendarHost _host;
    private readonly TextBlock _title, _count, _note;
    private readonly ToggleButton _weekBtn, _monthBtn;
    private readonly StackPanel _months = new(), _legend = new();
    private readonly ScrollViewer _side, _weekScroll;
    private readonly Grid _weekPart = new(), _weekHead = new(), _monthPart = new(), _cells = new();
    private readonly Canvas _week = new() { Height = 24 * HourHeight, Background = Brushes.Transparent };
    private readonly Border _ghost = new() { IsHitTestVisible = false, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
    private readonly TextBlock _ghostText = new() { FontSize = 11, Margin = new Thickness(5, 2, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(20) }, _soon = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly CancellationTokenSource _closed = new();
    // what is drawn: a day is drawn again only when something in it changed (a time that is over makes its day paler, the other days stay)
    private readonly Canvas[] _days = new Canvas[7];
    private readonly string[] _daySigs = new string[42];
    private readonly Control?[] _boxes = new Control?[42];
    private string _frameSig = "", _sideSig = "";
    private Control? _nowLine;
    private IReadOnlyList<CalendarTime> _items = Array.Empty<CalendarTime>();
    private DateTime _day = DateTime.Today;
    private bool _month, _reading, _readAgain, _scrolled;
    private Guid? _only;
    private string _sig = "", _songsSig = "";

    public ScheduleCalendarWindow(Window owner, ScheduleCalendarHost host)
    {
        _owner = owner;
        _host = host;
        _month = host.Month;
        Title = "Schedule calendar";
        Width = 1280;
        Height = 820;
        MinWidth = 620;
        MinHeight = 480;
        ShowInTaskbar = false;
        Ui.WindowLook(this);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        DarkTitleBar.Apply(this);

        // ---- the top row: the days shown, week or month, a new schedule
        var top = new DockPanel { Margin = new Thickness(0, 0, 34, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(right, Dock.Right);
        _weekBtn = Mode("Week", "The hours of 7 days", false);
        _monthBtn = Mode("Month", "Every day of the month, its times in short", true);
        right.Children.Add(_weekBtn);
        right.Children.Add(_monthBtn);
        var add = Small("New schedule…", "A new schedule for the day shown. Or double-click an empty place of the calendar: its day and time are filled in", () => New(Shown, null));
        add.Margin = new Thickness(10, 0, 0, 0);
        right.Children.Add(add);
        top.Children.Add(right);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(Small("‹", "Earlier (← or Page up)", () => Go(-1), 30));
        left.Children.Add(Small("Today", "This week, or this month", () => Show(DateTime.Today)));
        left.Children.Add(Small("›", "Later (→ or Page down)", () => Go(1), 30));
        _title = Ui.Text("", size: 17, bold: true, wrap: false);
        _title.Margin = new Thickness(8, 0, 10, 0);
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        DockPanel.SetDock(left, Dock.Left);
        top.Children.Add(left);
        top.Children.Add(_title);                               // (the room between the buttons)

        // ---- the second row: how many days and times
        _count = Ui.Text("", size: 12, wrap: false);
        _count.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
        _note = Ui.Text("", size: 12);
        _note.Margin = new Thickness(14, 0, 0, 0);
        _note.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
        var words = new DockPanel { Margin = new Thickness(2, 6, 0, 8) };
        words.Children.Add(_count);
        words.Children.Add(_note);

        // ---- the side: two small months, the schedules
        var side = new StackPanel { Width = SideWidth - 16, HorizontalAlignment = HorizontalAlignment.Left };
        side.Children.Add(_months);
        side.Children.Add(_legend);
        _side = new ScrollViewer { Content = side, Width = SideWidth, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        // ---- the week
        _weekPart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _weekPart.RowDefinitions.Add(new RowDefinition());
        _weekHead.HorizontalAlignment = HorizontalAlignment.Left;
        _weekHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(HourWidth) });
        for (int i = 0; i < 7; i++) _weekHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _weekPart.Children.Add(_weekHead);
        _week.Margin = new Thickness(0, 0, 12, 0);              // (the scroll bar lies over the right edge here)
        _weekScroll = new ScrollViewer { Content = _week, VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(_weekScroll, 1);
        _weekPart.Children.Add(_weekScroll);
        _ghost.SetResourceReference(Border.BorderBrushProperty, "InfoBrush");
        _ghostText.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
        _ghost.Child = _ghostText;
        _ghost.IsVisible = false;
        _week.SizeChanged += (_, _) => DrawWeek();
        OnMouse(_week, null, p => { if (PlaceAt(p) is { } at) New(at.Day, at.Time); }, p => { if (PlaceAt(p) is { } at) PlaceMenu(at.Day, at.Time); });
        OnMove(_week, Ghost);

        // ---- the month
        _monthPart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _monthPart.RowDefinitions.Add(new RowDefinition());
        var names = new Grid();
        for (int i = 0; i < 7; i++)
        {
            names.ColumnDefinitions.Add(new ColumnDefinition());
            _cells.ColumnDefinitions.Add(new ColumnDefinition());
            var n = Ui.Text(DayNames[i], muted: true, size: 12, bold: true);
            n.HorizontalAlignment = HorizontalAlignment.Center;
            n.Margin = new Thickness(0, 0, 0, 4);
            Grid.SetColumn(n, i);
            names.Children.Add(n);
        }
        _monthPart.Children.Add(names);
        Grid.SetRow(_cells, 1);
        _monthPart.Children.Add(_cells);
        _cells.SizeChanged += (_, _) => DrawMonth();

        var body = new Grid();
        body.Children.Add(_weekPart);
        body.Children.Add(_monthPart);
        var root = new DockPanel { Margin = new Thickness(14, 10, 14, 12) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(words, Dock.Top);
        DockPanel.SetDock(_side, Dock.Left);
        root.Children.Add(top);
        root.Children.Add(words);
        root.Children.Add(_side);
        root.Children.Add(body);
        Content = root;
        CornerHelp.Attach(this, WindowHelp.ScheduleCalendar);

        SizeChanged += (_, _) => _side.IsVisible = Bounds.Width >= 860;       // (a narrow window: the days have the room)
        AddHandler(KeyDownEvent, (_, e) => { if (!e.Handled && OnKey(e.Key)) e.Handled = true; }, RoutingStrategies.Tunnel);
        _tick.Tick += (_, _) => { Refresh(); PlaceNowLine(); };
        _soon.Tick += (_, _) => { _soon.Stop(); Refresh(); };
        Action changed = () => Dispatcher.UIThread.Post(() => { _soon.Stop(); _soon.Start(); });
        host.Scheduler.Changed += changed;
        Closed += (_, _) => { host.Scheduler.Changed -= changed; _tick.Stop(); _soon.Stop(); _closed.Cancel(); };
        _tick.Start();
        Refresh();
    }

    /// <summary>Above the player's window, as in WPF (Avalonia gives a window its owner when it is shown).</summary>
    public new void Show()
    {
        if (_owner.IsVisible) base.Show(_owner);
        else base.Show();
    }

    // =================================================================== what is shown

    private DateTime Monday => ScheduleCalendar.MondayOf(_day);
    /// <summary>The day a new schedule is for: today when it is on screen, else the first day shown.</summary>
    private DateTime Shown
    {
        get
        {
            var (from, to) = Counted;
            return DateTime.Today >= from && DateTime.Today < to ? DateTime.Today : from;
        }
    }

    /// <summary>The days that are counted: the week, or the days of the month (its boxes also show some days of the months beside it).</summary>
    private (DateTime From, DateTime To) Counted
    {
        get
        {
            if (!_month) return (Monday, Monday.AddDays(7));
            var first = new DateTime(_day.Year, _day.Month, 1);
            return (first, first.AddMonths(1));
        }
    }

    private void Go(int step) => Show(_month ? new DateTime(_day.Year, _day.Month, 1).AddMonths(step) : _day.AddDays(7 * step));

    private void Show(DateTime day, bool? month = null)
    {
        _day = day.Date;
        if (month is { } m && m != _month)
        {
            _month = m;
            _host.MonthChanged(m);
        }
        Refresh();
    }

    /// <summary>Another schedule was chosen at the side: only this one is shown (null: all of them).</summary>
    private void Only(Guid? id)
    {
        _only = id;
        Refresh();
    }

    private bool OnKey(Key key)
    {
        switch (key)
        {
            case Key.Escape: Close(); return true;
            case Key.Left or Key.PageUp: Go(-1); return true;
            case Key.Right or Key.PageDown: Go(1); return true;
            default: return false;
        }
    }

    /// <summary>Draws again when something is not as it was (the Scheduler says "changed" every few seconds).</summary>
    private void Refresh()
    {
        ReadLengths();
        var now = DateTime.Now;
        var events = _host.Scheduler.Events.ToList();
        if (_only is { } gone && events.All(e => e.Id != gone)) _only = null;
        var weeks = ScheduleCalendar.WeeksOf(_day);
        var (from, to) = _month ? (weeks[0], weeks[^1].AddDays(7)) : (Monday, Monday.AddDays(7));
        var all = ScheduleCalendar.Items(events, from, to, _host.Lengths.Of);

        var sig = new StringBuilder($"{_month} {from:d} {now:d} {_only} {_host.Scheduler.On} ");
        foreach (var e in events) sig.Append(e.Id).Append(e.Enabled).Append(e.Name).Append(e.WhenText).Append(e.WhatText).Append(e.Source);
        foreach (var i in all) sig.Append(i.Key).Append(i.Skipped);
        string side = sig.ToString();
        foreach (var i in all) sig.Append(i.Length.Ticks).Append(i.About).Append(i.IsOver(now));
        string s = sig.ToString();
        if (s == _sig) return;
        _sig = s;

        _items = _only is { } only ? all.Where(i => i.Event.Id == only).ToList() : all;
        string? one = events.FirstOrDefault(e => e.Id == _only) is { } o ? NameOf(o) : null;
        _title.Text = _month ? ScheduleCalendar.MonthTitle(_day) : ScheduleCalendar.WeekTitle(Monday);
        _count.Text = events.Count == 0 ? "" : ScheduleCalendar.CountWords(ScheduleCalendar.Count(_items, Counted.From, Counted.To), one, _month ? "month" : "week");
        int off = events.Count(e => !e.Enabled);
        _note.Text = !_host.Scheduler.On ? "The Scheduler is off: nothing plays until it is on again"
            : events.Count == 0 ? "No schedules yet: double-click a day to make one"
            : off > 0 ? $"{off} schedule{(off == 1 ? " is" : "s are")} off, not shown" : "";
        _weekBtn.IsChecked = !_month;
        _monthBtn.IsChecked = _month;
        _weekPart.IsVisible = !(_month);
        _monthPart.IsVisible = _month;
        if (side != _sideSig)
        {
            _sideSig = side;
            DrawSide(events, all);
        }
        if (_month) DrawMonth(); else DrawWeek();
    }

    /// <summary>The songs' lengths are read away from the window: the blocks get their real height a moment later.</summary>
    private async void ReadLengths()
    {
        var songs = _host.Scheduler.Events.Where(e => e.Source == ScheduleSource.Songs).SelectMany(e => e.Songs).Select(s => s.Copy()).ToList();
        string sig = string.Join("\n", songs.Select(s => $"{s.Path}|{s.Turn?.PerRun}|{s.Turn?.Limit}|{s.Turn?.Minutes}|{(s.Turn?.Rot is { } r ? string.Join("|", r.Next) : "")}"));
        if (sig == _songsSig) return;
        if (_reading) { _readAgain = true; return; }
        _songsSig = sig;
        _reading = true;
        bool changed = false;
        try { changed = await Task.Run(() => _host.Lengths.Read(songs, _closed.Token)); }
        catch { /* (the lengths stay as they are) */ }
        _reading = false;
        if (_closed.IsCancellationRequested) return;
        if (_readAgain) { _readAgain = false; ReadLengths(); }
        if (changed) Refresh();
    }

    private string ColourOf(ScheduledEvent ev) => ScheduleCalendar.ColourOf(_host.Scheduler.Events.IndexOf(ev));
    private static string NameOf(ScheduledEvent ev) => string.IsNullOrWhiteSpace(ev.Name) ? "Schedule" : ev.Name;
    private static string NameOf(CalendarTime i) => (i.Event.Source == ScheduleSource.Stop ? "■ " : "") + i.Name;

    // =================================================================== the side

    private void DrawSide(List<ScheduledEvent> events, IReadOnlyList<CalendarTime> all)
    {
        _months.Children.Clear();
        var first = new DateTime(_day.Year, _day.Month, 1);
        _months.Children.Add(SmallMonth(first, events));
        _months.Children.Add(SmallMonth(first.AddMonths(1), events));

        _legend.Children.Clear();
        if (events.Count == 0) return;
        _legend.Children.Add(Ui.Caption(_month ? "Schedules this month" : "Schedules this week", topMargin: 6));
        var (from, to) = Counted;
        string Words(CalendarCount n) => n.Times == 0 ? (n.Skipped > 0 ? $"{n.Skipped} skipped" : "none")
            : $"{n.Days} day{(n.Days == 1 ? "" : "s")} · {n.Times} time{(n.Times == 1 ? "" : "s")}{(n.Skipped > 0 ? $" · {n.Skipped} skipped" : "")}";
        if (events.Count > 1)
            _legend.Children.Add(LegendRow(null, "All schedules", Words(ScheduleCalendar.Count(all, from, to)), "All the schedules together", _only == null, null));
        // the schedules that play in these days (a station can have a schedule for every date), then those that are off
        var counts = all.GroupBy(i => i.Event.Id).ToDictionary(g => g.Key, g => ScheduleCalendar.Count(g, from, to));
        int others = 0;
        // ("Mon 21 · 07:00": a schedule that plays once here says when)
        string When(ScheduledEvent ev, CalendarCount n) => n.Times == 1 && all.FirstOrDefault(i => i.Event.Id == ev.Id && !i.Skipped && i.At >= from && i.At < to) is { } once
            ? $"{once.At.ToString("ddd d", En)} · {once.Label}{(n.Skipped > 0 ? $" · {n.Skipped} skipped" : "")}" : Words(n);
        foreach (var ev in events.OrderBy(e => !e.Enabled))
        {
            bool here = counts.TryGetValue(ev.Id, out var n) && n.Times + n.Skipped > 0;
            if (!here && ev.Enabled && _only != ev.Id) { others++; continue; }
            _legend.Children.Add(LegendRow(ColourOf(ev), NameOf(ev), !ev.Enabled ? "off" : here ? When(ev, n!) : "none",
                                           $"{ev.WhenText}\n{ev.WhatText}\n\nClick: only this one is shown. Double click: change it.", _only == ev.Id, ev));
        }
        if (others > 0)
        {
            var more = Ui.Text($"{others} more not in this {(_month ? "month" : "week")}", muted: true, size: 11.5);
            more.Margin = new Thickness(5, 4, 0, 6);
            _legend.Children.Add(more);
        }
    }

    private Control LegendRow(string? colour, string name, string words, string tip, bool chosen, ScheduledEvent? ev)
    {
        var text = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        text.Children.Add(new TextBlock { Text = name, FontSize = 12.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var sub = new TextBlock { Text = words, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
        sub.SetResourceReference(TextBlock.ForegroundProperty, ev is { Enabled: false } ? "MutedBrush" : "InfoBrush");
        text.Children.Add(sub);
        var mark = new Border { Width = 5, CornerRadius = new CornerRadius(2) };
        if (colour != null) mark.Background = Hex(colour);
        DockPanel.SetDock(mark, Dock.Left);
        var line = new DockPanel();
        line.Children.Add(mark);
        line.Children.Add(text);
        var row = new Border { Child = line, Padding = new Thickness(5, 3, 5, 4), Margin = new Thickness(0, 0, 0, 2), CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, Cursor = Hand };
        if (chosen) row.SetResourceReference(Border.BackgroundProperty, "SelectedRowBrush");
        if (ev is { Enabled: false }) row.Opacity = 0.7;
        Tip(row, tip);
        AutomationProperties.SetName(row, $"{name}: {words}");
        OnMouse(row, () => Only(chosen ? null : ev?.Id), ev == null ? null : _ => { Only(ev.Id); _host.Edit(ev, null, this); }, ev == null ? null : _ => ScheduleMenu(ev));
        return row;
    }

    /// <summary>A small month: the days on which something plays are bright; a click shows that week.</summary>
    private Control SmallMonth(DateTime month, List<ScheduledEvent> events)
    {
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var head = Ui.Text(ScheduleCalendar.MonthTitle(month), size: 12, bold: true);
        head.HorizontalAlignment = HorizontalAlignment.Center;
        head.Margin = new Thickness(0, 0, 0, 3);
        head.Cursor = Hand;
        Tip(head, "Show this month");
        OnMouse(head, () => Show(month, true), null, null);
        box.Children.Add(head);
        var grid = new UniformGrid { Columns = 7 };
        foreach (var n in DayNames)
        {
            var t = Ui.Text(n[..1], muted: true, size: 11);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            grid.Children.Add(t);
        }
        foreach (var monday in ScheduleCalendar.WeeksOf(month))
            for (int i = 0; i < 7; i++)
            {
                var day = monday.AddDays(i);
                if (day.Month != month.Month) { grid.Children.Add(new Border()); continue; }
                bool plays = events.Any(e => e.Enabled && e.Times.Count > 0 && (_only == null || e.Id == _only) && e.PlaysOn(day)), today = day == DateTime.Today;
                var t = new TextBlock { Text = day.Day.ToString(En), FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, FontWeight = plays || today ? FontWeight.Bold : FontWeight.Normal };
                t.SetResourceReference(TextBlock.ForegroundProperty, today ? "BgBrush" : plays ? "TextBrush" : "MutedBrush");
                if (!plays && !today) t.Opacity = 0.7;
                var cell = new Border { Child = t, Padding = new Thickness(0, 2, 0, 2), Margin = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, Cursor = Hand };
                if (today) cell.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
                else if (!_month && monday == Monday) cell.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
                Tip(cell, day.ToString("dddd d MMMM", En) + ": show its week");
                OnMouse(cell, () => Show(day, false), null, null);
                grid.Children.Add(cell);
            }
        box.Children.Add(grid);
        return box;
    }

    // =================================================================== the week

    private void DrawWeek()
    {
        double w = _week.Bounds.Width;
        if (_month || w < HourWidth + 70) return;
        double dayWidth = (w - HourWidth) / 7;
        var now = DateTime.Now;
        DrawFrame(w, dayWidth, now);

        double least = LineHeight / HourHeight * 60;
        for (int i = 0; i < 7; i++)
        {
            var day = Monday.AddDays(i);
            var blocks = ScheduleCalendar.Blocks(_items, day, least);
            string sig = $"{day:d} {dayWidth} {string.Concat(blocks.Select(b => SigOf(b.Item, now) + b.From + b.To + b.Column + b.Columns + b.Span))}";
            if (sig == _daySigs[i]) continue;
            _daySigs[i] = sig;
            _days[i].Children.Clear();
            foreach (var b in blocks)
            {
                double part = (dayWidth - 5) / b.Columns, width = part * b.Span - 1, height = (b.To - b.From) / 60 * HourHeight - 1;
                Put(_days[i], Block(b, width, height, now), 2 + b.Column * part, b.From / 60 * HourHeight + 0.5, width, height);
            }
        }
        PlaceNowLine();

        if (_scrolled) return;
        // the first time: from a little before now, or before the first time of the week
        _scrolled = true;
        double hour = now.Date >= Monday && now.Date < Monday.AddDays(7) ? now.TimeOfDay.TotalHours - 2 : _items.Count > 0 ? _items.Min(x => x.At.TimeOfDay).TotalHours - 0.5 : 6;
        Later(() => _weekScroll.Offset = new Vector(0, Math.Max(0, hour * HourHeight)));
    }

    private string SigOf(CalendarTime i, DateTime now)
        => $"{i.Event.Id}{i.Key}{i.Skipped}{i.Length.Ticks}{i.About}{i.IsOver(now)}{i.Name}{i.Event.WhenText}{i.Event.WhatText}{ColourOf(i.Event)}\n";

    /// <summary>The heads of the days, the hours and their lines, today's column, and an empty layer for the blocks of each day.</summary>
    private void DrawFrame(double w, double dayWidth, DateTime now)
    {
        string sig = $"week {Monday:d} {now:d} {w}";
        if (sig == _frameSig) return;
        _frameSig = sig;
        Array.Clear(_daySigs);

        _weekHead.Width = w;
        _weekHead.Children.Clear();
        for (int i = 0; i < 7; i++)
        {
            var day = Monday.AddDays(i);
            bool today = day == now.Date;
            var t = new TextBlock { Text = $"{DayNames[i]} {day.Day}", FontSize = 13, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, today ? "BgBrush" : "TextBrush");
            var head = new Border { Child = t, Padding = new Thickness(0, 4, 0, 4), Margin = new Thickness(1, 0, 1, 3), CornerRadius = new CornerRadius(5) };
            head.SetResourceReference(Border.BackgroundProperty, today ? "AccentBrush" : "Panel2Brush");
            Grid.SetColumn(head, i + 1);
            _weekHead.Children.Add(head);
        }

        _week.Children.Clear();
        if (now.Date >= Monday && now.Date < Monday.AddDays(7))
        {
            var column = new Border { Opacity = 0.09, IsHitTestVisible = false };
            column.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            Put(_week, column, HourWidth + (now.Date - Monday).Days * dayWidth, 0, dayWidth, _week.Height);
        }
        for (int h = 0; h < 24; h++)
        {
            if (h > 0) Line(HourWidth - 6, h * HourHeight, w - HourWidth + 6, 1, 0.8);
            Line(HourWidth, (h + 0.5) * HourHeight, w - HourWidth, 1, 0.3);
            var label = new TextBlock { Text = $"{h:00}:00", FontSize = 11.5, TextAlignment = TextAlignment.Right, IsHitTestVisible = false };
            label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Put(_week, label, 0, h == 0 ? 0 : h * HourHeight - 8, HourWidth - 10, 16);
        }
        for (int i = 0; i <= 7; i++) Line(HourWidth + i * dayWidth - (i == 7 ? 1 : 0), 0, 1, _week.Height, 0.8);
        for (int i = 0; i < 7; i++) Put(_week, _days[i] = new Canvas(), HourWidth + i * dayWidth, 0, dayWidth, _week.Height);
        _ghost.IsVisible = false;
        _week.Children.Add(_ghost);
        _nowLine = null;
    }

    private void Line(double x, double y, double width, double height, double strong)
    {
        var line = new Border { Opacity = strong, IsHitTestVisible = false };
        line.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
        Put(_week, line, x, y, width, height);
    }

    private static void Put(Canvas on, Control el, double x, double y, double width, double height)
    {
        el.Width = Math.Max(1, width);
        el.Height = Math.Max(1, height);
        Canvas.SetLeft(el, x);
        Canvas.SetTop(el, y);
        on.Children.Add(el);
    }

    private Control Block(CalendarBlock b, double width, double height, DateTime now)
    {
        var i = b.Item;
        bool over = i.IsOver(now);
        TextBlock Words(string text, double size, bool bold = false, int lines = 1)
        {
            var t = new TextBlock { Text = text, FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Brushes.White };
            if (lines > 1) (t.TextWrapping, t.MaxLines) = (TextWrapping.Wrap, lines);
            if (i.Skipped || over) t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            if (i.Skipped) t.TextDecorations = TextDecorations.Strikethrough;
            return t;
        }
        string name = NameOf(i) + (b.Continues ? " (since yesterday)" : "") + (i.Repeats ? "  ↻" : "");
        var text = new StackPanel { Margin = new Thickness(5, 0, 2, 0) };
        if (height < 32) text.Children.Add(Words(width < 84 || b.Continues ? name : $"{i.Label}  {name}", 11.5, bold: true));
        else
        {
            // (a narrow block: its name in more lines, and only its times)
            bool wide = width >= 150;
            text.Children.Add(Words(name, 12, bold: true, wide ? 1 : (int)((height - 16) / 16)));
            text.Children.Add(Words(width < 78 ? i.Label : i.TimesText + (wide && i.LengthText.Length > 0 ? $" ({i.LengthText})" : ""), 11.5));
            if (wide && height >= 48 && i.Event.WhatText.Length > 0) text.Children.Add(Words(i.Event.WhatText, 11.5));
        }
        var block = new Border { Child = text, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), BorderBrush = Hex(ColourOf(i.Event), over), Cursor = Hand, ClipToBounds = true };
        if (i.Skipped) block.SetResourceReference(Border.BackgroundProperty, "Panel2Brush");
        else block.Background = Hex(ColourOf(i.Event), over);
        Tip(block, TipOf(i));
        AutomationProperties.SetName(block, $"{i.Name}, {i.At.ToString("dddd d MMMM", En)}, {i.TimesText}");
        OnMouse(block, () => { }, _ => _host.Edit(i.Event, null, this), _ => ItemMenu(i));
        return block;
    }

    private static string TipOf(CalendarTime i)
        => $"{i.Name}\n{i.At.ToString("dddd d MMMM", En)}, {i.TimesText}{(i.LengthText.Length > 0 ? $" ({i.LengthText})" : "")}{(i.Skipped ? "\nSkipped: it does not play this time" : "")}\n\n{i.Event.WhenText}\n{i.Event.WhatText}\n\nDouble click: change it. Right click: play now, skip…";

    /// <summary>The line of the time now, over today.</summary>
    private void PlaceNowLine()
    {
        if (_month || _week.Bounds.Width <= 0) return;
        if (_nowLine != null) _week.Children.Remove(_nowLine);
        _nowLine = null;
        var now = DateTime.Now;
        int day = (now.Date - Monday).Days;
        if (day is < 0 or > 6) return;
        double dayWidth = (_week.Bounds.Width - HourWidth) / 7;
        var line = new Border { IsHitTestVisible = false, CornerRadius = new CornerRadius(1) };
        line.SetResourceReference(Border.BackgroundProperty, "DangerBrush");
        Put(_week, line, HourWidth + day * dayWidth, now.TimeOfDay.TotalHours * HourHeight - 1, dayWidth, 2);
        _nowLine = line;
    }

    /// <summary>The day and the half hour at a place of the week.</summary>
    private (DateTime Day, TimeSpan Time)? PlaceAt(Point p)
    {
        double dayWidth = (_week.Bounds.Width - HourWidth) / 7;
        int day = (int)Math.Floor((p.X - HourWidth) / dayWidth), half = (int)Math.Floor(p.Y / (HourHeight / 2));
        return day is < 0 or > 6 || half is < 0 or > 47 ? null : (Monday.AddDays(day), TimeSpan.FromMinutes(half * 30));
    }

    /// <summary>Under the mouse on an empty place: the half hour a double click makes a schedule for (null: the mouse is not there).</summary>
    private void Ghost(Point? p)
    {
        if (p is not { } at || PlaceAt(at) is not { } place) { _ghost.IsVisible = false; return; }
        double dayWidth = (_week.Bounds.Width - HourWidth) / 7;
        _ghost.Width = dayWidth - 5;
        _ghost.Height = HourHeight / 2 - 1;
        Canvas.SetLeft(_ghost, HourWidth + (place.Day - Monday).Days * dayWidth + 2);
        Canvas.SetTop(_ghost, place.Time.TotalHours * HourHeight + 0.5);
        _ghostText.Text = $"+ {ScheduledEvent.Clock(place.Time)}  double-click";
        _ghost.IsVisible = true;
    }

    // =================================================================== the month

    private void DrawMonth()
    {
        if (!_month || _cells.Bounds.Height <= 0) return;
        var weeks = ScheduleCalendar.WeeksOf(_day);
        var now = DateTime.Now;
        int room = Math.Max(1, (int)((_cells.Bounds.Height / weeks.Count - 32) / LineHeight));
        string frame = $"month {weeks[0]:d} {now:d} {room} {NarrowDays}";
        if (frame != _frameSig)
        {
            _frameSig = frame;
            Array.Clear(_daySigs);
            Array.Clear(_boxes);
            _cells.Children.Clear();
            _cells.RowDefinitions.Clear();
            foreach (var _ in weeks) _cells.RowDefinitions.Add(new RowDefinition());
        }
        for (int n = 0; n < weeks.Count * 7; n++)
        {
            var day = weeks[n / 7].AddDays(n % 7);
            var lines = ScheduleCalendar.Lines(_items, day);
            string sig = $"{day:d} {string.Concat(lines.Select(l => $"{string.Concat(l.Items.Select(i => i.Skipped ? i.Key : ""))}{l.When}{l.IsOver(now)}{SigOf(l.Items[0], l.Items[0].At)}"))}";
            if (sig == _daySigs[n]) continue;
            _daySigs[n] = sig;
            if (_boxes[n] is { } old) _cells.Children.Remove(old);
            var box = _boxes[n] = DayBox(day, lines, room, now);
            Grid.SetRow(box, n / 7);
            Grid.SetColumn(box, n % 7);
            _cells.Children.Add(box);
        }
    }

    /// <summary>So narrow that a line has no room for its ↻ (its name needs it).</summary>
    private bool NarrowDays => _cells.Bounds.Width / 7 < 125;

    private Control DayBox(DateTime day, IReadOnlyList<CalendarLine> lines, int room, DateTime now)
    {
        bool today = day == now.Date, mine = day.Month == _day.Month;
        var number = new TextBlock { Text = day.Day == 1 ? day.ToString("d MMM", En) : day.Day.ToString(En), FontSize = 12.5, FontWeight = FontWeight.SemiBold };
        number.SetResourceReference(TextBlock.ForegroundProperty, today ? "BgBrush" : "TextBrush");
        var pill = new Border { Child = number, Padding = new Thickness(6, 0, 6, 1), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left, Cursor = Hand };
        if (today) pill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        Tip(pill, day.ToString("dddd d MMMM", En) + ": show its week");
        OnMouse(pill, () => Show(day, false), null, null);
        var plus = new TextBlock { Text = "+", FontSize = 14, FontWeight = FontWeight.Bold, Margin = new Thickness(6, -3, 5, 0), Cursor = Hand, Opacity = 0, Background = Brushes.Transparent };
        plus.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
        Tip(plus, "A new schedule for " + day.ToString("dddd d MMMM", En));
        OnMouse(plus, () => Later(() => New(day, null)), null, null);
        DockPanel.SetDock(plus, Dock.Right);
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        top.Children.Add(plus);
        top.Children.Add(pill);

        var list = new StackPanel();
        list.Children.Add(top);
        int show = lines.Count <= room ? lines.Count : room - 1;
        foreach (var l in lines.Take(show)) list.Children.Add(DayLine(l, now));
        if (lines.Count > show)
        {
            var more = new TextBlock { Text = $"+{lines.Count - show} more", FontSize = 11.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(9, 1, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Cursor = Hand };
            more.SetResourceReference(TextBlock.ForegroundProperty, "InfoBrush");
            Tip(more, string.Join("\n", lines.Skip(show).Select(l => $"{l.When}  {l.Name}")) + "\n\nClick: show its week");
            OnMouse(more, () => Show(day, false), null, null);
            list.Children.Add(more);
        }
        var box = new Border { Child = list, Padding = new Thickness(3, 3, 3, 0), Margin = new Thickness(0, 0, 3, 3), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(today ? 2 : 1), ClipToBounds = true };
        box.SetResourceReference(Border.BorderBrushProperty, today ? "AccentBrush" : "BorderBrush");
        box.SetResourceReference(Border.BackgroundProperty, mine ? "Panel2Brush" : "BgBrush");
        if (!mine) list.Opacity = 0.7;
        OnMouse(box, null, _ => New(day, null), _ => PlaceMenu(day, null));
        OnMove(box, p => plus.Opacity = p != null ? 1 : 0);
        return box;
    }

    /// <summary>"07:00  Name  ↻" with the schedule's colour before it (over, or skipped: in the quieter colour).</summary>
    private Control DayLine(CalendarLine l, DateTime now)
    {
        var line = new DockPanel { Height = LineHeight, Background = Brushes.Transparent, Cursor = Hand };
        bool quiet = l.Skipped || l.IsOver(now);
        var mark = new Border { Width = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(1, 2, 5, 2), Background = Hex(ColourOf(l.Event), l.IsOver(now)) };
        DockPanel.SetDock(mark, Dock.Left);
        line.Children.Add(mark);
        if (l.Repeats && !NarrowDays)
        {
            var again = new TextBlock { Text = "↻", FontSize = 11, Margin = new Thickness(3, 1, 2, 0) };
            again.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            DockPanel.SetDock(again, Dock.Right);
            line.Children.Add(again);
        }
        var when = new TextBlock { Text = l.When, FontSize = 11.5, Margin = new Thickness(0, 1, 5, 0) };
        when.SetResourceReference(TextBlock.ForegroundProperty, quiet ? "MutedBrush" : "InfoBrush");
        DockPanel.SetDock(when, Dock.Left);
        line.Children.Add(when);
        var name = new TextBlock { Text = NameOf(l.Items[0]), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
        name.SetResourceReference(TextBlock.ForegroundProperty, quiet ? "MutedBrush" : "TextBrush");
        if (l.Skipped) name.TextDecorations = when.TextDecorations = TextDecorations.Strikethrough;
        line.Children.Add(name);
        int skipped = l.Items.Count(i => i.Skipped);
        Tip(line, l.Items.Count == 1 ? TipOf(l.Items[0])
            : $"{l.Name}\n{l.Items[0].At.ToString("dddd d MMMM", En)}, {l.Items.Count} times:\n{string.Join(" · ", l.Items.Select(i => i.Label + (i.Skipped ? " (skipped)" : "")))}\n\n{l.Event.WhatText}{(skipped > 0 ? $"\n{skipped} skipped" : "")}\n\nDouble click: change it. Right click: play now, skip…");
        AutomationProperties.SetName(line, $"{l.Name}, {l.Items[0].At.ToString("dddd d MMMM", En)}, {l.When}");
        OnMouse(line, () => { }, _ => _host.Edit(l.Event, null, this), _ => { if (l.Items.Count == 1) ItemMenu(l.Items[0]); else DayMenu(l); });
        return line;
    }

    // =================================================================== what can be done

    private void New(DateTime day, TimeSpan? at) => _host.Edit(null, new SchedulePreset(day, at), this);

    private void PlaceMenu(DateTime day, TimeSpan? at) => OpenMenu(day.ToString("dddd d MMMM", En),
        (at is { } t ? $"New schedule at {ScheduledEvent.Clock(t)}…" : "New schedule…", () => New(day, at)),
        (_month ? "Show this week" : "Show this month", () => Show(day, !_month)));

    private void ItemMenu(CalendarTime i)
    {
        var list = Basic(i.Event);
        if (i.At > DateTime.Now)
        {
            list.Add(("", null));
            if (i.Skipped) list.Add(($"Play it after all ({i.Label})", () => _host.Change(() => _host.Scheduler.Unskip(i.Event, i.Key))));
            else list.Add(($"Skip this time ({i.Label} only)", () => _host.Change(() => _host.Scheduler.Skip(i.Event, i.Key))));
            if (!i.Skipped && i.Event.Times.Count > 1) list.Add(("Skip this day (all its times)", () => _host.Change(() => _host.Scheduler.Skip(i.Event, i.Key, wholeDay: true))));
        }
        OpenMenu($"{i.Name} · {i.At.ToString("ddd d MMMM", En)}, {i.Label}", list.ToArray());
    }

    /// <summary>A line of the month that stands for many times of the day.</summary>
    private void DayMenu(CalendarLine l)
    {
        var list = Basic(l.Event);
        var ahead = l.Items.Where(i => i.At > DateTime.Now).ToList();
        if (ahead.Count > 0) list.Add(("", null));
        if (ahead.Any(i => !i.Skipped)) list.Add(("Skip this day (all its times)", () => _host.Change(() => _host.Scheduler.Skip(l.Event, ahead[0].Key, wholeDay: true))));
        if (ahead.Any(i => i.Skipped)) list.Add(("Play the skipped times after all", () => _host.Change(() => { foreach (var i in ahead.Where(i => i.Skipped)) _host.Scheduler.Unskip(l.Event, i.Key); return $"“{l.Name}” plays again on {l.Items[0].At.ToString("ddd d MMMM", En)}"; })));
        OpenMenu($"{l.Name} · {l.Items[0].At.ToString("ddd d MMMM", En)}", list.ToArray());
    }

    private void ScheduleMenu(ScheduledEvent ev) => OpenMenu(NameOf(ev), Basic(ev).ToArray());

    private List<(string, Action?)> Basic(ScheduledEvent ev) => new()
    {
        ("Edit…", () => _host.Edit(ev, null, this)),
        ("Play now", () => _host.Play(ev)),
        ("History…", () => _host.History(ev)),
        _only == ev.Id ? ("Show all schedules", () => Only(null)) : ($"Show only “{NameOf(ev)}”", () => Only(ev.Id)),
    };

    // =================================================================== parts

    private ToggleButton Mode(string text, string tip, bool month)
    {
        var b = new ToggleButton { Content = text, Theme = Ui.Theme("ModeToggle"), Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 4, 0) };
        Tip(b, tip);
        b.Click += (_, _) => { Show(_day, month); _weekBtn.IsChecked = !_month; _monthBtn.IsChecked = _month; };
        return b;
    }

    private static Button Small(string text, string tip, Action click, double width = double.NaN)
    {
        var b = new Button { Content = text, Theme = Ui.Theme("SmallButton"), Margin = new Thickness(0, 0, 4, 0), Width = width, VerticalAlignment = VerticalAlignment.Center };
        Tip(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A schedule's colour; <paramref name="pale"/>: over, so that the theme's own letters are easy to read on it.</summary>
    private static Brush Hex(string colour, bool pale = false)
    {
        var c = Color.Parse(colour);
        return new SolidColorBrush(Color.FromArgb((byte)(pale ? 80 : 255), c.R, c.G, c.B));
    }

    private static void Tip(Control el, string text)
        => ToolTip.SetTip(el, new TextBlock { Text = text, MaxWidth = 380, TextWrapping = TextWrapping.Wrap });

    private static void Later(Action act) => Dispatcher.UIThread.Post(act, DispatcherPriority.Background);

    /// <summary>A click, a double click and the right button on a part (each stays with it: the day under it doesn't get it).</summary>
    private void OnMouse(Control el, Action? once, Action<Point>? twice, Action<Point>? right)
    {
        if (once != null || twice != null)
            el.PointerPressed += (_, e) =>
            {
                var p = e.GetPosition(el);
                if (!e.GetCurrentPoint(el).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                if (e.ClickCount == 2 && twice != null) Later(() => twice(p));
                else if (e.ClickCount == 1) once?.Invoke();
            };
        if (right != null)
            el.ContextRequested += (_, e) => { e.Handled = true; right(e.TryGetPosition(el, out var p) ? p : default); };
    }

    /// <summary>Where the mouse is over a part itself, not over something in it that has its own click (null: it left).</summary>
    private static void OnMove(Control el, Action<Point?> move)
    {
        el.PointerMoved += (_, e) => move(el is not Canvas || ReferenceEquals(e.Source, el) ? e.GetPosition(el) : null);
        el.PointerExited += (_, _) => move(null);
    }

    private void OpenMenu(string title, params (string Text, Action? Do)[] entries)
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = title.Replace("_", "__"), IsEnabled = false });
        menu.Items.Add(new Separator());
        foreach (var (text, act) in entries)
        {
            if (act == null) { menu.Items.Add(new Separator()); continue; }
            var item = new MenuItem { Header = text.Replace("_", "__") };
            item.Click += (_, _) => Later(act);
            menu.Items.Add(item);
        }
        menu.Open(this);
    }
}
