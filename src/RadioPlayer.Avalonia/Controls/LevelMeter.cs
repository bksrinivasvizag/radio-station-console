using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace RadioPlayer.Controls;

/// <summary>
/// Peak meter (-60 dB … 0 dB) with a falling peak-hold marker: a level bar, or upright (<see cref="Vertical"/>) in lit
/// segments — green, then amber from -18 dB, red from -9 dB — as beside the playlist.
/// </summary>
public sealed class LevelMeter : Control
{
    public const double FloorDb = -60;

    public static readonly StyledProperty<bool> VerticalProperty = AvaloniaProperty.Register<LevelMeter, bool>(nameof(Vertical));

    public bool Vertical { get => GetValue(VerticalProperty); set => SetValue(VerticalProperty, value); }

    static LevelMeter()
    {
        AffectsRender<LevelMeter>(VerticalProperty);
        AffectsMeasure<LevelMeter>(VerticalProperty);
    }

    /// <summary>Where a level (dB) sits on the meter, 0 (bottom / left) … 1 (top / right).</summary>
    public static double Place(double db) => Math.Clamp((db - FloorDb) / -FloorDb, 0, 1);

    private static readonly IBrush Green = Solid(0x2F, 0xB6, 0x7C), Amber = Solid(0xF5, 0xA5, 0x24), Red = Solid(0xE5, 0x48, 0x4D);
    private static IBrush Solid(byte r, byte g, byte b) => new ImmutableSolidColorBrush(Color.FromRgb(r, g, b));
    private double _shown;   // 0..1 smoothed bar
    private double _hold;    // 0..1 peak marker

    private static readonly IBrush Gradient = Make();
    private IBrush Track => this.TryFindResource("Panel2Brush", ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.DimGray;     // follows the colour theme

    private static IBrush Make()
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative)
        };
        b.GradientStops.Add(new GradientStop(Color.FromRgb(0x2F, 0xB6, 0x7C), 0.0));
        b.GradientStops.Add(new GradientStop(Color.FromRgb(0x2F, 0xB6, 0x7C), 0.70));
        b.GradientStops.Add(new GradientStop(Color.FromRgb(0xF5, 0xA5, 0x24), 0.85));
        b.GradientStops.Add(new GradientStop(Color.FromRgb(0xE5, 0x48, 0x4D), 1.0));
        return b.ToImmutable();
    }

    public LevelMeter() { }

    protected override Size MeasureOverride(Size available) => Vertical ? new Size(12, 60) : new Size(40, 8);

    /// <summary>Feed the latest linear peak (0..1+). Call at the UI refresh rate.</summary>
    public void Push(float peak)
    {
        double db = peak <= 0.00001f ? FloorDb : Math.Max(FloorDb, 20 * Math.Log10(peak));
        double v = (db - FloorDb) / -FloorDb;
        // fast attack, slow release
        _shown = v > _shown ? v : Math.Max(v, _shown - 0.04);
        _hold = v > _hold ? v : Math.Max(_shown, _hold - 0.012);
        InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        if (Vertical) { RenderUpright(dc, w, h); return; }
        dc.DrawRectangle(Track, null, new Rect(0, 0, w, h), 3, 3);

        // The gradient spans the full width; clip to the current level so colours stay tied to dB.
        double fw = _shown * w;
        if (fw > 0.5)
        {
            using (dc.PushClip(new RoundedRect(new Rect(0, 0, fw, h), 3)))
                dc.DrawRectangle(Gradient, null, new Rect(0, 0, w, h));
        }
        if (_hold > 0.02)
        {
            double x = Math.Min(w - 2, _hold * w);
            dc.DrawRectangle(Brushes.White, null, new Rect(x, 0, 2, h));
        }
    }

    /// <summary>Lit segments from the bottom (3 px, 2 px apart), the colour fixed by the height each one stands for.</summary>
    private void RenderUpright(DrawingContext dc, double w, double h)
    {
        const double seg = 3, step = 5;
        int n = Math.Max(1, (int)((h + step - seg) / step));
        var track = Track;
        double amberAt = Place(-18), redAt = Place(-9);
        for (int i = 0; i < n; i++)
        {
            double top = (i + 1.0) / n;                       // the level this segment stands for
            double y = h - (i * step) - seg;
            var brush = top <= _shown + 0.0001 ? (top > redAt ? Red : top > amberAt ? Amber : Green) : track;
            dc.DrawRectangle(brush, null, new Rect(0, y, w, seg), 1, 1);
        }
        if (_hold > 0.02)
        {
            double y = Math.Clamp(h - _hold * h, 0, h - 2);
            dc.DrawRectangle(Brushes.White, null, new Rect(0, y, w, 2));
        }
    }
}
