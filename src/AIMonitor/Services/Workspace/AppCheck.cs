using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Playwright;
using AIMonitor.Services.Web;

namespace AIMonitor.Services.Workspace;

/// <summary>What to look at after a workspace turn: a window app or a web page that was built (or changed) in this turn.</summary>
public sealed record CheckTarget(string Kind, string Path, string Name);   // Kind: window | aspnet | html

/// <summary>One look at a built app: the screenshot (or why there's none) and anything worth telling the AI (crash, page errors).</summary>
public sealed class CheckShot
{
    public CheckTarget Target = null!;
    public string? Png, Error;
    public readonly List<string> Notes = new();
}

/// <summary>After a build, AI Monitor opens what was built and takes a screenshot so the AI can look at it with its own eyes
/// (vision). Window apps (WPF, WinForms) run AS THE RESTRICTED ACCOUNT, inside the chat's job, and are closed afterwards.
/// Web apps (ASP.NET) run the same way on one 127.0.0.1 port; static pages are served straight from the project folder by the
/// preview browser itself. The preview browser is the same locked-down headless Chromium as web reading: every request goes
/// through the filtering proxy, which reaches the public internet only, plus that one local port.</summary>
public static class AppCheck
{
    // ---------- what was built ----------
    public static List<CheckTarget> Find(string dir, DateTime since)
    {
        var list = new List<CheckTarget>();
        var cutoff = since.AddSeconds(-5);
        foreach (var proj in WsFiles.Find(dir, f => f.Extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase), includeBuild: false))
        {
            string text; try { text = File.ReadAllText(proj.FullName); } catch { continue; }
            var name = Regex.Match(text, "<AssemblyName>([^<]+)</AssemblyName>") is { Success: true } an ? an.Groups[1].Value.Trim() : Path.GetFileNameWithoutExtension(proj.Name);
            var gui = Regex.IsMatch(text, @"<Use(WPF|WindowsForms)>\s*true\s*<", RegexOptions.IgnoreCase);
            var web = Regex.IsMatch(text, @"Sdk\s*=\s*""Microsoft\.NET\.Sdk\.(Web|Razor)""", RegexOptions.IgnoreCase);
            var bin = Path.Combine(proj.DirectoryName!, "bin");
            if (gui)
            {
                var exe = WsFiles.Find(bin, f => f.Name.Equals(name + ".exe", StringComparison.OrdinalIgnoreCase) && f.LastWriteTime >= cutoff).OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
                if (exe != null) list.Add(new CheckTarget("window", exe.FullName, name));
            }
            else if (web)
            {
                var dll = WsFiles.Find(bin, f => f.Name.Equals(name + ".dll", StringComparison.OrdinalIgnoreCase) && f.LastWriteTime >= cutoff).OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
                if (dll != null) list.Add(new CheckTarget("aspnet", proj.FullName, name));
            }
        }
        if (list.Count == 0)
        {   // a plain web page (no server) that was written or changed in this turn: index.html first
            var html = WsFiles.Find(dir, f => f.Extension is ".html" or ".htm" && f.LastWriteTime >= cutoff, includeBuild: false)
                .OrderByDescending(f => f.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase)).ThenByDescending(f => f.LastWriteTime).FirstOrDefault();
            if (html != null) list.Add(new CheckTarget("html", html.FullName, WorkspaceRunner.Rel(dir, html.FullName)));
        }
        return list.Take(2).ToList();
    }

    public static Task<CheckShot> RunAsync(WsSetup ws, AiAccount.JobSet chat, string projectDir, CheckTarget t, string outPng, Action<string> step, CancellationToken ct) => t.Kind switch
    {
        "window" => WindowAsync(ws, chat, t, outPng, step, ct),
        "aspnet" => AspNetAsync(ws, chat, t, outPng, step, ct),
        _ => HtmlAsync(ws, projectDir, t, outPng, step, ct),
    };

    // ---------- window apps ----------
    static async Task<CheckShot> WindowAsync(WsSetup ws, AiAccount.JobSet chat, CheckTarget t, string outPng, Action<string> step, CancellationToken ct)
    {
        var shot = new CheckShot { Target = t };
        if (!ws.Inside(t.Path)) { shot.Error = "the program isn't inside the workspace"; return shot; }
        using var job = chat.New("check");                               // ending it ends the app and anything it started
        step($"🪟 Opening {Path.GetFileName(t.Path)} (as {ws.Account}) to look at its window…");
        using var p = AiAccount.Start(ws.Account, ws.CredFile, $"\"{t.Path}\"", Path.GetDirectoryName(t.Path)!, redirect: false, minimized: false, job);
        IntPtr hwnd = IntPtr.Zero;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 40 && !ct.IsCancellationRequested)
        {
            if (p.HasExited)
            {
                var code = await p.Exited;
                shot.Error = $"the app closed by itself {sw.Elapsed.TotalSeconds:0.0} s after starting (exit code {code}{(code == unchecked((int)0xE0434352) ? ": an unhandled .NET exception" : "")}), before showing a window";
                return shot;
            }
            hwnd = MainWindowOf(job.ProcessIds());
            if (hwnd != IntPtr.Zero) break;
            await Task.Delay(300, ct);
        }
        if (hwnd == IntPtr.Zero) { shot.Error = "no window appeared within 40 seconds"; return shot; }
        await Task.Delay(2000, ct);                                    // let it finish drawing (first layout, data binding)
        hwnd = MainWindowOf(job.ProcessIds()) is var h2 && h2 != IntPtr.Zero ? h2 : hwnd;
        var title = WindowTitle(hwnd);
        shot.Notes.Add($"window title: \"{title}\"");
        try
        {
            var bmp = Capture(hwnd);
            Save(bmp, outPng);
            shot.Png = outPng;
            shot.Notes.Add($"window size: {bmp.PixelWidth}×{bmp.PixelHeight}");
        }
        catch (Exception ex) { shot.Error = "couldn't capture the window: " + ex.Message; }
        // close it the polite way first, then end whatever is left
        PostMessage(hwnd, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
        for (int i = 0; i < 20 && !p.HasExited; i++) await Task.Delay(150);
        if (!p.HasExited) shot.Notes.Add("it didn't close when asked (WM_CLOSE), so it was ended");
        job.Kill();
        step($"   closed {Path.GetFileName(t.Path)}");
        return shot;
    }

    static IntPtr MainWindowOf(List<int> pids)
    {
        IntPtr best = IntPtr.Zero; long bestArea = 0; bool bestTitled = false;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains((int)pid) || !IsWindowVisible(h) || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            if (!GetWindowRect(h, out var r)) return true;
            long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
            if (r.Right - r.Left < 120 || r.Bottom - r.Top < 80) return true;
            var titled = GetWindowTextLength(h) > 0;
            if ((titled && !bestTitled) || (titled == bestTitled && area > bestArea)) { best = h; bestArea = area; bestTitled = titled; }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    static string WindowTitle(IntPtr h) { var sb = new StringBuilder(512); GetWindowText(h, sb, sb.Capacity); return sb.ToString(); }

    /// <summary>The window's own picture (PrintWindow, full content), cut to its visible frame. Programs run as the AI's account
    /// draw WPF in software (its own setting, made for this), so this works even with the display asleep. If the inside of the
    /// window still comes back as one flat colour, the part of the screen where it is is copied too (raised to the top for a
    /// moment, without taking the focus), and the picture with more in it is kept.</summary>
    static BitmapSource Capture(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) { ShowWindow(hwnd, 4 /* SW_SHOWNOACTIVATE */); Thread.Sleep(400); }
        var r = Frame(hwnd);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        GetWindowRect(hwnd, out var full);
        var whole = Grab(full.Right - full.Left, full.Bottom - full.Top, hdc => PrintWindow(hwnd, hdc, 2 /* PW_RENDERFULLCONTENT */));
        BitmapSource printed = new CroppedBitmap(whole, new Int32Rect(Math.Max(0, r.Left - full.Left), Math.Max(0, r.Top - full.Top),
            Math.Min(w, whole.PixelWidth - Math.Max(0, r.Left - full.Left)), Math.Min(h, whole.PixelHeight - Math.Max(0, r.Top - full.Top))));
        printed.Freeze();
        var pv = Detail(printed);
        if (pv > 0.02) return printed;
        const uint flags = 0x0001 | 0x0002 | 0x0010 | 0x0040;      // NOSIZE | NOMOVE | NOACTIVATE | SHOWWINDOW
        SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, flags);
        Thread.Sleep(600);
        try
        {
            var screen = GetDC(IntPtr.Zero);
            BitmapSource shot;
            try { shot = Grab(w, h, hdc => BitBlt(hdc, 0, 0, w, h, screen, r.Left, r.Top, 0x00CC0020 /* SRCCOPY */ | 0x40000000 /* CAPTUREBLT */)); }
            finally { ReleaseDC(IntPtr.Zero, screen); }
            return Detail(shot) > pv ? shot : printed;
        }
        catch { return printed; }
        finally { SetWindowPos(hwnd, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, flags); }
    }

    /// <summary>How much is drawn inside the window (below the title bar): the share of sampled pixels that differ from the
    /// most common colour. About 0 = blank.</summary>
    static double Detail(BitmapSource b)
    {
        var conv = new FormatConvertedBitmap(b, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        int W = conv.PixelWidth, H = conv.PixelHeight, top = Math.Min(H - 1, 40);
        if (W < 4 || H - top < 4) return 0;
        var px = new byte[W * H * 4];
        conv.CopyPixels(px, W * 4, 0);
        var counts = new Dictionary<int, int>(); int n = 0;
        for (int y = top; y < H; y += 3)
            for (int x = 0; x < W; x += 3)
            {
                int i = (y * W + x) * 4, c = (px[i] >> 3) | ((px[i + 1] >> 3) << 5) | ((px[i + 2] >> 3) << 10);
                counts[c] = counts.GetValueOrDefault(c) + 1; n++;
            }
        return n == 0 ? 0 : 1 - counts.Values.Max() / (double)n;
    }

    /// <summary>The window's visible frame (what DWM draws), without the invisible resize borders GetWindowRect includes.</summary>
    static RECT Frame(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out RECT r, Marshal.SizeOf<RECT>()) == 0 && r.Right > r.Left) return r;
        GetWindowRect(hwnd, out r);
        return r;
    }

    static BitmapSource Grab(int w, int h, Func<IntPtr, bool> draw)
    {
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var hb = CreateCompatibleBitmap(screen, w, h);
        var old = SelectObject(mem, hb);
        try
        {
            draw(mem);
            SelectObject(mem, old);
            var src = Imaging.CreateBitmapSourceFromHBitmap(hb, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally { DeleteObject(hb); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); }
    }

    static void Save(BitmapSource b, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b));
        using var fs = File.Create(path); enc.Save(fs);
    }

    // ---------- web pages ----------
    static async Task<CheckShot> AspNetAsync(WsSetup ws, AiAccount.JobSet chat, CheckTarget t, string outPng, Action<string> step, CancellationToken ct)
    {
        var shot = new CheckShot { Target = t };
        if (!ws.Inside(t.Path)) { shot.Error = "the project isn't inside the workspace"; return shot; }
        var port = FreePort();
        using var job = chat.New("check");
        var dotnet = FindDotnet();
        step($"🌐 Starting {t.Name} on http://127.0.0.1:{port} (as {ws.Account}) to look at it…");
        using var p = AiAccount.Start(ws.Account, ws.CredFile, $"\"{dotnet}\" run --no-build --no-launch-profile --project \"{t.Path}\" --urls http://127.0.0.1:{port}",
                                    Path.GetDirectoryName(t.Path)!, redirect: true, minimized: true, job);
        p.StdIn!.Close();
        var log = new StringBuilder();
        _ = Task.Run(async () => { string? l; while ((l = await p.StdOut!.ReadLineAsync()) != null) lock (log) log.AppendLine(l); });
        _ = Task.Run(async () => { string? l; while ((l = await p.StdErr!.ReadLineAsync()) != null) lock (log) log.AppendLine(l); });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var up = false;
        while (sw.Elapsed.TotalSeconds < 60 && !ct.IsCancellationRequested)
        {
            if (p.HasExited) break;
            try { using var c = new TcpClient(); await c.ConnectAsync(IPAddress.Loopback, port, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(1), ct); up = true; break; } catch { }
            await Task.Delay(500, ct);
        }
        if (!up)
        {
            string tail; lock (log) tail = Tail(log.ToString(), 1500);
            shot.Error = p.HasExited ? $"the web app stopped before it answered (exit code {await p.Exited})" : "the web app didn't answer within 60 seconds";
            if (tail.Length > 0) shot.Notes.Add("its output:\n" + tail);
            job.Kill();
            return shot;
        }
        try { await ShootAsync(new Uri($"http://127.0.0.1:{port}/"), null, null, port, outPng, shot, ct); }
        finally { job.Kill(); step($"   stopped {t.Name}"); }
        return shot;
    }

    static async Task<CheckShot> HtmlAsync(WsSetup ws, string projectDir, CheckTarget t, string outPng, Action<string> step, CancellationToken ct)
    {
        var shot = new CheckShot { Target = t };
        step($"🌐 Opening {t.Name} in the preview browser to look at it…");
        // served by the browser itself from the project folder (read-only, links checked); nothing is started
        var rel = WorkspaceRunner.Rel(projectDir, t.Path).Replace('\\', '/');
        await ShootAsync(new Uri("http://workspace-preview.invalid/" + string.Join('/', rel.Split('/').Select(Uri.EscapeDataString))), ws.Root, projectDir, -1, outPng, shot, ct);
        return shot;
    }

    static async Task ShootAsync(Uri url, string? root, string? serveDir, int localPort, string outPng, CheckShot shot, CancellationToken ct)
    {
        using var proxy = new FilterProxy(localPort > 0 ? (ip, port) => port == localPort && ip.AddressFamily == AddressFamily.InterNetwork : null);
        using var pw = await Playwright.CreateAsync();
        await using var browser = await pw.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Proxy = new Proxy { Server = $"http://127.0.0.1:{proxy.Port}", Bypass = "<-loopback>", Username = proxy.User, Password = proxy.Password },
            Args = new[]
            {
                "--disable-quic", "--force-webrtc-ip-handling-policy=disable_non_proxied_udp", "--webrtc-ip-handling-policy=disable_non_proxied_udp",
                "--disable-background-networking", "--disable-component-update", "--disable-sync", "--disable-default-apps",
                "--disable-extensions", "--no-first-run", "--disable-features=DnsOverHttps,MediaRouter", "--password-store=basic", "--disable-notifications",
            },
            Timeout = 30_000,
        });
        await using var ctx = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            AcceptDownloads = false, ServiceWorkers = ServiceWorkerPolicy.Block, ViewportSize = new ViewportSize { Width = 1280, Height = 800 }, Locale = "en-US",
        });
        await ctx.AddInitScriptAsync("""
            (() => { for (const k of ['RTCPeerConnection','webkitRTCPeerConnection','RTCDataChannel','WebTransport'])
                     try { Object.defineProperty(window, k, { value: undefined, configurable: false, writable: false }); } catch (e) {} })();
            """);
        await ctx.RouteAsync("**/*", async route =>
        {
            var r = route.Request;
            if (serveDir != null && r.Url.StartsWith("http://workspace-preview.invalid/", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var relPath = Uri.UnescapeDataString(new Uri(r.Url).AbsolutePath.TrimStart('/')).Replace('/', '\\');
                    var file = Path.GetFullPath(Path.Combine(serveDir, relPath));
                    if (Directory.Exists(file)) file = Path.Combine(file, "index.html");
                    var body = WsFiles.Read(root!, file, 20_000_000);     // only inside the workspace, links checked
                    await route.FulfillAsync(new RouteFulfillOptions { Status = 200, BodyBytes = body, ContentType = Mime(file) });
                }
                catch { await route.FulfillAsync(new RouteFulfillOptions { Status = 404, Body = "not found" }); }
                return;
            }
            var ok = r.Method is "GET" or "HEAD" && (r.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || r.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || r.Url.StartsWith("data:", StringComparison.OrdinalIgnoreCase));
            if (ok) await route.ContinueAsync(); else await route.AbortAsync();
        });
        var page = await ctx.NewPageAsync();
        page.Dialog += (_, d) => _ = d.DismissAsync();
        page.Popup += (_, pp) => _ = pp.CloseAsync();
        var errors = new List<string>();
        page.Console += (_, m) => { if (m.Type == "error") lock (errors) if (errors.Count < 8) errors.Add(m.Text.Length > 300 ? m.Text[..300] : m.Text); };
        page.PageError += (_, e) => { lock (errors) if (errors.Count < 8) errors.Add(e.Length > 300 ? e[..300] : e); };
        using var reg = ct.Register(() => _ = ctx.CloseAsync());
        var resp = await page.GotoAsync(url.AbsoluteUri, new PageGotoOptions { WaitUntil = WaitUntilState.Load, Timeout = 30_000 });
        try { await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new PageWaitForLoadStateOptions { Timeout = 6_000 }); } catch (TimeoutException) { }
        await page.WaitForTimeoutAsync(800);
        Directory.CreateDirectory(Path.GetDirectoryName(outPng)!);
        await page.ScreenshotAsync(new PageScreenshotOptions { Path = outPng });
        shot.Png = outPng;
        shot.Notes.Add($"page answered {resp?.Status.ToString() ?? "?"}; title: \"{await page.TitleAsync()}\"");
        lock (errors) if (errors.Count > 0) shot.Notes.Add("errors in the browser console:\n- " + string.Join("\n- ", errors));
        lock (proxy.Refused) if (proxy.Refused.Count > 0) shot.Notes.Add("blocked by the preview's network rules: " + string.Join(", ", proxy.Refused.Distinct().Take(6)));
    }

    static string Mime(string f) => Path.GetExtension(f).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8", ".css" => "text/css", ".js" or ".mjs" => "text/javascript", ".json" => "application/json",
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".svg" => "image/svg+xml", ".webp" => "image/webp", ".ico" => "image/x-icon",
        ".woff2" => "font/woff2", ".woff" => "font/woff", ".txt" => "text/plain; charset=utf-8", _ => "application/octet-stream",
    };

    static int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }

    static string FindDotnet()
    {
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            try { var f = Path.Combine(d.Trim(), "dotnet.exe"); if (File.Exists(f)) return f; } catch { }
        return @"C:\Program Files\dotnet\dotnet.exe";
    }

    static string Tail(string s, int n) => s.Length > n ? "…" + s[^n..] : s.Trim();

    // ---------- Win32 ----------
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
}
