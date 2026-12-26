using System.Globalization;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>What became of one play of an ad, or what is to come.</summary>
public enum AdPlay { Coming, Waiting, Skipped, Played, Cut, Missed }

/// <summary>One ad in a break of a day.</summary>
/// <param name="Slot">Still to come, or missed today: it can be skipped or played now.</param>
public sealed record AdDayLine(Guid Id, string Title, string Company, double Seconds, AdPlay State, string Words, AdSlot? Slot);

/// <summary>A break of a day: played, on air or to come.</summary>
public sealed record AdDayBreak(DateTime At, bool ByHand, double Seconds, IReadOnlyList<AdDayLine> Lines)
{
    /// <summary>All of it is still to come.</summary>
    public bool Ahead => Lines.All(l => l.State is AdPlay.Coming or AdPlay.Skipped);
}

/// <summary>What the Ads tab and its windows show, in words (the same in the Windows and the Mac app).</summary>
public static class AdViews
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>"25 Dec – 18 Feb", "from 25 Dec", with the year when it is not this one.</summary>
    public static string Dates(Ad ad, DateTime now)
    {
        string D(DateTime d) => d.ToString(d.Year == now.Year ? "d MMM" : "d MMM yy", En);
        return ad.End is not { } end ? $"from {D(ad.Start)}" : ad.Start.Date == end.Date ? D(ad.Start)
            : (ad.Start.Year, ad.Start.Month) == (end.Year, end.Month) ? $"{ad.Start.Day} – {D(end)}" : $"{D(ad.Start)} – {D(end)}";
    }

    public static string Count(int ads) => ads == 1 ? "1 ad" : $"{ads} ads";

    /// <summary>"after the playing song": how a break comes in.</summary>
    public static string StartWords(AdOptions o) => o.Start switch
    {
        AdStart.CutNext => "exactly at its time, then the next song",
        AdStart.CutResume => "exactly at its time, then the song goes on",
        _ => "after the playing song",
    };

    public static bool TooLong(double seconds, AdOptions o) => o.MaxMinutes > 0 && seconds > o.MaxMinutes * 60 + 0.5;

    /// <summary>"Next break 10:30 · Break jingle · 3 ads · End jingle · 1:55 of 3:00 allowed · after the playing song".</summary>
    public static string NextBreak(AdBreak? b, AdOptions o, DateTime now)
    {
        if (!o.On) return "The ads are off: no ad plays, and every time that passes is written down as missed.";
        if (b == null) return "No ads in the next days.";
        string day = b.At.Date == now.Date ? "" : b.At.Date == now.Date.AddDays(1) ? "tomorrow " : b.At.ToString("ddd ", En);
        var l = new List<string> { $"Next break {day}{b.Label}" };
        static string Jingle(string path) => System.IO.Path.GetFileNameWithoutExtension(path);
        if (o.OpenSound.Length > 0) l.Add(Jingle(o.OpenSound));
        l.Add(Count(b.Count));
        if (o.CloseSound.Length > 0) l.Add(Jingle(o.CloseSound));
        l.Add(AdReport.Length(b.Seconds) + (o.MaxMinutes > 0 ? $" of {o.MaxMinutes}:00 allowed" : ""));
        l.Add(StartWords(o));
        return string.Join(" · ", l);
    }

    /// <summary>The ads for the list: those that play or are to come first (the ones with a problem at the top), ended ones last.</summary>
    /// <param name="show">"" all; "on" what plays now; "waiting"; "ended"; "off" paused or not finished.</param>
    public static List<(Ad Ad, AdStanding Standing)> List(AdService ads, DateTime now, string show, string find)
    {
        var words = find.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool Found(Ad a) => words.All(w => $"{a.Name} {a.Advertiser} {a.Agency} {a.About} {a.OrderNo} {a.Type} {a.Business} {a.MediaShop} {string.Join(' ', a.Own.Values)}"
            .Contains(w, StringComparison.CurrentCultureIgnoreCase));
        static bool Shown(AdState s, string show) => show switch
        {
            "on" => s is AdState.On or AdState.EndsSoon or AdState.Problem,
            "waiting" => s == AdState.Waiting,
            "ended" => s == AdState.Ended,
            "off" => s is AdState.Paused or AdState.Draft,
            _ => true,
        };
        static int Rank(AdState s) => s switch { AdState.Problem => 0, AdState.EndsSoon => 1, AdState.On => 1, AdState.Waiting => 2, AdState.Draft => 3, AdState.Paused => 3, _ => 4 };
        return ads.Ads.Where(Found).Select(a => (Ad: a, Standing: ads.Standing(a, now))).Where(x => Shown(x.Standing.State, show))
            .OrderBy(x => Rank(x.Standing.State)).ThenByDescending(x => x.Standing.State == AdState.Ended ? x.Ad.End : null)
            .ThenBy(x => x.Ad.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>The breaks of a day, in order: what played and what did not (from the log), what waits now, and what is to come.</summary>
    public static List<AdDayBreak> Day(AdService ads, DateTime day, DateTime now)
    {
        day = day.Date;
        var breaks = new SortedDictionary<(DateTime At, bool ByHand), List<AdDayLine>>();
        void Put(DateTime at, bool hand, AdDayLine l)
        {
            if (!breaks.TryGetValue((at, hand), out var lines)) breaks[(at, hand)] = lines = new();
            lines.Add(l);
        }
        static string Company(string a, string b) => string.Join(" · ", new[] { a, b }.Where(x => x.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase));

        var log = ads.Log.All.Where(e => e.Day == day).ToList();
        foreach (var g in log.Where(e => e.Planned != null).GroupBy(e => (e.AdId, At: e.Planned!.Value)))
        {
            if (ads.IsWaiting(g.Key.AdId, g.Key.At)) continue;                 // (missed before, and playing now: shown as that)
            var e = g.LastOrDefault(x => x.Result == AdResult.Played) ?? g.Last();
            var ad = ads.Find(e.AdId);
            var again = ads.Data.MakeUps.FirstOrDefault(m => m.Ad == e.AdId && m.Planned == g.Key.At);
            string words = e.Result switch
            {
                AdResult.Played => $"played {e.Started:HH:mm:ss}{(e.MadeUp ? ", made up" : "")}",
                AdResult.Cut => $"cut short after {AdReport.Length(e.Heard)}{(e.Why.Length > 0 ? ": " + e.Why : "")}",
                _ => "missed" + (e.Why.Length > 0 ? ": " + e.Why : ""),
            } + (e.Result != AdResult.Played && again != null ? $" · plays again at {again.At:HH:mm}" : "");
            // (what was missed today can still be played by hand)
            var slot = e.Result != AdResult.Played && ad is { Status: AdStatus.On } && day == now.Date ? new AdSlot { Ad = ad, Planned = g.Key.At, MadeUp = true } : null;
            Put(g.Key.At, false, new AdDayLine(e.AdId, e.Title, Company(e.Advertiser, e.Agency), e.Length, e.Result switch { AdResult.Played => AdPlay.Played, AdResult.Cut => AdPlay.Cut, _ => AdPlay.Missed }, words, slot));
        }
        foreach (var e in log.Where(e => e.Planned == null && e.Started != null))
            Put(e.Started!.Value, true, new AdDayLine(e.AdId, e.Title, Company(e.Advertiser, e.Agency), e.Length, e.Result == AdResult.Played ? AdPlay.Played : AdPlay.Cut,
                e.Result == AdResult.Played ? $"played {e.Started:HH:mm:ss}" : $"cut short after {AdReport.Length(e.Heard)}{(e.Why.Length > 0 ? ": " + e.Why : "")}", null));
        foreach (var s in ads.Waiting.Where(s => (s.Planned ?? now).Date == day))
            Put(s.Planned ?? now, s.Planned == null, new AdDayLine(s.Ad.Id, s.Ad.Name, s.Ad.Company, s.Ad.Seconds, AdPlay.Waiting, "waits for its turn, or plays now", null));
        if (day >= now.Date)
            foreach (var b in ads.Breaks(day == now.Date ? now.AddSeconds(-1) : day.AddTicks(-1), day.AddDays(1).AddTicks(-1)))
                foreach (var s in b.Slots)
                    Put(b.At, false, new AdDayLine(s.Ad.Id, s.Ad.Name, s.Ad.Company, s.Ad.Seconds, s.Skipped ? AdPlay.Skipped : AdPlay.Coming,
                        s.Skipped ? "skipped: it does not play" : s.MadeUp ? $"to come, made up for {s.Planned:HH:mm}" : !ads.Options.On ? "the ads are off" : "to come", s));
        var o = ads.Options;
        double jingles = (o.OpenSound.Length > 0 ? o.OpenSeconds : 0) + (o.CloseSound.Length > 0 ? o.CloseSeconds : 0);
        return breaks.Select(kv => new AdDayBreak(kv.Key.At, kv.Key.ByHand,
            kv.Value.Where(l => l.State is not (AdPlay.Skipped or AdPlay.Missed)).Sum(l => l.Seconds) is > 0 and var secs ? secs + jingles : 0, kv.Value)).ToList();
    }

    /// <summary>"2 plays were missed today; 1 plays again later": "" when all went well (what was skipped by hand is not missed).</summary>
    public static string MissedToday(IReadOnlyList<AdDayBreak> today, AdService ads)
    {
        var lines = today.SelectMany(b => b.Lines).Where(l => l.State is AdPlay.Missed or AdPlay.Cut && !l.Words.EndsWith(AdService.SkippedWords, StringComparison.Ordinal)).ToList();
        if (lines.Count == 0) return "";
        int again = lines.Count(l => l.Slot != null && ads.Data.MakeUps.Any(m => m.Ad == l.Id && m.Planned == l.Slot.Planned));
        return $"{lines.Count} play{(lines.Count == 1 ? " was" : "s were")} missed or cut short today" + (again == 0 ? "" : again == lines.Count ? (again == 1 ? "; it plays again later" : "; they play again later") : $"; {again} of them play{(again == 1 ? "s" : "")} again later");
    }

    /// <summary>"12 played · 2 missed · 20 to come".</summary>
    public static string DaySum(IReadOnlyList<AdDayBreak> day)
    {
        var lines = day.SelectMany(b => b.Lines).ToList();
        if (lines.Count == 0) return "No ads on this day";
        int N(params AdPlay[] s) => lines.Count(l => s.Contains(l.State));
        var l = new List<string>();
        void Add(int n, string words) { if (n > 0) l.Add($"{n} {words}"); }
        Add(N(AdPlay.Played), "played");
        Add(N(AdPlay.Missed), "missed");
        Add(N(AdPlay.Cut), "cut short");
        Add(N(AdPlay.Waiting), "on air or waiting");
        Add(N(AdPlay.Coming), "to come");
        Add(N(AdPlay.Skipped), "skipped");
        return string.Join(" · ", l);
    }

    /// <summary>Which other ads play at the same times as this one (minute of the day → their names and seconds), on a day they share.</summary>
    public static Dictionary<int, List<Ad>> Others(AdService ads, Ad ad)
    {
        var at = new Dictionary<int, List<Ad>>();
        var days = ad.Times.Aggregate(DayFlags.None, (d, t) => d | t.Days);
        foreach (var o in ads.Ads.Where(a => a.Id != ad.Id && a.Status == AdStatus.On && (ad.End is not { } end || a.Start.Date <= end.Date) && (a.End is not { } e || e.Date >= ad.Start.Date)))
            foreach (int m in o.Times.Where(t => (t.Days & days) != 0).SelectMany(t => t.At).Distinct())
            {
                if (!at.TryGetValue(m, out var l)) at[m] = l = new();
                l.Add(o);
            }
        return at;
    }

    /// <summary>"At 10:30 the break grows to 3:40 (3:00 allowed)": the times of an ad that make a break too long ("" when none does).</summary>
    public static string Crowded(AdService ads, Ad ad)
    {
        var o = ads.Options;
        if (o.MaxMinutes <= 0 || ad.Seconds <= 0) return "";
        double jingles = (o.OpenSound.Length > 0 ? o.OpenSeconds : 0) + (o.CloseSound.Length > 0 ? o.CloseSeconds : 0);
        var others = Others(ads, ad);
        var list = ad.Times.SelectMany(t => t.At).Distinct().Order().Select(m => (At: m, Seconds: ad.Seconds + jingles + (others.TryGetValue(m, out var l) ? l.Sum(a => a.Seconds) : 0)))
            .Where(x => TooLong(x.Seconds, o)).ToList();
        if (list.Count == 0) return "";
        var first = list[0];
        return $"At {DayTime.Text(first.At)}{(list.Count > 1 ? $" and {list.Count - 1} more time{(list.Count == 2 ? "" : "s")}" : "")} the break grows to {AdReport.Length(first.Seconds)} ({o.MaxMinutes}:00 allowed)";
    }

    /// <summary>The report's name for a file: "Ad report New rice 45 sec 2026-12-25 to 2027-02-18".</summary>
    public static string FileName(AdReportAsk ask, IReadOnlyList<AdReportPart> parts, string adTitle)
    {
        string who = ask.Ad != null ? adTitle : ask.Company.Length > 0 ? ask.Company : "all ads";
        if (who.Length > 80) who = who[..80].Trim();
        string name = $"Ad report{(ask.ForStation ? " (station)" : "")} {who} {ask.From:yyyy-MM-dd}{(ask.To.Date == ask.From.Date ? "" : $" to {ask.To:yyyy-MM-dd}")}";
        foreach (char c in System.IO.Path.GetInvalidFileNameChars().Concat("\\/:*?\"<>|")) name = name.Replace(c, ' ');
        return name.Trim();
    }
}
