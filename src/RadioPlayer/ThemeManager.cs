using System.Windows;
using System.Windows.Media;
using RadioPlayer.Core.Models;

namespace RadioPlayer;

/// <summary>
/// Switches the colour theme while the app runs. The brushes live in App.xaml and every control refers to them with DynamicResource,
/// so replacing the brushes repaints everything at once, with no need to rebuild any window.
/// </summary>
public static class ThemeManager
{
    public static ThemePalette Current { get; private set; } = ThemePalette.Default;

    /// <summary>Raised after a theme was applied (for controls that draw themselves).</summary>
    public static event Action? Changed;

    public static void Apply(string? id) => Apply(ThemePalette.Find(id));

    public static void Apply(ThemePalette p)
    {
        Current = p;
        var res = Application.Current.Resources;
        Set(res, "BgBrush", p.Bg);
        Set(res, "PanelBrush", p.Panel);
        Set(res, "Panel2Brush", p.Panel2);
        Set(res, "HoverBrush", p.Hover);
        Set(res, "BorderBrush", p.Border);
        Set(res, "TextBrush", p.Text);
        Set(res, "MutedBrush", p.Muted);
        Set(res, "AccentBrush", p.Accent);
        Set(res, "OnAccentBrush", IsLight(Parse(p.Accent)) ? "#08140F" : "#FFFFFF");     // text on accent-coloured buttons
        Set(res, "Accent2Brush", p.Accent2);
        Set(res, "InfoBrush", p.Info);                     // counts and the ⓘ icons
        Set(res, "DangerBrush", p.Danger);
        Set(res, "WarnBrush", p.Warn);
        Set(res, "OnAirRowBrush", p.OnAirRow);
        Set(res, "SelectedRowBrush", p.SelectedRow);
        res["BgColor"] = Parse(p.Bg);

        // BK Audio Player's "on" colours, so something that is switched on is seen at once (darker shades on the light theme):
        // bright yellow with a ring for a mode button that is on, orange for the announcement, flashing red for mute,
        // red for a search box with words in it, and orange for a menu item that takes a setting off again
        bool light = !p.Dark;
        Set(res, "OnBrush", light ? "#A87F00" : "#FFD43B");
        Set(res, "OnBgBrush", light ? "#38F5C400" : "#33F5C400");
        Set(res, "OnRingBrush", light ? "#8CC99A00" : "#73F5C400");
        Set(res, "AnnOnBrush", light ? "#B54A00" : "#FF8A3D");
        Set(res, "AnnOnBgBrush", "#33FF8A3D");
        Set(res, "AnnOnRingBrush", "#8CFF8A3D");
        Set(res, "MuteOnBrush", light ? "#C22A2A" : "#FF6B6B");
        Set(res, "MuteOnBgBrush", light ? "#29D22828" : "#3DFF5B5B");
        Set(res, "MuteOnRingBrush", light ? "#CCC82828" : "#E6FF5B5B");
        Set(res, "RecGoBrush", light ? "#D32F2F" : "#E5484D");       // the Recorder's filled red Record button
        Set(res, "RecGoTextBrush", "#FFFFFF");
        Set(res, "SearchOnBrush", light ? "#D62F3A" : "#FF5C5C");
        Set(res, "SearchOnBgBrush", light ? "#1FD62F3A" : "#26FF5C5C");
        Set(res, "ResetBrush", light ? "#B85A00" : "#FFA94D");
        Set(res, "ResetBgBrush", "#1AFFA94D");
        // the jingle pads, and the words of the small pills (fade time, crossfade, silence, Stop at): darker on the light theme
        Set(res, "PadBrush", light ? "#D9E4F5" : "#2A3A55");
        Set(res, "PillFadeBrush", light ? "#7A5B00" : "#FFD43B");
        Set(res, "PillCrossBrush", light ? "#006978" : "#4DD0E1");
        Set(res, "PillGapBrush", light ? "#6334C9" : "#B197FC");
        Set(res, "PillStopBrush", light ? "#B3261E" : "#FF8A8A");

        foreach (Window w in Application.Current.Windows) DarkTitleBar.Apply(w, p.Dark);
        Changed?.Invoke();
    }

    /// <summary>
    /// Always puts a new brush into the resources: controls refer to them with DynamicResource, so they repaint at once,
    /// and a brush that WPF froze (which cannot change its colour) is no problem.
    /// </summary>
    private static void Set(ResourceDictionary res, string key, string hex)
    {
        var brush = new SolidColorBrush(Parse(hex));
        brush.Freeze();
        res[key] = brush;
    }

    private static bool IsLight(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 140;

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
