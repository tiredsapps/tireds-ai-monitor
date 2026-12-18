using System.Text;
using System.Text.Json.Nodes;

namespace AIMonitor.Services;

/// <summary>Developer check (--quality-verify=DIR --quality-selfcheck=FILE): grades known-good and known-bad answers for
/// every task, so a broken grader shows up before any model is tested. Writes report.txt and the built prompts to DIR.
/// Touches no profile, history or engine.</summary>
public static class QualityVerify
{
    public static int Run(string outDir, string selfcheckFile)
    {
        Directory.CreateDirectory(outDir);
        var set = QualityTaskSet.Load();
        var sc = JsonNode.Parse(File.ReadAllText(selfcheckFile))!.AsObject();
        var sb = new StringBuilder();
        int bad = 0, checks = 0;
        sb.AppendLine($"Task set {set.Version}: {set.Tasks.Count} tasks");
        foreach (var g in set.Tasks.GroupBy(t => t.Cat)) sb.AppendLine($"  {g.Key,-13} {g.Count()}");
        sb.AppendLine();
        foreach (var t in set.Tasks)
        {
            File.WriteAllText(Path.Combine(outDir, $"prompt-{t.Id}.txt"), t.Prompt);
            if (sc[t.Id] is not JsonObject cases) { sb.AppendLine($"!! {t.Id}: no self-check answers"); bad++; continue; }
            foreach (var (kind, want) in new[] { ("pass", true), ("fail", false) })
                foreach (var a in cases[kind]?.AsArray() ?? new JsonArray())
                {
                    checks++;
                    var g = Grader.Check(t, a!.ToString());
                    var ok = g.Pass == want;
                    if (!ok) bad++;
                    sb.AppendLine($"{(ok ? "ok" : "!!")} {t.Id,-14} {kind,-4} -> {(g.Pass ? "PASS" : "FAIL")}  {g.Reason}");
                }
        }
        foreach (var size in set.Tasks.Where(t => t.Size != null).GroupBy(t => t.Size))
        {
            var p = size.First().Prompt;
            sb.AppendLine($"needle {size.Key}: {p.Length:N0} chars (~{p.Length / 4.18:N0} tokens), context asked {size.First().ContextNeed:N0}");
        }
        sb.AppendLine($"\n{checks} checks, {bad} wrong");
        File.WriteAllText(Path.Combine(outDir, "report.txt"), sb.ToString());
        return bad == 0 ? 0 : 1;
    }
}
