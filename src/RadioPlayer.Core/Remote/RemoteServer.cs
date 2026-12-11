using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace RadioPlayer.Core.Remote;

/// <summary>
/// The phone / LAN remote: a small Kestrel web server (the API is described at the top of RemoteApi.cs) that drives the
/// player through <see cref="IRemoteHost"/>. Binds 0.0.0.0 when <see cref="RemoteOptions.AllowLan"/> is on, otherwise
/// 127.0.0.1. Nothing here throws at the caller: when the server cannot start, <see cref="Start"/> returns false and
/// <see cref="LastError"/> says why (for example that the port is in use).
/// </summary>
public sealed class RemoteServer : IDisposable
{
    private const string KeyAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";     // no 0/O, 1/I/L: easy to read out and type

    private readonly IRemoteHost _host;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _kick = new(0);
    private readonly Func<IEnumerable<NetAdapterInfo>> _adapters;

    private WebApplication? _app;
    private RemoteApi? _api;
    private RemoteEventHub? _hub;
    private CancellationTokenSource? _stop;
    private Task? _pushLoop;
    private string? _lastJson;

    public RemoteServer(IRemoteHost host, RemoteOptions options) : this(host, options, LanAddresses.Discover) { }

    /// <summary><paramref name="adapters"/> says which network adapters exist (tests give a fake list; the default asks the system).</summary>
    public RemoteServer(IRemoteHost host, RemoteOptions options, Func<IEnumerable<NetAdapterInfo>> adapters)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        Options = options ?? throw new ArgumentNullException(nameof(options));
        _adapters = adapters;
    }

    /// <summary>The settings; change them and call <see cref="Restart"/>.</summary>
    public RemoteOptions Options { get; }

    public bool IsRunning { get; private set; }

    /// <summary>Why the server could not start (null when it is fine or was never started).</summary>
    public string? LastError { get; private set; }

    /// <summary>The port actually in use (differs from <see cref="RemoteOptions.Port"/> only when that is 0); 0 when stopped.</summary>
    public int Port { get; private set; }

    /// <summary>This computer's own link to the phone page, e.g. for a Stream Deck: http://127.0.0.1:8765/?k=KEY</summary>
    public string LocalUrl => $"http://127.0.0.1:{(Port != 0 ? Port : Options.Port)}/?k={Uri.EscapeDataString(Options.AccessKey)}";

    /// <summary>
    /// Links a phone on the same network can open (best network first): http://192.168.x.x:8765/?k=KEY. Empty when
    /// <see cref="RemoteOptions.AllowLan"/> is off or no usable network is found.
    /// </summary>
    public IReadOnlyList<string> LanUrls
        => Options.AllowLan ? LanAddresses.Urls(_adapters(), Port != 0 ? Port : Options.Port, Options.AccessKey) : Array.Empty<string>();

    /// <summary>The link to show as a QR code: the first LAN link, or <see cref="LocalUrl"/> when there is none.</summary>
    public string BestUrl => LanUrls.FirstOrDefault() ?? LocalUrl;

    /// <summary>A new random access key: 8 characters, no look-alikes (0/O, 1/I/L).</summary>
    public static string NewKey()
    {
        Span<char> key = stackalloc char[8];
        for (int i = 0; i < key.Length; i++) key[i] = KeyAlphabet[RandomNumberGenerator.GetInt32(KeyAlphabet.Length)];
        return new string(key);
    }

    // ------------------------------------------------------------------ start / stop

    /// <summary>
    /// Start listening. Does nothing (returns false, no error) when <see cref="RemoteOptions.Enabled"/> is off.
    /// Returns true when the server is running. Call it from any thread.
    /// </summary>
    public bool Start()
    {
        lock (_gate)
        {
            if (_app != null) return true;
            LastError = null;
            if (!Options.Enabled) return false;
            if (string.IsNullOrWhiteSpace(Options.AccessKey)) { LastError = "The remote needs an access key."; return false; }
            if (Options.Port is < 0 or > 65535) { LastError = $"Port {Options.Port} is not valid (use 1-65535)."; return false; }

            WebApplication? app = null;
            var stop = new CancellationTokenSource();
            try
            {
                var hub = new RemoteEventHub();
                var api = new RemoteApi(_host, () => Options.AccessKey, hub, NotifyChanged, stop.Token);
                string address = $"http://{(Options.AllowLan ? "0.0.0.0" : "127.0.0.1")}:{Options.Port}";

                var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
                {
                    ContentRootPath = AppContext.BaseDirectory,
                    ApplicationName = typeof(RemoteServer).Assembly.GetName().Name,
                });
                builder.Logging.ClearProviders();
                builder.WebHost.UseUrls(address);
                builder.WebHost.ConfigureKestrel(k =>
                {
                    k.AddServerHeader = false;
                    k.Limits.MaxRequestBodySize = 64 * 1024;
                    k.Limits.MaxConcurrentConnections = 100;
                });
                builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));
                builder.Services.AddSingleton<IHostLifetime, NoLifetime>();    // no Ctrl+C / SIGTERM handling: the player owns the process

                app = builder.Build();
                app.Run(api.HandleAsync);
                Task.Run(() => app.StartAsync()).GetAwaiter().GetResult();     // off the caller's context: a UI thread must not deadlock here

                var bound = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault();
                Port = bound != null && Uri.TryCreate(bound, UriKind.Absolute, out var uri) && uri.Port > 0 ? uri.Port : Options.Port;

                _app = app;
                _api = api;
                _hub = hub;
                _stop = stop;
                _lastJson = null;
                _host.Changed += NotifyChanged;
                _host.Message += Toast;
                _pushLoop = Task.Run(() => PushLoop(stop.Token));
                IsRunning = true;
                return true;
            }
            catch (Exception ex)
            {
                LastError = Describe(ex, Options.Port);
                stop.Cancel();
                stop.Dispose();
                try { if (app != null) Task.Run(() => app.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(3)); } catch { /* already failed */ }
                Port = 0;
                IsRunning = false;
                return false;
            }
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            var app = _app;
            if (app == null) { IsRunning = false; return; }
            _host.Changed -= NotifyChanged;
            _host.Message -= Toast;
            _app = null;
            IsRunning = false;
            Port = 0;

            _stop?.Cancel();                         // ends the live connections, which would otherwise delay the shutdown
            _hub?.CompleteAll();
            try
            {
                Task.Run(async () =>
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try { await app.StopAsync(timeout.Token); } catch { /* shutting down anyway */ }
                    await app.DisposeAsync();
                }).Wait(TimeSpan.FromSeconds(6));
            }
            catch { /* nothing more to do */ }
            try { _pushLoop?.Wait(TimeSpan.FromSeconds(1)); } catch { }
            _stop?.Dispose();
            _stop = null; _pushLoop = null; _api = null; _hub = null;
        }
    }

    /// <summary>Stop and start again with the current <see cref="Options"/>.</summary>
    public bool Restart()
    {
        Stop();
        return Start();
    }

    public void Dispose() => Stop();

    // ------------------------------------------------------------------ live updates

    /// <summary>The player changed: push the new state to every connected phone now (it is also pushed every second while it changes).</summary>
    public void NotifyChanged()
    {
        if (_hub is { Count: > 0 } && _kick.CurrentCount == 0) _kick.Release();
    }

    /// <summary>Show a message on every connected phone.</summary>
    public void Toast(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var hub = _hub;
        if (hub == null || hub.Count == 0) return;
        if (message.Length > 300) message = message[..300];
        hub.Broadcast(RemoteEventHub.Frame("toast", new System.Text.Json.Nodes.JsonObject { ["msg"] = message }.ToJsonString()));
    }

    private async Task PushLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (await _kick.WaitAsync(1000, ct))
                {
                    await Task.Delay(40, ct);                         // let a burst of changes become one push
                    while (_kick.Wait(0)) { }
                }
            }
            catch (OperationCanceledException) { break; }

            var hub = _hub; var api = _api;
            if (hub == null || api == null || hub.Count == 0) continue;
            try
            {
                string json = api.StatusJson();
                if (json == _lastJson) continue;
                _lastJson = json;
                hub.Broadcast(RemoteEventHub.Frame("state", json));
            }
            catch { /* the player did not answer this time: try again next second */ }
        }
    }

    private sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    // ------------------------------------------------------------------ errors

    private static string Describe(Exception ex, int port)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } ||
                e.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase))
                return $"Port {port} is already in use by another program. Choose a different port.";
            if (e is SocketException { SocketErrorCode: SocketError.AccessDenied })
                return $"The system does not allow using port {port}. Choose a different port (above 1024).";
        }
        return "The remote could not start: " + (ex.GetBaseException().Message);
    }
}
