using System.Security.Cryptography;

namespace RadioPlayer.Core.Remote;

/// <summary>Settings of the phone / LAN remote. Read by <see cref="RemoteServer"/> each time it starts.</summary>
public sealed class RemoteOptions
{
    /// <summary>When false, <see cref="RemoteServer.Start"/> does nothing.</summary>
    public bool Enabled { get; set; }

    /// <summary>TCP port. 0 picks any free port (used by tests; <see cref="RemoteServer.Port"/> then tells which).</summary>
    public int Port { get; set; } = 8765;

    /// <summary>Required on every /api request (<c>?k=</c> or the <c>X-Key</c> header). Make one with <see cref="RemoteServer.NewKey"/>.</summary>
    public string AccessKey { get; set; } = RemoteServer.NewKey();

    /// <summary>true = listen on every network adapter (phones on the same Wi-Fi can connect); false = this computer only.</summary>
    public bool AllowLan { get; set; }
}
