namespace RadioPlayer.Core.Services;

/// <summary>
/// How wide the box with the station's logo and name is at the top left of the player, in percent. 100 % is the box as it is at first:
/// the logo as big as fits the strip at its first height, and the name under it on one line. <see cref="Automatic"/> (0): the logo
/// fills the strip, whatever the strip's height. What is in a box of a given width: <see cref="LogoBox"/>.
/// </summary>
public static class LogoSize
{
    public const double Automatic = 0, MinPercent = 40, MaxPercent = 250;

    /// <summary>The room the logo has at 100 %.</summary>
    public const double FitWidth = 218, FitHeight = 78;

    /// <summary>What the card takes round the logo (padding and border), and its smallest inside.</summary>
    public const double AroundWidth = 22, AroundHeight = 18, LeastInside = 68;

    /// <summary>The letters of the name: as usual, the smallest, and the smallest on one line (before that the name goes on two).</summary>
    public const double NameSize = 13, SmallestName = 10, SmallestOnOneLine = 11;

    /// <summary>A size as it was saved: automatic when it makes no sense, else within the limits.</summary>
    public static double Clean(double percent)
        => double.IsFinite(percent) && percent > 0 ? Math.Clamp(percent, MinPercent, MaxPercent) : Automatic;
}

/// <summary>The station's name under the logo: its text (with a line break when it is on two lines), its letters, and the height it takes.</summary>
public sealed record LogoName(string Text, int Lines, double FontSize)
{
    public double Height => Lines == 0 ? 0 : 4 + Math.Ceiling(Lines * FontSize * 1.36);
}

/// <summary>
/// The box with one station's logo and name: whatever its width, the logo and the name fit in it. Made narrower, the letters get a
/// little smaller, then the name goes on two lines, and the logo gets as small as the box; the strip keeps its height. Made wider than
/// at first, the logo grows with it, and the strip gets as high as the logo needs. All widths are those inside the card.
/// </summary>
public sealed class LogoBox
{
    /// <summary>How the box looks at one width.</summary>
    public sealed record Look(double Inside, LogoName Name, double LogoWidth, double LogoHeight, double StripHeight);

    private readonly double _shape;                  // the picture's width for a height of 1
    private readonly string _name, _twoLines;
    private readonly double _oneWidth, _twoWidth;    // the name's width on one line and on two, in the usual letters

    /// <param name="widthOf">The width of a text in the name's font, with letters of <see cref="LogoSize.NameSize"/>.</param>
    public LogoBox(double picWidth, double picHeight, string name, Func<string, double> widthOf)
    {
        _shape = picWidth > 0 && picHeight > 0 ? picWidth / picHeight : 1;
        var words = (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        _name = _twoLines = string.Join(' ', words);
        _oneWidth = _twoWidth = _name.Length > 0 ? widthOf(_name) : 0;
        for (int i = 1; i < words.Length; i++)       // the break that makes the longer of the two lines shortest
        {
            string first = string.Join(' ', words[..i]), second = string.Join(' ', words[i..]);
            double w = Math.Max(widthOf(first), widthOf(second));
            if (w < _twoWidth) (_twoWidth, _twoLines) = (w, first + "\n" + second);
        }
        Normal = Math.Min(LogoSize.FitWidth, Math.Max(Math.Max(_oneWidth, LogoSize.LeastInside), Math.Min(LogoSize.FitWidth, LogoSize.FitHeight * _shape)));
        double least = Math.Max(_twoWidth * LogoSize.SmallestName / LogoSize.NameSize, LogoSize.LeastInside);
        Least = Math.Min(Normal, Math.Max(least, Normal * LogoSize.MinPercent / 100));
    }

    /// <summary>The width at 100 %.</summary>
    public double Normal { get; }

    /// <summary>The narrowest box: the name on two lines in the smallest letters.</summary>
    public double Least { get; }

    public double PercentOf(double inside) => inside / Normal * 100;

    /// <summary>The name as it fits in this width.</summary>
    public LogoName NameIn(double width)
    {
        if (_name.Length == 0) return new LogoName("", 0, LogoSize.NameSize);
        double one = LogoSize.NameSize * width / _oneWidth;
        bool two = _twoLines != _name && one < LogoSize.SmallestOnOneLine;
        double size = two ? LogoSize.NameSize * width / _twoWidth : one;
        return new LogoName(two ? _twoLines : _name, two ? 2 : 1, Math.Clamp(Math.Floor(size * 2 + 0.001) / 2, LogoSize.SmallestName, LogoSize.NameSize));
    }

    /// <summary>The logo and the name in a box of this size; <paramref name="strip"/> is the strip's own height, which it gets back when the logo is smaller.</summary>
    public Look At(double percent, double strip, double maxStrip)
    {
        double inside = Math.Max(Least, Normal * percent / 100);
        var name = NameIn(inside);
        double height = strip, logo;
        if (inside <= Normal + 0.01) logo = Math.Min(inside, WidthInStrip(strip, name));
        else
        {
            // wider than at first: the logo catches up with the box, then fills its width; the strip follows
            logo = Math.Min(inside, LogoAtNormal(strip) + 2 * (inside - Normal));
            height = Math.Clamp(logo / _shape + LogoSize.AroundHeight + name.Height, strip, Math.Max(strip, maxStrip));
            logo = Math.Min(logo, WidthInStrip(height, name));
        }
        return new Look(inside, name, logo, logo / _shape, height);
    }

    /// <summary>The widest box that is of use: the window's room for it, or the logo as high as the highest strip allows.</summary>
    public double Most(double room, double strip, double maxStrip)
    {
        double logo = WidthInStrip(maxStrip, NameIn(Normal)), first = LogoAtNormal(strip);
        double widest = logo <= first ? Normal : Math.Max(logo, Normal + (logo - first) / 2);
        return Math.Max(Least, Math.Min(Math.Min(room, widest), Normal * LogoSize.MaxPercent / 100));
    }

    /// <summary>The widest box whose logo needs no higher strip than this.</summary>
    public double MostInStrip(double strip) => Math.Max(Normal, WidthInStrip(strip, NameIn(Normal)));

    private double LogoAtNormal(double strip) => Math.Min(Normal, WidthInStrip(strip, NameIn(Normal)));

    private double WidthInStrip(double strip, LogoName name) => Math.Max(1, strip - LogoSize.AroundHeight - name.Height) * _shape;
}
