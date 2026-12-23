using RadioPlayer.Core.Models;
using Xunit;

namespace RadioPlayer.Core.Tests;

public class AppIdentityTests
{
    [Fact]
    public void The_display_name_is_the_app_name_with_the_station_name_in_brackets()
    {
        var s = new AppSettings { StationName = "Brahmakumaris" };
        Assert.Equal("Radio Station Console (Brahmakumaris)", s.DisplayName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void An_empty_station_name_leaves_just_the_app_name(string? name)
    {
        var s = new AppSettings { StationName = name! };
        Assert.Equal("Radio Station Console", s.DisplayName);
    }

    [Fact]
    public void The_station_name_is_trimmed_in_the_display_name()
        => Assert.Equal("Radio Station Console (Peace FM)", new AppSettings { StationName = "  Peace FM " }.DisplayName);
}

public class ThemePaletteTests
{
    private static readonly System.Text.RegularExpressions.Regex Hex = new("^#[0-9A-Fa-f]{6}$");

    [Fact]
    public void Every_theme_has_a_unique_id_and_valid_colours()
    {
        Assert.Equal(ThemePalette.All.Count, ThemePalette.All.Select(t => t.Id).Distinct().Count());
        foreach (var t in ThemePalette.All)
        {
            var colours = new[] { t.Bg, t.Panel, t.Panel2, t.Hover, t.Border, t.Text, t.Muted, t.Accent, t.Accent2, t.Danger, t.Warn, t.OnAirRow, t.SelectedRow };
            foreach (var c in colours) Assert.Matches(Hex, c);
        }
    }

    [Fact]
    public void An_unknown_or_missing_theme_id_gives_the_default()
    {
        Assert.Same(ThemePalette.Default, ThemePalette.Find(null));
        Assert.Same(ThemePalette.Default, ThemePalette.Find("nope"));
        Assert.Equal("midnight", ThemePalette.Find("midnight").Id);
    }

    [Fact]
    public void Only_the_serene_theme_is_light()
        => Assert.Equal(new[] { "serene" }, ThemePalette.All.Where(t => !t.Dark).Select(t => t.Id));

    [Fact]
    public void Text_stays_readable_on_the_background_in_every_theme()
    {
        foreach (var t in ThemePalette.All)
            Assert.True(Contrast(t.Text, t.Bg) >= 7, $"{t.Name}: text on background is too faint");
    }

    [Fact]
    public void Small_letters_and_counts_are_easy_to_read_in_every_theme()
    {
        foreach (var t in ThemePalette.All)
        {
            Assert.Matches(Hex, t.Info);
            Assert.True(Contrast(t.Muted, t.Panel) >= 7, $"{t.Name}: small letters are too faint");
            Assert.True(Contrast(t.Info, t.Panel) >= 5.5 && Contrast(t.Info, t.Panel2) >= 5.5, $"{t.Name}: counts are too faint");
            Assert.True(Contrast(t.Text, t.Panel) > Contrast(t.Muted, t.Panel), $"{t.Name}: the main words must stay the clearest");
        }
    }

    private static double Contrast(string a, string b)
    {
        double L(string hex)
        {
            double Ch(int i) { var v = Convert.ToInt32(hex.Substring(1 + i * 2, 2), 16) / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(0) + 0.7152 * Ch(1) + 0.0722 * Ch(2);
        }
        double x = L(a), y = L(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
