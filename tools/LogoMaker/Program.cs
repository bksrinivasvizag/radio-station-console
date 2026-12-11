using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Radio Station Console's logo, drawn from shapes at each size (a 256-unit design, fewer details at small sizes, so every
// size is sharp): a blue tile, a white microphone, sound waves and the star of light.
//   dotnet run --project tools/LogoMaker -- <folder>
// writes app.ico and logo-<size>.png there. Copy them as assets/README.md says.
class Program
{
    static readonly Color Top = Color.FromRgb(0x2E, 0x8B, 0xFF), Bottom = Color.FromRgb(0x0B, 0x3A, 0xA8), Slot = Color.FromRgb(0x14, 0x56, 0xC8);

    static void DrawLogo(DrawingContext dc, double size)
    {
        double s = size / 256.0;
        // how much detail fits: tiny (16-20) the microphone alone and big; small (24-30) one wave each side;
        // medium (32-48) two waves, the star and two slots; large everything
        int level = size <= 20 ? 0 : size <= 30 ? 1 : size <= 48 ? 2 : 3;
        double minLine = level <= 1 ? 1.8 : 1.6;
        var white = Brushes.White;

        var bg = new LinearGradientBrush(Top, Bottom, new Point(0.15, 0), new Point(0.85, 1));
        bg.Freeze();
        double r = 58 * s;
        dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, size, size), r, r);

        // the microphone, waves and star are drawn into a group first, then centred on the tile (by whole pixels, so small sizes stay sharp)
        var art = new DrawingGroup();
        using (var adc = art.Open()) DrawArt(adc, size, s, level, minLine, white);
        var b = art.Bounds;
        double dy = Math.Round(size / 2 - (b.Top + b.Bottom) / 2);
        dc.PushTransform(new TranslateTransform(0, dy));
        dc.DrawDrawing(art);
        dc.Pop();
    }

    static void DrawArt(DrawingContext dc, double size, double s, int level, double minLine, Brush white)
    {

        Pen P(double units, Brush? b = null) { var p = new Pen(b ?? white, Math.Max(units * s, minLine)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; p.Freeze(); return p; }
        Point Pt(double x, double y) => new(x * s, y * s);

        // the parts' sizes for this level (in the 256-unit design)
        double capW = new[] { 84.0, 64, 58, 58 }[level], capH = new[] { 104.0, 88, 90, 90 }[level], capY = new[] { 36.0, 56, 58, 58 }[level];
        double holdR = new[] { 66.0, 50, 46, 46 }[level], holdY = new[] { 116.0, 118, 120, 120 }[level];
        double line = new[] { 20.0, 16, 11, 11 }[level], footHalf = new[] { 40.0, 32, 28, 28 }[level], footY = new[] { 214.0, 196, 194, 194 }[level];
        double[] waves = level switch { 0 => Array.Empty<double>(), 1 => new[] { 98.0 }, _ => new[] { 80.0, 104.0 } };
        double waveCy = 104;

        var cap = new Rect(Pt(128 - capW / 2, capY), Pt(128 + capW / 2, capY + capH));
        dc.DrawRoundedRectangle(white, null, cap, cap.Width / 2, cap.Width / 2);
        if (level >= 2)
        {
            var slot = P(7, new SolidColorBrush(Slot));
            double[] ys = level == 2 ? new double[] { 90, 112 } : new double[] { 84, 102, 120 };
            foreach (var y in ys) dc.DrawLine(slot, Pt(128 - capW / 2 + 13, y), Pt(128 + capW / 2 - 13, y));
        }

        var u = new StreamGeometry();
        using (var g = u.Open())
        {
            g.BeginFigure(Pt(128 - holdR, holdY - 10), false, false);
            g.LineTo(Pt(128 - holdR, holdY), true, true);
            g.ArcTo(Pt(128 + holdR, holdY), new Size(holdR * s, holdR * s), 0, false, SweepDirection.Counterclockwise, true, true);
            g.LineTo(Pt(128 + holdR, holdY - 10), true, true);
        }
        u.Freeze();
        dc.DrawGeometry(null, P(line), u);
        dc.DrawLine(P(line), Pt(128, holdY + holdR), Pt(128, footY));
        dc.DrawLine(P(line), Pt(128 - footHalf, footY), Pt(128 + footHalf, footY));

        foreach (double rad in waves)
            foreach (int side in new[] { -1, 1 })
            {
                double span = level == 1 ? 30 : 32;
                double a0 = (side < 0 ? 180 : 0) - span, a1 = (side < 0 ? 180 : 0) + span;
                Point At(double deg) => Pt(128 + rad * Math.Cos(deg * Math.PI / 180), waveCy + rad * Math.Sin(deg * Math.PI / 180));
                var arc = new StreamGeometry();
                using (var g = arc.Open())
                {
                    g.BeginFigure(At(a0), false, false);
                    g.ArcTo(At(a1), new Size(rad * s, rad * s), 0, false, SweepDirection.Clockwise, true, true);
                }
                arc.Freeze();
                var brush = rad > 100 && level >= 2 ? new SolidColorBrush(Color.FromArgb(0xD8, 255, 255, 255)) : white;
                dc.DrawGeometry(null, P(level == 1 ? 15 : 12, brush), arc);
            }

        if (level >= 2)
        {
            double cx = 128, cy = 30, R = level == 2 ? 20 : 17, rin = R * 0.24;
            var star = new StreamGeometry();
            using (var g = star.Open())
            {
                for (int i = 0; i < 8; i++)
                {
                    double ang = -Math.PI / 2 + i * Math.PI / 4, rr = i % 2 == 0 ? R : rin;
                    var p = Pt(cx + rr * Math.Cos(ang), cy + rr * Math.Sin(ang));
                    if (i == 0) g.BeginFigure(p, true, true); else g.LineTo(p, true, true);
                }
            }
            star.Freeze();
            dc.DrawGeometry(white, null, star);
        }
    }

    static BitmapSource Render(Action<DrawingContext> draw, int w, int h)
    {
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        using (var dc = dv.RenderOpen()) draw(dc);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    static byte[] Png(BitmapSource b)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(b));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    [STAThread]
    static void Main(string[] args)
    {
        string outDir = args.Length > 0 ? args[0] : "out";
        Directory.CreateDirectory(outDir);
        foreach (int sz in new[] { 1024, 512, 256, 192, 180, 128, 64, 48, 32, 24, 16 })
            File.WriteAllBytes(Path.Combine(outDir, $"logo-{sz}.png"), Png(Render(dc => DrawLogo(dc, sz), sz, sz)));

        // the Windows icon: every size Windows asks for at 100 % to 200 % scaling, each drawn at its own size (PNG entries)
        var sizes = new[] { 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 128, 256 };
        var pngs = sizes.Select(sz => Png(Render(dc => DrawLogo(dc, sz), sz, sz))).ToArray();
        using var ico = new BinaryWriter(File.Create(Path.Combine(outDir, "app.ico")));
        ico.Write((short)0); ico.Write((short)1); ico.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            ico.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); ico.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            ico.Write((byte)0); ico.Write((byte)0); ico.Write((short)1); ico.Write((short)32);
            ico.Write(pngs[i].Length); ico.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) ico.Write(p);
        Console.WriteLine($"Made app.ico and the logo PNGs in {Path.GetFullPath(outDir)}");
    }
}
