using RadioPlayer.Controls;
using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using RadioPlayer.Core.YouTube;

namespace RadioPlayer;

/// <summary>
/// The Scheduler (BK Audio Player's): the list of schedules (a row opens into plain words), "Playing scheduled … Stop", Scheduler on / off,
/// the editor, "Coming up — next hour" above the playlist (with Skip), the schedule log (History) and Settings › Scheduler.
/// What plays is SchedulerService (the times) and ScheduleRunner (the songs) in the Core. (WPF's MainWindow.Scheduler.cs, line for line.)
/// </summary>
public partial class MainWindow
{
    private const string SchedLockMessage = "Changing the Scheduler is locked. Type the PIN to open it.";
    private readonly DispatcherTimer _schedClock = new() { Interval = TimeSpan.FromSeconds(1) };
    private Dictionary<string, string> _schedEditorKeys = new();
    private string _comingUpSig = "";
    private ScheduleCalendarWindow? _schedCalendar;
    private ScheduleLengths? _schedLengths;
    private Window? _schedHistoryWin;
    private TextBox _shFind = null!;
    private ListBox _shList = null!;
    private TextBlock _shCount = null!;
    private List<ScheduleLog.Line> _shLines = new();
    private readonly DispatcherTimer _shSoon = new() { Interval = TimeSpan.FromMilliseconds(300) };

    private sealed record HistoryRow(string Text, bool Head, bool Dim);

    private void InitScheduler()
    {
        _scheduler.On = _settings.SchedulerOn;
        _scheduler.Due += f =>
        {
            _log.LogSystem($"Schedule: {f.Event.Name} ({f.Label})");
            _runner.Run(f);
        };
        _scheduler.Message += m => Dispatcher.UIThread.Post(() => SetStatus(m));
        _scheduler.Changed += () => Dispatcher.UIThread.Post(SchedUi);
        _scheduler.Log.Written += () => Dispatcher.UIThread.Post(() => { if (_schedHistoryWin != null) { _shSoon.Stop(); _shSoon.Start(); } });
        _runner.Message += m => Dispatcher.UIThread.Post(() => { SetStatus(m); RefreshLog(); });
        _runner.StateChanged += () => Dispatcher.UIThread.Post(SchedNowUi);
        _shSoon.Tick += (_, _) => { _shSoon.Stop(); SchedHistoryFill(); };
        _schedEditorKeys = EventEditorWindow.ShowHideOptions.ToDictionary(o => o, o => _vis.AddExtra("Schedule editor", o));
        // a row that is off (or a date gone by) is greyed (WPF: a DataTrigger on Enabled / IsDone)
        GridRowStyler.Attach(ScheduleGrid, o => o is ScheduledEvent { Enabled: false } or ScheduledEvent { IsDone: true } ? new[] { "off" } : Array.Empty<string>());
        _schedClock.Tick += (_, _) => SchedClockTick();
        _schedClock.Start();
        SchedUi();
        SchedNowUi();
    }

    private bool SchedOk() => OpOk(OperatorArea.Scheduler, SchedLockMessage);       // (the operator lock)

    private static ScheduledEvent? EventOf(object? sender) => (sender as StyledElement)?.DataContext as ScheduledEvent;

    private static string NameOf(ScheduledEvent ev) => string.IsNullOrWhiteSpace(ev.Name) ? "Schedule" : ev.Name;

    // =================================================================== the list

    private void ScheduleAdd_Click(object? sender, RoutedEventArgs e) => EditSchedule(null);

    private void ScheduleEdit_Click(object? sender, RoutedEventArgs e)
    {
        if (ScheduleGrid.SelectedItem is ScheduledEvent ev) EditSchedule(ev);
        else SetStatus("Choose a schedule in the list first");
    }

    private void Schedule_DoubleClick(object? sender, TappedEventArgs e)
    {
        if (IsInButton(e.Source)) return;       // (its tick, ▸ and buttons)
        if (FindAncestor<DataGridRow>(e.Source) != null && ScheduleGrid.SelectedItem is ScheduledEvent ev) EditSchedule(ev);
    }

    private void ScheduleDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (ScheduleGrid.SelectedItem is ScheduledEvent ev) DeleteSchedule(ev);
        else SetStatus("Choose a schedule in the list first");
    }

    private void ScheduleRun_Click(object? sender, RoutedEventArgs e)
    {
        if (ScheduleGrid.SelectedItem is ScheduledEvent ev) RunSchedule(ev);
        else SetStatus("Choose a schedule in the list first");
    }

    private void SchedRowPlay_Click(object? sender, RoutedEventArgs e) { if (EventOf(sender) is { } ev) RunSchedule(ev); }
    private void SchedRowEdit_Click(object? sender, RoutedEventArgs e) { if (EventOf(sender) is { } ev) EditSchedule(ev); }
    private void SchedRowDelete_Click(object? sender, RoutedEventArgs e) { if (EventOf(sender) is { } ev) DeleteSchedule(ev); }
    private void SchedRowHistory_Click(object? sender, RoutedEventArgs e) { if (EventOf(sender) is { } ev) OpenSchedHistory(NameOf(ev)); }
    private void SchedRowExpand_Click(object? sender, RoutedEventArgs e)
    {
        if (EventOf(sender) is not { } ev) return;
        ev.IsExpanded = !ev.IsExpanded;
        // (the grid keeps each row's details itself, so it is told too — the style binding alone can be overruled by it)
        if (FindAncestor<DataGridRow>(sender) is { } row) row.AreDetailsVisible = ev.IsExpanded;
    }

    private void ScheduleEnabled_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: ScheduledEvent ev } box) return;
        bool on = box.IsChecked == true;
        if (SchedOk())
        {
            _scheduler.SetEnabled(ev, on);
            SetStatus($"“{NameOf(ev)}” {(on ? "on" : "off")}");
            _log.LogSystem($"Scheduler: “{NameOf(ev)}” {(on ? "on" : "off")}");
        }
        box.SetCurrentValue(ToggleButton.IsCheckedProperty, ev.Enabled);
        GridRowStyler.Refresh(ScheduleGrid);
    }

    private void EditSchedule(ScheduledEvent? existing, SchedulePreset? preset = null, Window? over = null)
    {
        if (!SchedOk()) return;
        Window owner = over ?? (_settingsWindow is { IsVisible: true } s ? s : this);
        var win = new EventEditorWindow(existing, EditorHost(), preset);
        if (Ui.ShowDialog(win, owner) != true) return;
        string msg = _scheduler.Upsert(win.Result, existing);
        SetStatus(msg);
        _log.LogSystem("Scheduler: " + msg);
        ScheduleGrid.SelectedItem = existing ?? win.Result;
        _comingUpSig = "";
        SchedUi();
    }

    private ScheduleEditorHost EditorHost()
    {
        string mainId = _settings.OutputDeviceId ?? "";
        IReadOnlyList<AudioDevice> all;
        try { all = PlayerEngine.GetOutputDevices(); } catch { all = Array.Empty<AudioDevice>(); }
        string mainName = _devices.FirstOrDefault(d => d.Id == mainId)?.Name ?? all.FirstOrDefault(d => d.Id == mainId)?.Name ?? "The system's sound output";
        return new ScheduleEditorHost
        {
            Scheduler = _scheduler,
            Search = q => _library.Search(q, 60),
            FromDatabase = over => LibraryChooser.FromDatabase(over, _library, "Add from the database to the running order", null, null)?.Sources,
            Playing = () => _playlist.CurrentItem is { } cur ? (cur.Path, cur.Artist.Length > 0 ? $"{cur.Artist} - {cur.Title}" : cur.Title) : null,
            MainCardName = mainName,
            OtherCards = all.Where(d => d.Id != mainId && d.Id.Length > 0).ToList(),
            WarnOverlap = _settings.SchedulerWarnOverlap,
            Hidden = o => _schedEditorKeys.TryGetValue(o, out var k) && _vis.Visibility.IsHidden(k),
            ReadYouTube = Yt().GetToolStatus().YtDlpInstalled ? ReadYouTubeForScheduleAsync : null,
        };
    }

    /// <summary>A pasted YouTube link for a schedule: a video (its title) or a playlist (its videos).</summary>
    private async Task<IReadOnlyList<(string Url, string Title)>> ReadYouTubeForScheduleAsync(string url)
    {
        var yt = Yt();
        if (YouTubeUrl.TryParse(url, out var link) && link.VideoId == null && link.PlaylistId != null)
        {
            var list = await yt.GetPlaylistAsync(url);
            return list.PlayableEntries.Select(v => (YouTubeUrl.WatchUrl(v.Id), v.Title)).ToList();
        }
        var video = await yt.GetVideoAsync(url);
        return new[] { (video.WebPageUrl.Length > 0 ? video.WebPageUrl : url, video.Title) };
    }

    private void DeleteSchedule(ScheduledEvent ev)
    {
        if (!SchedOk()) return;
        if (!Ui.Confirm(this, $"Delete the schedule “{NameOf(ev)}”?\n\nIts songs are not touched. Copies made on this computer of its network / USB songs are removed when no other schedule uses them.")) return;
        string msg = _scheduler.Delete(ev);
        SetStatus(msg);
        _log.LogSystem("Scheduler: " + msg);
    }

    private void RunSchedule(ScheduledEvent ev)
    {
        if (ev.Source == ScheduleSource.Songs && ev.Songs.Count == 0) { SetStatus($"“{NameOf(ev)}” has no songs yet", true); return; }
        _scheduler.RunNow(ev);
        SetStatus($"Playing “{NameOf(ev)}” now, to try it{(ev.HasFolders ? " — a folder's songs are not counted" : "")}");
    }

    private void SchedStop_Click(object? sender, RoutedEventArgs e)
    {
        _runner.Stop();
        SchedNowUi();
    }

    private void SchedOn_Click(object? sender, RoutedEventArgs e)
    {
        bool on = SchedOnCheck.IsChecked == true;
        if (SchedOk()) SetSchedulerOn(on);
        SchedOnCheck.IsChecked = _scheduler.On;
    }

    private void SetSchedulerOn(bool on)
    {
        if (on == _scheduler.On) return;
        _settings.SchedulerOn = on;
        _settings.Save();
        _scheduler.SetOn(on);
        string msg = on ? "Scheduler on" : "Scheduler off — no schedule plays until it is on again";
        SetStatus(msg);
        _log.LogSystem(msg);
        _comingUpSig = "";
        SchedUi();
    }

    /// <summary>Everything the Scheduler shows (the list's notes, Coming up, Settings › Scheduler).</summary>
    private void SchedUi()
    {
        ScheduleEmpty.IsVisible = _scheduler.Events.Count == 0;
        SchedOnCheck.IsChecked = _scheduler.On;
        GridRowStyler.Refresh(ScheduleGrid);
        ComingUpUi();
        if (SetSchedOn.IsEffectivelyVisible && TopLevel.GetTopLevel(SetSchedOn) is Window { IsVisible: true }) SchedSettingsUi();     // (Settings › Scheduler is open)
    }

    private void SchedNowUi()
    {
        string text = _runner.IsRunning ? _runner.NowText : "";
        SchedNowText.Text = text;
        SchedNowBox.IsVisible = text.Length > 0;
    }

    private void SchedClockTick()
    {
        var now = DateTime.Now;
        AdsTick(now);
        if (now.Second % 15 == 0) ComingUpUi();
        if (_runner.IsRunning || SchedNowBox.IsVisible) SchedNowUi();
    }

    // =================================================================== Coming up — next hour (above the playlist)

    private void ComingUpUi()
    {
        var now = DateTime.Now;
        IReadOnlyList<ScheduleOccurrence> list;
        try { list = _scheduler.Upcoming(now, now.AddHours(1)).Take(8).ToList(); } catch { list = Array.Empty<ScheduleOccurrence>(); }
        var sig = new StringBuilder(now.ToString("HH:mm"));
        // a folder's songs are chosen for the next time only: how many times of the same schedule come before each
        var ahead = list.Select((o, i) => list.Take(i).Count(b => b.Event == o.Event && !b.Skipped)).ToList();
        var plans = list.Select((o, i) => SchedulePlan.Songs(o.Event, ahead[i])).ToList();
        for (int i = 0; i < list.Count; i++)
        {
            var o = list[i];
            var ev = o.Event;
            sig.Append('|').Append(ev.Id).Append(o.Key).Append(o.Skipped).Append(ev.Name).Append(ev.Songs.Count).Append(ev.Start).Append(ev.After)
               .Append(ev.Mix).Append(string.Join(",", plans[i].Select(p => p.Key + p.Title)));
            if (ev.SongSkips.TryGetValue(o.Key, out var sk)) sig.Append(string.Join(",", sk));
        }
        if (sig.ToString() == _comingUpSig) return;
        _comingUpSig = sig.ToString();
        ComingUpList.Children.Clear();
        for (int i = 0; i < list.Count; i++) ComingUpList.Children.Add(ComingUpRow(list[i], plans[i], now));
        ComingUpBox.IsVisible = list.Count > 0;
    }

    private Control ComingUpRow(ScheduleOccurrence o, IReadOnlyList<PlannedSong> list, DateTime now)
    {
        var ev = o.Event;
        var row = new Grid { Margin = new Thickness(0, 3, 0, 3), Opacity = o.Skipped ? 0.55 : 1 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var when = new StackPanel();
        var time = new TextBlock { Text = o.Label, FontWeight = FontWeight.SemiBold };
        time.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
        when.Children.Add(time);
        int mins = (int)Math.Ceiling((o.At - now).TotalMinutes);
        var left = Muted(mins <= 0 ? "now" : $"in {mins} min");
        left.FontSize = 11;
        when.Children.Add(left);
        row.Children.Add(when);

        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var songs = new WrapPanel();
        if (ev.Source == ScheduleSource.Stop) songs.Children.Add(new TextBlock { Text = "The music stops" });
        else if (list.Count == 0) songs.Children.Add(new TextBlock { Text = "No songs" });
        for (int i = 0; i < list.Count; i++)
        {
            var p = list[i];
            string song = p.Key;
            bool off = p.IsKnown && _scheduler.IsSongSkipped(ev, o.Key, song);
            var t = new TextBlock { Text = p.Title, VerticalAlignment = VerticalAlignment.Center, TextDecorations = off ? TextDecorations.Strikethrough : null };
            if (off) t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            songs.Children.Add(t);
            if (!o.Skipped && p.IsKnown)
            {
                songs.Children.Add(LinkText(off ? "Undo" : "Skip", off ? "It plays at this time again" : $"This song is skipped at {o.Label} only",
                    () => { if (SchedOk()) SetStatus(_scheduler.SkipSong(ev, o.Key, song, !off)); }));
                if (p.FromFolder && !off)
                    songs.Children.Add(LinkText("Another", "Another song of the folder in its place (this one stays unplayed: it comes another time)",
                        () => _ = ComingSwapAsync(ev, song)));
            }
            if (i < list.Count - 1)
            {
                var dot = Muted("·");
                dot.Margin = new Thickness(2, 0, 6, 0);
                songs.Children.Add(dot);
            }
        }
        mid.Children.Add(songs);
        string count = ev.Source == ScheduleSource.Stop ? "" : $" · {SchedulePlan.CountWords(ev)}";
        var sub = Muted(o.Skipped ? $"{NameOf(ev)} — skipped at {o.Label}: nothing plays" : $"{NameOf(ev)}{count} · {SchedulerService.HowWords(ev)}");
        sub.FontSize = 11;
        sub.TextWrapping = TextWrapping.NoWrap;
        sub.TextTrimming = TextTrimming.CharacterEllipsis;
        mid.Children.Add(sub);
        Grid.SetColumn(mid, 1);
        row.Children.Add(mid);

        Button action;
        if (o.Skipped)
        {
            action = new Button { Content = "Undo", Theme = Ui.Theme("SmallButton") };
            ToolTip.SetTip(action, $"“{NameOf(ev)}” plays at {o.Label} again");
            action.Click += (_, _) => { if (SchedOk()) SetStatus(_scheduler.Unskip(ev, o.Key)); };
        }
        else
        {
            action = new Button { Content = "Skip ▾", Theme = Ui.Theme("SmallButton") };
            ToolTip.SetTip(action, "Skip this time, or all its times today");
            var a = action;
            action.Click += (_, _) => ComingSkipMenu(a, o);
        }
        action.VerticalAlignment = VerticalAlignment.Center;
        action.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(action, 2);
        row.Children.Add(action);
        return row;
    }

    private void ComingSkipMenu(Button button, ScheduleOccurrence o)
    {
        var ev = o.Event;
        var menu = new ContextMenu { Placement = PlacementMode.Bottom };
        void Add(string header, Action click)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        Add($"Skip this time ({o.Label} only)", () => { if (SchedOk()) SetStatus(_scheduler.Skip(ev, o.Key)); });
        if (ev.Times.Count > 1) Add("Skip today (all its times today)", () => { if (SchedOk()) SetStatus(_scheduler.Skip(ev, o.Key, wholeDay: true)); });
        if (ev.HasFolders) Add(ev.Songs.Count == 1 ? "Play other songs from the folder" : "Play other songs from the folders", () => _ = ComingAnotherAsync(ev));
        menu.Items.Add(new Separator());
        Add("Edit the schedule…", () => EditSchedule(ev));
        menu.Open(button);
    }

    private async Task ComingSwapAsync(ScheduledEvent ev, string song)
    {
        if (!SchedOk()) return;
        SetStatus(await _scheduler.SwapAsync(ev, song));
    }

    private async Task ComingAnotherAsync(ScheduledEvent ev)
    {
        if (!SchedOk()) return;
        SetStatus(await _scheduler.AnotherAsync(ev));
    }

    /// <summary>Words that act when clicked (WPF: a button that is only its words).</summary>
    private static TextBlock LinkText(string text, string tip, Action click)
    {
        var t = new TextBlock { Text = text, FontSize = 11, TextDecorations = TextDecorations.Underline, Margin = new Thickness(5, 0, 0, 0),
                                VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        ToolTip.SetTip(t, tip);
        t.Tapped += (_, e) => { click(); e.Handled = true; };
        return t;
    }

    // =================================================================== the calendar: a week, a month

    private void SchedCalendar_Click(object? sender, RoutedEventArgs e)
    {
        if (_schedCalendar != null) { _schedCalendar.Activate(); return; }
        // (the library knows most songs' lengths; the others are read from the file)
        _schedLengths ??= new ScheduleLengths(p => _library.Get(p) is { Duration.TotalSeconds: > 0 } t ? t.Duration.TotalSeconds : _scheduler.Measure(p));
        _schedCalendar = new ScheduleCalendarWindow(this, new ScheduleCalendarHost
        {
            Scheduler = _scheduler,
            Lengths = _schedLengths,
            Edit = EditSchedule,
            Play = RunSchedule,
            History = ev => OpenSchedHistory(NameOf(ev)),
            Change = act => { if (SchedOk()) SetStatus(act()); },
            Month = _settings.ScheduleCalendarMonth,
            MonthChanged = m => { _settings.ScheduleCalendarMonth = m; _settings.Save(); },
        });
        _schedCalendar.Closed += (_, _) => _schedCalendar = null;
        _schedCalendar.Show();
    }

    // =================================================================== History: the schedule log

    private void SchedHistory_Click(object? sender, RoutedEventArgs e) => OpenSchedHistory(null);

    private void OpenSchedHistory(string? find)
    {
        if (_schedHistoryWin != null)
        {
            if (find != null) _shFind.Text = find;
            _schedHistoryWin.Activate();
            return;
        }
        var root = new DockPanel { Margin = new Thickness(16, 12, 16, 14) };

        var top = new WrapPanel();
        DockPanel.SetDock(top, Dock.Top);
        void Btn(string text, string tip, Action click)
        {
            var b = new Button { Content = text, Theme = Ui.Theme("SmallButton"), Margin = new Thickness(0, 0, 6, 6) };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => click();
            top.Children.Add(b);
        }
        Btn("Everything played", "The Log tab: every song that played, scheduled or not", SchedOpenLogTab);
        Btn("Open the log file", "This month's schedule log, in the text editor", () => OpenSchedPath(_scheduler.Log.CurrentFile, "The schedule log has no lines this month yet"));
        Btn("Open its folder", "The folder of the schedule log (a file for each month, kept 2 years)", () => OpenSchedPath(_scheduler.Log.Dir, "The schedule log has no lines yet"));
        Btn("Export for Excel…", "The lines shown, as a CSV file (date, time, what happened)", SchedHistoryExport);
        root.Children.Add(top);

        _shFind = new TextBox { Watermark = "Find (a schedule's name, a song, a date…)", Margin = new Thickness(0, 2, 0, 8) };
        ToolTip.SetTip(_shFind, "A schedule's name, a song, a date (2026-12-07) or a day (Monday)");
        _shFind.TextChanged += (_, _) => { _shSoon.Stop(); _shSoon.Start(); };
        DockPanel.SetDock(_shFind, Dock.Top);
        root.Children.Add(_shFind);

        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var close = Ui.Button("Close", (_, _) => _schedHistoryWin?.Close(), minWidth: 80);
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(close);
        _shCount = Muted("");
        _shCount.FontSize = 11;
        bottom.Children.Add(_shCount);
        root.Children.Add(bottom);

        _shList = new ListBox
        {
            FontFamily = new FontFamily("Menlo, Cascadia Mono, Consolas, monospace"), FontSize = 12, BorderThickness = new Thickness(1),
            ItemTemplate = new FuncDataTemplate<HistoryRow>((r, _) =>
            {
                var t = new TextBlock { Text = r?.Text ?? "", FontWeight = r?.Head == true ? FontWeight.SemiBold : FontWeight.Normal,
                                        Margin = new Thickness(0, r?.Head == true ? 6 : 0, 0, 0) };
                if (r?.Head == true) t.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
                else if (r?.Dim == true) t.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                return t;
            }),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_shList, ScrollBarVisibility.Auto);
        root.Children.Add(_shList);

        var win = Ui.Dialog(this, "Schedule log", 860, 620, root);
        CornerHelp.Attach(win, WindowHelp.ScheduleLog);
        win.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Escape) win.Close(); }, RoutingStrategies.Tunnel);
        win.Closed += (_, _) => { _schedHistoryWin = null; _shSoon.Stop(); };
        _schedHistoryWin = win;
        if (find != null) _shFind.Text = find;
        SchedHistoryFill();
        Ui.Show(win, this);
        Dispatcher.UIThread.Post(() => _shFind.Focus(), DispatcherPriority.Input);
    }

    private void SchedHistoryFill()
    {
        if (_schedHistoryWin == null) return;
        IReadOnlyList<ScheduleLog.Line> all;
        try { all = _scheduler.Log.Read(2); } catch { all = Array.Empty<ScheduleLog.Line>(); }
        string q = (_shFind.Text ?? "").Trim();
        var shown = q.Length == 0 ? all.ToList()
            : all.Where(l => l.Text.Contains(q, StringComparison.OrdinalIgnoreCase) || l.Time.StartsWith(q, StringComparison.Ordinal)
                             || l.Day.ToString("yyyy-MM-dd").Contains(q, StringComparison.Ordinal)
                             || ScheduleLog.DayTitle(l.Day).Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        if (shown.Count > 4000) shown = shown.Skip(shown.Count - 4000).ToList();
        _shLines = shown;

        var items = new List<HistoryRow>();
        foreach (var day in shown.GroupBy(l => l.Day.Date).OrderByDescending(g => g.Key))         // (the newest day first)
        {
            items.Add(new HistoryRow($"──────── {ScheduleLog.DayTitle(day.Key)} ────────", true, false));
            foreach (var l in day)
                items.Add(new HistoryRow(l.Time.Length > 0 ? $"{l.Time}  {l.Text}" : $"          {l.Text}", false, l.IsDetail || l.Text.StartsWith("·", StringComparison.Ordinal)));
        }
        if (items.Count == 0) items.Add(new HistoryRow(q.Length > 0 ? "Nothing found in the last 2 months." : "Nothing yet: the schedule log has a line for each time a schedule plays, and for each song it plays.", false, true));
        _shList.ItemsSource = items;
        _shCount.Text = $"{shown.Count} line{(shown.Count == 1 ? "" : "s")} · the last 2 months{(q.Length > 0 ? $" · found “{q}”" : "")} · newest day first";
    }

    private void SchedHistoryExport()
    {
        var file = Ui.SaveFile(_schedHistoryWin, "Export the schedule log", $"Schedule log {DateTime.Now:yyyy-MM-dd}.csv", ("CSV for Excel", new[] { "csv" }));
        if (file == null) return;
        try
        {
            File.WriteAllText(file, ScheduleLog.ToCsv(_shLines), new UTF8Encoding(true));        // (with the mark Excel needs for “ and ♪)
            SetStatus($"Schedule log exported: {Path.GetFileName(file)} ({_shLines.Count} lines)");
        }
        catch (Exception ex) { Ui.Warn(_schedHistoryWin, "The file could not be written: " + ex.Message); }
    }

    private void OpenSchedPath(string path, string missing)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) { SetStatus(missing); return; }
        try { Ui.OpenPath(path); }
        catch (Exception ex) { SetStatus("It could not be opened: " + ex.Message, true); }
    }

    /// <summary>"Everything played": the Log tab (every song, scheduled or not).</summary>
    private void SchedOpenLogTab()
    {
        if (BoxOfTab("log") is not { } box) { SetStatus("The Log tab is not in a box — put it back with the tab menu (Settings › Layout)"); return; }
        OpenTab(box, "log");
        Activate();
    }

    // =================================================================== Settings › Scheduler

    private void SchedSettingsUi()
    {
        SetSchedOn.IsChecked = _scheduler.On;
        SetSchedOverlap.IsChecked = _settings.SchedulerWarnOverlap;
        SetSchedSummary.Text = _scheduler.Summary(DateTime.Now);
        try
        {
            var (n, bytes) = _scheduler.Copies.Info();
            int waiting = _scheduler.Copies.WaitingCount(_scheduler.Events);
            SetSchedCopies.Text = $"Copies of network / USB songs: {_scheduler.Copies.Folder} · {(n == 1 ? "1 copy" : $"{n} copies")} ({bytes / 1048576.0:0.0} MB)"
                                  + (waiting > 0 ? $" · {waiting} waiting to be copied (its drive can't be reached now)" : "");
        }
        catch { SetSchedCopies.Text = $"Copies of network / USB songs: {_scheduler.Copies.Folder}"; }
    }

    private void SetSchedOn_Click(object? sender, RoutedEventArgs e)
    {
        bool on = SetSchedOn.IsChecked == true;
        if (SchedOk()) SetSchedulerOn(on);
        SetSchedOn.IsChecked = _scheduler.On;
    }

    private void SetSchedOverlap_Click(object? sender, RoutedEventArgs e)
    {
        _settings.SchedulerWarnOverlap = SetSchedOverlap.IsChecked == true;
        _settings.Save();
    }

    private void SetSchedOpen_Click(object? sender, RoutedEventArgs e)
    {
        if (BoxOfTab("scheduler") is not { } box) { SetStatus("The Scheduler tab is not in a box — put it back with the tab menu (Settings › Layout)"); return; }
        OpenTab(box, "scheduler");
        Activate();
    }

    private void SetSchedAdd_Click(object? sender, RoutedEventArgs e) => EditSchedule(null);

    private void SetSchedCopiesFolder_Click(object? sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(_scheduler.Copies.Folder); } catch { /* shown as missing below */ }
        OpenSchedPath(_scheduler.Copies.Folder, "The folder of the copies could not be made");
    }
}
