using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using AIMonitor.Services;

namespace AIMonitor;

/// <summary>Makes the share-ready summary card (PNG, 2400x1350) for one benchmark run.</summary>
static class Exporter
{
    public static string SaveCard(long runId, List<BenchStat> stats, JsonNode? receipt, string finePrint)
    {
        var bmp = RenderCard(stats, receipt, finePrint);
        Directory.CreateDirectory(Paths.Exports);
        var path = Path.Combine(Paths.Exports, $"ai-benchmark-{runId:D4}-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(path)) enc.Save(fs);
        return path;
    }

    public static BitmapSource RenderCard(List<BenchStat> stats, JsonNode? receipt, string finePrint)
    {
        const double W = 1200, H = 675;
        var e = receipt?["engine"]; var h = receipt?["hardware"];
        string gpu = (h?["gpu"]?.ToString() ?? "").Replace("NVIDIA ", "");
        string model = e?["display_name"]?.ToString() is { Length: > 0 } dn ? dn : Services.Engines.Engines.ShortModel(e?["model"]?.ToString() ?? "");
        string engineName = e?["engine"]?.ToString() ?? e?["name"]?.ToString() ?? "Strata";
        int runs = receipt?["method"]?["runs_per_size"]?.GetValue<int>() ?? 3;

        var root = new Grid { Width = W, Height = H };
        root.Background = new LinearGradientBrush(Color.FromRgb(0x0A, 0x14, 0x2C), Color.FromRgb(0x1E, 0x0B, 0x33), 35);
        var col = new Grid { Margin = new Thickness(44, 34, 44, 22) };
        col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        col.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(col);

        // headline: best writing speed + what it ran on
        var bestWrite = stats.Where(s => s.Kind == "warm" || s.Kind == "cold").Select(s => s.Write.Avg).DefaultIfEmpty(0).Max();
        var shortCold = stats.FirstOrDefault(s => s.Size == "short" && s.Kind == "cold");
        var head = new DockPanel();
        var big = new TextBlock { FontFamily = new FontFamily("Bahnschrift"), FontSize = 84, Foreground = new SolidColorBrush(Color.FromRgb(0xEA, 0xFF, 0xFF)),
            Text = (shortCold?.Write.Avg ?? bestWrite).ToString("0"), Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 40, Color = Color.FromRgb(0, 0x90, 0xFF) } };
        var unit = new TextBlock { FontFamily = new FontFamily("Bahnschrift"), FontSize = 22, Foreground = new SolidColorBrush(Color.FromRgb(0x7F, 0xF3, 0xFF)),
            Text = "tokens / second", Margin = new Thickness(14, 0, 0, 16), VerticalAlignment = VerticalAlignment.Bottom };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(big); left.Children.Add(unit);
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(Txt(model, 26, "#FFFFFF", true));
        right.Children.Add(Txt(string.Join(" · ", new[] { e?["base"]?.ToString()?.Replace("Qwen Qwen", "Qwen"), e?["quant"]?.ToString(), $"{engineName} {e?["version"]}".Trim() }.Where(x => !string.IsNullOrWhiteSpace(x))), 16, "#9FC4E8"));
        right.Children.Add(Txt($"{gpu} · {h?["cpu"]} · {h?["ram_gb"]} GB RAM", 16, "#9FC4E8"));
        DockPanel.SetDock(left, Dock.Left);
        head.Children.Add(left); head.Children.Add(right);
        col.Children.Add(head);

        var sub = Txt($"writing speed, short prompt, cold — averaged over {runs} run{(runs == 1 ? "" : "s")}", 14, "#7F9BB8");
        sub.Margin = new Thickness(0, -6, 0, 14);
        Grid.SetRow(sub, 1); col.Children.Add(sub);

        // two charts
        var charts = new Grid();
        charts.ColumnDefinitions.Add(new ColumnDefinition());
        charts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        charts.ColumnDefinitions.Add(new ColumnDefinition());
        var writeChart = new BenchChart { Margin = new Thickness(0, 24, 0, 0) }; var rc = new BenchChart { Margin = new Thickness(0, 24, 0, 0) };   // fill the card
        foreach (var size in BenchmarkRunner.Sizes)
        {
            var label = BenchmarkRunner.SizeLabel[size] + " tokens";
            var wg = new BenchChart.Group(label, new()); var rg = new BenchChart.Group(label, new());
            if (stats.FirstOrDefault(x => x.Size == size && x.Kind == "cold") is { } c)
            {
                wg.Bars.Add(new("cold", c.Write.Avg, c.Write.Min, c.Write.Max, Neon.Cyan));
                if (c.Read != null) rg.Bars.Add(new("cold", c.Read.Avg, c.Read.Min, c.Read.Max, Neon.Cyan));
            }
            if (stats.FirstOrDefault(x => x.Size == size && x.Kind == "warm") is { } w)
                wg.Bars.Add(new("warm", w.Write.Avg, w.Write.Min, w.Write.Max, Neon.Violet));
            if (wg.Bars.Count > 0) writeChart.Groups.Add(wg);
            if (rg.Bars.Count > 0) rc.Groups.Add(rg);
        }
        writeChart.Title = "WRITING SPEED (tok/s) · cyan = cold, violet = warm"; rc.Title = "READING SPEED (prompt tok/s, cold)";
        Grid.SetColumn(rc, 2);
        charts.Children.Add(writeChart); charts.Children.Add(rc);
        Grid.SetRow(charts, 2); col.Children.Add(charts);

        // first-token row
        var ttft = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 8) };
        ttft.Children.Add(Txt("Time to first token   ", 15, "#6FA8D8"));
        foreach (var size in BenchmarkRunner.Sizes)
        {
            var c = stats.FirstOrDefault(x => x.Size == size && x.Kind == "cold");
            var w = stats.FirstOrDefault(x => x.Size == size && x.Kind == "warm");
            if (c == null) continue;
            ttft.Children.Add(Txt($"{BenchmarkRunner.SizeLabel[size]}: {c.Ttft.Avg:0.00} s cold" + (w != null ? $" / {w.Ttft.Avg:0.00} s warm" : "") + "     ", 15, "#E6F6FF"));
        }
        Grid.SetRow(ttft, 3); col.Children.Add(ttft);

        var fine = Txt("How it was measured: " + finePrint + " Bars show the average; whiskers show the slowest and fastest run. Made with Tired's AI Monitor.", 11, "#5F7A96");
        fine.TextWrapping = TextWrapping.Wrap;
        Grid.SetRow(fine, 4); col.Children.Add(fine);

        // legend colours in the chart titles
        root.Measure(new Size(W, H)); root.Arrange(new Rect(0, 0, W, H)); root.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)(W * 2), (int)(H * 2), 192, 192, PixelFormats.Pbgra32);
        bmp.Render(root);
        bmp.Freeze();
        return bmp;
    }

    static TextBlock Txt(string s, double size, string color, bool bold = false) => new()
    {
        Text = s, FontSize = size, FontFamily = new FontFamily(size >= 20 ? "Bahnschrift" : "Segoe UI"),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
    };
}
