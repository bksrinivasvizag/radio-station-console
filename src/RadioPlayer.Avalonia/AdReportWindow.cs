using System.IO;
using System.Text;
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
/// The report of what was really broadcast: for one ad, a company or all, between two days; for the company (its plays) or for the
/// station (what was planned, missed, made up). What is shown here is what is printed; Excel gets a line for each play.
/// </summary>
public sealed class AdReportWindow
{
    private const int MostRows = 250;                            // (shown here; the printed page has all)
    private static readonly SolidColorBrush Paper = Fixed(0xFF, 0xFF, 0xFF), Ink = Fixed(0x1D, 0x24, 0x30), Pale = Fixed(0x66, 0x70, 0x85), Rule = Fixed(0xD3, 0xDA, 0xE3), Head = Fixed(0xEE, 0xF1, 0xF5), Bad = Fixed(0xB4, 0x23, 0x18);

    private readonly AdService _ads;
    private readonly Func<string> _station;
    private readonly string _madeBy;
    private readonly Action<string, bool> _say;
    private readonly ComboBox _company, _ad = new();
    private readonly CalendarDatePicker _from, _to;
    private readonly RadioButton _forCompany, _forStation;
    private readonly CheckBox _each;
    private readonly StackPanel _page = new() { Margin = new Thickness(26, 22, 26, 26) };
    private readonly TextBlock _sum = AdUi.Colour(Ui.Text("", size: 12.5, bold: true), "InfoBrush");
    private readonly DispatcherTimer _soon = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private List<(Guid? Id, string Name, Ad? Ad)> _choices = new();
    private bool _filling;
    private int _rows;

    public Window Window { get; }

    /// <param name="ad">The ad to report on (null: all ads, this month).</param>
    public AdReportWindow(Window owner, AdService ads, Ad? ad, Func<string> station, string madeBy, Action<string, bool> say)
    {
        _ads = ads;
        _station = station;
        _madeBy = madeBy;
        _say = say;
        var today = DateTime.Today;

        var names = ads.Log.All.SelectMany(e => new[] { e.Advertiser, e.Agency }).Concat(ads.Ads.SelectMany(a => new[] { a.Advertiser.Trim(), a.Agency.Trim() }))
            .Where(n => n.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        _company = AdUi.Tip(Ui.Combo(new[] { "" }.Concat(names), "", n => n.Length == 0 ? "All companies" : n), "Only the ads of this advertiser or agency");
        _company.Width = 200;
        _ad.Width = 300;
        _ad.Margin = new Thickness(8, 0, 0, 0);
        AdUi.Tip(_ad, "One ad, or all of them");
        _from = AdUi.Date(today);
        _to = AdUi.Date(today);
        Button dates = null!;
        dates = AdUi.Small("Dates ▾", "The days of the ad, today, this month, the month before…", () => AdUi.Menu(dates, DateChoices()));
        dates.Margin = new Thickness(8, 0, 0, 0);
        _forCompany = AdUi.Radio("For the company", "adReport", "How many times it played and when, with a line to sign", true, Queue);
        _forStation = AdUi.Radio("For the station, with the misses", "adReport", "Also what was planned, what was missed or cut short and why, and what was made up or played by hand", false, Queue);
        _forStation.Margin = new Thickness(16, 0, 0, 0);
        _each = AdUi.Check("A line for every play", "Else a line for each day, with its times", false, _ => Queue());
        _each.Margin = new Thickness(16, 0, 0, 0);

        var one = AdUi.Line(_company, _ad);
        one.Margin = new Thickness(0, 0, 34, 8);
        var two = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        foreach (var e in new Control[] { AdUi.Word("From", 0), _from, AdUi.Word("to"), _to, dates }) { e.Margin = new Thickness(e.Margin.Left, 0, e.Margin.Right, 8); two.Children.Add(e); }
        var three = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var e in new Control[] { _forCompany, _forStation, _each }) three.Children.Add(e);
        var top = new StackPanel();
        foreach (var e in new Control[] { one, two, three }) top.Children.Add(e);

        var paper = new Border { Background = Paper, Child = _page, CornerRadius = new CornerRadius(4) };
        var scroll = new ScrollViewer { Content = paper, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        var bar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var print = Ui.Button("Print / PDF", (_, _) => Print(), primary: true, minWidth: 100);
        print.Margin = new Thickness(0);
        AdUi.Tip(print, "Opens the report in the browser with its print window: there it can be printed or saved as a PDF");
        var excel = Ui.Button("Excel…", (_, _) => Excel(), minWidth: 80);
        AdUi.Tip(excel, "Saves a file for Excel, with a line for each play");
        var buttons = AdUi.Line(Ui.Button("Close", (_, _) => Window!.Close(), minWidth: 80), excel, print);
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(_sum);

        var root = new DockPanel { Margin = new Thickness(16, 12, 16, 14) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(scroll);

        FillAds(ad?.Id);
        if (ad != null) AdDates(ad);
        else { _from.SelectedDate = new DateTime(today.Year, today.Month, 1); }
        _company.SelectionChanged += (_, _) => { if (_filling) return; FillAds(null); Queue(); };
        _ad.SelectionChanged += (_, _) => { if (_filling) return; if (Chosen.Ad is { } a) AdDates(a); Queue(); };
        _from.SelectedDateChanged += (_, _) => Queue();
        _to.SelectedDateChanged += (_, _) => Queue();
        _soon.Tick += (_, _) => { _soon.Stop(); Render(); };
        ads.Changed += Queue;

        Window = AdUi.Win(owner, "Ad report", 820, 760, root, WindowHelp.AdReport);
        Window.MinWidth = 600;
        Window.MinHeight = 400;
        Window.Closed += (_, _) => { _soon.Stop(); ads.Changed -= Queue; };
        Render();
    }

    private static SolidColorBrush Fixed(byte r, byte g, byte b) => new(Color.FromRgb(r, g, b));

    private void Queue() { if (_filling) return; _soon.Stop(); _soon.Start(); }

    private (Guid? Id, string Name, Ad? Ad) Chosen => _ad.SelectedIndex > 0 && _ad.SelectedIndex < _choices.Count ? _choices[_ad.SelectedIndex] : (null, "", null);

    /// <summary>The ads of the chosen company: those in the list, and those that are only in the log any more.</summary>
    private void FillAds(Guid? choose)
    {
        string company = Ui.Picked<string>(_company) ?? "";
        bool Mine(string a, string b) => company.Length == 0 || new[] { a, b }.Any(x => string.Equals(x.Trim(), company, StringComparison.CurrentCultureIgnoreCase));
        var list = _ads.Ads.Where(a => Mine(a.Advertiser, a.Agency)).Select(a => ((Guid?)a.Id, $"{a.Name}  ({AdViews.Dates(a, DateTime.Now)})", (Ad?)a)).ToList();
        foreach (var g in _ads.Log.All.Where(e => _ads.Find(e.AdId) == null && Mine(e.Advertiser, e.Agency)).GroupBy(e => e.AdId))
            list.Add((g.Key, $"{g.Last().Title}  (deleted)", null));
        _choices = new() { (null, company.Length == 0 ? "All ads" : "All its ads", null) };
        _choices.AddRange(list.OrderBy(x => x.Item2, StringComparer.CurrentCultureIgnoreCase));
        _filling = true;
        _ad.Items.Clear();
        foreach (var c in _choices) _ad.Items.Add(c.Name);
        _ad.SelectedIndex = Math.Max(0, _choices.FindIndex(c => c.Id == choose));
        _filling = false;
    }

    /// <summary>From its first day to its last, or to today while it still plays.</summary>
    private void AdDates(Ad a)
    {
        var to = a.End is { } end && end.Date < DateTime.Today ? end.Date : DateTime.Today;
        Dates(a.Start.Date > to ? to : a.Start.Date, to);
    }

    private void Dates(DateTime from, DateTime to)
    {
        _filling = true;
        _from.SelectedDate = from;
        _to.SelectedDate = to;
        _filling = false;
        Queue();
    }

    private IEnumerable<(string, Action?)> DateChoices()
    {
        var today = DateTime.Today;
        var month = new DateTime(today.Year, today.Month, 1);
        if (Chosen.Ad is { } a) yield return ("All days of the ad", () => AdDates(a));
        yield return ("Today", () => Dates(today, today));
        yield return ("Yesterday", () => Dates(today.AddDays(-1), today.AddDays(-1)));
        yield return ("The last 7 days", () => Dates(today.AddDays(-6), today));
        yield return ("This month", () => Dates(month, today));
        yield return ("The month before", () => Dates(month.AddMonths(-1), month.AddDays(-1)));
        yield return ("Everything", () => Dates(_ads.Log.All.Count > 0 ? _ads.Log.All.Min(e => e.Day) : today, today));
    }

    private AdReportAsk Ask()
    {
        DateTime from = (_from.SelectedDate ?? DateTime.Today).Date, to = (_to.SelectedDate ?? DateTime.Today).Date;
        if (to < from) (from, to) = (to, from);
        return new AdReportAsk { Ad = Chosen.Id, Company = Ui.Picked<string>(_company) ?? "", From = from, To = to, ForStation = _forStation.IsChecked == true, EachPlay = _each.IsChecked == true };
    }

    private List<AdReportPart> Parts(AdReportAsk ask) => AdReport.Make(_ads.Log, _ads.Ads, ask, _ads.Options.ApartMinutes);

    // =================================================================== the page, as it is printed

    private static TextBlock T(string text, double size = 12.5, bool bold = false, SolidColorBrush? ink = null)
        => new() { Text = text, FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, Foreground = ink ?? Ink, TextWrapping = TextWrapping.Wrap };

    private void Render()
    {
        var ask = Ask();
        var parts = Parts(ask);
        _page.Children.Clear();
        _rows = 0;

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        if (AdUi.Picture(StationBrand.LogoBytes(), 54) is { } logo)
        {
            logo.Margin = new Thickness(0, 0, 16, 0);
            DockPanel.SetDock(logo, Dock.Left);
            head.Children.Add(logo);
        }
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (_station().Trim() is { Length: > 0 } station) names.Children.Add(T(station, 20, true));
        names.Children.Add(T($"{(ask.ForStation ? "Ad report for the station" : "Ad broadcast report")} — {AdReport.DatesWords(ask.From, ask.To)}", 13.5, true, Pale));
        head.Children.Add(names);
        _page.Children.Add(head);
        _page.Children.Add(new Border { Height = 2, Background = Ink, Margin = new Thickness(0, 0, 0, 12) });

        if (parts.Count == 0) _page.Children.Add(T("Nothing was planned or played between these days."));
        foreach (var p in parts)
        {
            if (_rows > MostRows) break;
            PartUi(p, ask);
        }
        if (_rows > MostRows) _page.Children.Add(T("… The printed page and the Excel file have all of it.", ink: Pale));
        else if (!ask.ForStation && parts.Count > 0 && _ads.Options.ReportNote.Trim() is { Length: > 0 } note)
        {
            var sign = new Border { BorderBrush = Ink, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 5, 0, 0), Margin = new Thickness(0, 46, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 260, Child = T(note) };
            _page.Children.Add(sign);
        }
        int plays = parts.Sum(p => p.Whole), missed = parts.Sum(p => p.Missed + p.Cut);
        _sum.Text = parts.Count == 0 ? "" : $"{plays:N0} play{(plays == 1 ? "" : "s")}{(parts.Count > 1 ? $" of {parts.Count} ads" : "")}{(ask.ForStation ? $" · {parts.Sum(p => p.Planned):N0} planned · {missed:N0} missed or cut short" : "")}";
    }

    private void PartUi(AdReportPart p, AdReportAsk ask)
    {
        var title = T(p.Title, 15, true);
        title.Margin = new Thickness(0, 10, 0, 6);
        _page.Children.Add(title);
        var facts = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int r = 0;
        foreach (var (name, value) in AdReport.Facts(p, ask, _ads.Options))
        {
            facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var n = T(name, ink: Pale);
            n.Margin = new Thickness(0, 1, 18, 1);
            var v = T(value, bold: true);
            Grid.SetRow(n, r);
            Grid.SetRow(v, r++);
            Grid.SetColumn(v, 1);
            facts.Children.Add(n);
            facts.Children.Add(v);
        }
        _page.Children.Add(facts);

        if (ask.EachPlay)
        {
            var w = ask.ForStation ? new double[] { 40, 130, 74, 58, 64, 0 } : new double[] { 40, 150, 90, 0 };
            _page.Children.Add(Row(w, true, false, ask.ForStation ? new[] { "No.", "Day", "Time", "Length", "Planned", "Note" } : new[] { "No.", "Day", "Time", "Length" }));
            int no = 0;
            foreach (var d in p.Days)
                foreach (var e in ask.ForStation ? d.Plays.Concat(d.Others).OrderBy(e => e.When) : d.Plays.AsEnumerable())
                {
                    if (++_rows > MostRows) return;
                    bool ok = e.Result == AdResult.Played;
                    string time = e.Started?.ToString("HH:mm:ss") ?? "–", length = e.Started == null ? "–" : AdReport.Length(e.Heard);
                    _page.Children.Add(Row(w, false, !ok, ask.ForStation ? new[] { ok ? $"{++no}" : "", AdReport.DayText(e.When), time, length, e.Planned?.ToString("HH:mm") ?? "–", AdReport.NoteOf(e) }
                        : new[] { $"{++no}", AdReport.DayText(e.When), time, length }));
                }
            _page.Children.Add(Sum(Row(w, false, false, new[] { $"{p.Whole}", p.Whole == 1 ? "play in all" : "plays in all" }, bold: true)));
            return;
        }
        var cols = ask.ForStation ? new double[] { 118, 56, 54, 0, -1 } : new double[] { 130, 60, 0 };
        _page.Children.Add(Row(cols, true, false, ask.ForStation ? new[] { "Day", "Planned", "Played", "Times", "Note" } : new[] { "Day", "Played", "Times" }));
        foreach (var d in p.Days)
        {
            if (!ask.ForStation && d.Plays.Count == 0) continue;
            if (++_rows > MostRows) return;
            string times = string.Join(", ", d.Plays.Select(e => e.When.ToString(ask.ForStation ? "HH:mm" : "HH:mm:ss")));
            var row = Row(cols, false, false, ask.ForStation ? new[] { AdReport.DayText(d.Day), $"{d.Planned}", $"{d.Played}", times } : new[] { AdReport.DayText(d.Day), $"{d.Plays.Count}", times });
            if (ask.ForStation)
            {
                var notes = new StackPanel();
                foreach (var (bad, text) in AdReport.Notes(d))
                {
                    if (bad.Length > 0) notes.Children.Add(T(bad + text, 11.5, ink: Bad));
                    else notes.Children.Add(T(text, 11.5));
                }
                Grid.SetColumn(notes, 4);
                ((Grid)row.Child!).Children.Add(notes);
            }
            _page.Children.Add(row);
        }
        int days = p.Days.Count(d => d.Plays.Count > 0);
        string on = $"on {days} day{(days == 1 ? "" : "s")}";
        _page.Children.Add(Sum(Row(cols, false, false, ask.ForStation ? new[] { "In all", $"{p.Planned}", $"{p.Played}", on, AdReport.SumNotes(p) } : new[] { "In all", $"{p.Whole}", on }, bold: true)));
    }

    private static Border Sum(Border row)
    {
        row.BorderBrush = Ink;
        row.BorderThickness = new Thickness(0, 1.5, 0, 0);
        return row;
    }

    /// <param name="widths">In pixels; 0 and -1 share the rest.</param>
    private static Border Row(double[] widths, bool head, bool bad, string[] cells, bool bold = false)
    {
        var g = new Grid();
        foreach (double w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w > 0 ? new GridLength(w) : new GridLength(w == 0 ? 1.2 : 1, GridUnitType.Star) });
        for (int i = 0; i < cells.Length && i < widths.Length; i++)
        {
            var t = T(cells[i], 12, head || bold, bad ? Bad : null);
            t.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(t, i);
            g.Children.Add(t);
        }
        return new Border { Child = g, Padding = new Thickness(6, 4, 4, 4), BorderBrush = Rule, BorderThickness = new Thickness(0, 0, 0, 1), Background = head ? Head : Paper };
    }

    // =================================================================== print, Excel

    private void Print()
    {
        var ask = Ask();
        var parts = Parts(ask);
        try
        {
            string dir = Path.Combine(AppSettings.DataDir, "Ad reports");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, AdViews.FileName(ask, parts, TitleOf(parts)) + ".html");
            string html = AdReport.Html(_station(), StationBrand.LogoBytes(), ask, parts, _ads.Options, $"{_madeBy} on {DateTime.Now:d MMM yyyy, HH:mm}");
            // (the browser opens its print window by itself)
            File.WriteAllText(file, html.Replace("</body>", "<script>window.addEventListener('load', () => setTimeout(() => window.print(), 300));</script>\n</body>"), new UTF8Encoding(false));
            AdUi.Open(file);
            _say($"The report is open in the browser: print it there, or choose “Save as PDF”. It is kept as {file}", false);
        }
        catch (Exception ex) { Ui.Warn(Window, "The report could not be made: " + ex.Message); }
    }

    private void Excel()
    {
        var ask = Ask();
        var parts = Parts(ask);
        if (AdUi.SaveAs(Window, "Save the report for Excel", AdViews.FileName(ask, parts, TitleOf(parts)), "Excel (CSV)", "csv") is not { } file) return;
        try
        {
            File.WriteAllText(file, AdReport.Csv(ask, parts), new UTF8Encoding(true));
            _say($"Report saved: {Path.GetFileName(file)}", false);
        }
        catch (Exception ex) { Ui.Warn(Window, "The file could not be written: " + ex.Message + "\n\nIs it open in Excel?"); }
    }

    private string TitleOf(IReadOnlyList<AdReportPart> parts) => parts.Count == 1 ? parts[0].Title : Chosen.Ad?.Name ?? "ad";
}
