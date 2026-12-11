using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace RadioPlayer.Core.Remote;

/// <summary>One IPv4 address of one network adapter (what <see cref="LanAddresses.Rank"/> works on, so tests can inject fakes).</summary>
public sealed record NetAdapterInfo(
    string Name, string Description, string Address, bool IsUp,
    NetworkInterfaceType Type = NetworkInterfaceType.Unknown, bool HasGateway = false);

/// <summary>A usable address, best first.</summary>
public sealed record LanCandidate(string Name, string Address, int Score);

/// <summary>
/// Finds the address a phone on the same Wi-Fi / LAN is most likely to reach: adapters that are up, with a 192.168.x /
/// 10.x / 172.16-31.x address, real (not VMware, VirtualBox, Hyper-V, vEthernet, Docker, WSL, loopback) first.
/// </summary>
public static partial class LanAddresses
{
    // Adapters that never face a phone: left out completely.
    [GeneratedRegex(@"vethernet|virtualbox|vbox|vmware|vmnet|hyper-?v|docker|loopback|wsl|host-only|pseudo|isatap|teredo|6to4|miniport|npcap|bridge|awdl|llw|utun|veth|\bbr-|\bvirbr", RegexOptions.IgnoreCase)]
    private static partial Regex SkipNames();

    // VPNs / overlay networks: reachable, but only a last resort.
    [GeneratedRegex(@"vpn|zerotier|tailscale|wireguard|\btap\b|\btun\b|bluetooth|dante|hamachi|openvpn|virtual", RegexOptions.IgnoreCase)]
    private static partial Regex OverlayNames();

    // Names of the adapters people actually use.
    [GeneratedRegex(@"wi-?fi|wlan|wireless|ethernet|\blan\b|^eth\d|^en\d|^wl", RegexOptions.IgnoreCase)]
    private static partial Regex PhysicalNames();

    /// <summary>Usable IPv4 addresses, best first. Nothing usable gives an empty list.</summary>
    public static IReadOnlyList<LanCandidate> Rank(IEnumerable<NetAdapterInfo> adapters)
    {
        var list = new List<LanCandidate>();
        var seen = new HashSet<string>();
        foreach (var a in adapters)
        {
            int score = Score(a);
            if (score < 0 || !seen.Add(a.Address)) continue;
            list.Add(new LanCandidate(a.Name, a.Address, score));
        }
        return list.OrderByDescending(c => c.Score).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Address, StringComparer.Ordinal).ToList();
    }

    /// <summary>The score of one address, or -1 when it can not be used (adapter down, loopback, link-local, virtual...).</summary>
    public static int Score(NetAdapterInfo a)
    {
        if (!a.IsUp) return -1;
        if (a.Type is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) return -1;
        if (!IPAddress.TryParse(a.Address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return -1;
        var b = ip.GetAddressBytes();
        if (b[0] == 127 || b[0] == 0 || b[0] >= 224) return -1;              // loopback, "this host", multicast / reserved
        if (b[0] == 169 && b[1] == 254) return -1;                            // link-local: self-assigned, not on a network
        string text = a.Name + " " + a.Description;
        if (SkipNames().IsMatch(text)) return -1;

        int score = 0;
        if (b[0] == 192 && b[1] == 168) score += 30;                          // typical home / office router
        else if (b[0] == 10) score += 20;
        else if (b[0] == 172 && b[1] is >= 16 and <= 31) score += 15;
        else if (b[0] == 100 && b[1] is >= 64 and <= 127) score += 3;         // carrier-grade NAT / Tailscale range
        else score += 1;                                                      // a public address: a phone is unlikely to share it

        if (a.Type is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx) score += 6;
        if (PhysicalNames().IsMatch(a.Name)) score += 4;
        if (a.HasGateway) score += 8;                                         // the adapter that reaches the router
        if (OverlayNames().IsMatch(text)) score -= 25;
        return Math.Max(score, 0);
    }

    /// <summary>The computer's adapters right now (IPv4 only).</summary>
    public static IReadOnlyList<NetAdapterInfo> Discover()
    {
        var all = new List<NetAdapterInfo>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    var props = nic.GetIPProperties();
                    bool gateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                    bool up = nic.OperationalStatus == OperationalStatus.Up;
                    foreach (var u in props.UnicastAddresses)
                        if (u.Address.AddressFamily == AddressFamily.InterNetwork)
                            all.Add(new NetAdapterInfo(nic.Name, nic.Description, u.Address.ToString(), up, nic.NetworkInterfaceType, gateway));
                }
                catch { /* an adapter that cannot be read is skipped */ }
            }
        }
        catch { /* no network information on this system */ }
        return all;
    }

    /// <summary>The links to give to a phone: <c>http://ip:port/?k=key</c>, best address first.</summary>
    public static IReadOnlyList<string> Urls(IEnumerable<NetAdapterInfo> adapters, int port, string key)
        => Rank(adapters).Select(c => $"http://{c.Address}:{port}/?k={Uri.EscapeDataString(key)}").ToList();
}
