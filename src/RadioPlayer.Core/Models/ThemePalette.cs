namespace RadioPlayer.Core.Models;

/// <summary>
/// One colour theme as plain hex strings, so every front end (WPF today, Avalonia on the Mac later) can use the same palettes.
/// The names echo the themes of the BK Audio Player: Midnight, Studio, Serene (light) and Serene dark.
/// </summary>
public sealed record ThemePalette(
    string Id, string Name, bool Dark,
    string Bg, string Panel, string Panel2, string Hover, string Border,
    string Text, string Muted, string Accent, string Accent2, string Danger, string Warn,
    string OnAirRow, string SelectedRow)
{
    /// <summary>Counts and the ⓘ icons: the second accent made lighter (darker on a light theme), so small letters in it are easy to read.</summary>
    public string Info => Mix(Accent2, Dark ? 255 : 0, Dark ? 0.45 : 0.12);

    private static string Mix(string hex, int to, double part)
        => "#" + string.Concat(new[] { 1, 3, 5 }.Select(i => ((int)Math.Round(Convert.ToInt32(hex.Substring(i, 2), 16) * (1 - part) + to * part)).ToString("X2")));

    public static IReadOnlyList<ThemePalette> All { get; } = new[]
    {
        // the console look: near-black page, slate panels with thin borders, bright green for "go", blue and amber beside it
        new ThemePalette("console", "Console (dark, bright green)", true,
            "#101318", "#1B2028", "#252C36", "#2F3743", "#303947", "#E9EDF3", "#B8C2CE", "#5BEB7C", "#68B7FF", "#F2696E", "#EFBC6A", "#284939", "#2E465E"),
        new ThemePalette("radio", "Radio (dark green)", true,
            "#14171C", "#1B1F26", "#232A35", "#2C3544", "#323B4A", "#E6E9EF", "#ADB4C1", "#2FB67C", "#4C8DFF", "#E5484D", "#F5A524", "#1F4A3A", "#2B4C7E"),
        new ThemePalette("midnight", "Midnight (violet)", true,
            "#0F1117", "#171A23", "#1F2330", "#2A2F40", "#2C3144", "#E8E9F0", "#B0B3C3", "#9D86FF", "#FF5C9A", "#F0506E", "#F5A524", "#3A2F66", "#35346B"),
        new ThemePalette("studio", "Studio (graphite and amber)", true,
            "#1B1B1B", "#242424", "#2D2D2D", "#3A3A3A", "#444444", "#EDEDED", "#BABABA", "#F5A623", "#4C8DFF", "#E5484D", "#FFD166", "#4A3A14", "#4A4A4A"),
        new ThemePalette("serene", "Serene (light)", false,
            "#F4F6F8", "#FFFFFF", "#EEF1F5", "#E2E7EE", "#D3DAE3", "#1D2430", "#4C5567", "#2F8F6B", "#3A6EA5", "#D92D20", "#B54708", "#D5F0E4", "#CFE0F7"),
        new ThemePalette("serene-dark", "Serene dark (teal)", true,
            "#101619", "#172025", "#1E2A30", "#28373F", "#2C3C45", "#E4EEF0", "#AABEC3", "#5CC8B0", "#6FA8FF", "#F0646A", "#F2B14A", "#1D4B44", "#28506B"),
    };

    public static ThemePalette Default => All[0];

    public override string ToString() => Name;

    /// <summary>The palette with this id, or the default one when the id is empty or unknown.</summary>
    public static ThemePalette Find(string? id) => All.FirstOrDefault(t => t.Id == id) ?? Default;
}
