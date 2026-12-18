using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace AIMonitor.Services.Web;

public sealed class PageText
{
    public string Url = "", Title = "", Text = "", Via = "";      // Via: "browser" or "plain fetch"
    public List<(string url, string text)> Links = new();
    public bool Truncated;
}

/// <summary>Reads one public web page as text. First a real headless browser (Playwright + Chromium), so pages built by
/// JavaScript (stores, apps) load properly; if the browser fails, a plain HTTP GET. Both are read-only and go through
/// <see cref="NetGuard"/>: the browser through <see cref="FilterProxy"/>, the plain fetch through a guarded connect.
/// The browser gets a brand-new profile (context) for every page: no cookies, logins, saved passwords or storage; downloads,
/// service workers, pop-ups and dialogs are refused; only GET/HEAD requests leave it (no form posts); nothing is clicked or typed.</summary>
public sealed class PageReader : IAsyncDisposable
{
    public const int MaxChars = 12_000;
    const int MaxBytes = 3_000_000;
    IPlaywright? _pw; IBrowser? _browser; FilterProxy? _proxy;
    string? _browserError;
    public string? BrowserError => _browserError;
    public IReadOnlyList<string> RefusedHosts => _proxy?.Refused ?? (IReadOnlyList<string>)Array.Empty<string>();

    public async Task<PageText> ReadAsync(Uri url, CancellationToken ct)
    {
        string? why = null;
        if (_browserError == null)
            try { return await ViaBrowser(url, ct); }
            catch (NetGuard.BlockedException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { why = ex.Message.Split('\n')[0]; App.LogError("read_page browser", ex); }
        var p = await ViaFetch(url, ct);
        p.Via = "plain fetch" + (why != null ? " (the browser failed: " + Trim(why, 120) + ")" : _browserError != null ? " (no browser: " + Trim(_browserError, 120) + ")" : "");
        return p;
    }

    // ---------- headless browser ----------
    async Task<IBrowser> Browser()
    {
        if (_browser != null) return _browser;
        try
        {
            _proxy = new FilterProxy();
            _pw = await Playwright.CreateAsync();
            _browser = await _pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Headless = true,
                // every request through the filtering proxy, this PC's own addresses included ("<-loopback>")
                Proxy = new Proxy { Server = $"http://127.0.0.1:{_proxy.Port}", Bypass = "<-loopback>", Username = _proxy.User, Password = _proxy.Password },
                Args = new[]
                {
                    "--disable-quic",                                          // no UDP around the proxy
                    "--force-webrtc-ip-handling-policy=disable_non_proxied_udp", "--webrtc-ip-handling-policy=disable_non_proxied_udp",
                    "--disable-background-networking", "--disable-component-update", "--disable-sync", "--disable-default-apps",
                    "--disable-extensions", "--no-first-run", "--disable-features=DnsOverHttps,InterestFeedContentSuggestions,MediaRouter",
                    "--password-store=basic", "--disable-notifications",
                },
                Timeout = 30_000,
            });
            return _browser;
        }
        catch (Exception ex)
        {
            _browserError = ex.Message.Contains("Executable doesn't exist", StringComparison.OrdinalIgnoreCase)
                ? "the web reader isn't installed (Settings › Web: INSTALL WEB READER)" : ex.Message.Split('\n')[0];
            throw;
        }
    }

    async Task<PageText> ViaBrowser(Uri url, CancellationToken ct)
    {
        var browser = await Browser();
        // a fresh profile for every page: nothing carried over, nothing saved
        await using var ctx = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            AcceptDownloads = false, ServiceWorkers = ServiceWorkerPolicy.Block, Locale = "en-US", TimezoneId = TimeZoneInfo.Local.Id.Contains("Central") ? "America/Chicago" : null,
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 }, JavaScriptEnabled = true, BypassCSP = false,
        });
        // read-only pages: no WebSocket, WebRTC or WebTransport (they can send anything, and UDP could go around the proxy)
        await ctx.AddInitScriptAsync("""
            (() => { for (const k of ['WebSocket','RTCPeerConnection','webkitRTCPeerConnection','RTCDataChannel','WebTransport'])
                     try { Object.defineProperty(window, k, { value: undefined, configurable: false, writable: false }); } catch (e) {} })();
            """);
        await ctx.RouteWebSocketAsync(new System.Text.RegularExpressions.Regex(".*"), ws => { _ = ws.CloseAsync(); });   // and any that slip through: never connected
        await ctx.RouteAsync("**/*", async route =>
        {
            var r = route.Request;
            var ok = r.Method is "GET" or "HEAD"
                     && (r.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || r.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || r.Url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                     && r.ResourceType is not ("image" or "media" or "font");     // text only: skip the heavy parts
            if (ok) await route.ContinueAsync(); else await route.AbortAsync();
        });
        var page = await ctx.NewPageAsync();
        page.Dialog += (_, d) => _ = d.DismissAsync();
        page.Popup += (_, p) => _ = p.CloseAsync();
        ctx.Page += (_, p) => { if (p != page) _ = p.CloseAsync(); };
        using var reg = ct.Register(() => _ = ctx.CloseAsync());
        var resp = await page.GotoAsync(url.AbsoluteUri, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 25_000 });
        if (resp == null) throw new Exception("no response");
        bool refused; lock (_proxy!.Refused) refused = _proxy.Refused.Any(h => h.StartsWith(url.Host, StringComparison.OrdinalIgnoreCase));
        if (resp.Status == 403 && refused) throw new NetGuard.BlockedException(NetGuard.WhyBlocked(url.Host));
        if (resp.Status >= 400) throw new Exception($"the site answered {resp.Status}");
        try { await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new PageWaitForLoadStateOptions { Timeout = 6_000 }); } catch (TimeoutException) { }
        ct.ThrowIfCancellationRequested();
        var html = await page.ContentAsync();
        var inner = await page.EvaluateAsync<string>("() => document.body ? document.body.innerText : ''") ?? "";
        var links = await page.EvaluateAsync<string[][]>("() => Array.from(document.links).slice(0, 600).map(a => [a.href, (a.innerText || a.title || '').trim().replace(/\\s+/g,' ').slice(0, 90)])") ?? Array.Empty<string[]>();
        var final = new Uri(page.Url);
        var p = Extract(final, html, inner, await page.TitleAsync());
        p.Via = "browser";
        p.Links = PickLinks(final, links.Where(l => l.Length == 2).Select(l => (l[0], l[1])));
        return p;
    }

    // ---------- plain fetch (fallback) ----------
    static readonly HttpClient Plain = new(new SocketsHttpHandler
    {
        UseProxy = false, UseCookies = false, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        ConnectCallback = async (c, ct) => new NetworkStream(await NetGuard.ConnectAsync(c.DnsEndPoint.Host, c.DnsEndPoint.Port, ct), ownsSocket: true),
    }) { Timeout = TimeSpan.FromSeconds(25) };

    static async Task<PageText> ViaFetch(Uri url, CancellationToken ct)
    {
        var u = url;
        for (int hop = 0; hop < 6; hop++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, u);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36");
            req.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,text/plain;q=0.9,*/*;q=0.5");
            req.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.8");
            using var resp = await Plain.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)resp.StatusCode is >= 300 and < 400 && resp.Headers.Location is { } loc)
            {   // follow redirects by hand, checking every hop
                var next = loc.IsAbsoluteUri ? loc : new Uri(u, loc);
                if (NetGuard.CheckUrl(next.AbsoluteUri, out var ok) is { } why) throw new NetGuard.BlockedException(why);
                u = ok!; continue;
            }
            if (!resp.IsSuccessStatusCode) throw new Exception($"the site answered {(int)resp.StatusCode}");
            var type = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (!(type.StartsWith("text/") || type.Contains("html") || type.Contains("xml") || type.Contains("json")))
                throw new Exception($"that address is a file ({(type.Length > 0 ? type : "unknown type")}), not a page: files aren't downloaded");
            await using var s = await resp.Content.ReadAsStreamAsync(ct);
            var ms = new MemoryStream();
            var buf = new byte[65536]; int r;
            while ((r = await s.ReadAsync(buf, ct)) > 0) { ms.Write(buf, 0, r); if (ms.Length > MaxBytes) break; }
            var enc = Encoding.UTF8;
            try { if (resp.Content.Headers.ContentType?.CharSet is { Length: > 0 } cs) enc = Encoding.GetEncoding(cs.Trim('"')); } catch { }
            var body = enc.GetString(ms.ToArray());
            if (!type.Contains("html")) return new PageText { Url = u.AbsoluteUri, Title = u.Host, Text = Cap(body, out var t1), Truncated = t1 };
            var p = Extract(u, body, null, null);
            p.Links = PickLinks(u, Regex.Matches(body, "<a\\s[^>]*href=[\"']([^\"'#]+)[\"'][^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)
                .Select(m => (Uri.TryCreate(u, WebUtility.HtmlDecode(m.Groups[1].Value), out var lu) ? lu.AbsoluteUri : "", Regex.Replace(WebUtility.HtmlDecode(m.Groups[2].Value), "<[^>]+>|\\s+", " ").Trim())));
            return p;
        }
        throw new Exception("too many redirects");
    }

    // ---------- text ----------
    static PageText Extract(Uri url, string html, string? innerText, string? title)
    {
        string text = "", t = title ?? "";
        try
        {
            var art = new SmartReader.Reader(url.AbsoluteUri, html).GetArticle();
            if (art.IsReadable && art.TextContent?.Trim().Length > 300) { text = art.TextContent; if (art.Title is { Length: > 0 } at) t = at; }
        }
        catch { }
        if (text.Length == 0) text = innerText ?? Regex.Replace(Regex.Replace(html, "<(script|style|noscript|svg)[^>]*>.*?</\\1>", " ", RegexOptions.IgnoreCase | RegexOptions.Singleline), "<[^>]+>", " ");
        text = WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, "[ \\t\\u00A0]+", " ");
        text = Regex.Replace(text, "\\s*\\n\\s*(\\n\\s*)+", "\n\n").Trim();
        if (t.Length == 0) t = Regex.Match(html, "<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline).Groups[1].Value.Trim();
        return new PageText { Url = url.AbsoluteUri, Title = WebUtility.HtmlDecode(t), Text = Cap(text, out var tr), Truncated = tr };
    }

    static string Cap(string s, out bool truncated) { truncated = s.Length > MaxChars; return truncated ? s[..MaxChars] : s; }
    static string Trim(string s, int n) => s.Length > n ? s[..n] + "…" : s;

    /// <summary>Up to 30 links worth following: same site first, no duplicates, no anchors, no logins/carts/accounts.</summary>
    static List<(string url, string text)> PickLinks(Uri page, IEnumerable<(string url, string text)> links)
    {
        var seen = new HashSet<string>();
        var list = new List<(string url, string text, bool same)>();
        foreach (var (raw, text) in links)
        {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) continue;
            var key = u.GetLeftPart(UriPartial.Query);
            if (key == page.GetLeftPart(UriPartial.Query) || !seen.Add(key) || text.Length < 3) continue;
            if (Regex.IsMatch(u.AbsolutePath, "login|signin|sign-in|account|cart|checkout|logout|register|password", RegexOptions.IgnoreCase)) continue;
            list.Add((key, text, u.Host == page.Host));
        }
        return list.OrderByDescending(l => l.same).Take(30).Select(l => (l.url, l.text)).ToList();
    }

    public async ValueTask DisposeAsync()
    {
        try { if (_browser != null) await _browser.CloseAsync(); } catch { }
        _pw?.Dispose(); _proxy?.Dispose();
        _browser = null; _pw = null; _proxy = null;
    }

    /// <summary>Download Playwright's headless Chromium (about 110 MB) into AI Monitor's own folder
    /// (%LOCALAPPDATA%\AIMonitor\browsers; see AIMonitor.Downloading.Browser). Returns 0 on success.</summary>
    public static int InstallBrowser() => AIMonitor.Downloading.Browser.Install();
}
