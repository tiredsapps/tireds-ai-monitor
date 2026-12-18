using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using AIMonitor.Services;
using AIMonitor.Services.Engines;

namespace AIMonitor;

/// <summary>🔬 UNDER THE HOOD: what the engine itself reports about how it runs the model. The expert hit rate, MTP
/// drafts and KV cache hits of the last real reply (not tests), where each part of the model lives (RAM → graphics card →
/// engine), the last reply's reading and writing, the recent writing band, VRAM headroom, and the engine's build. A dial
/// or row the engine doesn't report is hidden; nothing is estimated. Built in code, refreshed with the dashboard.</summary>
public partial class MainWindow
{
    Viewbox? _hood;
    BigDial _hdExpert = null!, _hdMtp = null!, _hdKv = null!;
    Border _hcExpert = null!, _hcMtp = null!, _hcKv = null!, _hcNone = null!, _hFlow = null!, _hVramCard = null!, _hBandCard = null!, _hLastCard = null!;
    TextBlock _hSub = null!, _hNone = null!, _hFlowNote = null!, _hExpertsLine = null!, _hVramBig = null!, _hVramNote = null!, _hBandBig = null!, _hBandNote = null!, _hNotes = null!;
    StackPanel _hRam = null!, _hGpu = null!, _hEng = null!, _hLast = null!, _hBuild = null!;
    Grid _hSplit = null!, _hMain = null!;
    Border _hVramFill = null!;
    Grid _hVramGrid = null!;
    Canvas _hBandBars = null!;

    /// <summary>Replies that are real use (chat, other apps), not AI Monitor's own tests: keys "id+time".</summary>
    readonly HashSet<string> _realKeys = new();
    /// <summary>This app's own replies on engines that keep no record of requests (newest last).</summary>
    readonly List<RequestStats> _realApp = new();
    StatsFormat _fmt = StatsFormat.Load();
    List<string> _fmtNotes = new();
    /// <summary>Test aid (--hood-test only): pretend the card has this much VRAM free, to check the warning.</summary>
    public static double? VramFreeOverrideMib;
    public const double VramLowMib = 512;                   // under 0.5 GB free: amber (0.7 GB free still runs fine on a 16 GB card)

    void ShowHood_Click(object s, RoutedEventArgs e) => ShowHood();

    public void ShowHood()
    {
        BuildHood();
        ChatView.Visibility = Visibility.Collapsed; DashView.Visibility = Visibility.Collapsed; HideShootout();
        _hood!.Visibility = Visibility.Visible;
        RenderHood();
    }

    void HideHood() { if (_hood != null) _hood.Visibility = Visibility.Collapsed; }
    bool HoodShown => _hood?.Visibility == Visibility.Visible;

    /// <summary>Remember a reply as real use (called for chat replies and for other apps' requests seen while no test runs).</summary>
    void NoteRealReply(RequestStats r, bool fromApp)
    {
        _realKeys.Add(r.Id + r.Time);
        if (fromApp && _engine?.Caps.RecentRequests != true) { _realApp.Add(r); if (_realApp.Count > 30) _realApp.RemoveAt(0); }
    }

    /// <summary>The real replies, newest first: the engine's own fresh records where it keeps them (they carry the
    /// engine's per-reply numbers), else this app's.</summary>
    List<RequestStats> RealReplies()
    {
        var l = new List<RequestStats>();
        if (_engine?.Caps.RecentRequests == true) l.AddRange(_live.Requests.Where(r => _realKeys.Contains(r.Id + r.Time)));
        else l.AddRange(_realApp);
        return l.Where(r => r.OutputTokens > 1).OrderByDescending(r => r.Time).ToList();
    }

    /// <summary>Free VRAM now, in MiB: this app's own reading of the card, else the engine's.</summary>
    double? VramFreeMib()
    {
        if (VramFreeOverrideMib is double o) return o;
        long? used = _gpu?.VramUsed ?? (_live.GpuMemTotal > 0 ? _live.GpuMemUsed : null), total = _gpu?.VramTotal ?? (_live.GpuMemTotal > 0 ? _live.GpuMemTotal : null);
        return used is long u && total is long t && t > 0 ? Math.Max(0, t - u) / 1048576.0 : null;
    }
    double? VramTotalMib() => (_gpu?.VramTotal ?? (_live.GpuMemTotal > 0 ? _live.GpuMemTotal : null)) / 1048576.0;

    /// <summary>The update watchdog's stats-format check: which stats this engine version reports (see StatsFormat).</summary>
    void CheckStatsFormat()
    {
        if (!_live.Up || _engine == null || _live.Version.Length == 0) return;
        var i = _live.Insight; var reqs = _live.Requests;
        var present = new List<string>();
        void P(string k, bool on) { if (on) present.Add(k); }
        P("expert_hit", reqs.Any(r => r.ExpertHit != null)); P("mtp", reqs.Any(r => r.DraftsOffered > 0)); P("kv_hit", reqs.Any(r => r.KvHit != null));
        P("expert_slots", i.ExpertSlots != null); P("arena", i.ArenaMib != null); P("ple", i.PleMib != null); P("kv_ram", i.KvCellsTotal != null);
        P("vram_free", i.VramFreeAtLoadMib != null); P("workers", i.CpuWorkers != null); P("cuda", i.Cuda != null); P("draft_head", i.DraftHeadMib != null);
        P("placement", i.ModelBytes != null || i.ExpertCacheMib != null);
        try { _fmtNotes = _fmt.Check(_engine.Kind, _live.Version, present, hadReply: reqs.Count > 0); }
        catch (Exception ex) { App.LogError("stats format check", ex); }
    }

    // ---------------- building the view ----------------

    static Border Box(UIElement child, string border = "#337FC8FF", double pad = 18) => new()
    {
        CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), BorderBrush = Br(border), Background = Br("#0FFFFFFF"),
        Padding = new Thickness(pad), Child = child, Margin = new Thickness(0, 0, 18, 0),
    };

    static TextBlock Spaced(string s, string color = "#6FA8D8", double size = 15) =>
        new() { Text = string.Join(" ", s.ToCharArray()).Replace("   ", "  "), FontFamily = new FontFamily("Bahnschrift"), FontSize = size, Foreground = Br(color), Margin = new Thickness(0, 0, 0, 8) };

    void BuildHood()
    {
        if (_hood != null) return;
        var root = new Grid { Width = 1600, Height = 1000 };
        root.Background = new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(0x0B, 0x1A, 0x36), 0), new(Color.FromRgb(0x05, 0x07, 0x0F), 0.55), new(Color.FromRgb(0x14, 0x0A, 0x26), 1) }, new Point(0, 0), new Point(1, 1));
        var main = _hMain = new Grid { Margin = new Thickness(32, 22, 32, 18) };
        foreach (var h in new[] { 64.0, 296, 292, 0 }) main.RowDefinitions.Add(new RowDefinition { Height = h > 0 ? new GridLength(h) : new GridLength(1, GridUnitType.Star) });
        root.Children.Add(main);

        // header
        var top = new DockPanel { LastChildFill = false };
        var title = Tx("🔬 UNDER THE HOOD", 28, "#7FF3FF", bahn: true); title.VerticalAlignment = VerticalAlignment.Center;
        title.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 16, Color = Neon.Cyan, Opacity = 0.85 };
        top.Children.Add(title);
        _hSub = Tx("", 14, "#7F9BB8"); _hSub.VerticalAlignment = VerticalAlignment.Center; _hSub.Margin = new Thickness(22, 6, 0, 0);
        top.Children.Add(_hSub);
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(Btn("◀ CHAT", (_, _) => ShowView(chat: true)));
        right.Children.Add(Btn("DASHBOARD", (_, _) => ShowView(chat: false)));
        DockPanel.SetDock(right, Dock.Right); top.Children.Add(right);
        main.Children.Add(top);

        // row 1: the three dials
        var dials = new Grid { Margin = new Thickness(0, 10, 0, 14) };
        dials.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
        dials.ColumnDefinitions.Add(new ColumnDefinition());
        dials.ColumnDefinitions.Add(new ColumnDefinition());
        Border DialCard(BigDial d, int col, string tip, out Border card)
        {
            card = Box(d, "#447FC8FF", 10);
            card.ToolTip = tip; ToolTipService.SetInitialShowDelay(card, 150);
            Grid.SetColumn(card, col); dials.Children.Add(card);
            return card;
        }
        _hdExpert = new BigDial { SubScale = 0.054 }; _hdMtp = new BigDial { SubScale = 0.054 }; _hdKv = new BigDial { SubScale = 0.054 };
        DialCard(_hdExpert, 0, "How often the part of the model it needs is already on the graphics card. Higher = faster.", out _hcExpert);
        DialCard(_hdMtp, 1, "How often the speed-up guesses pay off.", out _hcMtp);
        DialCard(_hdKv, 2, "How often the model's short-term memory of this chat (the KV cache) was read from the graphics card instead of RAM. Higher = faster.", out _hcKv);
        _hNone = Tx("", 16, "#9FC4E8"); _hNone.VerticalAlignment = VerticalAlignment.Center;
        _hcNone = Box(_hNone, "#337FC8FF", 26); _hcNone.Margin = new Thickness(0); Grid.SetColumnSpan(_hcNone, 3); _hcNone.Visibility = Visibility.Collapsed; dials.Children.Add(_hcNone);
        Grid.SetRow(dials, 1); main.Children.Add(dials);

        // row 2: where the model lives
        var flow = new StackPanel();
        var fh = new DockPanel(); fh.Children.Add(Spaced("WHERE THE MODEL LIVES"));
        _hFlowNote = Tx("", 12.5, "#4D6A88"); _hFlowNote.HorizontalAlignment = HorizontalAlignment.Right; DockPanel.SetDock(_hFlowNote, Dock.Right); fh.Children.Insert(0, _hFlowNote);
        flow.Children.Add(fh);
        var boxes = new Grid();
        foreach (var w in new[] { 1.0, 0.12, 1.15, 0.12, 0.9 }) boxes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        StackPanel Part(int col, string head, string color)
        {
            var sp = new StackPanel(); sp.Children.Add(Spaced(head, color, 14));
            var b = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1.5), Background = Br("#10FFFFFF"), Padding = new Thickness(14, 10, 14, 10), Child = sp };
            b.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)) { Opacity = 0.65 };
            b.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 14, Color = (Color)ColorConverter.ConvertFromString(color), Opacity = 0.35 };
            Grid.SetColumn(b, col); boxes.Children.Add(b);
            return sp;
        }
        _hRam = Part(0, "RAM", "#B44DFF");
        _hGpu = Part(2, "GRAPHICS CARD", "#00E5FF");
        _hEng = Part(4, "ENGINE", "#39FF9E");
        foreach (var c in new[] { 1, 3 })
        {
            var arrow = Tx("➜", 34, "#7FF3FF", bahn: true); arrow.HorizontalAlignment = HorizontalAlignment.Center; arrow.VerticalAlignment = VerticalAlignment.Center;
            arrow.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 12, Color = Neon.Cyan, Opacity = 0.9 };
            Grid.SetColumn(arrow, c); boxes.Children.Add(arrow);
        }
        flow.Children.Add(boxes);
        _hExpertsLine = Tx("", 14, "#9FC4E8"); _hExpertsLine.Margin = new Thickness(0, 12, 0, 6);
        flow.Children.Add(_hExpertsLine);
        _hSplit = new Grid { Height = 14 };
        flow.Children.Add(_hSplit);
        _hFlow = Box(flow, "#337FC8FF", 18); _hFlow.Margin = new Thickness(0, 0, 0, 14);
        Grid.SetRow(_hFlow, 2); main.Children.Add(_hFlow);

        // row 3: last real reply · decode band + VRAM · engine & build
        var bottom = new Grid();
        foreach (var w in new[] { 1.15, 1.0, 1.0 }) bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        _hLast = new StackPanel();
        var lastSp = new StackPanel(); lastSp.Children.Add(Spaced("LAST REAL REPLY")); lastSp.Children.Add(_hLast);
        _hLastCard = Box(lastSp); Grid.SetColumn(_hLastCard, 0); bottom.Children.Add(_hLastCard);

        var mid = new Grid(); mid.RowDefinitions.Add(new RowDefinition()); mid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) }); mid.RowDefinitions.Add(new RowDefinition());
        var band = new StackPanel(); band.Children.Add(Spaced("RECENT DECODE BAND"));
        _hBandBig = Tx("", 26, "#FFFFFF", bahn: true); band.Children.Add(_hBandBig);
        _hBandNote = Tx("", 12.5, "#7F9BB8"); band.Children.Add(_hBandNote);
        _hBandBars = new Canvas { Height = 30, Margin = new Thickness(0, 6, 0, 0), ClipToBounds = true }; band.Children.Add(_hBandBars);
        _hBandCard = Box(band, pad: 14); _hBandCard.Margin = new Thickness(0);
        _hBandCard.ToolTip = "The slowest and fastest writing speed of your last 10 real replies (replies under 16 tokens are left out: too short to time well). Engine-reported where the engine reports it.";
        mid.Children.Add(_hBandCard);
        var vram = new StackPanel(); vram.Children.Add(Spaced("VRAM HEADROOM"));
        _hVramBig = Tx("", 26, "#FFFFFF", bahn: true); vram.Children.Add(_hVramBig);
        var track = new Border { Height = 10, CornerRadius = new CornerRadius(5), Background = Br("#14FFFFFF"), Margin = new Thickness(0, 6, 0, 4) };
        _hVramFill = new Border { CornerRadius = new CornerRadius(5) };
        _hVramGrid = new Grid();   // two star columns (used : free), so the fill is exactly the in-use share of the track
        _hVramGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) });
        _hVramGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _hVramGrid.Children.Add(_hVramFill);
        track.Child = _hVramGrid; vram.Children.Add(track);
        _hVramNote = Tx("", 12.5, "#7F9BB8"); vram.Children.Add(_hVramNote);
        _hVramCard = Box(vram, pad: 14); _hVramCard.Margin = new Thickness(0);
        _hVramCard.ToolTip = "Free graphics-card memory right now (measured by Tired's AI Monitor). Under 0.5 GB, Windows may start swapping graphics memory, and speed can fall apart.";
        Grid.SetRow(_hVramCard, 2); mid.Children.Add(_hVramCard);
        Grid.SetColumn(mid, 1); mid.Margin = new Thickness(0, 0, 18, 0); bottom.Children.Add(mid);

        _hBuild = new StackPanel();
        var bsp = new StackPanel(); bsp.Children.Add(Spaced("ENGINE & BUILD")); bsp.Children.Add(_hBuild);
        var bcard = Box(bsp); bcard.Margin = new Thickness(0); Grid.SetColumn(bcard, 2); bottom.Children.Add(bcard);
        Grid.SetRow(bottom, 3); main.Children.Add(bottom);

        _hNotes = Tx("", 12, "#C9A06A"); _hNotes.VerticalAlignment = VerticalAlignment.Bottom; _hNotes.Margin = new Thickness(36, 0, 36, 2);
        root.Children.Add(_hNotes);

        _hood = new Viewbox { Stretch = Stretch.Uniform, Child = root, Visibility = Visibility.Collapsed };
        ((Grid)Content).Children.Add(_hood);
    }

    // ---------------- filling it in ----------------

    static string Size(double? mib) => mib is not double m ? "" : m >= 1024 ? $"{m / 1024:0.0} GB" : $"{m:0} MB";
    static string KCells(int n) => n >= 1024 && n % 1024 == 0 ? $"{n / 1024}K" : n.ToString("N0");

    static Grid KV(string key, string value, string? tip = null, string color = "#FFFFFF")
    {
        var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        var k = Tx(key, 14, "#9FC4E8"); k.TextWrapping = TextWrapping.NoWrap; k.TextTrimming = TextTrimming.CharacterEllipsis; k.Margin = new Thickness(0, 0, 90, 0);
        var v = Tx(value, 15, color, bahn: true); v.HorizontalAlignment = HorizontalAlignment.Right; v.TextWrapping = TextWrapping.NoWrap;
        g.Children.Add(k); g.Children.Add(v);
        if (tip != null) { g.ToolTip = tip; g.Background = Brushes.Transparent; }
        return g;
    }

    public void RenderHood()
    {
        if (_hood == null) return;
        var s = _live; var ins = s.Insight; var kind = _engine?.Kind ?? "";
        var name = _engine == null ? "No engine" : Engines.NameOf(kind);
        _hSub.Text = _engine == null ? "No AI engine set · connect one in Settings to see inside it"
                   : !s.Up ? $"{name} isn't running · start the AI to see inside it"
                   : $"{name} {Short(s.Version)}{(ins.Preset is { Length: > 0 } p ? " · " + p : "")} · only what the engine itself reports, nothing estimated";
        var real = RealReplies();
        var last = real.FirstOrDefault();

        // --- the dials: shown only when the engine reports the number (a record with it), or may still report it
        bool reportsHits = s.Requests.Any(r => r.ExpertHit != null) || real.Any(r => r.ExpertHit != null);
        bool reportsMtp = s.Requests.Any(r => r.DraftsOffered > 0) || real.Any(r => r.DraftsOffered > 0);
        bool reportsKv = s.Requests.Any(r => r.KvHit != null) || real.Any(r => r.KvHit != null);
        bool noReplyYet = s.Up && s.Requests.Count == 0 && real.Count == 0;
        bool expectHits = kind is "Strata" or "Basalt" && ins.ExpertsTotal != null && !_fmtNotes.Any(n => n.Contains("expert hit"));
        bool expectMtp = s.Drafting is { Length: > 0 } d && d != "off" && !_fmtNotes.Any(n => n.Contains("MTP drafts"));
        bool expectKv = kind == "Strata" && ins.KvCellsTotal is int kt && ins.KvCellsVram < kt && !_fmtNotes.Any(n => n.Contains("KV cache hit"));
        bool showHits = s.Up && (reportsHits || noReplyYet && expectHits), showMtp = s.Up && (reportsMtp || noReplyYet && expectMtp), showKv = s.Up && (reportsKv || noReplyYet && expectKv);

        string Avg(Func<RequestStats, double?> f) { var xs = real.Take(10).Select(f).OfType<double>().ToList(); return xs.Count > 1 ? $"{100 * xs.Average():0.0}% over the last {xs.Count} replies" : ""; }
        double? AvgF(Func<RequestStats, double?> f) { var xs = real.Take(10).Select(f).OfType<double>().ToList(); return xs.Count > 1 ? xs.Average() : null; }
        if (showHits)
        {
            var hit = real.FirstOrDefault(r => r.ExpertHit != null);
            var h = hit?.ExpertHit;
            var sub = hit == null ? "waiting for a real reply" : $"last reply{(hit.PcieShare is > 0 ? $" · +{100 * hit.PcieShare:0.0}% read over PCIe" : "")}" + (Avg(r => r.ExpertHit) is { Length: > 0 } a ? "\n" + a : "");
            var (c1, c2) = h is < 0.9 ? (Neon.Amber, Neon.Red) : (Neon.Cyan, Neon.Green);
            _hdExpert.Set("EXPERT HIT", h ?? 0, h is double hv ? $"{100 * hv:0.0}" : "–", "%", sub, c1, c2, AvgF(r => r.ExpertHit));
        }
        if (showMtp)
        {
            var mr = real.FirstOrDefault(r => r.DraftsOffered > 0);
            double? frac = mr != null ? (double)(mr.DraftsAccepted ?? 0) / mr.DraftsOffered!.Value : null;
            var sub = mr == null ? "waiting for a real reply" : $"{mr.DraftsAccepted:N0} accepted of {mr.DraftsOffered:N0} drafted" + (Avg(r => r.DraftsOffered > 0 ? (double)(r.DraftsAccepted ?? 0) / r.DraftsOffered : null) is { Length: > 0 } a ? "\n" + a : "");
            _hdMtp.Set("MTP ACCEPT", frac ?? 0, frac is double f ? $"{100 * f:0}" : "–", "%", sub, Neon.Blue, Neon.Pink, AvgF(r => r.DraftsOffered > 0 ? (double)(r.DraftsAccepted ?? 0) / r.DraftsOffered : null));
        }
        if (showKv)
        {
            var kr = real.FirstOrDefault(r => r.KvHit != null);
            var sub = kr == null ? "waiting for a real reply" : "last reply · read from the card" + (Avg(r => r.KvHit) is { Length: > 0 } a ? "\n" + a : "");
            _hdKv.Set("KV HIT", kr?.KvHit ?? 0, kr?.KvHit is double k ? $"{100 * k:0.0}" : "–", "%", sub, Neon.Violet, Neon.Cyan, AvgF(r => r.KvHit));
        }
        Show(_hcExpert, showHits); Show(_hcMtp, showMtp); Show(_hcKv, showKv);
        // the visible dials share the row
        var grid = (Grid)_hcExpert.Parent;
        int col = 0;
        Border? lastDial = null;
        foreach (var c in new[] { _hcExpert, _hcMtp, _hcKv }) if (c.Visibility == Visibility.Visible) { Grid.SetColumn(c, col++); c.Margin = new Thickness(0, 0, 18, 0); lastDial = c; }
        if (lastDial != null) lastDial.Margin = new Thickness(0);     // the row ends flush with the panels below
        for (int i = 0; i < 3; i++) grid.ColumnDefinitions[i].Width = i < col ? new GridLength(i == 0 && showHits ? 1.35 : 1, GridUnitType.Star) : new GridLength(0);
        Show(_hcNone, col == 0);
        _hMain.RowDefinitions[1].Height = new GridLength(col == 0 ? 130 : 296);
        // the flow panel: full height when the engine reports the experts in detail (three boxes of rows), compact otherwise
        _hMain.RowDefinitions[2].Height = new GridLength(ins.ExpertSlots != null || ins.PleMib != null || ins.KvCellsVram != null ? 292 : 220);
        if (col == 0)
        {
            _hNone.Text = !s.Up ? "The AI is off. Start it, and its own numbers show up here."
                : $"{name} doesn't report expert hits, MTP drafts or KV cache hits, so those dials are hidden (Tired's AI Monitor never guesses them).";
            Grid.SetColumnSpan(_hcNone, 3); grid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        }

        // --- where the model lives
        RenderFlow(s, ins, kind, real);

        // --- last real reply
        _hLast.Children.Clear();
        if (last == null) _hLast.Children.Add(Tx(s.Up ? "No real reply yet since Tired's AI Monitor started (tests and benchmarks don't count). Ask something in the chat, or use another app." : "The AI is off.", 14, "#7F9BB8"));
        else
        {
            int read = Math.Max(0, (last.PromptTokens ?? 0) - (last.CachedTokens ?? 0));
            _hLast.Children.Add(Tx($"{last.LocalTime:HH:mm:ss} · {(last.Warm switch { true => "warm (mostly from the cache)", false => "cold prompt", _ => "cache use not reported" })}", 12.5, "#7F9BB8"));
            if (last.PromptTokS is double pr) _hLast.Children.Add(KV("Reading (prefill)", $"{pr:N0} tok/s", "how fast it read the new part of the prompt" + Src(last.PromptSrc)));
            _hLast.Children.Add(KV("Prompt", $"{last.PromptTokens:N0} tok" + (last.CachedTokens is > 0 ? $" ({last.CachedTokens:N0} from cache, {read:N0} read)" : "")));
            if (last.TtftS is double ft) _hLast.Children.Add(KV("First token", $"{ft:0.00} s", Src(last.TtftSrc).TrimStart(' ', '·')));
            if (last.DecodeTokS is double dt) _hLast.Children.Add(KV("Writing (decode)", $"{dt:N0} tok/s", "writing speed" + Src(last.DecodeSrc)));
            var wt = last.DecodeTokS is > 0 && last.OutputTokens is int ot ? ot / last.DecodeTokS.Value : (double?)null;
            _hLast.Children.Add(KV("Answer", $"{last.OutputTokens:N0} tok" + (wt is double w ? $" in {w:0.0} s" : "")));
            var cold = real.FirstOrDefault(r => r.Warm == false && r.PromptTokS != null);
            if (cold != null && cold != last) _hLast.Children.Add(KV("Last cold prefill", $"{cold.PromptTokS:N0} tok/s", $"the latest real reply that read its prompt fresh ({cold.LocalTime:HH:mm}, {cold.PromptTokens:N0} tokens)", "#9FC4E8"));
        }

        // --- recent decode band
        var band = real.Where(r => r.DecodeTokS is > 0 && r.OutputTokens >= 16).Take(10).ToList();
        _hBandBars.Children.Clear();
        if (band.Count >= 2)
        {
            double lo = band.Min(r => r.DecodeTokS!.Value), hi = band.Max(r => r.DecodeTokS!.Value);
            _hBandBig.Text = $"{lo:0}–{hi:0} tok/s"; _hBandNote.Text = $"over the last {band.Count} real replies · newest at the right";
            double w = 360.0 / 10, top = Math.Max(1, hi * 1.05);
            int i = 0;
            foreach (var r in Enumerable.Reverse(band))
            {
                var hgt = Math.Max(4, 28 * r.DecodeTokS!.Value / top);
                var bar = new Border { Width = w - 6, Height = hgt, CornerRadius = new CornerRadius(3), Background = new LinearGradientBrush(Neon.Cyan, Neon.Violet, 90), ToolTip = $"{r.DecodeTokS:0} tok/s · {r.LocalTime:HH:mm}" };
                Canvas.SetLeft(bar, i++ * w); Canvas.SetTop(bar, 30 - hgt); _hBandBars.Children.Add(bar);
            }
        }
        else { _hBandBig.Text = "–"; _hBandNote.Text = "needs two real replies of 16 tokens or more"; }

        // --- VRAM headroom
        var free = VramFreeMib(); var total = VramTotalMib();
        if (free is double fr)
        {
            bool low = fr < VramLowMib;
            _hVramBig.Text = $"{fr / 1024:0.0} GB free" + (total is double t ? $" of {t / 1024:0} GB" : "");
            _hVramBig.Foreground = Br(low ? "#FFB347" : "#FFFFFF");
            var used = total is double tt && tt > 0 ? Math.Clamp(1 - fr / tt, 0, 1) : 0;
            _hVramGrid.ColumnDefinitions[0].Width = new GridLength(used, GridUnitType.Star);
            _hVramGrid.ColumnDefinitions[1].Width = new GridLength(1 - used, GridUnitType.Star);
            _hVramFill.Background = low ? new LinearGradientBrush(Neon.Amber, Neon.Red, 0) : new LinearGradientBrush(Neon.Violet, Neon.Pink, 0);
            _hVramNote.Text = low ? "⚠ Under 0.5 GB free: Windows may swap graphics memory, and speed can fall apart." : "the filled part is in use · measured by Tired's AI Monitor" + (VramFreeOverrideMib != null ? " (test value)" : "");
            _hVramNote.Foreground = Br(low ? "#FFD27F" : "#7F9BB8");
            _hVramCard.BorderBrush = Br(low ? "#CCFFB347" : "#337FC8FF");
            _hVramCard.Background = Br(low ? "#22FFB347" : "#0FFFFFFF");
        }
        Show(_hVramCard, free != null);

        // --- engine & build
        _hBuild.Children.Clear();
        if (s.Up)
        {
            _hBuild.Children.Add(KV("Engine", $"{name} {Short(s.Version)}"));
            if (ins.Cuda != null) _hBuild.Children.Add(KV("CUDA", ins.Cuda, "from " + ins.From.GetValueOrDefault("cuda", "the engine")));
            if (ins.Preset is { Length: > 0 }) _hBuild.Children.Add(KV("Preset", ins.Preset));
            else if (s.Model.Length > 0) _hBuild.Children.Add(KV("Model", Engines.ShortModel(s.Model)));
            if (s.Context is int c) _hBuild.Children.Add(KV("Context", c >= 1024 ? $"{c / 1024}K tokens" : $"{c:N0} tokens"));
            if (s.Kv is { Length: > 0 } kv) _hBuild.Children.Add(KV("KV cache", kv + (ins.KvCellsVram is int kc && ins.KvCellsTotal is int kt2 && kc < kt2 ? $" · {KCells(kc)} on the card" : "")));
            if (s.Drafting is { Length: > 0 } dr)
                _hBuild.Children.Add(KV("MTP / drafting", dr == "mtp" ? $"MTP, up to {s.MtpMax} tokens a guess" + (ins.SpecWindow is int sw ? $" · window {sw}" : "") : dr,
                    "the engine's drafting settings: how many tokens it guesses ahead, and the largest window it checks at once"));
            if (ins.CpuWorkers is int cw) _hBuild.Children.Add(KV("CPU workers", cw.ToString(), "processor threads that compute the experts not on the card"));
        }
        else _hBuild.Children.Add(Tx("The AI is off.", 14, "#7F9BB8"));

        // --- notes: an update that dropped a stat, an odd value that was hidden
        var notes = _fmtNotes.Concat(ins.Notes).Distinct().ToList();
        _hNotes.Text = notes.Count > 0 ? "⚠ " + string.Join("   ⚠ ", notes) : "";
    }

    void RenderFlow(EngineLive s, EngineInsight ins, string kind, List<RequestStats> real)
    {
        _hRam.Children.RemoveRange(1, _hRam.Children.Count - 1);
        _hGpu.Children.RemoveRange(1, _hGpu.Children.Count - 1);
        _hEng.Children.RemoveRange(1, _hEng.Children.Count - 1);
        _hSplit.Children.Clear(); _hSplit.ColumnDefinitions.Clear();
        _hExpertsLine.Text = "";
        string Src(string key) => ins.From.TryGetValue(key, out var f) ? "from the engine's " + f : "";

        // RAM
        if (ins.PleMib is double ple) _hRam.Children.Add(KV("PLE table (locked in RAM)", Size(ple), "the per-layer embedding table, kept in RAM so the card doesn't hold it · " + Src("ple")));
        if (ins.ArenaMib is double ar) _hRam.Children.Add(KV("Expert arena", Size(ar), "the RAM copy of the experts, used for the ones not on the card · " + Src("arena")));
        if (ins.KvRamMib is double kr && ins.KvCellsTotal is int kt) _hRam.Children.Add(KV($"KV cache (all {KCells(kt)} cells)", Size(kr), "the chat's short-term memory, in pinned RAM; the card keeps the most-used part · " + Src("kv_ram")));
        if (ins.ModelBytes is long mb && ins.ModelVramBytes is long mv)
            _hRam.Children.Add(mb > mv ? KV("Model (the part not on the card)", Size((mb - mv) / 1048576.0), Src("placement")) : KV("Model", "none: all on the card", Src("placement")));
        // graphics card
        if (ins.ExpertSlots is int es && ins.ExpertsTotal is int et) _hGpu.Children.Add(KV($"Experts: {es:N0} of {et:N0}", Size(ins.ExpertCacheMib) is { Length: > 0 } ec ? ec : $"{100.0 * es / et:0}%", "the most-used experts, copied onto the card · " + Src("expert_slots")));
        else if (ins.ExpertCacheMib is double ecm) _hGpu.Children.Add(KV("Experts", Size(ecm), Src("placement")));
        if (ins.KvCellsVram is int kc && ins.KvCellsTotal is int kt2) _hGpu.Children.Add(KV($"KV cache: {KCells(kc)} of {KCells(kt2)} cells", kc >= kt2 ? "all" : $"{100.0 * kc / kt2:0}%", Src("kv_ram")));
        else if (ins.KvVramMib is double kvv) _hGpu.Children.Add(KV("KV cache", Size(kvv), Src("placement")));
        if (ins.DraftHeadMib is double dh) _hGpu.Children.Add(KV("MTP draft layer", Size(dh), Src("draft_head")));
        if (ins.OtherVramMib is double ov) _hGpu.Children.Add(KV("Weights and workspace", Size(ov), "everything else in use on the card · " + Src("placement")));
        if (ins.ModelVramBytes is long mv2) _hGpu.Children.Add(KV("Model (on the card)", Size(mv2 / 1048576.0), Src("placement")));
        if (ins.VramFreeAtLoadMib is double vf) _hGpu.Children.Add(KV("Free at load (engine's count)", Size(vf), "free VRAM the engine counted when it finished loading; VRAM HEADROOM below is the live figure, which also counts other programs' use since then · " + Src("vram_free"), vf < VramLowMib ? "#FFB347" : "#FFFFFF"));
        // engine
        if (ins.CpuWorkers is int cw) _hEng.Children.Add(KV("CPU workers", cw.ToString(), "processor threads that compute the experts that aren't on the card"));
        var lastHit = real.FirstOrDefault(r => r.ExpertHit != null);
        if (lastHit?.ExpertHit is double h) _hEng.Children.Add(KV("Experts found on the card", $"{100 * h:0.0}%", "last real reply"));
        if (lastHit?.PcieShare is double ps) _hEng.Children.Add(KV("Read over PCIe", $"{100 * ps:0.0}%", "share of the routed experts the card fetched over the PCIe link during the last real reply"));
        if (s.Drafting is "mtp" && s.MtpMax is int mm) _hEng.Children.Add(KV("Drafting", $"MTP × {mm}"));

        // the experts at a glance: on the card vs only in RAM
        if (ins.ExpertSlots is int on && ins.ExpertsTotal is int all && all > 0)
        {
            int off = Math.Max(0, all - on);
            _hExpertsLine.Text = $"EXPERTS: {on:N0} on the card ({100.0 * on / all:0}%)  ·  {off:N0} only in RAM ({100.0 * off / all:0}%)";
            Split(on, off, "on the card", "in RAM");
        }
        else if (ins.ModelBytes is long size && ins.ModelVramBytes is long vram && size > 0)
        {
            _hExpertsLine.Text = size - vram <= 0 ? $"MODEL: all {Size(vram / 1048576.0)} on the card (Ollama reports none of it in RAM)"
                : $"MODEL: {Size(vram / 1048576.0)} on the card ({100.0 * vram / size:0}%)  ·  {Size((size - vram) / 1048576.0)} in RAM ({100.0 * (size - vram) / size:0}%)";
            Split(vram, size - vram, "on the card", "in RAM");
        }
        bool any = _hRam.Children.Count + _hGpu.Children.Count + _hEng.Children.Count > 3 || _hExpertsLine.Text.Length > 0;
        foreach (var sp in new[] { _hRam, _hGpu, _hEng })
            if (sp.Children.Count == 1) sp.Children.Add(Tx("not reported", 13, "#4D6A88"));
        _hFlowNote.Text = kind == "Strata" ? "sources: Strata's /metrics and its engine log" : kind == "Basalt" ? "source: Basalt's /metrics" : kind == "Ollama" ? "source: Ollama's /api/ps" : "";
        if (!any)
        {
            _hExpertsLine.Text = !s.Up ? "The AI is off." : $"{Engines.NameOf(kind)} doesn't report where the model sits (RAM or graphics card), so this panel stays empty.";
        }
        Show(_hSplit, _hSplit.ColumnDefinitions.Count > 0);
    }

    void Split(double a, double b, string la, string lb)
    {
        _hSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(a, 0.0001), GridUnitType.Star) });
        _hSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(b, 0.0001), GridUnitType.Star) });
        var x = new Border { CornerRadius = new CornerRadius(7, 0, 0, 7), Background = new LinearGradientBrush(Neon.Cyan, Neon.Green, 0), ToolTip = la, Margin = new Thickness(0, 0, 2, 0) };
        x.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 10, Color = Neon.Cyan, Opacity = 0.6 };
        var y = new Border { CornerRadius = new CornerRadius(0, 7, 7, 0), Background = new LinearGradientBrush(Neon.Violet, Neon.Pink, 0), ToolTip = lb, Opacity = 0.8 };
        Grid.SetColumn(y, 1);
        _hSplit.Children.Add(x); _hSplit.Children.Add(y);
    }
}
