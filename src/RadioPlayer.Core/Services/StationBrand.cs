using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>
/// The station's own logo: one picture kept with the settings (station-logo.png in the data folder, so a backup has it and a
/// restore brings it back). The front ends turn the chosen picture into this PNG (at most <see cref="LogoMaxSize"/> pixels each
/// way); it is shown with the station name at the top left of the player, at the top of the Log tab and on log reports.
/// </summary>
public static class StationBrand
{
    public const string LogoFileName = "station-logo.png";
    public const int LogoMaxSize = 512;

    /// <summary>The kinds of picture that can be chosen (both front ends can read these).</summary>
    public static readonly string[] PictureExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };

    public static string LogoPath => Path.Combine(AppSettings.DataDir, LogoFileName);

    public static bool HasLogo => File.Exists(LogoPath);

    /// <summary>The logo as PNG bytes, or null (none, or it can't be read now).</summary>
    public static byte[]? LogoBytes()
    {
        try { return HasLogo ? File.ReadAllBytes(LogoPath) : null; }
        catch { return null; }
    }

    /// <summary>Puts a new logo in place (PNG bytes made by the front end): written beside it first, so a failure leaves the old one.</summary>
    public static void SaveLogo(byte[] png)
    {
        Directory.CreateDirectory(AppSettings.DataDir);
        string part = LogoPath + ".part";
        File.WriteAllBytes(part, png);
        File.Move(part, LogoPath, overwrite: true);
    }

    public static void RemoveLogo()
    {
        if (File.Exists(LogoPath)) File.Delete(LogoPath);
    }
}
