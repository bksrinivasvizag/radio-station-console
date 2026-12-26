using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using RadioPlayer.Core.Audio;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Remote;
using RadioPlayer.Core.Services;

namespace RadioPlayer.Core.Tests;

/// <summary>An <see cref="IRemoteHost"/> that only records what it is asked to do.</summary>
internal sealed class FakeHost : IRemoteHost
{
    private readonly object _lock = new();
    private readonly List<string> _calls = new();
    private int _volume = 70;

    public List<string> Calls { get { lock (_lock) return _calls.ToList(); } }
    private void Log(string call) { lock (_lock) _calls.Add(call); }

    public string StationName { get; set; } = "Test FM";
    public RemoteStatus Status { get; set; } = new()
    {
        State = "playing", Title = "Hello", Artist = "World", Album = "Greetings", Position = 12.34, Duration = 200, Volume = 70,
        AutoMode = true, AutoStatus = "Auto: 3/10 queued", QueueCount = 3, QueueVersion = 4, CurrentIndex = 0, CurrentId = 11,
        Next = new[]
        {
            new RemoteQueueItem(12, "Second", "Artist B", "", 180, false, false, false),
            new RemoteQueueItem(13, "Third", "", "", 90, false, false, false),
        },
    };
    public RemoteQueue Queue { get; set; } = new(4, 0, 11, new[]
    {
        new RemoteQueueItem(11, "Hello", "World", "Greetings", 200, true, false, false),
        new RemoteQueueItem(12, "Second", "Artist B", "", 180, false, false, false, new DateTime(2026, 12, 8, 10, 30, 5)),
    });
    public List<RemoteLibraryTrack> Library { get; } = new()
    {
        new("C:\\music\\a.mp3", "Alpha Song", "Artist A", "Album A", "Pop", "Gold", "song", 201.5, true),
        new("C:\\music\\b.mp3", "Beta Song", "Artist B", "", "Rock", "", "song", 60, true),
    };
    public int NextEntryId { get; set; } = 99;
    public bool EntriesExist { get; set; } = true;

    public int Volume { get => _volume; set { _volume = value; Log($"volume={value}"); } }
    public bool Loop { get; set; }
    public bool AutoMode { get; set; }

    public void Play() => Log("play");
    public void Pause() => Log("pause");
    public void Toggle() => Log("toggle");
    public void Next() => Log("next");
    public void Previous() => Log("prev");
    public void Stop() => Log("stop");
    public void Fade() => Log("fade");
    public void Seek(double seconds) => Log($"seek={seconds:0.##}");
    public bool Jump(int index) { Log($"jump={index}"); return index >= 0 && index < 5; }
    public void Shuffle() => Log("shuffle");
    public RemoteQueue GetQueue() => Queue;
    public bool PlayEntry(int id) { Log($"playEntry={id}"); return EntriesExist; }
    public bool PlayEntryNext(int id) { Log($"playEntryNext={id}"); return EntriesExist; }
    public bool RemoveEntry(int id) { Log($"removeEntry={id}"); return EntriesExist; }
    public bool MoveEntry(int id, string to) { Log($"moveEntry={id},{to}"); return EntriesExist; }
    public void ClearQueue() => Log("clearQueue");
    public IReadOnlyList<RemoteLibraryTrack> LibrarySearch(string text, int limit)
    {
        Log($"search={text},{limit}");
        return Library.Where(t => t.Title.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(limit).ToList();
    }
    public int EnqueueLibraryTrack(string trackId, bool playNext)
    {
        Log($"enqueue={trackId},{playNext}");
        return Library.Any(t => t.Id == trackId) ? NextEntryId : -1;
    }
    public RemoteStatus GetStatus() => Status;

    public event Action? Changed;
    public event Action<string>? Message;
    public void RaiseChanged() => Changed?.Invoke();
    public void RaiseMessage(string text) => Message?.Invoke(text);
}

/// <summary>A started <see cref="RemoteServer"/> on a free port (this computer only) and a client for it.</summary>
internal sealed class RemoteRig : IDisposable
{
    public readonly FakeHost Host;
    public readonly IRemoteHost Used;
    public readonly RemoteOptions Options = new() { Enabled = true, Port = 0, AllowLan = false, AccessKey = "TESTKEY7" };
    public readonly RemoteServer Server;
    public readonly HttpClient Http;

    public RemoteRig(IRemoteHost? host = null)
    {
        Host = new FakeHost();
        Used = host ?? Host;
        Server = new RemoteServer(Used, Options);
        Assert.True(Server.Start(), Server.LastError);
        Http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{Server.Port}"), Timeout = TimeSpan.FromSeconds(15) };
    }

    public string Key => Options.AccessKey;

    /// <summary>GET /api/<paramref name="path"/> with the key (null = no key).</summary>
    public async Task<(HttpStatusCode Status, JsonNode? Json)> Api(string path, string? key = "default")
    {
        key = key == "default" ? Key : key;
        string url = "/api/" + path;
        if (key != null) url += (path.Contains('?') ? "&" : "?") + "k=" + Uri.EscapeDataString(key);
        return await Read(await Http.GetAsync(url));
    }

    public async Task<(HttpStatusCode Status, JsonNode? Json)> Post(string path, string json)
    {
        var resp = await Http.PostAsync($"/api/{path}?k={Key}", new StringContent(json, Encoding.UTF8, "application/json"));
        return await Read(resp);
    }

    private static async Task<(HttpStatusCode, JsonNode?)> Read(HttpResponseMessage resp)
    {
        string body = await resp.Content.ReadAsStringAsync();
        return (resp.StatusCode, string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body));
    }

    public void Dispose() { Http.Dispose(); Server.Dispose(); }
}

public class RemoteServerTests
{
    [Fact]
    public void NewKey_is_eight_readable_characters_and_random()
    {
        var keys = Enumerable.Range(0, 50).Select(_ => RemoteServer.NewKey()).ToList();
        Assert.All(keys, k =>
        {
            Assert.Equal(8, k.Length);
            Assert.All(k, c => Assert.Contains(c, "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"));     // no 0 O 1 I L
        });
        Assert.True(keys.Distinct().Count() > 45);
        Assert.Equal(8, new RemoteOptions().AccessKey.Length);                            // options start with a key
    }

    [Fact]
    public async Task Api_needs_the_key()
    {
        using var rig = new RemoteRig();
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Api("status", key: null)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Api("status", key: "WRONG")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Api("status", key: "TESTKEY")).Status);      // a prefix is not the key
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Api("next", key: null)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Api("q/queue", key: null)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Api("events", key: null)).Status);
        Assert.Empty(rig.Host.Calls);                                                                     // nothing reached the player

        var ok = await rig.Api("status");
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.True((bool)ok.Json!["ok"]!);

        // the key may also come in the X-Key header
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/status");
        req.Headers.Add("X-Key", rig.Key);
        Assert.Equal(HttpStatusCode.OK, (await rig.Http.SendAsync(req)).StatusCode);
        var bad = new HttpRequestMessage(HttpMethod.Get, "/api/status");
        bad.Headers.Add("X-Key", "nope");
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Http.SendAsync(bad)).StatusCode);
    }

    [Fact]
    public async Task Too_many_wrong_keys_are_answered_with_429()
    {
        using var rig = new RemoteRig();
        HttpStatusCode last = 0;
        for (int i = 0; i < 40; i++) last = (await rig.Api("status", key: "GUESS" + i)).Status;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    [Fact]
    public async Task The_page_is_served_without_a_key_with_the_station_name_in_the_title()
    {
        using var rig = new RemoteRig();
        var html = await rig.Http.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, html.StatusCode);
        Assert.StartsWith("text/html", html.Content.Headers.ContentType!.ToString());
        string body = await html.Content.ReadAsStringAsync();
        Assert.Contains("<title>Radio Station Console (Test FM)</title>", body);
        Assert.DoesNotContain("{{TITLE}}", body);
        Assert.DoesNotContain("TESTKEY7", body);                       // the page holds no secrets

        rig.Host.StationName = "A <b>&\" FM";                           // the name is escaped into the page
        string escaped = await rig.Http.GetStringAsync("/phone/");
        Assert.Contains("Radio Station Console (A &lt;b&gt;&amp;&quot; FM)", escaped);
        Assert.DoesNotContain("<b>&", escaped);

        var js = await rig.Http.GetAsync("/app.js");
        Assert.Equal(HttpStatusCode.OK, js.StatusCode);
        string script = await js.Content.ReadAsStringAsync();
        Assert.Contains("X-Key", script);                              // the script sends the key it was opened with
        Assert.StartsWith("text/css", (await rig.Http.GetAsync("/app.css")).Content.Headers.ContentType!.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Http.GetAsync("/nothing-here")).StatusCode);
    }

    [Fact]
    public async Task Status_has_the_documented_shape()
    {
        using var rig = new RemoteRig();
        var (code, json) = await rig.Api("status");
        Assert.Equal(HttpStatusCode.OK, code);
        var s = json!;
        Assert.Equal("Test FM", (string)s["station"]!);
        Assert.Equal("Radio Station Console (Test FM)", (string)s["appName"]!);
        Assert.Equal("playing", (string)s["state"]!);
        Assert.True((bool)s["playing"]!);
        Assert.Equal("Hello", (string)s["title"]!);
        Assert.Equal("World", (string)s["artist"]!);
        Assert.Equal("World - Hello", (string)s["onAir"]!);
        Assert.Equal(12.3, (double)s["position"]!, 3);
        Assert.Equal(200, (double)s["duration"]!, 3);
        Assert.Equal(70, (int)s["volume"]!);
        Assert.True((bool)s["auto"]!);
        Assert.Equal("Auto: 3/10 queued", (string)s["autoStatus"]!);
        Assert.Equal(3, (int)s["queue"]!);
        Assert.Equal(4, (int)s["qv"]!);
        Assert.Equal(0, (int)s["index"]!);
        Assert.Equal("Artist B - Second", (string)s["next"]!);
        var next = s["nextItems"]!.AsArray();
        Assert.Equal(2, next.Count);
        Assert.Equal(12, (int)next[0]!["id"]!);
        Assert.Equal("Third", (string)next[1]!["title"]!);

        // stopped: nothing is "on air"
        rig.Host.Status = new RemoteStatus { State = "stopped", Volume = 0 };
        var stopped = (await rig.Api("status")).Json!;
        Assert.Equal("stopped", (string)stopped["state"]!);
        Assert.False((bool)stopped["playing"]!);
        Assert.Equal("", (string)stopped["onAir"]!);
        Assert.True((bool)stopped["muted"]!);
    }

    [Theory]
    [InlineData("playpause", "toggle")]
    [InlineData("play", "play")]
    [InlineData("pause", "pause")]
    [InlineData("next", "next")]
    [InlineData("prev", "prev")]
    [InlineData("stop", "stop")]
    [InlineData("fade", "fade")]
    [InlineData("shuffle", "shuffle")]
    [InlineData("volup", "volume=75")]
    [InlineData("voldown", "volume=65")]
    [InlineData("volup?value=40", "volume=100")]                  // clamped
    [InlineData("volume?value=42", "volume=42")]
    [InlineData("volume?v=300", "volume=100")]                    // BK's parameter name works too, and is clamped
    [InlineData("seek?value=12.5", "seek=12.5")]
    [InlineData("seekby?value=-10", "seek=2.34")]                 // the status position is 12.34
    [InlineData("jump?value=3", "jump=3")]
    public async Task Commands_reach_the_player(string url, string expected)
    {
        using var rig = new RemoteRig();
        var (code, json) = await rig.Api(url);
        Assert.Equal(HttpStatusCode.OK, code);
        Assert.True((bool)json!["ok"]!);
        Assert.Equal(url.Split('?')[0], (string)json["command"]!);
        Assert.Equal(expected, Assert.Single(rig.Host.Calls));
    }

    [Fact]
    public async Task Toggle_commands_flip_loop_auto_and_mute()
    {
        using var rig = new RemoteRig();
        await rig.Api("loop");
        Assert.True(rig.Host.Loop);
        await rig.Api("loop");
        Assert.False(rig.Host.Loop);

        await rig.Api("autoon");
        Assert.True(rig.Host.AutoMode);
        await rig.Api("autooff");
        Assert.False(rig.Host.AutoMode);
        await rig.Api("auto");
        Assert.True(rig.Host.AutoMode);

        await rig.Api("mute");
        Assert.Equal(0, rig.Host.Volume);
        await rig.Api("mute");
        Assert.Equal(70, rig.Host.Volume);                           // back to what it was
    }

    [Fact]
    public async Task Bad_commands_are_refused()
    {
        using var rig = new RemoteRig();
        var unknown = await rig.Api("selfdestruct");
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        Assert.Contains("playpause", unknown.Json!["commands"]!.AsArray().Select(c => (string)c!));

        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Api("volume")).Status);               // no value
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Api("volume?value=abc")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Api("jump?value=99")).Status);       // no such entry
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Api("q/playAt")).Status);             // no id
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Api("q/nothing")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Api("q/bad-name!")).Status);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await rig.Http.DeleteAsync($"/api/next?k={rig.Key}")).StatusCode);
        Assert.DoesNotContain("volume=", string.Join(",", rig.Host.Calls));
    }

    [Fact]
    public async Task Queue_and_library_requests()
    {
        using var rig = new RemoteRig();

        var q = (await rig.Api("q/queue")).Json!;
        Assert.True((bool)q["ok"]!);
        Assert.Equal(4, (int)q["version"]!);
        Assert.Equal(0, (int)q["current"]!);
        Assert.Equal(11, (int)q["currentId"]!);
        var items = q["items"]!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.True((bool)items[0]!["current"]!);
        Assert.Equal("Hello", (string)items[0]!["title"]!);
        Assert.Equal("10:30:05", (string)items[1]!["at"]!);

        // parameters may come as a query string, ?p=json or a JSON body
        Assert.True((bool)(await rig.Api("q/playAt?id=12")).Json!["ok"]!);
        Assert.True((bool)(await rig.Api("q/nextAt?p=" + Uri.EscapeDataString("{\"id\":13}"))).Json!["ok"]!);
        Assert.True((bool)(await rig.Post("q/removeAt", "{\"id\":14}")).Json!["ok"]!);
        Assert.True((bool)(await rig.Post("q/moveAt", "{\"id\":12,\"to\":\"top\"}")).Json!["ok"]!);
        Assert.True((bool)(await rig.Api("q/clearQueue")).Json!["ok"]!);
        Assert.Equal(new[] { "playEntry=12", "playEntryNext=13", "removeEntry=14", "moveEntry=12,top", "clearQueue" }, rig.Host.Calls);

        rig.Host.EntriesExist = false;
        var gone = (await rig.Api("q/playAt?id=1")).Json!;
        Assert.False((bool)gone["ok"]!);
        Assert.False(string.IsNullOrEmpty((string)gone["error"]!));
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Post("q/playAt", "[1,2]")).Status);   // parameters must be an object
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Post("q/playAt", "{oops")).Status);

        var found = (await rig.Api("q/search?q=song&limit=1")).Json!;
        Assert.Equal(1, (int)found["total"]!);
        Assert.True((bool)found["more"]!);                                                        // there is a second match beyond the limit
        var hit = found["items"]![0]!;
        Assert.Equal("Alpha Song", (string)hit["title"]!);
        Assert.Equal("C:\\music\\a.mp3", (string)hit["id"]!);
        Assert.Equal(201.5, (double)hit["dur"]!, 3);
        var both = (await rig.Api("q/search?q=SONG")).Json!;
        Assert.Equal(2, (int)both["total"]!);
        Assert.False((bool)both["more"]!);
        Assert.Equal(0, (int)(await rig.Api("q/search?q=%20")).Json!["total"]!);                 // blank search finds nothing

        rig.Host.EntriesExist = true;
        Assert.True((bool)(await rig.Post("q/add", "{\"id\":\"C:\\\\music\\\\b.mp3\",\"how\":\"next\"}")).Json!["ok"]!);
        Assert.False((bool)(await rig.Post("q/add", "{\"id\":\"C:\\\\nope.mp3\"}")).Json!["ok"]!);   // not in the library
        var played = (await rig.Post("q/add", "{\"id\":\"C:\\\\music\\\\a.mp3\",\"how\":\"play\"}")).Json!;
        Assert.True((bool)played["ok"]!);
        Assert.Equal(99, (int)played["id"]!);
        var calls = rig.Host.Calls;
        Assert.Contains("enqueue=C:\\music\\b.mp3,True", calls);
        Assert.Contains("enqueue=C:\\nope.mp3,False", calls);
        Assert.Contains("enqueue=C:\\music\\a.mp3,True", calls);                                  // "play" = queue next, then play it
        Assert.Equal("playEntry=99", calls[^1]);

        Assert.True((bool)(await rig.Api("q/auto?on=true")).Json!["ok"]!);
        Assert.True(rig.Host.AutoMode);
        var off = (await rig.Post("q/auto", "{\"on\":false}")).Json!;
        Assert.False(rig.Host.AutoMode);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Api("q/auto")).Status);
    }

    // ------------------------------------------------------------------ live events

    private static async Task<(string Name, string Data)> ReadEvent(StreamReader reader, CancellationToken ct)
    {
        string? name = null;
        var data = new StringBuilder();
        while (true)
        {
            string? line = await reader.ReadLineAsync(ct) ?? throw new EndOfStreamException("the event stream ended");
            if (line.Length == 0) { if (name != null) return (name, data.ToString()); continue; }
            if (line.StartsWith(':')) continue;
            if (line.StartsWith("event:")) name = line[6..].Trim();
            else if (line.StartsWith("data:")) data.Append(line[5..].Trim());
        }
    }

    [Fact]
    public async Task Events_stream_delivers_state_changes_and_toasts()
    {
        using var rig = new RemoteRig();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        // no key, no stream
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.Http.GetAsync("/api/events", HttpCompletionOption.ResponseHeadersRead)).StatusCode);

        using var resp = await rig.Http.GetAsync($"/api/events?k={rig.Key}", HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.StartsWith("text/event-stream", resp.Content.Headers.ContentType!.ToString());
        using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync(cts.Token));

        var first = await ReadEvent(reader, cts.Token);                    // the state at once
        Assert.Equal("state", first.Name);
        var s1 = JsonNode.Parse(first.Data)!;
        Assert.Equal("Hello", (string)s1["title"]!);
        Assert.Equal("playing", (string)s1["state"]!);

        // a change is pushed without waiting for the next second
        // (a repeat of an older state may arrive first: the loop that pushes changes has not sent anything yet)
        rig.Host.Status = rig.Host.Status with { Title = "Changed", State = "paused" };
        rig.Host.RaiseChanged();
        var s2 = await ReadUntil(reader, cts.Token, "state", j => (string)j["title"]! == "Changed");
        Assert.Equal("paused", (string)s2["state"]!);

        // messages from the player are shown as toasts
        rig.Host.RaiseMessage("Auto mode on");
        Assert.Equal("Auto mode on", (string)(await ReadUntil(reader, cts.Token, "toast", _ => true))["msg"]!);
        rig.Server.Toast("Direct toast");
        Assert.Equal("Direct toast", (string)(await ReadUntil(reader, cts.Token, "toast", _ => true))["msg"]!);

        // a running track moves on every second even when nothing calls NotifyChanged
        rig.Host.Status = rig.Host.Status with { State = "playing", Position = 50 };
        var tick = await ReadUntil(reader, cts.Token, "state", j => (double)j["position"]! == 50);
        Assert.Equal("playing", (string)tick["state"]!);
    }

    private static async Task<JsonNode> ReadUntil(StreamReader reader, CancellationToken ct, string eventName, Func<JsonNode, bool> match)
    {
        for (int i = 0; i < 10; i++)
        {
            var e = await ReadEvent(reader, ct);
            if (e.Name != eventName) continue;
            var json = JsonNode.Parse(e.Data)!;
            if (match(json)) return json;
        }
        throw new Xunit.Sdk.XunitException($"the expected '{eventName}' event did not arrive");
    }

    [Fact]
    public async Task Stopping_the_server_ends_open_event_streams()
    {
        using var rig = new RemoteRig();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var resp = await rig.Http.GetAsync($"/api/events?k={rig.Key}", HttpCompletionOption.ResponseHeadersRead, cts.Token);
        using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync(cts.Token));
        await ReadEvent(reader, cts.Token);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        rig.Server.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), "Stop() took " + watch.Elapsed);
        Assert.False(rig.Server.IsRunning);

        // the client sees the stream end (cleanly, or as a closed connection), it does not hang
        try { while (await reader.ReadLineAsync(cts.Token) != null) { } }
        catch (IOException) { }
        catch (HttpRequestException) { }
    }

    // ------------------------------------------------------------------ start / stop / errors

    [Fact]
    public void A_busy_port_is_reported_in_LastError_instead_of_throwing()
    {
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        try
        {
            int port = ((IPEndPoint)blocker.LocalEndpoint).Port;
            var options = new RemoteOptions { Enabled = true, Port = port, AllowLan = false, AccessKey = "KEYKEY22" };
            using var server = new RemoteServer(new FakeHost(), options);

            bool started = server.Start();                    // must not throw

            Assert.False(started);
            Assert.False(server.IsRunning);
            Assert.NotNull(server.LastError);
            Assert.Contains("in use", server.LastError);
            Assert.Contains(port.ToString(), server.LastError);

            // once the port is free again the same server starts, and the error is gone
            blocker.Stop();
            Assert.True(server.Start(), server.LastError);
            Assert.True(server.IsRunning);
            Assert.Null(server.LastError);
            Assert.Equal(port, server.Port);
        }
        finally { blocker.Stop(); }
    }

    [Fact]
    public async Task Start_stop_and_restart()
    {
        var host = new FakeHost();
        var options = new RemoteOptions { Enabled = false, Port = 0, AllowLan = false, AccessKey = "KEYKEY22" };
        using var server = new RemoteServer(host, options);
        Assert.False(server.IsRunning);

        Assert.False(server.Start());                          // disabled: nothing happens, and that is not an error
        Assert.False(server.IsRunning);
        Assert.Null(server.LastError);

        options.Enabled = true;
        Assert.True(server.Start());
        Assert.True(server.Start());                           // already running
        Assert.True(server.IsRunning);
        Assert.True(server.Port > 0);
        Assert.Equal($"http://127.0.0.1:{server.Port}/?k=KEYKEY22", server.LocalUrl);
        Assert.Empty(server.LanUrls);                          // not reachable from the network

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}") };
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/status?k=KEYKEY22")).StatusCode);

        options.AccessKey = "OTHER222";                        // a new key takes effect at once
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/status?k=KEYKEY22")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/status?k=OTHER222")).StatusCode);

        server.Stop();
        server.Stop();                                         // twice is fine
        Assert.False(server.IsRunning);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync("/api/status?k=OTHER222"));

        Assert.True(server.Restart());
        Assert.True(server.IsRunning);
    }

    [Fact]
    public void A_blank_key_or_bad_port_does_not_start()
    {
        using var noKey = new RemoteServer(new FakeHost(), new RemoteOptions { Enabled = true, Port = 0, AccessKey = " " });
        Assert.False(noKey.Start());
        Assert.Contains("key", noKey.LastError);

        using var badPort = new RemoteServer(new FakeHost(), new RemoteOptions { Enabled = true, Port = 70000 });
        Assert.False(badPort.Start());
        Assert.Contains("70000", badPort.LastError);
    }

    [Fact]
    public void Lan_urls_follow_AllowLan_and_the_adapters()
    {
        var adapters = new[]
        {
            new NetAdapterInfo("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", "172.28.80.1", true),
            new NetAdapterInfo("Wi-Fi", "Intel Wireless", "192.168.1.23", true, NetworkInterfaceType.Wireless80211, HasGateway: true),
        };
        // (not started: that would listen on every adapter and make Windows ask about its firewall)
        var options = new RemoteOptions { Enabled = true, Port = 9123, AllowLan = true, AccessKey = "KEYKEY22" };
        using var server = new RemoteServer(new FakeHost(), options, () => adapters);
        Assert.Equal(new[] { "http://192.168.1.23:9123/?k=KEYKEY22" }, server.LanUrls);
        Assert.Equal(server.LanUrls[0], server.BestUrl);

        options.AllowLan = false;
        Assert.Empty(server.LanUrls);
        Assert.Equal(server.LocalUrl, server.BestUrl);
    }

    // ------------------------------------------------------------------ LAN addresses

    private static NetAdapterInfo Nic(string name, string address, bool up = true, string desc = "", NetworkInterfaceType type = NetworkInterfaceType.Ethernet, bool gateway = false)
        => new(name, desc, address, up, type, gateway);

    [Fact]
    public void Lan_ranking_prefers_real_private_adapters()
    {
        var ranked = LanAddresses.Rank(new[]
        {
            Nic("Ethernet 2", "10.0.0.5"),
            Nic("Wi-Fi", "192.168.0.14", gateway: true, type: NetworkInterfaceType.Wireless80211),
            Nic("Corp LAN", "172.20.1.9"),
            Nic("Ethernet 3", "8.8.4.4"),
        });
        Assert.Equal(new[] { "192.168.0.14", "10.0.0.5", "172.20.1.9", "8.8.4.4" }, ranked.Select(r => r.Address));
        Assert.True(ranked.Zip(ranked.Skip(1)).All(p => p.First.Score >= p.Second.Score));
    }

    [Theory]
    [InlineData("vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", "172.24.48.1")]
    [InlineData("vEthernet (WSL)", "", "172.28.80.1")]
    [InlineData("VirtualBox Host-Only Network", "VirtualBox Host-Only Ethernet Adapter", "192.168.56.1")]
    [InlineData("VMware Network Adapter VMnet8", "VMware Virtual Ethernet Adapter for VMnet8", "192.168.17.1")]
    [InlineData("Ethernet 4", "Docker Desktop Ethernet", "192.168.65.1")]
    [InlineData("Loopback Pseudo-Interface 1", "Software Loopback Interface 1", "127.0.0.1")]
    [InlineData("Wi-Fi", "Intel", "169.254.12.7")]                      // link-local: not on a network
    [InlineData("Wi-Fi", "Intel", "127.0.0.1")]
    [InlineData("Wi-Fi", "Intel", "0.0.0.0")]
    [InlineData("Wi-Fi", "Intel", "not an address")]
    [InlineData("Wi-Fi", "Intel", "fe80::1")]                           // IPv4 only
    public void Lan_ranking_skips_virtual_loopback_and_link_local(string name, string description, string address)
    {
        Assert.Empty(LanAddresses.Rank(new[] { Nic(name, address, desc: description) }));
        Assert.Equal(-1, LanAddresses.Score(Nic(name, address, desc: description)));
    }

    [Fact]
    public void Lan_ranking_skips_adapters_that_are_down_or_loopback_type()
    {
        Assert.Empty(LanAddresses.Rank(new[]
        {
            Nic("Wi-Fi", "192.168.1.5", up: false),
            Nic("lo", "192.168.1.6", type: NetworkInterfaceType.Loopback),
            Nic("tunnel", "10.1.1.1", type: NetworkInterfaceType.Tunnel),
        }));
    }

    [Fact]
    public void Lan_ranking_puts_vpns_last_and_removes_duplicates()
    {
        var ranked = LanAddresses.Rank(new[]
        {
            Nic("ZeroTier One [abc]", "192.168.191.20", desc: "ZeroTier Virtual Port"),
            Nic("Tailscale", "100.101.102.103", desc: "Tailscale Tunnel"),
            Nic("Ethernet", "10.0.0.8"),
            Nic("Ethernet (again)", "10.0.0.8"),
        });
        Assert.Equal("10.0.0.8", ranked[0].Address);
        Assert.Equal(1, ranked.Count(r => r.Address == "10.0.0.8"));
        Assert.Equal(3, ranked.Count);                                  // VPNs stay available, as a last resort
        Assert.Equal(new[] { "Ethernet", }, ranked.Take(1).Select(r => r.Name));
    }

    [Fact]
    public void Lan_urls_carry_the_port_and_the_escaped_key()
    {
        var urls = LanAddresses.Urls(new[] { Nic("Wi-Fi", "192.168.1.9") }, 8765, "AB CD&1");
        Assert.Equal("http://192.168.1.9:8765/?k=AB%20CD%261", Assert.Single(urls));
        Assert.Empty(LanAddresses.Urls(Array.Empty<NetAdapterInfo>(), 8765, "K"));
    }

    [Fact]
    public void Discover_finds_adapters_without_throwing()
    {
        var found = LanAddresses.Discover();                            // whatever this machine has
        Assert.All(found, a => Assert.True(IPAddress.TryParse(a.Address, out _)));
        _ = LanAddresses.Rank(found);
    }

    // ------------------------------------------------------------------ QR

    [Fact]
    public void Qr_codes_are_made_as_png_and_svg()
    {
        const string url = "http://192.168.1.23:8765/?k=ABCD2345";
        var png = RemoteQr.QrPng(url);
        Assert.True(png.Length > 100);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png.Take(8).ToArray());

        string svg = RemoteQr.QrSvg(url);
        Assert.StartsWith("<svg", svg);
        Assert.EndsWith("</svg>", svg);
        Assert.Contains("viewBox=\"0 0 ", svg);
        Assert.Contains("<path", svg);

        Assert.NotEqual(png, RemoteQr.QrPng(url + "9"));                // different text, different picture
        Assert.NotEqual(svg, RemoteQr.QrSvg(url + "9"));
        Assert.Throws<ArgumentException>(() => RemoteQr.QrPng(""));
    }
}

/// <summary>The real adapter: <see cref="PlayerRemoteHost"/> on a real engine, playlist, library and auto runner (no sound card needed).</summary>
public class PlayerRemoteHostTests
{
    private sealed class Rig : IDisposable
    {
        public readonly TempDir Dir = new();
        public readonly PlayerEngine Engine = new() { CrossfadeSeconds = 4, MasterVolume = 0.8f };
        public readonly AppSettings Settings = new() { RepeatPlaylist = false, StationName = "Test FM", MasterVolume = 0.8 };
        public readonly SynchronizationContext Ui = new CountingContext();
        public PlaylistController Playlist = null!;
        public LibraryService Lib = null!;
        public AutoProgramRunner Auto = null!;
        public ProgramStore Program = null!;
        public DayLogStore Logs = null!;
        public PlayerRemoteHost Host = null!;
        public RemoteRig Remote = null!;
        public List<LibraryTrack> Tracks = null!;

        public static async Task<Rig> Create(int songs = 4)
        {
            var r = new Rig();
            var (lib, _, tracks) = await Fx.Library(r.Dir, songs, seconds: 180);
            r.Lib = lib;
            r.Tracks = tracks;
            r.Playlist = new PlaylistController(r.Engine, r.Settings, r.Ui);
            r.Program = new ProgramStore(r.Dir.File("program.json"));
            r.Logs = new DayLogStore(r.Dir.File("logs"));
            r.Auto = new AutoProgramRunner(r.Playlist, r.Engine, r.Program, r.Logs, lib, r.Ui);
            r.Host = new PlayerRemoteHost(r.Playlist, r.Engine, lib, r.Auto, r.Settings, r.Ui);
            r.Remote = new RemoteRig(r.Host);
            return r;
        }

        public int PostCount => ((CountingContext)Ui).Posts;

        public async Task<JsonNode> Status() => (await Remote.Api("status")).Json!;
        public async Task<JsonArray> QueueItems() => (await Remote.Api("q/queue")).Json!["items"]!.AsArray();
        public async Task<string[]> Titles() => (await QueueItems()).Select(i => (string)i!["title"]!).ToArray();
        public async Task<int> IdOf(string title) => (int)(await QueueItems()).First(i => (string)i!["title"]! == title)!["id"]!;

        public async Task AddAll()
        {
            foreach (var t in Tracks) Assert.True((bool)(await Remote.Api($"q/add?how=add&id={Uri.EscapeDataString(t.Path)}")).Json!["ok"]!);
        }

        public void Dispose()
        {
            Remote?.Dispose();
            Host?.Dispose();
            Engine.Dispose();
            Dir.Dispose();
        }
    }

    /// <summary>Runs posted work at once (like the test helper) and counts it, to prove that calls go through the UI context.</summary>
    private sealed class CountingContext : SynchronizationContext
    {
        public int Posts;
        public override void Post(SendOrPostCallback d, object? state) { Interlocked.Increment(ref Posts); d(state); }
        public override void Send(SendOrPostCallback d, object? state) { Interlocked.Increment(ref Posts); d(state); }
    }

    [Fact]
    public async Task Library_search_and_add_fill_the_queue()
    {
        using var rig = await Rig.Create(4);
        var found = (await rig.Remote.Api("q/search?q=Song%202")).Json!;
        Assert.Equal(1, (int)found["total"]!);
        var hit = found["items"]![0]!;
        Assert.Equal("Song 2", (string)hit["title"]!);
        Assert.Equal("Artist2", (string)hit["artist"]!);
        Assert.Equal(rig.Tracks[1].Path, (string)hit["id"]!);
        Assert.Equal(180, (double)hit["dur"]!, 1);
        Assert.Equal(4, (int)(await rig.Remote.Api("q/search?q=artist")).Json!["total"]!);       // matches the artist too
        Assert.Equal(0, (int)(await rig.Remote.Api("q/search?q=zzzz")).Json!["total"]!);

        await rig.AddAll();
        Assert.Equal(new[] { "Song 1", "Song 2", "Song 3", "Song 4" }, await rig.Titles());
        Assert.Equal(4, (int)(await rig.Status())["queue"]!);

        // only library tracks can be queued: not any file name a phone makes up
        var notThere = (await rig.Remote.Api("q/add?id=" + Uri.EscapeDataString(rig.Dir.File("evil.wav")))).Json!;
        Assert.False((bool)notThere["ok"]!);
        Assert.Equal(4, rig.Playlist.Items.Count);
    }

    [Fact]
    public async Task Transport_and_status_follow_the_real_player()
    {
        using var rig = await Rig.Create(4);
        var stopped = await rig.Status();
        Assert.Equal("stopped", (string)stopped["state"]!);
        Assert.Equal("Test FM", (string)stopped["station"]!);
        Assert.Equal(80, (int)stopped["volume"]!);
        Assert.False((bool)stopped["auto"]!);

        await rig.AddAll();
        await rig.Remote.Api("play");
        var s = await rig.Status();
        Assert.Equal("playing", (string)s["state"]!);
        Assert.Equal("Song 1", (string)s["title"]!);
        Assert.Equal("Artist1", (string)s["artist"]!);
        Assert.Equal("Artist1 - Song 1", (string)s["onAir"]!);
        Assert.Equal(180, (double)s["duration"]!, 1);
        Assert.Equal(0, (int)s["index"]!);
        Assert.Equal(new[] { "Song 2", "Song 3", "Song 4" }, s["nextItems"]!.AsArray().Select(i => (string)i!["title"]!));
        Assert.Equal("Artist2 - Song 2", (string)s["next"]!);

        await rig.Remote.Api("pause");
        Assert.Equal("paused", (string)(await rig.Status())["state"]!);
        await rig.Remote.Api("playpause");                              // resumes
        Assert.Equal("playing", (string)(await rig.Status())["state"]!);

        await rig.Remote.Api("next");
        var second = await rig.Status();
        Assert.Equal("Song 2", (string)second["title"]!);
        Assert.Equal(1, (int)second["index"]!);

        await rig.Remote.Api("jump?value=3");
        Assert.Equal("Song 4", (string)(await rig.Status())["title"]!);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Remote.Api("jump?value=9")).Status);

        await rig.Remote.Api("seek?value=60");
        Assert.InRange(rig.Engine.Current!.Position.TotalSeconds, 59.9, 60.1);

        await rig.Remote.Api("volume?value=40");
        Assert.Equal(0.4, (double)rig.Engine.MasterVolume, 3);
        Assert.Equal(0.4, rig.Settings.MasterVolume, 3);
        Assert.Equal(40, (int)(await rig.Status())["volume"]!);

        // locked with the padlock beside the speaker: the phone cannot change or mute it
        var gate = new OperatorLock(rig.Settings);
        gate.SetPin("4321", DateTime.Now);
        gate.LockVolume();
        foreach (var cmd in new[] { "volume?value=90", "volup", "voldown", "mute" })
            Assert.Equal(HttpStatusCode.BadRequest, (await rig.Remote.Api(cmd)).Status);
        rig.Host.Volume = 90;
        Assert.Equal(0.4, (double)rig.Engine.MasterVolume, 3);
        Assert.True((bool)(await rig.Status())["volumeLocked"]!);
        gate.TryVolumePin("4321", DateTime.Now);
        Assert.Equal(HttpStatusCode.OK, (await rig.Remote.Api("volume?value=40")).Status);

        await rig.Remote.Api("loop");
        Assert.True(rig.Settings.RepeatPlaylist);
        Assert.True((bool)(await rig.Status())["loop"]!);

        await rig.Remote.Api("stop");
        var end = await rig.Status();
        Assert.Equal("stopped", (string)end["state"]!);
        Assert.Equal("", (string)end["title"]!);
        Assert.True(rig.PostCount > 10);                                // everything went through the UI context
    }

    [Fact]
    public async Task Queue_editing_keeps_the_track_on_air_in_place()
    {
        using var rig = await Rig.Create(4);
        await rig.AddAll();
        await rig.Remote.Api("jump?value=1");                           // Song 2 on air: [1, *2*, 3, 4]
        int id1 = await rig.IdOf("Song 1"), id2 = await rig.IdOf("Song 2"), id3 = await rig.IdOf("Song 3"), id4 = await rig.IdOf("Song 4");
        Assert.Equal(id2, (int)(await rig.Remote.Api("q/queue")).Json!["currentId"]!);
        Assert.Equal(id2, (int)(await rig.Status())["currentId"]!);

        Assert.True((bool)(await rig.Remote.Api($"q/nextAt?id={id4}")).Json!["ok"]!);
        Assert.Equal(new[] { "Song 1", "Song 2", "Song 4", "Song 3" }, await rig.Titles());
        Assert.Equal("Artist4 - Song 4", (string)(await rig.Status())["next"]!);

        await rig.Remote.Api($"q/moveAt?id={id3}&to=up");                // back above Song 4
        Assert.Equal(new[] { "Song 1", "Song 2", "Song 3", "Song 4" }, await rig.Titles());
        await rig.Remote.Api($"q/moveAt?id={id3}&to=up");                // cannot jump over the track on air
        Assert.Equal(new[] { "Song 1", "Song 2", "Song 3", "Song 4" }, await rig.Titles());
        await rig.Remote.Api($"q/moveAt?id={id3}&to=bottom");
        Assert.Equal(new[] { "Song 1", "Song 2", "Song 4", "Song 3" }, await rig.Titles());
        await rig.Remote.Api($"q/moveAt?id={id3}&to=top");
        Assert.Equal(new[] { "Song 1", "Song 2", "Song 3", "Song 4" }, await rig.Titles());
        Assert.False((bool)(await rig.Remote.Api($"q/moveAt?id={id2}&to=down")).Json!["ok"]!);       // the one on air does not move
        Assert.False((bool)(await rig.Remote.Api($"q/moveAt?id={id3}&to=sideways")).Json!["ok"]!);

        Assert.False((bool)(await rig.Remote.Api($"q/removeAt?id={id2}")).Json!["ok"]!);             // not the one on air
        Assert.True((bool)(await rig.Remote.Api($"q/removeAt?id={id4}")).Json!["ok"]!);
        Assert.Equal(new[] { "Song 1", "Song 2", "Song 3" }, await rig.Titles());
        Assert.False((bool)(await rig.Remote.Api($"q/removeAt?id={id4}")).Json!["ok"]!);             // already gone

        Assert.True((bool)(await rig.Remote.Api($"q/playAt?id={id1}")).Json!["ok"]!);
        Assert.Equal("Song 1", (string)(await rig.Status())["title"]!);

        await rig.Remote.Api("q/clearQueue");
        Assert.Equal(new[] { "Song 1" }, await rig.Titles());           // only what is on air stays
        Assert.Equal("playing", (string)(await rig.Status())["state"]!);
    }

    [Fact]
    public async Task Add_next_puts_the_track_right_behind_the_one_on_air()
    {
        using var rig = await Rig.Create(4);
        var t = rig.Tracks;
        string Add(int i, string how) => $"q/add?how={how}&id={Uri.EscapeDataString(t[i].Path)}";

        // nothing on air: "next" goes in front of the first track that has not played
        await rig.Remote.Api(Add(0, "add"));
        await rig.Remote.Api(Add(1, "add"));
        await rig.Remote.Api(Add(2, "next"));
        Assert.Equal(new[] { "Song 3", "Song 1", "Song 2" }, await rig.Titles());

        await rig.Remote.Api("play");                                    // Song 3 on air
        await rig.Remote.Api(Add(3, "next"));
        Assert.Equal(new[] { "Song 3", "Song 4", "Song 1", "Song 2" }, await rig.Titles());

        var played = (await rig.Remote.Api(Add(1, "play"))).Json!;       // queue next, then play it now
        Assert.True((bool)played["ok"]!);
        Assert.Equal("Song 2", (string)(await rig.Status())["title"]!);
        Assert.Equal(5, (await rig.QueueItems()).Count);
    }

    [Fact]
    public async Task Stop_switches_auto_mode_off_like_the_stop_button()
    {
        using var rig = await Rig.Create(6);
        var now = DateTime.Now;
        var songs = rig.Tracks.Select(x => x.Path).ToArray();
        var log = new DayLog { Date = now.Date, CreatedAt = now };
        var start = now.AddSeconds(-30);
        for (int i = 0; i < songs.Length; i++)
        {
            log.Entries.Add(new LogEntry { Seq = i + 1, PlannedStart = start, Hour = start.Hour, Path = songs[i], Title = $"Song {i + 1}", Artist = $"Artist{i + 1}", DurationSeconds = 180 });
            start = start.AddSeconds(176);
        }
        rig.Logs.Save(log);

        var messages = new List<string>();
        rig.Host.Message += messages.Add;
        var changes = new List<bool>();
        rig.Host.AutoModeChanged += changes.Add;

        var on = (await rig.Remote.Api("q/auto?on=true")).Json!;
        Assert.True((bool)on["auto"]!);
        Assert.True(rig.Auto.Enabled);
        Assert.Contains("Auto mode on", messages);                       // the runner's messages become toasts
        var s = await rig.Status();
        Assert.True((bool)s["auto"]!);
        Assert.Contains("Auto", (string)s["autoStatus"]!);
        Assert.True(rig.Playlist.Items.Count > 0);

        await rig.Remote.Api("stop");
        Assert.False(rig.Auto.Enabled);
        Assert.False((bool)(await rig.Status())["auto"]!);
        Assert.Equal(new[] { true, false }, changes);
        Assert.Contains("Auto mode off", messages);

        // with the option off, stopping leaves auto mode alone
        rig.Host.StopDisablesAuto = false;
        await rig.Remote.Api("autoon");
        await rig.Remote.Api("fade");
        Assert.True(rig.Auto.Enabled);
        Assert.Equal("stopped", (string)(await rig.Status())["state"]!);
    }

    [Fact]
    public async Task Fade_stops_the_track_and_volume_changes_are_announced()
    {
        using var rig = await Rig.Create(2);
        await rig.AddAll();
        await rig.Remote.Api("play");
        var volumes = new List<int>();
        rig.Host.VolumeChanged += volumes.Add;
        var loops = new List<bool>();
        rig.Host.LoopChanged += loops.Add;

        await rig.Remote.Api("volup");
        await rig.Remote.Api("mute");
        await rig.Remote.Api("mute");
        await rig.Remote.Api("loop");
        Assert.Equal(new[] { 85, 0, 85 }, volumes);
        Assert.Equal(new[] { true }, loops);

        await rig.Remote.Api("fade");
        Assert.Equal("stopped", (string)(await rig.Status())["state"]!);
        Assert.Null(rig.Engine.Current);
    }

    [Fact]
    public void Calls_that_cannot_reach_the_ui_thread_time_out_instead_of_hanging()
    {
        using var dir = new TempDir();
        using var engine = new PlayerEngine();
        var settings = new AppSettings();
        var inline = new InlineSyncContext();
        var playlist = new PlaylistController(engine, settings, inline);
        var lib = new LibraryService(dir.File("lib.db"));
        var auto = new AutoProgramRunner(playlist, engine, new ProgramStore(dir.File("p.json")), new DayLogStore(dir.File("logs")), lib, inline);
        using var host = new PlayerRemoteHost(playlist, engine, lib, auto, settings, new BlackHoleContext()) { UiTimeout = TimeSpan.FromMilliseconds(200) };

        Assert.Throws<TimeoutException>(() => host.GetStatus());
        Assert.Throws<TimeoutException>(() => host.Next());
    }

    private sealed class BlackHoleContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { /* the UI thread is busy forever */ }
    }
}
