namespace RadioPlayer.Core.Models;

/// <summary>
/// A Show / hide profile: one person's choice of what is on screen. <see cref="Hidden"/> holds the keys of the controls and
/// list columns that profile hides (the same keys as <see cref="AppSettings.HiddenControls"/>); everything else is shown.
/// </summary>
/// <summary>A list column as the user left it: its width (a share of the free room when <see cref="Star"/>) and its place.</summary>
public sealed class ColumnState
{
    public double Width { get; set; }
    public bool Star { get; set; }
    /// <summary>Its place, left to right (0 = first).</summary>
    public int Order { get; set; } = -1;
}

public sealed class ViewProfile
{
    public string Name { get; set; } = "";
    public List<string> Hidden { get; set; } = new();
    public DateTime Saved { get; set; }
}
