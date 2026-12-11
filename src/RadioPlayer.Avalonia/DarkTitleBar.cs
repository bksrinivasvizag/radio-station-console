using Avalonia.Controls;

namespace RadioPlayer;

/// <summary>
/// WPF asked Windows 10/11 to draw the title bar in dark (or light) mode so it matches the colour theme.
/// MAC: Avalonia draws the title bar after the app's theme variant (ThemeManager sets Dark or Light on the app), so there is
/// nothing left to do here; the calls stay so the windows port unchanged.
/// </summary>
public static class DarkTitleBar
{
    /// <summary>Uses the current theme's brightness. Call again after the theme changes.</summary>
    public static void Apply(Window window) => Apply(window, ThemeManager.Current.Dark);

    public static void Apply(Window window, bool dark) { }
}
