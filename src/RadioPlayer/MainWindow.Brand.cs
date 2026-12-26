using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

    /// <summary>The logo as a picture that leaves its file free (it can be replaced at once), or null.</summary>
    private static BitmapImage? LoadStationLogo()
    {
        if (!StationBrand.HasLogo) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(StationBrand.LogoPath);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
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
        StationLogoImage.Visibility = hasLogo ? Visibility.Visible : Visibility.Collapsed;
        StationNameText.Text = name;
        StationNameText.Visibility = name.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(StationNameText, hasLogo ? 1 : 0);
        Grid.SetRowSpan(StationNameText, hasLogo ? 1 : 2);
        StationNameText.FontSize = hasLogo ? 13 : 18;
        StationNameText.TextWrapping = hasLogo ? TextWrapping.NoWrap : TextWrapping.Wrap;
        StationNameText.VerticalAlignment = hasLogo ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        StationNameText.Margin = new Thickness(0, hasLogo ? 4 : 0, 0, 0);
        StationCard.Visibility = hasLogo || name.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // the Log tab
        LogBrandLogo.Source = logo;
        LogBrandLogo.Visibility = hasLogo ? Visibility.Visible : Visibility.Collapsed;
        LogBrandName.Text = name;
        LogBrandName.Visibility = name.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        LogBrandLogo.Margin = new Thickness(0, 0, name.Length > 0 ? 8 : 14, 0);

        // Settings › Station & look
        StationLogoPreview.Source = logo;
        StationLogoNone.Visibility = hasLogo ? Visibility.Collapsed : Visibility.Visible;
        StationLogoRemoveButton.IsEnabled = hasLogo;
        var (picWidth, picHeight) = logo != null ? (logo.PixelWidth, logo.PixelHeight) : (0, 0);
        NewLogoBox(picWidth, picHeight);
    }

    private void StationLogoChoose_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose your station's logo",
            Filter = "Pictures (PNG, JPG, BMP, GIF)|" + string.Join(";", StationBrand.PictureExtensions.Select(x => "*" + x)),
        };
        if (dlg.ShowDialog(DialogOwner) != true) return;
        try { StationBrand.SaveLogo(LogoPng(dlg.FileName)); }
        catch (Exception ex)
        {
            SetStatus("Could not use that picture: " + ex.Message, true);
            return;
        }
        RefreshStationBrand();
        _log.LogAction($"Station logo set from {Path.GetFileName(dlg.FileName)}");
        SetStatus("The station logo is set: it shows at the top left and in the logs.");
    }

    /// <summary>The chosen picture as a PNG, made smaller when it is bigger than <see cref="StationBrand.LogoMaxSize"/>.</summary>
    private static byte[] LogoPng(string file)
    {
        var src = new BitmapImage();
        src.BeginInit();
        src.CacheOption = BitmapCacheOption.OnLoad;
        src.UriSource = new Uri(file);
        src.EndInit();
        BitmapSource bmp = src;
        int big = Math.Max(src.PixelWidth, src.PixelHeight);
        if (big > StationBrand.LogoMaxSize)
        {
            double k = (double)StationBrand.LogoMaxSize / big;
            bmp = new TransformedBitmap(src, new ScaleTransform(k, k));
        }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private void StationLogoRemove_Click(object sender, RoutedEventArgs e)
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

    private void LogReport_Click(object sender, RoutedEventArgs e)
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
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save the log as a report",
            FileName = $"{title} {day:yyyy-MM-dd}.html",
            Filter = "Web page (*.html)|*.html",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            string html = LogReport.Html(_settings.StationName, StationBrand.LogoBytes(), title, day.ToString("dddd d MMMM yyyy"), headers, rows,
                                         $"Made by {AppSettings.AppName} {AppUpdater.CurrentText} on {DateTime.Now:d MMM yyyy, HH:mm}");
            File.WriteAllText(dlg.FileName, html, new UTF8Encoding(false));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
            SetStatus($"Report saved: {Path.GetFileName(dlg.FileName)} — the browser can print it or save it as a PDF.");
        }
        catch (Exception ex) { SetStatus("Could not save the report: " + ex.Message, true); }
    }
}
