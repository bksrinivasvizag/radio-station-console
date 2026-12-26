namespace RadioPlayer.Core.Models;

public enum HelpKind { Paragraph, Heading, Option }

/// <summary>One line of a window's help: a paragraph, a small heading, or an option (its name as on screen, and what it does).</summary>
public sealed record HelpLine(HelpKind Kind, string Name, string Text)
{
    /// <summary>
    /// Reads help words (<see cref="WindowHelp"/>): "# Heading", "**Name** — what it does.", anything else is a paragraph; empty lines are left out.
    /// </summary>
    public static IReadOnlyList<HelpLine> Parse(string words)
    {
        var list = new List<HelpLine>();
        foreach (var raw in words.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            int end;
            if (line.StartsWith("# ", StringComparison.Ordinal)) list.Add(new HelpLine(HelpKind.Heading, "", line[2..].Trim()));
            else if (line.StartsWith("**", StringComparison.Ordinal) && (end = line.IndexOf("**", 2, StringComparison.Ordinal)) > 2)
                list.Add(new HelpLine(HelpKind.Option, line[2..end].Trim(), line[(end + 2)..].TrimStart(' ', '—', '–', '-', ':').Trim()));
            else list.Add(new HelpLine(HelpKind.Paragraph, "", line));
        }
        return list;
    }
}
