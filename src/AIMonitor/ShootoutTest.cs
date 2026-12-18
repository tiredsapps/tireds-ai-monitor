using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using AIMonitor.Services;
using AIMonitor.Services.Shootout;

namespace AIMonitor;

/// <summary>Scripted Shootout tests (--shootout-test=DIR --shootout-plan=FILE, test profile only). The plan file says what to
/// tick, how to answer each card, and what to do after: cancel partway, share, use a setup, keep a download, clean up.</summary>
public partial class MainWindow
{
    public string? ShootoutTestDir { get; set; }
    public string? ShootoutPlanFile { get; set; }
    readonly StringBuilder _soLog = new();

    void SoLog(string s)
    {
        _soLog.AppendLine($"{DateTime.Now:HH:mm:ss}  {s}");
        try { File.WriteAllText(Path.Combine(ShootoutTestDir!, "shootout-test.txt"), _soLog.ToString()); } catch { }
    }

    async Task RunShootoutTestAsync()
    {
        Directory.CreateDirectory(ShootoutTestDir!);
        var plan = JsonNode.Parse(File.ReadAllText(ShootoutPlanFile!))!.AsObject();
        string P(string k) => plan[k]?.ToString() ?? "";
        List<string> L(string k) => (plan[k] as JsonArray)?.Select(x => x!.ToString()).ToList() ?? new();
        SoLog($"shootout test start · profile {Profile.Dir} · data {Paths.Data} · plan {Path.GetFileName(ShootoutPlanFile)}");
        try
        {
            foreach (var a in L("answers")) ShootoutTestAnswers.Enqueue(a);
            WebTestDir = ShootoutTestDir;          // card screenshots go here
            await ShowShootoutAsync();
            for (int i = 0; i < 600 && _soPlan == null; i++) await Task.Delay(200);
            await Task.Delay(800);
            SoLog("engines found: " + string.Join(" | ", _soEngineList.Select(e => e.Label + " = " + e.Id)));
            SoLog("models found: " + string.Join(" | ", _soModelList.Select(m => $"{m.Name} [{m.Format}] = {m.Id}{(m.Problem != null ? " (" + m.Problem + ")" : "")}")));

            // tick what the plan says (by a piece of the id or the name)
            foreach (var t in _soPick.Values) if (t.IsEnabled && t is not System.Windows.Controls.RadioButton) t.IsChecked = false;
            void Tick(string prefix, IEnumerable<string> wants)
            {
                foreach (var w in wants)
                {
                    var hit = _soPick.Where(kv => kv.Key.StartsWith(prefix) && kv.Value.IsEnabled && (kv.Key.Contains(w, StringComparison.OrdinalIgnoreCase)
                        || ((kv.Value.Content as System.Windows.Controls.StackPanel)?.Children[0] as System.Windows.Controls.TextBlock)?.Text.Contains(w, StringComparison.OrdinalIgnoreCase) == true)).ToList();
                    SoLog($"tick {prefix}{w}: {(hit.Count == 0 ? "NOT FOUND" : string.Join(", ", hit.Select(h => h.Key)))}");
                    foreach (var h in hit.Take(plan["tick_all"] != null ? 99 : 1)) h.Value.IsChecked = true;
                }
            }
            Tick("m:", L("models")); Tick("e:", L("engines"));
            foreach (var c in L("contexts")) if (_soPick.TryGetValue("c:" + c, out var cb)) cb.IsChecked = true;
            if (!plan.ContainsKey("writing") || plan["writing"]!.GetValue<bool>()) _soPick["t:write"].IsChecked = true;
            if (!plan.ContainsKey("reading") || plan["reading"]!.GetValue<bool>()) _soPick["t:read"].IsChecked = true;
            _soPick["q:" + (P("quality") is { Length: > 0 } q ? q : "quick")].IsChecked = true;
            UpdatePlan();
            await Task.Delay(500);
            SoLog("plan: " + _soPlanHead.Text);
            SoLog("plan details: " + string.Join(" / ", _soPlan.Children.OfType<System.Windows.Controls.TextBlock>().Select(t => t.Text)));
            await SoShotAsync(ShootoutTestDir!, "1-setup");

            // extra contexts (a number of tokens, e.g. one too big for memory): added to the saved choices directly
            var extraCtx = L("extra_contexts");
            var onlyRows = L("only_rows");

            ShootoutRun? run = null;
            if (P("open") is { Length: > 0 } open)
            {   // screenshots of a saved Shootout (no run)
                run = ShootoutRun.All().FirstOrDefault(r => r.Id == open || open == "last" && r.Rows.Any(x => x.Quality != null));
                _soCompare = P("compare") is { Length: > 0 } cmp ? ShootoutRun.All().FirstOrDefault(r => r.Id != run?.Id && r.Rows.Any(x => x.Status == "done") && (cmp == "any" || r.Id == cmp))?.Id : null;
            }
            else if (P("resume") is { Length: > 0 } res)
            {
                var id = res == "last" ? ShootoutRun.All().FirstOrDefault(r => r.CanResume)?.Id : res;
                SoLog($"resume {id}");
                var t = ResumeShootoutAsync(id!);
                await WatchAsync(plan);
                await t;
                run = ShootoutRun.Load(id!);
            }
            else if (_soStart.IsEnabled || extraCtx.Count > 0)
            {
                if (extraCtx.Count > 0 || onlyRows.Count > 0)
                {   // the setup screen offers the four sizes; a test can force others and pick rows
                    _soStartHook = (s, rows) =>
                    {
                        foreach (var x in extraCtx) if (!s.Contexts.Contains(x)) s.Contexts.Add(x);
                        var (e, m) = (CurrentChoicesForTest.engines, CurrentChoicesForTest.models);
                        var (r2, sk) = ShootoutRunner.Plan(s, e, m, _gpu);
                        if (onlyRows.Count > 0) r2 = r2.Where(r => onlyRows.Any(o => o.Split('|').All(part => r.Key.Contains(part, StringComparison.OrdinalIgnoreCase) || r.ContextLabel.Contains(part, StringComparison.OrdinalIgnoreCase)))).ToList();
                        return (r2, sk);
                    };
                }
                var t = StartShootoutAsync();
                await WatchAsync(plan);
                await t;
                run = ShootoutRun.All().FirstOrDefault();
            }
            else SoLog("START is disabled: " + _soPlanHead.Text);

            if (run != null)
            {
                SoLog($"run {run.Id}: {run.Status}, {run.Rows.Count} rows, {run.Seconds:0} s");
                foreach (var r in run.Rows)
                    SoLog($"  ROW {r.ModelName} | {r.EngineName} {r.EngineVersion} | {r.ContextLabel} | {r.Status} {r.Label} | write {r.Write} ({string.Join(",", r.WriteRuns)}) | read {r.Read} ({string.Join(",", r.ReadRuns)}) | prompt {r.PromptTokens} | q {r.Quality} {r.QualityNote} | load {r.LoadSeconds} {r.StartKind} | gpu {r.GpuTempMax}C {r.VramUsedGb}GB ram-min {r.RamFreeMinGb} | {r.Detail}");
                foreach (var s in run.Skipped) SoLog("  SKIPPED " + s);
                foreach (var n in run.Notes) SoLog("  NOTE " + n);
                foreach (var p in Picks.Of(run)) SoLog($"  PICK {p.Title}: {p.Why}");
                SoLog("tracked engine processes still alive: " + string.Join(", ", Launcher.AliveTracked().Select(x => x.ToString())));
                ShowSoResults(run);
                await Task.Delay(800);
                await SoShotAsync(ShootoutTestDir!, "2-results");
                foreach (var chart in new[] { "read", "quality" }) { _soChart = chart; ShowSoResults(run); await Task.Delay(400); await SoShotAsync(ShootoutTestDir!, "2-results-" + chart); }
                _soChart = "write"; ShowSoResults(run);
            }

            foreach (var step in L("after"))
            {
                SoLog("after: " + step);
                if (run == null) break;
                if (step == "share")
                {
                    var bmp = ShootoutShare.Render(run);
                    var path = ShootoutShare.Save(bmp, run);
                    File.Copy(path, Path.Combine(ShootoutTestDir!, "3-share.png"), true);
                    File.WriteAllLines(Path.Combine(ShootoutTestDir!, "3-share-texts.txt"), ShootoutShare.Texts(run));
                    SoLog("share image: " + path);
                }
                else if (step.StartsWith("use:"))
                {   // use:<pick title>:<answer>
                    var parts = step.Split(':');
                    var row = Picks.Of(run).First(p => p.Title == parts[1]).Row;
                    if (row == null) { SoLog("no row for that pick: skipped"); continue; }
                    var before = File.ReadAllText(Path.Combine(Profile.Dir, "settings.json"));
                    ShootoutTestAnswers.Enqueue(parts[2]);
                    await UseSetupAsync(row);
                    var after = File.ReadAllText(Path.Combine(Profile.Dir, "settings.json"));
                    SoLog($"use {parts[1]} answered {parts[2]}: settings changed = {before != after}; engine {Profile.S.EngineKind} {Profile.S.BaseUrl} model '{Profile.S.Model}' start: {Profile.S.StartCommand}");
                }
                else if (step.StartsWith("keep:"))
                {
                    var id = step[5..];
                    foreach (var x in run.Rows.Where(x => x.CatalogId == id)) x.Keep = true;
                    run.Save(); ShowSoResults(run); await Task.Delay(400);
                    await SoShotAsync(ShootoutTestDir!, "4-keep-ticked");
                }
                else if (step.StartsWith("cleanup:"))
                {
                    var rest = ShootoutTestAnswers.Where(x => !x.StartsWith("CLEAN UP") && !x.StartsWith("DOWNLOADED TEST FILES")).ToList();
                    ShootoutTestAnswers.Clear(); foreach (var x in rest) ShootoutTestAnswers.Enqueue(x);
                    ShootoutTestAnswers.Enqueue(step[8..]);
                    await AskCleanupAsync(run);
                    SoLog("after clean-up: manifest " + Downloads.Manifest().Count + " entries; status: " + _soStatus.Text);
                }
                else if (step == "history") { ShowSoHistory(); await Task.Delay(400); await SoShotAsync(ShootoutTestDir!, "5-history"); }
                else if (step == "setup") { await LoadSetupAsync(); await Task.Delay(600); await SoShotAsync(ShootoutTestDir!, "6-setup-after"); }
            }
            SoLog("cards shown:\n" + string.Join("\n----\n", ShootoutCardLog));
        }
        catch (Exception ex) { SoLog("TEST ERROR: " + ex); }
        SoLog("shootout test end");
        if (plan["stay_open"] == null) { await Task.Delay(500); Close(); }
    }

    Func<ShootoutSettings, List<ComboRow>, (List<ComboRow>, List<string>)>? _soStartHook;
    (List<EngineInstall> engines, List<ModelItem> models) CurrentChoicesForTest { get { var c = Choices(); return (c.engines, c.models); } }

    /// <summary>While the run goes: log progress; cancel after N finished rows, or kill this app mid-combo (the crash test).</summary>
    async Task WatchAsync(JsonObject plan)
    {
        int cancelAfter = plan["cancel_after_rows"]?.GetValue<int>() ?? -1, crashAfter = plan["crash_after_rows"]?.GetValue<int>() ?? -1;
        string last = "";
        for (int i = 0; i < 20; i++) { if (_soRunner != null) break; await Task.Delay(500); }
        int shots = 0;
        while (_soRunner != null)
        {
            var run = _soRunner.Run;
            var text = _soStatus.Text + " || " + _soDl.Text;
            if (text != last) { SoLog("status: " + text); last = text; }
            int finished = run.Rows.Count(r => r.Status is "done" or "failed");
            if (shots == 0 && text.Contains("speed run")) { shots++; await SoShotAsync(ShootoutTestDir!, "1b-running"); }
            if (cancelAfter >= 0 && finished >= cancelAfter && _soCts != null && !_soCts.IsCancellationRequested
                && (plan["cancel_when"] is not { } w || _soStatus.Text.Contains(w.ToString())))
            {
                SoLog($"CANCEL after {finished} rows (status: {_soStatus.Text})");
                await SoShotAsync(ShootoutTestDir!, "cancel-before");
                CancelShootout();
            }
            if (crashAfter >= 0 && finished >= crashAfter && Launcher.AliveTracked().Count > 0 && _soStatus.Text.Contains(plan["crash_when"]?.ToString() ?? "speed run"))
            {
                SoLog($"CRASH: ending Tired's AI Monitor now, engines alive: {string.Join(", ", Launcher.AliveTracked())}");
                Environment.Exit(9);
            }
            await Task.Delay(1000);
        }
    }
}
