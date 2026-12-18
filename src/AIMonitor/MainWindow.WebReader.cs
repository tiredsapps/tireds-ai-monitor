using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AIMonitor.Downloading;

namespace AIMonitor;

/// <summary>The web reader (Playwright's headless Chromium, about 110 MB) installed with a button: a confirm card first (what,
/// from where, how big, where to), then a progress bar, then a plain result with RETRY. The download runs in a second copy
/// of Tired's AI Monitor (--install-web-browser) inside a job, so closing the app ends it too.</summary>
public partial class MainWindow
{
    const long WebReaderDownloadBytes = 110L * 1024 * 1024;     // the headless shell's zip (about 105 MB) plus two small helpers
    bool _webReaderBusy;
    event Action? WebReaderChanged;                             // every card on screen redraws (Settings and the wizard)

    /// <summary>A card that shows whether the web reader is installed, with the install button, its confirm step and progress.</summary>
    Border WebReaderCard()
    {
        var body = new StackPanel();
        var card = new Border
        {
            Child = body, CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 12),
            BorderThickness = new Thickness(1), BorderBrush = Neon.B(Neon.Cyan, 0.35), Background = Neon.B(Neon.Cyan, 0.05),
        };
        void Show() => FillWebReader(body);
        Action changed = () => Dispatcher.Invoke(Show);
        card.Loaded += (_, _) => { WebReaderChanged -= changed; WebReaderChanged += changed; Show(); };
        card.Unloaded += (_, _) => WebReaderChanged -= changed;
        Show();
        return card;
    }

    string _webReaderNote = "";        // the last result ("installed", or what went wrong), shown until the next try

    void FillWebReader(StackPanel body)
    {
        body.Children.Clear();
        var title = T("🌐 WEB READER", 15, "#7FF3FF", false); title.FontFamily = new FontFamily("Bahnschrift");
        body.Children.Add(title);
        var installed = Browser.Installed();
        if (_webReaderBusy)
        {
            body.Children.Add(T(_webReaderStatus, 13, "#DCEEFF"));
            var track = new Border { Style = (Style)FindResource("Bar"), Margin = new Thickness(0, 8, 0, 4) };
            var fill = new Border { CornerRadius = new CornerRadius(6), Background = (Brush)FindResource("BarFill"), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            track.Child = fill;
            track.SizeChanged += (_, _) => fill.Width = track.ActualWidth * _webReaderPct;
            _webReaderFill = (fill, track);
            body.Children.Add(track);
            return;
        }
        if (installed)
        {
            body.Children.Add(T("Installed ✓  Pages are read in a headless browser with a fresh, empty profile every time.", 13, "#8DFFC6"));
            body.Children.Add(T("Where: " + Browser.Folder, 12, "#7F9BB8"));
            if (_webReaderNote.StartsWith("Installed")) body.Children.Add(T(_webReaderNote, 12, "#9FC4E8"));   // an older failure no longer applies
            return;
        }
        body.Children.Add(T("Lets 🌐 WEB read whole web pages, including ones built by JavaScript. Without it, pages are fetched as plain text " +
                            "and some come back empty.", 13, "#C8DCF0"));
        if (_webReaderNote.Length > 0)
        {
            var bad = T(_webReaderNote, 13, "#FFB36B"); bad.Margin = new Thickness(0, 6, 0, 0); body.Children.Add(bad);
        }
        var btn = new Button
        {
            Content = _webReaderNote.Length > 0 ? "RETRY" : "INSTALL WEB READER (ABOUT 110 MB)", Style = (Style)FindResource("NeonButton"),
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0),
        };
        btn.Click += (_, _) => ConfirmWebReader(body);
        body.Children.Add(btn);
    }

    /// <summary>What it is, where it comes from, how big, where it goes; then INSTALL or CANCEL.</summary>
    void ConfirmWebReader(StackPanel body)
    {
        body.Children.Clear();
        var title = T("INSTALL THE WEB READER?", 15, "#7FF3FF", false); title.FontFamily = new FontFamily("Bahnschrift");
        body.Children.Add(title);
        void Row(string head, string text)
        {
            var g = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var h = T(head, 13, "#7F9BB8", false); h.Width = 120; g.Children.Add(h);
            g.Children.Add(T(text, 13, "#DCEEFF"));
            body.Children.Add(g);
        }
        Row("What", "A headless Chromium browser (Playwright's \"Chromium headless shell\"). It has no window; Tired's AI Monitor uses it only to read pages for 🌐 WEB, with a fresh, empty profile every time.");
        Row("From", "Playwright's official browser download (cdn.playwright.dev), the same one Playwright's own install command uses. Microsoft makes Playwright.");
        Row("Size", "About 110 MB to download, about 290 MB on disk.");
        Row("Goes to", Browser.Folder + "  (only for your Windows account; nothing else on this PC changes)");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var go = new Button { Content = "INSTALL", Style = (Style)FindResource("NeonButton"), Margin = new Thickness(0, 0, 10, 0) };
        var no = new Button { Content = "CANCEL", Style = (Style)FindResource("GhostButton") };
        go.Click += async (_, _) => await InstallWebReaderAsync();
        no.Click += (_, _) => FillWebReader(body);
        row.Children.Add(go); row.Children.Add(no);
        body.Children.Add(row);
    }

    string _webReaderStatus = "";
    double _webReaderPct;
    (Border fill, Border track)? _webReaderFill;

    void WebReaderProgress(string status, double pct)
    {
        _webReaderStatus = status; _webReaderPct = Math.Clamp(pct, 0, 1);
        if (_webReaderFill is { } f && f.fill.IsLoaded) { f.fill.Width = f.track.ActualWidth * _webReaderPct; if (f.track.Parent is StackPanel sp && sp.Children[1] is TextBlock tb) tb.Text = status; }
    }

    async Task InstallWebReaderAsync()
    {
        if (_webReaderBusy) return;
        _webReaderBusy = true; _webReaderNote = "";
        WebReaderProgress("Starting the download…", 0);
        WebReaderChanged?.Invoke();
        var (ok, why) = await Task.Run(() => RunWebReaderInstall((s, p) => Dispatcher.Invoke(() => WebReaderProgress(s, p))));
        _webReaderBusy = false;
        _webReaderNote = ok ? "Installed just now." : why;
        try
        {
            var logs = Path.Combine(Services.Paths.Data, "logs"); Directory.CreateDirectory(logs);
            File.AppendAllText(Path.Combine(logs, "web-reader.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {(ok ? "installed in " + Browser.Folder : "failed: " + why)}\n");
        }
        catch { }
        if (!ok && WebToggle.IsChecked == true) WebToggle.IsChecked = false;   // web lookups stay off until it works (or you turn them on)
        WebReaderChanged?.Invoke();
    }

    /// <summary>Runs "TiredsAIMonitor.exe --install-web-browser" in a job and watches the download grow in the app's own
    /// scratch folder (Playwright writes its zip there). Returns (true, "") or (false, a plain reason).</summary>
    (bool ok, string why) RunWebReaderInstall(Action<string, double> progress)
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
#if DEVTOOLS
            if (Browser.RootOverride != null) psi.ArgumentList.Add("--data-root=" + Browser.RootOverride);
            if (Environment.GetEnvironmentVariable("PLAYWRIGHT_DOWNLOAD_HOST") is { } host) psi.ArgumentList.Add("--browser-download-host=" + host);
#endif
            psi.ArgumentList.Add("--install-web-browser");
            using var job = new Services.Workspace.AiAccount.Job("web reader install");     // closing the app ends the download too
            using var p = Process.Start(psi)!;
            try { job.Add(p.SafeHandle); } catch { }
            var sw = Stopwatch.StartNew();
            var scratch = Browser.ScratchFolder;
            var before = Size(scratch);
            long lastGot = 0; var lastGrow = TimeSpan.Zero;
            while (!p.WaitForExit(500))
            {
                var got = Math.Max(0, Size(scratch) - before);
                if (got != lastGot) { lastGot = got; lastGrow = sw.Elapsed; }
                var mb = got / 1048576.0;
                if (got > 0 && sw.Elapsed - lastGrow < TimeSpan.FromSeconds(3))     // still growing: downloading (the size is only an estimate)
                    progress(got < WebReaderDownloadBytes ? $"Downloading… {mb:0} of about {WebReaderDownloadBytes / 1048576} MB" : $"Downloading… {mb:0} MB",
                             Math.Min(0.95, 0.95 * got / WebReaderDownloadBytes));
                else if (lastGrow == TimeSpan.Zero) progress("Connecting to Playwright's download site…", 0);
                else progress("Unpacking…", Math.Max(_webReaderPct, 0.96));
                if (sw.Elapsed > TimeSpan.FromMinutes(30)) { job.Kill(); return (false, "The download took more than 30 minutes and was stopped. Check your internet connection, then press RETRY."); }
            }
            if (p.ExitCode == 0 && Browser.Installed()) { progress("Done", 1); return (true, ""); }
            return (false, "The web reader couldn't be downloaded (Playwright's download site didn't answer, or the download broke off). " +
                           "Check your internet connection and any firewall or antivirus that blocks downloads, then press RETRY. " +
                           "Until then 🌐 WEB stays off; when you turn it on, pages are read as plain text.");
        }
        catch (Exception ex)
        {
            return (false, "The web reader couldn't be installed: " + ex.Message + " Press RETRY to try again.");
        }

        static long Size(string dir)
        {
            try { return Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => { try { return f.Length; } catch { return 0L; } }) : 0; }
            catch { return 0; }
        }
    }
}
