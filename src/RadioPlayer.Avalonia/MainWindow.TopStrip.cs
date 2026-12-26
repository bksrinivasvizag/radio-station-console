using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The top strip is elastic: drag the gap between two cards to make one wider and the other narrower, drag under the strip
/// to make it taller or lower, double-click a gap to put the sizes back. The sizes are saved; "Lock the layout" stops it.
/// A hidden card gives its room to the others.
/// </summary>
public partial class MainWindow
{
    // clock, last track, on air, coming up next (shares of the room), then the AUTO / Settings part (pixels)
    private static readonly double[] DefaultStripSizes = { 0.6, 1, 1.75, 1, 196 };
    private static readonly double[] StripMinWidths = { 110, 120, 240, 120, 180 };
    private const double DefaultStripHeight = 118, StripMinHeight = 104, StripMaxHeight = 260;

    private ColumnDefinition[] _stripCols = null!;
    private Control[] _stripParts = null!;
    private Thumb[] _stripGrips = null!;
    private int _gripLeft = -1, _gripRight = -1;
    private double _gripStartX, _gripStartLeft, _gripStartRight, _heightStartY, _heightStart;

    private void InitTopStrip()
    {
        // (ClockColumn, LastColumn, OnAirColumn, NextColumn, SideColumn: the strip's columns 0, 2, 4, 6 and 8; the gaps are between)
        var cols = TopStrip.ColumnDefinitions;
        _stripCols = new[] { cols[0], cols[2], cols[4], cols[6], cols[8] };
        _stripParts = new Control[] { ClockCard, LastCard, OnAirCard, NextCard, SidePanel };
        _stripGrips = new[] { StripGrip0, StripGrip1, StripGrip2, StripGrip3 };
        foreach (var g in _stripGrips)
        {
            g.DragStarted += StripGrip_DragStarted;
            g.DragDelta += StripGrip_DragDelta;
            g.DragCompleted += (_, _) => SaveStripSizes();
            OnGripDoubleClick(g, ResetStripSizes);
        }
        // (the pointer's way on the window = its way on the grip + the way the grip itself moved, as the strip grew)
        StripHeightGrip.DragStarted += (_, _) =>
        {
            _heightStartY = GripTop();
            _heightStart = TopStrip.Bounds.Height;
        };
        StripHeightGrip.DragDelta += (_, e) =>
            TopStrip.Height = Math.Clamp(_heightStart + e.Vector.Y + GripTop() - _heightStartY, StripMinHeight, StripMaxHeight);
        StripHeightGrip.DragCompleted += (_, _) => StripHeightDragged();
        OnGripDoubleClick(StripHeightGrip, ResetStripSizes);
        UpdateStripColumns();
    }

    private double GripTop() => StripHeightGrip.TranslatePoint(new Point(0, 0), this)?.Y ?? 0;

    /// <summary>
    /// WPF's MouseDoubleClick on a grip. (A grip takes the press for its drag and no double-tap reaches it, so the second press is
    /// seen on its way in; it then starts no drag.)
    /// </summary>
    private static void OnGripDoubleClick(Thumb grip, Action action)
        => grip.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.ClickCount != 2 || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            action();
        }, RoutingStrategies.Tunnel);

    private double[] StripSizes()
    {
        var s = _settings.TopStripSizes;
        return s is { Count: 5 } && s.All(v => v > 0 && double.IsFinite(v)) ? s.ToArray() : DefaultStripSizes.ToArray();
    }

    /// <summary>Puts the saved sizes on the strip; a hidden card and its gap take no room.</summary>
    private void UpdateStripColumns()
    {
        if (_stripCols == null) return;
        var sizes = StripSizes();
        bool locked = LayoutFrozen;
        for (int i = 0; i < 5; i++)
        {
            bool shown = _stripParts[i].IsVisible;
            _stripCols[i].MinWidth = shown ? StripMinWidths[i] : 0;
            _stripCols[i].Width = !shown ? new GridLength(0)
                                : i == 4 ? new GridLength(sizes[4]) : new GridLength(sizes[i], GridUnitType.Star);
            if (i == 4) continue;
            TopStrip.ColumnDefinitions[i * 2 + 1].Width = new GridLength(shown ? 10 : 0);
            _stripGrips[i].IsVisible = shown && !locked;
            ToolTip.SetTip(_stripGrips[i], "Drag to make the cards wider or narrower · double-click to put the sizes back");
        }
        StripHeightGrip.IsVisible = !locked;
        ToolTip.SetTip(StripHeightGrip, "Drag to make the top strip taller or lower · double-click to put the sizes back");
        ShowLogoSize();                     // (and the strip's height: a big logo needs more)
    }

    private void StripHeightDragged()
    {
        if (Math.Abs(TopStrip.Height - _heightStart) < 0.5) return;      // only pressed: the height a big logo gave it is not the user's own
        _settings.TopStripHeight = TopStrip.Height;
        LogoFollowsStrip(TopStrip.Height);
        _settings.Save();
        ShowLogoSize();
    }

    /// <summary>Where the grip being dragged is on the strip now (it moves as the cards beside it change width).</summary>
    private double GripX(Thumb grip) => grip.TranslatePoint(new Point(0, 0), TopStrip)?.X ?? 0;

    private void StripGrip_DragStarted(object? sender, VectorEventArgs e)
    {
        int k = Array.IndexOf(_stripGrips, sender);
        _gripLeft = _gripRight = -1;
        if (k < 0) return;
        int right = Enumerable.Range(k + 1, 4 - k).FirstOrDefault(i => _stripParts[i].IsVisible, -1);
        if (right < 0) return;
        // from now on every share is in pixels, so changing two of them leaves the other cards as they are
        for (int i = 0; i < 4; i++)
            if (_stripCols[i].Width.IsStar) _stripCols[i].Width = new GridLength(Math.Max(1, _stripCols[i].ActualWidth), GridUnitType.Star);
        _gripLeft = k;
        _gripRight = right;
        _gripStartX = GripX(_stripGrips[k]);
        _gripStartLeft = _stripCols[k].ActualWidth;
        _gripStartRight = _stripCols[right].ActualWidth;
    }

    private void StripGrip_DragDelta(object? sender, VectorEventArgs e)
    {
        if (_gripLeft < 0) return;
        var left = _stripCols[_gripLeft];
        var right = _stripCols[_gripRight];
        double total = _gripStartLeft + _gripStartRight;
        // (the pointer's way on the strip = its way on the grip + the way the grip itself moved)
        double moved = e.Vector.X + GripX(_stripGrips[_gripLeft]) - _gripStartX;
        double newLeft = Math.Clamp(_gripStartLeft + moved, left.MinWidth, Math.Max(left.MinWidth, total - right.MinWidth));
        left.Width = new GridLength(newLeft, GridUnitType.Star);
        right.Width = _gripRight == 4 ? new GridLength(total - newLeft) : new GridLength(total - newLeft, GridUnitType.Star);
    }

    private void SaveStripSizes()
    {
        if (_gripLeft < 0) return;
        _gripLeft = _gripRight = -1;
        var old = StripSizes();
        double oldSum = 0, newSum = 0;
        for (int i = 0; i < 4; i++)
        {
            if (!_stripParts[i].IsVisible) continue;
            oldSum += old[i];
            newSum += _stripCols[i].Width.Value;
        }
        double f = oldSum > 0 ? newSum / oldSum : 1;      // a hidden card keeps its share, in the same measure as the others
        var sizes = new List<double>();
        for (int i = 0; i < 4; i++)
            sizes.Add(_stripParts[i].IsVisible ? _stripCols[i].Width.Value : old[i] * f);
        sizes.Add(_stripParts[4].IsVisible ? _stripCols[4].Width.Value : old[4]);
        _settings.TopStripSizes = sizes;
        _settings.Save();
    }

    private void ResetStripSizes()
    {
        _settings.TopStripSizes = new();
        _settings.TopStripHeight = DefaultStripHeight;
        _settings.StationLogoSize = LogoSize.Automatic;
        _settings.Save();
        UpdateStripColumns();
        SetStatus("The top strip is back to its first sizes.");
    }
}
