using System.Net;
using System.Text;

namespace RadioPlayer.Core.Services;

/// <summary>
/// A day's log as a page to print or keep (Log tab › Save as report): the station's logo and name at the top, what log and which
/// day, then every line in a table. A plain HTML file with the logo inside it, so it opens in any browser on any computer, and the
/// browser can print it or save it as a PDF.
/// </summary>
public static class LogReport
{
    public static string Html(string station, byte[]? logoPng, string title, string day, IReadOnlyList<string> headers,
                              IEnumerable<IReadOnlyList<string>> rows, string madeBy)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var sb = new StringBuilder();
        string name = string.IsNullOrWhiteSpace(station) ? "" : station.Trim();
        sb.Append("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
        sb.Append("<title>").Append(E(name.Length > 0 ? $"{name} — {title} — {day}" : $"{title} — {day}")).Append("</title>\n");
        sb.Append("""
<style>
  body { font-family: "Segoe UI", -apple-system, Helvetica, Arial, sans-serif; color: #1d2430; margin: 28px; font-size: 13px; }
  header { display: flex; align-items: center; gap: 18px; border-bottom: 2px solid #1d2430; padding-bottom: 14px; margin-bottom: 16px; }
  header img { max-height: 72px; max-width: 200px; }
  h1 { font-size: 24px; margin: 0; }
  h2 { font-size: 15px; font-weight: 600; margin: 4px 0 0; color: #445064; }
  table { border-collapse: collapse; width: 100%; }
  th, td { text-align: left; padding: 5px 8px; border-bottom: 1px solid #d3dae3; vertical-align: top; }
  th { background: #eef1f5; font-weight: 600; }
  tr:nth-child(even) td { background: #f8f9fb; }
  td.path { color: #667085; font-size: 11px; word-break: break-all; }
  footer { margin-top: 16px; color: #667085; font-size: 11px; }
  @media print { body { margin: 10mm; } th { background: #eef1f5 !important; -webkit-print-color-adjust: exact; print-color-adjust: exact; } }
</style>
</head>
<body>
<header>

""");
        if (logoPng is { Length: > 0 })
            sb.Append("  <img alt=\"\" src=\"data:image/png;base64,").Append(Convert.ToBase64String(logoPng)).Append("\">\n");
        sb.Append("  <div>\n");
        if (name.Length > 0) sb.Append("    <h1>").Append(E(name)).Append("</h1>\n");
        sb.Append("    <h2>").Append(E(title)).Append(" — ").Append(E(day)).Append("</h2>\n  </div>\n</header>\n<table>\n<thead><tr>");
        foreach (var h in headers) sb.Append("<th>").Append(E(h)).Append("</th>");
        sb.Append("</tr></thead>\n<tbody>\n");
        int count = 0;
        int pathCol = headers.ToList().FindIndex(h => h.Equals("File", StringComparison.OrdinalIgnoreCase));
        foreach (var row in rows)
        {
            sb.Append("<tr>");
            for (int i = 0; i < headers.Count; i++)
                sb.Append(i == pathCol ? "<td class=\"path\">" : "<td>").Append(E(i < row.Count ? row[i] : "")).Append("</td>");
            sb.Append("</tr>\n");
            count++;
        }
        sb.Append("</tbody>\n</table>\n<footer>").Append(count == 1 ? "1 line" : $"{count} lines").Append(" · ").Append(E(madeBy))
          .Append("</footer>\n</body>\n</html>\n");
        return sb.ToString();
    }
}
