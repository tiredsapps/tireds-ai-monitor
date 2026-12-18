using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using AIMonitor.Services;
using AIMonitor.Services.Shootout;

namespace AIMonitor;

/// <summary>The Shootout's share image: the PC's parts, the table, the writing-speed chart and the three picks, in the
/// neon style of the benchmark card. Only model, engine and hardware names: no folders, user names or persona names.</summary>
public static class ShootoutShare
{
    static SolidColorBrush Hex(string c) => new((Color)ColorConverter.ConvertFromString(c));
    static readonly FontFamily Segoe = new("Segoe UI"), Bahn = new("Bahnschrift");

    /// <summary>Names that must never be on a shared picture: the Windows user name and persona names (a model or preset
    /// named after one shows as "private").</summary>
    static List<string> Private()
    {
        var l = new List<string> { Environment.UserName };
        try { foreach (var p in PersonaStore.LoadAll()) { l.Add(p.Name); l.Add(p.Label); } } catch { }
        return l.Where(x => x is { Length: >= 3 } && !x.Equals("none", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
    static List<string>? _private;
    public static string Hide(string s)
    {
        _private ??= Private();
        foreach (var n in _private) s = System.Text.RegularExpressions.Regex.Replace(s, @"(?<![A-Za-z0-9])" + System.Text.RegularExpressions.Regex.Escape(n) + @"(?![A-Za-z0-9])", "private", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return s;
    }

    /// <summary>Every text on the image, for the privacy test.</summary>
    public static List<string> Texts(ShootoutRun run)
    {
        var l = new List<string> { "FIND MY FASTEST SETUP", Hardware(run), Subtitle(run) };
        foreach (var r in Rows(run)) l.AddRange(new[] { r.ModelName, $"{r.EngineName} {r.EngineVersion}", r.ContextLabel, r.Label, Why(r) });
        l.Add(Legend(run));
        foreach (var p in Picks.Of(run)) { l.Add(p.Title); l.Add(p.Why); if (p.Row != null) l.Add($"{p.Row.ModelName} · {p.Row.EngineName} {p.Row.EngineVersion}"); }
        return l.Select(Hide).ToList();
    }

    public static string Hardware(ShootoutRun run)
    {
        var h = run.Hardware;
        var parts = new List<string>();
        if (h["cpu"]?.ToString() is { Length: > 0 } c) parts.Add(Clean(c));
        if (h["gpu"]?.ToString() is { Length: > 0 } g) parts.Add(Clean(g) + (h["vram_gb"] != null ? $" {h["vram_gb"]} GB" : ""));
        if (h["ram_gb"] != null) parts.Add($"{h["ram_gb"]} GB RAM");
        return string.Join("  ·  ", parts);
    }

    static string Clean(string s) => System.Text.RegularExpressions.Regex.Replace(s.Replace("NVIDIA GeForce ", "").Replace("(R)", "").Replace("(TM)", ""), @"\s+(\d+-Core Processor|with Radeon Graphics)", "").Trim();

    /// <summary>" (10 pairs can't work together, 2 contexts too long)": a skip "… at 128K: …" is one context, not a pair.</summary>
    static string SkipNote(ShootoutRun run)
    {
        int ctx = run.Skipped.Count(x => System.Text.RegularExpressions.Regex.IsMatch(x, @" at [^:]+: ")), pairs = run.Skipped.Count - ctx;
        var bits = new List<string>();
        if (pairs > 0) bits.Add($"{pairs} pair{(pairs == 1 ? "" : "s")} can't work together");
        if (ctx > 0) bits.Add($"{ctx} context{(ctx == 1 ? "" : "s")} too long");
        return bits.Count > 0 ? " (" + string.Join(", ", bits) + ")" : "";
    }

    static string Subtitle(ShootoutRun run)
    {
        int combos = run.Rows.Count, engines = run.Rows.Select(r => r.EngineId).Distinct().Count(), models = run.Rows.Select(r => r.ModelId).Distinct().Count();
        return $"{models} model{(models == 1 ? "" : "s")}, {engines} engine{(engines == 1 ? "" : "s")} · {combos} combo{(combos == 1 ? "" : "s")} tested{SkipNote(run)} · quality {(run.Settings.Quality == "none" ? "not tested" : run.Settings.Quality == "full" ? "full (57 tasks)" : "quick (15 tasks)")} · {(run.Started.Length >= 10 ? run.Started[..10] : "")}";
    }

    /// <summary>The under-the-hood line of a combo: why it is fast or slow, only with the numbers its engine reports.</summary>
    public static string Why(ComboRow r)
    {
        if (r.Status != "done") return "";
        var parts = new List<string>();
        if (r.ExpertHitPct is double h) parts.Add($"expert hit {h:0.0}%");
        if (r.MtpAcceptPct is double m) parts.Add($"MTP accept {m:0}%");
        if (r.VramFreeMinGb is double v) parts.Add($"{v:0.0} GB VRAM free" + (v < 0.5 ? " (tight)" : ""));
        return string.Join(" · ", parts);
    }

    static string Legend(ShootoutRun run) =>
        run.Rows.Any(r => Why(r).Length > 0)
            ? "Expert hit = how often the part of the model it needed was already on the graphics card · MTP accept = how often the speed-up guesses paid off · VRAM free = the least graphics memory left (under 0.5 GB, speed can fall apart)"
            : "";

    static List<ComboRow> Rows(ShootoutRun run) => run.Rows.OrderByDescending(r => r.Write ?? -1).ThenBy(r => r.ModelName).Take(12).ToList();

    public static BitmapSource Render(ShootoutRun run)
    {
        var rows = Rows(run);
        double W = 1200, H = 760 + rows.Count * 98;
        var root = ShareImage.Background(W, H);
        var col = new StackPanel { Margin = new Thickness(56, 46, 56, 40) };
        root.Children.Add(col);

        var top = new DockPanel();
        var mk = ShareImage.Mark(24); DockPanel.SetDock(mk, Dock.Right); mk.VerticalAlignment = VerticalAlignment.Top; mk.Margin = new Thickness(20, 8, 0, 0);
        top.Children.Add(mk);
        var tt = new StackPanel();
        tt.Children.Add(ShareImage.T("L O C A L   A I   S H O O T O U T", 18, "#6FA8D8"));
        tt.Children.Add(ShareImage.T("FIND MY FASTEST SETUP", 48, "#FFFFFF"));
        top.Children.Add(tt);
        col.Children.Add(top);
        col.Children.Add(ShareImage.T(Hardware(run), 22, "#9FC4E8", bahn: false));
        col.Children.Add(ShareImage.T(Subtitle(run), 18, "#7F9BB8", bahn: false));

        // picks
        var picks = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 22, 0, 18) };
        foreach (var p in Picks.Of(run))
        {
            var sp = new StackPanel();
            sp.Children.Add(ShareImage.T(p.Title + (p.Why.Contains(" tie at ") ? "  (TIE)" : ""), 16, p.Title == "BEST BALANCE" ? "#39FF9E" : "#7FF3FF"));
            if (p.Row != null)
            {
                sp.Children.Add(ShareImage.T(Hide(p.Row.ModelName), 20, "#FFFFFF", bahn: false));
                sp.Children.Add(ShareImage.T($"{p.Row.EngineName} {p.Row.EngineVersion} · {(p.Row.Write is double w ? w.ToString("0") + " tok/s" : "")}{(p.Row.Quality is double q ? $" · quality {q:0.#}" : "")}", 16, "#9FC4E8", bahn: false));
            }
            else sp.Children.Add(new TextBlock { Text = Hide(p.Why), FontSize = 15, FontFamily = Segoe, Foreground = Hex("#9FC4E8"), TextWrapping = TextWrapping.Wrap });
            picks.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1.5), Padding = new Thickness(16, 12, 16, 14), Margin = new Thickness(0, 0, 14, 0),
                BorderBrush = Hex(p.Title == "BEST BALANCE" ? "#9939FF9E" : "#557FC8FF"), Background = Hex("#14FFFFFF"), Child = sp,
            });
        }
        col.Children.Add(picks);

        // table with bars: model · engine · context | writing bar | reading | quality | status
        double maxW = Math.Max(1, rows.Select(r => r.Write ?? 0).DefaultIfEmpty(0).Max());
        var head = Row("MODEL · ENGINE · CONTEXT", "WRITING tok/s", "READING tok/s", "QUALITY", true);
        col.Children.Add(head);
        foreach (var r in rows)
        {
            var why = Why(r);
            var g = new Grid { Height = why.Length > 0 ? 92 : 70, Margin = new Thickness(0, 6, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.Children.Add(new Border { Background = Hex("#0DFFFFFF"), CornerRadius = new CornerRadius(10) });
            Grid.SetColumnSpan(g.Children[0], 4);
            var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 10, 0) };
            name.Children.Add(ShareImage.T(Hide(r.ModelName), 19, "#FFFFFF", bahn: false));
            name.Children.Add(ShareImage.T($"{r.EngineName} {r.EngineVersion} · {r.ContextLabel}", 15, "#9FC4E8", bahn: false));
            if (why.Length > 0)
            {   // cyan, with only a tight VRAM figure in amber (the hit and accept figures aren't flagged)
                var tb = ShareImage.T("", 14, "#7FF3FF", bahn: false); tb.Inlines.Clear();
                var vram = r.VramFreeMinGb is double v && v < 0.5 ? $"{v:0.0} GB VRAM free (tight)" : null;
                var cut = vram != null ? why.LastIndexOf(vram, StringComparison.Ordinal) : -1;
                if (cut < 0) tb.Inlines.Add(new System.Windows.Documents.Run(why));
                else
                {
                    if (cut > 0) tb.Inlines.Add(new System.Windows.Documents.Run(why[..cut]));
                    tb.Inlines.Add(new System.Windows.Documents.Run(vram) { Foreground = Hex("#FFB347") });
                }
                name.Children.Add(tb);
            }
            g.Children.Add(name);
            if (r.Status == "done" && r.Write is double w)
            {
                var bar = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w / maxW, GridUnitType.Star) });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1 - w / maxW) + 0.22, GridUnitType.Star) });
                var fill = new Border { Height = 26, CornerRadius = new CornerRadius(7), Background = new LinearGradientBrush(Neon.Cyan, r == rows[0] ? Neon.Green : Neon.Blue, 0), Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 12, Color = Neon.Cyan, Opacity = 0.5 } };
                bar.Children.Add(fill);
                var v = ShareImage.T(w.ToString("0.0"), 22, "#FFFFFF"); v.Margin = new Thickness(10, 0, 0, 0); v.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(v, 1); bar.Children.Add(v);
                Grid.SetColumn(bar, 1); g.Children.Add(bar);
                var rd = ShareImage.T(r.Read?.ToString("N0") ?? "–", 21, "#EAFFFF"); rd.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(rd, 2); g.Children.Add(rd);
                var q = ShareImage.T(r.Quality?.ToString("0.#") ?? "–", 21, "#EAFFFF"); q.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(q, 3); g.Children.Add(q);
            }
            else
            {
                var l = ShareImage.T(r.Status == "pending" ? "not run" : r.Label, 20, r.Status == "pending" ? "#7F9BB8" : "#FFB347", bahn: false);
                l.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(l, 1); Grid.SetColumnSpan(l, 3); g.Children.Add(l);
            }
            col.Children.Add(g);
        }
        if (run.Rows.Count > rows.Count) col.Children.Add(ShareImage.T($"+ {run.Rows.Count - rows.Count} more combos", 16, "#7F9BB8", bahn: false));
        var foot = ShareImage.T("Same prompts, settings and seed for every combo · writing/reading: middle of 3 runs" + (run.Settings.Quality != "none" ? " · quality: Tired's AI Monitor's graded tasks at temperature 0" : ""), 14, "#7F9BB8", bahn: false);
        foot.Margin = new Thickness(0, 16, 0, 0);
        col.Children.Add(foot);
        if (Legend(run) is { Length: > 0 } legend)
            col.Children.Add(new TextBlock { Text = legend, FontSize = 14, FontFamily = Segoe, Foreground = Hex("#7F9BB8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });

        root.Height = double.NaN;
        root.Measure(new Size(W, double.PositiveInfinity));
        H = Math.Max(600, col.DesiredSize.Height + 10);
        root.Height = H; root.Measure(new Size(W, H)); root.Arrange(new Rect(0, 0, W, H)); root.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)W, (int)H, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root); bmp.Freeze();
        return bmp;
    }

    static Grid Row(string a, string b, string c, string d, bool header)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        int i = 0;
        foreach (var s in new[] { a, b, c, d })
        {
            var t = ShareImage.T(s, 15, "#6FA8D8"); t.Margin = new Thickness(i == 0 ? 14 : 0, 0, 0, 0);
            Grid.SetColumn(t, i++); g.Children.Add(t);
        }
        return g;
    }

    public static string Save(BitmapSource bmp, ShootoutRun run)
    {
        Directory.CreateDirectory(Paths.Exports);
        var path = Path.Combine(Paths.Exports, $"tireds-ai-monitor-shootout-{run.Id}.png");
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(path)) enc.Save(fs);
        return path;
    }
}
