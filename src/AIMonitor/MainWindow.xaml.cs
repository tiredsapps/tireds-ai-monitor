using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AIMonitor.Services;
using AIMonitor.Services.Engines;

namespace AIMonitor;

public partial class MainWindow : Window
{
    readonly Store _store = new();
    readonly SystemStats _sys = new();
    readonly object _gpuLock = new();
    readonly DispatcherTimer _timer = new();
    readonly HashSet<string> _seen = new();
    IEngine? _engine;
    string _model = "";
    EngineLive _live = new();
    IGpuSource? _gpu;
    DayTotals _today = new(0, 0, 0, 0);
    double _livePeak;
    int _tick;
    bool _busy, _benchRunning;
    CancellationTokenSource? _benchCts;
    long? _shownRun;
    readonly CancellationTokenSource _closing = new();
    // this app's own live measurement while its chat streams (for engines that don't report live speed)
    volatile bool _appStreaming;
    double? _appLiveTokS;
    RequestStats? _lastApp;

    // GPU colour warnings (warnings only, no actions)
    const double CoreWarm = 80, CoreHot = 87;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await StartAsync();
        Closing += Window_Closing;   // may stop the AI first (setting: when I close AI Monitor)
        Closed += (_, _) => { _closing.Cancel(); _benchCts?.Cancel(); _timer.Stop(); _gpu?.Dispose(); _sys.Dispose(); _store.Dispose(); Services.Web.WebSearch.StopIfStarted(); Services.Images.ImageMaker.StopIfStarted(); };
        G1.Set(0, "–", "of 100°C", Neon.Cyan, Neon.Green);
        G2.Set(0, "–", "MHz", Neon.Green, Neon.Cyan);
        G3.Set(0, "–", "W", Neon.Blue, Neon.Cyan);
        G4.Set(0, "–", "GB", Neon.Violet, Neon.Pink);
        SourceInitialized += (_, _) => DarkTitleBar();
    }

    /// <summary>Dark Windows title bar (immersive dark mode + caption colour) so it matches the app.</summary>
    void DarkTitleBar()
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            int on = 1; DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));                 // DWMWA_USE_IMMERSIVE_DARK_MODE
            int caption = 0x000F0705; DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int)); // DWMWA_CAPTION_COLOR (0x00BBGGRR) = #05070F
            int text = 0x00FFF37F; DwmSetWindowAttribute(hwnd, 36, ref text, sizeof(int));       // DWMWA_TEXT_COLOR = #7FF3FF
        }
        catch { }
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate(); Topmost = true; Topmost = false; Focus();
    }

    /// <summary>Connect to the engine named in settings (or none yet).</summary>
    void ConnectEngine()
    {
        var s = Profile.S;
        _engine = s.EngineKind.Length > 0 && s.BaseUrl.Length > 0 ? Engines.Create(s.EngineKind, s.BaseUrl, s.ApiKey) : null;
        _model = s.Model;
        _live = new EngineLive();
    }

    async Task StartAsync()
    {
        _sys.Open();
        PersonaStore.SeedIfEmpty();
        InitChat();
        ConnectEngine();
        InitStrataWatch();
        InitUpdates();
        _ = MaybeStartEngineAsync();   // loading screen at once (runs alongside the rest of start-up)
        // an engine a Shootout started, left by a crash or a closed app: end it (only processes it recorded, checked by start time)
        _ = Task.Run(() => { try { var l = Services.Shootout.Launcher.KillLeftovers(); if (l.Count > 0) App.LogError("shootout", new Exception("ended leftover engines at start-up: " + string.Join(", ", l))); } catch { } });
        _gpu = await Task.Run(() => GpuDetect.Open(Profile.S.GpuSource));
        // graphics card on a background thread: every second while the AI runs, every 10 s when it's off
        _ = Task.Run(async () =>
        {
            int n = 0;
            while (!_closing.IsCancellationRequested)
            {
                if (_gpu != null) lock (_gpuLock) _gpu.Update();
                if (n++ % 10 == 0) _sys.UpdateSelfGpu();
                try { await Task.Delay(_live.Up ? 1000 : 10000, _closing.Token); } catch { break; }
            }
        });
        _timer.Tick += async (_, _) => await TickAsync();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Start();
        await TickAsync();
#if DEVTOOLS
        if (Profile.LoadError != null && TourDir == null && SelfTestDir == null) MessageBox.Show(this, Profile.LoadError, "Tired's AI Monitor");
        if (TourDir != null) { _ = RunTourAsync(); return; }
        if (!Profile.S.SetupDone && SelfTestDir == null && ScreensDir == null && !AutoBenchmark) ShowWizard();
        if (SelfTestDir != null) _ = RunSelfTestAsync();
        if (WebTestDir != null) _ = RunWebTestAsync();
        if (HoodTestDir != null) _ = RunHoodTestAsync();
        if (UpdateTestDir != null) { _updTimer.Stop(); _ = RunUpdateTestAsync(); }
        if (SetupTestDir != null) { _updTimer.Stop(); _ = RunSetupTestAsync(); }
        if (ShootoutTestDir != null) _ = RunShootoutTestAsync();
        else if (OpenShootout) _ = ShowShootoutAsync();
#else
        if (Profile.LoadError != null) MessageBox.Show(this, Profile.LoadError, "Tired's AI Monitor");
        if (!Profile.S.SetupDone && ScreensDir == null && !AutoBenchmark) ShowWizard();
        if (OpenShootout) _ = ShowShootoutAsync();
#endif
    }

    async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            _live = _engine != null ? await _engine.ReadLiveAsync(_model, _closing.Token) : new EngineLive();
            _sys.Update();
            _timer.Interval = TimeSpan.FromSeconds(_live.Up ? 1 : 5);     // idle when the AI is off
            if (_live.Up && _model.Length == 0)
            {   // no model chosen yet: the one the engine is serving, else its first model
                _model = _live.Model.Length > 0 ? _live.Model : (await _engine!.ListModelsAsync(_closing.Token)).FirstOrDefault()?.Id ?? "";
            }
            var fresh = false;
            if (_live.Up && !_benchRunning)
                foreach (var r in _live.Requests)
                    if (_seen.Add(r.Id + r.Time)) { _store.AddRequest(r, false); fresh = true; NoteRealReply(r, fromApp: false); }
            if (fresh || _tick % 10 == 0) _today = _store.Today();
            Render();
            if (_tick % 5 == 0) CheckStatsFormat();
            if (HoodShown) RenderHood();
            StrataWatchTick();
            _tick++;
            if (AutoBenchmark && _live.Up && !_benchRunning) { AutoBenchmark = false; _ = StartBenchmarkAsync(ask: false); }
            else if (!AutoBenchmark && ScreensDir != null && !_screensDone && _store.Runs(1).FirstOrDefault() is { } lastRun)
            {
                _screensDone = true; ShowView(chat: false); ShowOverlay(); ShowRun(lastRun.Id); await SaveScreensAsync(lastRun.Id);
            }
        }
        catch (Exception ex) { StateText.Text = "ERROR"; BigNote.Text = ex.Message; }
        finally { _busy = false; }
    }

    static string K(double v) => v >= 1e6 ? (v / 1e6).ToString("0.00") + "M" : v >= 1e4 ? (v / 1e3).ToString("0") + "K" : v.ToString("N0");
    static void Show(FrameworkElement e, bool on) { var v = on ? Visibility.Visible : Visibility.Collapsed; if (e.Visibility != v) e.Visibility = v; }
    static string Src(StatSource s) => s == StatSource.None ? "" : " · " + s.Label();

    string EngineTitle => _engine == null ? "no engine set" : Engines.NameOf(_engine.Kind);

    void Render()
    {
        var s = _live;
        var engineLast = s.Requests.FirstOrDefault(r => r.OutputTokens > 0);
        var last = engineLast != null && (_lastApp == null || engineLast.Time >= _lastApp.Time - 1) ? engineLast : _lastApp ?? engineLast;
        // state: the engine's own, or this app's activity when the engine doesn't report one
        var state = s.State;
        if (_appStreaming && state is "unknown" or "loaded" or "idle") state = "generating";
        var (label, color) = !s.Up ? ("AI OFF", Neon.Dim) : state switch
        {
            "generating" => ("WRITING", Neon.Green),
            "reading" => ("READING PROMPT", Neon.Cyan),
            "unloaded" => ("MODEL ASLEEP", Neon.Muted),
            "idle" or "loaded" => ("READY", Neon.Cyan),
            "unknown" => ("CONNECTED", Neon.Cyan),
            _ => (state.ToUpperInvariant(), Neon.Amber),
        };
        StateText.Text = label; StateText.Foreground = Neon.B(color); StateDot.Fill = Neon.B(color);
        StatePill.BorderBrush = Neon.B(color, 0.6); StatePill.Background = Neon.B(color, 0.1);
        string? queue = s.Queued != null || s.Running != null ? $"{s.Running ?? (state == "generating" ? 1 : 0)} running · {s.Queued?.ToString() ?? "?"} waiting"
                      : _appStreaming ? "1 running (this app)" : null;
        QueueText.Text = queue ?? ""; Show((FrameworkElement)QueueText.Parent, queue != null);
        BenchButton.IsEnabled = s.Up && !_benchRunning && _model.Length > 0;

        // model panel: rows the engine doesn't report are hidden
        var strata = _engine as StrataEngine;
        MModel.Text = strata?.Launch?.Preset is { Length: > 0 } p ? p : Engines.ShortModel(s.Model.Length > 0 ? s.Model : _model.Length > 0 ? _model : "–");
        MModel.ToolTip = s.Model.Length > 0 ? s.Model : _model;
        MBase.Text = s.ShapeTitle is { Length: > 0 } st ? st.Replace("Qwen Qwen", "Qwen") : "";
        MQuant.Text = s.Quant ?? "";
        MEngine.Text = s.Up ? (EngineTitle + (s.Version.Length > 0 ? " " + Short(s.Version) : "")) : EngineTitle;
        MContext.Text = s.Context is int c ? (c >= 1024 ? (c / 1024) + "K" : c.ToString("N0")) : "";
        MKv.Text = s.Kv is { Length: > 0 } kv ? kv + (s.KvResident > 0 ? $" · {s.KvResident / 1024}K resident" : "") : s.KvUsePct is double kp ? $"{kp:0}% in use" : "";
        MDraft.Text = s.Drafting is { Length: > 0 } d ? (d == "mtp" ? $"MTP × {s.MtpMax}" : d) : "";
        foreach (var t in new[] { MBase, MQuant, MContext, MKv, MDraft }) Show((FrameworkElement)t.Parent, t.Text.Length > 0);

        // big number: the engine's live speed, or this app's own while it streams, or the last answer's
        double? big = null; string note; var bigSrc = StatSource.None;
        if (!s.Up) note = _engine == null ? "No AI engine set. Open Settings to connect one." : $"Can't reach {EngineTitle} at {_engine.BaseUrl}";
        else if (state == "generating" && s.LiveTokS != null) { big = s.LiveTokS; bigSrc = s.LiveTokSSrc; note = "writing now"; }
        else if (state == "generating" && _appStreaming) { big = _appLiveTokS; bigSrc = StatSource.App; note = "writing now"; }
        else if (state == "generating") { big = last?.DecodeTokS; bigSrc = last?.DecodeSrc ?? StatSource.None; note = "writing now (another app)"; }
        else if (state == "reading") { note = s.PromptTotal is > 0 ? $"reading the prompt: {s.PromptRead ?? 0:N0} of {s.PromptTotal:N0} tokens" : "reading the prompt"; big = last?.DecodeTokS; bigSrc = last?.DecodeSrc ?? StatSource.None; }
        else if (state == "unloaded") note = "model asleep · it loads on the next request";
        else { big = last?.DecodeTokS; bigSrc = last?.DecodeSrc ?? StatSource.None; note = last != null ? $"last answer · {last.LocalTime:HH:mm}" : "waiting for a request"; }
        Big.Text = big is > 0 ? big.Value.ToString("0") : "–";
        var liveNow = state == "generating";
        Big.Opacity = liveNow ? 1 : 0.55; BigGlow.Opacity = liveNow ? 1 : 0.4;
        BigNote.Text = note + (big is > 0 ? Src(bigSrc) : "");
        if (liveNow && big is > 0) _livePeak = Math.Max(_livePeak, big.Value);
        // the stored history keeps AI Monitor's own timing; the last answer shows the engine's: count that too, by the same rule
        if (last is { OutputTokens: >= 32, DecodeTokS: double ld } && last.LocalTime.Date == DateTime.Today) _livePeak = Math.Max(_livePeak, ld);
        var peak = Math.Max(_today.PeakTokS, _livePeak);
        CPeak.Text = peak > 0 ? " " + peak.ToString("0") : " –";
        ((FrameworkElement)CPeak.Parent).ToolTip = "Today's fastest writing speed, counting only answers of 32 tokens or more (shorter ones are too quick to time fairly), so it can be lower than a short last answer.";
        CAvgLabel.Text = liveNow ? "avg this answer" : "avg last answer";
        var avg = liveNow ? s.TokSMean ?? _appLiveTokS : last?.DecodeTokS;
        CAvg.Text = avg is > 0 ? " " + avg.Value.ToString("0") : " –";
        CDraft.Text = last is { DraftsOffered: > 0 } ? $" {100.0 * last.DraftsAccepted / last.DraftsOffered:0}%" : " –";
        Show((FrameworkElement)((FrameworkElement)CDraft.Parent).Parent, _engine?.Caps.Drafting == true);

        // last request (with where each number came from)
        if (last != null)
        {
            LRead.Text = last.PromptTokS is double rs ? rs.ToString("N0") : "cached";
            LTtft.Text = last.TtftS is double f ? f.ToString(f < 10 ? "0.00" : "0.0") : "–";
            LPrompt.Text = last.PromptTokens?.ToString("N0") ?? "–";
            LTag.Visibility = last.Warm != null ? Visibility.Visible : Visibility.Collapsed;
            var warm = last.Warm == true;
            LTagText.Text = warm ? "WARM" : "COLD";
            LTagText.Foreground = Neon.B(warm ? Neon.Amber : Neon.Cyan);
            LTag.BorderBrush = Neon.B(warm ? Neon.Amber : Neon.Cyan, 0.4); LTag.Background = Neon.B(warm ? Neon.Amber : Neon.Cyan, 0.12);
            LSource.Text = SourceLine(last);
        }
        if (liveNow && s.MaxTokens is > 0) { ProgText.Text = $"This answer: {s.Generated ?? 0:N0} of {s.MaxTokens:N0} tokens max"; SetBar(ProgTrack, ProgFill, (s.Generated ?? 0) / (double)s.MaxTokens.Value); }
        else if (state == "reading" && s.PromptTotal is > 0) { ProgText.Text = $"Reading: {s.PromptRead ?? 0:N0} of {s.PromptTotal:N0} tokens"; SetBar(ProgTrack, ProgFill, (s.PromptRead ?? 0) / (double)s.PromptTotal.Value); }
        else { ProgText.Text = liveNow ? "Writing…" : " "; SetBar(ProgTrack, ProgFill, 0); }
        ProgTrack.Visibility = ProgText.Text is " " or "Writing…" ? Visibility.Hidden : Visibility.Visible;   // no empty bar

        // graphics card: this app's own reading (NVML or Windows counters); the engine's copy only if the app has none
        var g = _gpu;
        Show(GPanelBody, g != null || s.GpuMemTotal > 0);
        Show(GNoGpu, g == null && s.GpuMemTotal == 0);
        var gname = g?.Name is { Length: > 0 } gn ? gn : s.GpuName.Length > 0 ? s.GpuName : "NO GRAPHICS CARD";
        GName.Text = string.Join(" ", gname.Replace("NVIDIA GeForce ", "").Replace("AMD Radeon ", "RADEON ").ToUpperInvariant().ToCharArray());
        GDriver.Text = g != null ? $"{g.Vendor} driver {g.Driver} · {g.SourceName}" : s.GpuName.Length > 0 ? "as reported by the engine" : "CPU and RAM only";
        double? core = g?.CoreTemp ?? s.GpuTemp, power = g?.Power ?? s.GpuPower, util = g?.Util ?? s.GpuUtil;
        double plimit = g?.PowerLimit ?? s.GpuPowerLimit ?? 300;
        var lv = Level(core, CoreWarm, CoreHot);
        G1.Set((core ?? 0) / 100, core.HasValue ? $"{core:0}°" : "–", "of 100°C", lv.c1, lv.c2);
        double clkMax = g?.MaxCoreClock ?? 3000;
        G2.Set((g?.CoreClock ?? 0) / clkMax, g?.CoreClock is double cc ? $"{cc:0}" : "–", $"of {clkMax:N0} MHz", Neon.Green, Neon.Cyan);
        G3.Set((power ?? 0) / plimit, power.HasValue ? $"{power:0}" : "–", $"of {plimit:0} W", Neon.Blue, Neon.Cyan);
        long? mu = g?.VramUsed ?? (s.GpuMemTotal > 0 ? s.GpuMemUsed : null), mt = g?.VramTotal ?? (s.GpuMemTotal > 0 ? s.GpuMemTotal : null);
        double vu = (mu ?? 0) / 1073741824.0, vt = (mt ?? 0) / 1073741824.0;
        G4.Set(vt > 0 ? vu / vt : 0, mu != null ? vu.ToString("0.0") : "–", vt > 0 ? $"of {vt:0} GB" : "GB", Neon.Violet, Neon.Pink);
        Show(LegendGpuUtil, util != null); Show(LegendGpuTemp, core != null);   // no card reading: no line, so no legend entry
        Show((FrameworkElement)G1.Parent, core != null);
        Show((FrameworkElement)G2.Parent, g?.CoreClock != null);
        Show((FrameworkElement)G3.Parent, power != null);
        Show((FrameworkElement)G4.Parent, mu != null);
        GClock.Text = g?.FanPct is > 0 ? $"{g.FanPct:0}%" : g?.FanPct != null ? "off (quiet mode)" : "";
        GMem.Text = g?.MemClock is double mc ? $"{mc:N0} MHz" : "";
        Show((FrameworkElement)GClock.Parent, GClock.Text.Length > 0);
        Show((FrameworkElement)GMem.Parent, GMem.Text.Length > 0);
        GLoadText.Text = util.HasValue ? $"GPU load {util:0}%" : "";
        Show(GLoadText, util != null); Show(GLoadTrack, util != null);
        SetBar(GLoadTrack, GLoadFill, (util ?? 0) / 100);
        GPcie.Text = s.PcieGen.HasValue ? $"Gen {s.PcieGen} x{s.PcieWidth} · {s.PcieRxMb ?? 0:0} MB/s" : "";
        Show((FrameworkElement)GPcie.Parent, GPcie.Text.Length > 0);

        // warnings (colour only)
        string? warn = null; bool hot = false;
        if (core >= CoreHot) { warn = $"GPU HOT {core:0}°C"; hot = true; }
        else if (core >= CoreWarm) warn = $"GPU WARM {core:0}°C";
        // VRAM headroom: amber when under 0.5 GB is free (Windows may start swapping graphics memory)
        string? vramTip = null;
        if (warn == null && s.Up && VramFreeMib() is double vfree && vfree < VramLowMib)
        { warn = $"LOW VRAM {vfree / 1024:0.0} GB"; vramTip = "Under 0.5 GB of graphics memory is free. Windows may start swapping it, and speed can fall apart."; }
        WarnPill.ToolTip = vramTip;
        WarnPill.Visibility = warn == null ? Visibility.Collapsed : Visibility.Visible;
        if (warn != null)
        {
            var warnColor = hot ? Neon.Red : Neon.Amber;
            WarnText.Text = warn; WarnText.Foreground = Neon.B(warnColor); WarnPill.BorderBrush = Neon.B(warnColor); WarnPill.Background = Neon.B(warnColor, 0.15);
        }

        var chartTok = liveNow ? (s.LiveTokS ?? (_appStreaming ? _appLiveTokS : null) ?? 0) : 0;
        Chart.Add(chartTok, util ?? 0, core ?? 0, _appStreaming && _liveConf is double lc ? lc : -1);
        RenderSide(s, last, liveNow, big, note + (big is > 0 ? Src(bigSrc) : ""), color, label, core, util, power, plimit, vu, vt, warn, hot, queue);

        // today + PC
        TReq.Text = _today.Requests.ToString("N0"); TIn.Text = K(_today.TokensIn); TOut.Text = K(_today.TokensOut);
        TPeak.Text = peak > 0 ? peak.ToString("0") : "–";
        CpuText.Text = $"CPU {_sys.CpuPct:0}%"; SetBar(CpuTrack, CpuFill, _sys.CpuPct / 100);
        RamText.Text = $"RAM {_sys.RamUsedGb:0.0} / {_sys.RamTotalGb:0} GB"; SetBar(RamTrack, RamFill, _sys.RamTotalGb > 0 ? _sys.RamUsedGb / _sys.RamTotalGb : 0);
        SelfText.Text = $"Tired's AI Monitor itself: CPU {_sys.SelfCpuPct:0.0}% · GPU {_sys.SelfGpuPct:0.0}% · {_sys.SelfMemMb:0} MB · reads only" + (s.Note != null && s.Up ? "  ·  " + s.Note : "")
            + (_fmtNotes.Count > 0 && s.Up ? "  ·  ⚠ an engine update changed what it reports: see UNDER THE HOOD" : "");
    }

    static string Short(string version) => version.Length > 24 ? version[..24] + "…" : version;

    /// <summary>"speeds: engine-reported · first word: measured by app" (only the sources that apply).</summary>
    static string SourceLine(RequestStats r)
    {
        var parts = new List<string>();
        if (r.DecodeSrc != StatSource.None) parts.Add("writing: " + r.DecodeSrc.Short());
        if (r.PromptSrc != StatSource.None) parts.Add("reading: " + r.PromptSrc.Short());
        if (r.TtftSrc != StatSource.None) parts.Add("first word: " + r.TtftSrc.Short());
        return parts.Count == 0 ? "" : "Sources (engine = reported by the engine, app = measured by Tired's AI Monitor): " + string.Join(" · ", parts);
    }

    static (Color c1, Color c2) Level(double? v, double warm, double hot) =>
        v >= hot ? (Neon.Amber, Neon.Red) : v >= warm ? (Neon.Green, Neon.Amber) : (Neon.Cyan, Neon.Green);

    static void SetBar(Border track, Border fill, double frac)
    {
        frac = double.IsNaN(frac) ? 0 : Math.Clamp(frac, 0, 1);
        var w = Math.Max(0, track.ActualWidth * frac);
        if (Math.Abs(fill.Width - w) > 0.5) fill.Width = w;
    }

    // ---------------- benchmark ----------------

    public bool AutoBenchmark { get; set; }
    /// <summary>Test aid (--screens=DIR): after a benchmark, draw every results view (each size, both tabs) and the
    /// export card to PNG files, without anyone clicking in the window.</summary>
    public string? ScreensDir { get; set; }
    bool _screensDone;

    /// <summary>Draws the dashboard (with whatever overlay is open) to a PNG in ScreensDir, at 1600 x 1000.</summary>
    async Task ShotAsync(string name)
    {
        Directory.CreateDirectory(ScreensDir!);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Root.UpdateLayout();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(1600, 1000, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(Root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(ScreensDir!, name + ".png"));
        enc.Save(fs);
    }

    async Task SaveScreensAsync(long runId)
    {
        Directory.CreateDirectory(ScreensDir!);
        if (_store.Results(runId).Count == 0) return;   // quality only: QualityScreensAsync draws those
        SetView("speed");
        Task Shot(string name) => ShotAsync(name);
        foreach (var rb in new[] { Sz500, Sz20K, Sz50K, Sz100K })
        {
            if (!_store.Results(runId).Any(x => x.Size == (string)rb.Tag)) continue;   // skipped sizes: RUN INFO says why
            rb.IsChecked = true;
            await Shot($"results-{runId}-{rb.Tag}");
        }
        Sz500.IsChecked = true;
        TabInfo.IsChecked = true; await Shot($"results-{runId}-runinfo");
        TabDetails.IsChecked = true;
        var runs = _store.Runs();
        var receipt = JsonNode.Parse(runs.First(r => r.Id == runId).ReceiptJson);
        var card = Exporter.SaveCard(runId, _store.Results(runId), receipt, FinePrint(receipt, runId));
        File.Copy(card, Path.Combine(ScreensDir!, Path.GetFileName(card)), true);
    }

    void Bench_Click(object sender, RoutedEventArgs e)
    {
        if (_benchRunning) { ShowView(chat: false); ShowOverlay(); return; }
        if (_engine == null || _model.Length == 0) { MessageBox.Show(this, "Connect an AI engine and pick a model first (Settings).", "Tired's AI Monitor"); return; }
        ShowStartPanel();   // speed only, quality only, or both
    }

    async Task StartBenchmarkAsync(bool ask, bool quick = false, string mode = "speed")
    {
        if (_benchRunning) { ShowOverlay(); return; }
        if (_engine == null || _model.Length == 0) { MessageBox.Show(this, "Connect an AI engine and pick a model first (Settings).", "Tired's AI Monitor"); return; }
        if (ask) { ShowStartPanel(); return; }
        ShowView(chat: false);
        _benchRunning = true; BenchButton.IsEnabled = false;
        _benchCts = new CancellationTokenSource();
        ShowOverlay();
        OvTitle.Text = quick ? "QUICK BENCHMARK RUNNING" : mode == "quality" ? "QUALITY CHECK RUNNING" : mode == "both" ? "BENCHMARK + QUALITY RUNNING" : "BENCHMARK RUNNING";
        OvProgressBox.Visibility = Visibility.Visible; OvViews.Visibility = Visibility.Collapsed; OvBottom.Visibility = Visibility.Collapsed;
        foreach (var p in new UIElement[] { OvStart, QBody, SxSBody, CmpBody }) p.Visibility = Visibility.Collapsed;
        OvBody.Visibility = Visibility.Hidden;
        OvCancel.Visibility = Visibility.Visible; OvExport.IsEnabled = false; OvReceipt.IsEnabled = false; OvExport.Visibility = OvReceipt.Visibility = Visibility.Visible;
        var runner = new BenchmarkRunner(_engine, _model, _store, _gpu, _gpuLock, quick, mode);
        runner.Progress += p => Dispatcher.BeginInvoke(() => { OvProgress.Text = p.Text; SetBar(OvTrack, OvFill, p.Fraction); });
        try
        {
            var (runId, _, _) = await Task.Run(() => runner.RunAsync(_benchCts.Token));
            _benchRunning = false; OvCancel.Visibility = Visibility.Collapsed;
            ShowRun(runId);
            if (ScreensDir != null) await SaveScreensAsync(runId);
        }
        catch (Exception ex) { OvProgress.Text = "Benchmark stopped: " + ex.Message; }
        finally
        {
            _benchRunning = false; OvCancel.Visibility = Visibility.Collapsed;
            if (OvTitle.Text.EndsWith("RUNNING")) OvTitle.Text = "BENCHMARK STOPPED";   // ShowRun sets "BENCHMARK #n"
            BenchButton.IsEnabled = _live.Up;
            // the benchmark's own requests are already saved; don't count them again from the engine's record
            if (_engine != null) foreach (var r in (await _engine.ReadLiveAsync(_model, CancellationToken.None)).Requests) _seen.Add(r.Id + r.Time);
        }
    }

    void Results_Click(object sender, RoutedEventArgs e)
    {
        ShowOverlay();
        if (_benchRunning) return;
        OvTitle.Text = "BENCHMARK RESULTS"; OvProgressBox.Visibility = Visibility.Collapsed; OvCancel.Visibility = Visibility.Collapsed;
        var runs = _store.Runs();
        var latest = runs.FirstOrDefault(r => r.Status == "done") ?? runs.FirstOrDefault();
        OvStart.Visibility = Visibility.Collapsed; OvExport.Visibility = OvReceipt.Visibility = Visibility.Visible;
        if (latest == null) { SetView("speed"); OvTable.Text = "No benchmark yet. Press RUN BENCHMARK."; OvExport.IsEnabled = false; OvReceipt.IsEnabled = false; return; }
        ShowRun(latest.Id);
    }

    void ShowOverlay() => Overlay.Visibility = Visibility.Visible;
    void OvClose_Click(object sender, RoutedEventArgs e) => Overlay.Visibility = Visibility.Collapsed;
    void OvCancel_Click(object sender, RoutedEventArgs e) { _benchCts?.Cancel(); OvProgress.Text = "Cancelling after the current request…"; }

    bool _fillingHistory;
    void ShowRun(long runId, long? compareId = null)
    {
        _shownRun = runId;
        var runs = _store.Runs();
        _fillingHistory = true;
        compareId ??= runs.FirstOrDefault(r => r.Id < runId && r.Status == "done")?.Id;
        // compare picker: neon pills, "none" + the 8 most recent other runs (details in the tooltip)
        OvHistory.Children.Clear();
        RadioButton Pill(string text, long tag, string tip)
        {
            var rb = new RadioButton { Content = text, Tag = tag, GroupName = "cmp", Style = (Style)FindResource("SizePill"), FontSize = 13, ToolTip = tip, IsChecked = tag == (compareId ?? 0) };
            rb.Checked += OvHistory_Changed;
            OvHistory.Children.Add(rb);
            return rb;
        }
        Pill("none", 0L, "Show this run on its own");
        foreach (var r in runs.Where(r => r.Id != runId).Take(8))
            Pill($"#{r.Id} · {r.Started[5..16]}" + (r.Status == "done" ? "" : $" ({r.Status})"), r.Id, $"#{r.Id}  {r.Started}  {r.Status}\n{Summary(r.ReceiptJson)}");
        _fillingHistory = false;

        var stats = _store.Results(runId);
        var cmp = compareId is > 0 ? _store.Results(compareId.Value) : new List<BenchStat>();
        var receipt = JsonNode.Parse(runs.First(r => r.Id == runId).ReceiptJson);
        _shownStats = stats; _cmpStats = cmp; _cmpId = compareId; _shownSkipped = receipt?["method"]?["sizes_skipped"] as JsonObject;
        UpdateDials();
        FillCharts(OvWrite, OvRead, stats, cmp, compareId);
        OvTable.Text = Table(stats, cmp);
        OvInfo.Text = RunInfo(receipt);
        OvFine.Text = FinePrint(receipt, runId);
        OvTitle.Text = $"BENCHMARK #{runId}" + (receipt?["status"]?.GetValue<string>() is { } st && st != "done" ? $"  ({st})" : "");
        OvExport.IsEnabled = stats.Count > 0 || QualityOf(receipt) != null; OvReceipt.IsEnabled = true; OvExport.Visibility = OvReceipt.Visibility = Visibility.Visible;
        if (!_benchRunning) OvCancel.Visibility = Visibility.Collapsed;
        OvProgressBox.Visibility = Visibility.Collapsed;
        ShowRunQuality(runId, receipt, stats.Count > 0);
    }

    // ---------- results screen: dials for one prompt size ----------
    List<BenchStat> _shownStats = new(), _cmpStats = new();
    JsonObject? _shownSkipped;   // size -> why it was skipped (context too small)
    long? _cmpId;
    string _size = "short";

    void Size_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string s }) { _size = s; if (IsLoaded) UpdateDials(); }
    }

    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (PaneDetails == null || PaneInfo == null) return;
        var details = TabDetails.IsChecked == true;
        PaneDetails.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
        PaneInfo.Visibility = details ? Visibility.Collapsed : Visibility.Visible;
    }

    static double NiceCeil(double v)
    {
        if (v <= 0) return 1;
        var p = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10 }) if (m * p >= v) return m * p;
        return 10 * p;
    }

    static string Pct(double now, double? before, bool lowerBetter = false)
    {
        if (before is not > 0) return "";
        var d = (now - before.Value) / before.Value * 100;
        if (lowerBetter) d = -d;
        return $"{(d >= 0 ? "+" : "")}{d:0.0}%";
    }

    void UpdateDials()
    {
        foreach (var rb in new[] { Sz500, Sz20K, Sz50K, Sz100K })
        {
            rb.IsEnabled = _shownStats.Any(s => s.Size == (string)rb.Tag);
            var why = _shownSkipped?[(string)rb.Tag]?.ToString();
            rb.ToolTip = rb.IsEnabled ? null : why != null ? "Skipped: " + why : "Not run";
            ToolTipService.SetShowOnDisabled(rb, true);
        }
        var c = _shownStats.FirstOrDefault(s => s.Size == _size && s.Kind == "cold");
        var w = _shownStats.FirstOrDefault(s => s.Size == _size && s.Kind == "warm");
        var pc = _cmpStats.FirstOrDefault(s => s.Size == _size && s.Kind == "cold");
        // one scale for all sizes, so switching sizes shows the real difference
        double wMax = NiceCeil(_shownStats.Select(s => s.Write.Max).DefaultIfEmpty(1).Max() * 1.05);
        double rMax = NiceCeil(_shownStats.Where(s => s.Read != null).Select(s => s.Read!.Max).DefaultIfEmpty(1).Max() * 1.05);
        string vs = _cmpId is > 0 ? $"#{_cmpId}" : "";
        if (c == null)
        {
            var skippedWhy = _shownSkipped?[_size]?.ToString();
            DWrite.Set("WRITING SPEED", 0, "–", "TOK/S", skippedWhy != null ? "skipped: " + skippedWhy : "no result for this size", Neon.Cyan, Neon.Violet);
            DRead.Set("READING SPEED", 0, "–", "PROMPT TOK/S", "", Neon.Green, Neon.Cyan);
            DTtft.Text = "–"; DTtftWarm.Text = " –"; DTtftSub.Text = " ";
            return;
        }
        var wsub = $"warm {w?.Write.Avg ?? 0:0} (white tick)\n±{c.Write.Sd:0} · slowest {c.Write.Min:0}, fastest {c.Write.Max:0}" +
                   (pc != null ? $"\nvs {vs}: {Pct(c.Write.Avg, pc.Write.Avg)}" : "");
        DWrite.Set("WRITING SPEED", c.Write.Avg / wMax, c.Write.Avg.ToString("0"), "TOK/S · COLD", wsub, Neon.Cyan, Neon.Violet,
            w != null ? w.Write.Avg / wMax : null);
        if (c.Read != null)
        {
            var rsub = $"±{c.Read.Sd:N0} · slowest {c.Read.Min:N0}, fastest {c.Read.Max:N0}" +
                       (pc?.Read != null ? $"\nvs {vs}: {Pct(c.Read.Avg, pc.Read.Avg)}" : "");
            DRead.Set("READING SPEED", c.Read.Avg / rMax, c.Read.Avg.ToString("N0"), "PROMPT TOK/S · COLD", rsub, Neon.Green, Neon.Cyan);
        }
        else DRead.Set("READING SPEED", 0, "–", "PROMPT TOK/S", "", Neon.Green, Neon.Cyan);
        DTtft.Text = c.Ttft.Avg.ToString(c.Ttft.Avg < 10 ? "0.00" : "0.0");
        DTtftWarm.Text = w != null ? $" {w.Ttft.Avg:0.00} s" : " –";
        DTtftSub.Text = $"{c.PromptTokens:N0}-token prompt · ±{c.Ttft.Sd:0.00} s over {c.N} runs" +
                        (pc != null ? $" · vs {vs}: {Pct(c.Ttft.Avg, pc.Ttft.Avg, true)}" : "");
    }

    static string RunInfo(JsonNode? r)
    {
        if (r == null) return "";
        var sb = new StringBuilder();
        var e = r["engine"]; var h = r["hardware"]; var m = r["method"]; var g = r["gpu_during_run"];
        string Opt(string label, JsonNode? v) => v == null || v.ToString().Length == 0 ? "" : $"   {label} {v}";
        sb.AppendLine($"Date      {r["date"]}    status: {r["status"]}    {r["app"]}" + (r["quick"]?.GetValue<bool>() == true ? "    (quick)" : ""));
        sb.AppendLine($"Model     {ModelName(e)}" + Opt("base", e?["base"]) + Opt("quant", e?["quant"]) + Opt("preset", e?["preset"]) + Opt("digest", e?["model_digest_sha256"]));
        sb.AppendLine($"Engine    {EngineName(e)} {e?["version"]}" + Opt("at", e?["base_url"]) + Opt("context", e?["context"]) + Opt("KV", e?["kv_cache"]) + Opt("drafting", e?["drafting"]) + Opt("effort", e?["effort"]));
        sb.AppendLine($"Hardware  {h?["gpu"]}" + Opt("driver", h?["driver"]) + Opt("read via", h?["gpu_source"]) + Opt("VRAM GB", h?["vram_gb"]) + $"   {h?["cpu"]}   {h?["ram_gb"]} GB RAM");
        sb.AppendLine($"Method    {m?["runs_per_size"]} cold + {m?["runs_per_size"]} warm per size, {m?["answer_tokens"]}-token answers, temperature {m?["temperature"]}, thinking {m?["thinking"]}" +
                      (r["model_load_s"] is { } ls ? $", model load {ls} s" : ""));
        if (m?["sizes_skipped"] is JsonObject sk && sk.Count > 0)
            foreach (var kv in sk) sb.AppendLine($"Skipped   {BenchmarkRunner.SizeLabel.GetValueOrDefault(kv.Key, kv.Key)} tokens: {kv.Value}");
        if (r["number_sources"] is JsonObject ns)
            sb.AppendLine($"Sources   writing: {ns["writing"]} · reading: {ns["reading"]} · first word: {ns["first_token"]} · token counts: {ns["tokens"]}");
        string MAM(string k) { var o = g?[k]; return o?["avg"] != null ? $"{o["min"]}–{o["max"]} (avg {o["avg"]})" : "n/a"; }
        sb.AppendLine($"GPU run   core {MAM("gpu_core_c")} °C · clock {MAM("gpu_core_clock_mhz")} MHz · power {MAM("gpu_power_w")} W · fan {MAM("gpu_fan_pct")} % · load {MAM("gpu_util_pct")} %");
        sb.AppendLine("Files");
        foreach (var f in e?["model_files"]?.AsArray() ?? new JsonArray())
            sb.AppendLine($"  {f?["file"],-48} {(f?["bytes"]?.GetValue<long>() ?? 0) / 1048576.0,10:N0} MB  sha256 {f?["sha256"]}");
        // launch command: one flag (and its value) per line, so nothing wraps in the middle of a flag name
        if (e?["launch_args"] is JsonArray { Count: > 0 }) sb.AppendLine("Launch");
        var args = e?["launch_args"]?.AsArray().Select(a => a?.ToString() ?? "").ToList() ?? new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            var line = args[i];
            if (line.StartsWith("--") && i + 1 < args.Count && !args[i + 1].StartsWith("--")) line += " " + args[++i];
            sb.AppendLine("  " + line);
        }
        return sb.ToString();
    }

    static string Summary(string json)
    {
        try
        {
            var j = JsonNode.Parse(json);
            var e = j?["engine"];
            return $"{ModelName(e)} · {EngineName(e)} {e?["version"]} · driver {j?["hardware"]?["driver"]}";
        }
        catch { return ""; }
    }

    /// <summary>Receipts made before the general version (Strata only) have engine.name; newer ones engine.engine.</summary>
    static string EngineName(JsonNode? e) => e?["engine"]?.ToString() ?? e?["name"]?.ToString() ?? "Strata";
    static string ModelName(JsonNode? e) => e?["display_name"]?.ToString() is { Length: > 0 } d ? d : Engines.ShortModel(e?["model"]?.ToString() ?? "");

    void OvHistory_Changed(object sender, RoutedEventArgs e)
    {
        if (_fillingHistory || _shownRun == null || sender is not RadioButton { Tag: long id }) return;
        ShowRun(_shownRun.Value, id);
    }

    static void FillCharts(BenchChart write, BenchChart read, List<BenchStat> stats, List<BenchStat> cmp, long? compareId)
    {
        write.Groups = new(); read.Groups = new();
        var prev = Color.FromRgb(0x5F, 0x7A, 0x96);
        foreach (var size in BenchmarkRunner.Sizes)
        {
            var label = BenchmarkRunner.SizeLabel[size] + " tokens";
            var wg = new BenchChart.Group(label, new());
            var rg = new BenchChart.Group(label, new());
            if (stats.FirstOrDefault(x => x.Size == size && x.Kind == "cold") is { } c)
            {
                wg.Bars.Add(new("cold", c.Write.Avg, c.Write.Min, c.Write.Max, Neon.Cyan));
                if (c.Read != null) rg.Bars.Add(new("cold", c.Read.Avg, c.Read.Min, c.Read.Max, Neon.Cyan));
            }
            if (stats.FirstOrDefault(x => x.Size == size && x.Kind == "warm") is { } w)
                wg.Bars.Add(new("warm", w.Write.Avg, w.Write.Min, w.Write.Max, Neon.Violet));
            if (compareId is > 0 && cmp.FirstOrDefault(x => x.Size == size && x.Kind == "cold") is { } pc)
            {
                wg.Bars.Add(new($"#{compareId} cold", pc.Write.Avg, pc.Write.Min, pc.Write.Max, prev));
                if (pc.Read != null) rg.Bars.Add(new($"#{compareId} cold", pc.Read.Avg, pc.Read.Min, pc.Read.Max, prev));
            }
            if (wg.Bars.Count > 0) write.Groups.Add(wg);
            if (rg.Bars.Count > 0) read.Groups.Add(rg);
        }
        write.Title = "WRITING SPEED  tok/s · cyan cold, violet warm" + (compareId is > 0 ? $", grey #{compareId} cold" : "") + " · bars min–max";
        read.Title = "READING SPEED  prompt tok/s, cold" + (compareId is > 0 ? $" · grey #{compareId}" : "");
        write.Refresh(); read.Refresh();
    }

    static string Table(List<BenchStat> stats, List<BenchStat> cmp)
    {
        static string Pm(Spread s, string f) => $"{s.Avg.ToString(f)} ±{s.Sd.ToString(f)}";
        static string Delta(double now, double? before, bool lowerBetter = false)
        {
            if (before is not > 0) return "";
            var d = (now - before.Value) / before.Value * 100;
            if (lowerBetter) d = -d;
            return $" ({(d >= 0 ? "+" : "")}{d:0.0}%)";
        }
        var sb = new StringBuilder();
        sb.AppendLine("SIZE   PROMPT   WRITE cold          WRITE warm        READ cold               FIRST TOKEN cold    warm");
        foreach (var size in BenchmarkRunner.Sizes)
        {
            var c = stats.FirstOrDefault(x => x.Size == size && x.Kind == "cold");
            var w = stats.FirstOrDefault(x => x.Size == size && x.Kind == "warm");
            if (c == null && w == null) continue;
            var pc = cmp.FirstOrDefault(x => x.Size == size && x.Kind == "cold");
            var writeCol = c == null ? "–" : Pm(c.Write, "0") + Delta(c.Write.Avg, pc?.Write.Avg);
            var ww = w == null ? "–" : Pm(w.Write, "0");
            var rc = c?.Read == null ? "–" : Pm(c.Read, "N0") + Delta(c.Read.Avg, pc?.Read?.Avg);
            var tc = c == null ? "–" : $"{c.Ttft.Avg:0.00} s" + Delta(c.Ttft.Avg, pc?.Ttft.Avg, true);
            var tw = w == null ? "–" : $"{w.Ttft.Avg:0.00} s";
            sb.AppendLine($"{BenchmarkRunner.SizeLabel[size],-6} {(c ?? w)!.PromptTokens,7:N0}  {writeCol,-19} {ww,-17} {rc,-23} {tc,-19} {tw}");
        }
        sb.Append("± = standard deviation over the runs; (%) = change against the compared run (positive = better).");
        return sb.ToString();
    }

    static string FinePrint(JsonNode? r, long runId)
    {
        if (r == null) return "";
        var e = r["engine"]; var h = r["hardware"]; var m = r["method"];
        string Q(JsonNode? v, string before = "", string after = "") => v == null || v.ToString().Length == 0 ? "" : before + v + after;
        var sources = r["number_sources"] is JsonObject ns
            ? $"Writing speed: {ns["writing"]}; reading speed: {ns["reading"]}; first word: {ns["first_token"]}."
            : "Speeds are the engine's own timings.";
        return $"Run #{runId}, {r["date"]}. {ModelName(e)}{Q(e?["quant"], " (", ")")} on {EngineName(e)}{Q(e?["version"], " ")}" +
               $"{Q(e?["context"], ", context ")}{Q(e?["kv_cache"], ", KV ")}{Q(e?["drafting"], ", drafting ")}. " +
               $"{h?["gpu"]}{Q(h?["driver"], ", driver ")}, {h?["cpu"]}, {h?["ram_gb"]} GB RAM. " +
               $"{m?["runs_per_size"]} cold + {m?["runs_per_size"]} warm runs per size, {m?["answer_tokens"]}-token answers, thinking off, " +
               $"Pride and Prejudice excerpts (public domain). {sources}";
    }

    void OvReceipt_Click(object sender, RoutedEventArgs e)
    {
        if (_shownRun == null) return;
        var f = Directory.Exists(Paths.Receipts) ? Directory.GetFiles(Paths.Receipts, $"bench-{_shownRun:D4}-*.json").FirstOrDefault() : null;
        if (f != null) Process.Start(new ProcessStartInfo("notepad.exe", $"\"{f}\"") { UseShellExecute = true });
    }

    void OvExport_Click(object sender, RoutedEventArgs e)
    {
        if (_shownRun == null) return;
        try
        {
            var runs = _store.Runs();
            var receipt = JsonNode.Parse(runs.First(r => r.Id == _shownRun).ReceiptJson);
            var path = Exporter.SaveCard(_shownRun.Value, _store.Results(_shownRun.Value), receipt, FinePrint(receipt, _shownRun.Value));
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, "Export failed: " + ex.Message, "Tired's AI Monitor"); }
    }
}
