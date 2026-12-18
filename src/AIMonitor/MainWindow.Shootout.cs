using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using AIMonitor.Services;
using AIMonitor.Services.Shootout;

namespace AIMonitor;

/// <summary>🏁 SHOOTOUT: pick models, engines, context sizes and tests; run every combo back to back; see a table, a
/// chart and three picks; share it; keep the history. Built in code (one view beside the chat and the dashboard).</summary>
public partial class MainWindow
{
    /// <summary>--shootout: open the Shootout view at start.</summary>
    public bool OpenShootout { get; set; }

    Grid? _so;                                   // the view
    Grid _soBody = null!;
    RadioButton _soTabSetup = null!, _soTabResults = null!, _soTabHistory = null!;
    StackPanel _soModels = null!, _soSuggested = null!, _soEngines = null!, _soCtx = null!, _soTests = null!, _soPlan = null!;
    TextBlock _soStatus = null!, _soDl = null!, _soPlanHead = null!;
    ProgressBar _soBar = null!;
    Button _soStart = null!, _soPause = null!, _soCancel = null!;
    readonly Dictionary<string, ToggleButton> _soPick = new();
    List<EngineInstall> _soEngineList = new();
    List<ModelItem> _soModelList = new();
    Catalog _soCat = new();
    ShootoutRunner? _soRunner;
    CancellationTokenSource? _soCts;
    ShootoutRun? _soShown;
    string _soChart = "write", _soSort = "write"; bool _soSortDesc = true;
    string? _soCompare;
    bool _soStoppedUserAi;

    /// <summary>Test aid: answers for the Shootout's cards, used in order (button text). Empty = wait for a click.</summary>
    public static readonly Queue<string> ShootoutTestAnswers = new();
    public string? ShootoutLastCard { get; private set; }
    public List<string> ShootoutCardLog { get; } = new();

    static SolidColorBrush Br(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    static TextBlock Tx(string s, double size = 14, string color = "#E6F6FF", bool bahn = false, FontWeight? w = null) =>
        new() { Text = s, FontSize = size, Foreground = Br(color), FontFamily = new FontFamily(bahn ? "Bahnschrift" : "Segoe UI"), TextWrapping = TextWrapping.Wrap, FontWeight = w ?? FontWeights.Normal };
    Button Btn(string text, RoutedEventHandler click, bool neon = false, bool small = false)
    {
        var b = new Button { Content = text, Style = (Style)FindResource(small ? "SmallGhostButton" : neon ? "NeonButton" : "GhostButton"), Margin = new Thickness(0, 0, 10, 0) };
        b.Click += click; return b;
    }
    Border Card(UIElement child, double pad = 18) => new() { Style = (Style)FindResource("Panel"), Padding = new Thickness(pad), Margin = new Thickness(0, 0, 0, 14), Child = child };
    TextBlock Head(string s) => new() { Text = s, Style = (Style)FindResource("H") };

    // ---------------- the view ----------------

    void ShowShootout_Click(object s, RoutedEventArgs e) => _ = ShowShootoutAsync();

    public async Task ShowShootoutAsync(string? openRun = null)
    {
        BuildShootoutView();
        ChatView.Visibility = Visibility.Collapsed; DashView.Visibility = Visibility.Collapsed; HideHood(); _so!.Visibility = Visibility.Visible;
        var left = Launcher.KillLeftovers();                     // an engine left by a crash never keeps the card
        if (left.Count > 0) _soStatus.Text = "Ended engine processes left over from an earlier run: " + string.Join(", ", left);
        if (openRun != null && ShootoutRun.Load(openRun) is { } r) { ShowSoResults(r); return; }
        if (_soRunner == null) await LoadSetupAsync();
        if (PendingCleanup().Count > 0 && _soRunner == null) await AskCleanupAsync(null);
    }

    void HideShootout() { if (_so != null) _so.Visibility = Visibility.Collapsed; }

    void BuildShootoutView()
    {
        if (_so != null) return;
        _so = new Grid { Visibility = Visibility.Collapsed };
        _so.Background = new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(0x0B, 0x1A, 0x36), 0), new(Color.FromRgb(0x05, 0x07, 0x0F), 0.5), new(Color.FromRgb(0x14, 0x0A, 0x26), 1) }, new Point(0, 0), new Point(1, 1));
        _so.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _so.RowDefinitions.Add(new RowDefinition());
        var top = new DockPanel { Margin = new Thickness(24, 18, 24, 6), LastChildFill = false };
        var title = Tx("🏁 SHOOTOUT", 26, "#7FF3FF", bahn: true); title.Margin = new Thickness(0, 0, 18, 0); title.VerticalAlignment = VerticalAlignment.Center;
        title.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 14, Color = Neon.Cyan, Opacity = 0.8 };
        top.Children.Add(title);
        var sub = Tx("find my fastest setup: every model × engine × context, speed and quality", 14, "#7F9BB8"); sub.VerticalAlignment = VerticalAlignment.Center; sub.Margin = new Thickness(0, 4, 30, 0);
        top.Children.Add(sub);
        _soTabSetup = Tab("SETUP", () => { if (_soRunner == null) _ = LoadSetupAsync(); else ShowSoRunning(); });
        _soTabResults = Tab("RESULTS", () => { var r = _soShown ?? ShootoutRun.All().FirstOrDefault(); if (r != null) ShowSoResults(r); else SetBody(Tx("No results yet. Pick models and an engine under SETUP, then press START.", 16, "#9FC4E8"), _soTabResults); });
        _soTabHistory = Tab("HISTORY", ShowSoHistory);
        foreach (var t in new[] { _soTabSetup, _soTabResults, _soTabHistory }) { t.VerticalAlignment = VerticalAlignment.Bottom; top.Children.Add(t); }
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(Btn("◀ CHAT", (_, _) => ShowView(chat: true)));
        right.Children.Add(Btn("DASHBOARD", (_, _) => ShowView(chat: false)));
        DockPanel.SetDock(right, Dock.Right); top.Children.Add(right);
        _so.Children.Add(top);
        _soBody = new Grid { Margin = new Thickness(24, 6, 24, 18) };
        Grid.SetRow(_soBody, 1); _so.Children.Add(_soBody);
        ((Grid)Content).Children.Add(_so);
    }

    RadioButton Tab(string text, Action open)
    {
        var r = new RadioButton { Content = text, Style = (Style)FindResource("TabPill"), GroupName = "soTab" };
        r.Click += (_, _) => open();
        return r;
    }

    void SetBody(UIElement e, RadioButton tab) { _soBody.Children.Clear(); _soBody.Children.Add(e); tab.IsChecked = true; }

    // ---------------- setup ----------------

    async Task LoadSetupAsync()
    {
        _soTabSetup.IsChecked = true;
        _soBody.Children.Clear();
        _soBody.Children.Add(new TextBlock { Text = "Looking for engines and models on this PC…", Foreground = Br("#9FC4E8"), FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        _soEngineList = await Inventory.FindEnginesAsync(CancellationToken.None);
        _soModelList = await Task.Run(() => Inventory.FindModels(_soEngineList));
        _soCat = Catalog.Load();
        BuildSetup();
    }

    ShootoutSettings LastChoices()
    {
        try { if (JsonSerializer.Deserialize<ShootoutSettings>(Profile.S.ShootoutLast) is { } s) return s; } catch { }
        return new ShootoutSettings { Contexts = { "short" }, Quality = "quick" };
    }

    void BuildSetup()
    {
        _soPick.Clear();
        var last = LastChoices();
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var leftCol = new StackPanel(); var rightCol = new StackPanel();
        var ls = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = leftCol };
        var rs = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rightCol };
        Grid.SetColumn(rs, 2); g.Children.Add(ls); g.Children.Add(rs);

        // models on disk
        _soModels = new StackPanel();
        var mp = new StackPanel(); mp.Children.Add(Head("MODELS ON THIS PC")); mp.Children.Add(_soModels);
        var (vram, ramTotal, _) = ShootoutRunner.Memory(_gpu);
        foreach (var m in _soModelList.OrderBy(x => x.Problem != null).ThenBy(x => x.Format).ThenBy(x => x.Name))
        {
            var txt = $"{m.Name}" + (m.StrataPreset != null && m.StrataPreset != m.Name ? $" (preset {m.StrataPreset})" : "");
            var meta = string.Join(" · ", new[] { m.Format, m.Quant, m.SizeText, m.Downloaded ? "downloaded by the Shootout" : "" }.Where(x => x.Length > 0));
            var cb = Check(txt, m.Problem ?? meta, m.Problem == null && (last.Models.Contains(m.Id)), "m:" + m.Id, m.Problem != null);
            _soModels.Children.Add(cb);
        }
        if (_soModelList.Count == 0) _soModels.Children.Add(Tx("No model files found. Add your models folder in Settings, or pick one below to download.", 13, "#FFB347"));
        leftCol.Children.Add(Card(mp));

        // suggested downloads
        _soSuggested = new StackPanel();
        var sp = new StackPanel(); sp.Children.Add(Head("SUGGESTED FOR YOUR HARDWARE  ·  download, test, delete"));
        sp.Children.Add(Tx($"From Tired's AI Monitor's approved list ({_soCat.Source}, version {_soCat.Version}). Fit is judged against this PC: {vram / 1073741824.0:0} GB on the card + {ramTotal / 1073741824.0:0} GB RAM. Ticked downloads are deleted after the run unless you tick “Keep this”.", 12.5, "#7F9BB8"));
        sp.Children.Add(new Border { Height = 8 });
        sp.Children.Add(_soSuggested);
        foreach (var c in _soCat.Models.OrderBy(x => x.Size))
        {
            var (fits, why) = Catalog.Fits(c.Size, c.KvBytesPerToken, vram, ramTotal);
            var onDisk = _soModelList.Any(m => m.Files.Any(f => Path.GetFileName(f).Equals(Path.GetFileName(c.Files[0].Path), StringComparison.OrdinalIgnoreCase)));
            var meta = $"{c.Quant} · {c.Size / 1073741824.0:0.0} GB · {c.Params} · {c.Publisher} · {c.License}\n{(onDisk ? "already on this PC (listed above)" : why)}" + (c.Note.Length > 0 ? " · " + c.Note : "");
            _soSuggested.Children.Add(Check(c.Name, meta, last.Models.Contains("catalog:" + c.Id) && fits && !onDisk, "m:catalog:" + c.Id, !fits || onDisk));
        }
        if (_soCat.Rejected.Count > 0) sp.Children.Add(Tx("Not offered (broke the list's rules): " + string.Join("; ", _soCat.Rejected), 12, "#FFB347"));
        leftCol.Children.Add(Card(sp));

        // engines
        _soEngines = new StackPanel();
        var ep = new StackPanel(); ep.Children.Add(Head("ENGINES")); ep.Children.Add(_soEngines);
        foreach (var e in _soEngineList)
            _soEngines.Children.Add(Check(e.Label, $"loads {e.Loads}" + (e.Source == "downloaded" ? " · downloaded by the Shootout" : ""), last.Engines.Contains(e.Id), "e:" + e.Id));
        if (_soEngineList.Count == 0) _soEngines.Children.Add(Tx("No engine the Shootout can start was found (llama.cpp, Strata, Basalt or Ollama).", 13, "#FFB347"));
        _soEngines.Children.Add(Tx("Test downloads (official releases, checked by SHA-256):", 12.5, "#7F9BB8"));
        foreach (var c in _soCat.Engines)
        {
            bool have = _soEngineList.Any(e => e.CatalogId == c.Id);
            _soEngines.Children.Add(Check(c.Name + " (download)", $"{c.Size / 1048576.0:0} MB · github.com/{c.Repo} · {c.License}" + (c.Needs.Length > 0 ? " · needs " + c.Needs : "") + (have ? " · already downloaded (listed above)" : ""),
                last.Engines.Contains("catalog:" + c.Id) && !have, "e:catalog:" + c.Id, have));
        }
        leftCol.Children.Add(Card(ep));

        // contexts and tests
        _soCtx = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (id, label, _) in ShootoutRunner.ContextChoices) { var cb = Check(label, null, last.Contexts.Contains(id), "c:" + id); cb.Margin = new Thickness(0, 3, 22, 3); _soCtx.Children.Add(cb); }
        var cp = new StackPanel(); cp.Children.Add(Head("CONTEXT SIZES")); cp.Children.Add(_soCtx);
        cp.Children.Add(Tx("The conversation is filled with the same test document up to the size, then writing and reading are measured at that depth. Max = the model's limit, or what memory allows.", 12.5, "#7F9BB8"));
        rightCol.Children.Add(Card(cp));

        _soTests = new StackPanel();
        var tp = new StackPanel(); tp.Children.Add(Head("TESTS")); tp.Children.Add(_soTests);
        _soTests.Children.Add(Check("Writing speed", "tokens a second while answering (3 runs, the middle one counts)", last.Writing, "t:write"));
        _soTests.Children.Add(Check("Reading speed", "tokens a second while reading the document", last.Reading, "t:read"));
        var q = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        q.Children.Add(Tx("Quality:", 14, "#9FC4E8")); ((TextBlock)q.Children[0]).Margin = new Thickness(0, 3, 14, 0);
        foreach (var (id, label) in new[] { ("none", "Off"), ("quick", "Quick (15 tasks)"), ("full", "Full (57 tasks)") })
        {
            var r = new RadioButton { Content = label, Style = (Style)FindResource("NeonCheck"), GroupName = "soQ", IsChecked = last.Quality == id, Margin = new Thickness(0, 3, 18, 3), Tag = "q:" + id };
            r.Checked += (_, _) => UpdatePlan(); _soPick["q:" + id] = r; q.Children.Add(r);
        }
        _soTests.Children.Add(q);
        _soTests.Children.Add(Tx("Quality uses Tired's AI Monitor's own graded tasks at temperature 0 with a fixed seed, once per model and engine.", 12.5, "#7F9BB8"));
        rightCol.Children.Add(Card(tp));

        // the plan, and the buttons
        _soPlan = new StackPanel();
        _soPlanHead = Tx("", 20, "#EAFFFF", bahn: true);
        var pp = new StackPanel(); pp.Children.Add(Head("BEFORE STARTING")); pp.Children.Add(_soPlanHead); pp.Children.Add(_soPlan);
        var buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        _soStart = Btn("START", (_, _) => _ = StartShootoutAsync(), neon: true);
        _soStart.IsEnabledChanged += (_, _) => _soStart.Opacity = _soStart.IsEnabled ? 1 : 0.35;
        _soPause = Btn("PAUSE", (_, _) => _ = PauseShootoutAsync()); _soPause.IsEnabled = false;
        _soCancel = Btn("CANCEL", (_, _) => CancelShootout()); _soCancel.IsEnabled = false;
        buttons.Children.Add(_soStart); buttons.Children.Add(_soPause); buttons.Children.Add(_soCancel);
        var resumable = ShootoutRun.All().FirstOrDefault(r => r.CanResume);
        if (resumable != null) buttons.Children.Add(Btn($"RESUME {resumable.Started[..16]} ({resumable.Rows.Count(r => r.Status == "pending")} left)", (_, _) => _ = ResumeShootoutAsync(resumable.Id)));
        pp.Children.Add(buttons);
        _soBar = new ProgressBar { Height = 6, Margin = new Thickness(0, 14, 0, 6), Minimum = 0, Maximum = 1, Foreground = (Brush)FindResource("BarFill"), Background = Br("#1A7FC8FF"), BorderThickness = new Thickness(0) };
        _soStatus = Tx("", 13, "#9FC4E8"); _soDl = Tx("", 12.5, "#7F9BB8");
        pp.Children.Add(_soBar); pp.Children.Add(_soStatus); pp.Children.Add(_soDl);
        rightCol.Children.Add(Card(pp));
        SetBody(g, _soTabSetup);
        UpdatePlan();
    }

    ToggleButton Check(string text, string? meta, bool on, string tag, bool disabled = false)
    {
        var content = new StackPanel();
        content.Children.Add(Tx(text, 14.5, disabled ? "#7F9BB8" : "#E6F6FF"));
        if (meta is { Length: > 0 }) content.Children.Add(Tx(meta, 12, disabled ? "#B98A4A" : "#7F9BB8"));
        var cb = new CheckBox { Content = content, Style = (Style)FindResource("NeonCheck"), IsChecked = on && !disabled, IsEnabled = !disabled, Tag = tag, Margin = new Thickness(0, 4, 0, 4) };
        cb.Checked += (_, _) => UpdatePlan(); cb.Unchecked += (_, _) => UpdatePlan();
        _soPick[tag] = cb;
        return cb;
    }

    bool On(string tag) => _soPick.TryGetValue(tag, out var t) && t.IsChecked == true && t.IsEnabled;

    /// <summary>The setup screen's choices, with catalog picks turned into models and engines that will be downloaded.</summary>
    (ShootoutSettings s, List<EngineInstall> engines, List<ModelItem> models) Choices()
    {
        var models = _soModelList.ToList(); var engines = _soEngineList.ToList();
        foreach (var c in _soCat.Models)
            if (On("m:catalog:" + c.Id))
                models.Add(new ModelItem
                {
                    Id = "catalog:" + c.Id, Name = c.Name, Format = Inventory.FmtGguf, Quant = c.Quant, SizeBytes = c.Size, MaxContext = c.Context, KvBytesPerToken = c.KvBytesPerToken,
                    CatalogId = c.Id, Files = Downloads.ModelFiles(c), Path = Downloads.ModelFiles(c)[0], License = c.License, Publisher = c.Publisher,
                });
        foreach (var c in _soCat.Engines)
            if (On("e:catalog:" + c.Id))
            {
                var exe = c.EngineKind switch { "LlamaCpp" => "llama-server.exe", "Ollama" => "ollama.exe", "Basalt" => "basalt.exe", _ => "engine.exe" };
                engines.Add(new EngineInstall { Kind = c.EngineKind, Exe = Path.Combine(Downloads.EngineFolder(c), exe), Version = c.Revision, Source = "downloaded", CatalogId = c.Id });
            }
        var s = new ShootoutSettings
        {
            Models = models.Where(m => On("m:" + m.Id)).Select(m => m.Id).ToList(),
            Engines = engines.Where(e => On("e:" + e.Id) || e.CatalogId != null && On("e:catalog:" + e.CatalogId)).Select(e => e.Id).ToList(),
            Contexts = ShootoutRunner.ContextChoices.Where(c => On("c:" + c.id)).Select(c => c.id).ToList(),
            Writing = On("t:write"), Reading = On("t:read"),
            Quality = On("q:full") ? "full" : On("q:quick") ? "quick" : "none",
        };
        return (s, engines, models);
    }

    void UpdatePlan()
    {
        if (_soPlan == null || _soRunner != null) return;
        var (s, engines, models) = Choices();
        _soPlan.Children.Clear();
        var (rows, skipped) = ShootoutRunner.Plan(s, engines, models, _gpu);
        int run = rows.Count(r => r.Status == "pending");
        var problems = new List<string>();
        if (s.Models.Count == 0) problems.Add("Tick at least one model.");
        if (s.Engines.Count == 0) problems.Add("Tick at least one engine.");
        if (s.Contexts.Count == 0) problems.Add("Tick at least one context size.");
        if (!s.Writing && !s.Reading && s.Quality == "none") problems.Add("Tick at least one test.");
        double min = run > 0 ? ShootoutRunner.EstimateMinutes(s, rows, models, _soCat) : 0;
        _soPlanHead.Text = problems.Count > 0 ? problems[0] : $"{run} combo{(run == 1 ? "" : "s")} will run · about {Duration(min)} (rough)";
        var dl = DownloadsFor(s, engines, models);
        if (dl.Count > 0) _soPlan.Children.Add(Tx($"Downloads first: {Gb(dl.Sum(Downloads.Remaining))} ({string.Join(", ", dl.Select(d => d.Name))}).", 13, "#9FC4E8"));
        foreach (var r in rows.Where(r => r.Status == "skipped"))
            skipped.Add($"{r.ModelName} on {r.EngineName} at {r.ContextLabel}: {r.Label}, {r.Detail}");
        if (skipped.Count > 0)
        {
            _soPlan.Children.Add(Tx($"Skipped ({skipped.Count}):", 13, "#FFB347"));
            foreach (var x in skipped.Take(14)) _soPlan.Children.Add(Tx("•  " + x, 12.5, "#C9A06A"));
            if (skipped.Count > 14) _soPlan.Children.Add(Tx($"…and {skipped.Count - 14} more", 12.5, "#C9A06A"));
        }
        if (run > 0)
        {
            var list = rows.Where(r => r.Status == "pending").Select(r => $"{r.ModelName} · {r.EngineName} {r.EngineVersion} · {r.ContextLabel}").ToList();
            _soPlan.Children.Add(Tx("Combos: " + string.Join("  |  ", list.Take(10)) + (list.Count > 10 ? $"  |  +{list.Count - 10} more" : ""), 12.5, "#7F9BB8"));
        }
        _soStart.IsEnabled = problems.Count == 0 && run > 0;
    }

    static string Gb(long b) => b < 1L << 30 ? $"{b / 1048576.0:0} MB" : $"{b / 1073741824.0:0.0} GB";

    static string Duration(double min) => min < 1.5 ? "1 minute" : min < 60 ? $"{min:0} minutes" : $"{(int)(min / 60)} h {(int)(min % 60):00} min";

    List<CatalogEntry> DownloadsFor(ShootoutSettings s, List<EngineInstall> engines, List<ModelItem> models)
    {
        var ids = models.Where(m => s.Models.Contains(m.Id) && m.CatalogId != null).Select(m => m.CatalogId!)
            .Concat(engines.Where(e => s.Engines.Contains(e.Id) && e.CatalogId != null).Select(e => e.CatalogId!)).Distinct();
        return ids.Select(id => _soCat.All.FirstOrDefault(c => c.Id == id)).Where(c => c != null && Downloads.Remaining(c) > 0).Select(c => c!).ToList();
    }

    // ---------------- start / pause / cancel ----------------

    async Task StartShootoutAsync()
    {
        var (s, engines, models) = Choices();
        Profile.S.ShootoutLast = JsonSerializer.Serialize(s); Profile.Save();
        var (rows, skipped) = ShootoutRunner.Plan(s, engines, models, _gpu);
#if DEVTOOLS
        if (_soStartHook != null) (rows, skipped) = _soStartHook(s, rows);
#endif
        if (!rows.Any(r => r.Status == "pending")) return;

        // downloads: show exactly what, from where, how big, and the disk before and after
        var dl = DownloadsFor(s, engines, models);
        if (dl.Count > 0)
        {
            long total = dl.Sum(Downloads.Remaining);
            var room = Downloads.RoomFor(total);
            var lines = new List<string>();
            foreach (var c in dl)
                foreach (var f in c.Files)
                    lines.Add($"{Path.GetFileName(f.Path)}  ·  {Gb(f.Size)}  ·  {(c.IsEngine ? "github.com/" + c.Repo + " (release " + c.Revision + ")" : "huggingface.co/" + c.Repo)}  ·  {c.License}");
            lines.Add("");
            lines.Add($"Total download: {Gb(total)}, into {Downloads.CacheFolder}");
            lines.Add($"Free space on {room.Drive}: {room.FreeBefore / 1073741824.0:0} GB now, about {room.FreeAfter / 1073741824.0:0} GB after (Tired's AI Monitor keeps at least {room.KeepFree / 1073741824.0:0} GB, 10% of the drive, free).");
            lines.Add("Every file is checked against its SHA-256 before it's used, and deleted after the run unless you tick “Keep this”.");
            lines.Add("Note: big Shootouts can use 100+ GB of internet data. If your plan has a data cap, check it first.");
            if (!room.Ok)
            {
                await SoCardAsync("NOT ENOUGH DISK SPACE", string.Join("\n", lines) + "\n\nThis would leave less than 10% of the drive free, so nothing was downloaded. Free some space, or pick fewer or smaller downloads.", "CLOSE");
                return;
            }
            if (await SoCardAsync("DOWNLOAD THESE FILES?", string.Join("\n", lines), "DOWNLOAD AND START", "CANCEL") != "DOWNLOAD AND START") return;
        }

        // the card must be free: warn about anything else using it
        if (!await GpuFreeOrOkAsync()) return;

        var run = new ShootoutRun
        {
            Id = DateTime.Now.ToString("yyyyMMdd-HHmmss"), Settings = s, Rows = rows, Skipped = skipped, Hardware = ShootoutRunner.HardwareInfo(_gpu),
            EstimateMinutes = ShootoutRunner.EstimateMinutes(s, rows, models, _soCat), CatalogVersion = $"{_soCat.Version} ({_soCat.Source})",
        };
        run.Save();
        await RunShootoutAsync(run, engines, models);
    }

    async Task ResumeShootoutAsync(string id)
    {
        var run = ShootoutRun.Load(id); if (run == null) return;
        if (!await GpuFreeOrOkAsync()) return;
        var engines = _soEngineList.ToList(); var models = _soModelList.ToList();
        // catalog rows of an earlier run: their entries again (files may be in the cache already)
        foreach (var r in run.Rows.Where(x => x.ModelId.StartsWith("catalog:") && !models.Any(m => m.Id == x.ModelId)))
            if (_soCat.Models.FirstOrDefault(c => "catalog:" + c.Id == r.ModelId) is { } c)
                models.Add(new ModelItem { Id = r.ModelId, Name = c.Name, Format = Inventory.FmtGguf, Quant = c.Quant, SizeBytes = c.Size, MaxContext = c.Context, KvBytesPerToken = c.KvBytesPerToken, CatalogId = c.Id, Files = Downloads.ModelFiles(c), Path = Downloads.ModelFiles(c)[0] });
        foreach (var r in run.Rows.Where(x => !engines.Any(e => e.Id == x.EngineId)))
            if (CatalogEngine(r) is { } ce && !engines.Any(e => e.Id == ce.Id)) engines.Add(ce);
        run.Notes.Add($"{DateTime.Now:yyyy-MM-dd HH:mm} resumed with {run.Rows.Count(x => x.Status == "pending")} combos left");
        await RunShootoutAsync(run, engines, models);
    }

    /// <summary>Anything else on the graphics card? Offers to stop AI Monitor's own AI (and start it again afterwards).</summary>
    async Task<bool> GpuFreeOrOkAsync()
    {
        var busy = new List<string>();
        var found = await Services.Engines.Detector.ScanAsync(CancellationToken.None);
        foreach (var d in found) busy.Add($"{d.Name} is running at {d.BaseUrl}");
        if (_gpu != null)
        {
            lock (_gpuLock) _gpu.Update();
            if (_gpu.VramUsed is long used && used > (3L << 30)) busy.Add($"{used / 1073741824.0:0.0} GB of the card's memory is in use");
            if (_gpu.Util is double u && u > 30) busy.Add($"the card is {u:0}% busy (a game, a video or another AI?)");
        }
        if (busy.Count == 0) return true;
        bool ours = _engine != null && found.Any(f => _engine.BaseUrl.TrimEnd('/').Equals(f.BaseUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
        bool canStop = ours && Profile.S.StopCommand.Trim().Length > 0;
        var text = "The graphics card is already busy:\n•  " + string.Join("\n•  ", busy) +
                   "\n\nThe Shootout needs the whole card for fair numbers, and loads each model by itself." +
                   (canStop ? "\n\nSTOP MY AI FIRST runs your stop command now and your start command again when the Shootout ends." : "");
        var choice = canStop ? await SoCardAsync("THE CARD IS BUSY", text, "STOP MY AI FIRST", "START ANYWAY", "CANCEL")
                             : await SoCardAsync("THE CARD IS BUSY", text, "START ANYWAY", "CANCEL");
        if (choice == "CANCEL" || choice == "") return false;
        if (choice == "STOP MY AI FIRST")
        {
            _soStatus.Text = "Stopping your AI…";
            await Task.Run(() => { try { using var p = AIMonitor.Commands.Cmd.Start(Shell(Profile.S.StopCommand.Trim(), "Tired's AI Monitor: stopping your AI for the Shootout"), "Shootout: stop your AI"); p?.WaitForExit(120000); } catch { } });
            _soStoppedUserAi = true;
            await Task.Delay(3000);
        }
        return true;
    }

    async Task RunShootoutAsync(ShootoutRun run, List<EngineInstall> engines, List<ModelItem> models)
    {
        _soCts = new CancellationTokenSource();
        _soRunner = new ShootoutRunner(run, engines, models, _soCat, _store, _gpu, _gpuLock);
        _soRunner.Progress += (t, f) => Dispatcher.BeginInvoke(() => { _soStatus.Text = t; _soBar.Value = Math.Clamp(f, 0, 1); });
        _soRunner.DownloadProgress += t => Dispatcher.BeginInvoke(() => _soDl.Text = t);
        _soRunner.RowDone += r => Dispatcher.BeginInvoke(() => { if (_soTabResults.IsChecked == true) ShowSoResults(run); });
        ShowSoRunning();
        try { await Task.Run(() => _soRunner.RunAsync(_soCts.Token)); }
        catch (Exception ex) { App.LogError("shootout", ex); run.Notes.Add("stopped by an error: " + ex.Message); run.Save(); }
        var wasCancelled = run.Status == "cancelled";
        _soRunner = null; _soCts = null;
        if (_soStoppedUserAi)
        {
            _soStoppedUserAi = false;
            if (Profile.S.StartCommand.Trim().Length > 0) { try { AIMonitor.Commands.Cmd.Start(Shell(Profile.S.StartCommand.Trim(), "Tired's AI Monitor: starting your AI again"), "Shootout: start your AI again"); run.Notes.Add("started your AI again"); run.Save(); } catch { } }
        }
        ShowSoResults(run);
        if (PendingCleanup().Count > 0) await AskCleanupAsync(run, cancelled: wasCancelled);
    }

    void ShowSoRunning()
    {
        if (_soStatus == null || _soRunner == null) return;
        if (!_soBody.Children.Contains((UIElement)((Border)((StackPanel)_soStatus.Parent).Parent))) BuildSetup();
        foreach (var t in _soPick.Values) t.IsEnabled = false;
        _soStart.IsEnabled = false; _soPause.IsEnabled = true; _soCancel.IsEnabled = true;
        _soPause.Content = _soRunner.Paused ? "RESUME" : "PAUSE";
        var started = _soRunner.Run.Started.Length >= 16 ? _soRunner.Run.Started[11..16] : DateTime.Now.ToString("HH:mm");
        _soPlanHead.Text = $"Running {_soRunner.Run.Rows.Count(r => r.Status != "skipped")} combos · started {started}";
    }

    async Task PauseShootoutAsync()
    {
        if (_soRunner == null) return;
        if (_soRunner.Paused) { _soRunner.Resume(); _soPause.Content = "PAUSE"; _soStatus.Text = "Resumed."; }
        else { _soPause.IsEnabled = false; _soStatus.Text = "Pausing after the current step…"; await _soRunner.PauseAsync(); _soPause.Content = "RESUME"; _soPause.IsEnabled = true; _soStatus.Text = "Paused (the engine stays loaded until you resume or cancel)."; }
    }

    void CancelShootout()
    {
        if (_soRunner == null) return;
        _soStatus.Text = "Cancelling: stopping the engine…";
        if (_soRunner.Paused) _soRunner.Resume();
        _soCts?.Cancel();
        _soCancel.IsEnabled = false; _soPause.IsEnabled = false;
    }

    /// <summary>Test aid: cancel the running Shootout.</summary>
    public void CancelShootoutForTest() => Dispatcher.Invoke(CancelShootout);
    public bool ShootoutRunning => _soRunner != null;
    public ShootoutRun? ShootoutCurrent => _soRunner?.Run;

    // ---------------- downloads: clean up ----------------

    static List<DownloadRecord> PendingCleanup() => Downloads.Manifest();

    async Task AskCleanupAsync(ShootoutRun? run, bool cancelled = false)
    {
        var recs = PendingCleanup(); if (recs.Count == 0) return;
        long size = recs.Sum(r => r.Size);
        var keep = (run?.Rows ?? new()).Where(r => r.Keep && r.CatalogId != null).Select(r => r.CatalogId!).ToHashSet();
        var names = recs.GroupBy(r => r.CatalogId).Select(g => $"{(_soCat.All.FirstOrDefault(c => c.Id == g.Key)?.Name ?? g.Key)}  ·  {Gb(g.Sum(x => x.Size))}{(keep.Contains(g.Key) ? "  ·  KEEP" : "")}");
        string choice;
        if (cancelled)
            choice = await SoCardAsync("DOWNLOADED TEST FILES", $"The Shootout downloaded {Gb(size)}:\n•  {string.Join("\n•  ", names)}\n\nDelete the downloaded test files now, or keep them for resuming?", "DELETE NOW", "KEEP FOR RESUMING");
        else
            choice = await SoCardAsync("CLEAN UP THE DOWNLOADS", $"The Shootout downloaded {Gb(size)}:\n•  {string.Join("\n•  ", names)}\n\nThey're deleted now, except rows you ticked “Keep this” in the results (those move to {Downloads.KeepModelsFolder} or {Downloads.KeepEnginesFolder}). Nothing the Shootout didn't download is touched.", "DELETE NOW", "DECIDE LATER");
        if (choice != "DELETE NOW") return;
        var report = await Task.Run(() => Downloads.CleanUp(keep));
        if (run != null) { run.Notes.Add($"{DateTime.Now:HH:mm} clean-up: " + string.Join("; ", report)); run.Save(); }
        _soStatus.Text = "Clean-up: " + string.Join("; ", report);
        if (run != null && _soShown?.Id == run.Id) ShowSoResults(run);
    }

    // ---------------- a card (in the view) ----------------

    Task<string> SoCardAsync(string title, string text, params string[] buttons) => SoCardAsync(title, text, null, buttons);

    async Task<string> SoCardAsync(string title, string text, UIElement? extra, params string[] buttons)
    {
        ShootoutLastCard = title + "\n" + text; ShootoutCardLog.Add(ShootoutLastCard);
        var tcs = new TaskCompletionSource<string>();
        var shade = new Grid { Background = Br("#E605070F") };
        var sp = new StackPanel();
        sp.Children.Add(Tx(title, 22, "#FFB347", bahn: true));
        var body = Tx(text, 14.5, "#E6F6FF"); body.Margin = new Thickness(0, 12, 0, 18);
        sp.Children.Add(new ScrollViewer { Content = body, MaxHeight = extra != null ? 120 : 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        if (extra != null) { sp.Children.Add(extra); ((FrameworkElement)extra).Margin = new Thickness(0, 0, 0, 16); }
        var bp = new WrapPanel();
        foreach (var b in buttons) { var name = b; bp.Children.Add(Btn(b, (_, _) => { tcs.TrySetResult(name); }, neon: b == buttons[0])); }
        sp.Children.Add(bp);
        var card = new Border { Style = (Style)FindResource("Panel"), MaxWidth = 860, Padding = new Thickness(34, 28, 34, 28), Background = Br("#F00A1020"), BorderBrush = Br("#FFB347"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Child = sp };
        shade.Children.Add(card);
        Grid.SetRowSpan(shade, 2); _so!.Children.Add(shade);
        var keyed = ShootoutTestAnswers.FirstOrDefault(x => x.StartsWith(title + "=>"));
        if (keyed != null || ShootoutTestAnswers.Any(x => !x.Contains("=>")))
        {   // test aid: "TITLE=>ANSWER" answers that card every time; a plain answer is used once, in order
            var a = keyed != null ? keyed[(title.Length + 2)..] : ShootoutTestAnswers.First(x => !x.Contains("=>"));
            if (keyed == null) { var l = ShootoutTestAnswers.ToList(); l.Remove(a); ShootoutTestAnswers.Clear(); foreach (var x in l) ShootoutTestAnswers.Enqueue(x); }
            _ = Task.Delay(1500).ContinueWith(_ => Dispatcher.BeginInvoke(async () =>
            {
#if DEVTOOLS
                if (WebTestDir is { } d) await SoShotAsync(d, "card-" + ShootoutCardLog.Count);
#endif
                tcs.TrySetResult(a);
            }));
        }
        var res = await tcs.Task;
        _so.Children.Remove(shade);
        ShootoutCardLog[^1] += "\n→ " + res;
        return res;
    }

    public async Task SoShotAsync(string dir, string name)
    {
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var root = (FrameworkElement)Content;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        Directory.CreateDirectory(dir);
        using var fs = File.Create(Path.Combine(dir, name + ".png")); enc.Save(fs);
    }

    // ---------------- results ----------------

    public void ShowSoResults(ShootoutRun run)
    {
        BuildShootoutView();
        _soShown = run;
        var sp = new StackPanel();
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp };
        var h = run.Hardware;
        var hw = $"{h["cpu"]} · {h["gpu"]}{(h["vram_gb"] != null ? $" ({h["vram_gb"]} GB)" : "")} · {h["ram_gb"]} GB RAM";
        int done = run.Rows.Count(r => r.Status == "done"), failed = run.Rows.Count(r => r.Failed), pending = run.Rows.Count(r => r.Status == "pending");
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var ht = new StackPanel();
        ht.Children.Add(Tx($"Shootout of {run.Started}  ·  {StatusText(run)}", 20, "#EAFFFF", bahn: true));
        ht.Children.Add(Tx($"{hw}  ·  {done} measured, {failed} couldn't run{(pending > 0 ? $", {pending} not run yet" : "")}" + (run.Seconds is double sec ? $"  ·  took {Duration(sec / 60)}" : "") + $"  ·  quality: {(run.Settings.Quality == "none" ? "not tested" : run.Settings.Quality)}", 13, "#9FC4E8"));
        head.Children.Add(ht);
        var hb = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (run.CanResume && _soRunner == null) hb.Children.Add(Btn("RESUME", (_, _) => { _ = LoadSetupThenResumeAsync(run.Id); }, neon: true));
        hb.Children.Add(Btn("SHARE IMAGE", (_, _) => _ = ShareShootoutAsync(run), neon: !run.CanResume));
        if (PendingCleanup().Count > 0 && _soRunner == null) hb.Children.Add(Btn("CLEAN UP DOWNLOADS", (_, _) => _ = AskCleanupAsync(run)));
        DockPanel.SetDock(hb, Dock.Right); head.Children.Insert(0, hb);
        sp.Children.Add(head);

        // the picks
        var picks = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 4) };
        foreach (var p in Picks.Of(run))
        {
            var c = new StackPanel();
            c.Children.Add(Tx(p.Title, 13, "#6FA8D8", bahn: true));
            if (p.Row != null) c.Children.Add(Tx($"{p.Row.ModelName} · {p.Row.EngineName} {p.Row.EngineVersion}", 17, "#FFFFFF", w: FontWeights.SemiBold));
            c.Children.Add(Tx(p.Why, 13, "#9FC4E8"));
            if (p.Row != null && _soRunner == null) { var b = Btn("USE THIS SETUP", (_, _) => _ = UseSetupAsync(p.Row), small: true); b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 10, 0, 0); c.Children.Add(b); }
            var card = Card(c, 16); card.Margin = new Thickness(0, 0, 12, 12);
            if (p.Title == "BEST BALANCE" && p.Row != null) card.BorderBrush = Br("#9939FF9E");
            picks.Children.Add(card);
        }
        sp.Children.Add(picks);

        // the chart
        var chartBox = new StackPanel();
        var toggles = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var (id, label) in new[] { ("write", "WRITING SPEED"), ("read", "READING SPEED"), ("quality", "QUALITY") })
        {
            var r = new RadioButton { Content = label, Style = (Style)FindResource("TabPill"), GroupName = "soChart", IsChecked = _soChart == id };
            r.Click += (_, _) => { _soChart = id; ShowSoResults(run); };
            toggles.Children.Add(r);
        }
        chartBox.Children.Add(toggles);
        chartBox.Children.Add(new ShootoutChart(run.Rows, _soChart) { Height = Math.Max(140, 34 * run.Rows.Count + 20) });
        sp.Children.Add(Card(chartBox));

        // the table
        var compareRuns = ShootoutRun.All().Where(r => r.Id != run.Id && r.Rows.Any(x => x.Status == "done")).ToList();
        var cmpBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var cmpLabel = Tx("COMPARE WITH:", 13, "#6FA8D8", bahn: true); cmpLabel.Margin = new Thickness(0, 0, 18, 0); cmpBar.Children.Add(cmpLabel);
        foreach (var (id, label) in new[] { ((string?)null, "NONE") }.Concat(compareRuns.Take(6).Select(r => ((string?)r.Id, r.Started.Length >= 16 ? r.Started[5..16] : r.Id))))
        {
            var rb = new RadioButton { Content = label, Style = (Style)FindResource("TabPill"), GroupName = "soCmp", IsChecked = _soCompare == id };
            rb.Click += (_, _) => { _soCompare = id; ShowSoResults(run); };
            cmpBar.Children.Add(rb);
        }
        if (compareRuns.Count > 0) sp.Children.Add(cmpBar);
        var earlier = _soCompare != null ? ShootoutRun.Load(_soCompare) : null;
        sp.Children.Add(Card(Table(run, earlier)));
        if (run.Skipped.Count > 0) sp.Children.Add(Card(new StackPanel { Children = { Head("NOT RUN (WON'T WORK TOGETHER)"), Tx(string.Join("\n", run.Skipped), 12.5, "#C9A06A") } }));
        if (run.Notes.Count > 0) sp.Children.Add(Card(new StackPanel { Children = { Head("NOTES"), Tx(string.Join("\n", run.Notes), 12.5, "#7F9BB8") } }));
        SetBody(scroll, _soTabResults);
    }

    async Task LoadSetupThenResumeAsync(string id) { if (_soEngineList.Count == 0) { _soEngineList = await Inventory.FindEnginesAsync(CancellationToken.None); _soModelList = Inventory.FindModels(_soEngineList); _soCat = Catalog.Load(); } BuildSetup(); await ResumeShootoutAsync(id); }

    static string StatusText(ShootoutRun r) => r.Status switch
    {
        "done" => "finished", "running" => "running now", "paused" => "paused", "cancelled" => "cancelled (can be resumed)", "interrupted" => "interrupted (can be resumed)", _ => r.Status,
    };

    UIElement Table(ShootoutRun run, ShootoutRun? earlier)
    {
        // the under-the-hood columns appear only when at least one combo has the number (engines that don't report it show "–")
        bool anyHit = run.Rows.Any(r => r.ExpertHitPct != null), anyMtp = run.Rows.Any(r => r.MtpAcceptPct != null), anyVram = run.Rows.Any(r => r.VramFreeMinGb != null);
        var cols = new List<(string id, string label, double w)>
        {
            ("model", "MODEL", 2.4), ("engine", "ENGINE", 1.3), ("ctx", "CONTEXT", 0.9), ("write", "WRITING tok/s", 1.1), ("read", "READING tok/s", 1.1),
            ("quality", "QUALITY", 0.8),
        };
        if (anyHit) cols.Add(("hit", "EXPERT HIT", 0.85));
        if (anyMtp) cols.Add(("mtp", "MTP ACCEPT", 0.85));
        if (anyVram) cols.Add(("vram", "VRAM FREE", 0.85));
        cols.AddRange(new[] { ("load", "LOAD", 0.9), ("status", "STATUS", 1.6), ("keep", "", 0.8) });
        int Col(string id) => cols.FindIndex(c => c.id == id);
        int nMeasured = Col("load") + 1 - 3;              // the cells a failure label spans (WRITING … LOAD)
        var g = new Grid();
        foreach (var c in cols) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c.w, GridUnitType.Star) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < cols.Count; i++)
        {
            var (id, label, _) = cols[i];
            if (label.Length == 0) continue;
            var b = new Button { Content = label + (_soSort == id ? (_soSortDesc ? " ▼" : " ▲") : ""), Style = (Style)FindResource("SmallGhostButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 6, 8), ToolTip = "Sort by this column" };
            b.Click += (_, _) => { if (_soSort == id) _soSortDesc = !_soSortDesc; else { _soSort = id; _soSortDesc = id is "write" or "read" or "quality" or "hit" or "mtp" or "vram"; } ShowSoResults(run); };
            b.ToolTip = id switch
            {
                "hit" => "Expert hit: how often the part of the model it needed was already on the graphics card. Higher = faster. Reported by the engine.",
                "mtp" => "MTP accept: how often the speed-up guesses paid off (accepted of drafted). Reported by the engine.",
                "vram" => "VRAM free: the least graphics-card memory left during this combo (measured by Tired's AI Monitor). Under 0.5 GB, Windows may start swapping and speed can fall apart.",
                _ => "Sort by this column",
            };
            Grid.SetColumn(b, i); g.Children.Add(b);
        }
        IEnumerable<ComboRow> rows = run.Rows;
        Func<ComboRow, object> key = _soSort switch
        {
            "model" => r => r.ModelName, "engine" => r => r.EngineName + r.EngineVersion, "ctx" => r => r.Context, "read" => r => r.Read ?? -1, "quality" => r => r.Quality ?? -1,
            "load" => r => r.LoadSeconds ?? 1e9, "status" => r => r.Status + r.Label,
            "hit" => r => r.ExpertHitPct ?? -1, "mtp" => r => r.MtpAcceptPct ?? -1, "vram" => r => r.VramFreeMinGb ?? -1, _ => r => r.Write ?? -1,
        };
        rows = _soSortDesc ? rows.OrderByDescending(key) : rows.OrderBy(key);
        int row = 1;
        foreach (var r in rows)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var bg = new Border { Background = Br(row % 2 == 0 ? "#0CFFFFFF" : "#00000000"), CornerRadius = new CornerRadius(6) };
            Grid.SetRow(bg, row); Grid.SetColumnSpan(bg, cols.Count); g.Children.Add(bg);
            void Cell(int col, string text, string color = "#E6F6FF", string? tip = null, double size = 14)
            {
                var t = Tx(text, size, color); t.Margin = new Thickness(6, 7, 6, 7); t.TextWrapping = TextWrapping.Wrap; t.ToolTip = tip;
                Grid.SetRow(t, row); Grid.SetColumn(t, col); g.Children.Add(t);
            }
            Cell(0, r.ModelName, tip: $"{r.Format} · {r.Quant} · {r.SizeBytes / 1073741824.0:0.0} GB · {r.ModelFile}");
            Cell(1, $"{r.EngineName} {r.EngineVersion}" + (r.EngineSource == "downloaded" ? " (test)" : ""));
            Cell(2, r.ContextLabel);
            var old = earlier?.Rows.Where(x => (x.ModelId == r.ModelId || x.ModelFile.Equals(r.ModelFile, StringComparison.OrdinalIgnoreCase)) && x.EngineKind == r.EngineKind && x.Context == r.Context && x.Status == "done")
                .OrderByDescending(x => x.EngineVersion == r.EngineVersion).FirstOrDefault();
            if (r.Status == "done")
            {
                string Delta(double? now, double? was)
                {
                    if (now is not double a || was is not double b || b <= 0) return "";
                    var d = (int)Math.Round((a - b) / b * 100);
                    return d > 0 ? $"  (+{d}%)" : d < 0 ? $"  ({d}%)" : "  (±0%)";
                }
                Cell(3, (r.Write?.ToString("0.0") ?? "–") + Delta(r.Write, old?.Write), "#FFFFFF", r.WriteRuns.Count > 0 ? "runs: " + string.Join(", ", r.WriteRuns.Select(x => x.ToString("0.0"))) : null);
                Cell(4, (r.Read?.ToString("N0") ?? "–") + Delta(r.Read, old?.Read), "#FFFFFF", r.ReadRuns.Count > 0 ? "runs: " + string.Join(", ", r.ReadRuns.Select(x => x.ToString("N0"))) + (r.PromptTokens is int pt ? $" · {pt:N0}-token prompt" : "") : null);
                Cell(5, r.Quality?.ToString("0.#") ?? "–", "#FFFFFF", r.QualityNote.Length > 0 ? r.QualityNote : null);
                const string NotReported = "this engine doesn't report it";
                if (anyHit) Cell(Col("hit"), r.ExpertHitPct is double eh ? $"{eh:0.0}%" : "–", r.ExpertHitPct is double eh2 && eh2 < 90 ? "#FFB347" : "#FFFFFF", r.ExpertHitPct != null ? "average over the speed runs (engine-reported)" : NotReported);
                if (anyMtp) Cell(Col("mtp"), r.MtpAcceptPct is double ma ? $"{ma:0}%" : "–", "#FFFFFF", r.MtpAcceptPct != null ? $"{r.DraftsAccepted:N0} of {r.DraftsOffered:N0} drafted tokens accepted (engine-reported)" : "no drafting reported");
                if (anyVram) Cell(Col("vram"), r.VramFreeMinGb is double vf ? $"{vf:0.0} GB" : "–", r.VramFreeMinGb is < 0.5 ? "#FFB347" : "#FFFFFF", r.VramFreeMinGb is < 0.5 ? "Under 0.5 GB free: Windows may start swapping graphics memory, and speed can fall apart." : "lowest free graphics-card memory during this combo (measured by Tired's AI Monitor)");
                Cell(Col("load"), r.LoadSeconds is double ls ? $"{ls:0} s {r.StartKind}" : "–", "#9FC4E8", "time from starting the engine to the first answer; cold = the first time these files were loaded in this Shootout");
                Cell(Col("status"), "✓ measured", "#39FF9E", $"{r.When} · GPU up to {r.GpuTempMax:0} °C · {r.VramUsedGb:0.0} GB on the card · lowest free RAM {r.RamFreeMinGb:0.0} GB");
            }
            else if (r.Failed)
            {
                var detail = ShootoutRunner.PlainDetail(r.Detail);
                var t = Tx(r.Label, 14, "#FFB347", w: FontWeights.SemiBold); t.Margin = new Thickness(6, 7, 6, 7); t.ToolTip = detail;
                Grid.SetRow(t, row); Grid.SetColumn(t, 3); Grid.SetColumnSpan(t, nMeasured); g.Children.Add(t);
                Cell(Col("status"), ShootoutRunner.Reason(r), "#C9A06A", "Engine says: " + detail, 12.5);
            }
            else
            {
                var t = Tx("not run yet", 14, "#7F9BB8"); t.Margin = new Thickness(6, 7, 6, 7);
                Grid.SetRow(t, row); Grid.SetColumn(t, 3); Grid.SetColumnSpan(t, nMeasured); g.Children.Add(t);
                Cell(Col("status"), "pending", "#7F9BB8");
            }
            if (r.CatalogId != null && Downloads.Manifest().Any(m => m.CatalogId == r.CatalogId))
            {
                var keep = new CheckBox { Content = Tx("Keep this", 12.5, "#9FC4E8"), Style = (Style)FindResource("NeonCheck"), IsChecked = run.Rows.Any(x => x.CatalogId == r.CatalogId && x.Keep), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Keep the downloaded file: it moves into your normal models or engines folder instead of being deleted" };
                var id = r.CatalogId;
                keep.Click += (_, _) => { foreach (var x in run.Rows.Where(x => x.CatalogId == id)) x.Keep = keep.IsChecked == true; run.Save(); };
                Grid.SetRow(keep, row); Grid.SetColumn(keep, Col("keep")); g.Children.Add(keep);
            }
            row++;
        }
        return g;
    }

    void ShowSoHistory()
    {
        var sp = new StackPanel();
        var all = ShootoutRun.All();
        if (all.Count == 0) sp.Children.Add(Tx("No Shootouts yet.", 16, "#9FC4E8"));
        foreach (var r in all)
        {
            var p = Picks.Of(r);
            var line = new DockPanel();
            var b = Btn("OPEN", (_, _) => ShowSoResults(r)); b.VerticalAlignment = VerticalAlignment.Center; b.Margin = new Thickness(0); DockPanel.SetDock(b, Dock.Right); line.Children.Add(b);
            var t = new StackPanel();
            t.Children.Add(Tx($"{r.Started}  ·  {StatusText(r)}  ·  {r.Rows.Count(x => x.Status == "done")} of {r.Rows.Count} combos measured", 16, "#EAFFFF"));
            t.Children.Add(Tx($"{string.Join(", ", r.Rows.Select(x => x.EngineName + " " + x.EngineVersion).Distinct())}  ·  fastest: {(p[0].Row is { } f ? $"{f.ModelName} on {f.EngineName} {f.EngineVersion}, {f.Write:0} tok/s" : "–")}", 13, "#9FC4E8"));
            line.Children.Add(t);
            sp.Children.Add(Card(line, 14));
        }
        SetBody(new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, _soTabHistory);
    }

    // ---------------- use this setup ----------------

    async Task UseSetupAsync(ComboRow r)
    {
        if (_soEngineList.Count == 0) { _soEngineList = await Inventory.FindEnginesAsync(CancellationToken.None); _soModelList = await Task.Run(() => Inventory.FindModels(_soEngineList)); }
        var (_, engines, models) = Choices();
        var e = engines.FirstOrDefault(x => x.Id == r.EngineId) ?? CatalogEngine(r);
        var m = models.FirstOrDefault(x => x.Id == r.ModelId) ?? CatalogModel(r);
        if (m != null && m.CatalogId != null && !m.Files.All(File.Exists))      // a kept download: it's in the models folder now
            m = _soModelList.FirstOrDefault(x => x.Files.Count > 0 && Path.GetFileName(x.Files[0]).Equals(Path.GetFileName(m.Files[0]), StringComparison.OrdinalIgnoreCase)) ?? m;
        if (e == null || m == null || e.Source == "downloaded" && !File.Exists(e.Exe) || m.Files.Any(f => !File.Exists(f)))
        {
            await SoCardAsync("CAN'T USE THIS SETUP", "Its engine or model files aren't on this PC any more (a test download that was deleted?). Tick “Keep this” before cleaning up to keep a downloaded one.", "CLOSE");
            return;
        }
        // downloaded test files are kept for it (moved out of the Shootout's cache, so the clean-up never deletes them)
        var dlIds = new[] { m.CatalogId, e.CatalogId }.Where(id => id != null && Downloads.Manifest().Any(d => d.CatalogId == id)).Select(id => id!).ToList();
        string keepNote = dlIds.Count == 0 ? "" : $"\n\nIt uses files the Shootout downloaded: they're kept (moved to {Downloads.KeepModelsFolder}{(e.CatalogId != null && dlIds.Contains(e.CatalogId) ? " and " + Downloads.KeepEnginesFolder : "")}) instead of being deleted.";
        var (kind, url, model, start, stop) = SetupCommands(e, m, r.Context);
        var text = $"{r.ModelName} on {e.Label} at {r.ContextLabel} becomes Tired's AI Monitor's default.\n\nWhat changes in Settings:\n" +
                   $"•  Engine: {Services.Engines.Engines.NameOf(Profile.S.EngineKind)} at {Profile.S.BaseUrl}  →  {Services.Engines.Engines.NameOf(kind)} at {url}\n" +
                   $"•  Model: {(Profile.S.Model.Length > 0 ? Profile.S.Model : "(the engine's own)")}  →  {model}\n" +
                   $"•  Start command: {(Profile.S.StartCommand.Length > 0 ? Profile.S.StartCommand : "(none)")}\n      →  {start}\n" +
                   $"•  Stop command: {(Profile.S.StopCommand.Length > 0 ? Profile.S.StopCommand : "(none)")}  →  {(stop.Length > 0 ? stop : "(AI Monitor ends the engine it started)")}\n\n" +
                   "Your old settings are kept in the profile folder (settings.before-shootout.json) so you can go back." + keepNote;
        if (await SoCardAsync("USE THIS SETUP?", text, "USE THIS SETUP", "CANCEL") != "USE THIS SETUP") return;
        if (dlIds.Count > 0)
        {
            try
            {
                var moved = Downloads.KeepNow(dlIds);
                string Map(string p) { foreach (var (from, to) in moved) if (p.StartsWith(from, StringComparison.OrdinalIgnoreCase)) return to + p[from.Length..]; return p; }
                m = new ModelItem { Id = m.Id, Name = m.Name, Format = m.Format, Quant = m.Quant, SizeBytes = m.SizeBytes, Path = Map(m.Path), Files = m.Files.Select(Map).ToList(), StrataPreset = m.StrataPreset, OllamaName = m.OllamaName };
                e = new EngineInstall { Kind = e.Kind, Exe = Map(e.Exe), Version = e.Version, Source = "installed" };
                foreach (var x in _soShown?.Rows ?? new()) if (x.CatalogId != null && dlIds.Contains(x.CatalogId)) x.Keep = true;
                _soShown?.Save();
            }
            catch (Exception ex) { await SoCardAsync("DIDN'T WORK", "Couldn't keep the downloaded files: " + ex.Message, "CLOSE"); return; }
            (kind, url, model, start, stop) = SetupCommands(e, m, r.Context);
        }
        try { File.Copy(Path.Combine(Profile.Dir, "settings.json"), Path.Combine(Profile.Dir, "settings.before-shootout.json"), true); } catch { }
        if (e.Kind == "Ollama" && m.Format == Inventory.FmtGguf)
        {
            var (code, o) = await Inventory.RunAsync(e.Exe, $"create {model} -f \"{WriteModelfile(m)}\"", 1800, CancellationToken.None);
            if (code != 0) { await SoCardAsync("DIDN'T WORK", "Ollama couldn't import the model: " + Launcher.Tail(o, 300), "CLOSE"); return; }
        }
        Profile.S.EngineKind = kind; Profile.S.BaseUrl = url; Profile.S.Model = model; Profile.S.StartCommand = start; Profile.S.StopCommand = stop;
        Profile.Save();
        _soStatus.Text = $"Done: {r.ModelName} on {e.Label} is the default. It starts with Tired's AI Monitor next time (or press start in Settings).";
        ShootoutCardLog.Add("USED: " + r.Key);
    }

    /// <summary>A downloaded model or engine of an earlier run (it's not ticked on the setup screen now).</summary>
    ModelItem? CatalogModel(ComboRow r) =>
        _soCat.Models.FirstOrDefault(c => "catalog:" + c.Id == r.ModelId) is { } c
            ? new ModelItem { Id = r.ModelId, Name = c.Name, Format = Inventory.FmtGguf, Quant = c.Quant, SizeBytes = c.Size, MaxContext = c.Context, KvBytesPerToken = c.KvBytesPerToken, CatalogId = c.Id, Files = Downloads.ModelFiles(c), Path = Downloads.ModelFiles(c)[0] }
            : null;
    EngineInstall? CatalogEngine(ComboRow r) =>
        r.EngineSource == "downloaded" && _soCat.Engines.FirstOrDefault(c => r.EngineId.Contains(Downloads.EngineFolder(c), StringComparison.OrdinalIgnoreCase)) is { } c
            ? new EngineInstall { Kind = c.EngineKind, Exe = r.EngineId.Split('|', 2)[1], Version = c.Revision, Source = "downloaded", CatalogId = c.Id }
            : null;

    static string WriteModelfile(ModelItem m)
    {
        var p = Path.Combine(Paths.Data, "shootout", "Modelfile-default"); Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, $"FROM \"{m.Path}\"\n"); return p;
    }

    /// <summary>The engine address, model name and start/stop commands that run this combo the way the Shootout ran it.</summary>
    static (string kind, string url, string model, string start, string stop) SetupCommands(EngineInstall e, ModelItem m, int ctx)
    {
        switch (e.Kind)
        {
            case "LlamaCpp":
                return ("LlamaCpp", "http://127.0.0.1:8080/", "local",
                    $"\"{e.Exe}\" -m \"{m.Path}\" -c {ctx} --host 127.0.0.1 --port 8080 -a local -fit on -fitt 1024 -fa on -np 1 -ctk q8_0 -ctv q8_0", "");
            case "Strata":
                var dataDir = Profile.StrataDataDir();
                var env = dataDir.Length > 0 ? $"set \"STRATA_DATA_DIR={dataDir}\" && " : "";
                return ("Strata", "http://127.0.0.1:8080/", "",
                    $"{env}\"{e.Exe}\" launch --preset {m.StrataPreset} --context {ctx} --no-tui --yes",
                    $"{env}\"{e.Exe}\" launch --stop --preset {m.StrataPreset}");
            case "Basalt":
                {
                    var cfg = Path.Combine(Paths.Data, "shootout", "basalt-default.json");
                    Directory.CreateDirectory(Path.GetDirectoryName(cfg)!);
                    var j = new JsonObject
                    {
                        ["version"] = 2, ["models"] = new JsonArray(new JsonObject { ["model"] = m.Path.Replace('\\', '/'), ["alias"] = "local", ["gpu"] = "0", ["kv"] = "int8", ["max-context"] = ctx, ["max-running"] = 1 }),
                        ["engine"] = new JsonObject(), ["server"] = new JsonObject { ["host"] = "127.0.0.1", ["port"] = 8080 },
                    };
                    foreach (var f in Inventory.BasaltConfigs(e)) if (Inventory.ReadJsonc(f)?["engine"] is JsonObject eng) { j["engine"] = eng.DeepClone(); break; }
                    File.WriteAllText(cfg, j.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    return ("Basalt", "http://127.0.0.1:8080/", "local", $"\"{e.Exe}\" serve --config \"{cfg}\"", "");
                }
            default:
                var name = m.OllamaName ?? ("local-" + Path.GetFileNameWithoutExtension(m.Path).ToLowerInvariant().Replace('_', '-'));
                return ("Ollama", "http://127.0.0.1:11434/", name, $"\"{e.Exe}\" serve", "");
        }
    }

    // ---------------- share ----------------

    async Task ShareShootoutAsync(ShootoutRun run)
    {
        var bmp = ShootoutShare.Render(run);
        var path = ShootoutShare.Save(bmp, run);
        try { ShareImage.Copy(bmp); } catch { }
        ShootoutShareLastPath = path;
        var img = new Image { Source = bmp, MaxHeight = 600, Stretch = Stretch.Uniform };
        await SoCardAsync("SHARE IMAGE", $"Saved as {Path.GetFileName(path)} in your exports folder and copied: paste it into Facebook with Ctrl+V. It shows the PC's parts, the table, the chart and the picks; no folders, user names or persona names.", img, "CLOSE");
    }

    public string? ShootoutShareLastPath { get; private set; }
}

/// <summary>Horizontal bars, one per combo: writing speed, reading speed or quality. Failed combos show their label.</summary>
public sealed class ShootoutChart : FrameworkElement
{
    readonly List<ComboRow> _rows; readonly string _what;
    public ShootoutChart(List<ComboRow> rows, string what) { _rows = rows; _what = what; }
    public static double? Value(ComboRow r, string what) => what switch { "read" => r.Read, "quality" => r.Quality, _ => r.Write };

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, labelW = Math.Min(380, w * 0.36), barX = labelW + 12, barW = Math.Max(50, w - barX - 90), rowH = 34;
        var rows = _rows.OrderByDescending(r => Value(r, _what) ?? -1).ToList();
        double max = rows.Select(r => Value(r, _what) ?? 0).DefaultIfEmpty(0).Max();
        if (_what == "quality") max = 100;
        if (max <= 0) max = 1;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var best = rows.FirstOrDefault(r => Value(r, _what) != null);
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i]; double y = 10 + i * rowH;
            var label = $"{r.ModelName} · {r.EngineName} {r.EngineVersion} · {r.ContextLabel}";
            var ft = Neon.Text(label, Neon.Segoe, 13, Neon.B(Neon.Muted), dpi); ft.MaxTextWidth = labelW; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis; ft.TextAlignment = TextAlignment.Right;
            dc.DrawText(ft, new Point(0, y + (rowH - 10 - ft.Height) / 2));
            var v = Value(r, _what);
            dc.DrawRoundedRectangle(Neon.B(Neon.Cyan, 0.06), null, new Rect(barX, y, barW, rowH - 10), 6, 6);
            if (v is double val)
            {
                var len = Math.Max(4, barW * val / max);
                var fill = new LinearGradientBrush(Neon.Cyan, r == best ? Neon.Green : Neon.Blue, 0); fill.Freeze();
                dc.DrawRoundedRectangle(fill, null, new Rect(barX, y, len, rowH - 10), 6, 6);
                var vt = Neon.Text(_what == "read" ? val.ToString("N0") : val.ToString("0.#"), Neon.SegoeBold, 13, Brushes.White, dpi);
                dc.DrawText(vt, new Point(barX + len + 8, y + (rowH - 10 - vt.Height) / 2));
            }
            else
            {
                var lt = Neon.Text(r.Failed ? r.Label : r.Status == "pending" ? "not run yet" : "not tested", Neon.Segoe, 13, Neon.B(r.Failed ? Neon.Amber : Neon.Dim), dpi);
                dc.DrawText(lt, new Point(barX + 10, y + (rowH - 10 - lt.Height) / 2));
            }
        }
    }
}
