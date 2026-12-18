using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIMonitor.Services.Engines;

/// <summary>Any OpenAI-compatible server (/v1/models, /v1/chat/completions with streaming). The base for most engines:
/// it measures time to first token and tokens per second from the stream itself (source = App); engine drivers override
/// hooks to swap in the engine's own figures when it reports them (source = Engine).</summary>
public class OpenAiEngine : IEngine
{
    protected readonly HttpClient Http;
    protected readonly HttpClient Quick;     // short timeout, for status reads
    public string BaseUrl { get; }
    public virtual string Kind => "OpenAI";
    public virtual string DisplayName => "OpenAI-compatible server";
    public virtual EngineCaps Caps { get; } = new();
    protected virtual string ChatPath => "v1/chat/completions";
    protected virtual string ModelsPath => "v1/models";

    public OpenAiEngine(string baseUrl, string apiKey = "")
    {
        BaseUrl = baseUrl.TrimEnd('/') + "/";
        Http = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = Timeout.InfiniteTimeSpan };
        Quick = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = TimeSpan.FromSeconds(4) };
        if (!string.IsNullOrEmpty(apiKey))
            foreach (var h in new[] { Http, Quick }) h.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
    }

    // ---------- helpers ----------
    protected async Task<JsonDocument?> GetJsonAsync(string path, CancellationToken ct)
    {
        try
        {
            using var r = await Quick.GetAsync(path, ct);
            if (!r.IsSuccessStatusCode) return null;
            return JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    protected async Task<string?> GetTextAsync(string path, CancellationToken ct)
    {
        try
        {
            using var r = await Quick.GetAsync(path, ct);
            return r.IsSuccessStatusCode ? await r.Content.ReadAsStringAsync(ct) : null;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    protected async Task<JsonDocument?> PostJsonAsync(string path, JsonObject body, CancellationToken ct)
    {
        try
        {
            using var r = await Quick.PostAsync(path, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
            if (!r.IsSuccessStatusCode) return null;
            return JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    public static string? Str(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v)
            ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null } : null;

    public static double? Num(JsonElement e, string k)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(k, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        return null;
    }

    /// <summary>Prometheus text: the first sample of a metric (summed over label sets), or null.</summary>
    public static double? Prom(string? text, params string[] names)
    {
        if (text == null) return null;
        foreach (var name in names)
        {
            double sum = 0; bool any = false;
            foreach (var line in text.Split('\n'))
            {
                if (line.StartsWith('#') || !line.StartsWith(name)) continue;
                var rest = line[name.Length..];
                if (rest.Length > 0 && rest[0] != '{' && rest[0] != ' ') continue;
                var val = line[(line.LastIndexOf(' ') + 1)..].Trim();
                if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) { sum += d; any = true; }
            }
            if (any) return sum;
        }
        return null;
    }

    // ---------- models ----------
    public virtual async Task<List<ModelEntry>> ListModelsAsync(CancellationToken ct)
    {
        var list = new List<ModelEntry>();
        using var doc = await GetJsonAsync(ModelsPath, ct);
        if (doc == null) return list;
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var m in data.EnumerateArray())
            {
                var id = Str(m, "id") ?? "";
                if (id.Length == 0) continue;
                list.Add(new ModelEntry
                {
                    Id = id, Name = id,
                    ContextLength = (int?)(Num(m, "max_model_len") ?? Num(m, "context_length") ?? Num(m, "max_context_length")),
                });
            }
        return list;
    }

    public virtual async Task<int?> ContextLimitAsync(string model, CancellationToken ct) =>
        (await ListModelsAsync(ct)).FirstOrDefault(m => m.Id == model)?.ContextLength;

    public virtual Task<int?> CountTokensAsync(string model, string text, CancellationToken ct) => Task.FromResult<int?>(null);
    public virtual Task<bool?> ImagesAsync(string model, CancellationToken ct) => Task.FromResult<bool?>(null);
    public virtual Task<bool> UnloadAsync(string model, Action<string> progress, CancellationToken ct) => Task.FromResult(false);
    public virtual Task<bool> LoadAsync(string model, CancellationToken ct) => Task.FromResult(false);

    public virtual async Task<EngineLive> ReadLiveAsync(string model, CancellationToken ct)
    {
        var models = await ListModelsAsync(ct);
        return new EngineLive
        {
            Up = models.Count > 0, EngineName = DisplayName, Model = model.Length > 0 ? model : models.FirstOrDefault()?.Id ?? "",
            Context = models.FirstOrDefault(m => m.Id == model)?.ContextLength,
            Note = "This server reports no live activity: the numbers come from this app's own requests.",
        };
    }

    public virtual async Task<JsonObject> ReceiptAsync(string model, CancellationToken ct) => new()
    {
        ["engine"] = DisplayName, ["base_url"] = BaseUrl, ["model"] = model,
        ["context"] = await ContextLimitAsync(model, ct),
    };

    /// <summary>{"token": "...", "logprob": -0.1, "top_logprobs": [{"token","logprob"}, ...]} (OpenAI format; Ollama uses the same fields).</summary>
    public static TokenProb? ParseTokenProb(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || Num(e, "logprob") is not double lp) return null;
        var alts = new List<(string, double)>();
        if (e.TryGetProperty("top_logprobs", out var tl) && tl.ValueKind == JsonValueKind.Array)
            foreach (var a in tl.EnumerateArray()) if (Num(a, "logprob") is double alp) alts.Add((Str(a, "token") ?? "", alp));
        return new TokenProb(Str(e, "token") ?? "", lp, alts.ToArray());
    }

    // ---------- chat ----------
    protected virtual JsonObject BuildBody(ChatCall call)
    {
        var msgs = new JsonArray();
        if (call.Raw != null) foreach (var m in call.Raw) msgs.Add(m.DeepClone());
        else foreach (var (role, content) in call.Messages) msgs.Add(new JsonObject { ["role"] = role, ["content"] = content });
        var body = new JsonObject
        {
            ["model"] = call.Model, ["stream"] = true, ["messages"] = msgs, ["max_tokens"] = call.MaxTokens,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
        };
        if (call.Tools is { Count: > 0 }) { body["tools"] = call.Tools.DeepClone(); body["tool_choice"] = "auto"; }
        if (call.TopLogprobs is int topK) { body["logprobs"] = true; body["top_logprobs"] = Math.Clamp(topK, 0, 20); }
        if (call.Temperature is double t) body["temperature"] = t;
        if (call.TopP is double p) body["top_p"] = p;
        if (call.TopK is int k) body["top_k"] = k;
        if (call.PresencePenalty is double pp) body["presence_penalty"] = pp;
        if (call.Seed is int s) body["seed"] = s;
        return body;
    }

    /// <summary>Called for every stream chunk; engines pick out their own timing fields here.</summary>
    protected virtual void OnChunk(JsonElement root, StreamResult res) { }

    /// <summary>Called after the stream ends; engines can fetch their own record of the request here.</summary>
    protected virtual Task AfterChatAsync(ChatCall call, StreamResult res, double startEpoch, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Called before sending (e.g. to note which requests the engine already knows about).</summary>
    protected virtual Task BeforeChatAsync(ChatCall call, CancellationToken ct) => Task.CompletedTask;

    public virtual async Task<StreamResult> ChatAsync(ChatCall call, Action<string?, string?> onDelta, CancellationToken ct)
    {
        var res = new StreamResult();
        await BeforeChatAsync(call, ct);
        var startEpoch = DateTimeOffset.Now.ToUnixTimeMilliseconds() / 1000.0;
        res.Stats.Time = startEpoch;
        var content = new StringBuilder(); var reasoning = new StringBuilder();
        var sw = Stopwatch.StartNew(); double? first = null, last = null; int chunks = 0;
        int? usagePrompt = null, usageOut = null, usageCached = null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, ChatPath)
            { Content = new StringContent(BuildBody(call).ToJsonString(), Encoding.UTF8, "application/json") };
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                res.Error = $"The engine answered {(int)resp.StatusCode}: {(err.Length > 400 ? err[..400] : err)}";
                return res;
            }
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!line.StartsWith("data:")) continue;
                var data = line[5..].Trim();
                if (data == "[DONE]") break;
                try
                {
                    using var d = JsonDocument.Parse(data);
                    var root = d.RootElement;
                    OnChunk(root, res);
                    if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
                    {
                        usagePrompt = (int?)Num(u, "prompt_tokens") ?? usagePrompt;
                        usageOut = (int?)Num(u, "completion_tokens") ?? usageOut;
                        if (u.TryGetProperty("prompt_tokens_details", out var pd) && pd.ValueKind == JsonValueKind.Object)
                            usageCached = (int?)Num(pd, "cached_tokens") ?? usageCached;
                    }
                    if (!root.TryGetProperty("choices", out var ch) || ch.ValueKind != JsonValueKind.Array || ch.GetArrayLength() == 0) continue;
                    var c0 = ch[0];
                    if (Str(c0, "finish_reason") is { } fin) res.Stats.Finish = fin;
                    if (c0.TryGetProperty("logprobs", out var lps) && lps.ValueKind == JsonValueKind.Object && lps.TryGetProperty("content", out var lpc) && lpc.ValueKind == JsonValueKind.Array)
                        foreach (var e in lpc.EnumerateArray()) if (ParseTokenProb(e) is { } tp) { res.Tokens.Add(tp); call.OnToken?.Invoke(tp); }
                    if (!c0.TryGetProperty("delta", out var delta)) continue;
                    if (delta.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
                        foreach (var tc in tcs.EnumerateArray())
                        {   // streamed in pieces: the first piece has the id and name, later ones add to the arguments
                            var idx = (int)(Num(tc, "index") ?? res.ToolCalls.Count);
                            while (res.ToolCalls.Count <= idx) res.ToolCalls.Add(new ToolCall());
                            var t = res.ToolCalls[idx];
                            if (Str(tc, "id") is { Length: > 0 } tid) t.Id = tid;
                            if (tc.TryGetProperty("function", out var fn))
                            {
                                if (Str(fn, "name") is { Length: > 0 } fname) t.Name += fname;
                                if (fn.TryGetProperty("arguments", out var fa))
                                    t.Arguments += fa.ValueKind == JsonValueKind.String ? fa.GetString() : fa.GetRawText();
                            }
                        }
                    string? c = Str(delta, "content"), r = Str(delta, "reasoning_content") ?? Str(delta, "reasoning");
                    if (string.IsNullOrEmpty(c)) c = null;
                    if (string.IsNullOrEmpty(r)) r = null;
                    if (c == null && r == null) continue;
                    first ??= sw.Elapsed.TotalSeconds; last = sw.Elapsed.TotalSeconds; chunks++;
                    if (c != null) content.Append(c);
                    if (r != null) reasoning.Append(r);
                    onDelta(c, r);
                }
                catch (JsonException) { }
            }
        }
        catch (OperationCanceledException) { res.Stopped = true; }
        catch (HttpRequestException ex) { res.Error = "Couldn't reach the AI: " + ex.Message; }
        catch (IOException) when (ct.IsCancellationRequested) { res.Stopped = true; }
        res.Content = content.ToString(); res.Reasoning = reasoning.ToString();
        var s = res.Stats;
        s.TotalS = sw.Elapsed.TotalSeconds;
        // the app's own measurements (only fill what the engine didn't report)
        if (s.TtftS == null && first != null) { s.TtftS = first; s.TtftSrc = StatSource.App; }
        if (s.OutputTokens == null) { s.OutputTokens = usageOut ?? (chunks > 0 ? chunks : null); s.TokensSrc = usageOut != null ? StatSource.Engine : StatSource.App; }
        if (s.PromptTokens == null && usagePrompt != null) s.PromptTokens = usagePrompt;   // the engine's own count
        if (s.CachedTokens == null && usageCached != null) s.CachedTokens = usageCached;
        if (s.DecodeTokS == null && first != null && last > first && s.OutputTokens is int n && n > 1)
        { s.DecodeTokS = (n - 1) / (last.Value - first.Value); s.DecodeSrc = StatSource.App; }
        if (s.PromptTokS == null && s.PromptTokens is int pt && first is > 0)
        { s.PromptTokS = Math.Max(0, pt - (s.CachedTokens ?? 0)) / first.Value; s.PromptSrc = StatSource.App; }   // includes network + queue time
        if (s.Finish == null && res.Stopped) s.Finish = "stopped";
        if (res.Error == null) await AfterChatAsync(call, res, startEpoch, CancellationToken.None);
        return res;
    }
}
