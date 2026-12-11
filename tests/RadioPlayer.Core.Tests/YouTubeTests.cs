using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.YouTube;

namespace RadioPlayer.Core.Tests;

// ======================================================================================================================
// Shared fixtures and fakes. Nothing in this file starts yt-dlp / ffmpeg, downloads a binary, or touches the network:
// processes go through FakeRunner, HTTP goes through FakeHttp (which throws on any URL it was not told about).
// ======================================================================================================================

internal static class YtFx
{
    /// <summary>yt-dlp prints each JSON document on one line.</summary>
    public static string Compact(string json) => json.Replace("\r", "").Replace("\n", "");

    public static string[] Lines(string s) => s.Length == 0 ? Array.Empty<string>() : s.Replace("\r", "").Split('\n');

    public static ProcessResult Ok(string stdout = "", string stderr = "", int code = 0) => new(code, Lines(stdout), Lines(stderr));

    public static Task<ProcessResult> OkTask(string stdout = "", string stderr = "", int code = 0) => Task.FromResult(Ok(stdout, stderr, code));

    // ---- yt-dlp output, shaped like the real thing (trimmed) ----

    public const string FlatPlaylist = """
    {
      "id": "PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf",
      "title": "Chill Mix",
      "_type": "playlist",
      "uploader": "Some Channel",
      "webpage_url": "https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf",
      "entries": [
        {"_type":"url","ie_key":"Youtube","id":"dQw4w9WgXcQ","url":"https://www.youtube.com/watch?v=dQw4w9WgXcQ",
         "title":"Never Gonna Give You Up","duration":213,"channel":"Rick Astley","uploader":"Rick Astley","live_status":null,
         "thumbnails":[{"url":"https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg","height":188,"width":336},
                       {"url":"https://i.ytimg.com/vi/dQw4w9WgXcQ/hq720.jpg","height":404,"width":720}]},
        {"id":"9bZkp7q19f0","title":"Gangnam Style","duration":252.4,"uploader":"officialpsy","live_status":"not_live"},
        {"id":"AAAAAAAAAAA","title":"[Private video]","duration":null,"channel":null},
        null,
        {"id":"bad","title":"id is too short"},
        {"id":"LIVEidLIVE1","title":"Live radio","duration":null,"live_status":"is_live","channel":"Radio"},
        {"id":"UPCOMING_id1","title":"Premiere soon","live_status":"is_upcoming"}
      ]
    }
    """;

    public const string SingleVideo = """
    {
      "id": "dQw4w9WgXcQ",
      "title": "Rick Astley - Never Gonna Give You Up (Official Video)",
      "channel": "Rick Astley",
      "uploader": "Rick Astley",
      "duration": 213,
      "thumbnail": "https://i.ytimg.com/vi_webp/dQw4w9WgXcQ/maxresdefault.webp",
      "webpage_url": "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
      "live_status": "not_live",
      "formats": [
        {"format_id":"251","url":"https://rr1---sn-x.googlevideo.com/videoplayback?expire=1&id=o-AB","abr":130,"acodec":"opus","vcodec":"none"}
      ]
    }
    """;

    public const string SearchResults = """
    {
      "id": "lofi hip hop", "title": "lofi hip hop", "_type": "playlist",
      "entries": [
        {"id":"jfKfPfyJRdk","title":"lofi hip hop radio - beats to relax/study to","channel":"Lofi Girl","duration":null,"live_status":"is_live"},
        {"id":"5qap5aO4i9A","title":"lofi hip hop radio 24/7","channel":"Lofi Girl","duration":3600,"live_status":"not_live",
         "thumbnails":[{"url":"http://insecure.example/x.jpg"},{"url":"https://i.ytimg.com/vi/5qap5aO4i9A/hq720.jpg"}]}
      ]
    }
    """;

    public const string PrivateError =
        "[youtube] Extracting URL: https://www.youtube.com/watch?v=AAAAAAAAAAA\n" +
        "ERROR: [youtube] AAAAAAAAAAA: Private video. Sign in if you've been granted access to this video";

    public const string UnavailableError =
        "ERROR: [youtube] AAAAAAAAAAA: Video unavailable. This video is no longer available because the YouTube account associated with this video has been terminated.";

    public const string NetworkError =
        "ERROR: [youtube] dQw4w9WgXcQ: Unable to download webpage: <urlopen error [Errno 11001] getaddrinfo failed> (caused by URLError(gaierror(11001, 'getaddrinfo failed')))";

    public const string RateLimitError =
        "ERROR: [youtube] dQw4w9WgXcQ: Unable to download API page: HTTP Error 429: Too Many Requests";

    public const string FfmpegMissingError =
        "WARNING: ffmpeg not found. The downloaded format may not be the best available. Installing ffmpeg is strongly recommended: https://github.com/yt-dlp/yt-dlp#dependencies\n" +
        "ERROR: Postprocessing: ffprobe and ffmpeg not found. Please install or provide the path using --ffmpeg-location";

    public const string JsWarning =
        "WARNING: [youtube] No supported JavaScript runtime could be found. Only deno is enabled by default; to use another runtime add --js-runtimes RUNTIME[:PATH] to your command/config. " +
        "YouTube extraction without a JS runtime has been deprecated, and some formats may be missing. See  https://github.com/yt-dlp/yt-dlp/wiki/EJS  for details on installing one";

    public const string JsRuntimeFailure =
        JsWarning + "\n" +
        "ERROR: [youtube] dQw4w9WgXcQ: Requested format is not available. Use --list-formats for a list of available formats";

    public const string BotCheckError =
        "ERROR: [youtube] dQw4w9WgXcQ: Sign in to confirm you\u2019re not a bot. Use --cookies-from-browser or --cookies for the authentication.";

    public const string AgeError =
        "ERROR: [youtube] dQw4w9WgXcQ: Sign in to confirm your age. This video may be inappropriate for some users.";

    public static string StreamLine(long expireUnix, string live = "not_live") =>
        "{\"url\":\"https://rr3---sn-abc.googlevideo.com/videoplayback?expire=" + expireUnix + "&ei=x&mime=audio%2Fwebm\"," +
        "\"duration\":213,\"http_headers\":{\"User-Agent\":\"Mozilla/5.0\",\"Accept\":\"*/*\",\"Num\":5}," +
        "\"live_status\":\"" + live + "\",\"protocol\":\"https\"}";
}

internal sealed class FakeRunner : IProcessRunner
{
    public List<ProcessRequest> Calls { get; } = new();

    public Func<ProcessRequest, CancellationToken, Task<ProcessResult>> Handler { get; set; } =
        (r, _) => throw new InvalidOperationException("unexpected process start: " + r.FileName);

    public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
    {
        lock (Calls) Calls.Add(request);
        return Handler(request, cancellationToken);
    }
}

internal sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now;
    public TestClock(DateTimeOffset start) => _now = start;
    public DateTimeOffset Now => _now;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

internal sealed class SyncProgress<T> : IProgress<T>
{
    public List<T> Items { get; } = new();
    public void Report(T value) { lock (Items) Items.Add(value); }
}

/// <summary>HTTP handler that answers only the URLs it was given and throws for anything else (so a test can never reach the network).</summary>
internal sealed class FakeHttp : HttpMessageHandler
{
    public Dictionary<string, Func<HttpResponseMessage>> Routes { get; } = new(StringComparer.Ordinal);
    public List<string> Requests { get; } = new();

    public FakeHttp Serve(string url, byte[] body)
    {
        Routes[url] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        return this;
    }

    public FakeHttp Serve(string url, string text) => Serve(url, Encoding.UTF8.GetBytes(text));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        lock (Requests) Requests.Add(url);
        if (!Routes.TryGetValue(url, out var make))
            throw new InvalidOperationException("unexpected network request in a test: " + url);
        var response = make();
        response.RequestMessage = request;
        return Task.FromResult(response);
    }
}

/// <summary>A response body that delivers nothing and waits until it is cancelled.</summary>
internal sealed class HangingStream : Stream
{
    public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Reading.TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return 0;
    }
}

/// <summary>A tools folder with fake (empty) executables, a fake runner and a service wired to them.</summary>
internal sealed class YtEnv : IDisposable
{
    public TempDir Dir { get; } = new();
    public string Tools { get; }
    public string YtDlpPath { get; }
    public FakeRunner Runner { get; } = new();
    public TestClock Clock { get; } = new(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));
    public YouTubeService Service { get; }

    public YtEnv(bool ytDlp = true, bool ffmpeg = true, string[]? extraTools = null, Func<YouTubeOptions, YouTubeOptions>? configure = null)
    {
        Tools = System.IO.Path.Combine(Dir.Path, "tools");
        Directory.CreateDirectory(Tools);
        var p = ToolPlatform.Current;
        YtDlpPath = System.IO.Path.Combine(Tools, p.YtDlpLocalName);
        if (ytDlp) Touch(p.YtDlpLocalName);
        if (ffmpeg) Touch(p.FfmpegName);
        foreach (var t in extraTools ?? Array.Empty<string>()) Touch(t + p.ExeSuffix);

        var options = new YouTubeOptions { ToolsDirectory = Tools };
        if (configure != null) options = configure(options);
        // PATH is "" so a real ffmpeg / node / deno on the developer's machine can never leak into a test
        Service = new YouTubeService(options, Runner, new YtDlpLocator(Tools, ""), Clock);
    }

    public string ToolFile(string name) => System.IO.Path.Combine(Tools, name);

    private void Touch(string name) => File.WriteAllBytes(System.IO.Path.Combine(Tools, name), new byte[] { 0 });

    public void Dispose() => Dir.Dispose();

    /// <summary>A yt-dlp stand-in for SaveAudioAsync: writes "Title [id].mp3" into the -P folder, prints progress and the RPF line.</summary>
    public static Func<ProcessRequest, CancellationToken, Task<ProcessResult>> FakeDownload(
        string title = "Never Gonna Give You Up", string id = "dQw4w9WgXcQ", string? reportFolderOverride = null)
        => (r, _) =>
        {
            var args = r.Arguments.ToList();
            var folder = args[args.IndexOf("-P") + 1];
            var file = System.IO.Path.Combine(folder, $"{title} [{id}].mp3");
            File.WriteAllBytes(file, new byte[10]);
            var reported = reportFolderOverride == null ? file : System.IO.Path.Combine(reportFolderOverride, System.IO.Path.GetFileName(file));
            var lines = new[] { "RPP   10.0%", "RPP  100.0%", "RPF " + JsonSerializer.Serialize(reported) };
            foreach (var l in lines) r.OnStdoutLine?.Invoke(l);
            return Task.FromResult(new ProcessResult(0, lines, Array.Empty<string>()));
        };
}

// ======================================================================================================================
// URL validation
// ======================================================================================================================

public class YouTubeUrlTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ", null)]
    [InlineData("https://youtube.com/watch?v=dQw4w9WgXcQ&t=42s", "dQw4w9WgXcQ", null)]
    [InlineData("https://m.youtube.com/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ", null)]
    [InlineData("https://music.youtube.com/watch?v=dQw4w9WgXcQ&list=RDAMVMdQw4w9WgXcQ", "dQw4w9WgXcQ", "RDAMVMdQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", "dQw4w9WgXcQ", null)]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?si=abc&t=10", "dQw4w9WgXcQ", null)]
    [InlineData("https://www.youtube.com/shorts/dQw4w9WgXcQ", "dQw4w9WgXcQ", null)]
    [InlineData("https://www.youtube.com/embed/dQw4w9WgXcQ", "dQw4w9WgXcQ", null)]
    [InlineData("https://www.youtube.com/live/dQw4w9WgXcQ", "dQw4w9WgXcQ", null)]
    [InlineData("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf", null, "PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf")]
    [InlineData("https://music.youtube.com/playlist?list=OLAK5uy_kAbCdEfGhIjKlMnOpQrStUvWxYz", null, "OLAK5uy_kAbCdEfGhIjKlMnOpQrStUvWxYz")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf&index=3", "dQw4w9WgXcQ", "PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf")]
    [InlineData("HTTPS://WWW.YOUTUBE.COM/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ", null)]
    [InlineData("  https://youtu.be/dQw4w9WgXcQ  ", "dQw4w9WgXcQ", null)]
    [InlineData("https://www.youtube.com:443/watch?v=dQw4w9WgXcQ", "dQw4w9WgXcQ", null)]
    [InlineData("https://www.youtube.com/watch?v=abc_-123456", "abc_-123456", null)]
    public void Accepts_real_youtube_links(string input, string? video, string? playlist)
    {
        Assert.True(YouTubeUrl.TryParse(input, out var info));
        Assert.Equal(video, info.VideoId);
        Assert.Equal(playlist, info.PlaylistId);
    }

    [Theory]
    // look-alike hosts
    [InlineData("https://youtube.com.evil.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com.evil.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtu.be.evil.com/dQw4w9WgXcQ")]
    [InlineData("https://evil.com/youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://evil.com/?u=https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://notyoutube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://fakeyoutube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://evilyoutu.be/dQw4w9WgXcQ")]
    [InlineData("https://youtube.co/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://sub.music.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtube.com./watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ")]
    [InlineData("https://www.\u0443outube.com/watch?v=dQw4w9WgXcQ")]               // Cyrillic "u" look-alike
    // credentials / ports / backslash tricks
    [InlineData("https://www.youtube.com@evil.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com:pass@evil.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://evil.com@www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com:8443/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com\\@evil.com/watch?v=dQw4w9WgXcQ")]
    // schemes
    [InlineData("http://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("javascript:alert(1)")]
    [InlineData("JAVASCRIPT:alert(document.cookie)//www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("file:///C:/Users/x/song.mp3")]
    [InlineData("file://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("ftp://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("//www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("youtube.com/watch?v=dQw4w9WgXcQ")]
    // not a video / playlist link
    [InlineData("https://www.youtube.com/")]
    [InlineData("https://www.youtube.com/watch")]
    [InlineData("https://www.youtube.com/playlist")]
    [InlineData("https://www.youtube.com/redirect?q=https://evil.com")]
    [InlineData("https://www.youtube.com/results?search_query=lofi")]
    [InlineData("https://www.youtube.com/@somechannel")]
    [InlineData("https://youtu.be/")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ/extra")]
    // bad ids
    [InlineData("https://www.youtube.com/watch?v=abc")]                                  // too short
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ;rm")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ$(calc)")]
    [InlineData("https://www.youtube.com/watch?v=../../etc/passwd")]
    [InlineData("https://www.youtube.com/watch?v=--exec%20calc")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ%0a--exec")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9%20gXcQ")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=bad$id")]               // a malformed list id rejects the link
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=ab")]
    [InlineData("https://www.youtube.com/playlist?list=PL%2e%2e%2f")]
    // junk
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ extra")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ\nhttps://evil.com")]
    public void Rejects_everything_else(string input)
    {
        Assert.False(YouTubeUrl.TryParse(input, out _));
        Assert.Throws<YouTubeException>(() => YouTubeUrl.Parse(input));
    }

    [Fact]
    public void Null_is_rejected()
    {
        Assert.False(YouTubeUrl.TryParse(null, out _));
    }

    [Fact]
    public void Over_long_links_are_rejected()
    {
        Assert.False(YouTubeUrl.TryParse("https://www.youtube.com/watch?v=dQw4w9WgXcQ&x=" + new string('a', 3000), out _));
    }

    [Fact]
    public void Canonical_urls_are_rebuilt_from_the_ids_only()
    {
        var info = YouTubeUrl.Parse("https://youtu.be/dQw4w9WgXcQ?si=tracking&pp=--exec%20calc&list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf");
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", info.VideoUrl);
        Assert.Equal("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf", info.PlaylistUrl);
    }

    [Fact]
    public void An_id_that_looks_like_an_option_is_harmless_because_only_the_full_canonical_url_is_ever_passed()
    {
        // "--exec" is a legal 6-character id by the [A-Za-z0-9_-]{6,} rule; it only ever appears inside an https:// URL argument
        var info = YouTubeUrl.Parse("https://www.youtube.com/watch?v=--exec");
        Assert.Equal("https://www.youtube.com/watch?v=--exec", info.VideoUrl);
        Assert.StartsWith("https://", info.VideoUrl);
    }

    [Theory]
    [InlineData("dQw4w9WgXcQ", true)]
    [InlineData("abc_-1", true)]
    [InlineData("abcde", false)]                      // 5 characters
    [InlineData("dQw4w9WgXcQ\n", false)]              // a regex "$" would let this through
    [InlineData("dQw4w9WgXc.", false)]
    [InlineData("dQw4w9 gXcQ", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Id_rule(string? id, bool expected) => Assert.Equal(expected, YouTubeUrl.IsValidId(id));

    [Fact]
    public void Builders_refuse_invalid_ids()
    {
        Assert.Throws<ArgumentException>(() => YouTubeUrl.WatchUrl("x"));
        Assert.Throws<ArgumentException>(() => YouTubeUrl.PlaylistUrl("bad id!"));
    }
}

// ======================================================================================================================
// File names
// ======================================================================================================================

public class YouTubeFileNameTests
{
    [Fact]
    public void Illegal_characters_become_underscores()
        => Assert.Equal("a_b_c_d_e_f_g_h_i_j", YouTubeFileNames.Sanitize("a<b>c:d\"e/f\\g|h?i*j"));

    [Fact]
    public void Control_characters_and_whitespace_runs_collapse_to_one_space()
        => Assert.Equal("a b c d", YouTubeFileNames.Sanitize("a\u0000b\t\tc\n  d"));

    [Fact]
    public void Invisible_direction_overrides_are_dropped()
        => Assert.Equal("txt.exe", YouTubeFileNames.Sanitize("\u202Etxt.exe"));

    [Fact]
    public void Path_traversal_cannot_survive()
    {
        var s = YouTubeFileNames.Sanitize("..\\..\\evil/../name");
        Assert.DoesNotContain('/', s);
        Assert.DoesNotContain('\\', s);
        Assert.False(s.StartsWith('.'));
        Assert.Equal("___.._evil_.._name", s);
    }

    [Theory]
    [InlineData("name. . .", "name")]
    [InlineData("  padded  ", "padded")]
    [InlineData("...", "___")]
    [InlineData(".hidden", "_hidden")]
    public void Dots_and_spaces_at_the_edges(string input, string expected)
        => Assert.Equal(expected, YouTubeFileNames.Sanitize(input));

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("nul", "_nul")]
    [InlineData("COM1", "_COM1")]
    [InlineData("lpt9.txt", "_lpt9.txt")]
    [InlineData("console", "console")]
    [InlineData("COM10", "COM10")]
    public void Windows_device_names_are_defused(string input, string expected)
        => Assert.Equal(expected, YouTubeFileNames.Sanitize(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_names_get_a_placeholder(string? input) => Assert.Equal("untitled", YouTubeFileNames.Sanitize(input));

    [Fact]
    public void Long_names_are_cut()
    {
        Assert.Equal(150, YouTubeFileNames.Sanitize(new string('a', 400)).Length);
        Assert.Equal(10, YouTubeFileNames.Sanitize(new string('b', 400), 10).Length);
    }

    [Fact]
    public void Cutting_never_splits_a_surrogate_pair()
    {
        var s = YouTubeFileNames.Sanitize(new string('a', 149) + "\U0001F600", 150);
        Assert.Equal(149, s.Length);
        Assert.All(s, c => Assert.False(char.IsSurrogate(c)));
    }

    [Fact]
    public void Unicode_titles_are_kept()
        => Assert.Equal("\u0938\u0902\u0917\u0940\u0924 - \u6B4C", YouTubeFileNames.Sanitize("\u0938\u0902\u0917\u0940\u0924 - \u6B4C"));

    [Fact]
    public void Base_name_is_title_and_id()
    {
        Assert.Equal("Song_ Name [dQw4w9WgXcQ]", YouTubeFileNames.BuildBaseName("Song: Name", "dQw4w9WgXcQ"));
        Assert.Throws<ArgumentException>(() => YouTubeFileNames.BuildBaseName("x", "bad id"));
    }

    [Theory]
    [InlineData("Title [dQw4w9WgXcQ].mp3", "dQw4w9WgXcQ")]
    [InlineData("Title - Artist [abc_-1234].mp3", "abc_-1234")]
    [InlineData("[dQw4w9WgXcQ].mp3", "dQw4w9WgXcQ")]
    [InlineData("Title [dQw4w9WgXcQ] [192k].mp3", null)]
    [InlineData("Title [short].mp3", null)]
    [InlineData("Title[dQw4w9WgXcQ].mp3", null)]
    [InlineData("No id here.mp3", null)]
    [InlineData("", null)]
    public void Video_id_can_be_read_back_from_the_name(string name, string? expected)
        => Assert.Equal(expected, YouTubeFileNames.TryGetVideoId(name));

    [Fact]
    public void Video_id_is_read_from_a_full_path()
        => Assert.Equal("dQw4w9WgXcQ", YouTubeFileNames.TryGetVideoId(System.IO.Path.Combine("C:", "music", "x [dQw4w9WgXcQ].mp3")));

    [Fact]
    public void Unique_path_never_overwrites()
    {
        using var dir = new TempDir();
        var first = YouTubeFileNames.UniquePath(dir.Path, "clip", ".mp3");
        Assert.Equal(dir.File("clip.mp3"), first);
        File.WriteAllText(first, "x");
        var second = YouTubeFileNames.UniquePath(dir.Path, "clip", "mp3");
        Assert.Equal(dir.File("clip (2).mp3"), second);
        File.WriteAllText(second, "x");
        Assert.Equal(dir.File("clip (3).mp3"), YouTubeFileNames.UniquePath(dir.Path, "clip", ".mp3"));
    }

    [Fact]
    public void Inside_check_rejects_escapes_and_sibling_prefixes()
    {
        using var dir = new TempDir();
        var music = System.IO.Path.Combine(dir.Path, "music");
        Assert.True(YouTubeFileNames.IsInside(music, System.IO.Path.Combine(music, "a.mp3")));
        Assert.True(YouTubeFileNames.IsInside(music, System.IO.Path.Combine(music, "sub", "a.mp3")));
        Assert.False(YouTubeFileNames.IsInside(music, music));
        Assert.False(YouTubeFileNames.IsInside(music, System.IO.Path.Combine(music, "..", "other", "a.mp3")));
        Assert.False(YouTubeFileNames.IsInside(music, System.IO.Path.Combine(dir.Path, "music2", "a.mp3")));
    }
}

// ======================================================================================================================
// Locator
// ======================================================================================================================

public class YtDlpLocatorTests
{
    private static readonly ToolPlatform Win = new(ToolOs.Windows, Architecture.X64);
    private static readonly ToolPlatform Mac = new(ToolOs.MacOS, Architecture.Arm64);
    private static readonly ToolPlatform LinuxX64 = new(ToolOs.Linux, Architecture.X64);
    private static readonly ToolPlatform LinuxArm = new(ToolOs.Linux, Architecture.Arm64);

    [Theory]
    [InlineData(ToolOs.Windows, Architecture.X64, "yt-dlp.exe", "yt-dlp.exe")]
    [InlineData(ToolOs.Windows, Architecture.Arm64, "yt-dlp.exe", "yt-dlp.exe")]
    [InlineData(ToolOs.Windows, Architecture.X86, "yt-dlp_x86.exe", "yt-dlp.exe")]
    [InlineData(ToolOs.MacOS, Architecture.Arm64, "yt-dlp_macos", "yt-dlp")]
    [InlineData(ToolOs.MacOS, Architecture.X64, "yt-dlp_macos", "yt-dlp")]
    [InlineData(ToolOs.Linux, Architecture.X64, "yt-dlp_linux", "yt-dlp")]
    [InlineData(ToolOs.Linux, Architecture.Arm64, "yt-dlp_linux_aarch64", "yt-dlp")]
    [InlineData(ToolOs.Linux, Architecture.Arm, "yt-dlp_linux_armv7l", "yt-dlp")]
    public void Asset_and_local_names_per_platform(ToolOs os, Architecture arch, string asset, string local)
    {
        var p = new ToolPlatform(os, arch);
        Assert.Equal(asset, p.YtDlpAssetName);
        Assert.Equal(local, p.YtDlpLocalName);
    }

    [Fact]
    public void Candidate_file_names_differ_per_os()
    {
        Assert.Equal(new[] { "yt-dlp.exe" }, new YtDlpLocator(null, "", Win).YtDlpFileNames);
        Assert.Equal(new[] { "yt-dlp", "yt-dlp_macos" }, new YtDlpLocator(null, "", Mac).YtDlpFileNames);
        Assert.Equal(new[] { "yt-dlp", "yt-dlp_linux" }, new YtDlpLocator(null, "", LinuxX64).YtDlpFileNames);
        Assert.Equal(new[] { "yt-dlp", "yt-dlp_linux_aarch64" }, new YtDlpLocator(null, "", LinuxArm).YtDlpFileNames);
    }

    [Fact]
    public void Tools_folder_wins_over_PATH()
    {
        using var dir = new TempDir();
        var tools = Directory.CreateDirectory(dir.File("tools")).FullName;
        var onPath = Directory.CreateDirectory(dir.File("bin")).FullName;
        var p = ToolPlatform.Current;
        File.WriteAllBytes(System.IO.Path.Combine(tools, p.YtDlpLocalName), new byte[1]);
        File.WriteAllBytes(System.IO.Path.Combine(onPath, p.YtDlpLocalName), new byte[1]);

        var found = new YtDlpLocator(tools, onPath).FindYtDlp();
        Assert.NotNull(found);
        Assert.Equal(ToolSource.ToolsDirectory, found!.Source);
        Assert.Equal(System.IO.Path.Combine(tools, p.YtDlpLocalName), found.Path);
    }

    [Fact]
    public void Falls_back_to_PATH_and_returns_null_when_absent()
    {
        using var dir = new TempDir();
        var tools = Directory.CreateDirectory(dir.File("tools")).FullName;
        var other = Directory.CreateDirectory(dir.File("other")).FullName;
        var onPath = Directory.CreateDirectory(dir.File("bin")).FullName;
        var p = ToolPlatform.Current;

        Assert.Null(new YtDlpLocator(tools, other + p.PathSeparator + onPath).FindYtDlp());

        File.WriteAllBytes(System.IO.Path.Combine(onPath, p.YtDlpLocalName), new byte[1]);
        var found = new YtDlpLocator(tools, other + p.PathSeparator + onPath).FindYtDlp();
        Assert.Equal(ToolSource.Path, found!.Source);
        Assert.Equal(System.IO.Path.Combine(onPath, p.YtDlpLocalName), found.Path);
    }

    [Fact]
    public void Release_asset_names_are_found_in_the_tools_folder_on_other_systems()
    {
        using var dir = new TempDir();
        File.WriteAllBytes(dir.File("yt-dlp_macos"), new byte[1]);
        Assert.Equal(dir.File("yt-dlp_macos"), new YtDlpLocator(dir.Path, "", Mac).FindYtDlp()!.Path);

        using var dir2 = new TempDir();
        File.WriteAllBytes(dir2.File("yt-dlp_linux_aarch64"), new byte[1]);
        Assert.Equal(dir2.File("yt-dlp_linux_aarch64"), new YtDlpLocator(dir2.Path, "", LinuxArm).FindYtDlp()!.Path);
        Assert.Null(new YtDlpLocator(dir2.Path, "", LinuxX64).FindYtDlp());   // the arm64 asset is not the x64 one
    }

    [Fact]
    public void Relative_tools_folder_and_relative_PATH_entries_are_ignored()
    {
        var p = ToolPlatform.Current;
        Assert.Null(new YtDlpLocator("tools", "." + p.PathSeparator + "bin" + p.PathSeparator + "..").FindYtDlp());
    }

    [Fact]
    public void Ffmpeg_is_found_in_the_usual_unzip_layouts()
    {
        var p = ToolPlatform.Current;
        using var dir = new TempDir();
        Directory.CreateDirectory(System.IO.Path.Combine(dir.Path, "ffmpeg", "bin"));
        var exe = System.IO.Path.Combine(dir.Path, "ffmpeg", "bin", p.FfmpegName);
        File.WriteAllBytes(exe, new byte[1]);
        Assert.Equal(exe, new YtDlpLocator(dir.Path, "").FindFfmpeg()!.Path);
        Assert.Null(new YtDlpLocator(dir.File("nope"), "").FindFfmpeg());
    }

    [Fact]
    public void Js_runtime_prefers_deno_then_node_then_quickjs_then_bun()
    {
        var p = ToolPlatform.Current;
        using var dir = new TempDir();
        var loc = new YtDlpLocator(dir.Path, "");
        Assert.Null(loc.FindJsRuntime());

        File.WriteAllBytes(dir.File("bun" + p.ExeSuffix), new byte[1]);
        Assert.Equal("bun", loc.FindJsRuntime()!.Name);
        File.WriteAllBytes(dir.File("qjs" + p.ExeSuffix), new byte[1]);
        Assert.Equal("quickjs", loc.FindJsRuntime()!.Name);
        File.WriteAllBytes(dir.File("node" + p.ExeSuffix), new byte[1]);
        Assert.Equal("node", loc.FindJsRuntime()!.Name);
        File.WriteAllBytes(dir.File("deno" + p.ExeSuffix), new byte[1]);
        var deno = loc.FindJsRuntime()!;
        Assert.Equal("deno", deno.Name);
        Assert.Equal(dir.File("deno" + p.ExeSuffix), deno.Path);
    }
}

// ======================================================================================================================
// Installer (fake HttpClient only; no real download)
// ======================================================================================================================

public class YtDlpInstallerTests
{
    private static readonly ToolPlatform Win = new(ToolOs.Windows, Architecture.X64);
    private static readonly ToolPlatform Linux = new(ToolOs.Linux, Architecture.X64);
    private const string Base = YtDlpInstaller.DefaultReleaseBaseUrl;

    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static string Sums(string winHash, string linuxHash = "")
        => $"{new string('0', 64)}  yt-dlp_macos\n{winHash}  yt-dlp.exe\n" +
           (linuxHash.Length > 0 ? $"{linuxHash} *yt-dlp_linux\n" : "") +
           $"{new string('1', 64)}  yt-dlp_x86.exe\n";

    private static byte[] FakeBinary(int size = 200_000)
    {
        var data = new byte[size];
        new Random(42).NextBytes(data);
        return data;
    }

    [Fact]
    public async Task Installs_when_the_checksum_matches()
    {
        using var dir = new TempDir();
        var tools = dir.File("tools");
        var bin = FakeBinary();
        var http = new FakeHttp().Serve(Base + "SHA2-256SUMS", Sums(Sha(bin))).Serve(Base + "yt-dlp.exe", bin);
        var progress = new SyncProgress<InstallProgress>();

        var path = await new YtDlpInstaller(tools, new HttpClient(http), Win).InstallAsync(progress);

        Assert.Equal(System.IO.Path.Combine(tools, "yt-dlp.exe"), path);
        Assert.Equal(bin, File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".part"));
        Assert.Equal(new[] { Base + "SHA2-256SUMS", Base + "yt-dlp.exe" }, http.Requests);

        var stages = progress.Items.Select(p => p.Stage).Distinct().ToList();
        Assert.Equal(new[] { InstallStage.FetchingChecksums, InstallStage.Downloading, InstallStage.Verifying, InstallStage.Installing, InstallStage.Done }, stages);
        var last = progress.Items.Last(p => p.Stage == InstallStage.Downloading);
        Assert.Equal(bin.Length, last.BytesDone);
        Assert.Equal(1.0, last.Fraction);
        Assert.Equal(InstallStage.Done, progress.Items[^1].Stage);
    }

    [Fact]
    public async Task Uses_the_linux_asset_name_and_local_name_for_linux()
    {
        using var dir = new TempDir();
        var bin = FakeBinary(5000);
        var http = new FakeHttp().Serve(Base + "SHA2-256SUMS", Sums(new string('a', 64), Sha(bin))).Serve(Base + "yt-dlp_linux", bin);

        var path = await new YtDlpInstaller(dir.File("tools"), new HttpClient(http), Linux).InstallAsync();

        Assert.Equal(System.IO.Path.Combine(dir.Path, "tools", "yt-dlp"), path);
        Assert.Equal(bin, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task A_checksum_mismatch_installs_nothing_and_keeps_the_old_tool()
    {
        using var dir = new TempDir();
        var tools = Directory.CreateDirectory(dir.File("tools")).FullName;
        var existing = System.IO.Path.Combine(tools, "yt-dlp.exe");
        File.WriteAllText(existing, "OLD VERSION");

        var bin = FakeBinary();
        var tampered = (byte[])bin.Clone();
        tampered[100] ^= 0xFF;
        var http = new FakeHttp().Serve(Base + "SHA2-256SUMS", Sums(Sha(bin))).Serve(Base + "yt-dlp.exe", tampered);

        var ex = await Assert.ThrowsAsync<ChecksumMismatchException>(() => new YtDlpInstaller(tools, new HttpClient(http), Win).InstallAsync());

        Assert.Equal(Sha(bin), ex.Expected);
        Assert.Equal(Sha(tampered), ex.Actual);
        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
        Assert.Equal("OLD VERSION", File.ReadAllText(existing));
        Assert.False(File.Exists(existing + ".part"));
        Assert.Empty(Directory.GetFiles(tools, "*.part"));
    }

    [Fact]
    public async Task A_mismatch_on_a_fresh_install_leaves_the_folder_empty()
    {
        using var dir = new TempDir();
        var tools = dir.File("tools");
        var http = new FakeHttp().Serve(Base + "SHA2-256SUMS", Sums(new string('f', 64))).Serve(Base + "yt-dlp.exe", FakeBinary(1000));

        await Assert.ThrowsAsync<ChecksumMismatchException>(() => new YtDlpInstaller(tools, new HttpClient(http), Win).InstallAsync());

        Assert.Empty(Directory.GetFileSystemEntries(tools));
    }

    [Fact]
    public async Task A_release_without_a_checksum_line_for_the_asset_is_refused_before_downloading()
    {
        using var dir = new TempDir();
        var http = new FakeHttp()
            .Serve(Base + "SHA2-256SUMS", $"{new string('0', 64)}  yt-dlp_macos\n")
            .Serve(Base + "yt-dlp.exe", FakeBinary(1000));

        var ex = await Assert.ThrowsAsync<YouTubeException>(() => new YtDlpInstaller(dir.File("tools"), new HttpClient(http), Win).InstallAsync());

        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
        Assert.DoesNotContain(Base + "yt-dlp.exe", http.Requests);   // never even fetched the unverifiable binary
    }

    [Fact]
    public async Task A_malformed_checksum_line_is_refused()
    {
        using var dir = new TempDir();
        var http = new FakeHttp().Serve(Base + "SHA2-256SUMS", "not-a-hash  yt-dlp.exe\n").Serve(Base + "yt-dlp.exe", FakeBinary(10));
        await Assert.ThrowsAsync<YouTubeException>(() => new YtDlpInstaller(dir.File("tools"), new HttpClient(http), Win).InstallAsync());
        Assert.DoesNotContain(Base + "yt-dlp.exe", http.Requests);
    }

    [Fact]
    public async Task A_404_is_reported_and_leaves_nothing()
    {
        using var dir = new TempDir();
        var http = new FakeHttp();
        http.Routes[Base + "SHA2-256SUMS"] = () => new HttpResponseMessage(HttpStatusCode.NotFound);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => new YtDlpInstaller(dir.File("tools"), new HttpClient(http), Win).InstallAsync());
        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
        Assert.Empty(Directory.GetFiles(dir.File("tools")));
    }

    [Fact]
    public async Task A_server_error_is_a_network_error()
    {
        using var dir = new TempDir();
        var http = new FakeHttp();
        http.Routes[Base + "SHA2-256SUMS"] = () => new HttpResponseMessage(HttpStatusCode.BadGateway);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => new YtDlpInstaller(dir.File("tools"), new HttpClient(http), Win).InstallAsync());
        Assert.Equal(YouTubeErrorKind.Network, ex.Kind);
    }

    [Fact]
    public async Task A_connection_failure_is_a_network_error()
    {
        using var dir = new TempDir();
        var http = new FakeHttp();
        http.Routes[Base + "SHA2-256SUMS"] = () => throw new HttpRequestException("no route");
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => new YtDlpInstaller(dir.File("tools"), new HttpClient(http), Win).InstallAsync());
        Assert.Equal(YouTubeErrorKind.Network, ex.Kind);
    }

    [Fact]
    public async Task Cancelling_mid_download_is_reported_as_cancelled_and_cleans_up()
    {
        using var dir = new TempDir();
        var tools = dir.File("tools");
        var hang = new HangingStream();
        var http = new FakeHttp().Serve(Base + "SHA2-256SUMS", Sums(new string('a', 64)));
        http.Routes[Base + "yt-dlp.exe"] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(hang) };
        using var cts = new CancellationTokenSource();

        var task = new YtDlpInstaller(tools, new HttpClient(http), Win).InstallAsync(null, cts.Token);
        await hang.Reading.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        var ex = await Assert.ThrowsAsync<YouTubeException>(() => task);
        Assert.Equal(YouTubeErrorKind.Cancelled, ex.Kind);
        Assert.Empty(Directory.GetFileSystemEntries(tools));
    }

    [Fact]
    public async Task A_token_cancelled_up_front_makes_no_request()
    {
        using var dir = new TempDir();
        var http = new FakeHttp();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => new YtDlpInstaller(dir.File("tools"), new HttpClient(http), Win).InstallAsync(null, cts.Token));
        Assert.Equal(YouTubeErrorKind.Cancelled, ex.Kind);
        Assert.Empty(http.Requests);
    }

    [Fact]
    public async Task Running_it_again_replaces_the_tool_with_the_verified_new_one()
    {
        using var dir = new TempDir();
        var tools = Directory.CreateDirectory(dir.File("tools")).FullName;
        File.WriteAllText(System.IO.Path.Combine(tools, "yt-dlp.exe"), "OLD");
        var bin = FakeBinary(3000);
        var http = new FakeHttp().Serve(Base + "SHA2-256SUMS", Sums(Sha(bin))).Serve(Base + "yt-dlp.exe", bin);

        await new YtDlpInstaller(tools, new HttpClient(http), Win).InstallAsync();

        Assert.Equal(bin, File.ReadAllBytes(System.IO.Path.Combine(tools, "yt-dlp.exe")));
    }

    [Fact]
    public void Creating_the_installer_and_the_service_makes_no_request()
    {
        using var dir = new TempDir();
        var http = new FakeHttp();
        var installer = new YtDlpInstaller(dir.File("tools"), new HttpClient(http), Win);
        var service = new YouTubeService(new YouTubeOptions { ToolsDirectory = dir.File("tools") }, new FakeRunner(), new YtDlpLocator(dir.File("tools"), ""));
        _ = service.GetToolStatus();
        Assert.Empty(http.Requests);
        Assert.Equal(System.IO.Path.Combine(dir.Path, "tools", "yt-dlp.exe"), installer.TargetPath);
        Assert.False(Directory.Exists(dir.File("tools")));   // not even the folder is created until InstallAsync runs
    }

    [Fact]
    public async Task Calling_the_service_without_yt_dlp_asks_for_an_install_and_never_downloads()
    {
        using var env = new YtEnv(ytDlp: false);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ"));
        Assert.Equal(YouTubeErrorKind.ToolMissing, ex.Kind);
        Assert.Empty(env.Runner.Calls);
    }

    [Theory]
    [InlineData("http://github.com/yt-dlp/yt-dlp/releases/latest/download/")]
    [InlineData("https://github.com/yt-dlp/yt-dlp/releases/latest/download")]
    public void Release_url_must_be_an_https_folder(string url)
    {
        using var dir = new TempDir();
        Assert.Throws<ArgumentException>(() => new YtDlpInstaller(dir.Path, new HttpClient(new FakeHttp()), Win, url));
    }

    [Fact]
    public void Tools_folder_must_be_a_full_path()
        => Assert.Throws<ArgumentException>(() => new YtDlpInstaller("relative\\tools", new HttpClient(new FakeHttp()), Win));

    [Theory]
    [InlineData("%HASH%  yt-dlp.exe", "yt-dlp.exe", true)]
    [InlineData("%HASH% *yt-dlp.exe", "yt-dlp.exe", true)]
    [InlineData("%HASH%\tyt-dlp.exe", "yt-dlp.exe", true)]
    [InlineData("%HASH%  yt-dlp.exe\r", "yt-dlp.exe", true)]
    [InlineData("%HASH%  yt-dlp_x86.exe", "yt-dlp.exe", false)]
    [InlineData("%HASH%  yt-dlp.exe.sig", "yt-dlp.exe", false)]
    [InlineData("%HASH%  YT-DLP.EXE", "yt-dlp.exe", false)]
    public void Checksum_lines_are_matched_by_exact_name(string line, string name, bool found)
    {
        var hash = new string('A', 64);
        var result = YtDlpInstaller.FindChecksum("# header\n\n" + line.Replace("%HASH%", hash) + "\n", name);
        Assert.Equal(found ? hash.ToLowerInvariant() : null, result);
    }

    [Fact]
    public void A_short_or_non_hex_hash_is_not_a_checksum()
    {
        Assert.Null(YtDlpInstaller.FindChecksum(new string('a', 63) + "  yt-dlp.exe", "yt-dlp.exe"));
        Assert.Null(YtDlpInstaller.FindChecksum(new string('z', 64) + "  yt-dlp.exe", "yt-dlp.exe"));
    }
}

// ======================================================================================================================
// Error classification
// ======================================================================================================================

public class YouTubeErrorClassifierTests
{
    private static YouTubeException Classify(string stderr, string stdout = "")
        => YouTubeErrorClassifier.Classify(YtFx.Lines(stderr), YtFx.Lines(stdout));

    [Fact]
    public void Private_video()
    {
        var ex = Classify(YtFx.PrivateError);
        Assert.Equal(YouTubeErrorKind.Unavailable, ex.Kind);
        Assert.Equal("This video is private.", ex.Message);
        Assert.StartsWith("ERROR: [youtube] AAAAAAAAAAA", ex.Detail);
    }

    [Fact]
    public void Removed_video()
    {
        var ex = Classify(YtFx.UnavailableError);
        Assert.Equal(YouTubeErrorKind.Unavailable, ex.Kind);
        Assert.Equal("This video is not available.", ex.Message);
    }

    [Fact]
    public void Missing_ffmpeg()
    {
        var ex = Classify(YtFx.FfmpegMissingError);
        Assert.Equal(YouTubeErrorKind.NeedsFfmpeg, ex.Kind);
        Assert.Contains("ffmpeg", ex.Message);
    }

    [Fact]
    public void Missing_js_runtime_with_a_format_error()
    {
        var ex = Classify(YtFx.JsRuntimeFailure);
        Assert.Equal(YouTubeErrorKind.NeedsJsRuntime, ex.Kind);
        Assert.Contains("JavaScript", ex.Message);
    }

    [Fact]
    public void Js_warning_alone_is_still_a_js_problem_when_nothing_else_is_said()
        => Assert.Equal(YouTubeErrorKind.NeedsJsRuntime, Classify(YtFx.JsWarning).Kind);

    [Fact]
    public void A_format_error_without_the_js_warning_is_just_unavailable()
        => Assert.Equal(YouTubeErrorKind.Unavailable, Classify("ERROR: [youtube] dQw4w9WgXcQ: Requested format is not available. Use --list-formats").Kind);

    [Fact]
    public void A_private_video_wins_over_the_js_warning_that_precedes_it()
        => Assert.Equal(YouTubeErrorKind.Unavailable, Classify(YtFx.JsWarning + "\n" + YtFx.PrivateError).Kind);

    [Fact]
    public void Network_failure()
    {
        var ex = Classify(YtFx.NetworkError);
        Assert.Equal(YouTubeErrorKind.Network, ex.Kind);
        Assert.Contains("internet", ex.Message);
    }

    [Fact]
    public void Rate_limit_is_a_network_kind_with_its_own_message()
    {
        var ex = Classify(YtFx.RateLimitError);
        Assert.Equal(YouTubeErrorKind.Network, ex.Kind);
        Assert.Contains("limiting", ex.Message);
    }

    [Fact]
    public void Bot_check_and_age_gate_ask_for_cookies()
    {
        var bot = Classify(YtFx.BotCheckError);
        Assert.Equal(YouTubeErrorKind.Other, bot.Kind);
        Assert.Contains("cookies", bot.Message);
        var age = Classify(YtFx.AgeError);
        Assert.Equal(YouTubeErrorKind.Unavailable, age.Kind);
        Assert.Contains("age-restricted", age.Message);
    }

    [Fact]
    public void Upcoming_live_stream()
        => Assert.Equal(YouTubeErrorKind.Unavailable, Classify("ERROR: [youtube] dQw4w9WgXcQ: This live event will begin in 2 hours.").Kind);

    [Fact]
    public void Unknown_errors_pass_their_text_on_trimmed_to_200_characters()
    {
        var ex = Classify("ERROR: Something odd " + new string('x', 500));
        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
        Assert.Equal(200, ex.Message.Length);
    }

    [Fact]
    public void Nothing_printed_gives_a_generic_message()
    {
        var ex = YouTubeErrorClassifier.Classify(Array.Empty<string>());
        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    [Fact]
    public void Message_extraction_strips_the_extractor_prefix()
        => Assert.Equal("Video unavailable", YouTubeErrorClassifier.ExtractMessage(new[] { "[youtube] x", "ERROR: [youtube] dQw4w9WgXcQ: Video unavailable" }));
}

// ======================================================================================================================
// Service
// ======================================================================================================================

public class YouTubeServiceTests
{
    // ---------------------------------------------------------------- metadata

    [Fact]
    public async Task Search_uses_ytsearch_flat_playlist_json_and_parses_the_results()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.SearchResults));

        var results = await env.Service.SearchAsync("  lofi \n beats\t\u0000 ", 5);

        var call = Assert.Single(env.Runner.Calls);
        Assert.Equal(env.YtDlpPath, call.FileName);
        Assert.Equal("--ignore-config", call.Arguments[0]);
        Assert.Contains("--flat-playlist", call.Arguments);
        Assert.Contains("-J", call.Arguments);
        Assert.Equal("ytsearch5:lofi beats", call.Arguments[^1]);

        Assert.Equal(2, results.Count);
        var live = results[0];
        Assert.Equal("jfKfPfyJRdk", live.Id);
        Assert.Equal("Lofi Girl", live.Channel);
        Assert.True(live.IsLive);
        Assert.False(live.CanSave);
        Assert.Equal("https://i.ytimg.com/vi/jfKfPfyJRdk/hqdefault.jpg", live.ThumbnailUrl);   // none listed: falls back to the standard address
        var song = results[1];
        Assert.Equal(3600, song.DurationSeconds);
        Assert.Equal(TimeSpan.FromHours(1), song.Duration);
        Assert.Equal("https://i.ytimg.com/vi/5qap5aO4i9A/hq720.jpg", song.ThumbnailUrl);        // the insecure http thumbnail was skipped
        Assert.Equal("https://www.youtube.com/watch?v=5qap5aO4i9A", song.WebPageUrl);
        Assert.True(song.CanSave);
    }

    [Theory]
    [InlineData(500, "ytsearch50:x")]
    [InlineData(0, "ytsearch1:x")]
    [InlineData(-3, "ytsearch1:x")]
    [InlineData(10, "ytsearch10:x")]
    public async Task Search_clamps_the_result_count(int max, string expectedArg)
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.SearchResults));
        await env.Service.SearchAsync("x", max);
        Assert.Equal(expectedArg, env.Runner.Calls[0].Arguments[^1]);
    }

    [Fact]
    public async Task A_search_term_stays_inside_the_ytsearch_argument()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.SearchResults));
        await env.Service.SearchAsync("--exec calc.exe & \"quoted\" --cookies x", 3);
        var args = env.Runner.Calls[0].Arguments;
        Assert.Equal("ytsearch3:--exec calc.exe & \"quoted\" --cookies x", args[^1]);   // one argv entry, prefixed: yt-dlp cannot read it as an option
        Assert.DoesNotContain("--exec", args.Take(args.Count - 1));
    }

    [Fact]
    public async Task A_very_long_search_term_is_cut()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.SearchResults));
        await env.Service.SearchAsync(new string('a', 1000), 1);
        Assert.Equal("ytsearch1:".Length + 200, env.Runner.Calls[0].Arguments[^1].Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n\t")]
    public async Task A_blank_search_runs_nothing(string query)
    {
        using var env = new YtEnv();
        Assert.Empty(await env.Service.SearchAsync(query));
        Assert.Empty(env.Runner.Calls);
    }

    [Fact]
    public async Task Search_with_no_json_and_an_error_throws_the_classified_error()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("", YtFx.NetworkError, 1);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.SearchAsync("x"));
        Assert.Equal(YouTubeErrorKind.Network, ex.Kind);
    }

    [Fact]
    public async Task Playlist_is_parsed_from_the_flat_listing()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.FlatPlaylist));

        var pl = await env.Service.GetPlaylistAsync("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf&utm=evil");

        var args = env.Runner.Calls[0].Arguments;
        Assert.Equal("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf", args[^1]);   // rebuilt, not the typed text
        Assert.Contains("--flat-playlist", args);
        Assert.Contains("-J", args);

        Assert.Equal("PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf", pl.Id);
        Assert.Equal("Chill Mix", pl.Title);
        Assert.Equal("Some Channel", pl.Channel);
        Assert.Equal(5, pl.Entries.Count);   // the null entry and the 3-character id were dropped

        var rick = pl.Entries[0];
        Assert.Equal("dQw4w9WgXcQ", rick.Id);
        Assert.Equal("Never Gonna Give You Up", rick.Title);
        Assert.Equal("Rick Astley", rick.Channel);
        Assert.Equal(213, rick.DurationSeconds);
        Assert.Equal("https://i.ytimg.com/vi/dQw4w9WgXcQ/hq720.jpg", rick.ThumbnailUrl);   // the last (best) listed thumbnail
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", rick.WebPageUrl);

        var psy = pl.Entries[1];
        Assert.Equal(252, psy.DurationSeconds);          // 252.4 rounds
        Assert.Equal("officialpsy", psy.Channel);        // uploader when there is no channel

        var hidden = pl.Entries[2];
        Assert.True(hidden.IsUnavailable);
        Assert.Equal(0, hidden.DurationSeconds);
        Assert.Equal("", hidden.Channel);
        Assert.True(pl.Entries[3].IsLive);
        Assert.True(pl.Entries[4].IsUpcoming);

        Assert.Equal(new[] { "dQw4w9WgXcQ", "9bZkp7q19f0" }, pl.PlayableEntries.Select(e => e.Id));
    }

    [Fact]
    public async Task Playlist_for_a_watch_link_with_a_list_id_uses_the_playlist()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.FlatPlaylist));
        await env.Service.GetPlaylistAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf");
        Assert.Equal("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf", env.Runner.Calls[0].Arguments[^1]);
    }

    [Fact]
    public async Task Playlist_asked_with_a_single_video_link_is_refused_without_running_anything()
    {
        using var env = new YtEnv();
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.GetPlaylistAsync("https://youtu.be/dQw4w9WgXcQ"));
        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
        Assert.Empty(env.Runner.Calls);
    }

    [Fact]
    public async Task An_empty_playlist_is_unavailable()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("{\"id\":\"PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf\",\"title\":\"Empty\",\"entries\":[]}");
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.GetPlaylistAsync("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf"));
        Assert.Equal(YouTubeErrorKind.Unavailable, ex.Kind);
    }

    [Fact]
    public async Task A_private_playlist_surfaces_yt_dlps_error()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("", "ERROR: [youtube:tab] PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf: The playlist does not exist.", 1);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.GetPlaylistAsync("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf"));
        Assert.Equal(YouTubeErrorKind.Unavailable, ex.Kind);
    }

    [Fact]
    public async Task Video_metadata_is_parsed_and_only_the_canonical_url_is_passed()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.SingleVideo));

        var v = await env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ?si=track&pp=--exec%20calc.exe&list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf");

        var args = env.Runner.Calls[0].Arguments;
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", args[^1]);
        Assert.Contains("--no-playlist", args);
        Assert.Contains("-J", args);
        Assert.DoesNotContain(args, a => a.Contains("calc") || a.Contains("pp=") || a.Contains("track"));

        Assert.Equal("dQw4w9WgXcQ", v.Id);
        Assert.Equal("Rick Astley - Never Gonna Give You Up (Official Video)", v.Title);
        Assert.Equal("Rick Astley", v.Channel);
        Assert.Equal(213, v.DurationSeconds);
        Assert.Equal("https://i.ytimg.com/vi_webp/dQw4w9WgXcQ/maxresdefault.webp", v.ThumbnailUrl);
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", v.WebPageUrl);
        Assert.False(v.IsLive);
        Assert.True(v.CanSave);
    }

    [Theory]
    [InlineData("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf")]   // a playlist, not a video
    [InlineData("https://evil.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/x.mp3")]
    [InlineData("https://youtube.com.evil.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("")]
    public async Task Invalid_links_are_rejected_before_any_process_starts(string url)
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => throw new InvalidOperationException("must not be called");
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.GetVideoAsync(url));
        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
        await Assert.ThrowsAsync<YouTubeException>(() => env.Service.ResolveStreamUrlAsync(url));
        await Assert.ThrowsAsync<YouTubeException>(() => env.Service.SaveAudioAsync(url, env.Dir.File("out")));
        Assert.Empty(env.Runner.Calls);
    }

    [Fact]
    public async Task A_private_video_is_unavailable_with_a_friendly_message()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("", YtFx.PrivateError, 1);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.GetVideoAsync("https://youtu.be/AAAAAAAAAAA"));
        Assert.Equal(YouTubeErrorKind.Unavailable, ex.Kind);
        Assert.Equal("This video is private.", ex.Message);
    }

    [Fact]
    public async Task Missing_js_runtime_is_reported_when_extraction_fails()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("", YtFx.JsRuntimeFailure, 1);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.ResolveStreamUrlAsync("https://youtu.be/dQw4w9WgXcQ"));
        Assert.Equal(YouTubeErrorKind.NeedsJsRuntime, ex.Kind);
    }

    [Fact]
    public async Task A_js_runtime_warning_on_a_successful_call_is_raised_as_a_warning_not_an_error()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.SingleVideo), YtFx.JsWarning, 0);
        var warnings = new List<YouTubeWarning>();
        env.Service.Warning += warnings.Add;

        var v = await env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ");

        Assert.Equal("dQw4w9WgXcQ", v.Id);
        var w = Assert.Single(warnings);
        Assert.Equal(YouTubeErrorKind.NeedsJsRuntime, w.Kind);
    }

    [Fact]
    public async Task A_throwing_warning_subscriber_does_not_break_the_call()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.SingleVideo), YtFx.JsWarning, 0);
        env.Service.Warning += _ => throw new InvalidOperationException("ui bug");
        Assert.Equal("dQw4w9WgXcQ", (await env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ")).Id);
    }

    [Fact]
    public async Task Network_failure_is_a_network_error()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("", YtFx.NetworkError, 1);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ"));
        Assert.Equal(YouTubeErrorKind.Network, ex.Kind);
    }

    [Fact]
    public async Task A_process_timeout_is_a_network_error()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => Task.FromResult(new ProcessResult(-1, Array.Empty<string>(), Array.Empty<string>(), TimedOut: true));
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ"));
        Assert.Equal(YouTubeErrorKind.Network, ex.Kind);
    }

    [Fact]
    public async Task The_configured_command_timeout_is_passed_to_the_runner()
    {
        using var env = new YtEnv(configure: o => o with { CommandTimeout = TimeSpan.FromSeconds(7) });
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.SingleVideo));
        await env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ");
        Assert.Equal(TimeSpan.FromSeconds(7), env.Runner.Calls[0].Timeout);
    }

    [Fact]
    public async Task A_process_that_cannot_start_means_the_tool_is_missing()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (r, _) => throw new ProcessStartException(r.FileName);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ"));
        Assert.Equal(YouTubeErrorKind.ToolMissing, ex.Kind);
    }

    [Fact]
    public async Task Missing_yt_dlp_is_reported_without_starting_anything()
    {
        using var env = new YtEnv(ytDlp: false);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.SearchAsync("lofi"));
        Assert.Equal(YouTubeErrorKind.ToolMissing, ex.Kind);
        Assert.Contains("yt-dlp", ex.Message);
        Assert.Empty(env.Runner.Calls);
    }

    [Fact]
    public async Task Version_is_the_last_printed_line()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("2025.11.12\n");
        Assert.Equal("2025.11.12", await env.Service.GetYtDlpVersionAsync());
        Assert.Equal(new[] { "--ignore-config", "--version" }, env.Runner.Calls[0].Arguments);
    }

    // ---------------------------------------------------------------- tool status, cookies, js runtime

    [Fact]
    public void Tool_status_reports_what_is_installed()
    {
        using var env = new YtEnv(ffmpeg: false, extraTools: new[] { "node" });
        var s = env.Service.GetToolStatus();
        Assert.True(s.YtDlpInstalled);
        Assert.False(s.CanConvertAudio);
        Assert.True(s.HasJsRuntime);
        Assert.Equal("node", s.JsRuntime!.Name);
    }

    [Fact]
    public async Task Common_arguments_carry_the_ffmpeg_location_and_js_runtime_that_were_found()
    {
        using var env = new YtEnv(extraTools: new[] { "deno" });
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.SingleVideo));
        await env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ");
        var a = env.Runner.Calls[0].Arguments.ToList();

        Assert.Equal("--ignore-config", a[0]);
        var deno = env.ToolFile("deno" + ToolPlatform.Current.ExeSuffix);
        Assert.Equal("deno:" + deno, a[a.IndexOf("--js-runtimes") + 1]);
        Assert.Equal(env.ToolFile(ToolPlatform.Current.FfmpegName), a[a.IndexOf("--ffmpeg-location") + 1]);
        Assert.DoesNotContain("--remote-components", a);   // off by default: no run-time code download
        Assert.DoesNotContain("--cookies", a);
        Assert.DoesNotContain("--cookies-from-browser", a);
    }

    [Fact]
    public async Task Remote_components_are_only_enabled_when_asked()
    {
        using var env = new YtEnv(configure: o => o with { AllowRemoteComponents = true });
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.SingleVideo));
        await env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ");
        var a = env.Runner.Calls[0].Arguments.ToList();
        Assert.Equal("ejs:github", a[a.IndexOf("--remote-components") + 1]);
    }

    [Fact]
    public async Task Cookies_from_an_allowed_browser_are_passed()
    {
        using var env = new YtEnv(configure: o => o with { CookiesBrowser = " Firefox " });
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.SingleVideo));
        await env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ");
        var a = env.Runner.Calls[0].Arguments.ToList();
        Assert.Equal("firefox", a[a.IndexOf("--cookies-from-browser") + 1]);
    }

    [Theory]
    [InlineData("firefox; calc")]
    [InlineData("chrome:Default --exec x")]
    [InlineData("--proxy")]
    [InlineData("netscape")]
    public async Task A_browser_name_that_is_not_on_the_allow_list_is_refused(string browser)
    {
        using var env = new YtEnv(configure: o => o with { CookiesBrowser = browser });
        env.Runner.Handler = (_, _) => throw new InvalidOperationException("must not be called");
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ"));
        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
        Assert.Empty(env.Runner.Calls);
    }

    [Fact]
    public async Task A_cookies_file_is_passed_as_a_separate_argument_and_wins_over_the_browser()
    {
        using var dir = new TempDir();
        var cookies = dir.File("cookies.txt");
        File.WriteAllText(cookies, "# Netscape HTTP Cookie File\n");
        using var env = new YtEnv(configure: o => o with { CookiesFile = cookies, CookiesBrowser = "chrome" });
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.Compact(YtFx.SingleVideo));
        await env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ");
        var a = env.Runner.Calls[0].Arguments.ToList();
        Assert.Equal(cookies, a[a.IndexOf("--cookies") + 1]);
        Assert.DoesNotContain("--cookies-from-browser", a);
    }

    [Theory]
    [InlineData("cookies.txt")]            // relative
    [InlineData("--exec")]
    public async Task A_cookies_file_must_be_a_full_path_to_an_existing_file(string file)
    {
        using var env = new YtEnv(configure: o => o with { CookiesFile = file });
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ"));
        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
        Assert.Empty(env.Runner.Calls);
    }

    [Fact]
    public async Task A_missing_cookies_file_is_refused()
    {
        using var dir = new TempDir();
        using var env = new YtEnv(configure: o => o with { CookiesFile = dir.File("gone.txt") });
        await Assert.ThrowsAsync<YouTubeException>(() => env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ"));
        Assert.Empty(env.Runner.Calls);
    }

    // ---------------------------------------------------------------- stream address cache

    [Fact]
    public async Task Stream_address_is_resolved_with_bestaudio_and_parsed()
    {
        using var env = new YtEnv();
        long expire = env.Clock.Now.AddHours(2).ToUnixTimeSeconds();
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.StreamLine(expire));

        var s = await env.Service.ResolveStreamUrlAsync("https://youtu.be/dQw4w9WgXcQ");

        var a = env.Runner.Calls[0].Arguments;
        Assert.Contains("--no-playlist", a);
        Assert.Contains(a, x => x.StartsWith("bestaudio"));
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", a[^1]);

        Assert.Equal("dQw4w9WgXcQ", s.VideoId);
        Assert.StartsWith("https://rr3---sn-abc.googlevideo.com/videoplayback", s.Url);
        Assert.Equal(213, s.DurationSeconds);
        Assert.False(s.IsLive);
        Assert.Equal("Mozilla/5.0", s.Headers["User-Agent"]);
        Assert.False(s.Headers.ContainsKey("Num"));   // only string headers
        Assert.Equal(env.Clock.Now.AddHours(2).AddMinutes(-10).ToUnixTimeSeconds(), s.ExpiresAt.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task Stream_address_is_cached_until_shortly_before_it_expires()
    {
        using var env = new YtEnv();
        long expire = env.Clock.Now.AddHours(2).ToUnixTimeSeconds();   // usable until now + 1h50
        int runs = 0;
        env.Runner.Handler = (_, _) => { runs++; return YtFx.OkTask(YtFx.StreamLine(expire)); };
        const string url = "https://youtu.be/dQw4w9WgXcQ";

        var first = await env.Service.ResolveStreamUrlAsync(url);
        env.Clock.Advance(TimeSpan.FromHours(1));
        var second = await env.Service.ResolveStreamUrlAsync(url);
        Assert.Equal(1, runs);
        Assert.Same(first, second);

        env.Clock.Advance(TimeSpan.FromMinutes(49));      // 1h49: still inside the margin
        await env.Service.ResolveStreamUrlAsync(url);
        Assert.Equal(1, runs);

        env.Clock.Advance(TimeSpan.FromMinutes(2));       // 1h51: expired
        long newExpire = env.Clock.Now.AddHours(2).ToUnixTimeSeconds();
        env.Runner.Handler = (_, _) => { runs++; return YtFx.OkTask(YtFx.StreamLine(newExpire)); };
        var third = await env.Service.ResolveStreamUrlAsync(url);
        Assert.Equal(2, runs);
        Assert.NotSame(first, third);
    }

    [Fact]
    public async Task Cached_streams_are_per_video()
    {
        using var env = new YtEnv();
        int runs = 0;
        env.Runner.Handler = (_, _) => { runs++; return YtFx.OkTask(YtFx.StreamLine(env.Clock.Now.AddHours(2).ToUnixTimeSeconds())); };
        await env.Service.ResolveStreamUrlAsync("https://youtu.be/dQw4w9WgXcQ");
        await env.Service.ResolveStreamUrlAsync("https://youtu.be/9bZkp7q19f0");
        await env.Service.ResolveStreamUrlAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=5");   // same video, different link text
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task An_address_without_an_expire_parameter_lives_three_hours()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("{\"url\":\"https://example.googlevideo.com/videoplayback?id=1\",\"duration\":10,\"http_headers\":{},\"live_status\":\"not_live\"}");
        var s = await env.Service.ResolveStreamUrlAsync("https://youtu.be/dQw4w9WgXcQ");
        Assert.Equal(env.Clock.Now.AddHours(3), s.ExpiresAt);
    }

    [Fact]
    public async Task A_far_future_expiry_is_capped_at_five_hours()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask(YtFx.StreamLine(env.Clock.Now.AddDays(3).ToUnixTimeSeconds()));
        var s = await env.Service.ResolveStreamUrlAsync("https://youtu.be/dQw4w9WgXcQ");
        Assert.Equal(env.Clock.Now.AddHours(5), s.ExpiresAt);
    }

    [Fact]
    public async Task A_live_stream_address_is_kept_for_two_minutes_only()
    {
        using var env = new YtEnv();
        int runs = 0;
        env.Runner.Handler = (_, _) => { runs++; return YtFx.OkTask(YtFx.StreamLine(env.Clock.Now.AddHours(6).ToUnixTimeSeconds(), "is_live")); };
        const string url = "https://youtu.be/dQw4w9WgXcQ";

        var s = await env.Service.ResolveStreamUrlAsync(url);
        Assert.True(s.IsLive);
        Assert.Equal(0, s.DurationSeconds);
        Assert.Equal(env.Clock.Now.AddMinutes(2), s.ExpiresAt);

        env.Clock.Advance(TimeSpan.FromSeconds(90));
        await env.Service.ResolveStreamUrlAsync(url);
        Assert.Equal(1, runs);
        env.Clock.Advance(TimeSpan.FromSeconds(31));
        await env.Service.ResolveStreamUrlAsync(url);
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task An_address_that_is_already_expired_is_returned_but_not_cached()
    {
        using var env = new YtEnv();
        int runs = 0;
        env.Runner.Handler = (_, _) => { runs++; return YtFx.OkTask(YtFx.StreamLine(env.Clock.Now.AddMinutes(5).ToUnixTimeSeconds())); };
        await env.Service.ResolveStreamUrlAsync("https://youtu.be/dQw4w9WgXcQ");
        await env.Service.ResolveStreamUrlAsync("https://youtu.be/dQw4w9WgXcQ");
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Invalidating_forgets_the_cached_address()
    {
        using var env = new YtEnv();
        int runs = 0;
        env.Runner.Handler = (_, _) => { runs++; return YtFx.OkTask(YtFx.StreamLine(env.Clock.Now.AddHours(2).ToUnixTimeSeconds())); };
        const string url = "https://youtu.be/dQw4w9WgXcQ";
        await env.Service.ResolveStreamUrlAsync(url);
        env.Service.InvalidateStreamUrl(url);
        await env.Service.ResolveStreamUrlAsync(url);
        Assert.Equal(2, runs);
        env.Service.ClearStreamCache();
        await env.Service.ResolveStreamUrlAsync(url);
        Assert.Equal(3, runs);
        env.Service.InvalidateStreamUrl("javascript:alert(1)");   // ignored, no throw
    }

    [Fact]
    public async Task An_upcoming_live_stream_has_no_address_yet()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("{\"url\":null,\"live_status\":\"is_upcoming\"}");
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.ResolveStreamUrlAsync("https://youtu.be/dQw4w9WgXcQ"));
        Assert.Equal(YouTubeErrorKind.Unavailable, ex.Kind);
    }

    [Fact]
    public async Task No_address_plus_a_js_warning_means_a_js_runtime_is_needed()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("{\"duration\":10,\"live_status\":\"not_live\"}", YtFx.JsWarning, 0);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.ResolveStreamUrlAsync("https://youtu.be/dQw4w9WgXcQ"));
        Assert.Equal(YouTubeErrorKind.NeedsJsRuntime, ex.Kind);
    }

    [Fact]
    public async Task An_address_with_an_odd_scheme_is_refused()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("{\"url\":\"file:///C:/Windows/win.ini\",\"duration\":10}");
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.ResolveStreamUrlAsync("https://youtu.be/dQw4w9WgXcQ"));
        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
    }

    // ---------------------------------------------------------------- saving audio

    [Fact]
    public async Task Save_downloads_as_mp3_into_the_folder_and_returns_the_file()
    {
        using var env = new YtEnv();
        var folder = env.Dir.File("music");
        env.Runner.Handler = YtEnv.FakeDownload();
        var progress = new SyncProgress<YouTubeProgress>();

        var file = await env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ?si=x", folder, progress);

        Assert.Equal(System.IO.Path.Combine(folder, "Never Gonna Give You Up [dQw4w9WgXcQ].mp3"), file);
        Assert.True(File.Exists(file));

        var a = env.Runner.Calls[0].Arguments.ToList();
        Assert.Contains("-x", a);
        Assert.Equal("mp3", a[a.IndexOf("--audio-format") + 1]);
        Assert.Equal("192K", a[a.IndexOf("--audio-quality") + 1]);
        Assert.Equal(folder, a[a.IndexOf("-P") + 1]);
        Assert.Equal(YouTubeFileNames.OutputTemplate, a[a.IndexOf("-o") + 1]);
        Assert.Equal("%(title).150B [%(id)s].%(ext)s", YouTubeFileNames.OutputTemplate);
        Assert.Contains("--windows-filenames", a);
        Assert.Contains("--no-playlist", a);
        Assert.Contains("--no-overwrites", a);
        Assert.DoesNotContain("--embed-metadata", a);    // tags are the caller's business
        Assert.DoesNotContain("--embed-thumbnail", a);
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", a[^1]);
        Assert.Contains("--ffmpeg-location", a);
        Assert.Equal(env.Service.Options.SaveTimeout, env.Runner.Calls[0].Timeout);

        var stages = progress.Items.Select(p => p.Stage).ToList();
        Assert.Equal(YouTubeProgressStage.Starting, stages[0]);
        Assert.Contains(new YouTubeProgress(YouTubeProgressStage.Downloading, 10), progress.Items);
        Assert.Contains(new YouTubeProgress(YouTubeProgressStage.Downloading, 99), progress.Items);   // 100% download is shown as 99 until converted
        Assert.Contains(YouTubeProgressStage.Converting, stages);
        Assert.Equal(new YouTubeProgress(YouTubeProgressStage.Done, 100), progress.Items[^1]);
    }

    [Theory]
    [InlineData(128, "128K")]
    [InlineData(320, "320K")]
    [InlineData(999, "192K")]
    public async Task Save_quality_is_limited_to_the_known_bitrates(int kbps, string expected)
    {
        using var env = new YtEnv(configure: o => o with { AudioQualityKbps = kbps });
        env.Runner.Handler = YtEnv.FakeDownload();
        await env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ", env.Dir.File("music"));
        var a = env.Runner.Calls[0].Arguments.ToList();
        Assert.Equal(expected, a[a.IndexOf("--audio-quality") + 1]);
    }

    [Fact]
    public async Task Save_without_ffmpeg_fails_before_downloading_anything()
    {
        using var env = new YtEnv(ffmpeg: false);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ", env.Dir.File("music")));
        Assert.Equal(YouTubeErrorKind.NeedsFfmpeg, ex.Kind);
        Assert.Empty(env.Runner.Calls);
    }

    [Fact]
    public async Task Save_maps_yt_dlps_own_ffmpeg_failure_to_needs_ffmpeg()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("", YtFx.FfmpegMissingError, 1);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ", env.Dir.File("music")));
        Assert.Equal(YouTubeErrorKind.NeedsFfmpeg, ex.Kind);
    }

    [Fact]
    public async Task Save_surfaces_unavailable_and_network_errors()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => YtFx.OkTask("", YtFx.PrivateError, 1);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.SaveAudioAsync("https://youtu.be/AAAAAAAAAAA", env.Dir.File("music")));
        Assert.Equal(YouTubeErrorKind.Unavailable, ex.Kind);

        env.Runner.Handler = (_, _) => YtFx.OkTask("", YtFx.NetworkError, 1);
        ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ", env.Dir.File("music")));
        Assert.Equal(YouTubeErrorKind.Network, ex.Kind);
    }

    [Fact]
    public async Task Save_refuses_a_reported_file_outside_the_folder()
    {
        using var env = new YtEnv();
        Directory.CreateDirectory(env.Dir.File("elsewhere"));
        File.WriteAllBytes(System.IO.Path.Combine(env.Dir.File("elsewhere"), "x [dQw4w9WgXcQ].mp3"), new byte[10]);
        env.Runner.Handler = YtEnv.FakeDownload(reportFolderOverride: env.Dir.File("elsewhere"));
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ", env.Dir.File("music")));
        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
    }

    [Fact]
    public async Task Save_refuses_a_reported_file_that_is_not_an_mp3_or_does_not_exist()
    {
        using var env = new YtEnv();
        var folder = env.Dir.File("music");
        env.Runner.Handler = (r, _) =>
        {
            Directory.CreateDirectory(folder);
            var webm = System.IO.Path.Combine(folder, "x [dQw4w9WgXcQ].webm");
            File.WriteAllBytes(webm, new byte[10]);
            return YtFx.OkTask("RPF " + JsonSerializer.Serialize(webm));
        };
        Assert.Equal(YouTubeErrorKind.Other, (await Assert.ThrowsAsync<YouTubeException>(() => env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ", folder))).Kind);

        env.Runner.Handler = (_, _) => YtFx.OkTask("RPF " + JsonSerializer.Serialize(System.IO.Path.Combine(folder, "ghost [dQw4w9WgXcQ].mp3")));
        Assert.Equal(YouTubeErrorKind.Other, (await Assert.ThrowsAsync<YouTubeException>(() => env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ", folder))).Kind);

        env.Runner.Handler = (_, _) => YtFx.OkTask("");   // exit 0 but no file reported
        Assert.Equal(YouTubeErrorKind.Other, (await Assert.ThrowsAsync<YouTubeException>(() => env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ", folder))).Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative\\music")]
    [InlineData("--exec")]
    public async Task Save_needs_a_full_folder_path(string folder)
    {
        using var env = new YtEnv();
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ", folder));
        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
        Assert.Empty(env.Runner.Calls);
    }

    [Fact]
    public async Task Downloads_run_one_at_a_time()
    {
        using var env = new YtEnv();
        int active = 0, maxActive = 0;
        env.Runner.Handler = async (r, ct) =>
        {
            int now = Interlocked.Increment(ref active);
            int seen;
            while (now > (seen = Volatile.Read(ref maxActive))) Interlocked.CompareExchange(ref maxActive, now, seen);
            await Task.Delay(60, ct);
            var id = r.Arguments[^1][^11..];
            var result = await YtEnv.FakeDownload("Song", id)(r, ct);
            Interlocked.Decrement(ref active);
            return result;
        };

        var folder = env.Dir.File("music");
        var tasks = new[]
        {
            env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ", folder),
            env.Service.SaveAudioAsync("https://youtu.be/9bZkp7q19f0", folder),
            env.Service.SaveAudioAsync("https://youtu.be/5qap5aO4i9A", folder)
        };
        await Task.WhenAll(tasks);
        Assert.Equal(1, maxActive);
        Assert.Equal(3, env.Runner.Calls.Count);
    }

    // ---------------------------------------------------------------- extracting audio from a video file

    private static Func<ProcessRequest, CancellationToken, Task<ProcessResult>> FakeFfmpeg() => (r, _) =>
    {
        File.WriteAllBytes(r.Arguments[^1], new byte[20]);   // the last argument is the output file
        return Task.FromResult(new ProcessResult(0, Array.Empty<string>(), Array.Empty<string>()));
    };

    [Fact]
    public async Task Extract_audio_runs_ffmpeg_and_names_the_mp3_after_the_video()
    {
        using var env = new YtEnv();
        var video = env.Dir.File("My Show - Ep 1.mkv");
        File.WriteAllBytes(video, new byte[100]);
        env.Runner.Handler = FakeFfmpeg();

        var mp3 = await env.Service.ExtractAudioFromVideoFileAsync(video);

        Assert.Equal(env.Dir.File("My Show - Ep 1.mp3"), mp3);
        Assert.True(File.Exists(mp3));
        Assert.Empty(Directory.GetFiles(env.Dir.Path, "*.part"));
        Assert.True(File.Exists(video));   // the video is untouched

        var call = env.Runner.Calls[0];
        Assert.Equal(env.ToolFile(ToolPlatform.Current.FfmpegName), call.FileName);
        var a = call.Arguments.ToList();
        Assert.Equal(video, a[a.IndexOf("-i") + 1]);
        Assert.Contains("-n", a);                                  // ffmpeg itself also refuses to overwrite
        Assert.Contains("-vn", a);
        Assert.Equal("libmp3lame", a[a.IndexOf("-codec:a") + 1]);
        Assert.Equal("192k", a[a.IndexOf("-b:a") + 1]);
        Assert.Equal("mp3", a[a.IndexOf("-f") + 1]);
    }

    [Fact]
    public async Task Extract_audio_never_overwrites_and_can_write_to_another_folder()
    {
        using var env = new YtEnv();
        var video = env.Dir.File("clip.mp4");
        File.WriteAllBytes(video, new byte[100]);
        File.WriteAllText(env.Dir.File("clip.mp3"), "existing");
        env.Runner.Handler = FakeFfmpeg();

        var second = await env.Service.ExtractAudioFromVideoFileAsync(video);
        Assert.Equal(env.Dir.File("clip (2).mp3"), second);
        Assert.Equal("existing", File.ReadAllText(env.Dir.File("clip.mp3")));

        var other = env.Dir.File("out");
        var third = await env.Service.ExtractAudioFromVideoFileAsync(video, other);
        Assert.Equal(System.IO.Path.Combine(other, "clip.mp3"), third);
    }

    [Fact]
    public async Task Extract_audio_from_a_video_without_sound_is_reported_and_leaves_no_partial_file()
    {
        using var env = new YtEnv();
        var video = env.Dir.File("silent.mp4");
        File.WriteAllBytes(video, new byte[100]);
        env.Runner.Handler = (r, _) =>
        {
            File.WriteAllBytes(r.Arguments[^1], new byte[3]);   // ffmpeg may leave an empty output behind when it fails
            return YtFx.OkTask("", "Stream map '0:a:0' matches no streams.\nError opening output files: Invalid argument", 1);
        };

        var ex = await Assert.ThrowsAsync<YouTubeException>(() => env.Service.ExtractAudioFromVideoFileAsync(video));

        Assert.Equal(YouTubeErrorKind.Unavailable, ex.Kind);
        Assert.Contains("no audio", ex.Message);
        Assert.Empty(Directory.GetFiles(env.Dir.Path, "*.mp3*"));
    }

    [Fact]
    public async Task Extract_audio_needs_ffmpeg_a_real_file_and_skips_mp3_input()
    {
        using var noFfmpeg = new YtEnv(ffmpeg: false);
        var video = noFfmpeg.Dir.File("clip.mp4");
        File.WriteAllBytes(video, new byte[10]);
        var ex = await Assert.ThrowsAsync<YouTubeException>(() => noFfmpeg.Service.ExtractAudioFromVideoFileAsync(video));
        Assert.Equal(YouTubeErrorKind.NeedsFfmpeg, ex.Kind);
        Assert.Empty(noFfmpeg.Runner.Calls);

        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => throw new InvalidOperationException("must not be called");
        Assert.Equal(YouTubeErrorKind.Other, (await Assert.ThrowsAsync<YouTubeException>(() => env.Service.ExtractAudioFromVideoFileAsync(env.Dir.File("nope.mp4")))).Kind);
        Assert.Equal(YouTubeErrorKind.Other, (await Assert.ThrowsAsync<YouTubeException>(() => env.Service.ExtractAudioFromVideoFileAsync(""))).Kind);

        var mp3 = env.Dir.File("song.mp3");
        File.WriteAllBytes(mp3, new byte[10]);
        Assert.Equal(mp3, await env.Service.ExtractAudioFromVideoFileAsync(mp3));
        Assert.Empty(env.Runner.Calls);
    }

    [Fact]
    public async Task Extract_audio_cancellation_removes_the_partial_file()
    {
        using var env = new YtEnv();
        var video = env.Dir.File("long.mp4");
        File.WriteAllBytes(video, new byte[10]);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        env.Runner.Handler = async (r, ct) =>
        {
            File.WriteAllBytes(r.Arguments[^1], new byte[5]);
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return YtFx.Ok();
        };
        using var cts = new CancellationTokenSource();

        var task = env.Service.ExtractAudioFromVideoFileAsync(video, null, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        var ex = await Assert.ThrowsAsync<YouTubeException>(() => task);
        Assert.Equal(YouTubeErrorKind.Cancelled, ex.Kind);
        Assert.Empty(Directory.GetFiles(env.Dir.Path, "*.mp3*"));
    }

    // ---------------------------------------------------------------- cancellation

    [Fact]
    public async Task Cancelling_a_running_call_surfaces_as_a_cancelled_youtube_exception()
    {
        using var env = new YtEnv();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        env.Runner.Handler = async (_, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return YtFx.Ok();
        };
        using var cts = new CancellationTokenSource();

        var task = env.Service.SearchAsync("lofi", 5, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        var ex = await Assert.ThrowsAsync<YouTubeException>(() => task);
        Assert.Equal(YouTubeErrorKind.Cancelled, ex.Kind);
        Assert.IsAssignableFrom<OperationCanceledException>(ex.InnerException);
    }

    [Fact]
    public async Task A_token_cancelled_up_front_never_starts_a_process()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (_, _) => throw new InvalidOperationException("must not be called");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        foreach (var call in new Func<Task>[]
        {
            () => env.Service.SearchAsync("x", 3, cts.Token),
            () => env.Service.GetVideoAsync("https://youtu.be/dQw4w9WgXcQ", cts.Token),
            () => env.Service.GetPlaylistAsync("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf", cts.Token),
            () => env.Service.ResolveStreamUrlAsync("https://youtu.be/dQw4w9WgXcQ", cts.Token),
            () => env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ", env.Dir.File("m"), null, cts.Token),
            () => env.Service.GetYtDlpVersionAsync(cts.Token)
        })
        {
            var ex = await Assert.ThrowsAsync<YouTubeException>(call);
            Assert.Equal(YouTubeErrorKind.Cancelled, ex.Kind);
        }
        Assert.Empty(env.Runner.Calls);
    }

    [Fact]
    public async Task A_download_waiting_its_turn_can_be_cancelled()
    {
        using var env = new YtEnv();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        env.Runner.Handler = async (r, ct) =>
        {
            firstStarted.TrySetResult();
            await release.Task.WaitAsync(ct);
            return await YtEnv.FakeDownload()(r, ct);
        };
        var folder = env.Dir.File("music");
        var first = env.Service.SaveAudioAsync("https://youtu.be/dQw4w9WgXcQ", folder);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        using var cts = new CancellationTokenSource();
        var second = env.Service.SaveAudioAsync("https://youtu.be/9bZkp7q19f0", folder, null, cts.Token);
        cts.Cancel();
        Assert.Equal(YouTubeErrorKind.Cancelled, (await Assert.ThrowsAsync<YouTubeException>(() => second)).Kind);

        release.SetResult();
        Assert.True(File.Exists(await first));
        Assert.Single(env.Runner.Calls);   // the cancelled one never started
    }
}

// ======================================================================================================================
// Cache folder
// ======================================================================================================================

public class YouTubeCacheTests
{
    private static string Song(string folder, string name, int bytes, TimeSpan age)
    {
        var path = System.IO.Path.Combine(folder, name);
        File.WriteAllBytes(path, new byte[bytes]);
        SetAge(path, age);
        return path;
    }

    private static void SetAge(string path, TimeSpan age)
    {
        var t = DateTime.UtcNow - age;
        File.SetLastWriteTimeUtc(path, t);
        File.SetLastAccessTimeUtc(path, t);
    }

    [Fact]
    public void Finds_a_cached_file_by_video_id()
    {
        using var dir = new TempDir();
        var file = Song(dir.Path, "Some Title [dQw4w9WgXcQ].mp3", 100, TimeSpan.FromDays(1));
        Song(dir.Path, "Other [9bZkp7q19f0].mp3", 100, TimeSpan.FromDays(1));
        var cache = new YouTubeCache(dir.Path);

        Assert.Equal(file, cache.TryGet("dQw4w9WgXcQ"));
        Assert.Null(cache.TryGet("5qap5aO4i9A"));
    }

    [Theory]
    [InlineData("*")]
    [InlineData("..")]
    [InlineData("a")]
    [InlineData("dQw4w9WgXc?")]
    [InlineData("")]
    public void Ids_that_are_not_ids_never_match_anything(string id)
    {
        using var dir = new TempDir();
        Song(dir.Path, "Some Title [dQw4w9WgXcQ].mp3", 100, TimeSpan.Zero);
        Assert.Null(new YouTubeCache(dir.Path).TryGet(id));
    }

    [Fact]
    public void An_empty_file_is_not_a_hit_and_a_missing_folder_is_fine()
    {
        using var dir = new TempDir();
        Song(dir.Path, "Broken [dQw4w9WgXcQ].mp3", 0, TimeSpan.Zero);
        Assert.Null(new YouTubeCache(dir.Path).TryGet("dQw4w9WgXcQ"));
        Assert.Null(new YouTubeCache(dir.File("nothing-here")).TryGet("dQw4w9WgXcQ"));
        Assert.Equal(0, new YouTubeCache(dir.File("nothing-here")).TotalBytes());
        Assert.Equal(0, new YouTubeCache(dir.File("nothing-here")).Cleanup().FilesDeleted);
    }

    [Fact]
    public void Cleanup_removes_least_recently_used_files_until_under_the_cap()
    {
        using var dir = new TempDir();
        var oldest = Song(dir.Path, "A [aaaaaaaaaaa].mp3", 100, TimeSpan.FromDays(4));
        var older = Song(dir.Path, "B [bbbbbbbbbbb].mp3", 100, TimeSpan.FromDays(3));
        var newer = Song(dir.Path, "C [ccccccccccc].mp3", 100, TimeSpan.FromDays(2));
        var newest = Song(dir.Path, "D [ddddddddddd].mp3", 100, TimeSpan.FromDays(1));
        var cache = new YouTubeCache(dir.Path, maxBytes: 250);

        Assert.Equal(400, cache.TotalBytes());
        var result = cache.Cleanup();

        Assert.Equal(2, result.FilesDeleted);
        Assert.Equal(200, result.BytesFreed);
        Assert.Equal(200, result.BytesRemaining);
        Assert.False(File.Exists(oldest));
        Assert.False(File.Exists(older));
        Assert.True(File.Exists(newer));
        Assert.True(File.Exists(newest));
        Assert.Equal(200, cache.TotalBytes());
    }

    [Fact]
    public void Cleanup_never_deletes_protected_paths_and_takes_the_next_oldest_instead()
    {
        using var dir = new TempDir();
        var oldest = Song(dir.Path, "A [aaaaaaaaaaa].mp3", 100, TimeSpan.FromDays(4));
        var older = Song(dir.Path, "B [bbbbbbbbbbb].mp3", 100, TimeSpan.FromDays(3));
        var newer = Song(dir.Path, "C [ccccccccccc].mp3", 100, TimeSpan.FromDays(2));
        var cache = new YouTubeCache(dir.Path, maxBytes: 200);

        var unnormalised = System.IO.Path.Combine(dir.Path, "..", System.IO.Path.GetFileName(dir.Path), "A [aaaaaaaaaaa].mp3");
        var result = cache.Cleanup(new[] { "", unnormalised });

        Assert.Equal(1, result.FilesDeleted);
        Assert.True(File.Exists(oldest));      // protected (also when given as an un-normalised path)
        Assert.False(File.Exists(older));
        Assert.True(File.Exists(newer));
    }

    [Fact]
    public void Protected_files_may_leave_the_folder_over_the_cap()
    {
        using var dir = new TempDir();
        var a = Song(dir.Path, "A [aaaaaaaaaaa].mp3", 100, TimeSpan.FromDays(2));
        var b = Song(dir.Path, "B [bbbbbbbbbbb].mp3", 100, TimeSpan.FromDays(1));
        var result = new YouTubeCache(dir.Path, maxBytes: 10).Cleanup(new[] { a, b });
        Assert.Equal(0, result.FilesDeleted);
        Assert.Equal(200, result.BytesRemaining);
    }

    [Fact]
    public void A_hit_counts_as_use_so_it_survives_cleanup()
    {
        using var dir = new TempDir();
        var clock = new TestClock(DateTimeOffset.UtcNow);
        var played = Song(dir.Path, "Played [aaaaaaaaaaa].mp3", 100, TimeSpan.FromDays(10));   // oldest on disk...
        var idle = Song(dir.Path, "Idle [bbbbbbbbbbb].mp3", 100, TimeSpan.FromDays(5));
        var cache = new YouTubeCache(dir.Path, maxBytes: 150, clock: clock);

        Assert.Equal(played, cache.TryGet("aaaaaaaaaaa"));                                       // ...until it is asked for again
        cache.Cleanup();

        Assert.True(File.Exists(played));
        Assert.False(File.Exists(idle));
    }

    [Fact]
    public void Old_audio_is_removed_when_a_max_age_is_set()
    {
        using var dir = new TempDir();
        var stale = Song(dir.Path, "Stale [aaaaaaaaaaa].mp3", 10, TimeSpan.FromDays(40));
        var staleButQueued = Song(dir.Path, "Queued [bbbbbbbbbbb].mp3", 10, TimeSpan.FromDays(40));
        var fresh = Song(dir.Path, "Fresh [ccccccccccc].mp3", 10, TimeSpan.FromDays(1));
        var cache = new YouTubeCache(dir.Path, maxBytes: long.MaxValue, maxAge: TimeSpan.FromDays(30));

        var result = cache.Cleanup(new[] { staleButQueued });

        Assert.Equal(1, result.FilesDeleted);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(staleButQueued));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void Stale_partial_downloads_are_removed_but_recent_ones_are_left_alone()
    {
        using var dir = new TempDir();
        var stalePart = Song(dir.Path, "A [aaaaaaaaaaa].webm.part", 50, TimeSpan.FromHours(5));
        var staleFrag = Song(dir.Path, "A [aaaaaaaaaaa].f251.webm", 50, TimeSpan.FromHours(5));
        var staleTemp = Song(dir.Path, "A [aaaaaaaaaaa].temp.mp3", 50, TimeSpan.FromHours(5));
        var freshPart = Song(dir.Path, "B [bbbbbbbbbbb].webm.part", 50, TimeSpan.FromMinutes(1));   // a download may be running right now
        var cache = new YouTubeCache(dir.Path);

        var result = cache.Cleanup();

        Assert.Equal(3, result.FilesDeleted);
        Assert.False(File.Exists(stalePart));
        Assert.False(File.Exists(staleFrag));
        Assert.False(File.Exists(staleTemp));
        Assert.True(File.Exists(freshPart));
    }

    [Fact]
    public void Cleanup_only_touches_files_that_look_like_cache_files()
    {
        using var dir = new TempDir();
        var notes = Song(dir.Path, "notes.txt", 500, TimeSpan.FromDays(100));
        var plainSong = Song(dir.Path, "my favourite song.mp3", 500, TimeSpan.FromDays(100));              // no [id]
        var shortTag = Song(dir.Path, "Remix [v2].mp3", 500, TimeSpan.FromDays(100));                      // bracket too short to be an id
        var otherExt = Song(dir.Path, "Movie [dQw4w9WgXcQ].mkv", 500, TimeSpan.FromDays(100));
        var nested = Directory.CreateDirectory(dir.File("sub")).FullName;
        var inSub = Song(nested, "Deep [dQw4w9WgXcQ].mp3", 500, TimeSpan.FromDays(100));
        var cache = new YouTubeCache(dir.Path, maxBytes: 0, maxAge: TimeSpan.FromSeconds(1));

        var result = cache.Cleanup();

        Assert.Equal(0, result.FilesDeleted);
        Assert.All(new[] { notes, plainSong, shortTag, otherExt, inSub }, f => Assert.True(File.Exists(f), f));
    }

    [Fact]
    public void Cache_folder_must_be_a_full_path()
    {
        Assert.Throws<ArgumentException>(() => new YouTubeCache("relative"));
        Assert.Throws<ArgumentException>(() => new YouTubeCache(""));
    }
}

// ======================================================================================================================
// Track source: save into the cache, then enqueue the file
// ======================================================================================================================

public class YouTubeTrackSourceTests
{
    private static YouTubeVideo Rick(bool live = false) => new("dQw4w9WgXcQ", "Never Gonna Give You Up", "Rick Astley", 213,
        "https://i.ytimg.com/vi/dQw4w9WgXcQ/hqdefault.jpg", "https://www.youtube.com/watch?v=dQw4w9WgXcQ") { IsLive = live };

    [Fact]
    public async Task Prepare_downloads_into_the_cache_and_returns_a_queueable_track()
    {
        using var env = new YtEnv();
        var cacheDir = env.Dir.File("cache");
        env.Runner.Handler = YtEnv.FakeDownload();
        var source = new YouTubeTrackSource(env.Service, new YouTubeCache(cacheDir));

        var track = await source.PrepareAsync(Rick());

        Assert.Equal(System.IO.Path.Combine(cacheDir, "Never Gonna Give You Up [dQw4w9WgXcQ].mp3"), track.Path);
        Assert.True(File.Exists(track.Path));
        Assert.Equal("Never Gonna Give You Up", track.Title);
        Assert.Equal("Rick Astley", track.Artist);
        Assert.Equal("YouTube", track.Album);
        Assert.Equal(TimeSpan.FromSeconds(213), track.Duration);     // the fake mp3 has no readable length: YouTube's figure is used
        Assert.Equal("Rick Astley - Never Gonna Give You Up", track.DisplayName);
        var args = env.Runner.Calls[0].Arguments.ToList();
        Assert.Equal(cacheDir, args[args.IndexOf("-P") + 1]);
    }

    [Fact]
    public async Task A_second_request_for_the_same_video_is_a_cache_hit()
    {
        using var env = new YtEnv();
        env.Runner.Handler = YtEnv.FakeDownload();
        var source = new YouTubeTrackSource(env.Service, new YouTubeCache(env.Dir.File("cache")));
        var progress = new SyncProgress<YouTubeProgress>();

        var first = await source.PrepareAsync(Rick());
        var second = await source.PrepareAsync(Rick(), progress);

        Assert.Equal(first.Path, second.Path);
        Assert.Single(env.Runner.Calls);                                   // yt-dlp ran once
        Assert.Equal(new YouTubeProgress(YouTubeProgressStage.Done, 100), Assert.Single(progress.Items));
    }

    [Fact]
    public async Task Concurrent_requests_for_one_video_download_once()
    {
        using var env = new YtEnv();
        env.Runner.Handler = async (r, ct) => { await Task.Delay(50, ct); return await YtEnv.FakeDownload()(r, ct); };
        var source = new YouTubeTrackSource(env.Service, new YouTubeCache(env.Dir.File("cache")));

        var tracks = await Task.WhenAll(source.PrepareAsync(Rick()), source.PrepareAsync(Rick()), source.PrepareAsync(Rick()));

        Assert.Single(env.Runner.Calls);
        Assert.All(tracks, t => Assert.Equal(tracks[0].Path, t.Path));
    }

    [Fact]
    public async Task Prepare_by_link_fetches_the_metadata_first()
    {
        using var env = new YtEnv();
        env.Runner.Handler = (r, ct) => r.Arguments.Contains("-J")
            ? YtFx.OkTask(YtFx.Compact(YtFx.SingleVideo))
            : YtEnv.FakeDownload("Rick Astley - Never Gonna Give You Up (Official Video)")(r, ct);
        var source = new YouTubeTrackSource(env.Service, new YouTubeCache(env.Dir.File("cache")));

        var track = await source.PrepareAsync("https://youtu.be/dQw4w9WgXcQ");

        Assert.Equal(2, env.Runner.Calls.Count);
        Assert.Equal("Rick Astley - Never Gonna Give You Up (Official Video)", track.Title);
        Assert.Equal("Rick Astley", track.Artist);
        Assert.Equal(TimeSpan.FromSeconds(213), track.Duration);
    }

    [Fact]
    public async Task Live_upcoming_and_private_entries_are_refused_without_running_anything()
    {
        using var env = new YtEnv();
        var source = new YouTubeTrackSource(env.Service, new YouTubeCache(env.Dir.File("cache")));

        foreach (var v in new[] { Rick() with { IsLive = true }, Rick() with { IsUpcoming = true }, Rick() with { IsUnavailable = true } })
        {
            var ex = await Assert.ThrowsAsync<YouTubeException>(() => source.PrepareAsync(v));
            Assert.Equal(YouTubeErrorKind.Unavailable, ex.Kind);
        }
        Assert.Empty(env.Runner.Calls);
    }

    [Fact]
    public async Task Errors_from_the_service_pass_through_and_leave_nothing_cached()
    {
        using var env = new YtEnv(ffmpeg: false);
        var cacheDir = env.Dir.File("cache");
        var source = new YouTubeTrackSource(env.Service, new YouTubeCache(cacheDir));

        var ex = await Assert.ThrowsAsync<YouTubeException>(() => source.PrepareAsync(Rick()));

        Assert.Equal(YouTubeErrorKind.NeedsFfmpeg, ex.Kind);
        Assert.False(Directory.Exists(cacheDir) && Directory.GetFiles(cacheDir).Length > 0);
    }

    [Fact]
    public async Task Cancelling_while_another_download_holds_the_queue_is_reported_as_cancelled()
    {
        using var env = new YtEnv();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        env.Runner.Handler = async (r, ct) => { started.TrySetResult(); await release.Task.WaitAsync(ct); return await YtEnv.FakeDownload()(r, ct); };
        var source = new YouTubeTrackSource(env.Service, new YouTubeCache(env.Dir.File("cache")));

        var first = source.PrepareAsync(Rick());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var cts = new CancellationTokenSource();
        var waiting = source.PrepareAsync(Rick() with { Id = "9bZkp7q19f0", WebPageUrl = "https://www.youtube.com/watch?v=9bZkp7q19f0" }, null, cts.Token);
        cts.Cancel();

        Assert.Equal(YouTubeErrorKind.Cancelled, (await Assert.ThrowsAsync<YouTubeException>(() => waiting)).Kind);
        release.SetResult();
        await first;
    }

    [Fact]
    public async Task After_a_download_the_cache_is_trimmed_but_queued_and_new_files_are_kept()
    {
        using var env = new YtEnv();
        var cacheDir = Directory.CreateDirectory(env.Dir.File("cache")).FullName;
        var idle = System.IO.Path.Combine(cacheDir, "Idle [aaaaaaaaaaa].mp3");
        var queued = System.IO.Path.Combine(cacheDir, "Queued [bbbbbbbbbbb].mp3");
        File.WriteAllBytes(idle, new byte[10]);
        File.WriteAllBytes(queued, new byte[10]);
        SetOld(idle, 5);
        SetOld(queued, 6);
        env.Runner.Handler = YtEnv.FakeDownload();
        var source = new YouTubeTrackSource(env.Service, new YouTubeCache(cacheDir, maxBytes: 15), () => new[] { queued });

        var track = await source.PrepareAsync(Rick());

        Assert.True(File.Exists(track.Path));   // just downloaded
        Assert.True(File.Exists(queued));       // on the playlist
        Assert.False(File.Exists(idle));        // unused and over the cap
    }

    [Fact]
    public async Task Cleanup_after_download_can_be_switched_off()
    {
        using var env = new YtEnv();
        var cacheDir = Directory.CreateDirectory(env.Dir.File("cache")).FullName;
        var idle = System.IO.Path.Combine(cacheDir, "Idle [aaaaaaaaaaa].mp3");
        File.WriteAllBytes(idle, new byte[10]);
        SetOld(idle, 5);
        env.Runner.Handler = YtEnv.FakeDownload();
        var source = new YouTubeTrackSource(env.Service, new YouTubeCache(cacheDir, maxBytes: 5)) { CleanupAfterDownload = false };

        await source.PrepareAsync(Rick());

        Assert.True(File.Exists(idle));
    }

    [Fact]
    public async Task A_failing_protected_paths_callback_does_not_fail_the_download()
    {
        using var env = new YtEnv();
        env.Runner.Handler = YtEnv.FakeDownload();
        var source = new YouTubeTrackSource(env.Service, new YouTubeCache(env.Dir.File("cache")), () => throw new InvalidOperationException("collection modified"));
        var track = await source.PrepareAsync(Rick());
        Assert.True(File.Exists(track.Path));
    }

    [Fact]
    public void Track_mapping_falls_back_to_the_id_for_an_empty_title()
    {
        var t = YouTubeTrackSource.ToTrackInfo(Rick() with { Title = "  ", Channel = "" }, "C:\\cache\\x.mp3");
        Assert.Equal("dQw4w9WgXcQ", t.Title);
        Assert.Equal("", t.Artist);
        Assert.Equal("dQw4w9WgXcQ", t.DisplayName);
        Assert.Equal("C:\\cache\\x.mp3", t.Path);
    }

    [Fact]
    public void The_saved_file_is_something_the_playlist_will_accept()
    {
        Assert.True(TrackInfo.IsAudioFile("C:\\cache\\Never Gonna Give You Up [dQw4w9WgXcQ].mp3"));
    }

    private static void SetOld(string path, int days)
    {
        var t = DateTime.UtcNow - TimeSpan.FromDays(days);
        File.SetLastWriteTimeUtc(path, t);
        File.SetLastAccessTimeUtc(path, t);
    }
}

// ======================================================================================================================
// The real process runner, exercised against harmless OS programs (never yt-dlp / ffmpeg, never the network)
// ======================================================================================================================

public class ProcessRunnerTests
{
    private static ProcessRequest Shell(string script, TimeSpan? timeout = null, Action<string>? onOut = null)
        => OperatingSystem.IsWindows()
            ? new ProcessRequest(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"), new[] { "/c", script }) { Timeout = timeout, OnStdoutLine = onOut }
            : new ProcessRequest("/bin/sh", new[] { "-c", script }) { Timeout = timeout, OnStdoutLine = onOut };

    private static ProcessRequest Sleeper(TimeSpan? timeout)
        => OperatingSystem.IsWindows()
            ? new ProcessRequest(System.IO.Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                  new[] { "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 30" }) { Timeout = timeout }
            : new ProcessRequest("/bin/sh", new[] { "-c", "sleep 30" }) { Timeout = timeout };

    [Fact]
    public async Task Captures_stdout_stderr_and_the_exit_code()
    {
        var seen = new List<string>();
        var script = OperatingSystem.IsWindows() ? "echo hello& echo oops 1>&2& exit 3" : "echo hello; echo oops 1>&2; exit 3";

        var r = await new ProcessRunner().RunAsync(Shell(script, null, l => { lock (seen) seen.Add(l); }), CancellationToken.None);

        Assert.Equal(3, r.ExitCode);
        Assert.False(r.TimedOut);
        Assert.Equal("hello", Assert.Single(r.StdoutLines).Trim());
        Assert.Equal("oops", Assert.Single(r.StderrLines).Trim());
        Assert.Equal("hello", Assert.Single(seen).Trim());   // the live callback saw the same line
    }

    [Fact]
    public async Task A_program_that_does_not_exist_throws_ProcessStartException()
    {
        var missing = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "definitely-not-here-" + Guid.NewGuid().ToString("N") + ".exe");
        await Assert.ThrowsAsync<ProcessStartException>(() =>
            new ProcessRunner().RunAsync(new ProcessRequest(missing, Array.Empty<string>()), CancellationToken.None));
    }

    [Fact]
    public async Task The_timeout_kills_the_process_and_is_reported()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = await new ProcessRunner().RunAsync(Sleeper(TimeSpan.FromSeconds(1.5)), CancellationToken.None);
        sw.Stop();

        Assert.True(r.TimedOut);
        Assert.Equal(-1, r.ExitCode);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task Cancellation_kills_the_process_and_throws_OperationCanceledException()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
        var sw = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ProcessRunner().RunAsync(Sleeper(null), cts.Token));

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task A_token_cancelled_before_starting_starts_nothing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ProcessRunner().RunAsync(Sleeper(null), cts.Token));
    }
}
