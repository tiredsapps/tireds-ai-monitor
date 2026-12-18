using System.Text.Json.Nodes;

namespace AIMonitor.Services.Engines;

/// <summary>Where a number came from. Shown next to every number, so engine figures and app measurements never mix silently.</summary>
public enum StatSource { None, Engine, App }

public static class StatSourceText
{
    public static string Label(this StatSource s) => s switch { StatSource.Engine => "engine-reported", StatSource.App => "measured by app", _ => "" };
    public static string Short(this StatSource s) => s switch { StatSource.Engine => "engine", StatSource.App => "app", _ => "" };
}

/// <summary>One finished request's numbers, with the source of each.</summary>
public sealed class RequestStats
{
    public string Id = "";
    public double Time;                         // unix seconds when it started
    public int? PromptTokens, CachedTokens, OutputTokens;
    public double? TtftS, PromptTokS, DecodeTokS, TotalS;
    public StatSource TokensSrc, TtftSrc, PromptSrc, DecodeSrc;
    public int? DraftsOffered, DraftsAccepted;
    public string? Finish;
    /// <summary>Share (0–1) of the experts this reply needed that were already on the graphics card (Strata, Basalt).</summary>
    public double? ExpertHit;
    /// <summary>Share (0–1) of the routed experts the card read over PCIe instead (Strata, Basalt).</summary>
    public double? PcieShare;
    /// <summary>Share (0–1) of the KV cache block reads that hit VRAM (Strata's engine log, when part of the KV sits in RAM).</summary>
    public double? KvHit;
    public int? GeneratedByEngine;              // the engine's own count of generated tokens (matches its log lines)

    public bool? Warm => PromptTokens is > 0 && CachedTokens is int c ? c >= PromptTokens / 2 : null;
    public DateTime LocalTime => DateTimeOffset.FromUnixTimeMilliseconds((long)(Time * 1000)).LocalDateTime;
}

public sealed class ModelEntry
{
    public string Id = "", Name = "";
    public string? Quant, Family, ParamSize, Digest, Path;
    public long? SizeBytes;
    public int? ContextLength;
    public bool? Loaded;
    public override string ToString() => Name;
}

/// <summary>What the engine says about itself right now. Every field is optional: a missing one hides its dial.</summary>
public sealed class EngineLive
{
    public bool Up;
    public string EngineName = "", Version = "", Model = "";
    public string? Quant, Kv, Drafting, ShapeTitle;
    public int? Context, KvResident, MtpMax;
    public string State = "unknown";            // unloaded | idle | reading | generating | unknown
    public StatSource StateSrc;
    public int? Running, Queued;
    public double? LiveTokS, TokSMean;
    public StatSource LiveTokSSrc;
    public int? PromptRead, PromptTotal, Generated, MaxTokens;
    public double? KvUsePct;
    public List<RequestStats> Requests = new();   // the engine's own record of recent requests (all clients), if it keeps one
    // hardware as the engine reports it (Strata); used only when the app can't read the card itself
    public double? GpuUtil, GpuTemp, GpuPower, GpuPowerLimit, CpuPct, PcieRxMb;
    public long GpuMemUsed, GpuMemTotal, RamUsed, RamTotal;
    public int? PcieGen, PcieWidth;
    public string GpuName = "", CpuName = "";
    public string? Note;                        // e.g. "Ollama doesn't report activity from other apps"
    /// <summary>Under-the-hood facts (where the model lives, build info); null fields were not reported.</summary>
    public EngineInsight Insight = new();
}

/// <summary>What the engine says about where the model lives and how it was built. Every field is optional: null means
/// the engine didn't report it, and its part of the UNDER THE HOOD view is hidden. Nothing here is estimated.</summary>
public sealed class EngineInsight
{
    // the experts (mixture-of-experts models)
    public int? ExpertSlots, ExpertsTotal;      // experts held on the graphics card / in the whole model
    public double? ExpertCacheMib;              // VRAM the card's expert copies take
    public double? ArenaMib;                    // RAM copy of the experts (Strata's expert arena)
    // other parts
    public double? PleMib;                      // Strata: the per-layer embedding table, when it is held in RAM
    public bool? PleInRam;
    public int? KvCellsVram, KvCellsTotal;      // KV cache cells on the card / for the whole context
    public double? KvRamMib, KvVramMib;         // KV cache in RAM / on the card
    public double? DraftHeadMib;                // the MTP draft layer on the card
    public double? VramFreeAtLoadMib;           // free VRAM the engine counted once everything was loaded
    public double? OtherVramMib;                // Basalt: VRAM in use that isn't experts or KV (weights, workspaces)
    public long? ModelBytes, ModelVramBytes;    // Ollama: the loaded model's size and the part on the card
    public int? CpuWorkers;
    // build and settings
    public string? Cuda, Preset, Build;
    public int? SpecWindow, LookupMax;
    /// <summary>Where each fact came from (shown on hover): key → "/metrics", "engine log", "/api/ps"...</summary>
    public Dictionary<string, string> From = new();
    /// <summary>Plain notes: a stat the engine stopped reporting after an update, or an odd value that was hidden.</summary>
    public List<string> Notes = new();
}

/// <summary>What the engine can tell us, so the UI shows only real dials.</summary>
public sealed class EngineCaps
{
    public bool OtherClientsVisible;   // sees requests from other programs (coding agents etc.)
    public bool Queue, KvCache, Drafting, PromptProgress, ThinkingToggle, CountTokens, RecentRequests;
}

public sealed class ChatCall
{
    public string Model = "";
    public List<(string role, string content)> Messages = new();
    public double? Temperature, TopP, PresencePenalty;
    public int? TopK, Seed;
    public int MaxTokens = 4096;
    public bool? Thinking;            // null = the engine's own default
    public int? ContextTokens;        // engines that size their context per request (Ollama num_ctx)
    /// <summary>When set, sent instead of Messages: OpenAI-style message objects (content parts with pictures, tool calls, tool results).</summary>
    public List<JsonObject>? Raw;
    /// <summary>OpenAI-style tool definitions the model may call (web_search, read_page, make_image).</summary>
    public JsonArray? Tools;
    /// <summary>Ask the engine how sure it was of each word: null = off; n = also the n most likely other choices.</summary>
    public int? TopLogprobs;
    /// <summary>Called for each written token that came with a probability (the confidence meter's live trace).</summary>
    public Action<TokenProb>? OnToken;
}

/// <summary>One written token and the engine's own probabilities: the chosen token's log-probability and the top
/// alternatives it almost picked (including the chosen one, as engines report them).</summary>
public sealed record TokenProb(string Token, double Logprob, (string Token, double Logprob)[] Alts);

/// <summary>One tool call the model asked for (OpenAI format; arguments are a JSON string).</summary>
public sealed class ToolCall
{
    public string Id = "", Name = "", Arguments = "";
}

public sealed class StreamResult
{
    public string Content = "", Reasoning = "";
    public RequestStats Stats = new();
    public bool Stopped;
    public string? Error;
    public List<ToolCall> ToolCalls = new();
    /// <summary>Per-token probabilities for the answer text (empty when not asked for, or when the engine didn't send them).</summary>
    public List<TokenProb> Tokens = new();
}

public interface IEngine
{
    string Kind { get; }              // Strata, Basalt, Ollama, LlamaCpp, LmStudio, KoboldCpp, Vllm, SGLang, OpenAI
    string DisplayName { get; }
    string BaseUrl { get; }
    EngineCaps Caps { get; }
    Task<EngineLive> ReadLiveAsync(string model, CancellationToken ct);
    Task<List<ModelEntry>> ListModelsAsync(CancellationToken ct);
    Task<StreamResult> ChatAsync(ChatCall call, Action<string?, string?> onDelta, CancellationToken ct);
    Task<int?> CountTokensAsync(string model, string text, CancellationToken ct);
    Task<int?> ContextLimitAsync(string model, CancellationToken ct);
    /// <summary>Engine facts for a benchmark receipt (version, quant, model file or digest, launch settings).</summary>
    Task<JsonObject> ReceiptAsync(string model, CancellationToken ct);
    /// <summary>Can this model read pictures? null = the engine can't say (the app tries, and shows the engine's answer).</summary>
    Task<bool?> ImagesAsync(string model, CancellationToken ct) => Task.FromResult<bool?>(null);
    /// <summary>Free the graphics card now (model out of VRAM, server stays up). False = this engine can't.</summary>
    Task<bool> UnloadAsync(string model, Action<string> progress, CancellationToken ct) => Task.FromResult(false);
    /// <summary>Load the model again after UnloadAsync.</summary>
    Task<bool> LoadAsync(string model, CancellationToken ct) => Task.FromResult(false);
}

public static class Engines
{
    public static readonly (string kind, string name)[] All =
    {
        ("Strata", "Strata"), ("Basalt", "Basalt"), ("Ollama", "Ollama"), ("LlamaCpp", "llama.cpp server"), ("LmStudio", "LM Studio"),
        ("KoboldCpp", "KoboldCpp"), ("Vllm", "vLLM"), ("SGLang", "SGLang"), ("OpenAI", "OpenAI-compatible server"),
    };

    /// <summary>A model id that is a file path (llama.cpp) shown as just the file name, without .gguf.</summary>
    public static string ShortModel(string id) =>
        (id.Contains('\\') || id.Contains('/')) && id.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(id.Replace('/', '\\')) : id;
    public static string NameOf(string kind) => All.FirstOrDefault(e => e.kind == kind).name ?? kind;

    public static IEngine Create(string kind, string baseUrl, string apiKey = "") => kind switch
    {
        "Strata" => new StrataEngine(baseUrl),
        "Basalt" => new BasaltEngine(baseUrl, apiKey),
        "Ollama" => new OllamaEngine(baseUrl),
        "LlamaCpp" => new LlamaCppEngine(baseUrl, apiKey),
        "LmStudio" => new LmStudioEngine(baseUrl, apiKey),
        "KoboldCpp" => new KoboldEngine(baseUrl, apiKey),
        "Vllm" => new VllmEngine(baseUrl, apiKey),
        "SGLang" => new SGLangEngine(baseUrl, apiKey),
        _ => new OpenAiEngine(baseUrl, apiKey),
    };
}
