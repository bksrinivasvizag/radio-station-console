using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// Two parts side by side (a list and what belongs to it), or one above the other in a narrow box (<see cref="Stack"/>).
/// The gap between them can be dragged when that was asked for, and always when they stand one above the other.
/// </summary>
internal sealed class TwoParts : Grid
{
    private const double Gap = 12;
    private readonly Control _first, _second;
    private readonly GridSplitter _split = new() { Background = Brushes.Transparent, Focusable = false, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
    private readonly double _width, _leastFirst, _leastSecond, _share;
    private readonly bool _drag;

    /// <param name="firstWidth">The width of the first part beside the second.</param>
    /// <param name="share">The height of the first part above the second, as a part of the whole.</param>
    public TwoParts(Control first, Control second, double firstWidth, double leastFirst, double leastSecond, double share, bool drag = false)
    {
        (_first, _second, _width, _leastFirst, _leastSecond, _share, _drag) = (first, second, firstWidth, leastFirst, leastSecond, share, drag);
        Children.Add(first);
        Children.Add(_split);
        Children.Add(second);
        Stack(false);
    }

    /// <summary>One above the other (true), or side by side.</summary>
    public void Stack(bool above)
    {
        ColumnDefinitions.Clear();
        RowDefinitions.Clear();
        if (above)
        {
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(_share, GridUnitType.Star), MinHeight = 80 });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(Gap) });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1 - _share, GridUnitType.Star), MinHeight = 120 });
        }
        else
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(_width), MinWidth = _drag ? _leastFirst : 0 });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Gap) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = _drag ? _leastSecond : 0 });
        }
        _split.Width = above ? double.NaN : Gap;
        _split.Height = above ? Gap : double.NaN;
        _split.ResizeDirection = above ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        _split.IsVisible = above || _drag;
        int i = 0;
        foreach (var part in new Control[] { _first, _split, _second })
        {
            SetColumn(part, above ? 0 : i);
            SetRow(part, above ? i : 0);
            i++;
        }
    }
}
