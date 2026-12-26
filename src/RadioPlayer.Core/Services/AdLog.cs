using System.Globalization;
using System.Text;

namespace RadioPlayer.Core.Services;

/// <summary>What became of a planned time of an ad: played to its end, cut short, or not played.</summary>
public enum AdResult { Played, Cut, Missed }

/// <summary>One line of the ads log. <see cref="Planned"/> is null for a play by hand.</summary>
public sealed record AdLogEntry(Guid AdId, string Title, string Advertiser, string Agency, DateTime? Planned, AdResult Result,
                                DateTime? Started, double Heard, double Length, string File, string Why, bool MadeUp)
{
    /// <summary>The day it belongs to: of its planned time, or the day it was played by hand.</summary>
    public DateTime Day => (Planned ?? Started ?? default).Date;
    /// <summary>When it was heard, or was to be heard.</summary>
    public DateTime When => Started ?? Planned ?? default;
}

/// <summary>
/// The ads log: a file for each month ("2026-12 ads.csv", for Excel) with one line for every planned time of every ad — played, cut
/// short or missed, and why — and for every play by hand. The reports are made from it, so it is never cleaned up by the player.
/// </summary>
public sealed class AdLog
{
    private const string Suffix = " ads.csv";
    private static readonly string[] Header =
        { "Planned day", "Planned time", "Result", "Played day", "Played time", "Heard (s)", "Length (s)", "Ad", "Advertiser", "Agency", "Sound file", "Why", "Made up", "Ad no." };

    private readonly List<AdLogEntry> _all = new();
    private readonly Dictionary<Guid, List<AdLogEntry>> _byAd = new();
    private readonly HashSet<(Guid, DateTime)> _keys = new();

    public string Dir { get; }
    /// <summary>A line could not be written (the disk is full, the file is open in Excel): it is tried again with the next one.</summary>
    public string Problem { get; private set; } = "";
    private readonly List<(string File, string Line)> _unwritten = new();

    public AdLog(string dir)
    {
        Dir = dir;
        Read();
    }

    public IReadOnlyList<AdLogEntry> All => _all;
    public IReadOnlyList<AdLogEntry> Of(Guid ad) => _byAd.TryGetValue(ad, out var l) ? l : Array.Empty<AdLogEntry>();
    public string FileFor(DateTime day) => Path.Combine(Dir, day.ToString("yyyy-MM", CultureInfo.InvariantCulture) + Suffix);

    public bool Has(Guid ad, DateTime planned) => _keys.Contains((ad, planned));

    /// <summary>When it last started playing (to its end or not).</summary>
    public DateTime? LastStart(Guid ad) => Of(ad).Where(e => e.Started != null).Max(e => e.Started);
    public int Played(Guid ad) => Of(ad).Count(e => e.Result == AdResult.Played);

    public void Add(AdLogEntry e)
    {
        Keep(e);
        _unwritten.Add((FileFor(e.Day), Line(e)));
        Flush();
    }

    /// <summary>Writes what waits; what can't be written stays for the next time.</summary>
    public void Flush()
    {
        if (_unwritten.Count == 0) return;
        try
        {
            Directory.CreateDirectory(Dir);
            foreach (var g in _unwritten.GroupBy(x => x.File).ToList())
            {
                bool isNew = !File.Exists(g.Key);
                var text = new StringBuilder();
                if (isNew) text.AppendLine(string.Join(',', Header));
                foreach (var (_, line) in g) text.AppendLine(line);
                // a new file starts with the UTF-8 mark, so Excel shows Telugu and Hindi names correctly
                File.AppendAllText(g.Key, text.ToString(), new UTF8Encoding(isNew));
                _unwritten.RemoveAll(x => x.File == g.Key);
            }
            Problem = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = ex.Message; }
    }

    private void Keep(AdLogEntry e)
    {
        _all.Add(e);
        if (!_byAd.TryGetValue(e.AdId, out var l)) _byAd[e.AdId] = l = new();
        l.Add(e);
        if (e.Planned is { } t) _keys.Add((e.AdId, t));
    }

    private static string Line(AdLogEntry e)
    {
        static string D(DateTime? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        static string N(double v) => Math.Round(v, 1).ToString(CultureInfo.InvariantCulture);
        return string.Join(',', new[]
        {
            D(e.Planned), e.Planned?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "", e.Result switch { AdResult.Played => "played", AdResult.Cut => "cut short", _ => "missed" },
            D(e.Started), e.Started?.ToString("HH:mm:ss", CultureInfo.InvariantCulture) ?? "", N(e.Heard), N(e.Length),
            e.Title, e.Advertiser, e.Agency, e.File, e.Why, e.MadeUp ? "yes" : "", e.AdId.ToString("N")
        }.Select(Field));
    }

    internal static string Field(string s)
    {
        s = s.Replace('\r', ' ').Replace('\n', ' ');
        return s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    private void Read()
    {
        if (!Directory.Exists(Dir)) return;
        foreach (var file in Directory.EnumerateFiles(Dir, "*" + Suffix).OrderBy(f => f, StringComparer.Ordinal))
        {
            string[] lines;
            try
            {
                using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);      // (also while it is open in Excel)
                using var r = new StreamReader(s, Encoding.UTF8);
                lines = r.ReadToEnd().Split('\n');
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Problem = ex.Message; continue; }
            foreach (var line in lines.Skip(1)) if (Parse(line.TrimEnd('\r')) is { } e) Keep(e);
        }
    }

    /// <summary>A line of the file; null for one that is not whole (a power cut) or was changed by hand so that it can't be read.</summary>
    internal static AdLogEntry? Parse(string line)
    {
        var f = Split(line);
        if (f.Count < Header.Length || !Guid.TryParse(f[13], out var id)) return null;
        var inv = CultureInfo.InvariantCulture;
        DateTime? At(string d, string t) => DateTime.TryParse($"{d} {t}".Trim(), inv, DateTimeStyles.None, out var v) && d.Length > 0 ? v : null;
        var planned = At(f[0], f[1]);
        var started = At(f[3], f[4]);
        if (planned == null && started == null) return null;
        double N(string s) => double.TryParse(s, NumberStyles.Float, inv, out var v) ? v : 0;
        var result = f[2] switch { "played" => AdResult.Played, "cut short" => AdResult.Cut, _ => AdResult.Missed };
        return new AdLogEntry(id, f[7], f[8], f[9], planned, result, started, N(f[5]), N(f[6]), f[10], f[11], f[12] == "yes");
    }

    private static List<string> Split(string line)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c != '"') sb.Append(c);
                else if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { list.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        list.Add(sb.ToString());
        return list;
    }
}
