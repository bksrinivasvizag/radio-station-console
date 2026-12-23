using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using RadioPlayer.Core.Models;

namespace RadioPlayer;

/// <summary>
/// Switches the colour theme while the app runs. The brushes live in App.axaml and every control refers to them with DynamicResource,
/// so replacing the brushes repaints everything at once. The same palette is also written into the resource keys the Fluent controls
/// (buttons, boxes, tabs, grids, menus) read, so those follow the theme too.
/// </summary>
public static class ThemeManager
{
    public static ThemePalette Current { get; private set; } = ThemePalette.Default;

    /// <summary>Raised after a theme was applied (for custom controls that cache colours).</summary>
    public static event Action<ThemePalette>? Changed;

    public static void Apply(string? id) => Apply(ThemePalette.Find(id));

    public static void Apply(ThemePalette p)
    {
        Current = p;
        var app = Application.Current;
        if (app == null) return;
        var res = app.Resources;

        var bg = C(p.Bg); var panel = C(p.Panel); var panel2 = C(p.Panel2); var hover = C(p.Hover); var border = C(p.Border);
        var text = C(p.Text); var muted = C(p.Muted); var accent = C(p.Accent); var accent2 = C(p.Accent2);
        var danger = C(p.Danger); var warn = C(p.Warn); var onAir = C(p.OnAirRow); var selected = C(p.SelectedRow);
        var onAccent = IsLight(accent) ? Color.Parse("#08140F") : Colors.White;
        var clear = Colors.Transparent;

        // ---- the app's own palette
        res["BgColor"] = bg;
        Brush(res, "BgBrush", bg); Brush(res, "PanelBrush", panel); Brush(res, "Panel2Brush", panel2); Brush(res, "HoverBrush", hover);
        Brush(res, "BorderBrush", border); Brush(res, "TextBrush", text); Brush(res, "MutedBrush", muted);
        Brush(res, "AccentBrush", accent); Brush(res, "OnAccentBrush", onAccent); Brush(res, "Accent2Brush", accent2);
        Brush(res, "InfoBrush", C(p.Info));               // counts and the ⓘ icons
        Brush(res, "DangerBrush", danger); Brush(res, "WarnBrush", warn); Brush(res, "OnAirRowBrush", onAir); Brush(res, "SelectedRowBrush", selected);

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

        // ---- Fluent controls: the keys their templates read with DynamicResource
        res["SystemAccentColor"] = accent;
        var pressed = Mix(hover, border, 0.5);
        var accentHover = Lighten(accent, 0.12); var accentPressed = Darken(accent, 0.12); var accentOff = WithAlpha(accent, 0.4);

        // Button
        Group(res, "ButtonBackground", panel2, hover, pressed, WithAlpha(panel2, 0.5));
        Group(res, "ButtonForeground", text, text, text, muted);
        Group(res, "ButtonBorderBrush", border, border, border, WithAlpha(border, 0.5));
        Group(res, "AccentButtonBackground", accent, accentHover, accentPressed, accentOff);
        Group(res, "AccentButtonForeground", onAccent, onAccent, onAccent, WithAlpha(onAccent, 0.6));
        Group(res, "AccentButtonBorderBrush", accent, accentHover, accentPressed, accentOff);

        // TextBox
        Brush(res, "TextControlBackground", panel2); Brush(res, "TextControlBackgroundPointerOver", panel2);
        Brush(res, "TextControlBackgroundFocused", panel2); Brush(res, "TextControlBackgroundDisabled", WithAlpha(panel2, 0.5));
        Brush(res, "TextControlForeground", text); Brush(res, "TextControlForegroundPointerOver", text);
        Brush(res, "TextControlForegroundFocused", text); Brush(res, "TextControlForegroundDisabled", muted);
        Brush(res, "TextControlBorderBrush", border); Brush(res, "TextControlBorderBrushPointerOver", Lighten(border, 0.15));
        Brush(res, "TextControlBorderBrushFocused", accent2); Brush(res, "TextControlBorderBrushDisabled", WithAlpha(border, 0.5));
        Brush(res, "TextControlPlaceholderForeground", muted); Brush(res, "TextControlPlaceholderForegroundPointerOver", muted);
        Brush(res, "TextControlPlaceholderForegroundFocused", muted); Brush(res, "TextControlPlaceholderForegroundDisabled", muted);
        Brush(res, "TextControlSelectionHighlightColor", WithAlpha(accent2, 0.55));

        // ComboBox and its items
        Group(res, "ComboBoxBackground", panel2, hover, pressed, WithAlpha(panel2, 0.5));
        Brush(res, "ComboBoxBackgroundUnfocused", panel2);
        Brush(res, "ComboBoxBackgroundBorderBrushUnfocused", border); Brush(res, "ComboBoxBackgroundBorderBrushFocused", accent2);
        Group(res, "ComboBoxBorderBrush", border, border, border, WithAlpha(border, 0.5));
        Brush(res, "ComboBoxForeground", text); Brush(res, "ComboBoxForegroundFocused", text);
        Brush(res, "ComboBoxForegroundFocusedPressed", text); Brush(res, "ComboBoxForegroundDisabled", muted);
        Brush(res, "ComboBoxPlaceHolderForeground", muted); Brush(res, "ComboBoxPlaceHolderForegroundFocusedPressed", muted);
        Brush(res, "ComboBoxDropDownBackground", panel); Brush(res, "ComboBoxDropDownBorderBrush", border);
        Brush(res, "ComboBoxDropDownGlyphForeground", muted); Brush(res, "ComboBoxDropDownGlyphForegroundFocused", text);
        Brush(res, "ComboBoxDropDownGlyphForegroundFocusedPressed", text); Brush(res, "ComboBoxDropDownGlyphForegroundDisabled", muted);
        Brush(res, "ComboBoxItemBackground", clear); Brush(res, "ComboBoxItemBackgroundPointerOver", hover);
        Brush(res, "ComboBoxItemBackgroundPressed", hover); Brush(res, "ComboBoxItemBackgroundDisabled", clear);
        Brush(res, "ComboBoxItemBackgroundSelected", selected); Brush(res, "ComboBoxItemBackgroundSelectedPointerOver", selected);
        Brush(res, "ComboBoxItemBackgroundSelectedPressed", selected); Brush(res, "ComboBoxItemBackgroundSelectedDisabled", selected);
        foreach (var s in new[] { "", "PointerOver", "Pressed", "Selected", "SelectedPointerOver", "SelectedPressed" })
        {
            Brush(res, "ComboBoxItemForeground" + s, text);
            Brush(res, "ComboBoxItemBorderBrush" + s, clear);
        }
        Brush(res, "ComboBoxItemForegroundDisabled", muted); Brush(res, "ComboBoxItemForegroundSelectedDisabled", muted);
        Brush(res, "ComboBoxItemBorderBrushDisabled", clear); Brush(res, "ComboBoxItemBorderBrushSelectedDisabled", clear);

        // CheckBox
        foreach (var s in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            bool off = s == "Disabled";
            foreach (var st in new[] { "Unchecked", "Checked", "Indeterminate" })
            {
                Brush(res, $"CheckBoxForeground{st}{s}", off ? muted : text);
                Brush(res, $"CheckBoxBackground{st}{s}", clear);
                Brush(res, $"CheckBoxBorderBrush{st}{s}", clear);
                bool on = st != "Unchecked";
                var fill = on ? (s == "PointerOver" ? accentHover : s == "Pressed" ? accentPressed : accent) : (s == "PointerOver" ? hover : panel2);
                Brush(res, $"CheckBoxCheckBackgroundFill{st}{s}", off ? WithAlpha(fill, 0.5) : fill);
                Brush(res, $"CheckBoxCheckBackgroundStroke{st}{s}", on ? (off ? WithAlpha(accent, 0.5) : accent) : muted);
                Brush(res, $"CheckBoxCheckGlyphForeground{st}{s}", on ? onAccent : clear);
            }
        }

        // TabItem: muted until selected, accent underline
        Brush(res, "TabItemHeaderBackgroundUnselected", clear); Brush(res, "TabItemHeaderBackgroundUnselectedPointerOver", clear);
        Brush(res, "TabItemHeaderBackgroundUnselectedPressed", clear); Brush(res, "TabItemHeaderBackgroundSelected", clear);
        Brush(res, "TabItemHeaderBackgroundSelectedPointerOver", clear); Brush(res, "TabItemHeaderBackgroundSelectedPressed", clear);
        Brush(res, "TabItemHeaderBackgroundDisabled", clear);
        Brush(res, "TabItemHeaderForegroundUnselected", muted); Brush(res, "TabItemHeaderForegroundUnselectedPointerOver", text);
        Brush(res, "TabItemHeaderForegroundUnselectedPressed", text); Brush(res, "TabItemHeaderForegroundSelected", text);
        Brush(res, "TabItemHeaderForegroundSelectedPointerOver", text); Brush(res, "TabItemHeaderForegroundSelectedPressed", text);
        Brush(res, "TabItemHeaderForegroundDisabled", muted);
        Brush(res, "TabItemHeaderSelectedPipeFill", accent);

        // ListBox rows
        Brush(res, "SystemControlHighlightListLowBrush", hover); Brush(res, "SystemControlHighlightListMediumBrush", hover);
        Brush(res, "SystemControlHighlightListAccentLowBrush", selected); Brush(res, "SystemControlHighlightListAccentMediumBrush", selected);
        Brush(res, "SystemControlHighlightListAccentHighBrush", selected);
        Brush(res, "SystemControlHighlightAltBaseHighBrush", text); Brush(res, "SystemControlDisabledBaseMediumLowBrush", muted);

        // window, menus, tool tips
        Brush(res, "SystemControlBackgroundAltHighBrush", bg); Brush(res, "SystemControlForegroundBaseHighBrush", text);
        Brush(res, "SystemRegionBrush", bg);
        Brush(res, "MenuFlyoutPresenterBackground", panel); Brush(res, "MenuFlyoutPresenterBorderBrush", border);
        Brush(res, "MenuFlyoutItemBackground", clear); Brush(res, "MenuFlyoutItemBackgroundPointerOver", hover);
        Brush(res, "MenuFlyoutItemBackgroundPressed", hover); Brush(res, "MenuFlyoutItemBackgroundDisabled", clear);
        foreach (var s in new[] { "", "PointerOver", "Pressed" })
        {
            Brush(res, "MenuFlyoutItemForeground" + s, text);
            Brush(res, "MenuFlyoutItemKeyboardAcceleratorTextForeground" + s, muted);
        }
        Brush(res, "MenuFlyoutItemForegroundDisabled", muted); Brush(res, "MenuFlyoutItemKeyboardAcceleratorTextForegroundDisabled", muted);
        Brush(res, "ToolTipBackground", panel2); Brush(res, "ToolTipBorderBrush", border); Brush(res, "ToolTipForeground", text);

        // DataGrid
        Brush(res, "DataGridColumnHeaderForegroundBrush", muted); Brush(res, "DataGridColumnHeaderBackgroundBrush", panel);
        Brush(res, "DataGridColumnHeaderHoveredBackgroundBrush", hover); Brush(res, "DataGridColumnHeaderPressedBackgroundBrush", hover);
        Brush(res, "DataGridRowBackgroundBrush", clear); Brush(res, "DataGridRowHoveredBackgroundColor", panel2);
        Brush(res, "DataGridRowSelectedBackgroundBrush", selected); Brush(res, "DataGridRowSelectedHoveredBackgroundBrush", selected);
        Brush(res, "DataGridRowSelectedUnfocusedBackgroundBrush", selected); Brush(res, "DataGridRowSelectedHoveredUnfocusedBackgroundBrush", selected);
        res["DataGridRowSelectedBackgroundOpacity"] = 1.0; res["DataGridRowSelectedHoveredBackgroundOpacity"] = 1.0;
        res["DataGridRowSelectedUnfocusedBackgroundOpacity"] = 1.0; res["DataGridRowSelectedHoveredUnfocusedBackgroundOpacity"] = 1.0;
        Brush(res, "DataGridGridLinesBrush", border);
        Brush(res, "DataGridCellFocusVisualPrimaryBrush", clear); Brush(res, "DataGridCellFocusVisualSecondaryBrush", clear);
        Brush(res, "DataGridCurrencyVisualPrimaryBrush", clear);

        // light themes need the light Fluent variant (scroll bars, glyphs, native title bar), dark ones the dark variant
        app.RequestedThemeVariant = p.Dark ? ThemeVariant.Dark : ThemeVariant.Light;

        if (app.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            foreach (var w in desktop.Windows) DarkTitleBar.Apply(w, p.Dark);

        Changed?.Invoke(p);
    }

    /// <summary>The theme's brush for <paramref name="key"/> right now (code-built controls use <c>SetResourceReference</c> to follow later changes).</summary>
    public static IBrush Brush(string key)
        => Application.Current?.TryGetResource(key, Application.Current.ActualThemeVariant, out var v) == true && v is IBrush b ? b : Brushes.Gray;

    // ------------------------------------------------------------------------ helpers

    private static void Brush(Avalonia.Controls.IResourceDictionary res, string key, Color c) => res[key] = new SolidColorBrush(c);

    /// <summary>
    /// Always puts a new brush into the resources: controls refer to them with DynamicResource, so they repaint at once.
    /// </summary>
    private static void Set(Avalonia.Controls.IResourceDictionary res, string key, string hex) => Brush(res, key, C(hex));

    /// <summary>Normal / PointerOver / Pressed / Disabled brushes under the Fluent naming scheme.</summary>
    private static void Group(Avalonia.Controls.IResourceDictionary res, string name, Color normal, Color over, Color pressed, Color disabled)
    {
        Brush(res, name, normal);
        Brush(res, name + "PointerOver", over);
        Brush(res, name + "Pressed", pressed);
        Brush(res, name + "Disabled", disabled);
    }

    private static Color C(string hex) => Color.Parse(hex);
    private static bool IsLight(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 140;
    private static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Round(255 * a), c.R, c.G, c.B);

    private static Color Mix(Color a, Color b, double t)
        => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static Color Lighten(Color c, double t) => Mix(c, Colors.White, t);
    private static Color Darken(Color c, double t) => Mix(c, Colors.Black, t);
}
