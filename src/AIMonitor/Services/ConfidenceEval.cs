using System.Text.Json.Nodes;
using AIMonitor.Services.Engines;

namespace AIMonitor.Services;

/// <summary>Developer check (--confidence-eval=DIR, test profile only): runs the quality task set with per-token probabilities
/// on, grades every answer with the normal code-only graders, and writes one JSON line per answer with its confidence numbers
/// and every word's probability and kind. The analysis (right vs wrong, thresholds, held-out half) is done on that file.</summary>
public static class ConfidenceEval
{
    public static async Task<int> RunAsync(string dir, int runsPerTask, CancellationToken ct = default)
    {
        Directory.CreateDirectory(dir);
        var s = Profile.S;
        var engine = Engines.Engines.Create(s.EngineKind, s.BaseUrl, s.ApiKey);
        var model = s.Model.Length > 0 ? s.Model : (await engine.ListModelsAsync(ct)).FirstOrDefault()?.Id ?? "";
        var set = QualityTaskSet.Load();
        var ctxLimit = await engine.ContextLimitAsync(model, ct);
        var outPath = Path.Combine(dir, "answers.jsonl");
        var log = Path.Combine(dir, "log.txt");
        void Log(string x) => File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss} {x}\n");
        Log($"engine {engine.DisplayName} {engine.BaseUrl} model {model}; {set.Tasks.Count} tasks x {runsPerTask} runs; top 5 alternatives");
        int n = 0, noProbs = 0;
        foreach (var t in set.Tasks)
        {
            if (t.Size != null && ctxLimit is int lim && t.ContextNeed + t.MaxTokens > lim) { Log($"skip {t.Id}: context"); continue; }
            for (int r = 1; r <= runsPerTask; r++)
            {
                // run 1 = the quality check's own fixed settings; later runs sample (temperature 0.7) for more varied answers
                var call = new ChatCall
                {
                    Model = model, Messages = { ("system", set.SystemPrompt), ("user", t.Prompt) }, MaxTokens = t.MaxTokens,
                    Temperature = r == 1 ? set.Temperature : 0.7, Seed = r == 1 ? set.Seed : 1000 + r, Thinking = false, TopLogprobs = 5,
                    ContextTokens = t.Size == null ? 8192 : t.ContextNeed + t.MaxTokens,
                };
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(t.Size == null ? 240 : 600));
                var res = await engine.ChatAsync(call, (_, _) => { }, cts.Token);
                var g = res.Error != null ? new Grade(false, "engine error") : res.Stopped ? new Grade(false, "timeout") : Grader.Check(t, res.Content);
                var c = Confidence.Analyze(res.Tokens, res.Content);
                if (c == null) noProbs++;
                var line = new JsonObject
                {
                    ["task"] = t.Id, ["cat"] = t.Cat, ["run"] = r, ["temperature"] = call.Temperature, ["pass"] = g.Pass, ["reason"] = g.Reason,
                    ["finish"] = res.Stats.Finish, ["tokens"] = res.Tokens.Count, ["decode_tok_s"] = res.Stats.DecodeTokS,
                    ["score"] = c?.Score, ["mean_p"] = c?.MeanP, ["min_word_p"] = c?.MinWordP, ["mean_spread"] = c?.MeanSpread,
                    ["words"] = c == null ? null : new JsonArray(c.Words.Select(w => (JsonNode)new JsonArray(Math.Round(w.P, 5), w.Kind ?? "")).ToArray()),
                    ["answer"] = res.Content.Length > 4000 ? res.Content[..4000] : res.Content,
                };
                File.AppendAllText(outPath, line.ToJsonString() + "\n");
                n++;
                Log($"{t.Id} run {r}: {(g.Pass ? "PASS" : "FAIL")} conf {c?.Score:0.000} minword {c?.MinWordP:0.000} words {c?.Words.Count} ({res.Stats.DecodeTokS:0} tok/s)");
            }
        }
        // our own extra set: questions with exact answers (multiplying, weekdays, letter counts, sums), graded by code
        if (Environment.GetEnvironmentVariable("AIMONITOR_CONF_EXTRA") is { Length: > 0 } extra && File.Exists(extra))
        {
            var doc = JsonNode.Parse(await File.ReadAllTextAsync(extra, ct))!;
            foreach (var it in doc["items"]!.AsArray())
                for (int r = 1; r <= Math.Min(runsPerTask, 2); r++)
                {
                    var call = new ChatCall
                    {
                        Model = model, Messages = { ("system", set.SystemPrompt), ("user", it!["prompt"]!.ToString()) }, MaxTokens = 64,
                        Temperature = r == 1 ? 0 : 0.7, Seed = r == 1 ? 42 : 1000 + r, Thinking = false, TopLogprobs = 5, ContextTokens = 8192,
                    };
                    var res = await engine.ChatAsync(call, (_, _) => { }, ct);
                    var want = it["answer"]!.ToString();
                    bool pass = it["grade"]!.ToString() == "weekday"
                        ? res.Content.Contains(want, StringComparison.OrdinalIgnoreCase) && !new[] { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" }.Any(d => d != want && res.Content.Contains(d, StringComparison.OrdinalIgnoreCase))
                        : System.Text.RegularExpressions.Regex.Matches(res.Content.Replace(",", ""), @"-?\d+").LastOrDefault()?.Value == want;
                    var c = Confidence.Analyze(res.Tokens, res.Content);
                    var line = new JsonObject
                    {
                        ["task"] = it["id"]!.ToString(), ["cat"] = "extra-" + it["kind"], ["run"] = r, ["temperature"] = call.Temperature, ["pass"] = pass, ["reason"] = pass ? "right" : $"said {res.Content.Trim()}; right is {want}",
                        ["finish"] = res.Stats.Finish, ["tokens"] = res.Tokens.Count, ["decode_tok_s"] = res.Stats.DecodeTokS,
                        ["score"] = c?.Score, ["mean_p"] = c?.MeanP, ["min_word_p"] = c?.MinWordP, ["mean_spread"] = c?.MeanSpread,
                        ["words"] = c == null ? null : new JsonArray(c.Words.Select(w => (JsonNode)new JsonArray(Math.Round(w.P, 5), w.Kind ?? "", w.Text)).ToArray()),
                        ["answer"] = res.Content,
                    };
                    File.AppendAllText(Path.Combine(dir, "extra.jsonl"), line.ToJsonString() + "\n");
                    Log($"{it["id"]} run {r}: {(pass ? "PASS" : "FAIL")} conf {c?.Score:0.000} minword {c?.MinWordP:0.000} :: {res.Content.Trim()} (want {want})");
                }
        }
        Log($"done: {n} answers, {noProbs} without probabilities");
        return noProbs == n ? 2 : 0;
    }
}
