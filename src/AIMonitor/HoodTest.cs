using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using AIMonitor.Services;
using AIMonitor.Services.Engines;

namespace AIMonitor;

/// <summary>Test run for UNDER THE HOOD (--hood-test=DIR, with a test --profile): sends real chat replies, compares the
/// dials with the engine's own record (/metrics) and its log for the same reply, checks hidden dials, the VRAM warning
/// (a test value), the stats-format check after a pretend update, and garbage handling. Writes hood-test.txt and
/// screenshots to DIR, then closes (unless --hood-stay).</summary>
public partial class MainWindow
{
    public string? HoodTestDir { get; set; }
    public bool HoodStay { get; set; }

    async Task RunHoodTestAsync()
    {
        var dir = HoodTestDir!;
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();
        void Log(string s) { log.AppendLine($"{DateTime.Now:HH:mm:ss} {s}"); File.WriteAllText(Path.Combine(dir, "hood-test.txt"), log.ToString()); }
        string Verdict(bool ok) => ok ? "PASS" : "FAIL";
        try
        {
            Log($"engine {_engine?.Kind} at {_engine?.BaseUrl}");
            for (int i = 0; i < 300 && !(_live.Up && _model.Length > 0); i++) await Task.Delay(1000);
            Log($"up={_live.Up} version={_live.Version} model={_live.Model}");
            ShowHood(); await Task.Delay(2500);
            await SoShotAsync(dir, "1-hood-before-reply");

            // real replies through the chat (as a person would)
            ShowView(chat: true);
            var asks = new[] { "Name three rivers in Europe and one fact about each.", "Write four short lines about a lighthouse at night.", "Explain in five sentences why the sky is blue." };
            foreach (var q in asks)
            {
                Input.Text = q;
                await SendAsync();
                for (int i = 0; i < 240 && (_sending || _appStreaming); i++) await Task.Delay(500);
                await Task.Delay(2500);
            }
            ShowHood(); await Task.Delay(3000);
            RenderHood();
            await SoShotAsync(dir, "2-hood-after-replies");

            var real = RealReplies();
            var last = real.FirstOrDefault();
            Log($"real replies seen: {real.Count}");
            if (last != null)
                Log($"hood last reply: id={last.Id} prompt={last.PromptTokens} cached={last.CachedTokens} out={last.OutputTokens} decode={last.DecodeTokS:0.0} read={last.PromptTokS:0.0} expertHit={(last.ExpertHit is double h ? (100 * h).ToString("0.0") : "-")} drafts={last.DraftsAccepted}/{last.DraftsOffered} kvHit={(last.KvHit is double k ? (100 * k).ToString("0.00") : "-")}");
            Log($"dials shown: expert={_hcExpert.Visibility} mtp={_hcMtp.Visibility} kv={_hcKv.Visibility} none-card={_hcNone.Visibility}");
            var ins = _live.Insight;
            Log($"insight: experts {ins.ExpertSlots}/{ins.ExpertsTotal} cache={ins.ExpertCacheMib} arena={ins.ArenaMib} ple={ins.PleMib} kv {ins.KvCellsVram}/{ins.KvCellsTotal} kvRam={ins.KvRamMib} draft={ins.DraftHeadMib} freeAtLoad={ins.VramFreeAtLoadMib} workers={ins.CpuWorkers} cuda={ins.Cuda} preset={ins.Preset} placement={ins.ModelVramBytes}/{ins.ModelBytes}");

            // test 1 (engines with a record): the same reply in the engine's own /metrics and log
            if (_engine is StrataEngine && last != null)
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                using var d = JsonDocument.Parse(await http.GetStringAsync(_engine.BaseUrl + "metrics"));
                var rec = d.RootElement.GetProperty("requests").EnumerateArray().FirstOrDefault(r => r.GetProperty("id").GetString() == last.Id);
                if (rec.ValueKind == JsonValueKind.Object)
                {
                    double? hr = rec.TryGetProperty("hit_rate", out var hv) && hv.ValueKind == JsonValueKind.Number ? hv.GetDouble() : null;
                    int da = rec.GetProperty("drafts_accepted").GetInt32(), dof = rec.GetProperty("drafts_offered").GetInt32();
                    double dec = rec.GetProperty("decode_tok_s").GetDouble();
                    Log($"strata /metrics same reply: hit_rate={hr} drafts {da}/{dof} decode_tok_s={dec}");
                    bool ok = hr != null && Math.Abs(hr.Value - (last.ExpertHit ?? -1)) < 0.0005 && da == last.DraftsAccepted && dof == last.DraftsOffered && Math.Abs(dec - (last.DecodeTokS ?? -1)) < 0.05;
                    Log($"TEST 1a (expert hit, MTP and decode match Strata's /metrics for the same reply): {Verdict(ok)}");
                }
                else Log("TEST 1a: FAIL (the reply wasn't in Strata's /metrics)");
                var lp = StrataLog.PathFor(ins.Preset ?? "");
                var tail = ReadTail(lp, 400_000).Split('\n').Select(l => l.TrimEnd('\r')).ToList();
                int at = tail.FindLastIndex(l => l.Contains($"strata serve: prompt {last.PromptTokens} tokens = {last.CachedTokens} reused") && l.Contains($", {last.OutputTokens} generated"));
                if (at >= 0)
                {
                    var lines = tail.Skip(at).Take(4).ToList();
                    foreach (var l in lines) Log("  engine log: " + l);
                    var kvLine = lines.FirstOrDefault(l => l.Contains("KV streaming:"));
                    var hitLine = lines.FirstOrDefault(l => l.Contains("decode expert cache hit rate:"));
                    bool kvOk = kvLine != null && last.KvHit is double kh && kvLine.Contains($"KV streaming: {100 * kh:0.00}%");
                    bool hitOk = hitLine != null && last.ExpertHit is double eh && hitLine.Contains($"hit rate: {100 * eh:0.0}%");
                    bool draftOk = lines[0].Contains($"drafts accepted {last.DraftsAccepted} of {last.DraftsOffered}");
                    Log($"TEST 1b (KV hit, expert hit and MTP match Strata's engine log for the same reply): {Verdict(kvOk && hitOk && draftOk)} (kv {kvOk}, hit {hitOk}, drafts {draftOk})");
                }
                else Log("TEST 1b: FAIL (the reply's line wasn't found in the engine log)");
                // where the model lives, against the engine's own start-up lines
                var f = StrataLog.Parse(ReadTail(lp, 8_000_000));
                Log($"engine log start-up: PLE {f.PleGib} GiB locked={f.PleLocked} · KV {f.KvCellsVram}/{f.KvCellsTotal} cells, {f.KvRamGib} GiB RAM · draft {f.DraftHeadMib} MiB · cuda {f.Cuda}");
                bool flowOk = ins.PleMib is double p && f.PleGib is double pg && Math.Abs(p - pg * 1024) < 1 && ins.KvCellsVram == f.KvCellsVram && ins.Cuda == f.Cuda && ins.ExpertSlots > 0;
                Log($"TEST 1c (where-the-model-lives panel matches the engine's /metrics and start-up log): {Verdict(flowOk)}");
            }

            // test 2: an engine that doesn't report expert hits: no dial, no fake zero
            if (_engine is OllamaEngine or LlamaCppEngine)
            {
                bool hidden = _hcExpert.Visibility != Visibility.Visible && _hcKv.Visibility != Visibility.Visible;
                bool noFake = !RealReplies().Any(r => r.ExpertHit != null || r.KvHit != null);
                Log($"TEST 2 ({_engine.Kind}: expert-hit and KV dials hidden, no value invented): {Verdict(hidden && noFake)} (none-card text: \"{_hNone.Text}\")");
            }

            // test 3: VRAM headroom warning (a controlled test value)
            VramFreeOverrideMib = 400; RenderHood(); Render();
            await Task.Delay(400);
            await SoShotAsync(dir, "3-hood-vram-low");
            bool amberHood = _hVramBig.Foreground is System.Windows.Media.SolidColorBrush b1 && b1.Color == (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FFB347");
            ShowView(chat: false); Render(); await Task.Delay(400);
            await SoShotAsync(dir, "4-dashboard-vram-low");
            bool pill = WarnPill.Visibility == Visibility.Visible && WarnText.Text.StartsWith("LOW VRAM");
            Log($"VRAM 400 MB (test value): hood text \"{_hVramBig.Text}\" amber={amberHood} · dashboard pill \"{WarnText.Text}\" visible={pill}");
            VramFreeOverrideMib = 700; Render(); await Task.Delay(300);
            bool clears = !(WarnPill.Visibility == Visibility.Visible && WarnText.Text.StartsWith("LOW VRAM"));
            VramFreeOverrideMib = null; Render();
            Log($"TEST 3 (VRAM warning amber under 0.5 GB, gone at 0.7 GB): {Verdict(amberHood && pill && clears)}");

            // test 4b: stats-format check after a pretend update, and garbage values
            var fmt = new StatsFormat();
            fmt.Check("Strata", "0.1.79", new[] { "expert_hit", "mtp", "kv_hit", "expert_slots" }, true);
            var notes = fmt.Check("Strata", "0.1.80", new[] { "mtp", "kv_hit", "expert_slots" }, true);
            Log("pretend update notes: " + string.Join(" | ", notes));
            var garbled = StrataLog.Parse("[strata] 2026-12-16 engine started: X:\\none\\strata.exe\nstrata serve: prompt 10 tokens = 0 reused + 10 read in 5 ms (2000 tok/s), 20 generated in 9 ms (2222 tok/s), drafts accepted 3 of 4\nstrata serve: decode expert cache hit rate: 140.0% (1 hits / 1 lookups)\nstrata serve: KV streaming: NaN% of 1 block reads hit VRAM\nstrata serve: expert cash hit ratio = 0.97\n");
            bool garbageHidden = garbled.Replies.Count == 1 && garbled.Replies[0].ExpertHit == null && garbled.Replies[0].KvHit == null;
            Log($"TEST 4b (a renamed or dropped stat is named in a note and hidden; odd values are not shown): {Verdict(notes.Count == 1 && notes[0].Contains("expert hit") && garbageHidden && Sane.Frac(1.7) == null)}");
            ShowHood(); await Task.Delay(300); await SoShotAsync(dir, "5-hood-final");
        }
        catch (Exception ex) { Log("ERROR " + ex); }
        Log("done");
        if (!HoodStay) Dispatcher.Invoke(Close);
    }

    static string ReadTail(string path, long bytes)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > bytes) fs.Seek(-bytes, SeekOrigin.End);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            return sr.ReadToEnd();
        }
        catch { return ""; }
    }
}
