using System.Runtime.InteropServices;

namespace RadioPlayer.Core.YouTube;

public enum ToolOs { Windows, MacOS, Linux }

/// <summary>
/// Which operating system / CPU the tools are for. Injectable so the per-OS file-name rules can be tested on any machine.
/// </summary>
public sealed record ToolPlatform(ToolOs Os, Architecture Architecture)
{
    public static ToolPlatform Current { get; } = new(DetectOs(), RuntimeInformation.ProcessArchitecture);

    public bool IsWindows => Os == ToolOs.Windows;
    public string ExeSuffix => IsWindows ? ".exe" : "";
    public char PathSeparator => IsWindows ? ';' : ':';
    public StringComparison PathComparison => IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>The file name of the matching asset in github.com/yt-dlp/yt-dlp/releases (and its name in SHA2-256SUMS).</summary>
    public string YtDlpAssetName => Os switch
    {
        ToolOs.Windows => Architecture == Architecture.X86 ? "yt-dlp_x86.exe" : "yt-dlp.exe", // x64 build also runs on Windows-on-ARM
        ToolOs.MacOS => "yt-dlp_macos",                                                      // universal binary
        _ => Architecture switch
        {
            Architecture.Arm64 => "yt-dlp_linux_aarch64",
            Architecture.Arm => "yt-dlp_linux_armv7l",
            _ => "yt-dlp_linux"
        }
    };

    /// <summary>The name the installer stores the tool under in the tools folder.</summary>
    public string YtDlpLocalName => "yt-dlp" + ExeSuffix;

    public string FfmpegName => "ffmpeg" + ExeSuffix;

    private static ToolOs DetectOs()
    {
        if (OperatingSystem.IsWindows()) return ToolOs.Windows;
        if (OperatingSystem.IsMacOS()) return ToolOs.MacOS;
        return ToolOs.Linux;
    }
}
