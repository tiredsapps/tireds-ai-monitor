using System.Text.RegularExpressions;
using AIMonitor.Services.Engines;

namespace AIMonitor.Services;

/// <summary>One word of an answer and how sure the model was of it (the lowest probability among its pieces), with the
/// other words it almost wrote at its least sure piece.</summary>
public sealed record WordConf(int Index, string Text, double P, (string Text, double P)[] Alts, string? Kind);

/// <summary>An answer's confidence, built only from the engine's own per-token probabilities. It shows where the model was
/// unsure; it doesn't know what's true.</summary>
public sealed class AnswerConf
{
    public double Score;                    // geometric mean of the token probabilities (0..1)
    public double MeanP, MinWordP, ShareBelow, MeanSpread;
    public int Tokens;
    public List<WordConf> Words = new();
    public List<WordConf> Shaky(double amber) => Words.Where(w => w.P < amber).ToList();
}

public static class Confidence
{
    /// <summary>Sensitivity → (amber, red): a word is "unsure" below amber and "very unsure" below red. "normal" is set from
    /// our own test on the quality tasks (see README: Confidence meter).</summary>
    public static (double amber, double red) Thresholds(string sensitivity) => sensitivity switch
    {
        "relaxed" => (0.15, 0.05),
        "strict" => (0.50, 0.20),
        _ => (NormalAmber, NormalRed),
    };
    // set from our own test (10 Dec 2026, 521 graded answers, held-out half): words under 30% sure are about 1 in 10 and an
    // answer with a flagged number/date/name was wrong 52% of the time vs 38% without one. A hint, not a mistake detector.
    public const double NormalAmber = 0.30, NormalRed = 0.10;

    static readonly Regex Ws = new(@"^\s");

    /// <summary>Score an answer from its tokens. Tokens outside the answer text (e.g. thinking) are skipped by matching the
    /// text: the answer is the part of the token stream that spells out <paramref name="content"/>.</summary>
    public static AnswerConf? Analyze(IReadOnlyList<TokenProb> tokens, string content)
    {
        if (tokens.Count == 0 || content.Length == 0) return null;
        // find where the answer starts in the token stream (thinking tokens come first, if any)
        var all = string.Concat(tokens.Select(t => t.Token));
        var start = all.LastIndexOf(content.Length > 40 ? content[..40] : content, StringComparison.Ordinal);
        int first = 0;
        if (start > 0) { int pos = 0; while (first < tokens.Count && pos + tokens[first].Token.Length <= start) { pos += tokens[first].Token.Length; first++; } }
        var ts = tokens.Skip(first).ToList();
        if (ts.Count == 0) return null;

        var c = new AnswerConf { Tokens = ts.Count };
        c.Score = Math.Exp(ts.Average(t => Math.Max(t.Logprob, -20)));
        c.MeanP = ts.Average(t => Math.Exp(t.Logprob));
        c.MeanSpread = ts.Average(Spread);

        // words: a new word starts at a token beginning with white space (or a line break / markdown marker)
        var cur = new List<TokenProb>();
        var sentenceStart = true;
        void Flush()
        {
            if (cur.Count == 0) return;
            var raw = string.Concat(cur.Select(t => t.Token));
            var startsSentence = sentenceStart;
            // bullets, numbers like "1." and other marks without letters don't change whether the next word starts a sentence
            if (raw.Any(char.IsLetter) || raw.EndsWith('\n')) sentenceStart = Regex.IsMatch(raw.TrimEnd('*', '_', ' ', '"', '”', ')'), @"[.!?:]$") || raw.EndsWith('\n');
            var text = raw.Trim().Trim('*', '_', '`', '#', '>', '|', '"', '“', '”', '(', ')', '[', ']').TrimEnd('.', ',', ';', ':', '!', '?');
            if (text.Length > 0 && text.Any(char.IsLetterOrDigit))
            {
                var weakest = cur.MinBy(t => t.Logprob)!;
                var p = Math.Exp(weakest.Logprob);
                var alts = weakest.Alts.Where(a => a.Token != weakest.Token).OrderByDescending(a => a.Logprob).Take(3)
                    .Select(a => (a.Token.Trim().Length > 0 ? a.Token.Trim() : a.Token.Replace("\n", "↵").Replace(" ", "␣"), Math.Exp(a.Logprob))).ToArray();
                c.Words.Add(new WordConf(c.Words.Count, text, p, alts, Kind(text, startsSentence)));
            }
            cur.Clear();
        }
        foreach (var t in ts)
        {
            if (cur.Count > 0 && (Ws.IsMatch(t.Token) || t.Token.StartsWith("**") && !cur[^1].Token.EndsWith("*"))) Flush();
            cur.Add(t);
            if (t.Token.EndsWith('\n')) Flush();
        }
        Flush();
        c.MinWordP = c.Words.Count == 0 ? 1 : c.Words.Min(w => w.P);
        c.ShareBelow = c.Words.Count == 0 ? 0 : c.Words.Count(w => w.P < NormalAmber) / (double)c.Words.Count;
        return c;
    }

    /// <summary>How spread out the choices were at one token (0 = one clear choice), from the top alternatives the engine
    /// sent; the probability left over is counted as one more choice, so this is a floor.</summary>
    public static double Spread(TokenProb t)
    {
        if (t.Alts.Length == 0) return 0;
        var ps = t.Alts.Select(a => Math.Exp(a.Logprob)).ToList();
        var rest = Math.Max(0, 1 - ps.Sum());
        if (rest > 1e-6) ps.Add(rest);
        var h = -ps.Where(p => p > 0).Sum(p => p * Math.Log(p));
        return h / Math.Log(ps.Count + 1);
    }

    // ---------- what hurts when wrong ----------
    static readonly Regex Price = new(@"^[$€£¥]\s?\d|^\d[\d,.]*\s?(usd|eur|dollars?)$", RegexOptions.IgnoreCase);
    static readonly Regex Number = new(@"\d");
    static readonly Regex Month = new(@"^(jan|feb|mar|apr|may|jun|jul|aug|sep|sept|oct|nov|dec)[a-z]*$", RegexOptions.IgnoreCase);
    static readonly Regex Path_ = new(@"([A-Za-z]:\\|\\\\|/[\w.-]+/|\.(exe|dll|cmd|bat|ps1|py|cs|json|ya?ml|ini|cfg|toml|txt|log|md|gguf|safetensors)$)", RegexOptions.IgnoreCase);
    static readonly Regex Setting = new(@"^(--?[a-z][\w-]*(=.*)?|[A-Za-z_][\w.]*=\S+|[A-Z][A-Z0-9]*_[A-Z0-9_]+|[a-z]+[A-Z]\w*|\w+_\w+)$");
    static readonly Regex Name = new(@"^[A-Z][a-z]+[A-Za-z'’-]*$|^[A-Z]{2,}[a-z]*$");

    /// <summary>The kind of word that hurts when it's wrong (null = ordinary word): price, date, number, path, setting, name.</summary>
    public static string? Kind(string w, bool sentenceStart = false)
    {
        if (Price.IsMatch(w)) return "price";
        if (Month.IsMatch(w) || Regex.IsMatch(w, @"^(1[89]|20)\d\d$")) return "date";
        if (Path_.IsMatch(w)) return "path";
        if (Number.IsMatch(w)) return "number";
        if (Setting.IsMatch(w)) return "setting";
        // a capitalised word is a name only mid-sentence (the first word of a sentence is capitalised anyway)
        if (Name.IsMatch(w) && !sentenceStart && !Common.Contains(w.ToLowerInvariant().TrimEnd('\'', '’', 's'))) return "name";
        return null;
    }

    // capitalised words that start sentences and aren't names
    static readonly HashSet<string> Common = new(("the a an this that these those it its i you we they he she here there what when where why how which who " +
        "yes no not and but or so if then also however because for in on at to of from with by as is are was were be been do does did can could " +
        "will would should may might must one two three first second next finally note step example answer sure okay ok great good today tomorrow yesterday " +
        "monday tuesday wednesday thursday friday saturday sunday brand brands").Split(' '));
}
