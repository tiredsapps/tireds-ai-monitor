using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace AIMonitor;

/// <summary>A large 270-degree neon dial (results screen): value in the middle, unit, and a line of detail below.
/// Draws to whatever size it's given.</summary>
public sealed class BigDial : FrameworkElement
{
    /// <summary>Caption size as a share of the dial (the share image keeps the small default; the hood view reads at a distance).</summary>
    public double SubScale { get; set; } = 0.042;

    double _frac; string _value = "–", _unit = "", _sub = "", _title = "";
    Color _c1 = Neon.Cyan, _c2 = Neon.Violet;
    double? _markFrac;   // a thin tick, e.g. the warm result or the compared run

    public BigDial() { Effect = new DropShadowEffect { ShadowDepth = 0, BlurRadius = 18, Color = Neon.Cyan, Opacity = 0.45 }; }

    public void Set(string title, double frac, string value, string unit, string sub, Color c1, Color c2, double? markFrac = null)
    {
        _title = title; _frac = double.IsNaN(frac) ? 0 : Math.Clamp(frac, 0, 1); _value = value; _unit = unit; _sub = sub;
        _c1 = c1; _c2 = c2; _markFrac = markFrac is double m ? Math.Clamp(m, 0, 1) : null;
        InvalidateVisual();
    }

    static Point P(Point c, double r, double deg) { var a = (deg - 90) * Math.PI / 180; return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); }

    static Geometry Arc(Point c, double r, double from, double sweep)
    {
        if (sweep <= 0.01) return Geometry.Empty;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(c, r, from), false, false);
            ctx.ArcTo(P(c, r, from + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze(); return g;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        if (W <= 0 || H <= 0) return;
        double size = Math.Min(W, H * 0.95), thick = size * 0.06, r = size / 2 - thick;
        var c = new Point(W / 2, size / 2 + 4);
        var cap = PenLineCap.Round;
        dc.DrawGeometry(null, new Pen(Neon.B(Colors.White, 0.07), thick) { StartLineCap = cap, EndLineCap = cap }, Arc(c, r, -135, 270));
        // tick marks every 10%
        for (int i = 0; i <= 10; i++)
        {
            var d = -135 + i * 27;
            dc.DrawLine(new Pen(Neon.B(Neon.Muted, i % 5 == 0 ? 0.7 : 0.35), i % 5 == 0 ? 2 : 1), P(c, r - thick * 0.9, d), P(c, r - thick * (i % 5 == 0 ? 1.9 : 1.5), d));
        }
        var grad = new LinearGradientBrush(_c1, _c2, 0);
        dc.DrawGeometry(null, new Pen(grad, thick) { StartLineCap = cap, EndLineCap = cap }, Arc(c, r, -135, 270 * _frac));
        if (_markFrac is double m)
        {
            var d = -135 + 270 * m;
            dc.DrawLine(new Pen(Brushes.White, 3), P(c, r - thick * 0.45, d), P(c, r + thick * 0.45, d));   // within the ring
        }
        var t = Neon.Text(_title, Neon.Bahn, size * 0.055, Neon.B(Color.FromRgb(0x6F, 0xA8, 0xD8)));
        dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y - size * 0.25));
        var v = Neon.Text(_value, Neon.Bahn, size * 0.22, Neon.B(Color.FromRgb(0xEA, 0xFF, 0xFF)));
        dc.DrawText(v, new Point(c.X - v.Width / 2, c.Y - v.Height * 0.55));
        var u = Neon.Text(_unit, Neon.Bahn, size * 0.06, Neon.B(Color.FromRgb(0x7F, 0xF3, 0xFF)));
        dc.DrawText(u, new Point(c.X - u.Width / 2, c.Y + v.Height * 0.42));
        var s = Neon.Text(_sub, Neon.Segoe, size * SubScale, SubScale > 0.042 ? Neon.B(Color.FromRgb(0x9F, 0xB8, 0xD4)) : Neon.B(Neon.Muted));
        s.MaxTextWidth = r * 1.9; s.TextAlignment = TextAlignment.Center;
        dc.DrawText(s, new Point(c.X - s.MaxTextWidth / 2, c.Y + r * 0.86));   // below the arc ends
    }
}
