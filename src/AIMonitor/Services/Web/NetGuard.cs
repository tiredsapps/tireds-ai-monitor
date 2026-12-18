using System.Net;
using System.Net.Sockets;

namespace AIMonitor.Services.Web;

/// <summary>The one rule every web tool goes through: only public internet addresses. This PC (127.x, ::1), the home
/// network (10.x, 172.16-31.x, 192.168.x, fc00::/7), link-local (169.254.x, fe80::), carrier NAT (100.64/10), multicast and
/// other special ranges are refused, also when a public-looking name resolves to one of them. The address is checked
/// when the connection is made (not before), so a name that changes its answer in between can't slip through.</summary>
public static class NetGuard
{
    public sealed class BlockedException(string message) : Exception(message);

    public static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (OnThisNetwork(ip)) return false;        // this PC's own addresses, its home prefixes (incl. global IPv6) and gateways
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !(b[0] == 0 || b[0] == 10 || b[0] == 127                        // "this network", private, loopback
                     || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)                  // carrier-grade NAT
                     || (b[0] == 169 && b[1] == 254)                                // link-local
                     || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)                   // private
                     || (b[0] == 192 && b[1] == 168)                                // private (home routers)
                     || (b[0] == 192 && b[1] == 0 && (b[2] == 0 || b[2] == 2))      // IETF protocol / documentation
                     || (b[0] == 198 && (b[1] == 18 || b[1] == 19))                 // benchmarking
                     || (b[0] == 198 && b[1] == 51 && b[2] == 100) || (b[0] == 203 && b[1] == 0 && b[2] == 113)
                     || b[0] >= 224);                                               // multicast, reserved, broadcast
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6None) || ip.Equals(IPAddress.IPv6Any)) return false;
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6UniqueLocal) return false;
            var b = ip.GetAddressBytes();
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8) return false;   // documentation
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b) return false;   // NAT64 (could reach IPv4 private space)
            if (b[0] == 0x20 && b[1] == 0x02) return false;                                     // 6to4 (embeds an IPv4 address)
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00) return false;   // Teredo 2001::/32 (embeds IPv4)
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x02 && b[4] == 0 && b[5] == 0) return false;   // benchmarking 2001:2::/48
            return (b[0] & 0xE0) == 0x20;                                                       // global unicast 2000::/3 only
        }
        return false;
    }

    // ---------- this PC's own networks ----------
    // In an IPv6 home every device (PC, router, NAS) has a global 2xxx: address, and the router's WAN side is a public IPv4:
    // anything inside one of this PC's adapter prefixes, or a gateway, counts as the home network. Refreshed every minute.
    static (DateTime at, List<(byte[] net, int bits)> nets, HashSet<IPAddress> hosts) _local = (DateTime.MinValue, new(), new());
    static readonly object _localLock = new();

    static bool OnThisNetwork(IPAddress ip)
    {
        List<(byte[] net, int bits)> nets; HashSet<IPAddress> hosts;
        lock (_localLock)
        {
            if (DateTime.UtcNow - _local.at > TimeSpan.FromMinutes(1)) _local = ReadLocal();
            nets = _local.nets; hosts = _local.hosts;
        }
        if (hosts.Contains(ip)) return true;
        var a = ip.GetAddressBytes();
        foreach (var (net, bits) in nets)
        {
            if (net.Length != a.Length) continue;
            int full = bits / 8, rest = bits % 8; bool match = true;
            for (int i = 0; i < full && match; i++) match = a[i] == net[i];
            if (match && rest > 0) { var m = (byte)(0xFF << (8 - rest)); match = (a[full] & m) == (net[full] & m); }
            if (match) return true;
        }
        return false;
    }

    static (DateTime, List<(byte[], int)>, HashSet<IPAddress>) ReadLocal()
    {
        var nets = new List<(byte[], int)>(); var hosts = new HashSet<IPAddress>();
        try
        {
            foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                var p = nic.GetIPProperties();
                foreach (var u in p.UnicastAddresses)
                {
                    if (u.Address.IsIPv6LinkLocal) continue;
                    hosts.Add(u.Address);
                    var bits = u.PrefixLength;
                    if (bits > 0 && bits < (u.Address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128)) nets.Add((u.Address.GetAddressBytes(), bits));
                }
                foreach (var g in p.GatewayAddresses) if (!g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any)) hosts.Add(g.Address);
                foreach (var d in p.DnsAddresses) hosts.Add(d);
                foreach (var d in p.DhcpServerAddresses) hosts.Add(d);
            }
        }
        catch { }
        return (DateTime.UtcNow, nets, hosts);
    }

    /// <summary>Plain-language reason shown to the user and the model.</summary>
    public static string WhyBlocked(string host) =>
        $"Blocked: {host} is on this PC or the home network (or isn't a public internet address). Web tools only reach the public internet.";

    /// <summary>The URL rule: http/https only, no user:password@ part, a host name or public IP. Returns null when OK, else the reason.</summary>
    public static string? CheckUrl(string url, out Uri? uri)
    {
        uri = null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u)) return "That isn't a web address.";
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return $"Only http and https pages can be read (not {u.Scheme}:).";
        if (u.UserInfo.Length > 0) return "Addresses with a user name or password in them aren't opened.";
        var host = u.IdnHost.Trim('[', ']');
        if (host.Length == 0) return "That address has no host.";
        if (IPAddress.TryParse(host, out var lit) && !IsPublic(lit) && !TestAllowed(lit, u.Port)) return WhyBlocked(host);
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || (!host.Contains('.') && !IPAddress.TryParse(host, out _)))
            return TestAllowedHost(host, u.Port) ? null : WhyBlocked(host);
        uri = u;
        return null;
    }

    /// <summary>Resolve a host and connect to the first public address. Every address the name resolves to must be public
    /// (a name that mixes public and private answers is refused outright).</summary>
    /// <param name="also">One extra local endpoint allowed for this connection only: the workspace preview of an app the AI just
    /// built (127.0.0.1 and the one port AI Monitor started it on). Null everywhere else.</param>
    public static async Task<Socket> ConnectAsync(string host, int port, CancellationToken ct, Func<IPAddress, int, bool>? also = null)
    {
        host = host.Trim('[', ']');
        IPAddress[] addrs = IPAddress.TryParse(host, out var lit) ? new[] { lit } : await Dns.GetHostAddressesAsync(host, ct);
        if (addrs.Length == 0) throw new BlockedException($"{host} doesn't resolve to any address.");
        bool Ok(IPAddress a) => IsPublic(a) || TestAllowed(a, port) || (also != null && IPAddress.IsLoopback(a) && also(a, port));
        foreach (var a in addrs)
            if (!Ok(a)) throw new BlockedException(WhyBlocked(host == a.ToString() ? host : $"{host} ({a})"));
        Exception? last = null;
        foreach (var a in addrs.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
        {
            var s = new Socket(a.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromSeconds(10));
                await s.ConnectAsync(new IPEndPoint(a, port), cts.Token);
                // re-check what we actually connected to (belt and braces)
                if (s.RemoteEndPoint is IPEndPoint ep && !Ok(ep.Address)) { s.Dispose(); throw new BlockedException(WhyBlocked(host)); }
                return s;
            }
            catch (BlockedException) { throw; }
            catch (Exception ex) { s.Dispose(); last = ex; }
        }
        throw new HttpRequestException($"Couldn't connect to {host}: {last?.Message}");
    }

    // ---------- test-only allowlist ----------
    // Compiled in only for the injection test build (-p:DefineConstants=WEBTEST): it lets that one test serve a page from
    // 127.0.0.1:<port in AIMONITOR_WEBTEST_PORT>. The normal build has no allowlist at all.
#if WEBTEST
    static int TestPort => int.TryParse(Environment.GetEnvironmentVariable("AIMONITOR_WEBTEST_PORT"), out var p) ? p : -1;
    static bool TestAllowed(IPAddress ip, int port) => TestPort > 0 && port == TestPort && IPAddress.IsLoopback(ip) && ip.AddressFamily == AddressFamily.InterNetwork;
    static bool TestAllowedHost(string host, int port) => false;
    public const bool TestBuild = true;
#else
    static bool TestAllowed(IPAddress ip, int port) => false;
    static bool TestAllowedHost(string host, int port) => false;
    public const bool TestBuild = false;
#endif
}
