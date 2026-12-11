using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace RadioPlayer.Controls;

/// <summary>
/// The progress of the song on air drawn as its waveform (thin bars, as in the layout picture): the part already played in the
/// accent colour, the rest dimmed. Until the song's shape is known (<see cref="Peaks"/> null) the bars are low and even.
/// </summary>
public sealed class WaveBar : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<WaveBar, double>(nameof(Value), 0.0);

    public static readonly StyledProperty<float[]?> PeaksProperty = AvaloniaProperty.Register<WaveBar, float[]?>(nameof(Peaks));

    public static readonly StyledProperty<IBrush> FillProperty = AvaloniaProperty.Register<WaveBar, IBrush>(nameof(Fill), Brushes.MediumPurple);

    static WaveBar() => AffectsRender<WaveBar>(ValueProperty, PeaksProperty, FillProperty);

    /// <summary>How far the song has played, 0..1.</summary>
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, Math.Clamp(value, 0, 1)); }
    public float[]? Peaks { get => GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    public IBrush Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    /// <summary>How many values <see cref="Peaks"/> should hold (the drawing takes as many bars as fit, about one every 4 px).</summary>
    public const int Bars = 240;

    public WaveBar()
    {
        this.SetResourceReference(FillProperty, "AccentBrush");      // follows the colour theme
    }

    public override void Render(DrawingContext dc) => Draw(dc, Bounds.Width, Bounds.Height, Peaks, Value, Fill);

    /// <summary>
    /// Draws a song's shape as thin rounded bars, about one every 4 px (each bar the loudest moment of its stretch): the part
    /// already played in <paramref name="fill"/>, the rest dimmed. No peaks yet: low, even bars. Also used by the player's seek bar.
    /// </summary>
    public static void Draw(DrawingContext dc, double w, double h, float[]? peaks, double value, IBrush fill)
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
            double radius = Math.Min(1.2, barW / 2);
            if (done) dc.DrawRectangle(fill, null, r, radius, radius);
            else
            {
                using (dc.PushOpacity(0.32))
                    dc.DrawRectangle(fill, null, r, radius, radius);
            }
        }
    }
}
