using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace AIMonitor;

static class Neon
{
    public static readonly Color Cyan = Color.FromRgb(0x00, 0xE5, 0xFF);
    public static readonly Color Violet = Color.FromRgb(0xB4, 0x4D, 0xFF);
    public static readonly Color Blue = Color.FromRgb(0x7A, 0x5C, 0xFF);
    public static readonly Color Green = Color.FromRgb(0x39, 0xFF, 0x9E);
    public static readonly Color Amber = Color.FromRgb(0xFF, 0xB3, 0x47);
    public static readonly Color Red = Color.FromRgb(0xFF, 0x4D, 0x6A);
    public static readonly Color Pink = Color.FromRgb(0xFF, 0x4D, 0xD2);
    public static readonly Color Dim = Color.FromRgb(0x4D, 0x6A, 0x88);
    public static readonly Color Muted = Color.FromRgb(0x7F, 0x9B, 0xB8);
    public static readonly Typeface Bahn = new(new FontFamily("Bahnschrift"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    public static readonly Typeface Segoe = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    public static readonly Typeface SegoeBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public static Brush B(Color c, double a = 1) { var b = new SolidColorBrush(Color.FromArgb((byte)(a * 255), c.R, c.G, c.B)); b.Freeze(); return b; }

    public static FormattedText Text(string s, Typeface t, double size, Brush b, double dpi = 1) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, t, size, b, dpi);
}

/// <summary>A 270-degree ring gauge with a two-colour gradient and a soft glow (as in the neon mockup).</summary>
public sealed class RingGauge : FrameworkElement
{
    public double Fraction { get; private set; }
    string _value = "–", _sub = "";
    Color _c1 = Neon.Cyan, _c2 = Neon.Green;

    public void Set(double fraction, string value, string sub, Color c1, Color c2)
    {
        fraction = double.IsNaN(fraction) ? 0 : Math.Clamp(fraction, 0, 1);
        if (Math.Abs(fraction - Fraction) < 0.002 && value == _value && sub == _sub && c1 == _c1 && c2 == _c2) return;
        Fraction = fraction; _value = value; _sub = sub; _c1 = c1; _c2 = c2;
        InvalidateVisual();
    }

    public RingGauge() { Width = 130; Height = 130; Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 10, Color = Neon.Cyan, Opacity = 0.35 }; }

    static Geometry Arc(Point c, double r, double fromDeg, double sweep)
    {
        if (sweep <= 0.01) return Geometry.Empty;
        Point P(double d) { var a = (d - 90) * Math.PI / 180; return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(fromDeg), false, false);
            ctx.ArcTo(P(fromDeg + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var c = new Point(65, 65); const double r = 52;
        var track = new Pen(Neon.B(Colors.White, 0.08), 9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, track, Arc(c, r, -135, 270));
        var grad = new LinearGradientBrush(_c1, _c2, 0);
        var pen = new Pen(grad, 9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, pen, Arc(c, r, -135, 270 * Fraction));
        var v = Neon.Text(_value, Neon.Bahn, 28, Brushes.White);
        dc.DrawText(v, new Point(c.X - v.Width / 2, c.Y - 16));
        var s = Neon.Text(_sub, Neon.Segoe, 12, Neon.B(Neon.Muted));
        dc.DrawText(s, new Point(c.X - s.Width / 2, c.Y + 16));
    }
}

/// <summary>Live line chart: writing tok/s (glowing area), GPU % and GPU °C, last N seconds.</summary>
public sealed class LiveChart : FrameworkElement
{
    public const int Points = 120;
    readonly Queue<(double tok, double gpu, double temp)> _data = new();
    readonly Queue<double> _conf = new();        // confidence meter's live trace (0..100), -1 = none
    public double TokMax = 260;

    public void Add(double tok, double gpu, double temp, double conf = -1)
    {
        _data.Enqueue((tok, gpu, temp));
        _conf.Enqueue(conf);
        while (_data.Count > Points) _data.Dequeue();
        while (_conf.Count > Points) _conf.Dequeue();
        var peak = _data.Max(d => d.tok);
        TokMax = Math.Max(250, Math.Ceiling(peak * 1.15 / 50) * 50);   // fixed floor: no rescaling to tiny numbers when idle
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        if (W <= 0 || H <= 0) return;
        var grid = new Pen(Neon.B(Color.FromRgb(127, 200, 255), 0.07), 1);
        for (int i = 0; i <= 4; i++) dc.DrawLine(grid, new Point(0, i * H / 4), new Point(W, i * H / 4));
        var lab = Neon.B(Neon.Dim);
        dc.DrawText(Neon.Text(TokMax.ToString("0"), Neon.Segoe, 11, lab), new Point(4, 2));
        dc.DrawText(Neon.Text((TokMax / 2).ToString("0"), Neon.Segoe, 11, lab), new Point(4, H / 2 - 14));
        var pts = _data.ToArray();
        if (pts.Length < 2) return;
        if (pts.All(p => p.tok <= 0))
        {
            var idle = Neon.Text("no writing in the last 2 minutes", Neon.Segoe, 12, lab);
            dc.DrawText(idle, new Point(W / 2 - idle.Width / 2, 2));   // top edge, clear of the GPU lines
        }
        double X(int i) => W - (pts.Length - 1 - i) * (W / (Points - 1));
        double Y(double v, double max) => H - 6 - Math.Clamp(v / max, 0, 1) * (H - 16);
        Geometry Line(Func<(double tok, double gpu, double temp), double> f, double max, bool close)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(X(0), Y(f(pts[0]), max)), close, close);
                for (int i = 1; i < pts.Length; i++) ctx.LineTo(new Point(X(i), Y(f(pts[i]), max)), true, true);
                if (close) { ctx.LineTo(new Point(X(pts.Length - 1), H), false, false); ctx.LineTo(new Point(X(0), H), false, false); }
            }
            g.Freeze(); return g;
        }
        var fill = new LinearGradientBrush(Color.FromArgb(115, 0, 229, 255), Color.FromArgb(0, 0, 229, 255), 90);
        dc.DrawGeometry(fill, null, Line(d => d.tok, TokMax, true));
        dc.DrawGeometry(null, new Pen(Neon.B(Neon.Violet, 0.85), 1.6), Line(d => d.gpu, 100, false));
        dc.DrawGeometry(null, new Pen(Neon.B(Neon.Amber, 0.85), 1.6), Line(d => d.temp, 100, false));
        // confidence trace (only while an answer with the confidence meter is being written): green, 0..100%
        var cs = _conf.ToArray();
        if (cs.Length == pts.Length && cs.Any(c => c >= 0))
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                bool open = false;
                for (int i = 0; i < cs.Length; i++)
                {
                    if (cs[i] < 0) { open = false; continue; }
                    var p = new Point(X(i), Y(cs[i], 100));
                    if (!open) { ctx.BeginFigure(p, false, false); open = true; } else ctx.LineTo(p, true, true);
                }
            }
            g.Freeze();
            dc.DrawGeometry(null, new Pen(Neon.B(Neon.Green, 0.9), 1.8) { DashStyle = DashStyles.Dash }, g);
            dc.DrawText(Neon.Text("sure %", Neon.Segoe, 10, Neon.B(Neon.Green, 0.8)), new Point(W - 40, 2));
        }
        dc.DrawGeometry(null, new Pen(Neon.B(Neon.Cyan, 0.35), 6), Line(d => d.tok, TokMax, false));   // soft glow
        dc.DrawGeometry(null, new Pen(Neon.B(Neon.Cyan), 2.5), Line(d => d.tok, TokMax, false));
    }
}

/// <summary>Grouped bar chart for benchmark results: one group per prompt size, bars with min–max whiskers.</summary>
public sealed class BenchChart : FrameworkElement
{
    public sealed record Bar(string Series, double Avg, double Min, double Max, Color Color);
    public sealed record Group(string Label, List<Bar> Bars);
    public List<Group> Groups { get; set; } = new();
    public string Title { get; set; } = "";
    public string Unit { get; set; } = "tok/s";
    public double FontScale { get; set; } = 1;

    public void Refresh() => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight, k = FontScale;
        if (W <= 0 || H <= 0 || Groups.Count == 0) return;
        var title = Neon.Text(Title, Neon.Bahn, 15 * k, Neon.B(Color.FromRgb(0x6F, 0xA8, 0xD8)));
        dc.DrawText(title, new Point(0, 0));
        double top = 30 * k, bottom = H - 26 * k, left = 46 * k;
        // headroom above the tallest whisker, so the value label sits above it instead of on it
        double max = Groups.SelectMany(g => g.Bars).Select(b => b.Max).DefaultIfEmpty(1).Max() * 1.15;
        double step = Nice(max / 4); max = Math.Ceiling(max / step) * step;
        var grid = new Pen(Neon.B(Color.FromRgb(127, 200, 255), 0.08), 1);
        for (double v = 0; v <= max + 0.001; v += step)
        {
            double y = bottom - v / max * (bottom - top);
            dc.DrawLine(grid, new Point(left, y), new Point(W, y));
            var t = Neon.Text(v >= 1000 ? (v / 1000).ToString("0.#") + "K" : v.ToString("0"), Neon.Segoe, 11 * k, Neon.B(Neon.Dim));
            dc.DrawText(t, new Point(left - t.Width - 6, y - t.Height / 2));
        }
        double gw = (W - left) / Groups.Count;
        for (int gi = 0; gi < Groups.Count; gi++)
        {
            var g = Groups[gi];
            int n = Math.Max(1, g.Bars.Count);
            double bw = Math.Min(54 * k, gw * 0.7 / n), x0 = left + gi * gw + (gw - bw * n - 6 * (n - 1)) / 2;
            for (int bi = 0; bi < g.Bars.Count; bi++)
            {
                var b = g.Bars[bi];
                double x = x0 + bi * (bw + 6), y = bottom - b.Avg / max * (bottom - top);
                var brush = new LinearGradientBrush(b.Color, Color.FromArgb(70, b.Color.R, b.Color.G, b.Color.B), 90);
                dc.DrawRoundedRectangle(brush, new Pen(Neon.B(b.Color), 1), new Rect(x, y, bw, Math.Max(1, bottom - y)), 3, 3);
                // min–max whisker
                double yMin = bottom - b.Min / max * (bottom - top), yMax = bottom - b.Max / max * (bottom - top);
                var wp = new Pen(Brushes.White, 1.4);
                dc.DrawLine(wp, new Point(x + bw / 2, yMin), new Point(x + bw / 2, yMax));
                dc.DrawLine(wp, new Point(x + bw / 2 - 5, yMin), new Point(x + bw / 2 + 5, yMin));
                dc.DrawLine(wp, new Point(x + bw / 2 - 5, yMax), new Point(x + bw / 2 + 5, yMax));
                var vt = Neon.Text(b.Avg >= 1000 ? b.Avg.ToString("N0") : b.Avg.ToString("0"), Neon.Bahn, 13 * k, Brushes.White);
                dc.DrawText(vt, new Point(x + bw / 2 - vt.Width / 2, Math.Max(top - 2, yMax - vt.Height - 2)));
            }
            var gl = Neon.Text(g.Label, Neon.Segoe, 12 * k, Neon.B(Neon.Muted));
            dc.DrawText(gl, new Point(left + gi * gw + gw / 2 - gl.Width / 2, bottom + 6 * k));
        }
    }

    static double Nice(double x)
    {
        if (x <= 0) return 1;
        var p = Math.Pow(10, Math.Floor(Math.Log10(x)));
        var m = x / p;
        return (m <= 1 ? 1 : m <= 2 ? 2 : m <= 5 ? 5 : 10) * p;
    }
}

/// <summary>Speed × Smarts: one dot per saved run (writing speed across, quality score up), the shown run glowing.</summary>
public sealed class ScatterChart : FrameworkElement
{
    public sealed record Pt(double X, double Y, string Label, bool Mine);
    public List<Pt> Points = new();
    public string Title = "", Sub = "", XTitle = "", YTitle = "", Empty = "";
    public void Refresh() => InvalidateVisual();

    static double Nice(double v)
    {
        if (v <= 0) return 1;
        var p = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10 }) if (m * p >= v) return m * p;
        return 10 * p;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        if (W <= 0 || H <= 0) return;
        var head = Neon.Text(Title, Neon.Bahn, 18, Neon.B(Color.FromRgb(0x6F, 0xA8, 0xD8)));
        dc.DrawText(head, new Point(0, 0));
        var sub = Neon.Text(Sub, Neon.Segoe, 12.5, Neon.B(Neon.Muted)); sub.MaxTextWidth = W;
        dc.DrawText(sub, new Point(0, 26));
        var plot = new Rect(64, 70, Math.Max(10, W - 64 - 24), Math.Max(10, H - 70 - 58));
        double xMax = Nice(Points.Select(p => p.X).DefaultIfEmpty(1).Max() * 1.18), yMax = 100;
        var gridPen = new Pen(Neon.B(Colors.White, 0.07), 1);
        var axisBrush = Neon.B(Neon.Muted);
        for (int i = 0; i <= 5; i++)
        {
            double y = plot.Bottom - plot.Height * i / 5;
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var t = Neon.Text((yMax * i / 5).ToString("0"), Neon.Segoe, 12, axisBrush);
            dc.DrawText(t, new Point(plot.Left - 10 - t.Width, y - t.Height / 2));
            double x = plot.Left + plot.Width * i / 5;
            dc.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var tx = Neon.Text((xMax * i / 5).ToString("0"), Neon.Segoe, 12, axisBrush);
            dc.DrawText(tx, new Point(x - tx.Width / 2, plot.Bottom + 8));
        }
        // the corner everyone wants to be in (above the plot, so point labels never run into it)
        var best = Neon.Text("FASTER + SMARTER ↗", Neon.Bahn, 13, Neon.B(Neon.Green, 0.55));
        dc.DrawText(best, new Point(plot.Right - best.Width, plot.Top - best.Height - 4));
        var xt = Neon.Text(XTitle, Neon.Segoe, 13, Neon.B(Color.FromRgb(0x9F, 0xC4, 0xE8)));
        dc.DrawText(xt, new Point(plot.Left + plot.Width / 2 - xt.Width / 2, plot.Bottom + 30));
        var yt = Neon.Text(YTitle, Neon.Segoe, 13, Neon.B(Color.FromRgb(0x9F, 0xC4, 0xE8)));
        dc.PushTransform(new RotateTransform(-90, 16, plot.Top + plot.Height / 2));
        dc.DrawText(yt, new Point(16 - yt.Width / 2, plot.Top + plot.Height / 2 - yt.Height / 2 - 6));
        dc.Pop();
        if (Points.Count == 0)
        {
            var e = Neon.Text(Empty, Neon.Segoe, 15, Neon.B(Neon.Muted)); e.MaxTextWidth = plot.Width * 0.8; e.TextAlignment = TextAlignment.Center;
            dc.DrawText(e, new Point(plot.Left + plot.Width * 0.1, plot.Top + plot.Height / 2 - 20));
            return;
        }
        Point Centre(Pt p) => new(plot.Left + plot.Width * Math.Clamp(p.X / xMax, 0, 1), plot.Bottom - plot.Height * Math.Clamp(p.Y / yMax, 0, 1));
        foreach (var p in Points.OrderBy(p => p.Mine))
        {
            var c = Centre(p);
            if (p.Mine)
            {
                dc.DrawEllipse(Neon.B(Neon.Cyan, 0.18), null, c, 22, 22);
                dc.DrawEllipse(Neon.B(Neon.Cyan), new Pen(Brushes.White, 2), c, 10, 10);
            }
            else dc.DrawEllipse(Neon.B(Neon.Violet, 0.85), null, c, 7, 7);
        }
        // labels after all dots, this run's first; each takes the nearest free spot (right or left of its dot, then a row
        // further down or up) so labels of runs with near-equal scores don't print on top of each other
        var taken = new List<Rect>();
        foreach (var p in Points.OrderByDescending(p => p.Mine))
        {
            var c = Centre(p);
            var l = Neon.Text(p.Label, p.Mine ? Neon.SegoeBold : Neon.Segoe, p.Mine ? 14 : 12.5, p.Mine ? Brushes.White : Neon.B(Color.FromRgb(0xCF, 0xB8, 0xFF)));
            double gap = p.Mine ? 16 : 12, rowH = l.Height + 2;
            double right = c.X + gap, left = c.X - gap - l.Width;
            var xs = right + l.Width <= plot.Right ? new[] { right, left } : new[] { left, right };
            Rect? spot = null;
            for (int k = 0; k < 12 && spot == null; k++)
            {
                double dy = (k % 2 == 0 ? 1 : -1) * ((k + 1) / 2) * rowH;   // 0, -1, +1, -2, +2 rows ...
                foreach (var x in xs)
                {
                    var r = new Rect(Math.Max(plot.Left + 2, x), c.Y - l.Height / 2 + dy, l.Width, l.Height);
                    if (r.Top < plot.Top - 2 || r.Bottom > plot.Bottom + 2) continue;
                    if (taken.Any(t => t.IntersectsWith(r))) continue;
                    spot = r; break;
                }
            }
            var at = spot ?? new Rect(xs[0], c.Y - l.Height / 2, l.Width, l.Height);
            taken.Add(at);
            dc.DrawText(l, at.TopLeft);
        }
    }
}
