using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace RadioPlayer.Controls;

/// <summary>
/// A line icon drawn from 24×24 outlines — the same shapes as the icons of BK Audio Player (the user's own MIT-licensed app):
/// <c>&lt;c:Icon Kind="shuffle"/&gt;</c>. It takes its colour from the text colour around it (Foreground), 18×18 unless sized.
/// The Segoe MDL2 glyphs the WPF windows wrote as text have drawn kinds here too (phone, eye, grip, more, addFile, addFolder,
/// chevronUp, sort, error, minimize — see the list at the end of <see cref="Specs"/>).
/// </summary>
public sealed class Icon : Control
{
    public static readonly StyledProperty<string> KindProperty = AvaloniaProperty.Register<Icon, string>(nameof(Kind), "");

    /// <summary>The text colour around the icon (inherited, as WPF's TextElement.Foreground).</summary>
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Icon>();

    public string Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    static Icon() => AffectsRender<Icon>(KindProperty, ForegroundProperty);

    // 18×18 unless sized. An icon given a smaller Width/Height (or put in a smaller space) is drawn that small: asking for 18 there
    // made WPF draw it at 18 and cut off its right and bottom edges (the refresh, speed and moon icons of the player looked broken).
    protected override Size MeasureOverride(Size availableSize) => new(Math.Min(18, availableSize.Width), Math.Min(18, availableSize.Height));

    public override void Render(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(Kind) || !Shapes.Value.TryGetValue(Kind, out var parts)) return;
        double w = Bounds.Width, h = Bounds.Height;
        double s = Math.Min(w, h) / 24.0;
        if (s <= 0 || double.IsNaN(s) || double.IsInfinity(s)) return;
        double ox = (w - 24 * s) / 2, oy = (h - 24 * s) / 2;
        var brush = Foreground ?? Brushes.Gray;
        using (dc.PushTransform(new Matrix(s, 0, 0, s, ox, oy)))
        {
            foreach (var p in parts)
            {
                IPen? pen = p.Stroke ? new Pen(brush, p.Width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round) : null;
                dc.DrawGeometry(p.Fill ? brush : null, pen, p.Geometry);
            }
        }
    }

    /// <summary>True when there is a drawing called <paramref name="kind"/>.</summary>
    public static bool Has(string kind) => Specs.ContainsKey(kind) || Specs.Keys.Any(k => string.Equals(k, kind, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ the shapes

    private sealed record Part(Geometry Geometry, bool Fill, bool Stroke, double Width);

    // Each part: "s" stroke, "f" fill, "b" both, optionally followed by a stroke width ("s2.4"); then "|" and the outline:
    // path data, or "rect x y w h r", or "circle cx cy r", or "text cx baseline size words" (bold, centred on cx).
    // (Path data is written with every command letter, as Avalonia's path parser and WPF's read it alike.)
    private static readonly Dictionary<string, string[]> Specs = new()
    {
        ["play"] = new[] { "f|M7 4.5v15l12.5-7.5z" },
        ["pin"] = new[] { "s|M9 3h6l-1 7l3.5 3.5V15h-11v-1.5L10 10z", "s|M12 15v6" },
        ["back10"] = new[] { "s|M4.5 12a7.5 7.5 0 1 0 2.2-5.3L4.5 9", "s|M4.5 4.5V9H9", "f|text 13 15.6 7.5 10" },
        ["fwd10"] = new[] { "s|M19.5 12a7.5 7.5 0 1 1-2.2-5.3L19.5 9", "s|M19.5 4.5V9H15", "f|text 11 15.6 7.5 10" },
        ["pause"] = new[] { "f|rect 6 4.5 4 15 1", "f|rect 14 4.5 4 15 1" },
        ["prev"] = new[] { "s|M6 5v14", "b|M19 5L9 12l10 7z" },
        ["next"] = new[] { "s|M18 5v14", "b|M5 5l10 7l-10 7z" },
        ["stop"] = new[] { "f|rect 6 6 12 12 1.5" },
        ["fade"] = new[] { "s|M3 6h3l4 4l4 4h7", "s|M17 10l4 4l-4 4" },
        ["shuffle"] = new[] { "s|M16 3h5v5", "s|M4 20L21 3", "s|M21 16v5h-5", "s|M15 15l6 6", "s|M4 4l5 5" },
        ["repeat"] = new[] { "s|M17 2l4 4l-4 4", "s|M3 11V9a3 3 0 0 1 3-3h15", "s|M7 22l-4-4l4-4", "s|M21 13v2a3 3 0 0 1-3 3H3" },
        ["repeat1"] = new[] { "s|M17 2l4 4l-4 4", "s|M3 11V9a3 3 0 0 1 3-3h15", "s|M7 22l-4-4l4-4", "s|M21 13v2a3 3 0 0 1-3 3H3", "s2.4|M10.6 10.2L12.4 9v6.2" },
        ["vol"] = new[] { "b|M11 5L6 9H2v6h4l5 4z", "s|M15.5 8.5a5 5 0 0 1 0 7", "s|M19 5a10 10 0 0 1 0 14" },
        ["volLow"] = new[] { "b|M11 5L6 9H2v6h4l5 4z", "s|M15.5 8.5a5 5 0 0 1 0 7" },
        ["mute"] = new[] { "b|M11 5L6 9H2v6h4l5 4z", "s|M22 9l-6 6", "s|M16 9l6 6" },
        ["speaker"] = new[] { "s|rect 5 2 14 20 2", "s|circle 12 14 4", "b|circle 12 6.5 1" },
        ["headphones"] = new[] { "s|M3 18v-6a9 9 0 0 1 18 0v6", "b|M21 19a2 2 0 0 1-2 2h-1v-6h3z", "b|M3 19a2 2 0 0 0 2 2h1v-6H3z" },
        ["timer"] = new[] { "s|circle 12 13.5 7.5", "s|M12 9.5v4l2.5 2", "s|M9.5 2.5h5" },
        ["between"] = new[] { "s|M3 7c7 0 11 10 18 10", "s|M3 17c7 0 11-10 18-10" },
        ["silence"] = new[] { "s|M5 5v14M19 5v14", "s2.6|M9.5 12h0.01M12 12h0.01M14.5 12h0.01" },
        ["refresh"] = new[] { "s|M21 12a9 9 0 1 1-3-6.7L21 8", "s|M21 3v5h-5" },
        ["note"] = new[] { "s|M9 18V5l12-2v13", "b|circle 6 18 3", "b|circle 18 16 3" },
        ["heart"] = new[] { "s|M20.8 4.6a5.5 5.5 0 0 0-7.8 0L12 5.7l-1-1.1a5.5 5.5 0 0 0-7.8 7.8L12 21l8.8-8.6a5.5 5.5 0 0 0 0-7.8z" },
        ["heartFill"] = new[] { "b|M20.8 4.6a5.5 5.5 0 0 0-7.8 0L12 5.7l-1-1.1a5.5 5.5 0 0 0-7.8 7.8L12 21l8.8-8.6a5.5 5.5 0 0 0 0-7.8z" },
        ["speed"] = new[] { "s|M12 14l4-4", "s|M3.3 19a10 10 0 1 1 17.4 0" },
        ["moon"] = new[] { "s|M21 12.8A9 9 0 1 1 11.2 3a7 7 0 0 0 9.8 9.8z" },
        ["announce"] = new[] { "s|M3 10v4h3l8 4V6l-8 4z", "s|M17.5 9a4.5 4.5 0 0 1 0 6", "s|M7 14v4.2a0.8 0.8 0 0 0 0.8 0.8H10" },
        ["stopEach"] = new[] { "f|M5 5v14l9-7z", "f|rect 16 5 3 14 1" },
        ["clearEnd"] = new[] { "s|M3 6h13M3 11h10M3 16h6", "s|M14.5 14.5l6 6M20.5 14.5l-6 6" },
        ["removePlayed"] = new[] { "s|M3 6h13M3 11h13M3 16h8", "s|M14.5 17.5h6.5" },
        ["check"] = new[] { "s3|M5 12l5 5l9-10" },
        // the operator lock's padlock in the top bar (BK Audio Player's shapes): closed, and open while the PIN was typed
        ["lock"] = new[] { "s|rect 5 11 14 10 2", "s|M8 11V7a4 4 0 0 1 8 0v4" },
        ["unlock"] = new[] { "s|rect 5 11 14 10 2", "s|M8 11V7a4 4 0 0 1 7.6-1.7" },
        ["x"] = new[] { "s|M6 6l12 12M18 6L6 18" },
        // the playlist's right-click menu (BK Audio Player's icons)
        ["playSmall"] = new[] { "f|M8 5v14l11-7z" },
        ["playNext"] = new[] { "s|M3 6h12M3 12h8M3 18h8", "b|M15 12v8l6-4z" },
        ["top"] = new[] { "s|M5 4h14", "s|M12 20V9", "s|M7 13l5-5l5 5" },
        ["bottom"] = new[] { "s|M5 20h14", "s|M12 4v11", "s|M7 11l5 5l5-5" },
        ["info"] = new[] { "s|circle 12 12 9", "s2.2|M12 11v5.5", "f|circle 12 7.6 1.4" },
        ["clock"] = new[] { "s|circle 12 12 9", "s|M12 7v5l3 2" },
        ["undo"] = new[] { "s|M8 4L4 8l4 4", "s|M4 8h10a5 5 0 0 1 0 10H9" },
        ["scissors"] = new[] { "s|circle 6 6 3", "s|circle 6 18 3", "s|M20 4L8.12 15.88M14.47 14.48L20 20M8.12 8.12L12 12" },
        ["hourglass"] = new[] { "s|M6 2h12M6 22h12", "s|M7 2v4c0 2 5 4 5 6s-5 4-5 6v4M17 2v4c0 2-5 4-5 6s5 4 5 6v4" },
        ["reveal"] = new[] { "s|M14 3h7v7", "s|M10 14L21 3", "s|M21 14v5a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5" },
        ["list"] = new[] { "s|M8 6h13M8 12h13M8 18h13", "f|circle 3.5 6 1", "f|circle 3.5 12 1", "f|circle 3.5 18 1" },
        ["save"] = new[] { "s|M19 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h11l5 5v11a2 2 0 0 1-2 2z", "s|M17 21v-8H7v8M7 3v5h8" },
        ["trash"] = new[] { "s|M3 6h18M8 6V4h8v2M6 6l1 14h10l1-14" },
        ["dot"] = Array.Empty<string>(),
        // the Library's folder tree
        ["chart"] = new[] { "s|M4 20V10M10 20V4M16 20v-7M22 20H2" },
        ["folderOpen"] = new[] { "s|M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v1H7l-4 9z", "s|M3 19l3-8h16l-3 8z" },
        ["search"] = new[] { "s|circle 11 11 7", "s|M21 21l-4.3-4.3" },
        ["plus"] = new[] { "s|M12 5v14M5 12h14" },
        ["edit"] = new[] { "s|M4 20h4L19 9l-4-4L4 16z", "s|M13.5 6.5l4 4" },
        ["database"] = new[] { "s|M4 6c0-1.7 3.6-3 8-3s8 1.3 8 3-3.6 3-8 3-8-1.3-8-3z", "s|M4 6v12c0 1.7 3.6 3 8 3s8-1.3 8-3V6", "s|M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3" },
        ["folder"] = new[] { "s|M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z" },
        ["chevronRight"] = new[] { "s|M9 6l6 6l-6 6" },
        ["chevronDown"] = new[] { "s|M6 9l6 6l6-6" },
        // the Recorder
        ["rec"] = new[] { "f|circle 12 12 7" },
        ["marker"] = new[] { "s|M6 21V4", "b|M6 4h11l-2.5 4l2.5 4H6z" },
        ["mic"] = new[] { "s|rect 9 3 6 11 3", "s|M5 11a7 7 0 0 0 14 0", "s|M12 18v3", "s|M9 21h6" },
        ["people"] = new[] { "s|circle 9 8 3.5", "s|M2.5 20c0-3.6 2.9-6 6.5-6s6.5 2.4 6.5 6", "s|M16 4.8a3.5 3.5 0 0 1 0 6.4", "s|M18 14.4c2 .8 3.5 2.7 3.5 5.6" },
        ["gear"] = new[] { "s1.7|M11.16 3.99L12.84 3.99L14.54 1.09L17.92 2.49L17.07 5.74L18.26 6.93L21.51 6.08L22.91 9.46L20.01 11.16L20.01 12.84L22.91 14.54L21.51 17.92L18.26 17.07L17.07 18.26L17.92 21.51L14.54 22.91L12.84 20.01L11.16 20.01L9.46 22.91L6.08 21.51L6.93 18.26L5.74 17.07L2.49 17.92L1.09 14.54L3.99 12.84L3.99 11.16L1.09 9.46L2.49 6.08L5.74 6.93L6.93 5.74L6.08 2.49L9.46 1.09z", "s1.7|circle 12 12 3.7" },
        ["calendar"] = new[] { "s|rect 3 5 18 16 2", "s|M3 10h18M8 3v4M16 3v4" },
        // MAC: the Segoe MDL2 glyphs the WPF windows wrote as text (the font exists only on Windows), drawn in the same line style
        ["phone"] = new[] { "s|rect 6.5 2 11 20 2.2", "s|M11 18h2" },                                                         // E8EA CellPhone (remote control)
        ["eye"] = new[] { "s|M2 12C4.5 7.5 8 5 12 5C16 5 19.5 7.5 22 12C19.5 16.5 16 19 12 19C8 19 4.5 16.5 2 12z", "s|circle 12 12 3" }, // E890 View (show / hide)
        ["grip"] = new[] { "s|M4 9.5h16M4 14.5h16" },                                                                             // E76F GripperBarHorizontal
        ["more"] = new[] { "f|circle 5 12 1.7", "f|circle 12 12 1.7", "f|circle 19 12 1.7" },                                     // E712 More (…)
        ["addFile"] = new[] { "s|M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z", "s|M14 3v5h5", "s|M12 11v6M9 14h6" }, // E8E5 OpenFile (add files)
        ["addFolder"] = new[] { "s|M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z", "s|M12 10v6M9 13h6" }, // E8F4 NewFolder
        ["chevronUp"] = new[] { "s|M6 15l6-6l6 6" },                                                                              // E70E ChevronUp
        ["sort"] = new[] { "s|M7 20V4", "s|M3 8l4-4l4 4", "s|M17 4v16", "s|M13 16l4 4l4-4" },                                  // E8CB Sort
        ["error"] = new[] { "s|circle 12 12 9", "s|M12 7.5v5.5", "f|circle 12 16.4 1.2" },                                       // E783 Error
        ["minimize"] = new[] { "s|M5 12h14" },                                                                                    // E921 ChromeMinimize
    };

    // Built on first use (a running app: the text parts need the platform's fonts).
    private static readonly Lazy<Dictionary<string, Part[]>> Shapes = new(Build);

    private static Dictionary<string, Part[]> Build()
    {
        var all = new Dictionary<string, Part[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, specs) in Specs)
        {
            var parts = new List<Part>();
            foreach (var spec in specs)
            {
                try { if (ParsePart(spec) is { } part) parts.Add(part); }
                catch { /* a bad outline is left out rather than stopping the window */ }
            }
            all[name] = parts.ToArray();
        }
        return all;
    }

    private static Part? ParsePart(string spec)
    {
        int bar = spec.IndexOf('|');
        string mode = spec[..bar], shape = spec[(bar + 1)..].Trim();
        bool fill = mode[0] is 'f' or 'b', stroke = mode[0] is 's' or 'b';
        double width = mode.Length > 1 ? double.Parse(mode[1..], CultureInfo.InvariantCulture) : 2;

        Geometry? g;
        if (shape.StartsWith("rect ", StringComparison.Ordinal))
        {
            var n = Numbers(shape[5..]);
            g = new RectangleGeometry(new Rect(n[0], n[1], n[2], n[3]), n[4], n[4]);
        }
        else if (shape.StartsWith("circle ", StringComparison.Ordinal))
        {
            var n = Numbers(shape[7..]);
            g = new EllipseGeometry(new Rect(n[0] - n[2], n[1] - n[2], 2 * n[2], 2 * n[2]));
        }
        else if (shape.StartsWith("text ", StringComparison.Ordinal))
        {
            var bits = shape[5..].Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
            var n = Numbers(string.Join(' ', bits[..3]));
            var ft = new FormattedText(bits[3], CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold), n[2], Brushes.Black);
            g = ft.BuildGeometry(new Point(n[0] - ft.Width / 2, n[1] - ft.Baseline));
        }
        else g = Geometry.Parse("F1 " + shape);
        return g == null ? null : new Part(g, fill, stroke, width);
    }

    private static double[] Numbers(string s)
        => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
}
