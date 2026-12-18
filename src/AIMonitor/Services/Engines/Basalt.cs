using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIMonitor.Services.Engines;

// ============================== Basalt ==============================
/// <summary>Basalt (github.com/jesdga95/basalt, a Strata fork for NVIDIA Blackwell cards): OpenAI-compatible chat whose last
/// stream chunk carries llama.cpp-style "timings" (prompt and decode rates, draft counts), plus a JSON /metrics with live
/// state, its own record of every request from every client, per-card hardware readings and where the experts live
/// (VRAM, a second card, RAM). Every number from those is engine-reported. /health says "service": "basalt".</summary>
public sealed class BasaltEngine : OpenAiEngine
{
    HashSet<string> _before = new();
    public override string Kind => "Basalt";
    public override string DisplayName => "Basalt";
    public override EngineCaps Caps { get; } = new()
    { OtherClientsVisible = true, Queue = true, Drafting = true, PromptProgress = true, ThinkingToggle = true, RecentRequests = true };

    public BasaltEngine(string baseUrl, string apiKey = "") : base(baseUrl, apiKey) { }

    /// <summary>One snapshot of GET /metrics (JSON form), read defensively: a missing key leaves its field empty.</summary>
    public sealed class Snapshot
    {
        public bool Up;
        public string Model = "", Version = "", State = "off", Kv = "", Drafting = "";
        public int Context, Queued;
        public int? PromptTokens, Generated, ExpertsInVram, ExpertsTotal, MtpMax;
        public double? TokS;
        public double? GpuUtil, GpuTemp, GpuPower, GpuPowerLimit, CpuPct, PcieRxMb;
        public long GpuMemUsed, GpuMemTotal, RamUsed, RamTotal;
        public int? PcieGen, PcieWidth;
        public string GpuName = "", CpuName = "";
        public List<RequestStats> Requests = new();
        public JsonObject? Engine;     // the whole "engine" object, for the receipt
        // under the hood (null = not reported)
        public double? ArenaMib, ExpertCacheMib, VramFreeMib, VramExpertsB, VramKvB, VramOtherB;
        public int? PoolWorkers, Spec, Lookup;
    }

    public async Task<Snapshot> ReadMetricsAsync(CancellationToken ct)
    {
        var s = new Snapshot();
        using var d = await GetJsonAsync("metrics", ct);
        if (d == null) return s;
        var r = d.RootElement;
        s.Up = true;
        if (r.TryGetProperty("engine", out var e) && e.ValueKind == JsonValueKind.Object)
        {
            s.Model = Str(e, "model") ?? "";
            s.Version = Str(e, "version") ?? Str(e, "engine_version") ?? Str(e, "commit") ?? "";
            s.Context = (int)(Num(e, "max_context") ?? Num(e, "context") ?? 0);
            s.Kv = Str(e, "kv") ?? "";
            // Basalt names no drafter in /metrics: "spec" (verify window, 0 = off) and "mtp_max" say MTP drafting is on;
            // a pack's DFlash 2 block drafter shows as "dflash2" when present
            s.MtpMax = (int?)Num(e, "mtp_max");
            s.Drafting = Str(e, "drafter") ?? Str(e, "drafting")
                ?? (Num(e, "dflash2") is > 0 ? "dflash2" : Num(e, "spec") is > 1 && s.MtpMax is > 0 ? "mtp" : Num(e, "spec") is <= 1 ? "off" : "");
            s.ExpertsTotal = (int?)Num(e, "expert_total") ?? (int?)Num(e, "experts");
            s.ArenaMib = Num(e, "arena_mib"); s.ExpertCacheMib = Num(e, "expert_cache_mib"); s.VramFreeMib = Num(e, "vram_free_mib");
            s.PoolWorkers = (int?)Num(e, "pool_workers"); s.Spec = (int?)Num(e, "spec"); s.Lookup = (int?)Num(e, "lookup");
            try { s.Engine = JsonNode.Parse(e.GetRawText()) as JsonObject; } catch { }
        }
        if (r.TryGetProperty("live", out var l) && l.ValueKind == JsonValueKind.Object)
        {
            s.State = Str(l, "state") ?? "idle";
            s.Queued = (int)(Num(l, "queued") ?? 0);
            s.PromptTokens = (int?)Num(l, "prompt_tokens");
            s.Generated = (int?)Num(l, "generated");
            s.TokS = Num(l, "tok_s");
        }
        if (r.TryGetProperty("hardware", out var h) && h.ValueKind == JsonValueKind.Object)
        {
            s.CpuPct = Num(h, "cpu");
            s.RamUsed = (long)(Num(h, "ram_used") ?? 0); s.RamTotal = (long)(Num(h, "ram_total") ?? 0);
            if (h.TryGetProperty("gpus", out var gs) && gs.ValueKind == JsonValueKind.Array && gs.GetArrayLength() > 0)
            {
                var g = gs[0];
                s.GpuUtil = Num(g, "util") ?? Num(g, "gpu_util"); s.GpuTemp = Num(g, "temp") ?? Num(g, "gpu_temp");
                s.GpuPower = Num(g, "power") ?? Num(g, "gpu_power"); s.GpuPowerLimit = Num(g, "power_limit");
                s.GpuMemUsed = (long)(Num(g, "mem_used") ?? 0); s.GpuMemTotal = (long)(Num(g, "mem_total") ?? 0);
                s.PcieRxMb = Num(g, "pcie_rx_mb"); s.GpuName = Str(g, "name") ?? "";
                s.PcieGen = (int?)Num(g, "pcie_gen"); s.PcieWidth = (int?)Num(g, "pcie_width");
                s.ExpertsInVram = (int?)Num(g, "expert_slots");
                if (g.TryGetProperty("vram_parts", out var vp) && vp.ValueKind == JsonValueKind.Object)
                { s.VramExpertsB = Num(vp, "experts"); s.VramKvB = Num(vp, "kv"); s.VramOtherB = Num(vp, "other"); }
            }
        }
        if (r.TryGetProperty("hardware_static", out var hs) && hs.ValueKind == JsonValueKind.Object)
        {
            s.CpuName = Str(hs, "cpu_name") ?? Str(hs, "cpu") ?? "";
            if (s.GpuName.Length == 0 && hs.TryGetProperty("gpus", out var sg) && sg.ValueKind == JsonValueKind.Array && sg.GetArrayLength() > 0)
            {
                s.GpuName = Str(sg[0], "name") ?? "";
                if (s.GpuMemTotal == 0) s.GpuMemTotal = (long)(Num(sg[0], "mem_total") ?? 0);
                s.GpuPowerLimit ??= Num(sg[0], "power_limit");
            }
        }
        if (r.TryGetProperty("requests", out var reqs) && reqs.ValueKind == JsonValueKind.Array)
            foreach (var q in reqs.EnumerateArray()) s.Requests.Add(FromRecord(q));
        return s;
    }

    /// <summary>A row of /metrics "requests" (the engine's record of a finished request, any client).</summary>
    public static RequestStats FromRecord(JsonElement q)
    {
        int prompt = (int)(Num(q, "prompt_tokens") ?? 0), reused = (int)(Num(q, "reused") ?? 0);
        double? promptMs = Num(q, "prompt_ms"), ttft = Num(q, "ttft_s"), dec = Num(q, "decode_tok_s");
        int read = Math.Max(0, prompt - reused);
        var st = new RequestStats
        {
            Id = Str(q, "id") ?? "", Time = Num(q, "time") ?? 0, PromptTokens = prompt, CachedTokens = reused,
            OutputTokens = (int?)Num(q, "output_tokens"), TtftS = ttft, DecodeTokS = dec, TotalS = Num(q, "duration_s"),
            PromptTokS = promptMs is > 0 && read > 0 ? read / (promptMs.Value / 1000.0) : null,
            DraftsOffered = (int?)Num(q, "drafts_offered"), DraftsAccepted = (int?)Num(q, "drafts_accepted"), Finish = Str(q, "finish"),
            ExpertHit = Sane.Frac(Num(q, "hit_rate")), PcieShare = Sane.Frac(Num(q, "pcie_share")),
            TokensSrc = StatSource.Engine,
        };
        st.TtftSrc = st.TtftS != null ? StatSource.Engine : StatSource.None;
        st.PromptSrc = st.PromptTokS != null ? StatSource.Engine : StatSource.None;
        st.DecodeSrc = st.DecodeTokS != null ? StatSource.Engine : StatSource.None;
        return st;
    }

    public override async Task<EngineLive> ReadLiveAsync(string model, CancellationToken ct)
    {
        var s = await ReadMetricsAsync(ct);
        var live = new EngineLive
        {
            Up = s.Up, EngineName = "Basalt", Version = s.Version, Model = s.Model, Context = s.Context > 0 ? s.Context : null,
            Kv = s.Kv.Length > 0 ? s.Kv : null, Drafting = s.Drafting.Length > 0 ? s.Drafting : null, MtpMax = s.MtpMax,
            State = s.Up ? s.State : "off", StateSrc = StatSource.Engine,
            Running = s.State is "generating" or "reading" ? 1 : 0, Queued = s.Queued,
            LiveTokS = s.TokS, LiveTokSSrc = s.TokS != null ? StatSource.Engine : StatSource.None,
            PromptTotal = s.PromptTokens, Generated = s.Generated,
            GpuUtil = s.GpuUtil, GpuTemp = s.GpuTemp, GpuPower = s.GpuPower, GpuPowerLimit = s.GpuPowerLimit, CpuPct = s.CpuPct,
            GpuMemUsed = s.GpuMemUsed, GpuMemTotal = s.GpuMemTotal, RamUsed = s.RamUsed, RamTotal = s.RamTotal,
            PcieRxMb = s.PcieRxMb, PcieGen = s.PcieGen, PcieWidth = s.PcieWidth, GpuName = s.GpuName, CpuName = s.CpuName, Requests = s.Requests,
        };
        if (s.ExpertsInVram is int v && s.ExpertsTotal is int t && t > 0)
            live.Note = $"Experts on the card: {v:N0} of {t:N0} ({100.0 * v / t:0}%); the rest are read from RAM (engine).";
        if (s.Up)
        {
            const double MiB = 1048576.0;
            var i = live.Insight;
            i.ExpertSlots = Sane.Count(s.ExpertsInVram); i.ExpertsTotal = Sane.Count(s.ExpertsTotal);
            if (i.ExpertSlots > i.ExpertsTotal) { i.ExpertSlots = null; i.Notes.Add("Basalt reported more experts on the card than in the model; that number is hidden."); }
            i.ExpertCacheMib = Sane.Mib(s.ExpertCacheMib ?? s.VramExpertsB / MiB); i.ArenaMib = Sane.Mib(s.ArenaMib);
            i.KvVramMib = Sane.Mib(s.VramKvB / MiB); i.OtherVramMib = Sane.Mib(s.VramOtherB / MiB);
            i.VramFreeAtLoadMib = Sane.Mib(s.VramFreeMib); i.CpuWorkers = Sane.Count(s.PoolWorkers, 4096);
            i.SpecWindow = Sane.Count(s.Spec, 1024); i.LookupMax = Sane.Count(s.Lookup, 1024);
            foreach (var k in new[] { "expert_slots", "arena", "vram_free", "workers", "placement" }) i.From[k] = "/metrics";
        }
        return live;
    }

    public override async Task<List<ModelEntry>> ListModelsAsync(CancellationToken ct)
    {
        var list = await base.ListModelsAsync(ct);
        var s = await ReadMetricsAsync(ct);
        foreach (var m in list)
        {
            m.ContextLength ??= s.Context > 0 ? s.Context : null;
            m.Loaded = s.State is not ("unloaded" or "off");
        }
        return list;
    }

    public override async Task<int?> ContextLimitAsync(string model, CancellationToken ct)
    {
        var s = await ReadMetricsAsync(ct);
        return s.Context > 0 ? s.Context : null;
    }

    protected override JsonObject BuildBody(ChatCall call)
    {
        var b = base.BuildBody(call);
        // Basalt renders Qwen4 with Qwen's own encoder: the reasoning effort goes in the system turn ("off" = no thinking)
        if (call.Thinking == false) b["reasoning_effort"] = "off";
        return b;
    }

    /// <summary>The last stream chunk's "timings" (llama.cpp's names; Basalt adds draft counts). Engine-reported.</summary>
    protected override void OnChunk(JsonElement root, StreamResult res)
    {
        if (!root.TryGetProperty("timings", out var t) || t.ValueKind != JsonValueKind.Object) return;
        var s = res.Stats;
        int? promptN = (int?)Num(t, "prompt_n"), cacheN = (int?)Num(t, "cache_n"), predN = (int?)Num(t, "predicted_n");
        if (promptN != null) { s.PromptTokens = promptN + (cacheN ?? 0); s.CachedTokens = cacheN ?? 0; s.TokensSrc = StatSource.Engine; }
        if (predN != null) s.OutputTokens = predN;
        if (Num(t, "prompt_per_second") is double pps && promptN > 0) { s.PromptTokS = pps; s.PromptSrc = StatSource.Engine; }
        if (Num(t, "predicted_per_second") is double dps) { s.DecodeTokS = dps; s.DecodeSrc = StatSource.Engine; }
        if (Num(t, "draft_n") is double dn) s.DraftsOffered = (int)dn;
        if (Num(t, "draft_n_accepted") is double da) s.DraftsAccepted = (int)da;
    }

    protected override async Task BeforeChatAsync(ChatCall call, CancellationToken ct) =>
        _before = new HashSet<string>((await ReadMetricsAsync(ct)).Requests.Select(r => r.Id + r.Time));

    /// <summary>Basalt's own record of this request adds its first-token time (ttft_s) to the stream's timings.</summary>
    protected override async Task AfterChatAsync(ChatCall call, StreamResult res, double startEpoch, CancellationToken ct)
    {
        for (int i = 0; i < 12; i++)
        {
            var snap = await ReadMetricsAsync(ct);
            var rec = snap.Requests.Where(r => !_before.Contains(r.Id + r.Time) && r.Time >= startEpoch - 0.5)
                                   .OrderBy(r => Math.Abs(r.Time - startEpoch)).FirstOrDefault();
            if (rec != null)
            {
                var s = res.Stats;
                if (rec.TtftS != null) { s.TtftS = rec.TtftS; s.TtftSrc = StatSource.Engine; }
                if (s.DecodeTokS == null && rec.DecodeTokS != null) { s.DecodeTokS = rec.DecodeTokS; s.DecodeSrc = StatSource.Engine; }
                if (s.PromptTokS == null && rec.PromptTokS != null) { s.PromptTokS = rec.PromptTokS; s.PromptSrc = StatSource.Engine; }
                if (s.PromptTokens == null) { s.PromptTokens = rec.PromptTokens; s.CachedTokens = rec.CachedTokens; s.TokensSrc = StatSource.Engine; }
                s.DraftsOffered ??= rec.DraftsOffered; s.DraftsAccepted ??= rec.DraftsAccepted;
                s.ExpertHit ??= rec.ExpertHit; s.PcieShare ??= rec.PcieShare;
                if (!res.Stopped && rec.Finish != null) s.Finish = rec.Finish;
                return;
            }
            await Task.Delay(250, ct);
        }
    }

    /// <summary>/health "vision" is true when the server was started with pictures on.</summary>
    public override async Task<bool?> ImagesAsync(string model, CancellationToken ct)
    {
        using var d = await GetJsonAsync("health", ct);
        if (d == null) return null;
        return d.RootElement.TryGetProperty("vision", out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.ValueKind == JsonValueKind.True
             : d.RootElement.TryGetProperty("images", out var i) && i.ValueKind is JsonValueKind.True or JsonValueKind.False ? i.ValueKind == JsonValueKind.True : null;
    }

    /// <summary>POST /v1/unload frees the card (the server stays up); POST /v1/load loads the model again.</summary>
    public override async Task<bool> UnloadAsync(string model, Action<string> progress, CancellationToken ct)
    {
        var s = await ReadMetricsAsync(ct);
        if (s.State == "unloaded") return true;
        if (s.State is "generating" or "reading" || s.Queued > 0) progress("Waiting for another app's AI request to finish…");
        for (int i = 0; i < 180 && (s.State is "generating" or "reading" || s.Queued > 0); i++) { await Task.Delay(1000, ct); s = await ReadMetricsAsync(ct); }
        using var r = await Http.PostAsync("v1/unload", new StringContent("{}", Encoding.UTF8, "application/json"), ct);
        return r.IsSuccessStatusCode;
    }

    public override async Task<bool> LoadAsync(string model, CancellationToken ct)
    {
        using var r = await Http.PostAsync("v1/load", new StringContent("{}", Encoding.UTF8, "application/json"), ct);
        return r.IsSuccessStatusCode;
    }

    public override async Task<JsonObject> ReceiptAsync(string model, CancellationToken ct)
    {
        var s = await ReadMetricsAsync(ct);
        return new JsonObject
        {
            ["engine"] = "Basalt", ["version"] = s.Version, ["base_url"] = BaseUrl, ["model"] = s.Model, ["display_name"] = s.Model,
            ["context"] = s.Context, ["kv_cache"] = s.Kv, ["drafting"] = s.Drafting, ["mtp_max"] = s.MtpMax,
            ["experts_in_vram"] = s.ExpertsInVram, ["experts_total"] = s.ExpertsTotal,
            ["engine_facts"] = s.Engine?.DeepClone(),
        };
    }
}
