using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace RadioPlayer;

/// <summary>Asks Windows 10/11 to draw the title bar in dark (or light) mode so it matches the colour theme.</summary>
public static class DarkTitleBar
{
    private const int UseImmersiveDarkMode = 20;       // DWMWA_USE_IMMERSIVE_DARK_MODE (Win10 20H1+)

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Uses the current theme's brightness. Call again after the theme changes.</summary>
    public static void Apply(Window window) => Apply(window, ThemeManager.Current.Dark);

    public static void Apply(Window window, bool dark)
    {
        void Set()
        {
            var handle = new WindowInteropHelper(window).Handle;
            int on = dark ? 1 : 0;
            try { DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref on, sizeof(int)); } catch { /* older Windows: keep the default */ }
        }
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) Set();
        else window.SourceInitialized += (_, _) => Set();
    }
}
