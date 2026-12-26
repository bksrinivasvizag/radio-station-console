using System.IO;
using System.Globalization;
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
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// One ad: who it is for, its sounds, from which day to which day, on which days and at what times — all in one window. What the
/// window shows is the user's choice (<see cref="AdFieldsPanel"/>). It works on a copy: only Save changes the ad.
/// </summary>
public sealed class AdWindow
{
    private const double FieldsWidth = 300;
    private static readonly string[] DayNames = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
    private const DayFlags Weekdays = DayFlags.Monday | DayFlags.Tuesday | DayFlags.Wednesday | DayFlags.Thursday | DayFlags.Friday;

    private readonly AdService _ads;
    private readonly Ad _ad;                                     // the copy
    private readonly Action<string, string> _hear;
    private readonly TextBox _title;
    private readonly ComboBox _status;
    private readonly Grid _fields = new();
    private readonly StackPanel _files = new(), _times = new();
    private readonly CalendarDatePicker _start, _end;
    private readonly CheckBox _open;
    private readonly TextBlock _total = AdUi.Colour(Ui.Text("", size: 12.5, bold: true), "InfoBrush"), _crowd = AdUi.Colour(Ui.Text("", size: 12), "WarnBrush");
    private readonly List<Action> _read = new();                 // what is typed in the fields shown now → the ad
    private readonly ScrollViewer _side;
    private Dictionary<int, List<Ad>> _others = new();
    private int _reading;                                        // sounds whose length is being read

    public Window Window { get; }
    /// <summary>The ad as it was saved (null: cancelled).</summary>
    public Ad? Result { get; private set; }

    /// <param name="ad">The ad to change; a new one that is not in the list yet.</param>
    /// <param name="hear">Plays a sound on the pre-listen sound card.</param>
    public AdWindow(Window owner, AdService ads, Ad ad, Action<string, string> hear)
    {
        _ads = ads;
        _ad = ad.Copy();
        _hear = hear;
        bool isNew = ads.Find(ad.Id) == null;

        // ---- the title, and whether it plays
        _title = AdUi.Tip(AdUi.Box(_ad.Title), "The name of the ad: it stands in the lists, in the logs and on the report");
        _status = AdUi.Tip(Ui.Combo(new[] { AdStatus.On, AdStatus.Paused, AdStatus.Draft }, _ad.Status, s => s switch { AdStatus.On => "On", AdStatus.Paused => "Paused", _ => "Draft" }),
            "On: it plays at its times. Paused: it waits until it is on again. Draft: it is not finished yet");
        _status.Width = 104;
        var first = new DockPanel { Margin = new Thickness(0, 0, 34, 0) };
        DockPanel.SetDock(_status, Dock.Right);
        first.Children.Add(_status);
        var titleWord = AdUi.Word("Title", 0);
        DockPanel.SetDock(titleWord, Dock.Left);
        first.Children.Add(titleWord);
        _title.Margin = new Thickness(0, 0, 8, 0);
        first.Children.Add(_title);

        // ---- the fields, the sounds, the dates and times
        var page = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        page.Children.Add(_fields);
        page.Children.Add(Ui.Caption("Sound files", topMargin: 12));
        page.Children.Add(_files);

        page.Children.Add(Ui.Caption("Dates", topMargin: 14));
        _start = AdUi.Tip(AdUi.Date(_ad.Start), "The first day it plays");
        _end = AdUi.Tip(AdUi.Date(_ad.End ?? _ad.Start.AddMonths(1)), "The last day it plays");
        _open = AdUi.Check("No last day", "It plays until you stop it", _ad.End == null, _ => DatesChanged());
        _open.Margin = new Thickness(16, 0, 0, 0);
        page.Children.Add(AdUi.Line(AdUi.Word("Starts", 0), _start, AdUi.Word("Last day", 18), _end, _open));
        _start.SelectedDateChanged += (_, _) => DatesChanged();
        _end.SelectedDateChanged += (_, _) => DatesChanged();

        page.Children.Add(Ui.Caption("Days and times", topMargin: 14));
        page.Children.Add(_times);
        if (_ad.Times.Count == 0) _ad.Times.Add(new AdTimes());
        var other = AdUi.Small("Other times on other days…", "For example 8 times on Monday to Friday, and 4 times on Saturday and Sunday", OtherDays);
        other.HorizontalAlignment = HorizontalAlignment.Left;
        page.Children.Add(other);

        // ---- under it: what it comes to, and the buttons
        var bar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        ToggleButton fields = null!;
        fields = AdUi.Toggle("Fields", "Choose what this window shows, and add fields of your own", false, on => { _side!.IsVisible = on; Window!.MinWidth = on ? 860 : 640; });
        DockPanel.SetDock(fields, Dock.Left);
        bar.Children.Add(fields);
        var save = Ui.Button("Save", (_, _) => Save(), primary: true, minWidth: 90);
        save.Margin = new Thickness(0);
        var buttons = AdUi.Line(Ui.Button("Cancel", (_, _) => Window!.Close(), minWidth: 80), save);
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        var sums = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        sums.Children.Add(_total);
        sums.Children.Add(_crowd);
        bar.Children.Add(sums);

        var panel = new AdFieldsPanel(ads, RenderFields).Panel;
        panel.Margin = new Thickness(12, 0, 6, 0);
        _side = new ScrollViewer { Content = panel, Width = FieldsWidth, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsVisible = false, Margin = new Thickness(0, 10, 0, 0) };

        var root = new DockPanel { Margin = new Thickness(16, 12, 16, 14) };
        DockPanel.SetDock(first, Dock.Top);
        root.Children.Add(first);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        DockPanel.SetDock(_side, Dock.Right);
        root.Children.Add(_side);
        root.Children.Add(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 10, 0, 0) });

        RenderFields();
        RenderFiles();
        RenderTimes();
        Window = AdUi.Win(owner, isNew ? "New ad" : _ad.Name, 880, 830, root, WindowHelp.Ad);
        Window.MinWidth = 640;
        Window.MinHeight = 420;
        Sums();
        if (isNew) Window.Loaded += (_, _) => _title.Focus();
    }

    // =================================================================== the fields

    private void ReadFields() { foreach (var r in _read) r(); }

    private void RenderFields()
    {
        ReadFields();
        _read.Clear();
        _fields.Children.Clear();
        _fields.RowDefinitions.Clear();
        _fields.ColumnDefinitions.Clear();
        foreach (var w in new[] { new GridLength(1, GridUnitType.Star), new GridLength(14), new GridLength(1, GridUnitType.Star) }) _fields.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        int row = 0, col = 0;
        foreach (var f in _ads.Options.Fields.Where(f => f.Shown))
        {
            bool wide = f.Key is "about" or "notes";
            if (wide && col > 0) { row++; col = 0; }
            var cell = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            var name = AdUi.Colour(Ui.Text(f.Name, size: 12, wrap: false), "MutedBrush");
            name.Margin = new Thickness(0, 0, 0, 3);
            cell.Children.Add(name);
            cell.Children.Add(FieldBox(f));
            while (_fields.RowDefinitions.Count <= row) _fields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, col);
            if (wide) Grid.SetColumnSpan(cell, 3);
            _fields.Children.Add(cell);
            if (wide || col > 0) { row++; col = 0; } else col = 2;
        }
    }

    private Control FieldBox(AdField f)
    {
        IEnumerable<string> Companies() => _ads.Data.Companies.Select(c => c.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase);
        TextBox Text(string now, Action<string> set)
        {
            var box = AdUi.Box(now);
            _read.Add(() => set((box.Text ?? "").Trim()));
            return box;
        }
        Control Named(string now, Action<string> set, Func<IEnumerable<string>> names, string tip) => AdUi.WithList(Text(now, set), names, tip);
        const string company = "The companies you used before (Companies… in the Ads tab has their phone and address)";
        switch (f.Key)
        {
            case "advertiser": return Named(_ad.Advertiser, v => _ad.Advertiser = v, Companies, company);
            case "agency": return Named(_ad.Agency, v => _ad.Agency = v, Companies, company);
            case "mediashop": return Named(_ad.MediaShop, v => _ad.MediaShop = v, Companies, company);
            case "order": return Text(_ad.OrderNo, v => _ad.OrderNo = v);
            case "type": return Named(_ad.Type, v => _ad.Type = v, () => _ads.Options.Types, "The kinds of ads (Fields › ⋯ changes the list)");
            case "business": return Named(_ad.Business, v => _ad.Business = v, () => _ads.Options.Businesses, "Two ads of the same line of business do not stand side by side in a break");
            case "contact": return Text(_ad.Contact, v => _ad.Contact = v);
            case "cost": return Text(_ad.Cost, v => _ad.Cost = v);
            case "about" or "notes":
            {
                var box = AdUi.Lines(f.Key == "about" ? _ad.About : _ad.Notes, 44);
                _read.Add(() => { if (f.Key == "about") _ad.About = (box.Text ?? "").Trim(); else _ad.Notes = (box.Text ?? "").Trim(); });
                return box;
            }
            case "place":
            {
                var c = AdUi.Tip(Ui.Combo(Enum.GetValues<AdPlace>(), _ad.Place, p => p switch { AdPlace.First => "First in its break", AdPlace.Last => "Last in its break", _ => "Any (they take turns)" }), "Where it stands in a break with other ads");
                _read.Add(() => _ad.Place = Ui.Picked<AdPlace>(c));
                return c;
            }
            case "most":
            {
                var box = AdUi.Tip(AdUi.Short(_ad.MostPlays > 0 ? _ad.MostPlays.ToString() : "", 90), "It ends after so many plays, also before its last day. Empty: no limit");
                box.HorizontalAlignment = HorizontalAlignment.Left;
                box.TextChanged += (_, _) => { _ad.MostPlays = AdUi.Number(box, 0, 1000000, 0); Sums(); };
                return box;
            }
        }
        string own = _ad.Own.TryGetValue(f.Key, out var x) ? x : "";
        void Keep(string v) { if (v.Length > 0) _ad.Own[f.Key] = v; else _ad.Own.Remove(f.Key); }
        switch (f.Kind)
        {
            case AdFieldKind.YesNo:
                return AdUi.Check("Yes", f.Name, own == "yes", on => Keep(on ? "yes" : ""));
            case AdFieldKind.Date:
            {
                var d = AdUi.Date(DateTime.TryParseExact(own, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null);
                _read.Add(() => Keep(d.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? ""));
                return d;
            }
            case AdFieldKind.List: return Named(own, Keep, () => f.Choices, "What can be chosen (Fields › ⋯ changes the list)");
            default: return Text(own, Keep);
        }
    }

    // =================================================================== the sounds

    private void RenderFiles()
    {
        _files.Children.Clear();
        for (int i = 0; i < _ad.Files.Count; i++) _files.Children.Add(FileRow(_ad.Files[i], i));
        var line = AdUi.Line(AdUi.Small(_ad.Files.Count == 0 ? "Add a sound file…" : "Add a version…", _ad.Files.Count == 0 ? "The sound of the ad (MP3, WAV, FLAC…)" : "Another sound of the same ad: they play in turn", AddFiles, "plus"));
        line.Margin = new Thickness(0, 2, 0, 0);
        line.Children.Add(AdUi.Colour(AdUi.Word(_ad.Files.Count > 1 ? "The versions play in turn." : "Two or more versions play in turn.", 4), "MutedBrush"));
        _files.Children.Add(line);
    }

    private Control FileRow(AdFile f, int i)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var buttons = AdUi.Line(AdUi.IconBtn("headphones", "Pre-listen: hear it on the pre-listen sound card, not on air", () => _hear(f.Path, f.Name)),
            AdUi.IconBtn("scissors", "Its start, end and volume", () => SoundPart(f)),
            AdUi.IconBtn("x", "Take this sound out of the ad", () => { _ad.Files.Remove(f); RenderFiles(); Sums(); }));
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        string part = f.From > 0 || f.To > 0 ? $" ({(f.From > 0 ? AdUi.SecondsText(f.From) : "0:00")} – {(f.To > 0 ? AdUi.SecondsText(f.To) : "end")})" : "";
        var length = AdUi.Colour(AdUi.Word((f.Seconds > 0 ? AdReport.Length(f.Heard) + part : _reading > 0 ? "…" : "cannot be read") + (f.Volume != 0 ? $" · {f.Volume:+0.#;-0.#} dB" : "")), f.Seconds > 0 || _reading > 0 ? "InfoBrush" : "DangerBrush");
        DockPanel.SetDock(length, Dock.Right);
        row.Children.Add(length);
        if (_ad.Files.Count > 1)
        {
            var no = AdUi.Colour(AdUi.Word($"{i + 1}", 2), "MutedBrush");
            DockPanel.SetDock(no, Dock.Left);
            row.Children.Add(no);
        }
        var name = Ui.Text(f.Name, wrap: false);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        AdUi.Tip(name, f.Path);
        row.Children.Add(name);
        _ = Missing(f.Path, name);
        return row;
    }

    /// <summary>A file that is not there now is shown in red (it is looked for beside the window: a drive can be slow).</summary>
    private static async Task Missing(string path, TextBlock name)
    {
        if (await Task.Run(() => File.Exists(path))) return;
        AdUi.Colour(name, "DangerBrush");
        name.Text += "  (not found)";
    }

    private async void AddFiles()
    {
        var added = AdUi.OpenSounds(Window, _ad.Files.Count == 0 ? "The sound of the ad" : "Another version of the ad", many: true)
            .Where(p => _ad.Files.All(f => !string.Equals(f.Path, p, StringComparison.OrdinalIgnoreCase))).Select(p => new AdFile { Path = p }).ToList();
        if (added.Count == 0) return;
        if ((_title.Text ?? "").Trim().Length == 0) _title.Text = added[0].Name;
        _ad.Files.AddRange(added);
        _reading += added.Count;
        RenderFiles();
        foreach (var f in added)
        {
            f.Seconds = await AdUi.LengthOf(f.Path);
            _reading--;
        }
        RenderFiles();
        Sums();
    }

    /// <summary>A sound's own window: only a part of the file, louder or softer.</summary>
    private void SoundPart(AdFile f)
    {
        var from = AdUi.Short(AdUi.SecondsText(f.From), 70);
        var to = AdUi.Short(AdUi.SecondsText(f.To), 70);
        var volume = AdUi.Short(f.Volume.ToString("0.#", CultureInfo.InvariantCulture), 70);
        Window win = null!;
        void Ok()
        {
            double? a = AdUi.Seconds(from.Text), b = AdUi.Seconds(to.Text);
            string v = (volume.Text ?? "").Trim().Replace(',', '.').Replace("dB", "", StringComparison.OrdinalIgnoreCase).Trim();
            double db = 0;
            string? wrong = a == null || b == null ? "Type a time as 0:05, 1:30 or 12.5 (seconds). Empty is the start or the end of the file."
                : v.Length > 0 && !double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out db) ? "Type the volume as a number, for example 3 or -6."
                : f.Seconds > 0 && a >= f.Seconds - 1 ? $"The file is only {AdReport.Length(f.Seconds)} long." : b > 0 && b < a + 1 ? "The end must be at least a second after the start." : null;
            if (wrong != null) { Ui.Info(win, wrong); return; }
            (f.From, f.To, f.Volume) = (a!.Value, f.Seconds > 0 && b >= f.Seconds ? 0 : b!.Value, Math.Clamp(db, -30, 12));
            win.Close();
            RenderFiles();
            Sums();
        }
        var root = new StackPanel { Margin = new Thickness(18) };
        var name = Ui.Text(f.Name, bold: true);
        name.Margin = new Thickness(0, 0, 30, 10);
        root.Children.Add(name);
        root.Children.Add(AdUi.Line(AdUi.Word("Play from", 0), from, AdUi.Word("to"), to, AdUi.Colour(AdUi.Word(f.Seconds > 0 ? $"of {AdReport.Length(f.Seconds)}" : ""), "MutedBrush")));
        var loud = AdUi.Line(AdUi.Word("Volume", 0, 22), volume, AdUi.Colour(AdUi.Word("dB louder (3) or softer (-6) than the file"), "MutedBrush"));
        loud.Margin = new Thickness(0, 10, 0, 4);
        root.Children.Add(loud);
        root.Children.Add(Ui.ButtonBar(AdUi.Small("Pre-listen", "Hear the whole file on the pre-listen sound card", () => _hear(f.Path, f.Name), "headphones"),
            Ui.Button("Cancel", (_, _) => win.Close(), minWidth: 80), Ui.Button("OK", (_, _) => Ok(), primary: true, minWidth: 80)));
        foreach (var box in new[] { from, to, volume }) AdUi.OnEnter(box, Ok);
        win = AdUi.Win(Window, "Start, end and volume", 470, 210, root, WindowHelp.AdSound);
        win.SizeToContent = SizeToContent.Height;
        AdUi.ShowDialog(win);
    }

    // =================================================================== the dates, days and times

    private void DatesChanged()
    {
        _end.IsEnabled = _open.IsChecked != true;
        _ad.Start = (_start.SelectedDate ?? _ad.Start).Date;
        _ad.End = _open.IsChecked == true ? null : (_end.SelectedDate ?? _ad.Start).Date;
        RenderTimes();
        Sums();
    }

    private void OtherDays()
    {
        // the days that have no times yet; else Saturday and Sunday are taken out of the first set
        var used = _ad.Times.Aggregate(DayFlags.None, (d, t) => d | t.Days);
        var free = DayFlags.All & ~used;
        if (free == DayFlags.None && _ad.Times.Count == 1)
        {
            free = DayFlags.Saturday | DayFlags.Sunday;
            _ad.Times[0].Days &= ~free;
        }
        _ad.Times.Add(new AdTimes { Days = free });
        RenderTimes();
        Sums();
    }

    private void RenderTimes()
    {
        _end.IsEnabled = _open.IsChecked != true;
        _others = AdViews.Others(_ads, _ad);
        _times.Children.Clear();
        foreach (var t in _ad.Times) _times.Children.Add(TimesPart(t));
    }

    /// <summary>One set of days with its times: the days, "choose times for me", the hours to click, and any other minute.</summary>
    private Control TimesPart(AdTimes t)
    {
        var part = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };

        // ---- the days
        var days = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var toggles = new List<ToggleButton>();
        void DaysUi() { for (int i = 0; i < 7; i++) toggles[i].IsChecked = t.Days.HasFlag(DayTime.Flag(i)); _others = AdViews.Others(_ads, _ad); Sums(); }
        for (int i = 0; i < 7; i++)
        {
            var flag = DayTime.Flag(i);
            var b = AdUi.Toggle(DayNames[i], $"It plays on {DayNames[i]} at the times below", t.Days.HasFlag(flag), on => { if (on) t.Days |= flag; else t.Days &= ~flag; DaysUi(); });
            b.Width = 46;
            toggles.Add(b);
            days.Children.Add(b);
        }
        days.Children.Add(AdUi.Small("Every day", "All seven days", () => { t.Days = DayFlags.All; DaysUi(); }));
        days.Children.Add(AdUi.Small("Mon–Fri", "Monday to Friday", () => { t.Days = Weekdays; DaysUi(); }));
        if (_ad.Times.Count > 1) days.Children.Add(AdUi.IconBtn("x", "Take these days and times away", () => { _ad.Times.Remove(t); RenderTimes(); Sums(); }));
        part.Children.Add(days);

        // ---- choose times for me
        var hours = _ads.Options;
        var sorted = t.At.Order().ToList();
        var count = AdUi.Tip(AdUi.Short(sorted.Count > 0 ? sorted.Count.ToString() : "8", 48), "How many times a day");
        var from = AdUi.Tip(AdUi.Short(DayTime.Text(sorted.Count > 1 ? sorted[0] : 7 * 60)), "Not before this time (07:00)");
        var to = AdUi.Tip(AdUi.Short(DayTime.Text(sorted.Count > 1 ? sorted[^1] : 21 * 60)), "Not after this time (21:00)");
        var grid = new Grid { Margin = new Thickness(0, 8, 0, 6) };
        var chips = new WrapPanel();
        var paint = new List<Action>();
        void Repaint() { foreach (var p in paint) p(); Chips(); Sums(); }
        void Choose()
        {
            if (DayTime.Parse(from.Text) is not { } a || DayTime.Parse(to.Text) is not { } b || b < a) { Ui.Info(Window, "Type the two times as 07:00 and 21:00 (24-hour clock), the earlier one first."); return; }
            t.At = AdTimesOfDay.Spread(AdUi.Number(count, 1, 200, 1), a, b);
            Repaint();
        }
        var auto = AdUi.Small("Choose times for me", "Spreads them evenly between the two times, on whole or half hours where that is enough. You can change them below", Choose);
        auto.Margin = new Thickness(10, 0, 0, 0);
        foreach (var box in new[] { count, from, to }) AdUi.OnEnter(box, Choose);
        part.Children.Add(AdUi.Line(count, AdUi.Word("times a day between"), from, AdUi.Word("and"), to, auto));

        // ---- the hours: a click puts a time in or takes it out
        for (int h = hours.FirstHour; h < hours.LastHour; h++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < 5; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int h = hours.FirstHour; h < hours.LastHour; h++)
        {
            var head = AdUi.Colour(Ui.Text($"{h}", size: 11, wrap: false), "MutedBrush");
            head.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetColumn(head, h - hours.FirstHour);
            grid.Children.Add(head);
            for (int q = 0; q < 4; q++)
            {
                int m = h * 60 + q * 15;
                var words = Ui.Text($"{q * 15:00}", size: 10.5, wrap: false);
                words.HorizontalAlignment = HorizontalAlignment.Center;
                var cell = new Border { Height = 20, Margin = new Thickness(1), CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(0, 0, 0, 2), Child = words };
                AdUi.Hand(cell);
                paint.Add(() =>
                {
                    bool on = t.At.Contains(m);
                    AdUi.Back(cell, on ? "AccentBrush" : "Panel2Brush");
                    AdUi.Colour(words, on ? "OnAccentBrush" : "MutedBrush");
                    var with = _others.TryGetValue(m, out var l) ? l : null;
                    AdUi.Edge(cell, with != null ? "WarnBrush" : on ? "AccentBrush" : "Panel2Brush");
                    AdUi.Tip(cell, DayTime.Text(m) + (with != null ? $"\nwith {string.Join(", ", with.Take(6).Select(a => a.Name))}{(with.Count > 6 ? $" and {with.Count - 6} more" : "")} ({AdReport.Length(with.Sum(a => a.Seconds))})" : ""));
                });
                AdUi.OnClick(cell, () => { if (!t.At.Remove(m)) t.At.Add(m); t.At.Sort(); Repaint(); });
                Grid.SetColumn(cell, h - hours.FirstHour);
                Grid.SetRow(cell, q + 1);
                grid.Children.Add(cell);
            }
        }
        part.Children.Add(grid);

        // ---- any other minute
        var more = AdUi.Tip(AdUi.Box("", 130), "Any time: 7:52 — or several: 7:52, 9:10, 14:20. Then press Enter");
        void Put()
        {
            var (list, bad) = AdTimesOfDay.Parse(more.Text ?? "");
            if (bad.Count > 0) { Ui.Info(Window, $"“{string.Join(" ", bad)}” is no time. Type it as 7:52 or 14:20."); return; }
            t.At = t.At.Concat(list).Distinct().Order().ToList();
            more.Text = "";
            Repaint();
        }
        AdUi.OnEnter(more, Put);
        void Chips()
        {
            chips.Children.Clear();
            foreach (int m in t.At.Where(m => m % 15 != 0 || m < hours.FirstHour * 60 || m >= hours.LastHour * 60).Order())
            {
                var chip = AdUi.Small($"{DayTime.Text(m)}  ×", $"Take {DayTime.Text(m)} out", () => { t.At.Remove(m); Repaint(); });
                chip.Margin = new Thickness(0, 0, 4, 4);
                chips.Children.Add(chip);
            }
        }
        var clear = AdUi.Small("Clear the times", "Takes all these times out", () => { t.At.Clear(); Repaint(); });
        clear.Margin = new Thickness(14, 0, 0, 0);
        var line = AdUi.Line(AdUi.Word("Another time", 0), more, AdUi.Word("", 2, 0), AdUi.Small("Add", "Puts it in", Put), clear);
        part.Children.Add(line);
        chips.Margin = new Thickness(0, 6, 0, 0);
        part.Children.Add(chips);
        foreach (var p in paint) p();
        Chips();
        return part;
    }

    /// <summary>"8 times a day × 56 days = 448 plays", and when a break grows too long.</summary>
    private void Sums()
    {
        if (Window == null) return;
        _total.Text = AdTimesOfDay.TotalWords(_ad);
        _crowd.Text = AdViews.Crowded(_ads, _ad);
        _crowd.IsVisible = _crowd.Text.Length > 0;
    }

    // =================================================================== saving

    private void Save()
    {
        ReadFields();
        _ad.Title = (_title.Text ?? "").Trim();
        _ad.Status = Ui.Picked<AdStatus>(_status);
        _ad.Start = (_start.SelectedDate ?? _ad.Start).Date;
        _ad.End = _open.IsChecked == true ? null : (_end.SelectedDate ?? _ad.Start).Date;
        string? wrong = _ad.Title.Length == 0 ? "Give the ad a title." : _ad.End < _ad.Start ? "The last day is before the first day." : null;
        foreach (var f in _ads.Options.Fields.Where(f => f is { IsOwn: true, Shown: true, Kind: AdFieldKind.Number }))
            if (_ad.Own.TryGetValue(f.Key, out var v) && !double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out _)) wrong ??= $"“{f.Name}” is a number: “{v}” is not one.";
        if (wrong != null) { Ui.Info(Window, wrong); return; }
        if (_ad.Status == AdStatus.On && AdService.ProblemOf(_ad) is { Length: > 0 } problem)
        {
            if (Ui.Choose(Window, $"The ad cannot play yet: {char.ToLowerInvariant(problem[0])}{problem[1..]}.\n\nSave it as a draft, and finish it later?", new[] { "Save as a draft", "Go back" }) != 0) return;
            _ad.Status = AdStatus.Draft;
        }
        _ad.Times.RemoveAll(t => t.At.Count == 0 && _ad.Times.Count > 1);
        _ads.Save(_ad);
        Result = _ad;
        Window.Close();
    }
}
