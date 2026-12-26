using System.Globalization;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>Times of day for an ad: typed ones, and "choose times for me".</summary>
public static class AdTimesOfDay
{
    /// <summary>
    /// So many times a day between two times, evenly: on whole hours if they are enough, else on half hours, and so on down to every
    /// 5 minutes — so the ads of a station meet in the same breaks.
    /// </summary>
    public static List<int> Spread(int count, int from, int to)
    {
        from = Math.Clamp(from, 0, DayTime.Day - 1);
        to = Math.Clamp(to, from, DayTime.Day - 1);
        List<int> slots = new();
        foreach (int step in new[] { 60, 30, 20, 15, 10, 5 })
        {
            slots.Clear();
            for (int m = (from + step - 1) / step * step; m <= to; m += step) slots.Add(m);
            if (slots.Count >= count) break;
        }
        if (slots.Count == 0) slots.Add(from);
        count = Math.Clamp(count, 1, slots.Count);
        if (count == 1) return new() { slots[0] };
        return Enumerable.Range(0, count).Select(i => slots[(int)Math.Round(i * (slots.Count - 1.0) / (count - 1), MidpointRounding.AwayFromZero)]).Distinct().ToList();
    }

    /// <summary>"7:30, 8, 14.15, 2 pm": the times in it (minutes), and what could not be read.</summary>
    public static (List<int> Times, List<string> Bad) Parse(string text)
    {
        var times = new List<int>();
        var bad = new List<string>();
        foreach (var raw in System.Text.RegularExpressions.Regex.Replace(text ?? "", @"\s+(?=[ap]\.?m)", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                     .Split(new[] { ',', ';', ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var m = System.Text.RegularExpressions.Regex.Match(raw, @"^(\d{1,2})(?:[:.](\d{2}))?([ap]\.?m\.?)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            int h = m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 99, min = m.Success && m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            if (m.Success && m.Groups[3].Success)
            {
                if (h is < 1 or > 12) h = 99;
                else h = h % 12 + (m.Groups[3].Value[0] is 'p' or 'P' ? 12 : 0);
            }
            if (h > 23 || min > 59) bad.Add(raw);
            else times.Add(h * 60 + min);
        }
        return (times.Distinct().Order().ToList(), bad);
    }

    /// <summary>How many times it plays from a day on, up to a last day (null: no last day, so it can't be said).</summary>
    public static int? CountDays(Ad ad, DateTime from)
    {
        if (ad.End is not { } end) return null;
        var first = from.Date > ad.Start.Date ? from.Date : ad.Start.Date;
        int days = (end.Date - first).Days + 1;
        if (days <= 0) return 0;
        int total = 0;
        for (int i = 0; i < Math.Min(days, 7); i++) total += ad.TimesOn(first.AddDays(i)).Count * ((days - 1 - i) / 7 + 1);
        return total;
    }

    /// <summary>"8 times a day × 56 days = 448 plays", for the ad window.</summary>
    public static string TotalWords(Ad ad)
    {
        var sets = ad.Times.Where(t => t.At.Count > 0 && t.Days != DayFlags.None).ToList();
        if (sets.Count == 0) return "No times yet";
        static string N(int n) => n == 1 ? "once" : $"{n} times";
        string day = sets.Count == 1 ? $"{N(sets[0].At.Count)} a day" : string.Join(" · ", sets.Select(s => $"{DayWords(s.Days)} {N(s.At.Count)}"));
        if (CountDays(ad, ad.Start) is not { } total) return $"{day}, until you stop it";
        int days = Enumerable.Range(0, Math.Clamp((ad.End!.Value.Date - ad.Start.Date).Days + 1, 0, 20000)).Count(i => ad.TimesOn(ad.Start.Date.AddDays(i)).Count > 0);
        string all = total == 1 ? "1 play" : $"{total:N0} plays";
        if (ad.MostPlays > 0 && ad.MostPlays < total) all += $", but no more than {ad.MostPlays:N0}";
        return sets.Count == 1 ? $"{day} × {days} day{(days == 1 ? "" : "s")} = {all}" : $"{day} — {all} on {days} day{(days == 1 ? "" : "s")}";
    }

    /// <summary>"Every day", "Mon–Fri", "Sat, Sun".</summary>
    public static string DayWords(DayFlags days)
    {
        if (days == DayFlags.All) return "Every day";
        if (days == DayFlags.None) return "No day";
        string[] names = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
        var parts = new List<string>();
        for (int i = 0; i < 7; i++)
        {
            if (!days.HasFlag(DayTime.Flag(i))) continue;
            int j = i;
            while (j + 1 < 7 && days.HasFlag(DayTime.Flag(j + 1))) j++;
            parts.Add(j - i >= 2 ? $"{names[i]}–{names[j]}" : j > i ? $"{names[i]}, {names[j]}" : names[i]);
            i = j;
        }
        return string.Join(", ", parts);
    }
}
