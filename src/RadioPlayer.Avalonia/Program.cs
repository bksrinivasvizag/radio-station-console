using Avalonia;

namespace RadioPlayer;

/// <summary>Starts Radio Station Console on Avalonia (the Mac app; on Windows the same window can be looked at with real sound).</summary>
internal static class Program
{
    // Nothing that touches Avalonia may run before AppMain: the platform is not set up yet.
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    /// <summary>Also used by the XAML previewer.</summary>
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // the platform's own fonts (San Francisco on a Mac, Segoe UI on Windows): no font package is bundled
            .With(new MacOSPlatformOptions
            {
                ShowInDock = true,
                // the app menu (About / Hide / Quit "Radio Station Console") takes its name from Application.Name, which App sets to
                // AppSettings.AppName before the platform starts; the process name follows it too
                DisableSetProcessName = false,
            })
            .LogToTrace();
}
