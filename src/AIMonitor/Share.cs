using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using AIMonitor.Services;
using AIMonitor.Services.Engines;

namespace AIMonitor;

/// <summary>What goes on a share image. Built only from the receipt's model, engine, card and numbers: never a user
/// name, folder, file path or chat text.</summary>
public sealed class ShareData
{
    public string Title = "", Sub = "", Pc = "", Date = "", Badge = "";
    public double? Write, Read, Ttft, Quality;
    public string ReadLabel = "";
    public List<(string Short, double Score)> Cats = new();

    static string NoPath(string s) { s = s.Replace('/', '\\'); return s.Contains('\\') ? s[(s.LastIndexOf('\\') + 1)..] : s; }

    public static ShareData From(JsonNode? receipt, List<BenchStat> stats, bool hideModel, bool hidePc)
    {
        var e = receipt?["engine"]; var h = receipt?["hardware"]; var q = receipt?["quality"] as JsonObject;
        var d = new ShareData();
        var model = NoPath(e?["display_name"]?.ToString() is { Length: > 0 } dn ? dn : Engines.ShortModel(e?["model"]?.ToString() ?? ""));
        if (model.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) model = model[..^5];
        var family = (e?["base"]?.ToString() ?? "").Replace("Qwen Qwen", "Qwen").Trim();
        d.Title = hideModel ? (family.Length > 0 ? NoPath(family) : "Local AI model") : model.Length > 0 ? model : "Local AI model";
        var engineName = e?["engine"]?.ToString() ?? e?["name"]?.ToString() ?? "";
        var parts = new List<string>();
        if (!hideModel && family.Length > 0 && !family.Equals(model, StringComparison.OrdinalIgnoreCase)) parts.Add(NoPath(family));
        if (e?["quant"]?.ToString() is { Length: > 0 } quant) parts.Add(quant);
        if (engineName.Length > 0) parts.Add($"{engineName} {e?["version"]}".Trim());
        d.Sub = string.Join(" · ", parts);
        d.Pc = hidePc ? "" : (h?["gpu"]?.ToString() ?? "").Replace("NVIDIA GeForce ", "").Replace("NVIDIA ", "").Replace("AMD Radeon ", "Radeon ");
        if (d.Pc.StartsWith("none", StringComparison.OrdinalIgnoreCase)) d.Pc = "CPU only";
        var ds = receipt?["date"]?.ToString() ?? "";
        d.Date = ds.Length >= 10 && DateTime.TryParse(ds[..10], CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? dt.ToString("d MMM yyyy", CultureInfo.InvariantCulture) : "";

        var sc = stats.FirstOrDefault(s => s.Size == "short" && s.Kind == "cold");
        d.Write = sc?.Write.Avg; d.Ttft = sc?.Ttft.Avg;
        foreach (var (size, label) in new[] { ("medium", "20K-token prompt"), ("long", "50K-token prompt"), ("short", "500-token prompt") })
            if (stats.FirstOrDefault(s => s.Size == size && s.Kind == "cold")?.Read is { } r) { d.Read = r.Avg; d.ReadLabel = label; break; }
        if (q?["overall"] is JsonNode o)
        {
            d.Quality = o.GetValue<double>();
            foreach (var (_, c) in q["categories"]!.AsObject()) d.Cats.Add((c!["short"]!.ToString(), c["score"]!.GetValue<double>()));
        }
        int runs = receipt?["method"]?["runs_per_size"]?.GetValue<int>() ?? 3;
        d.Badge = d.Write != null ? $"{runs} run{(runs == 1 ? "" : "s")} · measured on my PC" : $"{q?["settings"]?["runs_per_task"] ?? 2} runs per task · measured on my PC";
        return d;
    }
}

public static class ShareImage
{
    static readonly FontFamily Bahn = new("Bahnschrift"), Segoe = new("Segoe UI");
    static SolidColorBrush Hex(string c) => new((Color)ColorConverter.ConvertFromString(c));
    internal static TextBlock T(string s, double size, string color, bool bahn = true, double glow = 0)
    {
        var t = new TextBlock { Text = s, FontSize = size, FontFamily = bahn ? Bahn : Segoe, Foreground = Hex(color), TextTrimming = TextTrimming.CharacterEllipsis };
        if (glow > 0) t.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = glow, Color = Neon.Cyan, Opacity = 0.9 };
        return t;
    }

    internal static Grid Background(double w, double h)
    {
        var g = new Grid { Width = w, Height = h, ClipToBounds = true };
        g.Background = new LinearGradientBrush(new GradientStopCollection { new(Color.FromRgb(0x0B, 0x1A, 0x36), 0), new(Color.FromRgb(0x05, 0x07, 0x0F), 0.48), new(Color.FromRgb(0x1C, 0x0A, 0x2E), 1) }, new Point(0, 0), new Point(1, 1));
        g.Children.Add(new Border { Background = new RadialGradientBrush(Color.FromArgb(0x55, 0x00, 0x90, 0xFF), Colors.Transparent) { Center = new Point(0.15, 0.1), GradientOrigin = new Point(0.15, 0.1), RadiusX = 0.6, RadiusY = 0.5 } });
        g.Children.Add(new Border { Background = new RadialGradientBrush(Color.FromArgb(0x55, 0xB4, 0x4D, 0xFF), Colors.Transparent) { Center = new Point(0.95, 0.95), GradientOrigin = new Point(0.95, 0.95), RadiusX = 0.6, RadiusY = 0.55 } });
        var grid = new DrawingBrush(new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromArgb(0x12, 0x50, 0xA0, 0xFF)), 1), Geometry.Parse("M0,0 L40,0 M0,0 L0,40")))
        { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 40, 40), ViewportUnits = BrushMappingMode.Absolute };
        g.Children.Add(new Border { Background = grid });
        return g;
    }

    internal static FrameworkElement Mark(double size)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var ring = new Grid { Width = size * 1.2, Height = size * 1.2, Margin = new Thickness(0, 0, size * 0.45, 0) };
        ring.Children.Add(new System.Windows.Shapes.Ellipse { Stroke = new SolidColorBrush(Neon.Cyan), StrokeThickness = size * 0.16, Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 12, Color = Neon.Cyan } });
        ring.Children.Add(new System.Windows.Shapes.Ellipse { Fill = new SolidColorBrush(Neon.Violet), Width = size * 0.36, Height = size * 0.36 });
        sp.Children.Add(ring);
        var name = T("", size, "#7FF3FF", glow: 14); name.Inlines.Clear();
        name.Inlines.Add(new System.Windows.Documents.Run("TIRED'S") { Foreground = new SolidColorBrush(Color.FromRgb(0x6F, 0xA8, 0xD8)) });
        name.Inlines.Add(new System.Windows.Documents.Run(" AI MONITOR"));
        sp.Children.Add(name);
        return sp;
    }

    static Border Badge(string text, double size) => new()
    {
        CornerRadius = new CornerRadius(size), BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(Color.FromArgb(0xAA, 0x39, 0xFF, 0x9E)),
        Background = new SolidColorBrush(Color.FromArgb(0x22, 0x39, 0xFF, 0x9E)), Padding = new Thickness(size * 0.9, size * 0.3, size * 0.9, size * 0.35),
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
        Child = new TextBlock { Text = "✓  " + text, FontSize = size, FontFamily = Segoe, Foreground = Hex("#B9FFDC") },
    };

    static FrameworkElement Chip(string value, string label, double vSize, double lSize)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, vSize * 0.9, 0) };
        sp.Children.Add(T(value, vSize, "#FFFFFF"));
        sp.Children.Add(T(label, lSize, "#9FC4E8", bahn: false));
        return sp;
    }

    static FrameworkElement Speed(ShareData d, double big, double unit, double chipV, double chipL, HorizontalAlignment align)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = align };
        var n = T(d.Write?.ToString("0") ?? "–", big, "#EAFFFF"); n.Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 50, Color = Color.FromRgb(0, 0x90, 0xFF) };
        n.HorizontalAlignment = align; n.Margin = new Thickness(0, -big * 0.12, 0, -big * 0.1);
        sp.Children.Add(n);
        var u = T("TOKENS / SECOND · WRITING", unit, "#7FF3FF", glow: 10); u.HorizontalAlignment = align;
        sp.Children.Add(u);
        var chips = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = align, Margin = new Thickness(0, unit * 0.9, 0, 0) };
        if (d.Read != null) chips.Children.Add(Chip(d.Read.Value.ToString("N0"), "tok/s reading · " + d.ReadLabel, chipV, chipL));
        if (d.Ttft != null) chips.Children.Add(Chip(d.Ttft.Value.ToString(d.Ttft < 10 ? "0.00" : "0.0") + " s", "until the first word", chipV, chipL));
        if (chips.Children.Count > 0) ((FrameworkElement)chips.Children[^1]).Margin = new Thickness(0);
        sp.Children.Add(chips);
        return sp;
    }

    static (Color, Color) ScoreCol(double s) => s >= 75 ? (Neon.Cyan, Neon.Green) : s >= 50 ? (Neon.Cyan, Neon.Violet) : (Neon.Amber, Neon.Red);

    static FrameworkElement Quality(ShareData d, double dial, double ring, double label, int cols)
    {
        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(dial) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(dial * 0.08) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var bd = new BigDial { Width = dial, Height = dial };
        var (c1, c2) = ScoreCol(d.Quality ?? 0);
        bd.Set("QUALITY", (d.Quality ?? 0) / 100, d.Quality?.ToString("0") ?? "–", "OUT OF 100", "", c1, c2);
        g.Children.Add(bd);
        var minis = new System.Windows.Controls.Primitives.UniformGrid { Columns = cols, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (s, v) in d.Cats)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, label * 0.4) };
            var rg = new RingGauge(); var (a, b) = ScoreCol(v); rg.Set(v / 100, v.ToString("0"), "", a, b);
            sp.Children.Add(new Viewbox { Width = ring, Height = ring, Child = rg });
            var t = T(s, label, "#9FC4E8"); t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, -label * 0.35, 0, 0);
            sp.Children.Add(t);
            minis.Children.Add(sp);
        }
        Grid.SetColumn(minis, 2); g.Children.Add(minis);
        return g;
    }

    public static BitmapSource Render(ShareData d, string format)
    {
        bool wide = format == "wide";
        double W = wide ? 1200 : 1080, H = wide ? 630 : 1080;
        var root = Background(W, H);
        var col = new Grid { Margin = wide ? new Thickness(52, 40, 52, 34) : new Thickness(66, 58, 66, 50) };
        root.Children.Add(col);
        bool hasQ = d.Quality != null, hasS = d.Write != null;

        // header: what was measured, on what
        var head = new StackPanel();
        var meta = string.Join(" · ", new[] { d.Pc, d.Date }.Where(x => x.Length > 0));
        if (wide)
        {
            var top = new DockPanel { LastChildFill = true };
            var mk = Mark(24); DockPanel.SetDock(mk, Dock.Right); mk.VerticalAlignment = VerticalAlignment.Top; mk.Margin = new Thickness(20, 6, 0, 0);
            top.Children.Add(mk);
            top.Children.Add(T(d.Title, 50, "#FFFFFF"));
            head.Children.Add(top);
            head.Children.Add(T(string.Join(" · ", new[] { d.Sub, meta }.Where(x => x.Length > 0)), 24, "#9FC4E8", bahn: false));
        }
        else
        {
            head.Children.Add(T("L O C A L   A I   B E N C H M A R K", 22, "#6FA8D8"));
            var title = T(d.Title, 68, "#FFFFFF"); title.Margin = new Thickness(0, 6, 0, 2);
            head.Children.Add(title);
            if (d.Sub.Length > 0) head.Children.Add(T(d.Sub, 30, "#9FC4E8", bahn: false));
            if (meta.Length > 0) head.Children.Add(T(meta, 30, "#7F9BB8", bahn: false));
        }
        col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        col.RowDefinitions.Add(new RowDefinition());
        col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        col.Children.Add(head);

        // body
        FrameworkElement body;
        if (wide)
        {
            var g = new Grid { Margin = new Thickness(0, 18, 0, 14) };
            if (hasS && hasQ)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.92, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.08, GridUnitType.Star) });
                g.Children.Add(Speed(d, 150, 22, 38, 18, HorizontalAlignment.Left));
                var q = Quality(d, 250, 92, 22, 3); Grid.SetColumn(q, 1); g.Children.Add(q);
            }
            else if (hasS) g.Children.Add(Speed(d, 190, 26, 44, 20, HorizontalAlignment.Center));
            else g.Children.Add(Quality(d, 330, 110, 24, 3));
            body = g;
        }
        else
        {
            var sp = new Grid { Margin = new Thickness(0, 26, 0, 22) };
            if (hasS && hasQ)
            {
                sp.RowDefinitions.Add(new RowDefinition()); sp.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                sp.Children.Add(Speed(d, 176, 28, 46, 22, HorizontalAlignment.Left));
                var q = Quality(d, 300, 116, 26, 3); q.Margin = new Thickness(0, 26, 0, 0); Grid.SetRow(q, 1); sp.Children.Add(q);
            }
            else if (hasS) sp.Children.Add(Speed(d, 230, 32, 54, 24, HorizontalAlignment.Left));
            else sp.Children.Add(Quality(d, 420, 130, 28, 2));
            body = sp;
        }
        Grid.SetRow(body, 1); col.Children.Add(body);

        // footer: the badge, and the AI Monitor mark
        var foot = new DockPanel { LastChildFill = false };
        foot.Children.Add(Badge(d.Badge, wide ? 20 : 26));
        if (!wide) { var mk = Mark(28); DockPanel.SetDock(mk, Dock.Right); foot.Children.Add(mk); }
        Grid.SetRow(foot, 2); col.Children.Add(foot);

        root.Measure(new Size(W, H)); root.Arrange(new Rect(0, 0, W, H)); root.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)W, (int)H, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        bmp.Freeze();
        return bmp;
    }

    public static string Save(BitmapSource bmp, long runId, string format)
    {
        Directory.CreateDirectory(Paths.Exports);
        var path = Path.Combine(Paths.Exports, $"tireds-ai-monitor-{format}-{runId:D4}-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(path)) enc.Save(fs);
        return path;
    }

    /// <summary>Copies the image as PNG and as a plain bitmap, so browsers (Facebook) and other apps can both paste it.</summary>
    public static void Copy(BitmapSource bmp)
    {
        var png = new MemoryStream();
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp)); enc.Save(png);
        var data = new DataObject();
        data.SetData("PNG", png);
        data.SetImage(bmp);
        Clipboard.SetDataObject(data, true);
    }
}

public partial class MainWindow
{
    BitmapSource? _shareBmp;
    string _shareFormat = "square";

    void OvShare_Click(object sender, RoutedEventArgs e)
    {
        if (_shownRun == null) return;
        ShareOverlay.Visibility = Visibility.Visible; ShareStatus.Text = "";
        if (!_shownStats.Any()) { ShareDetail.IsEnabled = false; if (ShareDetail.IsChecked == true) ShareSquare.IsChecked = true; } else ShareDetail.IsEnabled = true;
        RenderSharePreview();
    }

    void ShareOpt_Changed(object sender, RoutedEventArgs e) { if (IsLoaded && ShareOverlay.Visibility == Visibility.Visible) RenderSharePreview(); }
    void ShareClose_Click(object sender, RoutedEventArgs e) => ShareOverlay.Visibility = Visibility.Collapsed;

    void RenderSharePreview()
    {
        if (_shownRun == null) return;
        _shareFormat = ShareWide.IsChecked == true ? "wide" : ShareDetail.IsChecked == true ? "detail" : "square";
        var receipt = JsonNode.Parse(_store.Runs().First(r => r.Id == _shownRun).ReceiptJson);
        ShareHideModel.IsEnabled = ShareHidePc.IsEnabled = _shareFormat != "detail";
        if (_shareFormat == "detail")
            _shareBmp = Exporter.RenderCard(_store.Results(_shownRun.Value), receipt, FinePrint(receipt, _shownRun.Value));
        else
            _shareBmp = ShareImage.Render(ShareData.From(receipt, _store.Results(_shownRun.Value), ShareHideModel.IsChecked == true, ShareHidePc.IsChecked == true), _shareFormat);
        SharePreview.Source = _shareBmp;
        ShareStatus.Text = _shareFormat == "detail" ? "The detailed card always shows the full model and PC details." : "";
    }

    void ShareSave_Click(object sender, RoutedEventArgs e)
    {
        if (_shareBmp == null || _shownRun == null) return;
        try
        {
            var path = ShareImage.Save(_shareBmp, _shownRun.Value, _shareFormat);
            ShareLastPath = path;
            string copied;
            try { ShareImage.Copy(_shareBmp); copied = "and copied: paste it into Facebook with Ctrl+V."; }
            catch (Exception ex) { copied = "(copying failed: " + ex.Message + ")"; }
            ShareStatus.Text = $"Saved as {Path.GetFileName(path)} in your exports folder {copied}";
        }
        catch (Exception ex) { ShareStatus.Text = "Couldn't save: " + ex.Message; }
    }

    /// <summary>Test aid: where the last share image went.</summary>
    public string? ShareLastPath { get; private set; }
}
