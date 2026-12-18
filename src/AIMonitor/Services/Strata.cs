using System.Net.Http;
using System.Text.Json;

namespace AIMonitor.Services;

/// <summary>One finished request as Strata records it (newest first in /metrics).</summary>
public sealed record StrataRequest(
    string Id, double Time, int PromptTokens, int Reused, int OutputTokens, double? FirstTokenS,
    double PromptMs, double DecodeMs, double? DecodeTokS, int DraftsOffered, int DraftsAccepted, string? Finish)
{
    /// <summary>Share of the experts the reply needed that were on the card (0–1; null = the engine didn't say).</summary>
    public double? HitRate { get; init; }
    /// <summary>Share of the routed experts read over PCIe instead (0–1).</summary>
    public double? PcieShare { get; init; }
    /// <summary>The engine's own count of generated tokens (the number in its log line).</summary>
    public int? EngineGenerated { get; init; }
    /// <summary>Tokens the engine actually had to read (the rest came from its cache).</summary>
    public int NewPromptTokens => Math.Max(0, PromptTokens - Reused);
    /// <summary>Prompt (reading) speed in tokens per second, for the tokens it really read.</summary>
    public double? PromptTokS => PromptMs > 0 && NewPromptTokens > 0 ? NewPromptTokens / (PromptMs / 1000.0) : null;
    /// <summary>Warm = most of the prompt came from the engine's cache.</summary>
    public bool Warm => PromptTokens > 0 && Reused >= PromptTokens / 2;
    public DateTime LocalTime => DateTimeOffset.FromUnixTimeMilliseconds((long)(Time * 1000)).LocalDateTime;
}

public sealed class StrataSnapshot
{
    public bool Up;                    // Strata answered
    public string State = "off";       // off | unloaded | idle | reading | generating | loading...
    public string? Phase;
    public int Queued;
    public int? PromptRead, PromptTotal, Generated, MaxTokens;
    public double? TokS, TokSMean, PrefillTokSMean;
    // engine
    public string Model = "", EngineVersion = "", Kv = "", Drafting = "";
    public int Context, KvResident, MtpMax;
    // hardware as Strata reads it (NVML)
    public double? GpuUtil, GpuTemp, GpuPower, GpuPowerLimit, CpuPct;
    public long GpuMemUsed, GpuMemTotal, RamUsed, RamTotal;
    public int? PcieGen, PcieWidth;
    public double? PcieRxMb;
    public string GpuName = "", CpuName = "";
    public List<StrataRequest> Requests = new();
    // under the hood (engine INFO facts in /metrics "engine"); null = not reported
    public int? ExpertSlots, ExpertsTotal, PoolWorkers, Spec, Lookup;
    public double? ExpertCacheMib, ArenaMib, VramFreeMib;
}

/// <summary>Reads Strata's own monitoring data (the same /metrics its Monitor tab uses). Read-only: only GETs.</summary>
public sealed class StrataClient : IDisposable
{
    public string BaseUrl { get; }
    readonly HttpClient _http;
    public StrataClient(string baseUrl = "http://127.0.0.1:8080/")
    {
        BaseUrl = baseUrl.TrimEnd('/') + "/";
        _http = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = TimeSpan.FromSeconds(4) };
    }

    public async Task<StrataSnapshot> ReadAsync(CancellationToken ct = default)
    {
        var s = new StrataSnapshot();
        try
        {
            using var resp = await _http.GetAsync("metrics", ct);
            if (!resp.IsSuccessStatusCode) return s;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            Parse(doc.RootElement, s);
            s.Up = true;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
        return s;
    }

    static void Parse(JsonElement r, StrataSnapshot s)
    {
        if (r.TryGetProperty("engine", out var e))
        {
            s.Model = Str(e, "model") ?? "";
            s.EngineVersion = Str(e, "engine") ?? Str(e, "version") ?? "";
            s.Context = (int)(Num(e, "context") ?? Num(e, "max_context") ?? 0);
            s.Kv = Str(e, "kv") ?? "";
            s.KvResident = (int)(Num(e, "kv_resident") ?? 0);
            s.Drafting = Str(e, "drafting") ?? "";
            s.MtpMax = (int)(Num(e, "mtp_max") ?? 0);
            s.ExpertSlots = (int?)Num(e, "expert_slots"); s.ExpertsTotal = (int?)Num(e, "experts");
            s.ExpertCacheMib = Num(e, "expert_cache_mib"); s.ArenaMib = Num(e, "arena_mib"); s.VramFreeMib = Num(e, "vram_free_mib");
            s.PoolWorkers = (int?)Num(e, "pool_workers"); s.Spec = (int?)Num(e, "spec"); s.Lookup = (int?)Num(e, "lookup");
        }
        if (r.TryGetProperty("live", out var l))
        {
            s.State = Str(l, "state") ?? "idle";
            s.Phase = Str(l, "phase");
            s.Queued = (int)(Num(l, "queued") ?? 0);
            s.PromptRead = (int?)Num(l, "prompt_read");
            s.PromptTotal = (int?)Num(l, "prompt_total");
            s.Generated = (int?)Num(l, "generated");
            s.MaxTokens = (int?)Num(l, "max_tokens");
            s.TokS = Num(l, "tok_s");
            s.TokSMean = Num(l, "tok_s_mean");
            s.PrefillTokSMean = Num(l, "prefill_tok_s_mean");
        }
        if (r.TryGetProperty("hardware", out var h))
        {
            s.GpuUtil = Num(h, "gpu_util"); s.GpuTemp = Num(h, "gpu_temp"); s.GpuPower = Num(h, "gpu_power");
            s.GpuPowerLimit = Num(h, "gpu_power_limit"); s.CpuPct = Num(h, "cpu");
            s.GpuMemUsed = (long)(Num(h, "gpu_mem_used") ?? 0); s.GpuMemTotal = (long)(Num(h, "gpu_mem_total") ?? 0);
            s.RamUsed = (long)(Num(h, "ram_used") ?? 0); s.RamTotal = (long)(Num(h, "ram_total") ?? 0);
            s.PcieGen = (int?)Num(h, "gpu_pcie_gen"); s.PcieWidth = (int?)Num(h, "gpu_pcie_width"); s.PcieRxMb = Num(h, "gpu_pcie_rx_mb");
        }
        if (r.TryGetProperty("hardware_static", out var hs))
        {
            s.GpuName = Str(hs, "gpu_name") ?? ""; s.CpuName = Str(hs, "cpu_name") ?? "";
        }
        if (r.TryGetProperty("requests", out var reqs) && reqs.ValueKind == JsonValueKind.Array)
            foreach (var q in reqs.EnumerateArray())
                s.Requests.Add(new StrataRequest(
                    Str(q, "id") ?? "", Num(q, "time") ?? 0, (int)(Num(q, "prompt_tokens") ?? 0), (int)(Num(q, "reused") ?? 0),
                    (int)(Num(q, "output_tokens") ?? 0), Num(q, "first_engine_token_s"), Num(q, "prompt_ms") ?? 0,
                    Num(q, "decode_ms") ?? 0, Num(q, "decode_tok_s"), (int)(Num(q, "drafts_offered") ?? 0),
                    (int)(Num(q, "drafts_accepted") ?? 0), Str(q, "finish"))
                { HitRate = Num(q, "hit_rate"), PcieShare = Num(q, "pcie_share"), EngineGenerated = (int?)Num(q, "engine_generated") });
    }

    static string? Str(JsonElement e, string k) =>
        e.TryGetProperty(k, out var v) ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null } : null;

    static double? Num(JsonElement e, string k)
    {
        if (!e.TryGetProperty(k, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d)) return d;
        return null;
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>What Strata was launched with (for the model panel and benchmark receipts). Read from its launch file.</summary>
public sealed class StrataLaunch
{
    public string Preset = "", DisplayName = "", ShapeTitle = "", BaseModel = "", Effort = "", Thinking = "", ModelName = "";
    public List<string> Args = new();
    public List<string> ModelFiles = new();   // weights the engine loads (for hashing in receipts)
    public string? FilePath;

    public string Quant
    {
        get
        {
            var b = BaseModel.ToUpperInvariant();
            foreach (var q in new[] { "IQ1_M", "IQ2_XXS", "IQ2_XS", "IQ2_S", "IQ3_XXS", "IQ3_S", "IQ4_XS", "Q4_K_M", "Q4_K", "Q5_K", "Q6_K", "Q8_0", "MXFP4" })
                if (b.Contains(q)) return q;
            return BaseModel;
        }
    }

    static string LaunchDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Strata", "launch");

    /// <summary>The launch file of the preset serving this model name (newest if several).</summary>
    public static StrataLaunch? FindFor(string modelName)
    {
        if (!Directory.Exists(LaunchDir)) return null;
        foreach (var f in new DirectoryInfo(LaunchDir).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            if (f.Name.EndsWith(".choices.json", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f.FullName));
                if (doc.RootElement.TryGetProperty("model_name", out var m) && m.GetString() == modelName)
                    return Load(Path.GetFileNameWithoutExtension(f.Name));
            }
            catch { }
        }
        return null;
    }

    public static StrataLaunch? Load(string preset)
    {
        var path = Path.Combine(LaunchDir, preset + ".json");
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            var l = new StrataLaunch { Preset = preset, FilePath = path };
            string S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            l.DisplayName = S("display_name"); l.ShapeTitle = S("shape_title"); l.BaseModel = S("base_model"); l.ModelName = S("model_name");
            l.Effort = S("effort"); l.Thinking = S("thinking");
            if (r.TryGetProperty("args", out var a))
                foreach (var x in a.EnumerateArray()) l.Args.Add(x.GetString() ?? "");
            // the files after these flags are the model weights; --mtp is a folder of files
            var fileFlags = new HashSet<string> { "--native", "--ple-gguf", "--expert-profile", "--native-dense-gguf" };
            for (int i = 0; i + 1 < l.Args.Count; i++)
            {
                if (fileFlags.Contains(l.Args[i]) && File.Exists(l.Args[i + 1]) && !l.ModelFiles.Contains(l.Args[i + 1]))
                    l.ModelFiles.Add(l.Args[i + 1]);
                if (l.Args[i] == "--mtp" && Directory.Exists(l.Args[i + 1]))
                    l.ModelFiles.AddRange(Directory.GetFiles(l.Args[i + 1]).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            }
            return l;
        }
        catch { return null; }
    }
}
