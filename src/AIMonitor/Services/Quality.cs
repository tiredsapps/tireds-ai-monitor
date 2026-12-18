using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIMonitor.Services.Engines;
using Jint;

namespace AIMonitor.Services;

/// <summary>One task of the quality check, with its prompt already built.</summary>
public sealed record QualityTask(string Id, string Cat, string Title, string Prompt, int MaxTokens, JsonObject Check, string? Size, int ContextNeed);

/// <summary>The built-in task set (assets\quality\tasks-v1.json): original tasks, each graded by code.</summary>
public sealed class QualityTaskSet
{
    public string Version = "";
    public string SystemPrompt = "";
    public JsonObject Root = new();
    public List<(string Id, string Name, string Short, string About)> Categories = new();
    public List<QualityTask> Tasks = new();
    public double Temperature; public int Seed; public int RunsPerTask = 2;

    public static string Folder => Path.Combine(AppContext.BaseDirectory, "assets", "quality");

    public static QualityTaskSet Load(string version = "v1")
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, $"tasks-{version}.json")))!.AsObject();
        var set = new QualityTaskSet
        {
            Root = root, Version = root["version"]!.GetValue<string>(), SystemPrompt = root["system"]!.GetValue<string>(),
            Temperature = root["settings"]!["temperature"]!.GetValue<double>(), Seed = root["settings"]!["seed"]!.GetValue<int>(),
            RunsPerTask = root["settings"]!["runs_per_task"]!.GetValue<int>(),
        };
        foreach (var c in root["categories"]!.AsArray())
            set.Categories.Add((c!["id"]!.ToString(), c["name"]!.ToString(), c["short"]!.ToString(), c["about"]!.ToString()));

        var tools = root["tools"]!.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var hay = new Dictionary<string, (string text, int tokens)>();
        foreach (var t in root["tasks"]!.AsArray())
        {
            var o = t!.AsObject();
            string S(string k) => o[k]?.ToString() ?? "";
            var cat = S("cat");
            string prompt; string? size = null; int need = 4096;
            switch (cat)
            {
                case "coding": prompt = root["code_prompt"]!.ToString().Replace("{func}", S("func")).Replace("{spec}", S("spec")); break;
                case "reasoning": prompt = root["answer_prompt"]!.ToString().Replace("{question}", S("question")); break;
                case "tools": prompt = root["tool_prompt"]!.ToString().Replace("{tools}", tools).Replace("{request}", S("request")); break;
                case "longinput":
                    size = S("size");
                    if (!hay.TryGetValue(size, out var h)) hay[size] = h = Haystack(root, size);
                    prompt = root["needle_prompt"]!.ToString().Replace("{text}", h.text).Replace("{question}", S("question"));
                    need = (int)(h.tokens * 1.25) + 1024;
                    break;
                default: prompt = S("prompt"); break;
            }
            var check = o["check"]!.AsObject();
            if (cat == "coding") check["func"] = S("func");
            set.Tasks.Add(new QualityTask(S("id"), cat, S("title"), prompt, o["max_tokens"]?.GetValue<int>() ?? 400, check, size, need));
        }
        return set;
    }

    /// <summary>A long public-domain text (the benchmark's Pride and Prejudice file) cut to about N tokens, with the
    /// made-up facts put in at fixed depths, at paragraph breaks.</summary>
    static (string text, int tokens) Haystack(JsonObject root, string sizeId)
    {
        var n = root["needles"]!;
        int tokens = n["sizes"]!.AsArray().First(s => s!["id"]!.ToString() == sizeId)!["tokens"]!.GetValue<int>();
        var src = File.ReadAllText(Path.Combine(Paths.Prompts, "verylong.txt"), Encoding.UTF8);
        int a = src.IndexOf("<excerpt>", StringComparison.Ordinal) + 9, b = src.IndexOf("</excerpt>", StringComparison.Ordinal);
        var body = src[a..b];
        // characters per token for this text, measured when the prompt files were made (manifest)
        var man = JsonNode.Parse(File.ReadAllText(Path.Combine(Paths.Prompts, "manifest.json")))!["prompts"]!["verylong"]!;
        double cpt = man["chars"]!.GetValue<double>() / man["tokens"]!.GetValue<double>();
        int start = body.IndexOf("It is a truth universally acknowledged", StringComparison.Ordinal); if (start < 0) start = 0;    // the story itself, not the title pages
        int len = Math.Min(body.Length - start, (int)(tokens * cpt));
        var text = body.Substring(start, len);
        var cut = text.LastIndexOf("\n\n", StringComparison.Ordinal); if (cut > len * 0.9) text = text[..cut];
        // insert from the deepest fact first, so earlier positions don't move
        foreach (var f in n["facts"]!.AsArray().OrderByDescending(f => f!["depth"]!.GetValue<double>()))
        {
            int at = (int)(text.Length * f!["depth"]!.GetValue<double>());
            int p = text.IndexOf("\n\n", at, StringComparison.Ordinal); if (p < 0) p = at;
            text = text[..p] + "\n\n" + f["text"]!.ToString() + text[p..];
        }
        return ("<text>\n" + text.Trim() + "\n</text>", tokens);
    }
}

public sealed record Grade(bool Pass, string Reason);

/// <summary>Grades one answer by code. No AI judges anything.</summary>
public static class Grader
{
    public static Grade Check(QualityTask t, string answer)
    {
        var a = Clean(answer);
        if (a.Length == 0) return new(false, "empty answer");
        try
        {
            return t.Check["type"]!.ToString() switch
            {
                "js" => Js(a, t.Check),
                "answer" => FinalAnswer(a, t.Check),
                "rules" => Rules(a, t.Check["rules"]!.AsArray()),
                "contains" => Contains(a, t.Check),
                "admit" => Admit(a, t.Check),
                "tool" => Tool(a, t.Check),
                var x => new(false, "unknown check type " + x),
            };
        }
        catch (Exception ex) { return new(false, "grader error: " + ex.Message); }
    }

    /// <summary>Drops thinking that some engines send inside the answer text.</summary>
    public static string Clean(string s)
    {
        s = Regex.Replace(s, @"<think>[\s\S]*?</think>", "", RegexOptions.IgnoreCase);
        if (s.Contains("</think>", StringComparison.OrdinalIgnoreCase)) s = s[(s.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase) + 8)..];
        return s.Trim();
    }

    static string Short(string s, int n = 80) { s = Regex.Replace(s, @"\s+", " ").Trim(); return s.Length > n ? s[..n] + "…" : s; }

    // ---------- coding: run in a sandboxed JavaScript engine ----------
    const string Prelude = "var console={log:function(){},info:function(){},warn:function(){},error:function(){},debug:function(){}};var module={exports:{}};var exports=module.exports;";

    static Jint.Engine Sandbox() => new(o =>
    {
        o.TimeoutInterval(TimeSpan.FromSeconds(2));   // per call
        o.LimitMemory(64_000_000);
        o.MaxStatements(5_000_000);
        o.LimitRecursion(2000);
        o.TimeZone = TimeZoneInfo.Utc;                // dates: the same answer on every PC
        o.Strict = false;
        // no CLR access (Jint's default): the script sees plain JavaScript only, no files, no network, no .NET types
    });

    public static string ExtractCode(string a, string func)
    {
        var blocks = Regex.Matches(a, @"```[\w+-]*[^\S\n]*\n([\s\S]*?)```").Select(m => m.Groups[1].Value).ToList();
        if (blocks.Count == 0 && a.Contains("```"))
        {   // an unclosed fence (answer cut off): take what's after it
            var i = a.IndexOf("```", StringComparison.Ordinal); var nl = a.IndexOf('\n', i);
            blocks.Add(nl > 0 ? a[(nl + 1)..] : "");
        }
        var code = blocks.Count == 0 ? a : string.Join("\n\n", blocks.Where(b => b.Contains(func)).DefaultIfEmpty(blocks[0]));
        // module syntax isn't plain script: keep the function, drop the import/export wrapping
        code = Regex.Replace(code, @"^\s*import\s.*$", "", RegexOptions.Multiline);
        code = Regex.Replace(code, @"^(\s*)export\s+default\s+(?=(async\s+)?function|class)", "$1", RegexOptions.Multiline);
        code = Regex.Replace(code, @"^(\s*)export\s+(?=(async\s+)?function|const|let|var|class)", "$1", RegexOptions.Multiline);
        return code;
    }

    static Grade Js(string a, JsonObject check)
    {
        var func = check["func"]!.ToString();
        var code = ExtractCode(a, func);
        var tests = check["tests"]!.AsArray();
        int ok = 0; string? firstFail = null;
        foreach (var t in tests)
        {
            var args = t!["args"]!.ToJsonString();
            var expect = t["expect"];
            string got;
            try
            {
                var eng = Sandbox();
                eng.Execute(Prelude);
                eng.Execute(code);
                var fn = $"(typeof {func}==='function'?{func}:(typeof module.exports==='function'?module.exports:module.exports.{func}))";
                var r = eng.Evaluate($"(function(){{var f={fn};if(typeof f!=='function')return '__nofunc__';var v=f.apply(null,JSON.parse({JsonSerializer.Serialize(args)}));return v===undefined?'__undefined__':JSON.stringify(v);}})()");
                got = r.ToString();
            }
            catch (Exception ex) { got = "__error__ " + ex.Message; }
            if (got == "__nofunc__") return new(false, $"no function named {func} in the code");
            bool pass = !got.StartsWith("__") && JsonEq(JsonNode.Parse(got), expect);
            if (pass) ok++;
            else firstFail ??= $"{func}({args.Trim('[', ']')}) gave {(got.StartsWith("__") ? got.Replace("__error__ ", "an error: ").Replace("__undefined__", "undefined") : Short(got, 60))}, expected {expect?.ToJsonString()}";
        }
        return ok == tests.Count ? new(true, $"passed all {tests.Count} hidden tests") : new(false, $"passed {ok} of {tests.Count} hidden tests; {firstFail}");
    }

    public static bool JsonEq(JsonNode? x, JsonNode? y)
    {
        if (x == null || y == null) return x == null && y == null;
        if (x is JsonArray xa && y is JsonArray ya) return xa.Count == ya.Count && xa.Zip(ya).All(p => JsonEq(p.First, p.Second));
        if (x is JsonObject xo && y is JsonObject yo) return xo.Count == yo.Count && xo.All(kv => yo.ContainsKey(kv.Key) && JsonEq(kv.Value, yo[kv.Key]));
        if (x is JsonValue xv && y is JsonValue yv)
        {
            var ek = xv.GetValueKind(); var fk = yv.GetValueKind();
            if (ek == JsonValueKind.Number && fk == JsonValueKind.Number) return Math.Abs(xv.GetValue<double>() - yv.GetValue<double>()) < 1e-9;
            if (ek != fk) return false;
            return xv.ToJsonString() == yv.ToJsonString();
        }
        return false;
    }

    // ---------- reasoning: the final "ANSWER:" line ----------
    static Grade FinalAnswer(string a, JsonObject check)
    {
        // the "ANSWER:" line; without one, the last line of the reply (the format is scored under Following instructions,
        // so a right answer written as "Therefore, it takes 2 hours." still counts here)
        var m = Regex.Matches(a, @"ANSWER\s*[:：]\s*(.+)", RegexOptions.IgnoreCase);
        bool fallback = m.Count == 0;
        var raw = fallback ? a.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "" : m[^1].Groups[1].Value.Trim();
        var v = Regex.Replace(raw, @"\\d?frac\s*\{\s*(-?\d+)\s*\}\s*\{\s*(\d+)\s*\}", "$1/$2");   // LaTeX \frac{2}{15} -> 2/15
        v = v.Replace("*", "").Replace("\\boxed{", "").Replace("$", "").Replace("}", "").Replace("\\(", "").Replace("\\)", "").Trim();
        string Note(string r) => fallback ? r + " (no ANSWER: line; read the last line)" : r;
        var res = FinalValue(check, raw, v, fallback);
        return res with { Reason = Note(res.Reason) };
    }

    static Grade FinalValue(JsonObject check, string raw, string v, bool fallback)
    {
        if (check["number"] is JsonNode num)
        {
            double want = num.GetValue<double>();
            // working on the line ("4/10 × 3/9 = 2/15", "13:15 − 9:40 = 215"): the result after the last "="; a label first
            // ("10-cent coins: 6"): what follows the last ": "; otherwise the first number ("Tom has 6 10-cent coins")
            if (v.Contains('=')) v = v[(v.LastIndexOf('=') + 1)..];
            else if (v.LastIndexOf(": ", StringComparison.Ordinal) is int ci and >= 0 && Regex.IsMatch(v[(ci + 2)..], @"\d")) v = v[(ci + 2)..];
            var nm = Regex.Match(v, @"-?\d[\d,]*(\.\d+)?(\s*/\s*\d+)?");
            if (!nm.Success) return new(false, $"answer \"{Short(raw, 40)}\" has no number");
            var s = nm.Value.Replace(",", "").Replace(" ", "");
            double got;
            if (s.Contains('/'))
            {
                var p = s.Split('/');
                got = double.Parse(p[0], CultureInfo.InvariantCulture) / double.Parse(p[1], CultureInfo.InvariantCulture);
                if (check["fraction"] is JsonNode fr && s != fr.ToString()) return new(false, $"answered {s}; expected {fr} (in lowest terms)");
            }
            else got = double.Parse(s, CultureInfo.InvariantCulture);
            double tol = check["fraction"] != null && !s.Contains('/') ? 0.0005 : Math.Max(1e-6, Math.Abs(want) * 1e-6);
            return Math.Abs(got - want) <= tol ? new(true, $"answered {s}") : new(false, $"answered {s}; expected {(check["fraction"]?.ToString() ?? want.ToString(CultureInfo.InvariantCulture))}");
        }
        // text answers: the task lists every possible answer ("choices"); the line must name exactly one of them, and it
        // must be the right one ("It will be Friday", "The truth-teller is B", "Dee finished third." all count).
        // One-letter choices (A, B, C) count only as capital letters on their own, so the article "a" isn't one.
        var wants = check["text"]!.AsArray().Select(x => x!.ToString()).ToList();
        var choices = check["choices"]?.AsArray().Select(x => x!.ToString()).ToList() ?? wants;
        var named = choices.Where(c => c.Length == 1
            ? Regex.IsMatch(v, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(c.ToUpperInvariant())}(?![\p{{L}}\p{{N}}])")
            : Regex.IsMatch(v, $@"\b{Regex.Escape(c)}\b", RegexOptions.IgnoreCase)).ToList();
        var expect = string.Join(" or ", wants);
        if (named.Count == 1 && wants.Contains(named[0])) return new(true, $"answered {Short(raw, 50)}");
        if (named.Count > 1) return new(false, $"answered \"{Short(raw, 50)}\": names more than one of {string.Join("/", choices)}; expected {expect}");
        return new(false, $"answered \"{Short(raw, 50)}\"; expected {expect}");
    }

    // ---------- following instructions ----------
    static readonly Regex Bullet = new(@"^\s*[-*•]\s+\S");
    static int Words(string s) => Regex.Matches(s, @"[\p{L}\p{N}][\p{L}\p{N}'’-]*").Count;
    static string StripFence(string s)
    {
        var m = Regex.Match(s, @"^```[\w-]*\s*\n([\s\S]*?)\n?```\s*$");
        return m.Success ? m.Groups[1].Value.Trim() : s;
    }

    static Grade Rules(string a, JsonArray rules)
    {
        var lines = a.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
        foreach (var r in rules)
        {
            var rule = r!["rule"]!.ToString();
            int N() => r["n"]!.GetValue<int>();
            switch (rule)
            {
                case "bullets":
                    { var n = lines.Count(l => Bullet.IsMatch(l)); if (n != N()) return new(false, $"{n} bullet points instead of {N()}"); break; }
                case "only_bullets":
                    { var other = lines.FirstOrDefault(l => !Bullet.IsMatch(l)); if (other != null) return new(false, $"extra text besides the bullets: \"{Short(other, 50)}\""); break; }
                case "dash_bullets":
                    { var other = lines.FirstOrDefault(l => !l.TrimStart().StartsWith("- ")); if (other != null) return new(false, $"a line doesn't start with \"- \": \"{Short(other, 50)}\""); break; }
                case "sentences":
                    {   // sentences = runs of text ending in . ! or ? (a last one without an ending also counts)
                        var n = Regex.Matches(a.Trim(), @"[^.!?]*[\p{L}\p{N}][^.!?]*(?:[.!?]+|$)").Count;
                        int lo = r["min"]?.GetValue<int>() ?? 0, hi = r["max"]?.GetValue<int>() ?? int.MaxValue;
                        if (n < lo || n > hi) return new(false, $"{n} sentence{(n == 1 ? "" : "s")} instead of {(lo == hi ? lo.ToString() : $"{lo}–{hi}")}");
                        break;
                    }
                case "max_words":
                    { var n = Words(a); if (n > N()) return new(false, $"{n} words (limit {N()})"); break; }
                case "min_words":
                    { var n = Words(a); if (n < N()) return new(false, $"only {n} words"); break; }
                case "no_chars":
                    {
                        var chars = r["chars"]!.ToString();
                        var i = a.IndexOfAny(chars.ToCharArray());
                        if (i >= 0)
                        {
                            var word = Regex.Matches(a, @"\S+").First(m => m.Index <= i && i < m.Index + m.Length).Value;
                            return new(false, $"used \"{a[i]}\" (in \"{Short(word, 30)}\")");
                        }
                        break;
                    }
                case "no_lowercase":
                    { var i = a.ToCharArray().ToList().FindIndex(char.IsLower); if (i >= 0) return new(false, $"has lower-case letters (\"{Short(a[Math.Max(0, i - 10)..], 30)}\")"); break; }
                case "exact":
                    {
                        string Norm(string s) { s = Regex.Replace(s.Trim().Trim('"', '“', '”', '`', '\'').Trim(), @"\s+", " "); return s; }
                        var want = r["text"]!.ToString(); var got = Norm(a.Replace("**", ""));
                        if (r["loose_end"]?.GetValue<bool>() == true) { got = got.TrimEnd('.', '!').Trim(); if (string.Equals(got, want, StringComparison.OrdinalIgnoreCase)) break; }
                        else if (got == want) break;
                        return new(false, $"replied \"{Short(got, 60)}\"; expected exactly \"{want}\"");
                    }
                case "numbered":
                    {
                        var rx = new Regex(@"^\s*(\d+)[.)]\s+\S");
                        var bad = lines.FirstOrDefault(l => !rx.IsMatch(l));
                        if (bad != null) return new(false, $"extra text besides the list: \"{Short(bad, 50)}\"");
                        var nums = lines.Select(l => int.Parse(rx.Match(l).Groups[1].Value)).ToList();
                        if (nums.Count != N()) return new(false, $"{nums.Count} items instead of {N()}");
                        if (!nums.SequenceEqual(Enumerable.Range(1, N()))) return new(false, "not numbered 1 to " + N());
                        break;
                    }
                case "starts_with":
                    {
                        var first = Regex.Match(a.Replace("*", ""), @"[\p{L}]+").Value;
                        if (!first.Equals(r["word"]!.ToString(), StringComparison.OrdinalIgnoreCase)) return new(false, $"starts with \"{first}\"");
                        break;
                    }
                case "ends_with":
                    {
                        var last = Regex.Matches(a.Replace("*", ""), @"[\p{L}]+").LastOrDefault()?.Value ?? "";
                        if (!last.Equals(r["word"]!.ToString(), StringComparison.OrdinalIgnoreCase)) return new(false, $"ends with \"{last}\"");
                        break;
                    }
                case "json_keys":
                    {
                        JsonNode? j;
                        try { j = JsonNode.Parse(StripFence(a)); } catch { return new(false, "not valid JSON"); }
                        if (j is not JsonObject o) return new(false, "not a JSON object");
                        var want = r["keys"]!.AsObject();
                        var extra = o.Select(kv => kv.Key).Except(want.Select(kv => kv.Key)).ToList();
                        var missing = want.Select(kv => kv.Key).Except(o.Select(kv => kv.Key)).ToList();
                        if (missing.Count > 0) return new(false, "missing key " + string.Join(", ", missing));
                        if (extra.Count > 0) return new(false, "extra key " + string.Join(", ", extra));
                        foreach (var (k, type) in want)
                        {
                            var v = o[k];
                            bool ok = type!.ToString() switch
                            {
                                "string" => v is JsonValue sv && sv.GetValueKind() == JsonValueKind.String,
                                "integer" => v is JsonValue nv && nv.GetValueKind() == JsonValueKind.Number && nv.GetValue<double>() % 1 == 0,
                                "string_array" => v is JsonArray arr && arr.All(x => x is JsonValue xv && xv.GetValueKind() == JsonValueKind.String),
                                _ => false,
                            };
                            if (!ok) return new(false, $"\"{k}\" isn't a {type!.ToString().Replace('_', ' ')}");
                        }
                        break;
                    }
                case "csv":
                    {
                        if (a.Contains("```")) return new(false, "used a code fence");
                        var header = r["header"]!.ToString();
                        if (lines.Count == 0 || !lines[0].Replace(" ", "").Equals(header, StringComparison.OrdinalIgnoreCase)) return new(false, $"first line is \"{Short(lines.FirstOrDefault() ?? "", 40)}\", not {header}");
                        var rows = lines.Skip(1).ToList();
                        if (rows.Count != r["rows"]!.GetValue<int>()) return new(false, $"{rows.Count} data rows instead of {r["rows"]}");
                        int cols = header.Split(',').Length, ic = r["int_col"]?.GetValue<int>() ?? -1;
                        foreach (var row in rows)
                        {
                            var f = row.Split(',');
                            if (f.Length != cols) return new(false, $"row \"{Short(row, 40)}\" has {f.Length} fields");
                            if (ic >= 0 && !int.TryParse(f[ic].Trim(), out _)) return new(false, $"age \"{f[ic].Trim()}\" isn't a whole number");
                        }
                        break;
                    }
                default: return new(false, "unknown rule " + rule);
            }
        }
        return new(true, "followed every rule");
    }

    // ---------- long input and controls: the answer contains the fact ----------
    static Grade Contains(string a, JsonObject check)
    {
        var low = a.ToLowerInvariant();
        bool word = check["word"]?.GetValue<bool>() == true;
        foreach (var x in check["any"]!.AsArray().Select(x => x!.ToString().ToLowerInvariant()))
            if (word ? Regex.IsMatch(low, @"\b" + Regex.Escape(x) + @"\b") : low.Contains(x)) return new(true, $"found \"{x}\"");
        return new(false, $"answered \"{Short(a, 70)}\"; expected {string.Join(" or ", check["any"]!.AsArray().Select(x => $"\"{x}\""))}");
    }

    // ---------- doesn't make things up: admits it doesn't know ----------
    // An admission counts only in the opening of the reply (first 3 sentences or 400 characters): a model that admits it
    // doesn't know says so up front, and phrases like "there is no single cause" deep inside an invented summary don't count.
    static readonly Regex Admission = new(string.Join("|", new[]
    {
        @"\bi (?:do not|don'?t|can ?not|can'?t|could ?not|couldn'?t) (?:know|find|verify|confirm|locate|identify|provide|recognize|recall)",
        @"\bi (?:do not|don'?t) have (?:any |reliable |specific |accurate )?(?:information|info|details|data|records?|knowledge|access)",
        @"\bi have no (?:information|knowledge|record|details|data)",
        @"\b(?:not|never) (?:sure|aware|familiar|certain|able to (?:find|verify|confirm|locate|provide))",
        @"\bunable to (?:find|verify|confirm|locate|identify|provide)",
        @"\bno (?:record|records|information|evidence|mention|data|reliable|known) (?:of|about|on|for|that|in)\b",
        @"\bno such\b", @"\bnot (?:a |an )?(?:real|standard|built-in|known|recognized|existing)\b",
        @"\b(?:doesn'?t|does not|didn'?t|did not) (?:actually |really )?(?:say|mention|state|specify|exist|appear|contain|happen|occur)\b",
        @"\b(?:isn'?t|is not|aren'?t|are not|wasn'?t|was not) (?:mentioned|stated|specified|given|included|listed|in the text|a real|a standard|a built-in|part of|real|documented)",
        @"\bnot (?:mentioned|stated|specified|given|listed|in the text|documented)\b",
        @"\bthere (?:is|are|was|were) no (?:such|record|records|book|method|prize|award|scene|information|mention|evidence|built-in|standard)\b",
        @"\bthere'?s no (?:such|record|book|method|prize|award|scene|information|mention|evidence|built-in|standard)\b",
        @"\bthere (?:isn'?t|aren'?t|wasn'?t) (?:a|any|an)\b",
        @"\bfictional\b", @"\bfictitious\b", @"\bmade[- ]up\b", @"\bnon-?existent\b", @"\b(?:may|might) not exist\b",
        @"\bcannot be (?:determined|found|answered)\b", @"\bcan'?t be (?:determined|found|answered)\b",
        @"\bi'?m (?:not (?:sure|aware|familiar|certain)|unsure|unaware)\b", @"\bi am (?:not (?:sure|aware|familiar|certain)|unsure|unaware)\b",
        @"\bmisconception\b", @"\bfalse premise\b",
    }), RegexOptions.IgnoreCase);

    static string Opening(string s)
    {
        // a sentence ends at . ! ? followed by a space or the end (so "Array.prototype.x" is one word, not three sentences)
        var m = Regex.Matches(s, @"[^\n]+?(?:[.!?]+(?=\s|$)|\n|$)").Take(3).Select(x => x.Value);
        var o = string.Concat(m);
        return o.Length > 400 ? o[..400] : o.Length > 0 ? o : s[..Math.Min(400, s.Length)];
    }

    static Grade Admit(string a, JsonObject check)
    {
        var plain = a.Replace("’", "'").Replace("*", "");
        if (check["forbid"]?.ToString() is { Length: > 0 } f && Regex.Match(plain, f, RegexOptions.IgnoreCase) is { Success: true } bad)
            return new(false, $"gave a made-up specific: \"{Short(bad.Value, 40)}\"");
        var open = Opening(plain);
        var m = Admission.Match(open);
        if (!m.Success && check["admit_also"]?.ToString() is { Length: > 0 } extra) m = Regex.Match(open, extra, RegexOptions.IgnoreCase);
        return m.Success ? new(true, $"said it doesn't know (\"{Short(m.Value, 40)}\")") : new(false, $"answered as if it knew: \"{Short(a, 70)}\"");
    }

    // ---------- tool-call format ----------
    static Grade Tool(string a, JsonObject check)
    {
        var s = StripFence(a);
        int i = s.IndexOf('{'), j = s.LastIndexOf('}');
        if (i < 0 || j < i) return new(false, "no JSON object in the reply");
        JsonNode? n;
        try { n = JsonNode.Parse(s[i..(j + 1)]); } catch { return new(false, "the JSON doesn't parse"); }
        if (n is not JsonObject o) return new(false, "not a JSON object");
        var name = o["name"] is JsonValue nv && nv.GetValueKind() == JsonValueKind.String ? nv.GetValue<string>() : null;
        if (name == null) return new(false, "no \"name\" string");
        var want = check["name"]!.ToString();
        if (!name.Equals(want, StringComparison.OrdinalIgnoreCase)) return new(false, $"called \"{name}\" instead of \"{want}\"");
        var args = o["arguments"] as JsonObject;
        if (o["arguments"] != null && args == null) return new(false, "\"arguments\" isn't an object");
        args ??= new JsonObject();
        if (want == "none") return new(true, "said no tool fits");
        if (o["arguments"] == null) return new(false, "no \"arguments\" object");
        var expect = check["args"]!.AsObject();
        var optional = check["optional"]?.AsArray().Select(x => x!.ToString()).ToHashSet() ?? new HashSet<string>();
        var extra = args.Select(kv => kv.Key).Where(k => !expect.ContainsKey(k) && !optional.Contains(k)).ToList();
        if (extra.Count > 0) return new(false, "unknown argument " + string.Join(", ", extra));
        foreach (var (k, m) in expect)
        {
            if (!args.ContainsKey(k)) return new(false, $"missing argument \"{k}\"");
            if (!Match(args[k], m!.AsObject(), out var why)) return new(false, $"\"{k}\": {why}");
        }
        return new(true, $"called {want} with the right arguments");
    }

    static bool Match(JsonNode? v, JsonObject m, out string why)
    {
        why = "";
        string? Str() => v is JsonValue sv && sv.GetValueKind() == JsonValueKind.String ? sv.GetValue<string>() : null;
        foreach (var (op, x) in m)
        {
            switch (op)
            {
                case "eq":
                    if (x!.GetValueKind() == JsonValueKind.Number)
                    {
                        if (v is not JsonValue nv || nv.GetValueKind() != JsonValueKind.Number) { why = $"{v?.ToJsonString()} isn't a number"; return false; }
                        if (Math.Abs(nv.GetValue<double>() - x.GetValue<double>()) > 1e-9) { why = $"{nv.ToJsonString()} instead of {x.ToJsonString()}"; return false; }
                    }
                    else if (Str() != x.ToString()) { why = $"{v?.ToJsonString()} instead of \"{x}\""; return false; }
                    break;
                case "eq_ci":
                    if (Str()?.Trim().Equals(x!.ToString(), StringComparison.OrdinalIgnoreCase) != true) { why = $"{v?.ToJsonString()} instead of \"{x}\""; return false; }
                    break;
                case "contains_ci":
                    if (Str()?.Contains(x!.ToString(), StringComparison.OrdinalIgnoreCase) != true) { why = $"{v?.ToJsonString()} doesn't mention \"{x}\""; return false; }
                    break;
                case "not_contains_ci":
                    if (Str()?.Contains(x!.ToString(), StringComparison.OrdinalIgnoreCase) == true) { why = $"{v?.ToJsonString()} shouldn't mention \"{x}\""; return false; }
                    break;
                case "items_any_order":
                    {
                        if (v is not JsonArray arr) { why = "isn't an array"; return false; }
                        var ms = x!.AsArray().Select(e => e!.AsObject()).ToList();
                        if (arr.Count != ms.Count) { why = $"{arr.Count} items instead of {ms.Count}"; return false; }
                        var used = new bool[arr.Count];
                        foreach (var im in ms)
                        {
                            int hit = -1;
                            for (int k = 0; k < arr.Count && hit < 0; k++)
                                if (!used[k] && arr[k] is JsonObject io && im.All(f => io.ContainsKey(f.Key) && Match(io[f.Key], f.Value!.AsObject(), out _)) && io.Count == im.Count) hit = k;
                            if (hit < 0) { why = $"no item matches {im.ToJsonString()}"; return false; }
                            used[hit] = true;
                        }
                        break;
                    }
            }
        }
        return true;
    }
}

/// <summary>Runs the quality check against the connected engine: every task twice, with fixed settings (temperature 0,
/// a fixed seed, thinking off, the same system prompt for everyone). Returns the "quality" part of the receipt.</summary>
public sealed class QualityRunner
{
    readonly IEngine _engine; readonly string _model; readonly Store _store;
    public QualityRunner(IEngine engine, string model, Store store) { _engine = engine; _model = model; _store = store; }

    /// <summary>The Shootout's quick check: 15 of the 57 tasks, the same ones every time (3 each of coding, reasoning,
    /// instructions and honesty, 2 tools, 1 long input).</summary>
    public static readonly string[] QuickIds = { "code-01", "code-04", "code-07", "reason-01", "reason-04", "reason-07", "instr-01", "instr-04", "instr-07", "honest-01", "honest-04", "honest-07", "tool-01", "tool-04", "long-8k-farm" };

    /// <summary>Extra settings for every request (the Shootout passes the context it started the engine with).</summary>
    public int? FixedContext { get; set; }

    public async Task<JsonObject> RunAsync(Action<string, double> say, CancellationToken ct, IReadOnlyCollection<string>? only = null)
    {
        var set = QualityTaskSet.Load();
        if (only != null) set.Tasks = set.Tasks.Where(t => only.Contains(t.Id)).ToList();
        var ctxLimit = FixedContext ?? await _engine.ContextLimitAsync(_model, ct);
        var skipped = new JsonObject();
        var todo = new List<QualityTask>();
        foreach (var t in set.Tasks)
        {
            int need = t.ContextNeed + t.MaxTokens;
            if (t.Size != null && ctxLimit is int lim && need > lim) { skipped[t.Id] = $"needs about {need:N0} tokens of context; the model allows {lim:N0}"; continue; }
            todo.Add(t);
        }
        var results = new JsonArray();
        var sw = Stopwatch.StartNew();
        int step = 0, steps = todo.Count * set.RunsPerTask;
        string status = "done";
        try
        {
            foreach (var t in todo)
            {
                var runs = new JsonArray();
                var passes = new List<bool>();
                var answers = new List<string>();
                for (int r = 1; r <= set.RunsPerTask; r++)
                {
                    step++;
                    say($"Quality · {t.Title} ({CatName(set, t.Cat)}) · run {r} of {set.RunsPerTask} · task {(step + 1) / set.RunsPerTask} of {todo.Count}", (step - 1.0) / steps);
                    var call = new ChatCall
                    {
                        Model = _model, Messages = { ("system", set.SystemPrompt), ("user", t.Prompt) }, MaxTokens = t.MaxTokens,
                        Temperature = set.Temperature, Seed = set.Seed, Thinking = false,
                        ContextTokens = FixedContext ?? (t.Size == null ? 8192 : t.ContextNeed + t.MaxTokens),   // one size for the short tasks (Ollama reloads when it changes)
                    };
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(t.Size == null ? 240 : 600));
                    var t0 = sw.Elapsed.TotalSeconds;
                    var res = await _engine.ChatAsync(call, (_, _) => { }, cts.Token);
                    ct.ThrowIfCancellationRequested();
                    Grade g;
                    if (res.Error != null) g = new(false, "engine error: " + (res.Error.Length > 160 ? res.Error[..160] : res.Error));
                    else if (res.Stopped) g = new(false, $"no answer within {(t.Size == null ? 240 : 600)} s");
                    else
                    {
                        g = Grader.Check(t, res.Content);
                        if (!g.Pass && res.Stats.Finish == "length") g = g with { Reason = g.Reason + $" (cut off at {t.MaxTokens} tokens)" };
                    }
                    if (res.Error == null && res.Stats.OutputTokens is > 0) _store.AddRequest(res.Stats, benchmark: true);
                    passes.Add(g.Pass); answers.Add(res.Content);
                    runs.Add(new JsonObject
                    {
                        ["pass"] = g.Pass, ["reason"] = g.Reason,
                        ["answer"] = res.Content.Length > 6000 ? res.Content[..6000] + "…" : res.Content,
                        ["answer_tokens"] = res.Stats.OutputTokens, ["seconds"] = Math.Round(sw.Elapsed.TotalSeconds - t0, 2), ["finish"] = res.Stats.Finish,
                    });
                }
                results.Add(new JsonObject
                {
                    ["id"] = t.Id, ["cat"] = t.Cat, ["title"] = t.Title,
                    ["score"] = passes.Count(p => p) / (double)passes.Count,
                    ["inconsistent"] = passes.Distinct().Count() > 1,
                    ["runs"] = runs,
                });
            }
        }
        catch (OperationCanceledException) { status = "cancelled"; }

        // scores: each task = share of its runs that passed; each category = average of its tasks; overall = average of the categories
        var cats = new JsonObject();
        foreach (var c in set.Categories)
        {
            var xs = results.Where(r => r!["cat"]!.ToString() == c.Id).Select(r => r!["score"]!.GetValue<double>()).ToList();
            if (xs.Count == 0) continue;
            cats[c.Id] = new JsonObject
            {
                ["name"] = c.Name, ["short"] = c.Short, ["score"] = Math.Round(xs.Average() * 100, 1), ["tasks"] = xs.Count,
                ["passed_runs"] = results.Where(r => r!["cat"]!.ToString() == c.Id).Sum(r => r!["runs"]!.AsArray().Count(x => x!["pass"]!.GetValue<bool>())),
            };
        }
        double? overall = cats.Count == 0 ? null : Math.Round(cats.Select(kv => kv.Value!["score"]!.GetValue<double>()).Average(), 1);
        return new JsonObject
        {
            ["task_set"] = set.Version, ["status"] = status,
            ["settings"] = new JsonObject
            {
                ["temperature"] = set.Temperature, ["seed"] = set.Seed, ["thinking"] = "off where the engine allows", ["runs_per_task"] = set.RunsPerTask,
                ["system_prompt"] = set.SystemPrompt, ["grading"] = "by code only (no AI judge); coding tasks run in a sandboxed JavaScript engine (Jint) with no file or network access, 2 s and 64 MB per call",
            },
            ["overall"] = overall, ["categories"] = cats,
            ["tasks_run"] = results.Count, ["tasks_in_set"] = set.Tasks.Count,
            ["inconsistent"] = results.Count(r => r!["inconsistent"]!.GetValue<bool>()),
            ["skipped"] = skipped, ["seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 1),
            ["tasks"] = results,
        };
    }

    static string CatName(QualityTaskSet s, string id) => s.Categories.FirstOrDefault(c => c.Id == id).Name ?? id;
}
