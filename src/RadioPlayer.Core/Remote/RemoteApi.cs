// Radio Player remote control: the HTTP API served by RemoteServer (Kestrel). The protocol follows BK Audio Player's remote.js
// (GET /api/<cmd>, /api/status, /api/events as Server-Sent Events, /api/q/<name> requests), adapted to this app.
//
// Authentication: every /api request needs the access key, as ?k=KEY or the X-Key header (compared in constant time).
//   Missing / wrong key -> 401 {"ok":false,"error":"wrong key"}. After 30 wrong keys in a minute an address gets 429.
//   The phone page itself is served without a key (it holds no secrets); its script sends the key it was opened with.
//
// Phone page (no key needed):
//   GET /  (also /remote, /phone, /phone/)     the page          GET /app.js, /app.css      its script and style
//
// Simple commands: GET /api/<cmd>  ->  {"ok":true,"command":"<cmd>"}   (unknown command -> 404 with the list)
//   playpause  play  pause  next  prev  stop  fade       transport (stop and fade also switch auto mode off, like the Stop button)
//   volup  voldown [value=step, default 5]                 volume +/- (0-100)
//   mute                                                   toggles (volume 0 <-> the volume before)
//   shuffle                                                shuffles the entries that have not played yet
//   loop                                                   toggles "start again at the end of the playlist"
//   auto  autoon  autooff                                  toggles / sets auto mode
//   volume  value=0-100                                    sets the volume          (aliases for the parameter: v)
//   seek    value=SECONDS                                  position in the track on air (aliases: s)
//   seekby  value=+-SECONDS                                e.g. -10 = ten seconds back
//   jump    value=INDEX                                    plays the playlist entry at this 0-based position (aliases: index, i)
//
// GET /api/status -> {"ok":true, name, station, appName, state:"playing|paused|stopped", playing, title, artist, album,
//   onAir ("Artist - Title" on air, "" when stopped), position, duration (seconds), volume (0-100), muted, volumeLocked, loop, auto,
//   autoStatus, queue (number of entries), qv (queue version: changes when the list changes), index (of the track on air,
//   -1 = none), currentId, next ("Artist - Title" of the next track), nextItems:[{id,title,artist,name,dur,at}] (up to 5)}
//   name / station = the station name; appName = "Radio Station Console (<station name>)".
//
// GET /api/events -> text/event-stream. Sends "retry: 2000", then
//   event: state   data: <the status JSON above>   at once, whenever it changes and every second while playing
//   event: toast   data: {"msg":"..."}              messages from the player ("Auto mode on", "Cannot play ...")
//   a ": ping" comment every 15 s. A phone sends ?k= because EventSource cannot set headers.
//
// GET or POST /api/q/<name> -> JSON {"ok":true,...} or {"ok":false,"error":"..."}.
//   Parameters: the query string, or ?p=<json object>, or (POST) a JSON object body; all of them as plain values.
//   queue                      -> {version, current (index, -1 none), currentId, items:[{id, name, title, artist, album, sub, dur,
//                                  current, played, missing, at ("HH:mm:ss" estimated start, when known)}]}
//   playAt    id               play that entry now
//   nextAt    id               move that entry to play right after the track on air
//   removeAt  id               remove an entry (not the one on air)
//   moveAt    id, to           to = up | down | top (first upcoming slot) | bottom
//   clearQueue                 remove everything except the track on air
//   search    q, limit         -> {total, more, items:[{id, name, title, artist, album, genre, category, kind, dur, enabled, sub}]}
//                                  (library tracks; blank q gives none; limit default 50, at most 200)
//   add       id, how          put a library track (id from search) into the playlist: how = add (end, default) | next | play
//   auto      on               switch auto mode on / off ("on": true | false) -> {auto, autoStatus}
//   youtube   text, mode, where  YouTube links pasted on the phone (videos, Shorts, playlists, a channel's live page):
//                                  mode = play (default) | download, where = end (default) | next -> {msg}; how it went comes as a message
// Not implemented (BK has them, this app does not): folders / browse, playlists, pre-listen, sound card, sleep timer.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Remote;

internal sealed class RemoteApi
{
    public static readonly string[] Commands =
    {
        "playpause", "play", "pause", "next", "prev", "stop", "fade", "volup", "voldown", "mute", "shuffle", "loop",
        "auto", "autoon", "autooff", "volume", "seek", "seekby", "jump",
    };

    private const int MaxFailures = 30;
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(1);

    private readonly IRemoteHost _host;
    private readonly Func<string> _key;
    private readonly RemoteEventHub _hub;
    private readonly Action _changed;
    private readonly CancellationToken _stopping;
    private readonly Dictionary<string, Func<Args, JsonNode>> _queries;
    private readonly Dictionary<string, (string File, string Type)> _files = new(StringComparer.OrdinalIgnoreCase)
    {
        ["/app.js"] = ("app.js", "text/javascript; charset=utf-8"),
        ["/app.css"] = ("app.css", "text/css; charset=utf-8"),
        // the app's logo: the page's icon, the phone's home-screen icon, and the picture beside the title
        ["/icon-64.png"] = ("icon-64.png", "image/png"),
        ["/icon-180.png"] = ("icon-180.png", "image/png"),
        ["/icon-192.png"] = ("icon-192.png", "image/png"),
        ["/favicon.ico"] = ("icon-64.png", "image/png"),
    };
    private readonly object _failLock = new();
    private readonly Dictionary<string, (int Count, DateTime Since)> _failures = new();
    private int _volumeBeforeMute = 80;

    public RemoteApi(IRemoteHost host, Func<string> key, RemoteEventHub hub, Action changed, CancellationToken stopping)
    {
        _host = host;
        _key = key;
        _hub = hub;
        _changed = changed;
        _stopping = stopping;
        _queries = new(StringComparer.OrdinalIgnoreCase)
        {
            ["queue"] = _ => QueueJson(),
            ["playAt"] = a => Done(_host.PlayEntry(RequireInt(a, "id")), "That song is no longer in the queue"),
            ["nextAt"] = a => Done(_host.PlayEntryNext(RequireInt(a, "id")), "That song is no longer in the queue", "Will play next"),
            ["removeAt"] = a => Done(_host.RemoveEntry(RequireInt(a, "id")), "Cannot remove that song (it is on air or already gone)", "Removed from the queue"),
            ["moveAt"] = a => Done(_host.MoveEntry(RequireInt(a, "id"), a.Str("to") ?? throw new ArgumentException("missing 'to'")), "Cannot move that song"),
            ["clearQueue"] = _ => { _host.ClearQueue(); return Ok("Queue cleared"); },
            ["search"] = Search,
            ["add"] = Add,
            ["youtube"] = a =>
            {
                string text = a.Str("text") ?? "";
                if (text.Trim().Length == 0) return Error("Paste a YouTube link first");
                if (text.Length > 20_000) throw new ArgumentException("too much text");
                string mode = (a.Str("mode") ?? "play").ToLowerInvariant() == "download" ? "download" : "play";
                string where = (a.Str("where") ?? "end").ToLowerInvariant() == "next" ? "next" : "end";
                var (ok, msg) = _host.AddYouTube(text, mode, where);
                return ok ? Ok(msg) : Error(msg);
            },
            ["auto"] = a =>
            {
                _host.AutoMode = a.Bool("on", "value") ?? throw new ArgumentException("missing 'on'");
                var s = _host.GetStatus();
                return new JsonObject { ["ok"] = true, ["auto"] = s.AutoMode, ["autoStatus"] = s.AutoStatus };
            },
        };
    }

    // ------------------------------------------------------------------ entry point

    public async Task HandleAsync(HttpContext ctx)
    {
        string path = ctx.Request.Path.Value ?? "/";
        try
        {
            if (path is "/" or "/remote" or "/phone" or "/phone/")
            {
                await WriteIndexAsync(ctx);
                return;
            }
            if (_files.TryGetValue(path, out var file))
            {
                var bytes = RemoteResources.Get(file.File);
                if (bytes == null) { await Text(ctx, 404, "missing", "text/plain"); return; }
                SetCommonHeaders(ctx, file.Type);
                await ctx.Response.Body.WriteAsync(bytes, ctx.RequestAborted);
                return;
            }
            if (path == "/api" || path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                await HandleApiAsync(ctx, path);
                return;
            }
            await Json(ctx, 404, Error("not found"));
        }
        catch (OperationCanceledException) { /* the phone went away, or the server is stopping */ }
        catch (Exception ex) when (!ctx.Response.HasStarted)
        {
            await Json(ctx, ex is ArgumentException or JsonException or FormatException ? 400 : 500, Error(ex is JsonException ? "bad request" : ex.Message));
        }
    }

    private async Task HandleApiAsync(HttpContext ctx, string path)
    {
        if (ctx.Request.Method is not ("GET" or "POST" or "HEAD"))
        {
            await Json(ctx, 405, Error("method not allowed"));
            return;
        }
        string who = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
        if (IsBlocked(who)) { await Json(ctx, 429, Error("too many wrong keys, wait a minute")); return; }
        if (!Authorized(ctx)) { NoteFailure(who); await Json(ctx, 401, Error("wrong key")); return; }

        string rest = path.Length > 5 ? path[5..] : "";            // after "/api/"
        if (rest == "status") { await Json(ctx, 200, StatusObject()); return; }
        if (rest == "events") { await EventsAsync(ctx); return; }
        if (rest.StartsWith("q/", StringComparison.OrdinalIgnoreCase))
        {
            string name = rest[2..];
            if (name.Length is 0 or > 30 || !name.All(char.IsAsciiLetter)) { await Json(ctx, 400, Error("bad request")); return; }
            if (!_queries.TryGetValue(name, out var handler)) { await Json(ctx, 404, Error("unknown request")); return; }
            var args = await Args.ReadAsync(ctx);
            JsonNode result;
            try { result = handler(args); }
            catch (ArgumentException ex) { await Json(ctx, 400, Error(ex.Message)); return; }
            if (!name.Equals("queue", StringComparison.OrdinalIgnoreCase) && !name.Equals("search", StringComparison.OrdinalIgnoreCase)) _changed();
            await Json(ctx, 200, result);
            return;
        }

        string cmd = rest.ToLowerInvariant();
        if (Array.IndexOf(Commands, cmd) < 0)
        {
            var err = Error("unknown command");
            err["commands"] = new JsonArray(Commands.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray());
            await Json(ctx, 404, err);
            return;
        }
        var cmdArgs = await Args.ReadAsync(ctx);
        try { RunCommand(cmd, cmdArgs); }
        catch (ArgumentException ex) { await Json(ctx, 400, Error(ex.Message)); return; }
        _changed();
        await Json(ctx, 200, new JsonObject { ["ok"] = true, ["command"] = cmd });
    }

    // ------------------------------------------------------------------ simple commands

    private void RunCommand(string cmd, Args a)
    {
        if (cmd is "volup" or "voldown" or "volume" or "mute" && _host.VolumeLocked)
            throw new ArgumentException("The volume is locked on the player");
        switch (cmd)
        {
            case "playpause": _host.Toggle(); break;
            case "play": _host.Play(); break;
            case "pause": _host.Pause(); break;
            case "next": _host.Next(); break;
            case "prev": _host.Previous(); break;
            case "stop": _host.Stop(); break;
            case "fade": _host.Fade(); break;
            case "volup": _host.Volume = Math.Clamp(_host.Volume + (int)Math.Round(a.Dbl("value", "v") ?? 5), 0, 100); break;
            case "voldown": _host.Volume = Math.Clamp(_host.Volume - (int)Math.Round(a.Dbl("value", "v") ?? 5), 0, 100); break;
            case "volume": _host.Volume = Math.Clamp((int)Math.Round(Need(a, "value", "v")), 0, 100); break;
            case "mute":
                int v = _host.Volume;
                if (v > 0) { _volumeBeforeMute = v; _host.Volume = 0; }
                else _host.Volume = Math.Clamp(_volumeBeforeMute, 1, 100);
                break;
            case "shuffle": _host.Shuffle(); break;
            case "loop": _host.Loop = !_host.Loop; break;
            case "auto": _host.AutoMode = !_host.AutoMode; break;
            case "autoon": _host.AutoMode = true; break;
            case "autooff": _host.AutoMode = false; break;
            case "seek": _host.Seek(Math.Max(0, Need(a, "value", "s"))); break;
            case "seekby":
                var s = _host.GetStatus();
                double to = s.Position + Need(a, "value", "s");
                _host.Seek(Math.Clamp(to, 0, s.Duration > 0 ? s.Duration : Math.Max(0, to)));
                break;
            case "jump":
                int index = (int)Math.Round(Need(a, "value", "index", "i"));
                if (!_host.Jump(index)) throw new ArgumentException("There is no entry at that position");
                break;
        }
    }

    private static double Need(Args a, params string[] names)
        => a.Dbl(names) ?? throw new ArgumentException($"missing '{names[0]}'");

    private static int RequireInt(Args a, string name)
        => a.Int(name) ?? throw new ArgumentException($"missing '{name}'");

    // ------------------------------------------------------------------ /api/q/<name>

    private JsonNode QueueJson()
    {
        var q = _host.GetQueue();
        return new JsonObject
        {
            ["ok"] = true,
            ["version"] = q.Version,
            ["current"] = q.CurrentIndex,
            ["currentId"] = q.CurrentId,
            ["items"] = new JsonArray(q.Items.Select(i => (JsonNode?)QueueItem(i)).ToArray()),
        };
    }

    private JsonNode Search(Args a)
    {
        string text = (a.Str("q", "text") ?? "").Trim();
        int limit = Math.Clamp(a.Int("limit") ?? 50, 1, 200);
        var found = text.Length == 0 ? Array.Empty<RemoteLibraryTrack>() : _host.LibrarySearch(text, limit + 1);
        bool more = found.Count > limit;
        var items = found.Take(limit).Select(t => (JsonNode?)new JsonObject
        {
            ["id"] = t.Id,
            ["name"] = t.Title,
            ["title"] = t.Title,
            ["artist"] = t.Artist,
            ["album"] = t.Album,
            ["genre"] = t.Genre,
            ["category"] = t.Category,
            ["kind"] = t.Kind,
            ["sub"] = t.Artist,
            ["dur"] = Math.Round(t.Duration, 1),
            ["enabled"] = t.Enabled,
        }).ToArray();
        return new JsonObject { ["ok"] = true, ["total"] = items.Length, ["more"] = more, ["items"] = new JsonArray(items) };
    }

    private JsonNode Add(Args a)
    {
        string id = a.Str("id", "path") ?? throw new ArgumentException("missing 'id'");
        string how = (a.Str("how") ?? "add").ToLowerInvariant();
        if (how is not ("add" or "next" or "play")) throw new ArgumentException("how must be add, next or play");
        int entry = _host.EnqueueLibraryTrack(id, how != "add");
        if (entry < 0) return Error("That song is not in the library");
        if (how == "play" && !_host.PlayEntry(entry)) return Error("Could not play that song");
        return Ok(how == "play" ? "Playing now" : how == "next" ? "Will play next" : "Added to the queue", ("id", entry));
    }

    private static JsonObject Ok(string? msg = null, params (string Name, JsonNode? Value)[] extra)
    {
        var o = new JsonObject { ["ok"] = true };
        if (msg != null) o["msg"] = msg;
        foreach (var (n, v) in extra) o[n] = v;
        return o;
    }

    private static JsonNode Done(bool ok, string error, string? msg = null) => ok ? Ok(msg) : Error(error);

    private static JsonObject Error(string message) => new() { ["ok"] = false, ["error"] = message };

    private static JsonObject QueueItem(RemoteQueueItem i) => new()
    {
        ["id"] = i.Id,
        ["name"] = i.Title,
        ["title"] = i.Title,
        ["artist"] = i.Artist,
        ["album"] = i.Album,
        ["sub"] = i.Artist,
        ["dur"] = Math.Round(i.Duration, 1),
        ["current"] = i.IsCurrent,
        ["played"] = i.IsPlayed,
        ["missing"] = i.IsMissing,
        ["at"] = i.Start?.ToString("HH:mm:ss"),
    };

    // ------------------------------------------------------------------ status

    public string AppTitle()
    {
        string station = (_host.StationName ?? "").Trim();
        return station.Length == 0 ? AppSettings.AppName : $"{AppSettings.AppName} ({station})";
    }

    public JsonObject StatusObject()
    {
        var s = _host.GetStatus();
        string station = (_host.StationName ?? "").Trim();
        string onAir = s.State == "stopped" || s.Title.Length == 0 ? "" : (s.Artist.Length == 0 ? s.Title : $"{s.Artist} - {s.Title}");
        var next = s.Next.Count > 0 ? s.Next[0] : null;
        return new JsonObject
        {
            ["ok"] = true,
            ["name"] = station,
            ["station"] = station,
            ["appName"] = AppTitle(),
            ["state"] = s.State,
            ["playing"] = s.State == "playing",
            ["title"] = s.Title,
            ["artist"] = s.Artist,
            ["album"] = s.Album,
            ["onAir"] = onAir,
            ["position"] = Math.Round(s.Position, 1),
            ["duration"] = Math.Round(s.Duration, 1),
            ["volume"] = s.Volume,
            ["muted"] = s.Volume == 0,
            ["volumeLocked"] = s.VolumeLocked,
            ["loop"] = s.Loop,
            ["auto"] = s.AutoMode,
            ["autoStatus"] = s.AutoStatus,
            ["queue"] = s.QueueCount,
            ["qv"] = s.QueueVersion,
            ["index"] = s.CurrentIndex,
            ["currentId"] = s.CurrentId,
            ["next"] = next?.Display ?? "",
            ["nextItems"] = new JsonArray(s.Next.Take(5).Select(i => (JsonNode?)QueueItem(i)).ToArray()),
        };
    }

    public string StatusJson() => StatusObject().ToJsonString();

    // ------------------------------------------------------------------ live events (SSE)

    private async Task EventsAsync(HttpContext ctx)
    {
        var res = ctx.Response;
        res.StatusCode = 200;
        res.Headers.ContentType = "text/event-stream; charset=utf-8";
        res.Headers.CacheControl = "no-store";
        res.Headers["X-Accel-Buffering"] = "no";
        res.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        using var link = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, _stopping);
        var ct = link.Token;
        using var sub = _hub.Subscribe();
        try
        {
            await WriteAsync(res, "retry: 2000\n\n" + RemoteEventHub.Frame("state", StatusJson()), ct);
            while (!ct.IsCancellationRequested)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    if (!await sub.Reader.WaitToReadAsync(wait.Token)) break;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    await WriteAsync(res, ": ping\n\n", ct);            // keeps proxies and phones from dropping an idle connection
                    continue;
                }
                var batch = new StringBuilder();
                while (sub.Reader.TryRead(out var frame)) batch.Append(frame);
                if (batch.Length > 0) await WriteAsync(res, batch.ToString(), ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
    }

    private static async Task WriteAsync(HttpResponse res, string text, CancellationToken ct)
    {
        await res.WriteAsync(text, Encoding.UTF8, ct);
        await res.Body.FlushAsync(ct);
    }

    // ------------------------------------------------------------------ the page

    private async Task WriteIndexAsync(HttpContext ctx)
    {
        string? html = RemoteResources.GetText("index.html");
        if (html == null) { await Text(ctx, 500, "remote page missing", "text/plain"); return; }
        html = html.Replace("{{TITLE}}", System.Net.WebUtility.HtmlEncode(AppTitle()));
        SetCommonHeaders(ctx, "text/html; charset=utf-8");
        ctx.Response.Headers["Content-Security-Policy"] =
            "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        await ctx.Response.WriteAsync(html, Encoding.UTF8, ctx.RequestAborted);
    }

    // ------------------------------------------------------------------ auth

    private bool Authorized(HttpContext ctx)
    {
        string key = _key();
        if (string.IsNullOrEmpty(key)) return false;
        string? q = ctx.Request.Query["k"].FirstOrDefault();
        string? h = ctx.Request.Headers["X-Key"].FirstOrDefault();
        bool a = KeyEquals(q, key);
        bool b = KeyEquals(h, key);                // both are always evaluated: no early exit to time
        return a | b;
    }

    /// <summary>Constant-time comparison (hashing first makes the lengths equal, so the length does not leak either).</summary>
    internal static bool KeyEquals(string? given, string expected)
    {
        if (string.IsNullOrEmpty(given)) return false;
        var x = SHA256.HashData(Encoding.UTF8.GetBytes(given));
        var y = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(x, y);
    }

    private bool IsBlocked(string who)
    {
        lock (_failLock)
        {
            if (!_failures.TryGetValue(who, out var f)) return false;
            if (DateTime.UtcNow - f.Since > FailureWindow) { _failures.Remove(who); return false; }
            return f.Count >= MaxFailures;
        }
    }

    private void NoteFailure(string who)
    {
        lock (_failLock)
        {
            var now = DateTime.UtcNow;
            if (_failures.Count > 1000) foreach (var k in _failures.Where(p => now - p.Value.Since > FailureWindow).Select(p => p.Key).ToList()) _failures.Remove(k);
            _failures[who] = _failures.TryGetValue(who, out var f) && now - f.Since <= FailureWindow ? (f.Count + 1, f.Since) : (1, now);
        }
    }

    // ------------------------------------------------------------------ responses

    private static void SetCommonHeaders(HttpContext ctx, string type)
    {
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = type;
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    }

    private static async Task Json(HttpContext ctx, int status, JsonNode node)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        if (ctx.Request.Method == "HEAD") return;
        await ctx.Response.WriteAsync(node.ToJsonString(), Encoding.UTF8, ctx.RequestAborted);
    }

    private static async Task Text(HttpContext ctx, int status, string body, string type)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = type;
        await ctx.Response.WriteAsync(body, Encoding.UTF8, ctx.RequestAborted);
    }

    // ------------------------------------------------------------------ request parameters

    /// <summary>The parameters of a request as plain text values: the query string, ?p=json, or a JSON body.</summary>
    private sealed class Args
    {
        private readonly Dictionary<string, string> _v = new(StringComparer.OrdinalIgnoreCase);

        public static async Task<Args> ReadAsync(HttpContext ctx)
        {
            var a = new Args();
            foreach (var (k, v) in ctx.Request.Query)
                if (!k.Equals("k", StringComparison.OrdinalIgnoreCase) && !k.Equals("p", StringComparison.OrdinalIgnoreCase)) a._v[k] = v.ToString();

            string? json = ctx.Request.Query["p"].FirstOrDefault();
            if (ctx.Request.Method == "POST")
            {
                using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
                string body = await reader.ReadToEndAsync(ctx.RequestAborted);
                if (!string.IsNullOrWhiteSpace(body)) json = body;
            }
            if (!string.IsNullOrWhiteSpace(json))
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException("parameters must be a JSON object");
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    switch (p.Value.ValueKind)
                    {
                        case JsonValueKind.Null: case JsonValueKind.Undefined: break;
                        case JsonValueKind.String: a._v[p.Name] = p.Value.GetString() ?? ""; break;
                        case JsonValueKind.True: a._v[p.Name] = "true"; break;
                        case JsonValueKind.False: a._v[p.Name] = "false"; break;
                        default: a._v[p.Name] = p.Value.GetRawText(); break;
                    }
                }
            }
            return a;
        }

        public string? Str(params string[] names)
        {
            foreach (var n in names) if (_v.TryGetValue(n, out var s)) return s;
            return null;
        }

        public double? Dbl(params string[] names)
        {
            string? s = Str(names);
            if (s == null) return null;
            if (!double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) || double.IsNaN(d) || double.IsInfinity(d))
                throw new ArgumentException($"'{names[0]}' must be a number");
            return d;
        }

        public int? Int(params string[] names) => Dbl(names) is { } d ? (int)Math.Clamp(Math.Round(d), int.MinValue, int.MaxValue) : null;

        public bool? Bool(params string[] names)
        {
            string? s = Str(names)?.Trim().ToLowerInvariant();
            return s switch
            {
                null => null,
                "true" or "1" or "on" or "yes" => true,
                "false" or "0" or "off" or "no" => false,
                _ => throw new ArgumentException($"'{names[0]}' must be true or false"),
            };
        }
    }
}
