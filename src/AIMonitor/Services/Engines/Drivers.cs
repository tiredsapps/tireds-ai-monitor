using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIMonitor.Services.Engines;

// ============================== Strata ==============================
/// <summary>Strata: OpenAI-compatible chat plus its rich /metrics (live state, queue, KV, drafting, its own record of every
/// request from every client, and GPU/CPU readings). All of those are engine-reported.</summary>
public sealed class StrataEngine : OpenAiEngine
{
    readonly StrataClient _client;
    HashSet<string> _before = new();
    public override string Kind => "Strata";
    public override string DisplayName => "Strata";
    public override EngineCaps Caps { get; } = new()
    { OtherClientsVisible = true, Queue = true, KvCache = true, Drafting = true, PromptProgress = true, ThinkingToggle = true, RecentRequests = true };
    public StrataLaunch? Launch;

    public StrataEngine(string baseUrl) : base(baseUrl) { _client = new StrataClient(BaseUrl); }

    public static RequestStats FromRecord(StrataRequest r) => new()
    {
        Id = r.Id, Time = r.Time, PromptTokens = r.PromptTokens, CachedTokens = r.Reused, OutputTokens = r.OutputTokens,
        TtftS = r.FirstTokenS, PromptTokS = r.PromptTokS, DecodeTokS = r.DecodeTokS, TotalS = (r.PromptMs + r.DecodeMs) / 1000.0,
        TokensSrc = StatSource.Engine, TtftSrc = r.FirstTokenS != null ? StatSource.Engine : StatSource.None,
        PromptSrc = r.PromptTokS != null ? StatSource.Engine : StatSource.None, DecodeSrc = r.DecodeTokS != null ? StatSource.Engine : StatSource.None,
        DraftsOffered = r.DraftsOffered, DraftsAccepted = r.DraftsAccepted, Finish = r.Finish,
        ExpertHit = Sane.Frac(r.HitRate), PcieShare = Sane.Frac(r.PcieShare), GeneratedByEngine = r.EngineGenerated,
    };

    StrataLog? _log;
    /// <summary>The engine log of the preset that is running (start-up layout, per-reply KV hits), if there is one.</summary>
    StrataLog.Facts? ReadLog()
    {
        if (Launch?.Preset is not { Length: > 0 } preset) return null;
        var path = StrataLog.PathFor(preset);
        if (_log == null || _log.Path_ != path) _log = new StrataLog(path);
        return _log.Read();
    }

    /// <summary>Adds the KV hit rate from the engine log to replies it records (matched by their token counts).</summary>
    static void AddLogStats(IEnumerable<RequestStats> reqs, StrataLog.Facts? f)
    {
        if (f == null || f.Replies.Count == 0) return;
        foreach (var r in reqs)
            if (r.PromptTokens is int p && r.CachedTokens is int c && (r.GeneratedByEngine ?? r.OutputTokens) is int g
                && StrataLog.Match(f, p, c, g) is { } m)
            {
                r.KvHit ??= m.KvHit;
                r.ExpertHit ??= m.ExpertHit;
            }
    }

    static EngineInsight Insight(StrataSnapshot s, StrataLog.Facts? f, StrataLaunch? l)
    {
        var i = new EngineInsight
        {
            ExpertSlots = Sane.Count(s.ExpertSlots), ExpertsTotal = Sane.Count(s.ExpertsTotal), ExpertCacheMib = Sane.Mib(s.ExpertCacheMib),
            ArenaMib = Sane.Mib(s.ArenaMib), VramFreeAtLoadMib = Sane.Mib(s.VramFreeMib ?? f?.VramFreeMib), CpuWorkers = Sane.Count(s.PoolWorkers, 4096),
            SpecWindow = Sane.Count(s.Spec, 1024), LookupMax = Sane.Count(s.Lookup, 1024), Preset = l?.Preset,
        };
        foreach (var k in new[] { "expert_slots", "arena", "vram_free", "workers" }) i.From[k] = "/metrics";
        if (i.ExpertSlots > i.ExpertsTotal) { i.Notes.Add("Strata reported more experts on the card than in the model; that number is hidden."); i.ExpertSlots = null; }
        if (f != null && f.Started)
        {
            if (f.PleGib is double pg && f.PleLocked) { i.PleMib = pg * 1024; i.PleInRam = true; i.From["ple"] = "engine log"; }
            if (f.KvCellsTotal is int kt && kt > 0)
            {
                i.KvCellsVram = f.KvCellsVram; i.KvCellsTotal = kt; i.KvRamMib = f.KvRamGib * 1024; i.From["kv_ram"] = "engine log";
                if (i.KvCellsVram > kt) { i.KvCellsVram = null; i.Notes.Add("Strata's KV cache line had an odd value; it is hidden."); }
            }
            i.DraftHeadMib = f.DraftHeadMib; if (i.DraftHeadMib != null) i.From["draft_head"] = "engine log";
            i.Cuda = f.Cuda; if (i.Cuda != null) i.From["cuda"] = "engine's BUILD.json";
        }
        return i;
    }

    public override async Task<EngineLive> ReadLiveAsync(string model, CancellationToken ct)
    {
        var s = await _client.ReadAsync(ct);
        if (s.Up && (Launch == null || Launch.ModelName != s.Model)) Launch = StrataLaunch.FindFor(s.Model);
        var live = new EngineLive
        {
            Up = s.Up, EngineName = "Strata", Version = s.EngineVersion, Model = s.Model,
            Quant = Launch?.Quant, ShapeTitle = Launch?.ShapeTitle, Context = s.Context, Kv = s.Kv, KvResident = s.KvResident,
            Drafting = s.Drafting, MtpMax = s.MtpMax, State = s.Up ? s.State : "off", StateSrc = StatSource.Engine,
            Running = s.State is "generating" or "reading" ? 1 : 0, Queued = s.Queued,
            LiveTokS = s.TokS, TokSMean = s.TokSMean, LiveTokSSrc = StatSource.Engine,
            PromptRead = s.PromptRead, PromptTotal = s.PromptTotal, Generated = s.Generated, MaxTokens = s.MaxTokens,
            GpuUtil = s.GpuUtil, GpuTemp = s.GpuTemp, GpuPower = s.GpuPower, GpuPowerLimit = s.GpuPowerLimit, CpuPct = s.CpuPct,
            GpuMemUsed = s.GpuMemUsed, GpuMemTotal = s.GpuMemTotal, RamUsed = s.RamUsed, RamTotal = s.RamTotal,
            PcieGen = s.PcieGen, PcieWidth = s.PcieWidth, PcieRxMb = s.PcieRxMb, GpuName = s.GpuName, CpuName = s.CpuName,
        };
        live.Requests = s.Requests.Select(FromRecord).ToList();
        if (s.Up)
        {
            var f = ReadLog();
            AddLogStats(live.Requests, f);
            live.Insight = Insight(s, f, Launch);
        }
        return live;
    }

    public override async Task<List<ModelEntry>> ListModelsAsync(CancellationToken ct)
    {
        var list = await base.ListModelsAsync(ct);
        var s = await _client.ReadAsync(ct);
        foreach (var m in list) { m.ContextLength ??= s.Context > 0 ? s.Context : null; m.Loaded = s.State != "unloaded"; }
        return list;
    }

    public override async Task<int?> ContextLimitAsync(string model, CancellationToken ct)
    {
        var s = await _client.ReadAsync(ct);
        return s.Context > 0 ? s.Context : null;
    }

    protected override JsonObject BuildBody(ChatCall call)
    {
        var b = base.BuildBody(call);
        if (call.Thinking == false)
        {   // Qwen4 needs both to switch thinking off for one request; with thinking on, the engine's own setting applies
            b["reasoning_effort"] = "off";
            b["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false };
        }
        return b;
    }

    protected override async Task BeforeChatAsync(ChatCall call, CancellationToken ct) =>
        _before = new HashSet<string>((await _client.ReadAsync(ct)).Requests.Select(r => r.Id + r.Time));

    /// <summary>Strata's /health says "images": true when it was started with the picture reader on.</summary>
    public override async Task<bool?> ImagesAsync(string model, CancellationToken ct)
    {
        using var d = await GetJsonAsync("health", ct);
        return d != null && d.RootElement.TryGetProperty("images", out var v) ? v.ValueKind == JsonValueKind.True : null;
    }

    /// <summary>POST /unload gives the graphics card back between requests (the server stays up; the next request or /load
    /// loads it again). It waits up to 3 minutes for another app's request to finish first.</summary>
    public override async Task<bool> UnloadAsync(string model, Action<string> progress, CancellationToken ct)
    {
        var s = await _client.ReadAsync(ct);
        if (s.State == "unloaded") return true;
        if (s.State is "generating" or "reading" || s.Queued > 0) progress("Waiting for another app's AI request to finish…");
        using var r = await Http.PostAsync("unload?wait=180", new StringContent("{}", Encoding.UTF8, "application/json"), ct);
        return r.IsSuccessStatusCode && (await r.Content.ReadAsStringAsync(ct)).Contains("unloaded");
    }

    public override async Task<bool> LoadAsync(string model, CancellationToken ct)
    {
        using var r = await Http.PostAsync("load", new StringContent("{}", Encoding.UTF8, "application/json"), ct);
        return r.IsSuccessStatusCode;
    }

    protected override async Task AfterChatAsync(ChatCall call, StreamResult res, double startEpoch, CancellationToken ct)
    {
        // Strata's own record of this request: the new one closest in time to when we sent it
        for (int i = 0; i < 12; i++)
        {
            var snap = await _client.ReadAsync(ct);
            var rec = snap.Requests.Where(r => !_before.Contains(r.Id + r.Time) && r.Time >= startEpoch - 0.5)
                                   .OrderBy(r => Math.Abs(r.Time - startEpoch)).FirstOrDefault();
            if (rec != null) { var fin = res.Stats.Finish; res.Stats = FromRecord(rec); res.Stats.Finish = res.Stopped ? "stopped" : rec.Finish ?? fin; AddLogStats(new[] { res.Stats }, ReadLog()); return; }
            await Task.Delay(250, ct);
        }
    }

    public override async Task<JsonObject> ReceiptAsync(string model, CancellationToken ct)
    {
        var s = await _client.ReadAsync(ct);
        var l = Launch ?? StrataLaunch.FindFor(s.Model);
        return new JsonObject
        {
            ["engine"] = "Strata", ["version"] = s.EngineVersion, ["base_url"] = BaseUrl, ["model"] = s.Model,
            ["context"] = s.Context, ["kv_cache"] = s.Kv, ["kv_resident"] = s.KvResident, ["drafting"] = s.Drafting, ["mtp_max"] = s.MtpMax,
            ["preset"] = l?.Preset, ["display_name"] = l?.DisplayName, ["base"] = l?.ShapeTitle, ["quant"] = l?.Quant, ["effort"] = l?.Effort,
            ["launch_args"] = l == null ? null : new JsonArray(l.Args.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()),
            ["model_file_paths"] = l == null ? null : new JsonArray(l.ModelFiles.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()),
        };
    }
}

// ============================== llama.cpp server ==============================
/// <summary>llama.cpp's llama-server: OpenAI-compatible chat whose last stream chunk carries "timings" (engine-reported),
/// /props (context, model file, build), /slots (busy slots) and /metrics (queue, speed) when enabled, and /tokenize.</summary>
public sealed class LlamaCppEngine : OpenAiEngine
{
    public override string Kind => "LlamaCpp";
    public override string DisplayName => "llama.cpp server";
    public override EngineCaps Caps { get; } = new() { OtherClientsVisible = true, Queue = true, ThinkingToggle = true, CountTokens = true };
    public LlamaCppEngine(string baseUrl, string apiKey) : base(baseUrl, apiKey) { }

    protected override JsonObject BuildBody(ChatCall call)
    {
        var b = base.BuildBody(call);
        b["cache_prompt"] = true;
        if (call.Thinking is bool th) b["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = th };
        return b;
    }

    /// <summary>/props "modalities": {"vision": true} when the server was started with an --mmproj.</summary>
    public override async Task<bool?> ImagesAsync(string model, CancellationToken ct)
    {
        using var d = await GetJsonAsync("props", ct);
        return d != null && d.RootElement.TryGetProperty("modalities", out var m) && m.TryGetProperty("vision", out var v) ? v.ValueKind == JsonValueKind.True : null;
    }

    protected override void OnChunk(JsonElement root, StreamResult res)
    {
        if (!root.TryGetProperty("timings", out var t) || t.ValueKind != JsonValueKind.Object) return;
        var s = res.Stats;
        int? promptN = (int?)Num(t, "prompt_n"), cacheN = (int?)Num(t, "cache_n"), predN = (int?)Num(t, "predicted_n");
        if (promptN != null) { s.PromptTokens = promptN + (cacheN ?? 0); s.CachedTokens = cacheN ?? 0; s.TokensSrc = StatSource.Engine; }
        if (predN != null) s.OutputTokens = predN;
        if (Num(t, "prompt_per_second") is double pps && promptN > 0) { s.PromptTokS = pps; s.PromptSrc = StatSource.Engine; }
        if (Num(t, "predicted_per_second") is double dps) { s.DecodeTokS = dps; s.DecodeSrc = StatSource.Engine; }
        if (Num(t, "prompt_ms") is double pms) { s.TtftS = pms / 1000.0; s.TtftSrc = StatSource.Engine; }  // engine time to first token (prompt processing)
        // speculative decoding (only when llama-server runs with a draft model or n-gram drafting): drafted and accepted
        if (Num(t, "draft_n") is double dn && dn > 0) { s.DraftsOffered = (int)dn; s.DraftsAccepted = (int?)Num(t, "draft_n_accepted") ?? 0; }
    }

    public override async Task<EngineLive> ReadLiveAsync(string model, CancellationToken ct)
    {
        var live = new EngineLive { EngineName = DisplayName };
        using (var h = await GetJsonAsync("health", ct)) live.Up = h != null;
        if (!live.Up) return live;
        using (var p = await GetJsonAsync("props", ct))
            if (p != null)
            {
                var r = p.RootElement;
                live.Model = Path.GetFileName(Str(r, "model_path") ?? "") is { Length: > 0 } mp ? mp : model;
                live.Version = Str(r, "build_info") ?? "";
                if (r.TryGetProperty("default_generation_settings", out var g)) live.Context = (int?)Num(g, "n_ctx");
                live.Context ??= (int?)Num(r, "n_ctx");
            }
        using (var sl = await GetJsonAsync("slots", ct))
            if (sl != null && sl.RootElement.ValueKind == JsonValueKind.Array)
            {
                live.Running = sl.RootElement.EnumerateArray().Count(x => x.TryGetProperty("is_processing", out var b) && b.ValueKind == JsonValueKind.True);
                live.State = live.Running > 0 ? "generating" : "idle"; live.StateSrc = StatSource.Engine;
            }
        var metrics = await GetTextAsync("metrics", ct);
        if (metrics != null)
        {
            live.Queued = (int?)Prom(metrics, "llamacpp:requests_deferred");
            live.Running ??= (int?)Prom(metrics, "llamacpp:requests_processing");
        }
        if (live.Running == null) live.Note = "Start llama-server with --metrics to see its queue (and --slots for activity).";
        return live;
    }

    public override async Task<int?> ContextLimitAsync(string model, CancellationToken ct) => (await ReadLiveAsync(model, ct)).Context;

    public override async Task<int?> CountTokensAsync(string model, string text, CancellationToken ct)
    {
        using var d = await PostJsonAsync("tokenize", new JsonObject { ["content"] = text }, ct);
        return d != null && d.RootElement.TryGetProperty("tokens", out var t) && t.ValueKind == JsonValueKind.Array ? t.GetArrayLength() : null;
    }

    public override async Task<JsonObject> ReceiptAsync(string model, CancellationToken ct)
    {
        var j = new JsonObject { ["engine"] = DisplayName, ["base_url"] = BaseUrl, ["model"] = model, ["display_name"] = Engines.ShortModel(model) };
        using var p = await GetJsonAsync("props", ct);
        if (p != null)
        {
            var r = p.RootElement;
            j["version"] = Str(r, "build_info");
            j["model_file"] = Str(r, "model_path");
            if (r.TryGetProperty("default_generation_settings", out var g)) j["context"] = Num(g, "n_ctx");
            j["total_slots"] = Num(r, "total_slots");
        }
        return j;
    }
}

// ============================== LM Studio ==============================
/// <summary>LM Studio: its REST API (/api/v0) adds model details (quant, arch, context, loaded state) and per-request
/// "stats" (tokens/s, time to first token) to the OpenAI-style answer.</summary>
public sealed class LmStudioEngine : OpenAiEngine
{
    public override string Kind => "LmStudio";
    public override string DisplayName => "LM Studio";
    public override EngineCaps Caps { get; } = new();
    protected override string ChatPath => "api/v0/chat/completions";
    public LmStudioEngine(string baseUrl, string apiKey) : base(baseUrl, apiKey) { }

    public override async Task<List<ModelEntry>> ListModelsAsync(CancellationToken ct)
    {
        var list = new List<ModelEntry>();
        using var d = await GetJsonAsync("api/v0/models", ct);
        if (d == null) return await base.ListModelsAsync(ct);
        if (d.RootElement.TryGetProperty("data", out var data))
            foreach (var m in data.EnumerateArray())
            {
                if (Str(m, "type") is { } t && t != "llm" && t != "vlm") continue;
                list.Add(new ModelEntry
                {
                    Id = Str(m, "id") ?? "", Name = Str(m, "id") ?? "", Quant = Str(m, "quantization"), Family = Str(m, "arch"),
                    ContextLength = (int?)(Num(m, "loaded_context_length") ?? Num(m, "max_context_length")), Loaded = Str(m, "state") == "loaded",
                });
            }
        return list;
    }

    protected override void OnChunk(JsonElement root, StreamResult res)
    {
        if (!root.TryGetProperty("stats", out var st) || st.ValueKind != JsonValueKind.Object) return;
        var s = res.Stats;
        if (Num(st, "tokens_per_second") is double tps) { s.DecodeTokS = tps; s.DecodeSrc = StatSource.Engine; }
        if (Num(st, "time_to_first_token") is double ttft) { s.TtftS = ttft; s.TtftSrc = StatSource.Engine; }
    }

    public override async Task<EngineLive> ReadLiveAsync(string model, CancellationToken ct)
    {
        var models = await ListModelsAsync(ct);
        var m = models.FirstOrDefault(x => x.Id == model) ?? models.FirstOrDefault(x => x.Loaded == true);
        return new EngineLive
        {
            Up = models.Count > 0, EngineName = DisplayName, Model = m?.Id ?? model, Quant = m?.Quant, Context = m?.ContextLength,
            State = m?.Loaded == false ? "unloaded" : "unknown", StateSrc = StatSource.Engine,
            Note = "LM Studio doesn't report live activity: speeds come from this app's own requests.",
        };
    }

    public override async Task<JsonObject> ReceiptAsync(string model, CancellationToken ct)
    {
        var m = (await ListModelsAsync(ct)).FirstOrDefault(x => x.Id == model);
        return new JsonObject { ["engine"] = DisplayName, ["base_url"] = BaseUrl, ["model"] = model, ["quant"] = m?.Quant, ["arch"] = m?.Family, ["context"] = m?.ContextLength };
    }
}

// ============================== KoboldCpp ==============================
/// <summary>KoboldCpp: OpenAI-compatible chat; /api/extra/perf gives the last request's prompt and generation times and
/// the queue (engine-reported); /api/extra/tokencount counts tokens.</summary>
public sealed class KoboldEngine : OpenAiEngine
{
    public override string Kind => "KoboldCpp";
    public override string DisplayName => "KoboldCpp";
    public override EngineCaps Caps { get; } = new() { Queue = true, CountTokens = true };
    public KoboldEngine(string baseUrl, string apiKey) : base(baseUrl, apiKey) { }

    protected override async Task AfterChatAsync(ChatCall call, StreamResult res, double startEpoch, CancellationToken ct)
    {
        using var d = await GetJsonAsync("api/extra/perf", ct);
        if (d == null) return;
        var p = d.RootElement; var s = res.Stats;
        double? proc = Num(p, "last_process"), eval = Num(p, "last_eval"); int? outN = (int?)Num(p, "last_token_count"), inN = (int?)Num(p, "last_input_count");
        if (eval is > 0 && outN is > 0) { s.DecodeTokS = outN / eval; s.DecodeSrc = StatSource.Engine; s.OutputTokens = outN; }
        if (proc is > 0 && inN is > 0) { s.PromptTokS = inN / proc; s.PromptSrc = StatSource.Engine; s.PromptTokens = inN; s.TokensSrc = StatSource.Engine; }
        if (proc != null) { s.TtftS = proc; s.TtftSrc = StatSource.Engine; }
    }

    public override async Task<EngineLive> ReadLiveAsync(string model, CancellationToken ct)
    {
        var live = new EngineLive { EngineName = DisplayName };
        using (var v = await GetJsonAsync("api/extra/version", ct)) { live.Up = v != null; if (v != null) live.Version = Str(v.RootElement, "version") ?? ""; }
        if (!live.Up) return live;
        using (var m = await GetJsonAsync("api/v1/model", ct)) live.Model = m != null ? Str(m.RootElement, "result") ?? model : model;
        live.Context = await ContextLimitAsync(model, ct);
        using (var p = await GetJsonAsync("api/extra/perf", ct))
            if (p != null)
            {
                live.Queued = (int?)Num(p.RootElement, "queue");
                if (p.RootElement.TryGetProperty("idle", out var idle)) { live.State = idle.ValueKind == JsonValueKind.True || Num(p.RootElement, "idle") == 1 ? "idle" : "generating"; live.StateSrc = StatSource.Engine; }
            }
        return live;
    }

    public override async Task<int?> ContextLimitAsync(string model, CancellationToken ct)
    {
        using var d = await GetJsonAsync("api/extra/true_max_context_length", ct);
        return d != null ? (int?)Num(d.RootElement, "value") : null;
    }

    public override async Task<int?> CountTokensAsync(string model, string text, CancellationToken ct)
    {
        using var d = await PostJsonAsync("api/extra/tokencount", new JsonObject { ["prompt"] = text }, ct);
        return d != null ? (int?)Num(d.RootElement, "value") : null;
    }

    public override async Task<JsonObject> ReceiptAsync(string model, CancellationToken ct)
    {
        var live = await ReadLiveAsync(model, ct);
        return new JsonObject { ["engine"] = DisplayName, ["version"] = live.Version, ["base_url"] = BaseUrl, ["model"] = live.Model, ["context"] = live.Context };
    }
}

// ============================== vLLM ==============================
/// <summary>vLLM: OpenAI-compatible; /metrics (Prometheus) gives running and waiting requests, KV-cache use and a token
/// counter (live tokens/s, engine-reported); /tokenize counts tokens; /version.</summary>
public class VllmEngine : OpenAiEngine
{
    double? _lastGen; DateTime _lastAt;
    public override string Kind => "Vllm";
    public override string DisplayName => "vLLM";
    public override EngineCaps Caps { get; } = new() { OtherClientsVisible = true, Queue = true, KvCache = true, CountTokens = true };
    public VllmEngine(string baseUrl, string apiKey) : base(baseUrl, apiKey) { }
    protected virtual string MetricPrefix => "vllm:";

    public override async Task<EngineLive> ReadLiveAsync(string model, CancellationToken ct)
    {
        var models = await ListModelsAsync(ct);
        var live = new EngineLive { Up = models.Count > 0, EngineName = DisplayName, Model = model.Length > 0 ? model : models.FirstOrDefault()?.Id ?? "" };
        if (!live.Up) return live;
        live.Context = models.FirstOrDefault(m => m.Id == live.Model)?.ContextLength;
        using (var v = await GetJsonAsync("version", ct)) if (v != null) live.Version = Str(v.RootElement, "version") ?? "";
        var m = await GetTextAsync("metrics", ct);
        if (m != null)
        {
            var p = MetricPrefix;
            live.Running = (int?)Prom(m, p + "num_requests_running", "sglang:num_running_reqs");
            live.Queued = (int?)Prom(m, p + "num_requests_waiting", "sglang:num_queue_reqs");
            var kv = Prom(m, p + "gpu_cache_usage_perc", p + "kv_cache_usage_perc", "sglang:token_usage");
            if (kv != null) live.KvUsePct = kv * 100;
            var gen = Prom(m, p + "generation_tokens_total", "sglang:generation_tokens_total");
            if (gen != null)
            {
                var now = DateTime.UtcNow;
                if (_lastGen != null && (now - _lastAt).TotalSeconds > 0.2) { live.LiveTokS = (gen - _lastGen) / (now - _lastAt).TotalSeconds; live.LiveTokSSrc = StatSource.Engine; }
                _lastGen = gen; _lastAt = now;
            }
            if (live.Running != null) { live.State = live.Running > 0 ? "generating" : "idle"; live.StateSrc = StatSource.Engine; }
        }
        return live;
    }

    public override async Task<int?> CountTokensAsync(string model, string text, CancellationToken ct)
    {
        using var d = await PostJsonAsync("tokenize", new JsonObject { ["model"] = model, ["prompt"] = text }, ct);
        return d != null ? (int?)Num(d.RootElement, "count") : null;
    }

    public override async Task<JsonObject> ReceiptAsync(string model, CancellationToken ct)
    {
        var live = await ReadLiveAsync(model, ct);
        return new JsonObject { ["engine"] = DisplayName, ["version"] = live.Version, ["base_url"] = BaseUrl, ["model"] = live.Model, ["context"] = live.Context };
    }
}

/// <summary>SGLang: like vLLM (OpenAI-compatible, Prometheus /metrics when started with --enable-metrics),
/// plus /get_model_info and /get_server_info.</summary>
public sealed class SGLangEngine : VllmEngine
{
    public override string Kind => "SGLang";
    public override string DisplayName => "SGLang";
    protected override string MetricPrefix => "sglang:";
    public override EngineCaps Caps { get; } = new() { OtherClientsVisible = true, Queue = true, KvCache = true };
    public SGLangEngine(string baseUrl, string apiKey) : base(baseUrl, apiKey) { }

    public override async Task<EngineLive> ReadLiveAsync(string model, CancellationToken ct)
    {
        var live = await base.ReadLiveAsync(model, ct);
        using var s = await GetJsonAsync("get_server_info", ct);
        if (s != null) { live.Version = Str(s.RootElement, "version") ?? live.Version; live.Context ??= (int?)Num(s.RootElement, "context_length"); }
        return live;
    }

    public override Task<int?> CountTokensAsync(string model, string text, CancellationToken ct) => Task.FromResult<int?>(null);
}

// ============================== Ollama ==============================
/// <summary>Ollama: its own API (/api/chat with streamed JSON lines). The last line carries the engine's own counts and
/// timings (prompt and generation, in nanoseconds). /api/tags lists models with quant and digest; /api/show gives the
/// context limit and whether a model can think; /api/ps shows what's loaded. Ollama doesn't report other apps' activity.</summary>
public sealed class OllamaEngine : IEngine
{
    readonly HttpClient _http, _quick;
    readonly Dictionary<string, (int? ctx, bool thinks)> _show = new();
    readonly Dictionary<string, bool> _vision = new();
    public string Kind => "Ollama";
    public string DisplayName => "Ollama";
    public string BaseUrl { get; }
    public EngineCaps Caps { get; } = new() { ThinkingToggle = true };

    public OllamaEngine(string baseUrl)
    {
        BaseUrl = baseUrl.TrimEnd('/') + "/";
        _http = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = Timeout.InfiniteTimeSpan };
        _quick = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = TimeSpan.FromSeconds(5) };
    }

    async Task<JsonDocument?> Get(string path, CancellationToken ct)
    {
        try { using var r = await _quick.GetAsync(path, ct); return r.IsSuccessStatusCode ? JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct)) : null; }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    public async Task<List<ModelEntry>> ListModelsAsync(CancellationToken ct)
    {
        var list = new List<ModelEntry>();
        using var d = await Get("api/tags", ct);
        if (d == null || !d.RootElement.TryGetProperty("models", out var ms)) return list;
        foreach (var m in ms.EnumerateArray())
        {
            var det = m.TryGetProperty("details", out var dd) ? dd : default;
            list.Add(new ModelEntry
            {
                Id = OpenAiEngine.Str(m, "name") ?? "", Name = OpenAiEngine.Str(m, "name") ?? "", Digest = OpenAiEngine.Str(m, "digest"),
                SizeBytes = (long?)OpenAiEngine.Num(m, "size"),
                Quant = det.ValueKind == JsonValueKind.Object ? OpenAiEngine.Str(det, "quantization_level") : null,
                Family = det.ValueKind == JsonValueKind.Object ? OpenAiEngine.Str(det, "family") : null,
                ParamSize = det.ValueKind == JsonValueKind.Object ? OpenAiEngine.Str(det, "parameter_size") : null,
            });
        }
        return list;
    }

    async Task<(int? ctx, bool thinks)> ShowAsync(string model, CancellationToken ct)
    {
        if (_show.TryGetValue(model, out var c)) return c;
        try
        {
            using var r = await _quick.PostAsync("api/show", new StringContent(new JsonObject { ["model"] = model }.ToJsonString(), Encoding.UTF8, "application/json"), ct);
            if (!r.IsSuccessStatusCode) return (null, false);
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            int? ctx = null; bool thinks = false;
            if (d.RootElement.TryGetProperty("model_info", out var mi))
                foreach (var p in mi.EnumerateObject())
                    if (p.Name.EndsWith(".context_length") && p.Value.ValueKind == JsonValueKind.Number) ctx = p.Value.GetInt32();
            if (d.RootElement.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Array)
            {
                thinks = caps.EnumerateArray().Any(x => x.GetString() == "thinking");
                _vision[model] = caps.EnumerateArray().Any(x => x.GetString() == "vision");
            }
            return _show[model] = (ctx, thinks);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return (null, false); }
    }

    public async Task<int?> ContextLimitAsync(string model, CancellationToken ct) => (await ShowAsync(model, ct)).ctx;

    public async Task<bool?> ImagesAsync(string model, CancellationToken ct)
    { await ShowAsync(model, ct); return _vision.TryGetValue(model, out var v) ? v : null; }

    /// <summary>keep_alive 0 unloads the model from the card now; the next request loads it again.</summary>
    public async Task<bool> UnloadAsync(string model, Action<string> progress, CancellationToken ct)
    {
        using var r = await _http.PostAsync("api/generate", new StringContent(new JsonObject { ["model"] = model, ["keep_alive"] = 0 }.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        return r.IsSuccessStatusCode;
    }

    public async Task<bool> LoadAsync(string model, CancellationToken ct)
    {
        using var r = await _http.PostAsync("api/generate", new StringContent(new JsonObject { ["model"] = model }.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        return r.IsSuccessStatusCode;
    }

    /// <summary>OpenAI-style messages to Ollama's own: pictures as "images" (base64), tool calls with object arguments.</summary>
    static JsonObject ToOllama(JsonObject m)
    {
        var o = new JsonObject { ["role"] = m["role"]?.GetValue<string>() ?? "user" };
        var content = m["content"];
        if (content is JsonArray parts)
        {
            var text = new StringBuilder(); var images = new JsonArray();
            foreach (var p in parts.OfType<JsonObject>())
                if (p["type"]?.GetValue<string>() == "text") text.Append(p["text"]?.GetValue<string>());
                else if (p["image_url"]?["url"]?.GetValue<string>() is { } u && u.IndexOf(',') is int i and > 0) images.Add(u[(i + 1)..]);
            o["content"] = text.ToString();
            if (images.Count > 0) o["images"] = images;
        }
        else o["content"] = content?.GetValue<string>() ?? "";
        if (m["tool_calls"] is JsonArray tcs)
            o["tool_calls"] = new JsonArray(tcs.OfType<JsonObject>().Select(tc => (JsonNode)new JsonObject
            {
                ["function"] = new JsonObject
                {
                    ["name"] = tc["function"]?["name"]?.GetValue<string>(),
                    ["arguments"] = TryParse(tc["function"]?["arguments"]?.GetValue<string>()),
                },
            }).ToArray());
        if (m["tool_call_id"] != null && o["role"]!.GetValue<string>() == "tool" && m["name"] is { } nm) o["tool_name"] = nm.GetValue<string>();
        return o;
    }

    static JsonNode TryParse(string? s) { try { return JsonNode.Parse(s ?? "{}") ?? new JsonObject(); } catch { return new JsonObject(); } }
    public Task<int?> CountTokensAsync(string model, string text, CancellationToken ct) => Task.FromResult<int?>(null);

    public async Task<EngineLive> ReadLiveAsync(string model, CancellationToken ct)
    {
        var live = new EngineLive { EngineName = DisplayName, Note = "Ollama doesn't report activity from other apps: live speeds come from this app's own requests." };
        using (var v = await Get("api/version", ct)) { live.Up = v != null; if (v != null) live.Version = OpenAiEngine.Str(v.RootElement, "version") ?? ""; }
        if (!live.Up) return live;
        live.Model = model;
        var tags = await ListModelsAsync(ct);
        live.Quant = tags.FirstOrDefault(t => SameModel(t.Id, model))?.Quant;
        using (var ps = await Get("api/ps", ct))
            if (ps != null && ps.RootElement.TryGetProperty("models", out var loaded))
            {
                var m = loaded.EnumerateArray().FirstOrDefault(x => SameModel(OpenAiEngine.Str(x, "name"), model));
                live.State = m.ValueKind == JsonValueKind.Object ? "loaded" : "unloaded"; live.StateSrc = StatSource.Engine;
                if (m.ValueKind == JsonValueKind.Object)
                {
                    live.Context = (int?)OpenAiEngine.Num(m, "context_length");
                    // where the loaded model sits: its size and the part on the graphics card (the rest is in RAM)
                    if (OpenAiEngine.Num(m, "size") is double size && size > 0 && OpenAiEngine.Num(m, "size_vram") is double sv && sv >= 0 && sv <= size)
                    { live.Insight.ModelBytes = (long)size; live.Insight.ModelVramBytes = (long)sv; live.Insight.From["placement"] = "/api/ps"; }
                }
            }
        live.Context ??= await ContextLimitAsync(model, ct);
        return live;
    }

    public async Task<StreamResult> ChatAsync(ChatCall call, Action<string?, string?> onDelta, CancellationToken ct)
    {
        var res = new StreamResult();
        res.Stats.Time = DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0;
        var msgs = new JsonArray();
        if (call.Raw != null) foreach (var m in call.Raw) msgs.Add(ToOllama(m));
        else foreach (var (role, content) in call.Messages) msgs.Add(new JsonObject { ["role"] = role, ["content"] = content });
        var opts = new JsonObject { ["num_predict"] = call.MaxTokens };
        if (call.Temperature is double t) opts["temperature"] = t;
        if (call.TopP is double p) opts["top_p"] = p;
        if (call.TopK is int k) opts["top_k"] = k;
        if (call.PresencePenalty is double pp) opts["presence_penalty"] = pp;
        if (call.Seed is int s) opts["seed"] = s;
        if (call.ContextTokens is int nc) opts["num_ctx"] = nc;
        var body = new JsonObject { ["model"] = call.Model, ["messages"] = msgs, ["stream"] = true, ["options"] = opts };
        if (call.Tools is { Count: > 0 }) body["tools"] = call.Tools.DeepClone();
        if (call.TopLogprobs is int topK) { body["logprobs"] = true; body["top_logprobs"] = Math.Clamp(topK, 0, 20); }
        if (call.Thinking is bool th && (await ShowAsync(call.Model, ct)).thinks) body["think"] = th;   // only for models that can think
        var sb = new StringBuilder(); var rb = new StringBuilder();
        var sw = Stopwatch.StartNew(); double? first = null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "api/chat") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) { res.Error = $"Ollama answered {(int)resp.StatusCode}: {await resp.Content.ReadAsStringAsync(ct)}"; return res; }
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (line.Length == 0) continue;
                using var d = JsonDocument.Parse(line);
                var r = d.RootElement;
                if (OpenAiEngine.Str(r, "error") is { } err) { res.Error = "Ollama: " + err; break; }
                if (r.TryGetProperty("logprobs", out var olp) && olp.ValueKind == JsonValueKind.Array)
                    foreach (var e in olp.EnumerateArray()) if (OpenAiEngine.ParseTokenProb(e) is { } tp) { res.Tokens.Add(tp); call.OnToken?.Invoke(tp); }
                if (r.TryGetProperty("message", out var m))
                {
                    if (m.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
                        foreach (var tc in tcs.EnumerateArray())
                            if (tc.TryGetProperty("function", out var fn))
                                res.ToolCalls.Add(new ToolCall
                                {
                                    Id = "call_" + Guid.NewGuid().ToString("N")[..12], Name = OpenAiEngine.Str(fn, "name") ?? "",
                                    Arguments = fn.TryGetProperty("arguments", out var fa) ? (fa.ValueKind == JsonValueKind.String ? fa.GetString() ?? "{}" : fa.GetRawText()) : "{}",
                                });
                    string? c = OpenAiEngine.Str(m, "content"), th2 = OpenAiEngine.Str(m, "thinking");
                    if (string.IsNullOrEmpty(c)) c = null;
                    if (string.IsNullOrEmpty(th2)) th2 = null;
                    if (c != null || th2 != null)
                    {
                        first ??= sw.Elapsed.TotalSeconds;
                        if (c != null) sb.Append(c);
                        if (th2 != null) rb.Append(th2);
                        onDelta(c, th2);
                    }
                }
                if (r.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True)
                {
                    var st = res.Stats;
                    st.Finish = OpenAiEngine.Str(r, "done_reason");
                    double? pc = OpenAiEngine.Num(r, "prompt_eval_count"), pd = OpenAiEngine.Num(r, "prompt_eval_duration"),
                            ec = OpenAiEngine.Num(r, "eval_count"), ed = OpenAiEngine.Num(r, "eval_duration"), ld = OpenAiEngine.Num(r, "load_duration");
                    if (pc != null) { st.PromptTokens = (int)pc; st.TokensSrc = StatSource.Engine; }
                    if (ec != null) st.OutputTokens = (int)ec;
                    if (pc is > 0 && pd is > 0) { st.PromptTokS = pc / (pd / 1e9); st.PromptSrc = StatSource.Engine; }
                    if (ec is > 0 && ed is > 0) { st.DecodeTokS = ec / (ed / 1e9); st.DecodeSrc = StatSource.Engine; }
                    if (pd != null) { st.TtftS = ((ld ?? 0) + pd.Value) / 1e9; st.TtftSrc = StatSource.Engine; }   // load + prompt processing
                }
            }
        }
        catch (OperationCanceledException) { res.Stopped = true; res.Stats.Finish = "stopped"; }
        catch (HttpRequestException ex) { res.Error = "Couldn't reach Ollama: " + ex.Message; }
        catch (IOException) when (ct.IsCancellationRequested) { res.Stopped = true; }
        res.Content = sb.ToString(); res.Reasoning = rb.ToString();
        var s2 = res.Stats; s2.TotalS = sw.Elapsed.TotalSeconds;
        if (s2.TtftS == null && first != null) { s2.TtftS = first; s2.TtftSrc = StatSource.App; }
        return res;
    }

    /// <summary>Ollama names: "qwen3" and "qwen3:latest" are the same model (Ollama adds ":latest" when no tag is given).</summary>
    static bool SameModel(string? a, string? b) =>
        a != null && b != null && (a == b || a == b + ":latest" || b == a + ":latest");

    public async Task<JsonObject> ReceiptAsync(string model, CancellationToken ct)
    {
        var m = (await ListModelsAsync(ct)).FirstOrDefault(x => SameModel(x.Id, model));
        string version = "";
        using (var v = await Get("api/version", ct)) if (v != null) version = OpenAiEngine.Str(v.RootElement, "version") ?? "";
        return new JsonObject
        {
            ["engine"] = DisplayName, ["version"] = version, ["base_url"] = BaseUrl, ["model"] = model, ["quant"] = m?.Quant,
            ["family"] = m?.Family, ["parameters"] = m?.ParamSize, ["model_digest_sha256"] = m?.Digest, ["context"] = await ContextLimitAsync(model, ct),
        };
    }
}
