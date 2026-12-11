using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Controls;

/// <summary>The dB marks beside an upright <see cref="LevelMeter"/> of the same height (0, -6, -12, -24, -48).</summary>
public sealed class MeterScale : Control
{
    private static readonly int[] Marks = { 0, -6, -12, -24, -48 };

    protected override Size MeasureOverride(Size available) => new(20, 60);

    // the marks take the theme's muted colour: drawn again when the colour theme changes
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ThemeManager.Changed += OnThemeChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ThemeManager.Changed -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(ThemePalette _) => InvalidateVisual();

    public override void Render(DrawingContext dc)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        var brush = this.TryFindResource("MutedBrush", ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;
        var face = new Typeface(GetValue(TextElement.FontFamilyProperty) ?? FontFamily.Default, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal);
        foreach (int db in Marks)
        {
            var text = new FormattedText(db.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 10, brush);
            double y = h - LevelMeter.Place(db) * h - text.Height / 2;
            dc.DrawText(text, new Point(w - text.Width - 2, Math.Clamp(y, 0, Math.Max(0, h - text.Height))));
        }
    }
}
