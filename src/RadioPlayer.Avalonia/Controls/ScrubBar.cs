using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace RadioPlayer.Controls;

/// <summary>
/// A bar showing a 0..1 value that can be clicked / dragged (seek bar, volume bar): flat and level, upright
/// (<see cref="Vertical"/>: the value grows from the bottom), or the song's waveform (<see cref="Wave"/>, the player's seek bar).
/// <see cref="ValueChanged"/> fires while the user drags; <see cref="Committed"/> when they let go.
/// </summary>
public sealed class ScrubBar : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<ScrubBar, double>(nameof(Value), 0.0);

    public static readonly StyledProperty<IBrush> FillProperty = AvaloniaProperty.Register<ScrubBar, IBrush>(nameof(Fill), Brushes.SeaGreen);

    public static readonly StyledProperty<IBrush> TrackProperty = AvaloniaProperty.Register<ScrubBar, IBrush>(
        nameof(Track), new ImmutableSolidColorBrush(Color.FromRgb(0x2C, 0x35, 0x44)));

    public static readonly StyledProperty<bool> WaveProperty = AvaloniaProperty.Register<ScrubBar, bool>(nameof(Wave));

    public static readonly StyledProperty<float[]?> PeaksProperty = AvaloniaProperty.Register<ScrubBar, float[]?>(nameof(Peaks));

    public static readonly StyledProperty<bool> VerticalProperty = AvaloniaProperty.Register<ScrubBar, bool>(nameof(Vertical));

    static ScrubBar() => AffectsRender<ScrubBar>(ValueProperty, FillProperty, TrackProperty, WaveProperty, PeaksProperty, VerticalProperty);

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, Math.Clamp(value, 0, 1)); }
    /// <summary>Drawn as the song's waveform (<see cref="Peaks"/>), as on the On-air card.</summary>
    public bool Wave { get => GetValue(WaveProperty); set => SetValue(WaveProperty, value); }
    public float[]? Peaks { get => GetValue(PeaksProperty); set => SetValue(PeaksProperty, value); }
    /// <summary>Upright: the value grows from the bottom (the volume fader beside the playlist).</summary>
    public bool Vertical { get => GetValue(VerticalProperty); set => SetValue(VerticalProperty, value); }

    private double _hoverX = -1;
    public IBrush Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public IBrush Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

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
            Cursor = new Cursor(value ? StandardCursorType.Arrow : StandardCursorType.Hand);
        }
    }
    private bool _locked;
    public event Action? LockedPress;

    public event Action<double>? ValueChanged;
    public event Action<double>? Committed;

    public ScrubBar()
    {
        Height = 10;
        this.SetResourceReference(TrackProperty, "HoverBrush");     // follows the colour theme
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public override void Render(DrawingContext dc)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        if (Wave)
        {
            WaveBar.Draw(dc, w, h, Peaks, Value, Fill);
            // where a click would jump to (while dragging: where it will jump to)
            double mx = IsScrubbing ? Math.Clamp(Value, 0, 1) * w : _hoverX;
            if (mx >= 0 && (IsPointerOver || IsScrubbing))
                dc.DrawRectangle(Brushes.White, null, new Rect(Math.Clamp(mx - 1, 0, Math.Max(0, w - 2)), 0, 2, h));
            return;
        }
        if (Vertical)
        {
            double barW = Math.Min(w, 6);
            double x = (w - barW) / 2;
            dc.DrawRectangle(Track, null, new Rect(x, 0, barW, h), barW / 2, barW / 2);
            double fh = Math.Max(0, Math.Min(1, Value)) * h;
            if (fh > 0.5)
                dc.DrawRectangle(Fill, null, new Rect(x, h - fh, barW, fh), barW / 2, barW / 2);
            double ty = Math.Clamp(h - fh, 5, Math.Max(5, h - 5));
            dc.DrawRectangle(Brushes.White, new Pen(Fill, 1), new Rect(w / 2 - 9, ty - 5, 18, 10), 5, 5);
            return;
        }
        double barH = Math.Min(h, 6);
        double y = (h - barH) / 2;
        dc.DrawRectangle(Track, null, new Rect(0, y, w, barH), barH / 2, barH / 2);
        double fw = Math.Max(0, Math.Min(1, Value)) * w;
        if (fw > 0.5)
            dc.DrawRectangle(Fill, null, new Rect(0, y, fw, barH), barH / 2, barH / 2);
        if (IsPointerOver || IsScrubbing)
            dc.DrawEllipse(Brushes.White, new Pen(Fill, 1), new Point(Math.Max(5, Math.Min(w - 5, fw)), h / 2), 5, 5);
    }

    protected override void OnPointerEntered(PointerEventArgs e) { base.OnPointerEntered(e); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _hoverX = -1; InvalidateVisual(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (Locked) { LockedPress?.Invoke(); return; }
        IsScrubbing = true;
        e.Pointer.Capture(this);
        Update(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (IsScrubbing) Update(e);
        else if (Wave)
        {
            _hoverX = e.GetPosition(this).X;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton != MouseButton.Left || !IsScrubbing) return;
        Update(e);
        IsScrubbing = false;
        e.Pointer.Capture(null);
        Committed?.Invoke(Value);
        InvalidateVisual();
    }

    // the pointer was taken away mid-drag (another window, a dialog): the drag ends where it was, as if let go
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (!IsScrubbing) return;
        IsScrubbing = false;
        Committed?.Invoke(Value);
        InvalidateVisual();
    }

    private void Update(PointerEventArgs e)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0) return;
        var at = e.GetPosition(this);
        Value = Vertical ? (h - at.Y) / h : at.X / w;
        ValueChanged?.Invoke(Value);
    }
}
