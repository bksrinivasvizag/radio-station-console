using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The station's logo and name (Settings › Station &amp; look): a card at the top left of the player (the logo with the name
/// under it; only a name: the name, bigger), the same at the top of the Log tab, and on log reports (Log tab › Save as report:
/// the day's log as a page to print or save as a PDF).
/// </summary>
public partial class MainWindow
{
    private void InitBrand()
    {
        InitLogoSize();
        RefreshStationBrand();
    }

    /// <summary>The logo, read whole (its file stays free, so it can be replaced at once), or null.</summary>
    private static Bitmap? LoadStationLogo()
    {
        if (!StationBrand.HasLogo) return null;
        try
        {
            using var ms = new MemoryStream(File.ReadAllBytes(StationBrand.LogoPath));
            return new Bitmap(ms);
        }
        catch { return null; }
    }

    /// <summary>Shows the logo and the name wherever they appear (after a change of either).</summary>
    private void RefreshStationBrand()
    {
        var logo = LoadStationLogo();
        string name = (_settings.StationName ?? "").Trim();
        bool hasLogo = logo != null;

        // top left: the logo with the name under it; only the name: bigger, in the middle; neither: no card
        StationLogoImage.Source = logo;
        StationLogoImage.IsVisible = hasLogo;
        StationNameText.Text = name;
        StationNameText.IsVisible = name.Length > 0;
        Grid.SetRow(StationNameText, hasLogo ? 1 : 0);
        Grid.SetRowSpan(StationNameText, hasLogo ? 1 : 2);
        StationNameText.FontSize = hasLogo ? 13 : 18;
        StationNameText.TextWrapping = hasLogo ? TextWrapping.NoWrap : TextWrapping.Wrap;
        StationNameText.VerticalAlignment = hasLogo ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        StationNameText.Margin = new Thickness(0, hasLogo ? 4 : 0, 0, 0);
        StationCard.IsVisible = hasLogo || name.Length > 0;

        // the Log tab
        LogBrandLogo.Source = logo;
        LogBrandLogo.IsVisible = hasLogo;
        LogBrandName.Text = name;
        LogBrandName.IsVisible = name.Length > 0;
        LogBrandLogo.Margin = new Thickness(0, 0, name.Length > 0 ? 8 : 14, 0);

        // Settings › Station & look
        StationLogoPreview.Source = logo;
        StationLogoNone.IsVisible = !hasLogo;
        StationLogoRemoveButton.IsEnabled = hasLogo;
        var (picWidth, picHeight) = logo != null ? (logo.PixelSize.Width, logo.PixelSize.Height) : (0, 0);
        NewLogoBox(picWidth, picHeight);
    }

    private void StationLogoChoose_Click(object? sender, RoutedEventArgs e)
    {
        var file = Ui.OpenFile(DialogOwner, "Choose your station's logo",
                               ("Pictures (PNG, JPG, BMP, GIF)", StationBrand.PictureExtensions.Select(x => x.TrimStart('.')).ToArray()));
        if (file == null) return;
        try { StationBrand.SaveLogo(LogoPng(file)); }
        catch (Exception ex)
        {
            SetStatus("Could not use that picture: " + ex.Message, true);
            return;
        }
        RefreshStationBrand();
        _log.LogAction($"Station logo set from {Path.GetFileName(file)}");
        SetStatus("The station logo is set: it shows at the top left and in the logs.");
    }

    /// <summary>The chosen picture as a PNG, made smaller when it is bigger than <see cref="StationBrand.LogoMaxSize"/>.</summary>
    private static byte[] LogoPng(string file)
    {
        using var src = new Bitmap(file);
        int w = src.PixelSize.Width, h = src.PixelSize.Height, big = Math.Max(w, h);
        using var ms = new MemoryStream();
        if (big > StationBrand.LogoMaxSize)
        {
            double k = (double)StationBrand.LogoMaxSize / big;
            using var scaled = src.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)Math.Round(w * k)), Math.Max(1, (int)Math.Round(h * k))),
                                                      BitmapInterpolationMode.HighQuality);
            scaled.Save(ms);
        }
        else src.Save(ms);
        return ms.ToArray();
    }

    private void StationLogoRemove_Click(object? sender, RoutedEventArgs e)
    {
        if (!StationBrand.HasLogo) return;
        if (!Ui.Confirm(DialogOwner, "Remove the station logo?\n\nThe player shows only the station name again. The picture you chose first is not touched.")) return;
        try { StationBrand.RemoveLogo(); }
        catch (Exception ex)
        {
            SetStatus("Could not remove the logo: " + ex.Message, true);
            return;
        }
        RefreshStationBrand();
        _log.LogAction("Station logo removed");
        SetStatus("The station logo is removed.");
    }

    // =================================================================== Log tab › Save as report

    private void LogReport_Click(object? sender, RoutedEventArgs e)
    {
        var day = ShownLogDay;
        string title = _songsLogShown ? "Songs log" : "Player log";
        string[] headers;
        List<IReadOnlyList<string>> rows;
        if (_songsLogShown)
        {
            headers = new[] { "Start", "End", "Played", "Title", "Artist", "Picked from", "How it ended", "File" };
            rows = _log.ReadSongsLog(day).Select(x => (IReadOnlyList<string>)new[] { x.Start, x.End, x.Played, x.Title, x.Artist, x.Source, x.Ended, x.Path }).ToList();
        }
        else
        {
            headers = new[] { "Time", "Type", "Artist", "Title / what happened", "Picked from", "File" };
            rows = _log.ReadPlayerLog(day).Select(x => (IReadOnlyList<string>)new[] { x.Time, x.KindText, x.Artist, x.Title, x.Source, x.Path }).ToList();
        }
        if (rows.Count == 0)
        {
            SetStatus($"The {title.ToLowerInvariant()} of {day:d MMM yyyy} is empty: there is nothing to put in a report.");
            return;
        }
        var file = Ui.SaveFile(this, "Save the log as a report", $"{title} {day:yyyy-MM-dd}.html", ("Web page", new[] { "html" }));
        if (file == null) return;
        try
        {
            string html = LogReport.Html(_settings.StationName, StationBrand.LogoBytes(), title, day.ToString("dddd d MMMM yyyy"), headers, rows,
                                         $"Made by {AppSettings.AppName} {AppUpdater.CurrentText} on {DateTime.Now:d MMM yyyy, HH:mm}");
            File.WriteAllText(file, html, new UTF8Encoding(false));
            Ui.OpenPath(file);
            SetStatus($"Report saved: {Path.GetFileName(file)} — the browser can print it or save it as a PDF.");
        }
        catch (Exception ex) { SetStatus("Could not save the report: " + ex.Message, true); }
    }
}
