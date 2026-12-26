using System.Reflection;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Tests;

/// <summary>The help words of the sub-windows (the ⓘ in their corner).</summary>
public class WindowHelpTests
{
    private static IEnumerable<string> Keys()
        => typeof(WindowHelp).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!);

    [Fact]
    public void HelpWordsAreReadAsParagraphsHeadingsAndOptions()
    {
        var lines = HelpLine.Parse("Adds a schedule.\n\n# The options\n**Name** — how it is called.\n**Until**\r\n** not an option");

        Assert.Equal(new[] { HelpKind.Paragraph, HelpKind.Heading, HelpKind.Option, HelpKind.Option, HelpKind.Paragraph }, lines.Select(l => l.Kind));
        Assert.Equal("The options", lines[1].Text);
        Assert.Equal(("Name", "how it is called."), (lines[2].Name, lines[2].Text));
        Assert.Equal(("Until", ""), (lines[3].Name, lines[3].Text));
    }

    [Fact]
    public void EveryWindowHasHelpThatStartsWithWhatItIsFor()
    {
        var keys = Keys().ToList();
        Assert.True(keys.Count >= 21, $"only {keys.Count} windows");
        Assert.Equal(keys.Count, keys.Distinct().Count());
        foreach (var key in keys)
        {
            var lines = HelpLine.Parse(WindowHelp.For(key));
            Assert.True(lines.Count > 0, $"{key}: no words");
            Assert.True(lines[0].Kind == HelpKind.Paragraph, $"{key}: starts with {lines[0].Kind}");
            foreach (var l in lines)
            {
                Assert.False((l.Name + l.Text).Contains("**") || l.Text.StartsWith('#'), $"{key}: a mark is left in “{l.Name}{l.Text}”");
                Assert.True(l.Kind != HelpKind.Option || l.Text.Length > 0, $"{key}: “{l.Name}” says nothing");
            }
        }
    }

    [Fact]
    public void AnUnknownWindowHasNoHelp() => Assert.Equal("", WindowHelp.For("no such window"));
}
