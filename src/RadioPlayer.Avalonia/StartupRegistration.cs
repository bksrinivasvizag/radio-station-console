using System.IO;
using System.Security;
using Microsoft.Win32;

namespace RadioPlayer;

/// <summary>
/// "Start with Windows": the per-user Run key. No administrator rights are needed and it only affects this user.
/// MAC: on a Mac the same switch writes a LaunchAgent (~/Library/LaunchAgents/&lt;bundle id&gt;.plist) that opens the app when the
/// user logs in — also only for this user and without administrator rights. Elsewhere it is not offered (IsEnabled is false,
/// Set says so).
/// </summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "RadioStationConsole";

    /// <summary>The app bundle's identifier (tools/mac/Info.plist), also the LaunchAgent's name.</summary>
    private const string MacBundleId = "io.github.bksrinivasvizag.radiostationconsole";

    private static string MacAgentFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", MacBundleId + ".plist");

    public static bool IsEnabled()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(ValueName) is string s && s.Length > 0;
            }
            if (OperatingSystem.IsMacOS()) return File.Exists(MacAgentFile) && new FileInfo(MacAgentFile).Length > 0;
            return false;
        }
        catch { return false; }
    }

    /// <summary>Returns an error text, or null on success.</summary>
    public static string? Set(bool enabled)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (enabled)
                {
                    var exe = Environment.ProcessPath;
                    if (string.IsNullOrEmpty(exe)) return "The program path is not known.";
                    key.SetValue(ValueName, "\"" + exe + "\"");
                }
                else key.DeleteValue(ValueName, throwOnMissingValue: false);
                return null;
            }
            if (OperatingSystem.IsMacOS())
            {
                if (!enabled)
                {
                    if (File.Exists(MacAgentFile)) File.Delete(MacAgentFile);
                    return null;
                }
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return "The program path is not known.";
                Directory.CreateDirectory(Path.GetDirectoryName(MacAgentFile)!);
                File.WriteAllText(MacAgentFile, MacAgent(exe));
                return null;
            }
            return "Starting with the computer is not available on this system.";
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>
    /// The LaunchAgent: "open -a &lt;the .app&gt;" when the program runs from its app bundle (so the Mac starts it as an app, with
    /// its Dock icon), else the program file itself.
    /// </summary>
    private static string MacAgent(string exe)
    {
        const string marker = ".app/Contents/MacOS/";
        int at = exe.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        var args = at > 0
            ? new[] { "/usr/bin/open", "-a", exe[..(at + 4)] }
            : new[] { exe };
        var lines = string.Join("\n", args.Select(a => $"        <string>{SecurityElement.Escape(a)}</string>"));
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>Label</key>
                <string>{MacBundleId}</string>
                <key>ProgramArguments</key>
                <array>
            {lines}
                </array>
                <key>RunAtLoad</key>
                <true/>
                <key>LimitLoadToSessionType</key>
                <string>Aqua</string>
            </dict>
            </plist>

            """;
    }
}
