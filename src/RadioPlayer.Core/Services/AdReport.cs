using System.Globalization;
using System.Net;
using System.Text;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>What a report is about: one ad, all ads of a company, or all ads; between two days; for the company or for the station.</summary>
public sealed class AdReportAsk
{
    /// <summary>One ad; null: those of <see cref="Company"/>, or (when that is empty) all.</summary>
    public Guid? Ad { get; init; }
    public string Company { get; init; } = "";
    public DateTime From { get; init; }
    public DateTime To { get; init; }
    /// <summary>The station's own version: what was planned, missed, cut short, made up, played by hand, and the same ad again too soon.</summary>
    public bool ForStation { get; init; }
    /// <summary>One line for each play (else one line for each day, with its times).</summary>
    public bool EachPlay { get; init; }
}

/// <summary>One day of one ad.</summary>
public sealed record AdReportDay(DateTime Day, int Planned, int Played, int MadeUp, int Cut, int Missed, int ByHand, IReadOnlyList<AdLogEntry> Plays, IReadOnlyList<AdLogEntry> Others,
                                 IReadOnlyList<(DateTime First, DateTime Again)> TooSoon);

/// <summary>One ad in a report: its days, and what it comes to.</summary>
public sealed record AdReportPart(Guid Id, string Title, string Advertiser, string Agency, Ad? Ad, double Seconds, IReadOnlyList<AdReportDay> Days)
{
    public int Planned => Days.Sum(d => d.Planned);
    public int Played => Days.Sum(d => d.Played);
    public int MadeUp => Days.Sum(d => d.MadeUp);
    public int Cut => Days.Sum(d => d.Cut);
    public int Missed => Days.Sum(d => d.Missed);
    public int ByHand => Days.Sum(d => d.ByHand);
    /// <summary>Everything heard whole: the planned times and those by hand.</summary>
    public int Whole => Played + ByHand;
}

/// <summary>
/// The report of what was really broadcast, made from the ads log: for the company (how often and when), and for the station (what was
/// planned, what is missing and why). A page to print or save as PDF, and a table for Excel.
/// </summary>
public static class AdReport
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");

    public static List<AdReportPart> Make(AdLog log, IReadOnlyList<Ad> ads, AdReportAsk ask, int apartMinutes)
    {
        bool Mine(string advertiser, string agency) => ask.Company.Length == 0 || Same(advertiser, ask.Company) || Same(agency, ask.Company);
        var from = ask.From.Date;
        var to = ask.To.Date;
        var parts = new List<AdReportPart>();
        foreach (var g in log.All.Where(e => e.Day >= from && e.Day <= to && (ask.Ad == null || e.AdId == ask.Ad)).GroupBy(e => e.AdId))
        {
            var ad = ads.FirstOrDefault(a => a.Id == g.Key);
            var last = g.Last();                                      // (an ad taken out of the list: as it was called then)
            string advertiser = ad?.Advertiser.Trim() ?? last.Advertiser, agency = ad?.Agency.Trim() ?? last.Agency;
            if (ask.Ad == null && !Mine(advertiser, agency)) continue;
            var days = g.GroupBy(e => e.Day).OrderBy(d => d.Key).Select(d => Day(d.Key, d.ToList(), apartMinutes)).ToList();
            double secs = ad?.Seconds is > 0 and var s ? s : g.Max(e => e.Length);
            parts.Add(new AdReportPart(g.Key, ad?.Name ?? last.Title, advertiser, agency, ad, secs, days));
        }
        return parts.OrderBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.CurrentCultureIgnoreCase);

    private static AdReportDay Day(DateTime day, List<AdLogEntry> all, int apart)
    {
        // a planned time can have several lines: missed, then made up — what counts is the best of them
        var planned = all.Where(e => e.Planned != null).GroupBy(e => e.Planned!.Value)
            .Select(g => g.FirstOrDefault(e => e.Result == AdResult.Played) ?? g.LastOrDefault(e => e.Result == AdResult.Cut) ?? g.Last()).ToList();
        var hand = all.Where(e => e.Planned == null).ToList();
        var plays = planned.Where(e => e.Result == AdResult.Played).Concat(hand.Where(e => e.Result == AdResult.Played)).OrderBy(e => e.When).ToList();
        var others = planned.Where(e => e.Result != AdResult.Played).Concat(hand.Where(e => e.Result != AdResult.Played)).OrderBy(e => e.When).ToList();
        var soon = new List<(DateTime, DateTime)>();
        for (int i = 1; i < plays.Count; i++)
            if ((plays[i].When - plays[i - 1].When).TotalMinutes < Math.Min(apart, 5)) soon.Add((plays[i - 1].When, plays[i].When));
        return new AdReportDay(day, planned.Count, plays.Count(e => e.Planned != null), plays.Count(e => e.MadeUp && e.Planned != null), others.Count(e => e.Result == AdResult.Cut),
                               others.Count(e => e.Result == AdResult.Missed), plays.Count(e => e.Planned == null), plays, others, soon);
    }

    // ================================================================ the page

    public static string DatesWords(DateTime from, DateTime to)
        => from.Date == to.Date ? from.ToString("d MMMM yyyy", En)
         : from.Year == to.Year && from.Month == to.Month ? $"{from.Day} – {to.ToString("d MMMM yyyy", En)}"
         : from.Year == to.Year ? $"{from.ToString("d MMMM", En)} – {to.ToString("d MMMM yyyy", En)}"
         : $"{from.ToString("d MMMM yyyy", En)} – {to.ToString("d MMMM yyyy", En)}";

    public static string Length(double seconds) => $"{(int)Math.Round(seconds) / 60}:{(int)Math.Round(seconds) % 60:00}";

    public static string Html(string station, byte[]? logoPng, AdReportAsk ask, IReadOnlyList<AdReportPart> parts, AdOptions options, string madeBy)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        string name = station.Trim(), title = ask.ForStation ? "Ad report for the station" : "Ad broadcast report", dates = DatesWords(ask.From, ask.To);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n<title>")
          .Append(E(string.Join(" — ", new[] { name, parts.Count == 1 ? parts[0].Title : ask.Company, title, dates }.Where(x => x.Length > 0)))).Append("</title>\n");
        sb.Append("""
<style>
  body { font-family: "Segoe UI", -apple-system, "Noto Sans Telugu", "Noto Sans Devanagari", Helvetica, Arial, sans-serif; color: #1d2430; margin: 28px; font-size: 13px; }
  header { display: flex; align-items: center; gap: 18px; border-bottom: 2px solid #1d2430; padding-bottom: 14px; margin-bottom: 16px; }
  header img { max-height: 72px; max-width: 200px; }
  h1 { font-size: 24px; margin: 0; }
  h2 { font-size: 15px; font-weight: 600; margin: 4px 0 0; color: #445064; }
  h3 { font-size: 16px; margin: 22px 0 8px; }
  dl { display: grid; grid-template-columns: max-content 1fr; gap: 3px 16px; margin: 0 0 12px; }
  dt { color: #667085; } dd { margin: 0; font-weight: 600; }
  table { border-collapse: collapse; width: 100%; }
  th, td { text-align: left; padding: 5px 8px; border-bottom: 1px solid #d3dae3; vertical-align: top; }
  th { background: #eef1f5; font-weight: 600; }
  td.n, th.n { text-align: right; white-space: nowrap; }
  td.day { white-space: nowrap; }
  tr.sum td { font-weight: 700; border-top: 2px solid #1d2430; border-bottom: none; }
  tr { page-break-inside: avoid; }
  .bad { color: #b42318; } .note { color: #667085; font-size: 12px; }
  .sign { margin-top: 56px; display: flex; justify-content: space-between; page-break-inside: avoid; }
  .sign span { border-top: 1px solid #1d2430; padding-top: 6px; min-width: 260px; }
  footer { margin-top: 16px; color: #667085; font-size: 11px; }
  @media print { body { margin: 10mm; } th { background: #eef1f5 !important; -webkit-print-color-adjust: exact; print-color-adjust: exact; } }
</style>
</head>
<body>
<header>

""");
        if (logoPng is { Length: > 0 }) sb.Append("  <img alt=\"\" src=\"data:image/png;base64,").Append(Convert.ToBase64String(logoPng)).Append("\">\n");
        sb.Append("  <div>\n");
        if (name.Length > 0) sb.Append("    <h1>").Append(E(name)).Append("</h1>\n");
        sb.Append("    <h2>").Append(E(title)).Append(" — ").Append(E(dates)).Append("</h2>\n  </div>\n</header>\n");
        if (parts.Count == 0) sb.Append("<p>Nothing was planned or played between these days.</p>\n");

        foreach (var p in parts)
        {
            sb.Append("<h3>").Append(E(p.Title)).Append("</h3>\n<dl>\n");
            foreach (var (what, value) in Facts(p, ask, options)) sb.Append("<dt>").Append(E(what)).Append("</dt><dd>").Append(E(value)).Append("</dd>\n");
            sb.Append("</dl>\n<table>\n<thead><tr>");

            if (ask.EachPlay)
            {
                sb.Append("<th class=\"n\">No.</th><th>Day</th><th>Time</th><th class=\"n\">Length</th>").Append(ask.ForStation ? "<th>Planned</th><th>Note</th>" : "").Append("</tr></thead>\n<tbody>\n");
                int no = 0;
                foreach (var d in p.Days)
                    foreach (var e in (ask.ForStation ? d.Plays.Concat(d.Others).OrderBy(e => e.When) : d.Plays.AsEnumerable()))
                    {
                        bool ok = e.Result == AdResult.Played;
                        sb.Append("<tr><td class=\"n\">").Append(ok ? (++no).ToString() : "").Append("</td><td class=\"day\">").Append(E(e.When.ToString("ddd d MMM yyyy", En))).Append("</td><td>")
                          .Append(e.Started?.ToString("HH:mm:ss") ?? "–").Append("</td><td class=\"n\">").Append(e.Started == null ? "–" : Length(e.Heard)).Append("</td>");
                        if (ask.ForStation) sb.Append("<td>").Append(e.Planned?.ToString("HH:mm") ?? "–").Append("</td><td").Append(ok ? "" : " class=\"bad\"").Append('>').Append(E(NoteOf(e))).Append("</td>");
                        sb.Append("</tr>\n");
                    }
                sb.Append("<tr class=\"sum\"><td class=\"n\">").Append(p.Whole).Append("</td><td colspan=\"").Append(ask.ForStation ? 5 : 3).Append("\">play").Append(p.Whole == 1 ? "" : "s").Append(" in all</td></tr>\n");
            }
            else
            {
                sb.Append("<th>Day</th>").Append(ask.ForStation ? "<th class=\"n\">Planned</th>" : "").Append("<th class=\"n\">Played</th><th>Times</th>").Append(ask.ForStation ? "<th>Note</th>" : "").Append("</tr></thead>\n<tbody>\n");
                foreach (var d in p.Days)
                {
                    if (!ask.ForStation && d.Plays.Count == 0) continue;
                    sb.Append("<tr><td class=\"day\">").Append(E(d.Day.ToString("ddd d MMM yyyy", En))).Append("</td>");
                    if (ask.ForStation) sb.Append("<td class=\"n\">").Append(d.Planned).Append("</td>");
                    sb.Append("<td class=\"n\">").Append(ask.ForStation ? d.Played : d.Plays.Count).Append("</td><td>").Append(E(string.Join(", ", d.Plays.Select(e => e.When.ToString(ask.ForStation ? "HH:mm" : "HH:mm:ss"))))).Append("</td>");
                    if (ask.ForStation) sb.Append("<td>").Append(string.Join("<br>", Notes(d).Select(n => (n.Bad.Length > 0 ? $"<span class=\"bad\">{E(n.Bad)}</span>" : "") + E(n.Text)))).Append("</td>");
                    sb.Append("</tr>\n");
                }
                sb.Append("<tr class=\"sum\"><td>In all</td>");
                if (ask.ForStation) sb.Append("<td class=\"n\">").Append(p.Planned).Append("</td>");
                sb.Append("<td class=\"n\">").Append(ask.ForStation ? p.Played : p.Whole).Append("</td><td>");
                int days = p.Days.Count(d => d.Plays.Count > 0);
                sb.Append("on ").Append(days).Append(days == 1 ? " day" : " days").Append("</td>");
                if (ask.ForStation) sb.Append("<td>").Append(E(SumNotes(p))).Append("</td>");
                sb.Append("</tr>\n");
            }
            sb.Append("</tbody>\n</table>\n");
        }
        if (parts.Count > 1) sb.Append("<h3>All ads together: ").Append(parts.Sum(p => p.Whole)).Append(" plays").Append(ask.ForStation ? $" · {parts.Sum(p => p.Played)} of {parts.Sum(p => p.Planned)} planned" : "").Append("</h3>\n");
        if (!ask.ForStation && options.ReportNote.Trim().Length > 0) sb.Append("<div class=\"sign\"><span>").Append(E(options.ReportNote.Trim())).Append("</span><span>Date:</span></div>\n");
        sb.Append("<footer>").Append(E(madeBy)).Append("</footer>\n</body>\n</html>\n");
        return sb.ToString();
    }

    /// <summary>What stands above an ad's table: the fields that are ticked for the report, its length, dates and plays.</summary>
    public static List<(string Name, string Value)> Facts(AdReportPart p, AdReportAsk ask, AdOptions options)
    {
        var l = new List<(string, string)>();
        void Row(string what, string? value) { if (!string.IsNullOrWhiteSpace(value)) l.Add((what, value.Trim())); }
        foreach (var f in options.Fields.Where(f => f.OnReport))
            Row(f.Key switch { "advertiser" => "Advertiser", "agency" => "Agency", _ => f.Name }, p.Ad != null ? ValueOf(p.Ad, f) : f.Key == "advertiser" ? p.Advertiser : f.Key == "agency" ? p.Agency : "");
        Row("Length", p.Seconds > 0 ? Length(p.Seconds) : "");
        if (p.Ad is { } a) Row("Dates of the ad", a.End is { } end ? DatesWords(a.Start, end) : "from " + a.Start.ToString("d MMMM yyyy", En));
        Row("Played", ask.ForStation ? $"{p.Played} of {p.Planned} planned{(p.ByHand > 0 ? $", and {p.ByHand} by hand" : "")}" : $"{p.Whole} time{(p.Whole == 1 ? "" : "s")}");
        return l;
    }

    public static string DayText(DateTime day) => day.ToString("ddd d MMM yyyy", En);

    public static string SumNotes(AdReportPart p)
    {
        var l = new List<string>();
        if (p.MadeUp > 0) l.Add($"{p.MadeUp} made up at another time");
        if (p.Missed > 0) l.Add($"{p.Missed} missed");
        if (p.Cut > 0) l.Add($"{p.Cut} cut short");
        if (p.ByHand > 0) l.Add($"{p.ByHand} by hand");
        return l.Count == 0 ? "nothing missed" : string.Join(", ", l);
    }

    /// <summary>What went otherwise than planned on a day: what is wrong (in red), and the rest.</summary>
    public static List<(string Bad, string Text)> Notes(AdReportDay d)
    {
        var l = new List<(string, string)>();
        foreach (var g in d.Others.Where(o => o.Planned != null).GroupBy(o => (o.Result, o.Why)))
            l.Add(($"{(g.Key.Result == AdResult.Cut ? "Cut short" : "Missed")} {string.Join(", ", g.Select(o => o.Planned!.Value.ToString("HH:mm")))}", g.Key.Why.Length > 0 ? ": " + g.Key.Why : ""));
        foreach (var m in d.Plays.Where(p => p.MadeUp && p.Planned != null)) l.Add(("", $"{m.Planned:HH:mm} made up at {m.When:HH:mm}"));
        if (d.ByHand > 0) l.Add(("", $"{d.ByHand} by hand ({string.Join(", ", d.Plays.Where(p => p.Planned == null).Select(p => p.When.ToString("HH:mm")))})"));
        foreach (var (first, again) in d.TooSoon) l.Add(($"Again too soon: {first:HH:mm} and {again:HH:mm}", ""));
        return l;
    }

    public static string NoteOf(AdLogEntry e)
        => e.Result == AdResult.Missed ? "missed" + (e.Why.Length > 0 ? ": " + e.Why : "")
         : e.Result == AdResult.Cut ? $"cut short{(e.Why.Length > 0 ? ": " + e.Why : "")} ({Length(e.Heard)} of {Length(e.Length)})"
         : e.Planned == null ? "by hand" : e.MadeUp ? "made up" : "";

    /// <summary>A field of an ad in words (own fields too).</summary>
    public static string ValueOf(Ad a, AdField f) => f.IsOwn ? OwnValue(a, f) : f.Key switch
    {
        "advertiser" => a.Advertiser, "agency" => a.Agency, "about" => a.About, "order" => a.OrderNo, "type" => a.Type, "business" => a.Business, "contact" => a.Contact, "cost" => a.Cost,
        "mediashop" => a.MediaShop, "place" => a.Place switch { AdPlace.First => "First", AdPlace.Last => "Last", _ => "Any" }, "most" => a.MostPlays > 0 ? a.MostPlays.ToString() : "", "notes" => a.Notes, _ => "",
    };

    private static string OwnValue(Ad a, AdField f)
    {
        string v = a.Own.TryGetValue(f.Key, out var x) ? x : "";
        if (f.Kind == AdFieldKind.YesNo) return v == "yes" ? "Yes" : "";
        return f.Kind == AdFieldKind.Date && DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("d MMMM yyyy", En) : v;
    }

    // ================================================================ for Excel

    /// <summary>A line for each play (for the station also what did not play), for Excel; write it as UTF-8 with its mark.</summary>
    public static string Csv(AdReportAsk ask, IReadOnlyList<AdReportPart> parts)
    {
        var sb = new StringBuilder();
        void Line(params string[] f) => sb.Append(string.Join(',', f.Select(AdLog.Field))).Append("\r\n");
        if (ask.ForStation) Line("Day", "Planned time", "Played time", "Result", "Heard (s)", "Length (s)", "Ad", "Advertiser", "Agency", "Sound file", "Note");
        else Line("Day", "Weekday", "Time", "Length (s)", "Ad", "Advertiser", "Agency");
        var inv = CultureInfo.InvariantCulture;
        static string N(double v) => Math.Round(v, 1).ToString(CultureInfo.InvariantCulture);
        foreach (var p in parts)
            foreach (var d in p.Days)
                foreach (var e in (ask.ForStation ? d.Plays.Concat(d.Others).OrderBy(x => x.When) : d.Plays.AsEnumerable()))
                    if (ask.ForStation)
                        Line(d.Day.ToString("yyyy-MM-dd", inv), e.Planned?.ToString("HH:mm", inv) ?? "", e.Started?.ToString("HH:mm:ss", inv) ?? "", e.Result switch { AdResult.Played => "played", AdResult.Cut => "cut short", _ => "missed" },
                             N(e.Heard), N(e.Length), p.Title, p.Advertiser, p.Agency, e.File, NoteOf(e));
                    else Line(e.When.ToString("yyyy-MM-dd", inv), e.When.ToString("dddd", En), e.When.ToString("HH:mm:ss", inv), N(e.Heard), p.Title, p.Advertiser, p.Agency);
        return sb.ToString();
    }
}
