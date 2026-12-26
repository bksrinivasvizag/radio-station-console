using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using RadioPlayer.Controls;
using IconControl = RadioPlayer.Controls.Icon;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// "Stop the music at a time" (the button above the player's heart), as in BK Audio Player: the list of the times that are set,
/// and under it a time to add (or the one being changed).
/// </summary>
public sealed class StopAtWindow : Window
{
    private readonly Window _owner;
    private readonly StopAtSchedule _sched;
    private readonly Action<string> _status;
    private string _editId = "";                       // the id of the time being changed ("" = a new one)

    private readonly StackPanel _list = new();
    private readonly TextBlock _formHead = Ui.Caption("Set a time", topMargin: 16);
    private readonly Button _newInstead;
    private readonly TextBox _time = new() { Width = 70, MaxLength = 5, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _in = Ui.Text("", muted: true, size: 12);
    private readonly RadioButton _kindEnd = new() { Content = "Silent at the time", GroupName = "saKind", Margin = new Thickness(0, 0, 16, 0) };
    private readonly RadioButton _kindStart = new() { Content = "The fade-out starts at the time", GroupName = "saKind" };
    private readonly TextBox _fade = new() { Width = 56, MaxLength = 3, TextAlignment = TextAlignment.Center };
    private readonly RadioButton _once = new() { Content = "The next time only", GroupName = "saRepeat", Margin = new Thickness(0, 0, 16, 0) };
    private readonly RadioButton _daily = new() { Content = "Every day", GroupName = "saRepeat" };
    private readonly TextBlock _note = Ui.Text("", muted: true, size: 12);
    private readonly Button _save;
    private readonly Button _off;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _filling;
    private string _shownRows = "\0";                 // what the rows of the list show now
    private readonly List<(string Id, TextBlock Text)> _inTexts = new();

    public StopAtWindow(Window owner, StopAtSchedule sched, Action<string> status)
    {
        _owner = owner;
        _sched = sched;
        _status = status;

        ToolTip.SetTip(_kindEnd, "The fade-out starts before the time: at the time itself nothing plays any more");
        ToolTip.SetTip(_kindStart, "The music plays until the time, then fades out");
        ToolTip.SetTip(_fade, "How long the fade-out takes (1 to 300 seconds)");

        _newInstead = Ui.Button("Add a new time instead", (_, _) => { _editId = ""; FillForm(null); Refresh(); });
        ToolTip.SetTip(_newInstead, "Leave this one as it is, and add a new time instead");
        _newInstead.Margin = new Thickness(10, 10, 0, 0);
        _save = Ui.Button("Set", (_, _) => SaveForm(), primary: true, minWidth: 90);
        _save.IsDefault = true;
        _save.Margin = new Thickness(0);
        _off = Ui.Button("Turn it off", (_, _) => TurnOff());
        var close = Ui.Button("Close", (_, _) => Close());

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(_list);

        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(_formHead);
        head.Children.Add(_newInstead);
        root.Children.Add(head);

        var timeRow = new StackPanel { Orientation = Orientation.Horizontal };
        timeRow.Children.Add(Label("Stop at", 110));
        timeRow.Children.Add(_time);
        _in.Margin = new Thickness(10, 0, 0, 0);
        timeRow.Children.Add(_in);
        root.Children.Add(timeRow);
        root.Children.Add(Ui.Text("Type the time as 22:30 (24-hour clock).", muted: true, size: 11));

        root.Children.Add(Ui.Caption("How it stops", topMargin: 16));
        var kind = new StackPanel { Orientation = Orientation.Horizontal };
        kind.Children.Add(_kindEnd);
        kind.Children.Add(_kindStart);
        root.Children.Add(kind);

        var fadeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        fadeRow.Children.Add(Label("Fade out over", 110));
        fadeRow.Children.Add(_fade);
        var sec = Ui.Text("sec", muted: true, size: 12);
        sec.Margin = new Thickness(8, 0, 0, 0);
        fadeRow.Children.Add(sec);
        root.Children.Add(fadeRow);

        root.Children.Add(Ui.Caption("On", topMargin: 16));
        var rep = new StackPanel { Orientation = Orientation.Horizontal };
        rep.Children.Add(_once);
        rep.Children.Add(_daily);
        root.Children.Add(rep);

        _note.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(_note);

        var bar = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        DockPanel.SetDock(_off, Dock.Left);
        bar.Children.Add(_off);
        DockPanel.SetDock(_save, Dock.Right);
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(_save);
        bar.Children.Add(close);
        root.Children.Add(bar);

        _time.TextChanged += (_, _) => { if (!_filling) Refresh(); };
        _fade.TextChanged += (_, _) => { if (!_filling) Refresh(); };
        _fade.LostFocus += (_, _) => { _filling = true; _fade.Text = FadeValue().ToString(CultureInfo.InvariantCulture); _filling = false; Refresh(); };
        foreach (var r in new[] { _kindEnd, _kindStart, _once, _daily })
            r.IsCheckedChanged += (_, _) => { if (r.IsChecked == true && !_filling) Refresh(); };      // (WPF's Checked: only when it turns on)

        _sched.Changed += OnScheduleChanged;
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Closed += (_, _) => { _timer.Stop(); _sched.Changed -= OnScheduleChanged; };
        AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Escape) Close(); }, RoutingStrategies.Tunnel);

        Title = "Stop the music at a time";
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        CornerHelp.Attach(this, WindowHelp.StopAt);
        Width = 560;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        CanResize = false;
        Ui.WindowLook(this);
        DarkTitleBar.Apply(this);

        FillForm(null);
        Refresh();
        Opened += (_, _) => Dispatcher.UIThread.Post(() => { _time.Focus(); _time.SelectAll(); });
    }

    /// <summary>
    /// WPF gave the window its owner in the constructor; Avalonia gives it when the window is shown: this shows it above the
    /// window that made it (as <c>Show(owner)</c>).
    /// </summary>
    public new void Show()
    {
        if (_owner.IsVisible && !ReferenceEquals(_owner, this)) base.Show(_owner);
        else base.Show();
    }

    private static TextBlock Label(string text, double width)
    {
        var t = Ui.Text(text, muted: true);
        t.Width = width;
        return t;
    }

    private void OnScheduleChanged()
    {
        if (_editId != "" && _sched.Items.All(x => x.Id != _editId)) { _editId = ""; FillForm(null); }
        Refresh();
    }

    // ------------------------------------------------------------------ words (also used by the player's button)

    /// <summary>"40 s", "25 min", "2 h 05 min".</summary>
    public static string In(TimeSpan left)
    {
        double ms = Math.Max(0, left.TotalMilliseconds);
        int m = (int)Math.Round(ms / 60000);
        return ms < 90000 ? $"{Math.Max(1, (int)Math.Round(ms / 1000))} s" : m < 60 ? $"{m} min" : $"{m / 60} h {m % 60:00} min";
    }

    private static string DayWord(DateTime? at, DateTime now) => at is { } a && a.Date != now.Date ? " tomorrow" : "";

    /// <summary>"every day · silent at the time, 10 s fade".</summary>
    public static string Words(StopAtSchedule s, StopAtTime c, DateTime now)
    {
        string when = c.Daily ? "every day" : "once," + (DayWord(s.When(c, now), now) is { Length: > 0 } d ? d : " today");
        int f = StopAtSchedule.FadeOf(c);
        return $"{when} · {(c.FadeStartsAtTime ? $"the fade starts at the time, {f} s" : $"silent at the time, {f} s fade")}";
    }

    /// <summary>"7:5", "0730", "22.30" → "07:05", "07:30", "22:30" (null: not a time).</summary>
    private static string? NormTime(string? text)
    {
        var t = (text ?? "").Trim().Replace('.', ':');
        if (t.Length == 4 && !t.Contains(':') && t.All(char.IsDigit)) t = t[..2] + ":" + t[2..];
        var parts = t.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], out int h) || !int.TryParse(parts[1], out int m)) return null;
        if (h is < 0 or > 23 || m is < 0 or > 59) return null;
        return $"{h:00}:{m:00}";
    }

    private int FadeValue()
        => int.TryParse((_fade.Text ?? "").Trim(), out int f) ? Math.Clamp(f, 1, 300) : 10;

    // ------------------------------------------------------------------ the form

    private void FillForm(StopAtTime? c)
    {
        _filling = true;
        var last = _sched.Items.LastOrDefault();
        var now = DateTime.Now.AddHours(1);
        _time.Text = c?.Time ?? $"{now.Hour:00}:00";
        bool start = c?.FadeStartsAtTime ?? last?.FadeStartsAtTime ?? false;
        _kindStart.IsChecked = start;
        _kindEnd.IsChecked = !start;
        _fade.Text = (c != null ? StopAtSchedule.FadeOf(c) : last != null ? StopAtSchedule.FadeOf(last) : 10).ToString(CultureInfo.InvariantCulture);
        bool daily = c?.Daily ?? last?.Daily ?? false;
        _daily.IsChecked = daily;
        _once.IsChecked = !daily;
        _filling = false;
    }

    private void Refresh()
    {
        var now = DateTime.Now;
        var next = _sched.Next(now);

        // the times that are set (made again only when something in them changed: a click must find the row it was pressed on)
        string shown = string.Join("|", _sched.Items.Select(c => $"{c.Id} {c.Time} {Words(_sched, c, now)} {next is { } nx && nx.Item == c}")) + "|" + _editId;
        bool again = shown != _shownRows;
        _shownRows = shown;
        if (again)
        {
            _list.Children.Clear();
            _inTexts.Clear();
        }
        foreach (var (id, text) in _inTexts)
            if (_sched.Items.FirstOrDefault(x => x.Id == id) is { } c && _sched.When(c, now) is { } t0) text.Text = "in " + In(t0 - now);
        if (again) foreach (var c in _sched.Items)
        {
            var at = _sched.When(c, now);
            var row = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 6, 6), Margin = new Thickness(0, 0, 0, 6),
                BorderThickness = new Thickness(1), Cursor = new Cursor(StandardCursorType.Hand)
            };
            ToolTip.SetTip(row, "Click to change it");
            row.SetResourceReference(Border.BackgroundProperty, c.Id == _editId ? "HoverBrush" : "Panel2Brush");
            row.SetResourceReference(Border.BorderBrushProperty, next is { } n && n.Item == c ? "DangerBrush" : "BorderBrush");
            var g = new DockPanel();
            var del = SmallIcon("x", "Take this time out", () => { _sched.Remove(c.Id); _status($"Stop at {c.Time}: taken out."); });
            var edit = SmallIcon("edit", "Change this time", () => { _editId = c.Id; FillForm(c); Refresh(); });
            DockPanel.SetDock(del, Dock.Right);
            DockPanel.SetDock(edit, Dock.Right);
            g.Children.Add(del);
            g.Children.Add(edit);
            var time = new TextBlock { Text = c.Time, FontWeight = FontWeight.Bold, FontSize = 15, Width = 58, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(time);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(Ui.Text(Words(_sched, c, now), size: 12));
            if (at != null)
            {
                var inText = Ui.Text("in " + In(at.Value - now), muted: true, size: 11);
                words.Children.Add(inText);
                _inTexts.Add((c.Id, inText));
            }
            g.Children.Add(words);
            row.Child = g;
            var item = c;
            // (WPF: on the button's release. Here on the press: the list is drawn again every second, and Avalonia sends the release
            // to the row that was pressed, which may be gone by then; the two small buttons take their own presses)
            row.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
                _editId = item.Id;
                FillForm(item);
                Refresh();
            };
            _list.Children.Add(row);
        }
        _list.IsVisible = _sched.Items.Count > 0;

        // the form
        var editing = _editId != "" ? _sched.Items.FirstOrDefault(x => x.Id == _editId) : null;
        _formHead.Text = (editing != null ? $"Change {editing.Time}" : _sched.Items.Count > 0 ? "Add another time" : "Set a time").ToUpperInvariant();
        _formHead.Margin = new Thickness(0, _sched.Items.Count > 0 ? 16 : 0, 0, _formHead.Margin.Bottom);             // (no list above it: no gap)
        _newInstead.IsVisible = editing != null;
        var hm = NormTime(_time.Text);
        int f = FadeValue();
        bool start = _kindStart.IsChecked == true, daily = _daily.IsChecked == true;
        var when = hm != null ? StopAtSchedule.NextOf(hm, now) : (DateTime?)null;
        _in.Text = when != null ? $"in {In(when.Value - now)}{DayWord(when, now)}" : "not a time yet";
        _save.IsEnabled = hm != null;
        _save.Content = editing != null ? "Save the change" : _sched.Items.Count > 0 ? "Add this time" : "Set";
        _off.IsVisible = _sched.Items.Count > 0;
        _off.Content = _sched.Items.Count > 1 ? "Turn all off" : "Turn it off";
        string t = hm ?? "the time";
        _note.Text = (start
                ? $"The music plays until {t}, then fades out over {f} s and stops."
                : $"The music starts to fade out {f} s before {t}: at {t} nothing plays any more.")
            + " The playlist does not go on after it, and AUTO is switched off — press Play to start again."
            + (daily ? " It does this every day until it is taken out." : " It does this once, then it leaves the list.")
            + " Timed events of the Scheduler still play at their times.";
    }

    private static Button SmallIcon(string kind, string tip, Action click)
    {
        var b = new Button { Width = 26, Height = 26, Margin = new Thickness(2, 0, 0, 0), Content = new IconControl { Kind = kind, Width = 14, Height = 14 } };
        ToolTip.SetTip(b, tip);
        if (Ui.Theme("BkIcon") is { } theme) b.Theme = theme;
        b.Click += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    private void SaveForm()
    {
        var hm = NormTime(_time.Text);
        if (hm == null) return;
        var c = new StopAtTime
        {
            Time = hm,
            FadeStartsAtTime = _kindStart.IsChecked == true,
            FadeSeconds = FadeValue(),
            Daily = _daily.IsChecked == true,
        };
        if (_editId != "") c.Id = _editId;
        c = _sched.Put(c, DateTime.Now);
        var now = DateTime.Now;
        _status($"The music stops at {c.Time}{(c.Daily ? " every day" : DayWord(_sched.When(c, now), now))}.");
        _editId = "";
        FillForm(null);
        Refresh();
    }

    private void TurnOff()
    {
        _sched.Clear();
        _status("Stop at a time: off.");
        _editId = "";
        FillForm(null);
        Refresh();
    }
}
