using System.Windows;
using System.Windows.Media;

namespace RadioPlayer.Controls;

/// <summary>
/// The progress of the song on air drawn as its waveform (thin bars, as in the layout picture): the part already played in the
/// accent colour, the rest dimmed. Until the song's shape is known (<see cref="Peaks"/> null) the bars are low and even.
/// </summary>
public sealed class WaveBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(WaveBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PeaksProperty = DependencyProperty.Register(
        nameof(Peaks), typeof(float[]), typeof(WaveBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(WaveBar),
        new FrameworkPropertyMetadata(Brushes.MediumPurple, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PlayheadProperty = DependencyProperty.Register(
        nameof(Playhead), typeof(bool), typeof(WaveBar),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PlayheadBrushProperty = DependencyProperty.Register(
        nameof(PlayheadBrush), typeof(Brush), typeof(WaveBar),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>How far the song has played, 0..1.</summary>
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, Math.Clamp(value, 0, 1)); }
    public float[]? Peaks { get => (float[]?)GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    /// <summary>A thin line where the song is now (the On-air card), in <see cref="PlayheadBrush"/>.</summary>
    public bool Playhead { get => (bool)GetValue(PlayheadProperty); set => SetValue(PlayheadProperty, value); }
    public Brush PlayheadBrush { get => (Brush)GetValue(PlayheadBrushProperty); set => SetValue(PlayheadBrushProperty, value); }

    /// <summary>How many values <see cref="Peaks"/> should hold (the drawing takes as many bars as fit, about one every 4 px).</summary>
    public const int Bars = 240;

    public WaveBar()
    {
        SnapsToDevicePixels = true;
        SetResourceReference(FillProperty, "AccentBrush");      // follows the colour theme
        SetResourceReference(PlayheadBrushProperty, "TextBrush");
    }

    protected override void OnRender(DrawingContext dc)
    {
        Draw(dc, ActualWidth, ActualHeight, Peaks, Value, Fill);
        // the line where the song is now (only while a song is loaded: its shape is known, or it has begun)
        if (Playhead && ActualWidth > 0 && ActualHeight > 0 && (Value > 0 || Peaks != null))
        {
            double x = Math.Clamp(Value * ActualWidth, 1, Math.Max(1, ActualWidth - 1));
            dc.DrawRectangle(PlayheadBrush, null, new Rect(x - 1, 0, 2, ActualHeight));
        }
    }

    /// <summary>
    /// Draws a song's shape as thin rounded bars, about one every 4 px (each bar the loudest moment of its stretch): the part
    /// already played in <paramref name="fill"/>, the rest dimmed. No peaks yet: low, even bars. Also used by the player's seek bar.
    /// </summary>
    public static void Draw(DrawingContext dc, double w, double h, float[]? peaks, double value, Brush fill)
    {
        if (w <= 0 || h <= 0) return;
        const double step = 4, gap = 1.5;
        int n = Math.Max(8, (int)((w + gap) / step));
        double barW = (w + gap) / n - gap;
        double played = Math.Clamp(value, 0, 1) * w;
        double minH = Math.Min(3, h);
        bool known = peaks is { Length: > 0 };

        for (int i = 0; i < n; i++)
        {
            double x = i * (barW + gap);
            double p = 0;
            if (known)
            {
                int a = i * peaks!.Length / n, b = Math.Max(a + 1, (i + 1) * peaks.Length / n);
                for (int k = a; k < b && k < peaks.Length; k++) p = Math.Max(p, peaks[k]);
            }
            double bh = known ? minH + (h - minH) * Math.Clamp(p, 0, 1) : minH;
            var r = new Rect(x, (h - bh) / 2, barW, bh);
            bool done = x + barW / 2 <= played;
            if (!done) dc.PushOpacity(0.32);
            dc.DrawRoundedRectangle(fill, null, r, Math.Min(1.2, barW / 2), Math.Min(1.2, barW / 2));
            if (!done) dc.Pop();
        }
    }
}
