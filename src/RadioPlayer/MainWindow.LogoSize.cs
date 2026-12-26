using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// How wide the box with the station's logo and name is at the top left: drag the line at its right, or the bar in Settings › Station
/// &amp; look. The logo and the name fit themselves in the box (<see cref="LogoBox"/>): in a narrow one the name goes on two lines, in a
/// wide one the logo grows and the strip with it. Automatic (as at first, or a double-click on the line): the logo fills the strip.
/// </summary>
public partial class MainWindow
{
    private LogoBox? _logoBox;                             // (null: there is no logo)
    private double _logoStartX, _logoStartWidth;
    private bool _logoDragged;

    private void InitLogoSize()
    {
        StationLogoGrip.ToolTip = "Drag to make the box with the logo and the name wider or narrower · double-click for the automatic size";
        StationLogoGrip.DragStarted += (_, _) =>
        {
            _logoDragged = false;
            _logoStartX = Mouse.GetPosition(this).X;
            _logoStartWidth = StationCard.ActualWidth - LogoSize.AroundWidth;
        };
        StationLogoGrip.DragDelta += (_, _) => LogoDragTo(_logoStartWidth + Mouse.GetPosition(this).X - _logoStartX);
        StationLogoGrip.DragCompleted += (_, _) => { if (_logoDragged) SaveLogoSize(); };
        StationLogoGrip.MouseDoubleClick += (_, _) => LogoAutomatic();
        LogoSizeBar.ValueChanged += v => SetLogoSize(LogoLeast + v * (LogoSize.MaxPercent - LogoLeast));
        LogoSizeBar.Committed += _ => { ShowLogoSize(); SaveLogoSize(); };
        TopDock.SizeChanged += (_, e) => { if (e.WidthChanged) ShowLogoSize(); };
    }

    private bool HasLogoPicture => _logoBox != null;

    /// <summary>The smallest size of the box, in percent: the name still fits in it.</summary>
    private double LogoLeast => _logoBox is { } box ? box.PercentOf(box.Least) : LogoSize.MinPercent;

    /// <summary>Another logo or name (the picture's size; 0: no logo).</summary>
    private void NewLogoBox(double picWidth, double picHeight)
    {
        var face = new Typeface(StationNameText.FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        _logoBox = picWidth > 0 && picHeight > 0
            ? new LogoBox(picWidth, picHeight, StationNameText.Text ?? "",
                text => new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, LogoSize.NameSize, Brushes.Black, 1).WidthIncludingTrailingWhitespace + 2)
            : null;
        ShowLogoSize();
    }

    /// <summary>The strip's height as the user made it (a big logo can need more).</summary>
    private double OwnStripHeight()
    {
        double h = _settings.TopStripHeight;
        return double.IsFinite(h) ? Math.Clamp(h, StripMinHeight, StripMaxHeight) : DefaultStripHeight;
    }

    /// <summary>The chosen size as it can be shown now (0: automatic): the other cards keep the room they need.</summary>
    private double LogoPercent()
    {
        double p = LogoSize.Clean(_settings.StationLogoSize);
        if (p <= 0 || _logoBox is not { } box) return LogoSize.Automatic;
        double room = double.PositiveInfinity;
        if (TopDock.ActualWidth > 0)
        {
            room = TopDock.ActualWidth - LogoSize.AroundWidth - 10;
            for (int i = 0; i < 5; i++)
                if (_stripParts[i].Visibility == Visibility.Visible)
                    room -= i == 4 ? _stripCols[4].Width.Value : StripMinWidths[i] + 10;
        }
        return Math.Clamp(p, LogoLeast, box.PercentOf(box.Most(room, OwnStripHeight(), StripMaxHeight)));
    }

    /// <summary>Puts the box on screen: its width, the logo and the name in it, the strip's height, and the bar in Settings.</summary>
    private void ShowLogoSize()
    {
        double p = LogoPercent(), strip = OwnStripHeight();
        var look = p > 0 ? _logoBox!.At(p, strip, StripMaxHeight) : null;
        StationCard.Width = look != null ? look.Inside + LogoSize.AroundWidth : double.NaN;
        StationCard.MaxWidth = look != null ? double.PositiveInfinity : LogoSize.FitWidth + LogoSize.AroundWidth;
        StationLogoImage.MaxWidth = look?.LogoWidth ?? double.PositiveInfinity;
        StationLogoImage.MaxHeight = look?.LogoHeight ?? double.PositiveInfinity;
        if ((look?.Name ?? _logoBox?.NameIn(LogoSize.FitWidth)) is { } name) (StationNameText.Text, StationNameText.FontSize) = (name.Text, name.FontSize);
        TopStrip.Height = look != null && StationSlot.Visibility == Visibility.Visible ? look.StripHeight : strip;
        StationLogoGrip.Visibility = HasLogoPicture && !LayoutFrozen ? Visibility.Visible : Visibility.Collapsed;

        LogoSizePanel.Visibility = HasLogoPicture ? Visibility.Visible : Visibility.Collapsed;
        LogoAutoButton.IsEnabled = p > 0;
        LogoSizeText.Text = p > 0 ? $"{p:0}%" : "automatic";
        if (!LogoSizeBar.IsScrubbing) LogoSizeBar.Value = ((p > 0 ? p : 100) - LogoLeast) / (LogoSize.MaxPercent - LogoLeast);
    }

    private void SetLogoSize(double percent)
    {
        if (!HasLogoPicture) return;
        _settings.StationLogoSize = Math.Clamp(percent, LogoLeast, LogoSize.MaxPercent);
        _settings.StationLogoSize = Math.Round(LogoPercent(), 1);      // (no more than the window has room for)
        ShowLogoSize();
    }

    /// <summary>The line beside the logo is dragged: the box gets this width inside.</summary>
    private void LogoDragTo(double inside)
    {
        _logoDragged = true;
        if (_logoBox is { } box) SetLogoSize(box.PercentOf(inside));
    }

    private void SaveLogoSize()
    {
        _settings.Save();
        SetStatus($"The logo box is now {LogoPercent():0}% of its normal width. A double-click on the line beside it makes it automatic again.");
    }

    private void LogoAutomatic()
    {
        _settings.StationLogoSize = LogoSize.Automatic;
        _settings.Save();
        ShowLogoSize();
        SetStatus("The logo has its automatic size again: it fills the top strip.");
    }

    private void LogoAuto_Click(object sender, RoutedEventArgs e) => LogoAutomatic();

    /// <summary>The strip was made lower than the logo needs: the box gets as narrow as the logo that fits.</summary>
    private void LogoFollowsStrip(double stripHeight)
    {
        double p = LogoPercent();
        if (p <= 0 || StationSlot.Visibility != Visibility.Visible) return;
        double fits = _logoBox!.PercentOf(_logoBox.MostInStrip(stripHeight));
        if (fits < p) _settings.StationLogoSize = LogoSize.Clean(Math.Floor(fits * 10) / 10);
    }
}
