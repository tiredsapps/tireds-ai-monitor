using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;
using TableRow = Markdig.Extensions.Tables.TableRow;
using TableCell = Markdig.Extensions.Tables.TableCell;

namespace AIMonitor;

/// <summary>Turns Markdown (parsed by Markdig) into neon-styled WPF elements: paragraphs, bold/italic, inline code,
/// headings, lists, quotes, tables, and code boxes with a Copy button. Links are shown as text only (never opened).</summary>
public static class MarkdownView
{
    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras().Build();
    static readonly Brush TextBrush = Neon.B(Color.FromRgb(0xDC, 0xEE, 0xFF));
    static readonly Brush CodeBrush = Neon.B(Color.FromRgb(0xB8, 0xF5, 0xFF));
    static readonly Brush CodeBg = Neon.B(Color.FromRgb(0x05, 0x0B, 0x18));
    static readonly Brush InlineCodeBg = Neon.B(Color.FromRgb(0x10, 0x22, 0x3A));
    static readonly FontFamily Mono = new("Cascadia Mono, Consolas");
    static readonly FontFamily Body = new("Segoe UI");

    public static StackPanel Render(string markdown, double fontSize = 15)
    {
        var panel = new StackPanel();
        var doc = Markdown.Parse(markdown ?? "", Pipeline);
        foreach (var b in doc) if (BlockToUi(b, fontSize, 0) is { } ui) panel.Children.Add(ui);
        return panel;
    }

    static UIElement? BlockToUi(MdBlock b, double fs, int depth)
    {
        switch (b)
        {
            case HeadingBlock h:
                var ht = Para(h.Inline, fs * (h.Level <= 1 ? 1.45 : h.Level == 2 ? 1.3 : 1.15));
                ht.FontFamily = new FontFamily("Bahnschrift"); ht.Foreground = Neon.B(Color.FromRgb(0x7F, 0xF3, 0xFF));
                ht.Margin = new Thickness(0, 10, 0, 6);
                return ht;
            case ParagraphBlock p:
                var pt = Para(p.Inline, fs); pt.Margin = new Thickness(0, 0, 0, 10); return pt;
            case FencedCodeBlock fc: return CodeBox(Lines(fc), fc.Info);
            case CodeBlock cb: return CodeBox(Lines(cb), null);
            case ListBlock list:
                var lp = new StackPanel { Margin = new Thickness(depth == 0 ? 4 : 18, 0, 0, 8) };
                int n = int.TryParse(list.OrderedStart, out var st) ? st : 1;
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                    var bullet = new TextBlock
                    {
                        Text = list.IsOrdered ? $"{n++}." : "•", FontSize = fs, Foreground = Neon.B(Neon.Cyan),
                        Width = list.IsOrdered ? 26 : 16, FontFamily = Body,
                    };
                    DockPanel.SetDock(bullet, Dock.Left); row.Children.Add(bullet);
                    var inner = new StackPanel();
                    foreach (var sub in item) if (BlockToUi(sub, fs, depth + 1) is FrameworkElement e) { if (e is TextBlock tb) tb.Margin = new Thickness(0, 0, 0, 2); inner.Children.Add(e); }
                    row.Children.Add(inner); lp.Children.Add(row);
                }
                return lp;
            case QuoteBlock q:
                var qp = new StackPanel();
                foreach (var sub in q) if (BlockToUi(sub, fs, depth) is { } e) qp.Children.Add(e);
                return new Border { BorderBrush = Neon.B(Neon.Violet, 0.7), BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 2, 0, 2), Margin = new Thickness(0, 0, 0, 10), Child = qp, Opacity = 0.9 };
            case ThematicBreakBlock:
                return new Border { Height = 1, Background = Neon.B(Neon.Cyan, 0.25), Margin = new Thickness(0, 8, 0, 12) };
            case Markdig.Extensions.Tables.Table t: return TableUi(t, fs);
            case ContainerBlock cbk:
                var sp = new StackPanel();
                foreach (var sub in cbk) if (BlockToUi(sub, fs, depth) is { } e) sp.Children.Add(e);
                return sp;
            case LeafBlock lb when lb.Inline != null:
                return Para(lb.Inline, fs);
            default: return null;
        }
    }

    // Lines.Lines is null for a block with no lines yet (a code box that has only just started streaming)
    static string Lines(LeafBlock b) => b.Lines.Lines == null ? "" : string.Join("\n", b.Lines.Lines.Take(b.Lines.Count).Select(l => l.Slice.ToString()));

    static TextBlock Para(ContainerInline? inl, double fs)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = fs, Foreground = TextBrush, FontFamily = Body, LineHeight = fs * 1.45 };
        if (inl != null) foreach (var i in inl) AddInline(tb.Inlines, i);
        return tb;
    }

    static void AddInline(InlineCollection into, MdInline i)
    {
        switch (i)
        {
            case LiteralInline lit: into.Add(new Run(lit.Content.ToString())); break;
            case LineBreakInline: into.Add(new LineBreak()); break;
            case CodeInline ci:
                into.Add(new Run(ci.Content) { FontFamily = Mono, Background = InlineCodeBg, Foreground = CodeBrush, FontSize = 13.5 }); break;
            case EmphasisInline em:
                Span s = em.DelimiterChar == '~' ? new Span { TextDecorations = TextDecorations.Strikethrough }
                       : em.DelimiterCount >= 2 ? new Bold { Foreground = Brushes.White } : new Italic();
                foreach (var c in em) AddInline(s.Inlines, c);
                into.Add(s); break;
            case LinkInline link:
                // shown, never followed: nothing in a chat can open the web
                var u = new Span { TextDecorations = TextDecorations.Underline, Foreground = Neon.B(Neon.Cyan) };
                foreach (var c in link) AddInline(u.Inlines, c);
                if (u.Inlines.Count == 0) u.Inlines.Add(new Run(link.Url));
                into.Add(u); break;
            case AutolinkInline al: into.Add(new Run(al.Url) { TextDecorations = TextDecorations.Underline, Foreground = Neon.B(Neon.Cyan) }); break;
            case HtmlInline h: into.Add(new Run(h.Tag)); break;
            case HtmlEntityInline he: into.Add(new Run(he.Transcoded.ToString())); break;
            case ContainerInline ci2: foreach (var c in ci2) AddInline(into, c); break;
            default: into.Add(new Run(i.ToString())); break;
        }
    }

    public static Border CodeBox(string code, string? lang)
    {
        var header = new DockPanel { Margin = new Thickness(12, 6, 8, 0) };
        var copy = new Button
        {
            Content = "COPY", FontFamily = new FontFamily("Bahnschrift"), FontSize = 12, Padding = new Thickness(12, 3, 12, 3),
            Foreground = Neon.B(Color.FromRgb(0xAE, 0xF6, 0xFF)), Background = Neon.B(Neon.Cyan, 0.08),
            BorderBrush = Neon.B(Neon.Cyan, 0.4), BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand,
        };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(code); copy.Content = "COPIED"; } catch { copy.Content = "COPY FAILED"; }
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            t.Tick += (_, _) => { copy.Content = "COPY"; t.Stop(); }; t.Start();
        };
        DockPanel.SetDock(copy, Dock.Right);
        header.Children.Add(copy);
        header.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(lang) ? "code" : lang.Trim(), Foreground = Neon.B(Neon.Muted), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, FontFamily = Mono });
        var box = new TextBox
        {
            Text = code, IsReadOnly = true, FontFamily = Mono, FontSize = 13.5, Foreground = CodeBrush, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), Padding = new Thickness(12, 6, 12, 10), TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            SelectionBrush = Neon.B(Neon.Cyan, 0.4),
        };
        var stack = new StackPanel(); stack.Children.Add(header); stack.Children.Add(box);
        return new Border
        {
            Background = CodeBg, BorderBrush = Neon.B(Neon.Cyan, 0.28), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 4, 0, 12), Child = stack,
        };
    }

    static UIElement TableUi(Markdig.Extensions.Tables.Table t, double fs)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        int cols = t.OfType<TableRow>().Select(r => r.Count).DefaultIfEmpty(0).Max();
        for (int c = 0; c < cols; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        int ri = 0;
        foreach (var row in t.OfType<TableRow>())
        {
            g.RowDefinitions.Add(new RowDefinition());
            int ci = 0;
            foreach (var cell in row.OfType<TableCell>())
            {
                var sp = new StackPanel();
                foreach (var b in cell) if (BlockToUi(b, fs * 0.95, 1) is FrameworkElement e) { e.Margin = new Thickness(0); sp.Children.Add(e); }
                var bd = new Border
                {
                    Child = sp, Padding = new Thickness(10, 5, 14, 5), BorderBrush = Neon.B(Neon.Cyan, 0.15), BorderThickness = new Thickness(0, 0, 0, 1),
                    Background = row.IsHeader ? Neon.B(Neon.Cyan, 0.08) : Brushes.Transparent,
                };
                if (row.IsHeader) foreach (var tb in sp.Children.OfType<TextBlock>()) tb.FontWeight = FontWeights.SemiBold;
                Grid.SetRow(bd, ri); Grid.SetColumn(bd, ci++); g.Children.Add(bd);
            }
            ri++;
        }
        return new ScrollViewer { Content = g, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
}
