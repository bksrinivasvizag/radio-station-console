using System.Text.Json;
using RadioPlayer.Core.Services;
using Xunit;

namespace RadioPlayer.Core.Tests;

public class AppUpdaterTests
{
    private static string Release(string tag, bool draft = false, bool pre = false, string host = "github.com",
                                  string repo = AppUpdater.Repo, string digest = "sha256:ABCDEF") => $$"""
    {
      "tag_name": "{{tag}}", "draft": {{(draft ? "true" : "false")}}, "prerelease": {{(pre ? "true" : "false")}},
      "html_url": "https://github.com/{{repo}}/releases/tag/{{tag}}", "body": "What is new", "published_at": "2026-12-20T10:00:00Z",
      "assets": [
        { "name": "RadioStationConsole-1.2.0-windows-x64.zip", "size": 10, "browser_download_url": "https://{{host}}/{{repo}}/releases/download/{{tag}}/RadioStationConsole-1.2.0-windows-x64.zip" },
        { "name": "RadioStationConsole-1.2.0-windows-x64-setup.exe", "size": 20, "digest": "{{digest}}", "browser_download_url": "https://{{host}}/{{repo}}/releases/download/{{tag}}/RadioStationConsole-1.2.0-windows-x64-setup.exe" },
        { "name": "RadioStationConsole-1.2.0-mac-arm64.dmg", "size": 30, "digest": "{{digest}}", "browser_download_url": "https://{{host}}/{{repo}}/releases/download/{{tag}}/RadioStationConsole-1.2.0-mac-arm64.dmg" }
      ]
    }
    """;

    private static UpdateInfo? Parse(string json) => AppUpdater.Parse(JsonDocument.Parse(json).RootElement);

    // 1.1.0 could not start: the updater read the player's version before it was set (the order of its static values)
    [Fact]
    public void The_running_version_can_be_read()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+$", AppUpdater.CurrentText);
        Assert.Equal(AppUpdater.CurrentText, $"{AppUpdater.Current.Major}.{AppUpdater.Current.Minor}.{AppUpdater.Current.Build}");
    }

    [Theory]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData("1.10.3", "1.10.3")]
    [InlineData("v2", "2.0.0")]
    [InlineData("v1.2.0-beta", "1.2.0")]
    public void Version_tags_are_read(string tag, string expected) => Assert.Equal(Version.Parse(expected), AppUpdater.ParseTag(tag));

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    public void Not_a_version_is_null(string tag) => Assert.Null(AppUpdater.ParseTag(tag));

    [Fact]
    public void The_file_for_this_computer_is_picked_with_its_size_and_hash()
    {
        var u = Assert.IsType<UpdateInfo>(Parse(Release("v1.2.0")));
        Assert.Equal(new Version(1, 2, 0), u.Version);
        Assert.Equal("1.2.0", u.VersionText);
        Assert.Equal(OperatingSystem.IsMacOS() ? "RadioStationConsole-1.2.0-mac-arm64.dmg" : "RadioStationConsole-1.2.0-windows-x64-setup.exe", u.AssetName);
        Assert.Equal(OperatingSystem.IsMacOS() ? 30 : 20, u.Size);
        Assert.Equal("abcdef", u.Sha256);
        Assert.Equal("What is new", u.Notes);
    }

    [Fact]
    public void Drafts_test_versions_and_files_from_elsewhere_are_not_used()
    {
        Assert.Null(Parse(Release("v1.2.0", draft: true)));
        Assert.Null(Parse(Release("v1.2.0", pre: true)));
        Assert.Null(Parse(Release("v1.2.0", host: "example.com")));
        Assert.Null(Parse(Release("v1.2.0", repo: "someone/else")));
        Assert.Null(Parse(Release("nightly")));
    }

    [Fact]
    public void Only_a_higher_version_is_newer()
    {
        var cur = AppUpdater.Current;
        UpdateInfo At(Version v) => new(v, "v" + v, null, "", "", "x-setup.exe", "https://github.com/x", 1, null);
        Assert.False(AppUpdater.IsNewer(At(cur)));
        Assert.True(AppUpdater.IsNewer(At(new Version(cur.Major, cur.Minor, cur.Build + 1))));
        Assert.True(AppUpdater.IsNewer(At(new Version(cur.Major + 1, 0, 0))));
        if (cur.Build > 0) Assert.False(AppUpdater.IsNewer(At(new Version(cur.Major, cur.Minor, cur.Build - 1))));
    }
}

public class LogReportTests
{
    [Fact]
    public void The_report_has_the_station_logo_title_and_every_line_made_safe()
    {
        var html = LogReport.Html("Radio <One>", new byte[] { 1, 2, 3 }, "Songs log", "Monday 7 December 2026",
                                  new[] { "Start", "Title", "File" },
                                  new[] { new[] { "09:00:00", "A & B", @"C:\music\a.mp3" }, new[] { "09:04:00", "<script>", "" } },
                                  "Made by test");
        Assert.Contains("<h1>Radio &lt;One&gt;</h1>", html);
        Assert.Contains("data:image/png;base64,AQID", html);
        Assert.Contains("Songs log — Monday 7 December 2026", html);
        Assert.Contains("<td>A &amp; B</td>", html);
        Assert.Contains("<td class=\"path\">C:\\music\\a.mp3</td>", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("2 lines · Made by test", html);
    }

    [Fact]
    public void Without_a_logo_or_name_the_report_still_has_its_title()
    {
        var html = LogReport.Html("", null, "Player log", "today", new[] { "Time" }, Array.Empty<string[]>(), "x");
        Assert.DoesNotContain("<img", html);
        Assert.DoesNotContain("<h1>", html);
        Assert.Contains("Player log — today", html);
    }
}
