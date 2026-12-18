using System.Text.Json;

namespace AIMonitor.Services.Engines;

public sealed record DetectedEngine(string Kind, string BaseUrl, string Version, int ModelCount, string Note)
{
    public string Name => Engines.NameOf(Kind);
    public override string ToString() => $"{Name} at {BaseUrl}";
}

/// <summary>Finds local AI servers on 127.0.0.1: tries the usual ports in parallel and identifies each by its own
/// signature endpoints. Only local addresses are probed; nothing leaves the PC.</summary>
public static class Detector
{
    /// <summary>Default ports of the common engines, plus the nearby ones people move them to when a port is taken.</summary>
    public static readonly int[] Ports = new[] { 8080, 11434, 1234, 5001, 8000, 30000, 5000, 7860, 3000 }
        .Concat(Enumerable.Range(8081, 19)).Concat(Enumerable.Range(8001, 9)).Concat(Enumerable.Range(11435, 4)).Concat(Enumerable.Range(1235, 4)).Concat(Enumerable.Range(5002, 4))
        .Distinct().ToArray();

    public static async Task<List<DetectedEngine>> ScanAsync(CancellationToken ct)
    {
        var tasks = Ports.Select(p => IdentifyAsync($"http://127.0.0.1:{p}/", ct)).ToList();
        var found = await Task.WhenAll(tasks);
        return found.Where(f => f != null).Select(f => f!).ToList();
    }

    static async Task<(int code, JsonDocument? json)> Get(HttpClient h, string path, CancellationToken ct)
    {
        try
        {
            using var r = await h.GetAsync(path, ct);
            var text = await r.Content.ReadAsStringAsync(ct);
            JsonDocument? j = null;
            try { j = JsonDocument.Parse(text); } catch { }
            return ((int)r.StatusCode, j);
        }
        catch { return (0, null); }
    }

    /// <summary>What kind of engine answers at this address (also used when the user types an address).</summary>
    public static async Task<DetectedEngine?> IdentifyAsync(string baseUrl, CancellationToken ct, string apiKey = "")
    {
        baseUrl = baseUrl.TrimEnd('/') + "/";
        using var h = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromMilliseconds(1500) };
        if (!string.IsNullOrEmpty(apiKey)) h.DefaultRequestHeaders.Authorization = new("Bearer", apiKey);

        var (hc, health) = await Get(h, "health", ct);
        if (hc == 0)
        {   // nothing listening at all? (some servers have no /health) try the model list before giving up
            var (mc, _) = await Get(h, "v1/models", ct);
            var (tc, _) = await Get(h, "api/tags", ct);
            if (mc == 0 && tc == 0) return null;
        }
        string? service;
        using (health) service = health != null ? OpenAiEngine.Str(health.RootElement, "service") : null;
        if (service is "strata" or "basalt")
        {   // Basalt is a Strata fork: the same /metrics "engine" object (Basalt names its build in "commit")
            var (_, met) = await Get(h, "metrics", ct);
            string ver = "";
            using (met) if (met != null && met.RootElement.TryGetProperty("engine", out var en))
                    ver = OpenAiEngine.Str(en, "version") ?? OpenAiEngine.Str(en, "commit") ?? "";
            return new DetectedEngine(service == "basalt" ? "Basalt" : "Strata", baseUrl, ver, await CountModels(h, ct), "rich live stats");
        }

        var (oc, ov) = await Get(h, "api/version", ct);
        using (ov)
        {
            var (tc, tags) = await Get(h, "api/tags", ct);
            using (tags)
                if (oc == 200 && tc == 200 && tags != null && tags.RootElement.TryGetProperty("models", out var ms))
                    return new DetectedEngine("Ollama", baseUrl, ov != null ? OpenAiEngine.Str(ov.RootElement, "version") ?? "" : "", ms.GetArrayLength(), "");
        }

        var (kc, kv) = await Get(h, "api/extra/version", ct);
        using (kv)
            if (kc == 200 && kv != null && (OpenAiEngine.Str(kv.RootElement, "result") ?? "").Contains("Kobold", StringComparison.OrdinalIgnoreCase))
                return new DetectedEngine("KoboldCpp", baseUrl, OpenAiEngine.Str(kv.RootElement, "version") ?? "", await CountModels(h, ct), "");

        var (lc, lm) = await Get(h, "api/v0/models", ct);
        using (lm)
            if (lc == 200 && lm != null && lm.RootElement.TryGetProperty("data", out var ld))
                return new DetectedEngine("LmStudio", baseUrl, "", ld.GetArrayLength(), "");

        var (sc, sg) = await Get(h, "get_model_info", ct);
        using (sg)
            if (sc == 200 && sg != null && sg.RootElement.TryGetProperty("model_path", out _))
                return new DetectedEngine("SGLang", baseUrl, "", await CountModels(h, ct), "");

        var (pc, props) = await Get(h, "props", ct);
        using (props)
            if (pc == 200 && props != null && (props.RootElement.TryGetProperty("default_generation_settings", out _) || props.RootElement.TryGetProperty("build_info", out _)))
                return new DetectedEngine("LlamaCpp", baseUrl, OpenAiEngine.Str(props.RootElement, "build_info") ?? "", await CountModels(h, ct), "");

        var (vc, vv) = await Get(h, "version", ct);
        var (mc2, models) = await Get(h, "v1/models", ct);
        using (vv) using (models)
        {
            var owned = models != null && models.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array
                ? d.EnumerateArray().Select(x => OpenAiEngine.Str(x, "owned_by") ?? "").FirstOrDefault() ?? "" : "";
            int n = models != null && models.RootElement.TryGetProperty("data", out var d2) && d2.ValueKind == JsonValueKind.Array ? d2.GetArrayLength() : 0;
            if (owned == "vllm" || (vc == 200 && vv != null && vv.RootElement.TryGetProperty("version", out _) && mc2 == 200))
                return new DetectedEngine("Vllm", baseUrl, vv != null ? OpenAiEngine.Str(vv.RootElement, "version") ?? "" : "", n, "");
            if (mc2 == 200) return new DetectedEngine("OpenAI", baseUrl, "", n, "OpenAI-compatible");
            if (mc2 == 401 || mc2 == 403) return new DetectedEngine("OpenAI", baseUrl, "", 0, "needs an API key");
        }
        return null;
    }

    static async Task<int> CountModels(HttpClient h, CancellationToken ct)
    {
        var (c, j) = await Get(h, "v1/models", ct);
        using (j) return c == 200 && j != null && j.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array ? d.GetArrayLength() : 0;
    }
}
