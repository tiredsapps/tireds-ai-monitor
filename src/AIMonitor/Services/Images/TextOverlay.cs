using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace AIMonitor.Services.Images;

/// <summary>Crisp text on a picture, drawn by the app with a real font (always spelled exactly as given), sized to fit,
/// placed at the top, middle or bottom, with a neon glow and a dark outline so it reads on any background.
/// Image models often garble lettering; this never does. Must run on the UI (STA) thread.</summary>
public static class TextOverlay
{
    public static readonly (string key, Color fill, Color glow)[] Styles =
    {
        ("neon pink", Colors.White, Color.FromRgb(0xFF, 0x2E, 0xC4)),
        ("neon blue", Colors.White, Color.FromRgb(0x00, 0xE5, 0xFF)),
        ("gold", Color.FromRgb(0xFF, 0xE0, 0x8A), Color.FromRgb(0xFF, 0x9F, 0x1C)),
        ("white", Colors.White, Color.FromRgb(0x20, 0x20, 0x30)),
    };

    public static string Apply(string sourcePath, string text, string? position, string? style, string outPath)
    {
        text = text.Replace("\\n", "\n").Trim();
        if (text.Length == 0) throw new ArgumentException("no text given");
        var src = new BitmapImage();
        src.BeginInit(); src.CacheOption = BitmapCacheOption.OnLoad; src.UriSource = new Uri(sourcePath); src.EndInit(); src.Freeze();
        int w = src.PixelWidth, h = src.PixelHeight;
        var pos = (position ?? "").ToLowerInvariant();
        var st = Styles.FirstOrDefault(s => (style ?? "").ToLowerInvariant().Contains(s.key.Split(' ').Last())) is var found && found.key != null ? found : Styles[0];

        var face = new Typeface(new FontFamily("Bahnschrift"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        var dpi = 96.0;
        // biggest size where the text fits 88% of the width and 34% of the height (it wraps on spaces if needed)
        FormattedText Make(double size) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, Brushes.White, dpi)
        { MaxTextWidth = w * 0.88, TextAlignment = TextAlignment.Center, LineHeight = size * 1.08 };
        double fs = h * 0.16; FormattedText ft = Make(fs);
        while (fs > 10 && (ft.Height > h * 0.34 || ft.WidthIncludingTrailingWhitespace > w * 0.88 || ft.MinWidth > w * 0.88)) { fs *= 0.94; ft = Make(fs); }

        var x = (w - w * 0.88) / 2;
        var margin = h * 0.06;
        var y = pos.Contains("top") ? margin : pos.Contains("mid") || pos.Contains("center") || pos.Contains("centre") ? (h - ft.Height) / 2 : h - ft.Height - margin;
        var geo = ft.BuildGeometry(new Point(x, y));

        var root = new ContainerVisual();
        var bg = new DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawImage(src, new Rect(0, 0, w, h));
        root.Children.Add(bg);
        // soft dark band behind the words, so they read on busy pictures
        var band = new DrawingVisual { Effect = new BlurEffect { Radius = fs * 0.9, RenderingBias = RenderingBias.Quality } };
        using (var dc = band.RenderOpen())
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)), null, new Rect(x - fs * 0.3, y - fs * 0.15, w * 0.88 + fs * 0.6, ft.Height + fs * 0.3));
        root.Children.Add(band);
        // glow: the letters in the glow colour, blurred
        var glow = new DrawingVisual { Effect = new BlurEffect { Radius = Math.Max(6, fs * 0.28), RenderingBias = RenderingBias.Quality } };
        using (var dc = glow.RenderOpen()) dc.DrawGeometry(new SolidColorBrush(st.glow), new Pen(new SolidColorBrush(st.glow), fs * 0.10), geo);
        root.Children.Add(glow);
        var glow2 = new DrawingVisual { Effect = new BlurEffect { Radius = Math.Max(3, fs * 0.10) } };
        using (var dc = glow2.RenderOpen()) dc.DrawGeometry(new SolidColorBrush(st.glow), null, geo);
        root.Children.Add(glow2);
        // the letters: dark outline, then the fill
        var letters = new DrawingVisual();
        using (var dc = letters.RenderOpen())
        {
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0x10, 0x08, 0x20)), fs * 0.06) { LineJoin = PenLineJoin.Round }, geo);
            dc.DrawGeometry(new SolidColorBrush(st.fill), null, geo);
        }
        root.Children.Add(letters);

        var rtb = new RenderTargetBitmap(w, h, dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(root);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs2 = File.Create(outPath)) enc.Save(fs2);
        return outPath;
    }
}
