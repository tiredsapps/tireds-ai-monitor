using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AIMonitor.Services;
using AIMonitor.Services.Engines;

namespace AIMonitor;

/// <summary>Confidence meter: where the model was unsure, from the engine's own per-word probabilities. It shows
/// uncertainty only; it doesn't know what's true and doesn't read anything else into it.</summary>
public partial class MainWindow
{
    /// <summary>Engines that answered without probabilities when asked (feature hidden for them; key = kind + address).</summary>
    readonly HashSet<string> _noProbs = new();
    readonly List<AnswerBubble> _confBubbles = new();
    double? _liveConf;                                   // the live trace: how sure it is over the last ~20 tokens (0..100)
    readonly Queue<double> _liveConfWin = new();

    string EngineKey => _engine == null ? "" : _engine.Kind + "@" + _engine.BaseUrl;
    bool ConfidenceWanted => Profile.S.ConfidenceOn && _engine != null && !_noProbs.Contains(EngineKey);

    void OnLiveToken(TokenProb t)
    {
        lock (_liveConfWin)
        {
            _liveConfWin.Enqueue(Math.Exp(t.Logprob));
            while (_liveConfWin.Count > 20) _liveConfWin.Dequeue();
            _liveConf = _liveConfWin.Average() * 100;
        }
    }

    void ResetLiveConf() { lock (_liveConfWin) { _liveConfWin.Clear(); _liveConf = null; } }

    /// <summary>The stored form: the score, the word count, and the words below the strictest threshold (so any sensitivity
    /// can be shown when the chat is opened again).</summary>
    static ConfRef ToRef(AnswerConf c)
    {
        var strict = Confidence.Thresholds("strict").amber;
        return new ConfRef(Math.Round(c.Score, 4), c.Words.Count, c.Words.Where(w => w.P < strict)
            .Select(w => new ConfWord(w.Index, w.Text, Math.Round(w.P, 4), w.Kind, w.Alts.Select(a => a.Text).ToList(), w.Alts.Select(a => Math.Round(a.P, 4)).ToList())).ToList());
    }

    static string ConfLine(ConfRef c)
    {
        var (amber, _) = Confidence.Thresholds(Profile.S.ConfidenceSensitivity);
        var (_, redT) = Confidence.Thresholds(Profile.S.ConfidenceSensitivity);
        var strictAll = Profile.S.ConfidenceSensitivity == "strict";
        var n = c.Unsure.Count(w => w.K != null ? w.P < amber : w.P < (strictAll ? amber : redT));
        return $"Confidence {c.Score * 100:0}% · {(n == 0 ? "no unsure spots" : n == 1 ? "1 unsure spot" : $"{n} unsure spots")}";
    }

    void UnsureToggle_Changed(object s, RoutedEventArgs e)
    {
        Profile.S.HighlightUnsure = UnsureToggle.IsChecked == true;
        UnsureToggle.Content = Profile.S.HighlightUnsure ? "UNSURE WORDS ON" : "UNSURE WORDS OFF";
        if (!_loadingChat) { try { Profile.Save(); } catch { } }
        foreach (var b in _confBubbles) b.ShowConfidence(Profile.S.HighlightUnsure);
    }

    void UpdateConfidencePill() =>
        UnsureToggle.Visibility = Profile.S.ConfidenceOn ? Visibility.Visible : Visibility.Collapsed;

    sealed partial class AnswerBubble
    {
        ConfRef? _conf;
        readonly List<(Run run, ConfWord w, bool red)> _marks = new();
        StackPanel? _check;

        /// <summary>Attach an answer's confidence: underline unsure words (amber; very unsure red) with the alternatives on
        /// hover, and list the shaky numbers, prices, dates, names, paths and settings under the answer.</summary>
        public void SetConfidence(ConfRef c, bool show)
        {
            _conf = c;
            ShowConfidence(show);
        }

        public void ShowConfidence(bool show)
        {
            if (_conf == null) return;
            // start from a clean render, then mark
            var content = _lastContent; _lastContent = "\0";
            SetText(content, _thinkText.Text, final: true);
            _marks.Clear();
            if (_check != null) { _stack.Children.Remove(_check); _check = null; }
            if (!show) return;
            var (amber, red) = Confidence.Thresholds(Profile.S.ConfidenceSensitivity);
            // numbers, prices, dates, names, paths and settings are marked below the sensitivity's threshold; ordinary words only
            // when very unsure (else every wording choice gets underlined). "strict" marks every word below its threshold.
            var strictAll = Profile.S.ConfidenceSensitivity == "strict";
            var unsure = _conf.Unsure.Where(w => w.K != null ? w.P < amber : w.P < (strictAll ? amber : red)).OrderBy(w => w.I).ToList();
            if (unsure.Count > 0) Mark(unsure, red);

            // double-check list: only the kinds of words that hurt when wrong
            _check = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            _check.Children.Add(new TextBlock { Text = "DOUBLE-CHECK", FontFamily = new FontFamily("Bahnschrift"), FontSize = 12, Foreground = Neon.B(Neon.Amber), Margin = new Thickness(0, 0, 0, 4),
                ToolTip = "Numbers, prices, dates, names, file paths and settings the AI was unsure about. Unsure doesn't mean wrong; it means worth checking." });
            var risky = _marks.Where(m => m.w.K != null).ToList();
            if (risky.Count == 0)
                _check.Children.Add(new TextBlock { Text = "Nothing flagged.", FontSize = 13, Foreground = Neon.B(Neon.Muted) });
            foreach (var (run, w, isRed) in risky)
            {
                var tb = new TextBlock { FontSize = 13, Margin = new Thickness(0, 1, 0, 1), Cursor = System.Windows.Input.Cursors.Hand, Foreground = Neon.B(Color.FromRgb(0xDC, 0xEE, 0xFF)), ToolTip = "Click to jump to it in the answer" };
                tb.Inlines.Add(new Run(isRed ? "● " : "○ ") { Foreground = Neon.B(isRed ? Neon.Red : Neon.Amber) });
                tb.Inlines.Add(new Run(w.T) { FontWeight = FontWeights.SemiBold });
                tb.Inlines.Add(new Run($"  ·  {KindName(w.K!)} · {w.P * 100:0}% sure" + (w.A.Count > 0 ? $" · it almost wrote {w.A[0]} ({w.AP[0] * 100:0}%)" : "")) { Foreground = Neon.B(Neon.Muted) });
                var target = run;
                tb.MouseLeftButtonUp += (_, _) => Flash(target);
                _check.Children.Add(tb);
            }
            _stack.Children.Insert(_stack.Children.IndexOf(_stats), _check);
        }

        public static string TipText(ConfWord w, bool red) =>
            (red ? "Very unsure" : "Unsure") + $" about \"{w.T}\" ({w.P * 100:0}% sure)." +
            (w.A.Count > 0 ? "\nIt almost wrote:\n" + string.Join("\n", w.A.Select((a, k) => $"   {a}   {w.AP[k] * 100:0.#}%")) : "");

        /// <summary>Test aid: the first marked word (an important one if asked), its tooltip text and whether it's red.</summary>
        public (Run run, string tip, bool red)? FirstMark(bool risky = false) =>
            _marks.Where(m => !risky || m.w.K != null).Select(m => ((Run, string, bool)?)(m.run, TipText(m.w, m.red), m.red)).FirstOrDefault();

        static string KindName(string k) => k switch { "price" => "price", "date" => "date", "number" => "number", "path" => "file path", "setting" => "setting", "name" => "name", _ => k };

        static void Flash(Run r)
        {
            r.BringIntoView();
            var b = new SolidColorBrush(Color.FromArgb(0, 0xFF, 0xB0, 0x20));
            r.Background = b;
            b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x90, 0xFF, 0xB0, 0x20), Color.FromArgb(0, 0xFF, 0xB0, 0x20), TimeSpan.FromSeconds(1.6)));
        }

        /// <summary>Find each unsure word in the rendered answer, in order, and split it out into its own underlined run.</summary>
        void Mark(List<ConfWord> words, double red)
        {
            var runs = new List<Run>();
            void Walk(DependencyObject d)
            {
                if (d is TextBlock tb) { foreach (var i in tb.Inlines.ToList()) Collect(i); return; }
                foreach (var ch in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) Walk(ch);
            }
            void Collect(Inline i)
            {
                if (i is Run r) runs.Add(r);
                else if (i is Span s) foreach (var c in s.Inlines.ToList()) Collect(c);
            }
            if (_body.Content is DependencyObject root) Walk(root);
            int ri = 0, off = 0;
            foreach (var w in words)
            {
                for (int j = ri; j < runs.Count; j++)
                {
                    var text = runs[j].Text;
                    var at = text.IndexOf(w.T, j == ri ? off : 0, StringComparison.Ordinal);
                    if (at < 0) continue;
                    var hit = Split(runs[j], at, w.T.Length, out var after);
                    var isRed = w.P < red;
                    var pen = new Pen(Neon.B(isRed ? Neon.Red : Neon.Amber, 0.9), 2) { DashStyle = isRed ? DashStyles.Solid : DashStyles.Dash };
                    hit.TextDecorations = new TextDecorationCollection { new TextDecoration(TextDecorationLocation.Underline, pen, 2, TextDecorationUnit.Pixel, TextDecorationUnit.Pixel) };
                    hit.ToolTip = new ToolTip
                    {
                        Content = TipText(w, isRed), Background = Neon.B(Color.FromRgb(0x0A, 0x10, 0x20)), Foreground = Neon.B(Color.FromRgb(0xDC, 0xEE, 0xFF)),
                        BorderBrush = Neon.B(isRed ? Neon.Red : Neon.Amber), BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 10, 6), FontSize = 13,
                    };
                    _marks.Add((hit, w, isRed));
                    runs[j] = after; ri = j; off = 0;
                    break;
                }
            }
        }

        /// <summary>Split a run into [before][hit][after] in place; returns the hit run, and the after run (maybe empty).</summary>
        static Run Split(Run r, int at, int len, out Run after)
        {
            var parent = r.Parent switch { Span s => s.Inlines, TextBlock tb => tb.Inlines, Paragraph p => p.Inlines, _ => null };
            Run Copy(string t)
            {
                var n = new Run(t);
                foreach (var dp in new DependencyProperty[] { TextElement.FontFamilyProperty, TextElement.FontSizeProperty, TextElement.FontWeightProperty, TextElement.FontStyleProperty, TextElement.ForegroundProperty, TextElement.BackgroundProperty, Inline.TextDecorationsProperty })
                    if (r.ReadLocalValue(dp) is var v && v != DependencyProperty.UnsetValue) n.SetValue(dp, v);
                return n;
            }
            var text = r.Text;
            var hit = Copy(text.Substring(at, len));
            after = Copy(text[(at + len)..]);
            if (parent == null) return hit;
            if (at > 0) parent.InsertBefore(r, Copy(text[..at]));
            parent.InsertBefore(r, hit);
            parent.InsertBefore(r, after);
            parent.Remove(r);
            return hit;
        }
    }
}
