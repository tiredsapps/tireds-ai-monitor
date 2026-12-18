using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AIMonitor.Services.Web;

/// <summary>A tiny HTTP proxy that the headless browser is forced through (every request, including this PC's own
/// addresses, which Chromium would otherwise bypass). It resolves each host itself and connects only through
/// <see cref="NetGuard.ConnectAsync"/>, so scripts, frames, images and websockets on a page can't reach this PC or the home
/// network either. Listens on 127.0.0.1 only, on a random port, with a password made fresh for each browser session.</summary>
public sealed class FilterProxy : IDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource _cts = new();
    readonly string _auth;
    readonly SemaphoreSlim _slots = new(64, 64);          // at most 64 connections at once
    public int Port { get; }
    public string User { get; } = "aimon";
    public string Password { get; } = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
    /// <summary>Hosts refused during this session (shown in the log / test report).</summary>
    public readonly List<string> Refused = new();

    readonly Func<IPAddress, int, bool>? _also;

    /// <param name="alsoAllow">Only for the workspace preview: the one 127.0.0.1 port of the app being checked. Null for web reading.</param>
    public FilterProxy(Func<IPAddress, int, bool>? alsoAllow = null)
    {
        _also = alsoAllow;
        _auth = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes($"{User}:{Password}"));
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptLoop();
    }

    async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_cts.Token); } catch { return; }
            if (!await _slots.WaitAsync(0)) { c.Dispose(); continue; }
            _ = Task.Run(async () => { try { await Handle(c); } finally { _slots.Release(); } });
        }
    }

    async Task Handle(TcpClient client)
    {
        using var _c = client;
        try
        {
            var cs = client.GetStream();
            using var headCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token); headCts.CancelAfter(TimeSpan.FromSeconds(10));
            var (head, extra) = await ReadHead(cs, headCts.Token);
            if (head == null) return;
            var lines = head.Split("\r\n");
            var parts = lines[0].Split(' ');
            if (parts.Length < 3) return;
            string method = parts[0].ToUpperInvariant(), target = parts[1];
            var auth = lines.Skip(1).FirstOrDefault(l => l.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase))?[20..].Trim();
            if (auth != _auth)
            {   // ask for the password (Chromium answers with the one Playwright gave it)
                await Write(cs, "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"aimon\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                return;
            }
            if (method == "CONNECT")
            {
                var hp = target.LastIndexOf(':');
                var host = hp > 0 ? target[..hp] : target; var port = hp > 0 && int.TryParse(target[(hp + 1)..], out var p) ? p : 443;
                var previewPort = _also != null && IPAddress.TryParse(host.Trim('[', ']'), out var hip) && IPAddress.IsLoopback(hip) && _also(hip, port);
                if (port is not (443 or 80) && !previewPort)
                {   // web pages only: no tunnels to other services (ssh, file shares, remote desktop…)
                    lock (Refused) Refused.Add($"{host}:{port}");
                    await Write(cs, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"); return;
                }
                Socket up;
                try { up = await NetGuard.ConnectAsync(host, port, _cts.Token, _also); }
                catch (NetGuard.BlockedException) { lock (Refused) Refused.Add(host); await Write(cs, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"); return; }
                catch { await Write(cs, "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"); return; }
                using var us = new NetworkStream(up, ownsSocket: true);
                await Write(cs, "HTTP/1.1 200 Connection Established\r\n\r\n");
                if (extra.Length > 0) await us.WriteAsync(extra);
                await Pipe(cs, us);
                return;
            }
            // plain http: absolute URL in the request line; read-only methods only
            if (method is not ("GET" or "HEAD") || !Uri.TryCreate(target, UriKind.Absolute, out var u) || u.Scheme != "http")
            { await Write(cs, "HTTP/1.1 405 Method Not Allowed\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"); return; }
            Socket up2;
            try { up2 = await NetGuard.ConnectAsync(u.IdnHost, u.Port, _cts.Token, _also); }
            catch (NetGuard.BlockedException) { lock (Refused) Refused.Add(u.Host); await Write(cs, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"); return; }
            catch { await Write(cs, "HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"); return; }
            using var us2 = new NetworkStream(up2, ownsSocket: true);
            // one request per connection: rewrite to origin form, drop proxy headers, close afterwards
            var sb = new StringBuilder($"{method} {u.PathAndQuery} HTTP/1.1\r\n");
            foreach (var l in lines.Skip(1))
                if (l.Length > 0 && !l.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase)
                    && !l.StartsWith("Keep-Alive:", StringComparison.OrdinalIgnoreCase)) sb.Append(l).Append("\r\n");
            sb.Append("Connection: close\r\n\r\n");
            await Write(us2, sb.ToString());
            using var life = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token); life.CancelAfter(TimeSpan.FromMinutes(2));
            await us2.CopyToAsync(cs, life.Token);
        }
        catch { }
    }

    static async Task<(string? head, byte[] extra)> ReadHead(NetworkStream s, CancellationToken ct)
    {
        var buf = new byte[16384]; int n = 0;
        while (n < buf.Length)
        {
            var r = await s.ReadAsync(buf.AsMemory(n), ct);
            if (r == 0) return (null, Array.Empty<byte>());
            n += r;
            var end = IndexOf(buf, n);
            if (end >= 0) return (Encoding.ASCII.GetString(buf, 0, end), buf[(end + 4)..n]);
        }
        return (null, Array.Empty<byte>());
    }

    static int IndexOf(byte[] b, int n)
    {
        for (int i = 3; i < n; i++) if (b[i - 3] == '\r' && b[i - 2] == '\n' && b[i - 1] == '\r' && b[i] == '\n') return i - 3;
        return -1;
    }

    static Task Write(Stream s, string text) => s.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask();

    async Task Pipe(Stream a, Stream b)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        cts.CancelAfter(TimeSpan.FromMinutes(2));                // no tunnel lives longer than a page read
        var t1 = a.CopyToAsync(b, cts.Token); var t2 = b.CopyToAsync(a, cts.Token);
        try { await Task.WhenAny(t1, t2); } catch { }
        cts.Cancel();
        try { await Task.WhenAll(t1, t2); } catch { }   // observe both (a closed side throws), so nothing is left unobserved
    }

    public void Dispose() { _cts.Cancel(); try { _listener.Stop(); } catch { } }
}
