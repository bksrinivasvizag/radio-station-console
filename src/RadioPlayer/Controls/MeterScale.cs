using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace RadioPlayer.Controls;

/// <summary>The dB marks beside an upright <see cref="LevelMeter"/> of the same height (0, -6, -12, -24, -48).</summary>
public sealed class MeterScale : FrameworkElement
{
    private static readonly int[] Marks = { 0, -6, -12, -24, -48 };

    public MeterScale()
    {
        // (it draws itself: again with the new colours when the theme changes)
        Loaded += (_, _) => { ThemeManager.Changed -= InvalidateVisual; ThemeManager.Changed += InvalidateVisual; };
        Unloaded += (_, _) => ThemeManager.Changed -= InvalidateVisual;
    }

    protected override Size MeasureOverride(Size available) => new(20, 60);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var brush = TryFindResource("MutedBrush") as Brush ?? Brushes.Gray;
        var face = new Typeface((FontFamily)GetValue(TextElement.FontFamilyProperty), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        foreach (int db in Marks)
        {
            var text = new FormattedText(db.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 10, brush, dpi);
            double y = h - LevelMeter.Place(db) * h - text.Height / 2;
            dc.DrawText(text, new Point(w - text.Width - 2, Math.Clamp(y, 0, h - text.Height)));
        }
    }
}
