using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RadioPlayer.Core.Services;

/// <summary>
/// The schedule log (BK Audio Player's): a plain text file a month ("Schedule log" in the data folder) that says what each schedule
/// did — when it started and ended (▶ ■), each song played (♪, from–to) or skipped (⤼, and why), songs and times skipped beforehand
/// in Coming up, swaps, folders that couldn't be read, new rounds. For people to read (Scheduler › History, or the file itself).
/// Kept for 24 months.
/// </summary>
public sealed class ScheduleLog
{
    public const int KeepMonths = 24;
    private readonly Func<DateTime> _now;
    private readonly object _sync = new();
    private string? _lastDay;
    private string? _cleanedMonth;

    public string Dir { get; }

    /// <summary>Raised after lines were written (on the writer's thread).</summary>
    public event Action? Written;

    public ScheduleLog(string dir, Func<DateTime>? now = null)
    {
        Dir = dir;
        _now = now ?? (() => DateTime.Now);
    }

    public string FileFor(DateTime d) => Path.Combine(Dir, $"{d:yyyy-MM}.txt");
    public string CurrentFile => FileFor(_now());

    /// <summary>Lines, each with the time in front (an indented line is a detail of the line above it); a day header when the day changes.</summary>
    public void Write(params string[] lines)
    {
        var list = lines.Where(l => !string.IsNullOrEmpty(l)).Select(l => Regex.Replace(l, "[\r\n]+", " ")).ToList();
        if (list.Count == 0) return;
        var at = _now();
        lock (_sync)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var file = FileFor(at);
                _lastDay ??= LastDayIn(file);
                var sb = new StringBuilder();
                string day = at.ToString("yyyy-MM-dd");
                if (_lastDay != day)
                {
                    if (!string.IsNullOrEmpty(_lastDay) && File.Exists(file)) sb.Append('\n');
                    sb.Append("──────── ").Append(DayTitle(at)).Append(" ────────\n");
                    _lastDay = day;
                }
                foreach (var l in list) sb.Append(at.ToString("HH:mm:ss")).Append("  ").Append(l).Append('\n');
                File.AppendAllText(file, sb.ToString(), new UTF8Encoding(false));
                Clean(at);
            }
            catch { /* the log must never stop the music */ }
        }
        Written?.Invoke();
    }

    public static string DayTitle(DateTime d) => d.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>The last day header of a file ("" when there is none).</summary>
    private static string LastDayIn(string file)
    {
        try
        {
            if (!File.Exists(file)) return "";
            var text = File.ReadAllText(file);
            var heads = Regex.Matches(text, @"──── \w+ (\d+) (\w+) (\d{4}) ────");
            if (heads.Count == 0) return "";
            var h = heads[^1];
            return DateTime.TryParseExact($"{h.Groups[1].Value} {h.Groups[2].Value} {h.Groups[3].Value}", "d MMMM yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var d) ? d.ToString("yyyy-MM-dd") : "";
        }
        catch { return ""; }
    }

    /// <summary>Months older than <see cref="KeepMonths"/> are removed (once a month).</summary>
    private void Clean(DateTime now)
    {
        string month = now.ToString("yyyy-MM");
        if (_cleanedMonth == month) return;
        _cleanedMonth = month;
        var oldest = new DateTime(now.Year, now.Month, 1).AddMonths(-KeepMonths);
        foreach (var f in Directory.EnumerateFiles(Dir, "*.txt"))
        {
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m) && m < oldest)
                try { File.Delete(f); } catch { }
        }
    }

    /// <summary>One line of the log as History shows it: its day, its time and its text.</summary>
    public sealed record Line(DateTime Day, string Time, string Text)
    {
        public bool IsDetail => Text.StartsWith(' ');
    }

    /// <summary>The lines of the last <paramref name="months"/> months, newest file last.</summary>
    public IReadOnlyList<Line> Read(int months = 2)
    {
        var outList = new List<Line>();
        var now = _now();
        for (int m = months - 1; m >= 0; m--)
        {
            var file = FileFor(now.AddMonths(-m));
            string[] lines;
            try { if (!File.Exists(file)) continue; lines = File.ReadAllLines(file); }
            catch { continue; }
            DateTime day = new(now.AddMonths(-m).Year, now.AddMonths(-m).Month, 1);
            foreach (var raw in lines)
            {
                if (raw.Length == 0) continue;
                var head = Regex.Match(raw, @"──── \w+ (\d+) (\w+) (\d{4}) ────");
                if (head.Success)
                {
                    if (DateTime.TryParseExact($"{head.Groups[1].Value} {head.Groups[2].Value} {head.Groups[3].Value}", "d MMMM yyyy",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) day = d;
                    continue;
                }
                if (raw.Length > 10 && raw[2] == ':' && raw[5] == ':') outList.Add(new Line(day, raw[..8], raw[10..]));
                else outList.Add(new Line(day, "", raw));
            }
        }
        return outList;
    }

    /// <summary>The lines as CSV for Excel (date, time, what happened).</summary>
    public static string ToCsv(IEnumerable<Line> lines)
    {
        var sb = new StringBuilder("Date,Time,What happened\r\n");
        foreach (var l in lines)
            sb.Append(l.Day.ToString("yyyy-MM-dd")).Append(',').Append(l.Time).Append(',').Append(Quote(l.Text.Trim())).Append("\r\n");
        return sb.ToString();

        static string Quote(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>3:48, 1:02:05.</summary>
    public static string Length(double secs)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(secs)));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
