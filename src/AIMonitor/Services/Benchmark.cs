using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIMonitor.Services.Engines;
using Microsoft.Win32;

namespace AIMonitor.Services;

public sealed record Spread(double Avg, double Min, double Max, double Sd)
{
    public static Spread Of(IReadOnlyList<double> xs)
    {
        if (xs.Count == 0) return new Spread(0, 0, 0, 0);
        var avg = xs.Average();
        var sd = xs.Count > 1 ? Math.Sqrt(xs.Sum(x => (x - avg) * (x - avg)) / (xs.Count - 1)) : 0;
        return new Spread(avg, xs.Min(), xs.Max(), sd);
    }
}

/// <summary>Result for one prompt size and one kind (cold = nothing cached, warm = same prompt again, from cache).</summary>
public sealed record BenchStat(string Size, string Kind, int N, Spread Write, Spread? Read, Spread Ttft, double ClientTtftAvg, int PromptTokens);

public sealed class BenchProgress
{
    public string Text = "";
    public double Fraction;
}

/// <summary>Runs the fixed benchmark against whatever engine is connected. It only sends ordinary chat requests (thinking
/// off where the engine allows, fixed answer length); it never changes any engine setting. Sizes the model can't hold
/// are skipped (and the receipt says so). Quick mode: 500 and 20K tokens, one cold and one warm run each.</summary>
public sealed class BenchmarkRunner
{
    public static readonly string[] Sizes = { "short", "medium", "long", "verylong" };
    public static readonly Dictionary<string, string> SizeLabel = new()
    { ["short"] = "500", ["medium"] = "20K", ["long"] = "50K", ["verylong"] = "100K" };
    public const int AnswerTokens = 256;
    public const double Temperature = 0.7;

    readonly IEngine _engine;
    readonly string _model;
    readonly Store _store;
    readonly IGpuSource? _gpu;
    readonly object _gpuLock;
    readonly bool _quick;
    readonly string _mode;   // speed | quality | both
    readonly int? _runs;     // runs per size when set (the Strata update check: quick sizes, 3 runs each)
    public int RunsPerSize => _runs ?? (_quick ? 1 : 3);
    bool Speed => _mode != "quality";
    bool Quality => _mode != "speed";

    public BenchmarkRunner(IEngine engine, string model, Store store, IGpuSource? gpu, object gpuLock, bool quick = false, string mode = "speed", int? runsPerSize = null)
    { _engine = engine; _model = model; _store = store; _gpu = gpu; _gpuLock = gpuLock; _quick = quick; _mode = mode; _runs = runsPerSize; }

    public event Action<BenchProgress>? Progress;
    void Say(string t, double f) => Progress?.Invoke(new BenchProgress { Text = t, Fraction = f });

    sealed record Sample(string Size, string Kind, int Run, RequestStats S);

    public async Task<(long RunId, List<BenchStat> Stats, JsonObject Receipt)> RunAsync(CancellationToken ct)
    {
        Say("Checking the AI engine…", 0);
        var live = await _engine.ReadLiveAsync(_model, ct);
        if (!live.Up) throw new InvalidOperationException("The AI engine isn't answering. Start it, then try again.");
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(Paths.Prompts, "manifest.json")))!.AsObject();
        var sizes = !Speed ? Array.Empty<string>() : _quick ? new[] { "short", "medium" } : Sizes;
        var prompts = sizes.ToDictionary(s => s, s => File.ReadAllText(Path.Combine(Paths.Prompts, s + ".txt"), Encoding.UTF8));

        // which sizes fit this model? (prompt tokens differ a little between tokenizers: allow 25% more, plus the answer)
        var ctxLimit = await _engine.ContextLimitAsync(_model, ct);
        var skipped = new JsonObject();
        var run = new List<string>();
        foreach (var s in sizes)
        {
            int need = (int)(manifest["prompts"]![s]!["tokens"]!.GetValue<int>() * 1.25) + AnswerTokens + 256;
            if (ctxLimit is int lim && need > lim) skipped[s] = $"needs about {need:N0} tokens of context; the model allows {lim:N0}";
            else run.Add(s);
        }

        var engineReceipt = await _engine.ReceiptAsync(_model, ct);
        var receipt = new JsonObject
        {
            ["app"] = "Tired's AI Monitor " + typeof(BenchmarkRunner).Assembly.GetName().Version?.ToString(3),
            ["date"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"),
            ["quick"] = _quick,
            ["mode"] = _mode,
            ["method"] = new JsonObject
            {
                ["runs_per_size"] = RunsPerSize,
                ["kinds"] = "cold = a unique first line so nothing is cached; warm = the same prompt sent again right after (served from the engine's cache, if it has one)",
                ["answer_tokens"] = AnswerTokens, ["temperature"] = Temperature, ["thinking"] = "off where the engine allows",
                ["sizes_run"] = new JsonArray(run.Select(x => (JsonNode?)JsonValue.Create(SizeLabel[x])).ToArray()),
                ["sizes_skipped"] = skipped,
                ["prompts"] = manifest.DeepClone(),
                ["sources"] = "each number in 'runs' says whether the engine reported it (engine) or the app measured it from the stream (app)",
            },
            ["engine"] = engineReceipt,
            ["hardware"] = Hardware(),
        };

        // model files + hashes, where the engine tells us which local files it loaded (cached after the first time)
        var files = new JsonArray();
        var paths = new List<string>();
        if (engineReceipt["model_file_paths"] is JsonArray fp) paths.AddRange(fp.Select(x => x?.ToString() ?? "").Where(File.Exists));
        if (engineReceipt["model_file"]?.ToString() is { } mf && File.Exists(mf)) paths.Add(mf);
        long total = paths.Sum(f => new FileInfo(f).Length), done = 0;
        foreach (var f in paths)
        {
            var size = new FileInfo(f).Length;
            var hash = _store.HashFile(f, t => Say(t + " (first time only)", 0.02 + 0.06 * (done + 1.0) / Math.Max(1, total)), ct);
            done += size;
            files.Add(new JsonObject { ["file"] = Path.GetFileName(f), ["bytes"] = size, ["sha256"] = hash });
        }
        if (files.Count > 0) engineReceipt["model_files"] = files;
        engineReceipt.Remove("model_file_paths");

        var runId = _store.StartRun(receipt.ToJsonString());
        var samples = new List<Sample>();
        var telemetry = new List<(double? core, double? util, double? clk, double? memclk, double? pw, double? fan)>();
        using var telCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var telTask = Task.Run(async () =>
        {
            while (!telCts.IsCancellationRequested)
            {
                if (_gpu != null)
                {
                    lock (_gpuLock) _gpu.Update();
                    lock (telemetry) telemetry.Add((_gpu.CoreTemp, _gpu.Util, _gpu.CoreClock, _gpu.MemClock, _gpu.Power, _gpu.FanPct));
                }
                try { await Task.Delay(1000, telCts.Token); } catch { break; }
            }
        });

        string status = "failed";
        try
        {
            var loaded = live.State != "unloaded";
            Say(loaded ? "Warm-up request (not counted)…" : "Loading the model (timed, not counted)…", 0.09);
            var sw = Stopwatch.StartNew();
            var warm = await SendAsync("Reply with the single word: ready.", 8, 0, 2048, ct);
            if (warm.Error != null) throw new InvalidOperationException(warm.Error);
            receipt["model_load_s"] = loaded ? null : Math.Round(sw.Elapsed.TotalSeconds, 1);

            // progress: speed first, then quality (about a third of a Both run)
            double qStart = Speed && Quality ? 0.62 : Speed ? 1 : 0.1;
            int step = 0, steps = Math.Max(1, run.Count * RunsPerSize * 2);
            var tag = DateTime.Now.ToString("yyyyMMddHHmmss");
            foreach (var size in run)
            {
                int ctxNeed = (int)(manifest["prompts"]![size]!["tokens"]!.GetValue<int>() * 1.25) + AnswerTokens + 256;
                for (int i = 1; i <= RunsPerSize; i++)
                {
                    var cold = $"[Tired's AI Monitor benchmark {tag}-{size}-{i}]\n" + prompts[size];
                    foreach (var kind in new[] { "cold", "warm" })
                    {
                        step++;
                        Say($"Speed · {SizeLabel[size]} tokens · {kind} run {i} of {RunsPerSize}", 0.1 + (qStart - 0.1) * (step - 1) / steps);
                        var r = await SendAsync(cold, AnswerTokens, i, ctxNeed, ct);
                        if (r.Error != null)
                        {
                            skipped[size] = "the engine refused it: " + (r.Error.Length > 200 ? r.Error[..200] : r.Error);
                            goto nextSize;
                        }
                        _store.AddRequest(r.Stats, benchmark: true);
                        samples.Add(new Sample(size, kind, i, r.Stats));
                    }
                }
                nextSize:;
            }
            if (Quality)
            {
                var q = await new QualityRunner(_engine, _model, _store).RunAsync((t, f) => Say(t, qStart + (1 - qStart) * f), ct);
                receipt["quality"] = q;
                if (q["status"]?.ToString() == "cancelled") throw new OperationCanceledException();
            }
            status = "done";
        }
        catch (OperationCanceledException) { status = "cancelled"; }
        finally
        {
            telCts.Cancel();
            try { await telTask; } catch { }
        }

        // stats
        var stats = new List<BenchStat>();
        foreach (var size in Sizes)
            foreach (var kind in new[] { "cold", "warm" })
            {
                var xs = samples.Where(s => s.Size == size && s.Kind == kind).ToList();
                if (xs.Count == 0) continue;
                var write = Spread.Of(xs.Where(s => s.S.DecodeTokS is > 0).Select(s => s.S.DecodeTokS!.Value).ToList());
                var reads = xs.Select(s => s.S.PromptTokS).Where(v => v is > 0).Select(v => v!.Value).ToList();
                var read = kind == "cold" && reads.Count > 0 ? Spread.Of(reads) : null;
                var ttft = Spread.Of(xs.Where(s => s.S.TtftS != null).Select(s => s.S.TtftS!.Value).ToList());
                var st = new BenchStat(size, kind, xs.Count, write, read, ttft, ttft.Avg, (int)xs.Average(s => s.S.PromptTokens ?? 0));
                stats.Add(st);
                _store.AddResult(runId, st);
            }

        var tel = new JsonObject();
        lock (telemetry)
        {
            JsonObject MinAvgMax(IEnumerable<double?> v)
            {
                var a = v.Where(x => x.HasValue).Select(x => x!.Value).ToList();
                return a.Count == 0 ? new JsonObject { ["reported"] = false }
                    : new JsonObject { ["min"] = Math.Round(a.Min(), 1), ["avg"] = Math.Round(a.Average(), 1), ["max"] = Math.Round(a.Max(), 1) };
            }
            tel["samples"] = telemetry.Count;
            tel["gpu_core_c"] = MinAvgMax(telemetry.Select(t => t.core));
            tel["gpu_util_pct"] = MinAvgMax(telemetry.Select(t => t.util));
            tel["gpu_core_clock_mhz"] = MinAvgMax(telemetry.Select(t => t.clk));
            tel["gpu_mem_clock_mhz"] = MinAvgMax(telemetry.Select(t => t.memclk));
            tel["gpu_power_w"] = MinAvgMax(telemetry.Select(t => t.pw));
            tel["gpu_fan_pct"] = MinAvgMax(telemetry.Select(t => t.fan));
            tel["source"] = _gpu == null ? "no graphics card read" : _gpu.SourceName + ", once a second";
        }
        receipt["gpu_during_run"] = tel;
        receipt["status"] = status;
        // the benchmark never asks for word probabilities (they slow writing): say so, and what the chat setting was
        receipt["confidence_meter"] = new JsonObject
        {
            ["chat_setting"] = Profile.S.ConfidenceOn ? "on" : "off", ["sensitivity"] = Profile.S.ConfidenceSensitivity,
            ["used_in_this_benchmark"] = false, ["note"] = "benchmark requests never ask for per-token probabilities, so speeds aren't affected by the confidence meter",
        };
        receipt["runs"] = new JsonArray(samples.Select(s => (JsonNode)new JsonObject
        {
            ["size"] = s.Size, ["kind"] = s.Kind, ["run"] = s.Run,
            ["prompt_tokens"] = s.S.PromptTokens, ["cached_tokens"] = s.S.CachedTokens, ["answer_tokens"] = s.S.OutputTokens, ["tokens_source"] = s.S.TokensSrc.Short(),
            ["writing_tok_s"] = R1(s.S.DecodeTokS), ["writing_source"] = s.S.DecodeSrc.Short(),
            ["reading_tok_s"] = R1(s.S.PromptTokS), ["reading_source"] = s.S.PromptSrc.Short(),
            ["first_token_s"] = R3(s.S.TtftS), ["first_token_source"] = s.S.TtftSrc.Short(),
            ["total_s"] = R3(s.S.TotalS), ["drafts_accepted"] = s.S.DraftsAccepted, ["drafts_offered"] = s.S.DraftsOffered,
        }).ToArray());
        receipt["results"] = new JsonArray(stats.Select(s => (JsonNode)new JsonObject
        {
            ["size"] = s.Size, ["kind"] = s.Kind, ["n"] = s.N, ["prompt_tokens"] = s.PromptTokens,
            ["writing_tok_s"] = SpreadJson(s.Write), ["reading_tok_s"] = s.Read == null ? null : SpreadJson(s.Read),
            ["first_token_s"] = SpreadJson(s.Ttft, 3),
        }).ToArray());
        var src = samples.Select(s => s.S).ToList();
        receipt["number_sources"] = new JsonObject
        {
            ["writing"] = Mix(src.Select(s => s.DecodeSrc)), ["reading"] = Mix(src.Select(s => s.PromptSrc)),
            ["first_token"] = Mix(src.Select(s => s.TtftSrc)), ["tokens"] = Mix(src.Select(s => s.TokensSrc)),
        };

        var json = receipt.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        _store.FinishRun(runId, status, json);
        Directory.CreateDirectory(Paths.Receipts);
        File.WriteAllText(Path.Combine(Paths.Receipts, $"bench-{runId:D4}-{DateTime.Now:yyyyMMdd-HHmmss}.json"), json);
        Say(status == "done" ? "Benchmark finished." : "Benchmark " + status + ".", 1);
        return (runId, stats, receipt);
    }

    static string Mix(IEnumerable<StatSource> xs)
    {
        var set = xs.Where(x => x != StatSource.None).Distinct().ToList();
        return set.Count == 0 ? "not available" : string.Join(" + ", set.Select(x => x.Label()));
    }

    JsonObject Hardware()
    {
        var h = new JsonObject
        {
            ["cpu"] = CpuName(), ["ram_gb"] = Math.Round(RamGb(), 1), ["os"] = Environment.OSVersion.VersionString,
        };
        if (_gpu != null)
        {
            h["gpu"] = _gpu.Name; h["gpu_vendor"] = _gpu.Vendor; h["driver"] = _gpu.Driver; h["gpu_source"] = _gpu.SourceName;
            h["vram_gb"] = _gpu.VramTotal is long v ? Math.Round(v / 1073741824.0, 1) : null;
            h["gpu_max_clock_mhz"] = _gpu.MaxCoreClock; h["gpu_power_limit_w"] = _gpu.PowerLimit;
        }
        else h["gpu"] = "none (CPU only)";
        return h;
    }

    static string CpuName()
    {
        try { return (Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "") as string ?? "").Trim(); }
        catch { return ""; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, a, b, c, d, e, f; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    static double RamGb() { var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() }; return GlobalMemoryStatusEx(ref m) ? m.ullTotalPhys / 1073741824.0 : 0; }

    static JsonObject SpreadJson(Spread s, int digits = 1) => new()
    { ["avg"] = Math.Round(s.Avg, digits), ["min"] = Math.Round(s.Min, digits), ["max"] = Math.Round(s.Max, digits), ["sd"] = Math.Round(s.Sd, digits) };
    static double? R1(double? v) => v.HasValue ? Math.Round(v.Value, 1) : null;
    static double? R3(double? v) => v.HasValue ? Math.Round(v.Value, 3) : null;

    Task<StreamResult> SendAsync(string prompt, int maxTokens, int seed, int ctxTokens, CancellationToken ct) =>
        _engine.ChatAsync(new ChatCall
        {
            Model = _model, Messages = { ("user", prompt) }, MaxTokens = maxTokens, Temperature = Temperature, TopP = 0.95, Seed = seed,
            Thinking = false, ContextTokens = ctxTokens,
        }, (_, _) => { }, ct);
}
