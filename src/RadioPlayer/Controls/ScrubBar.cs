using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace RadioPlayer.Controls;

/// <summary>
/// A bar showing a 0..1 value that can be clicked / dragged (seek bar, volume bar): flat and level, upright
/// (<see cref="Vertical"/>: the value grows from the bottom), or the song's waveform (<see cref="Wave"/>, the player's seek bar).
/// <see cref="ValueChanged"/> fires while the user drags; <see cref="Committed"/> when they let go.
/// </summary>
public sealed class ScrubBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(ScrubBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(ScrubBar),
        new FrameworkPropertyMetadata(Brushes.SeaGreen, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(ScrubBar),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x2C, 0x35, 0x44)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WaveProperty = DependencyProperty.Register(
        nameof(Wave), typeof(bool), typeof(ScrubBar),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PeaksProperty = DependencyProperty.Register(
        nameof(Peaks), typeof(float[]), typeof(ScrubBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty VerticalProperty = DependencyProperty.Register(
        nameof(Vertical), typeof(bool), typeof(ScrubBar),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, Math.Clamp(value, 0, 1)); }
    /// <summary>Drawn as the song's waveform (<see cref="Peaks"/>), as on the On-air card.</summary>
    public bool Wave { get => (bool)GetValue(WaveProperty); set => SetValue(WaveProperty, value); }
    public float[]? Peaks { get => (float[]?)GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    /// <summary>Upright: the value grows from the bottom (the volume fader beside the playlist).</summary>
    public bool Vertical { get => (bool)GetValue(VerticalProperty); set => SetValue(VerticalProperty, value); }

    private double _hoverX = -1;
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    /// <summary>True while the user is dragging; owners should not overwrite <see cref="Value"/> meanwhile.</summary>
    public bool IsScrubbing { get; private set; }

    /// <summary>Locked: it shows its value, dimmed, and cannot be dragged (<see cref="LockedPress"/> tells that somebody tried).</summary>
    public bool Locked
    {
        get => _locked;
        set
        {
            if (_locked == value) return;
            _locked = value;
            Opacity = value ? 0.5 : 1;
            Cursor = value ? Cursors.Arrow : Cursors.Hand;
        }
    }
    private bool _locked;
    public event Action? LockedPress;

    public event Action<double>? ValueChanged;
    public event Action<double>? Committed;

    public ScrubBar()
    {
        Height = 10;
        SetResourceReference(TrackProperty, "HoverBrush");     // follows the colour theme
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        if (Wave)
        {
            WaveBar.Draw(dc, w, h, Peaks, Value, Fill);
            // where a click would jump to (while dragging: where it will jump to)
            double mx = IsScrubbing ? Math.Clamp(Value, 0, 1) * w : _hoverX;
            if (mx >= 0 && (IsMouseOver || IsScrubbing))
                dc.DrawRectangle(Brushes.White, null, new Rect(Math.Clamp(mx - 1, 0, w - 2), 0, 2, h));
            return;
        }
        if (Vertical)
        {
            double barW = Math.Min(w, 6);
            double x = (w - barW) / 2;
            dc.DrawRoundedRectangle(Track, null, new Rect(x, 0, barW, h), barW / 2, barW / 2);
            double fh = Math.Max(0, Math.Min(1, Value)) * h;
            if (fh > 0.5)
                dc.DrawRoundedRectangle(Fill, null, new Rect(x, h - fh, barW, fh), barW / 2, barW / 2);
            double ty = Math.Clamp(h - fh, 5, h - 5);
            dc.DrawRoundedRectangle(Brushes.White, new Pen(Fill, 1), new Rect(w / 2 - 9, ty - 5, 18, 10), 5, 5);
            return;
        }
        double barH = Math.Min(h, 6);
        double y = (h - barH) / 2;
        dc.DrawRoundedRectangle(Track, null, new Rect(0, y, w, barH), barH / 2, barH / 2);
        double fw = Math.Max(0, Math.Min(1, Value)) * w;
        if (fw > 0.5)
            dc.DrawRoundedRectangle(Fill, null, new Rect(0, y, fw, barH), barH / 2, barH / 2);
        if (IsMouseOver || IsScrubbing)
            dc.DrawEllipse(Brushes.White, new Pen(Fill, 1), new Point(Math.Max(5, Math.Min(w - 5, fw)), h / 2), 5, 5);
    }

    protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); _hoverX = -1; InvalidateVisual(); }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Locked) { LockedPress?.Invoke(); return; }
        IsScrubbing = true;
        CaptureMouse();
        Update(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsScrubbing) Update(e);
        else if (Wave)
        {
            _hoverX = e.GetPosition(this).X;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsScrubbing) return;
        Update(e);
        IsScrubbing = false;
        ReleaseMouseCapture();
        Committed?.Invoke(Value);
        InvalidateVisual();
    }

    // the mouse was taken away mid-drag (another window, a dialog): the drag ends where it was, as if let go
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!IsScrubbing) return;
        IsScrubbing = false;
        Committed?.Invoke(Value);
        InvalidateVisual();
    }

    private void Update(MouseEventArgs e)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var at = e.GetPosition(this);
        Value = Vertical ? (h - at.Y) / h : at.X / w;
        ValueChanged?.Invoke(Value);
    }
}
