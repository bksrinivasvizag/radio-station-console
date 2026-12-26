using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;
using Xunit;

namespace RadioPlayer.Core.Tests;

public class LogoSizeTests
{
    private const double Strip = 118, MaxStrip = 260;

    /// <summary>Every letter is 7 wide in the usual letters of the name.</summary>
    private static double Width(string text) => text.Length * 7;

    private static LogoBox Box(double w = 512, double h = 367, string name = "Radio Manjeera 90.8FM") => new(w, h, name, Width);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-20, 0)]
    [InlineData(double.NaN, 0)]
    [InlineData(double.PositiveInfinity, 0)]
    [InlineData(5, LogoSize.MinPercent)]
    [InlineData(140, 140)]
    [InlineData(900, LogoSize.MaxPercent)]
    public void A_saved_size_is_made_sensible(double saved, double expected) => Assert.Equal(expected, LogoSize.Clean(saved));

    [Fact]
    public void At_first_the_size_is_automatic() => Assert.Equal(LogoSize.Automatic, new AppSettings().StationLogoSize);

    [Fact]
    public void At_100_the_name_is_on_one_line_and_the_logo_fills_the_strip()
    {
        var box = Box();
        Assert.Equal(147, box.Normal);                       // 21 letters
        var look = box.At(100, Strip, MaxStrip);
        Assert.Equal(new LogoName("Radio Manjeera 90.8FM", 1, 13), look.Name);
        Assert.Equal(LogoSize.FitHeight, look.LogoHeight, 6);
        Assert.Equal(Strip, look.StripHeight);
    }

    [Fact]
    public void A_narrower_box_takes_the_name_on_two_lines_and_a_smaller_logo()
    {
        var box = Box();
        Assert.Equal((1, 12.0), (box.NameIn(136).Lines, box.NameIn(136).FontSize));       // first the letters get a little smaller
        var look = box.At(box.PercentOf(100), Strip, MaxStrip);
        Assert.Equal("Radio Manjeera\n90.8FM", look.Name.Text);
        Assert.Equal(100, look.Inside, 6);                   // the box is as wide as it was dragged…
        Assert.Equal(Strip, look.StripHeight);               // …and the strip is no higher for the second line
        var least = box.At(1, Strip, MaxStrip);
        Assert.Equal(box.Least, least.Inside);
        Assert.Equal(98.0 * 10 / 13, box.Least, 6);          // "Radio Manjeera" in the smallest letters
        Assert.Equal(box.Least, least.LogoWidth, 6);
    }

    public static IEnumerable<object[]> Stations()
    {
        foreach (var (w, h) in new[] { (512, 367), (400, 400), (200, 512), (1200, 200), (20, 10) })
            foreach (var name in new[] { "Radio Manjeera 90.8FM", "", "Jazz", "Supercalifragilistic", "All India Radio Visakhapatnam Rainbow FM 102" })
                yield return new object[] { w, h, name };
    }

    [Theory]
    [MemberData(nameof(Stations))]
    public void At_every_width_the_logo_and_the_name_fit_in_the_box_and_follow_the_drag_without_a_jump(double w, double h, string name)
    {
        var box = Box(w, h, name);
        foreach (double strip in new[] { 104.0, Strip, 200 })
        {
            double most = box.Most(double.PositiveInfinity, strip, MaxStrip);
            Assert.True(box.Least >= LogoSize.LeastInside && box.Least <= box.Normal && most >= box.Normal && most <= box.Normal * 2.5 + 0.001);
            LogoBox.Look? before = null;
            for (double inside = box.Least; inside <= most; inside += 0.5)
            {
                var look = box.At(box.PercentOf(inside), strip, MaxStrip);
                Assert.Equal(inside, look.Inside, 6);
                Assert.Equal(w / h, look.LogoWidth / look.LogoHeight, 6);
                Assert.True(look.LogoWidth <= inside + 0.001, $"logo {look.LogoWidth} in {inside}");
                Assert.True(look.LogoHeight + look.Name.Height + LogoSize.AroundHeight <= look.StripHeight + 0.001, $"too high at {inside}");
                Assert.True(look.StripHeight >= strip && look.StripHeight <= MaxStrip);
                Assert.True(look.Name.Lines <= 2);
                double widest = look.Name.Text.Split('\n').Max(Width) * look.Name.FontSize / LogoSize.NameSize;
                // (a name too long for the widest usual box on two lines in the smallest letters does not come up here)
                Assert.True(widest <= inside + 0.001, $"name {widest} in {inside}");
                if (inside <= box.Normal) Assert.Equal(strip, look.StripHeight);
                if (before != null && before.Name.Lines == look.Name.Lines && before.Name.FontSize == look.Name.FontSize)
                    Assert.InRange(look.LogoWidth - before.LogoWidth, -0.001, 1.001);     // never smaller, never a jump
                before = look;
            }
        }
    }

    [Fact]
    public void A_wider_box_has_a_bigger_logo_and_a_higher_strip()
    {
        var box = Box();
        var look = box.At(150, Strip, MaxStrip);
        Assert.Equal(look.Inside, look.LogoWidth, 6);        // the logo has caught up with the box
        Assert.Equal(look.LogoHeight + LogoSize.AroundHeight + 22, look.StripHeight, 6);
        var most = box.At(box.PercentOf(box.Most(double.PositiveInfinity, Strip, MaxStrip)), Strip, MaxStrip);
        Assert.Equal(MaxStrip, most.StripHeight, 3);
    }

    [Fact]
    public void The_window_leaves_room_for_the_other_cards()
    {
        var box = Box();
        Assert.Equal(160, box.Most(160, Strip, MaxStrip));
        Assert.Equal(box.Least, box.Most(-10, Strip, MaxStrip));
    }

    [Fact]
    public void A_strip_dragged_lower_makes_a_big_logo_smaller()
    {
        var box = Box();
        double inside = box.MostInStrip(180);
        Assert.Equal(180, box.At(box.PercentOf(inside), 180, MaxStrip).StripHeight, 3);
        Assert.True(inside > box.Normal);
        Assert.Equal(box.Normal, box.MostInStrip(110));      // low: the box as at first, its logo as high as the strip
    }

    [Fact]
    public void A_picture_without_a_size_does_no_harm()
    {
        var look = new LogoBox(0, double.NaN, "FM", Width).At(100, Strip, MaxStrip);
        Assert.True(double.IsFinite(look.LogoWidth) && look.LogoWidth > 0);
    }
}
