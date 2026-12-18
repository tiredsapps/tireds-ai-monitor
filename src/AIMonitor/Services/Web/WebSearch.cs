using System.Diagnostics;
using System.Text.Json;
using AIMonitor.Services.Engines;

namespace AIMonitor.Services.Web;

public sealed record SearchHit(string Title, string Url, string Snippet);

/// <summary>Web search for the chat's web_search tool. Only the query leaves this PC (and it's shown in the chat).
/// Backends: SearXNG running on this PC (free, no account; default http://127.0.0.1:8888, started hidden by AI Monitor if a
/// start command is set), or the Brave Search API with the user's own key (stored encrypted with DPAPI).</summary>
public static class WebSearch
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    static Process? _started;
    static readonly SemaphoreSlim _startLock = new(1, 1);

    public static string BackendName => Profile.S.SearchBackend == "brave" ? "Brave Search API" : "SearXNG";

    public static async Task<List<SearchHit>> SearchAsync(string query, Action<string> progress, CancellationToken ct)
    {
        query = query.Trim();
        if (query.Length > 300) query = query[..300];
        return Profile.S.SearchBackend == "brave" ? await Brave(query, ct) : await Searx(query, progress, ct);
    }

    // ---------- SearXNG ----------
    static string SearxBase => (Profile.S.SearxUrl.Length > 0 ? Profile.S.SearxUrl : "http://127.0.0.1:8888").TrimEnd('/');

    public static async Task<bool> SearxUpAsync(CancellationToken ct)
    {
        try { using var r = await Http.GetAsync(SearxBase + "/healthz", ct); return r.IsSuccessStatusCode; } catch { return false; }
    }

    static async Task<List<SearchHit>> Searx(string query, Action<string> progress, CancellationToken ct)
    {
        if (!await SearxUpAsync(ct)) await StartSearxAsync(progress, ct);
        var url = $"{SearxBase}/search?q={Uri.EscapeDataString(query)}&format=json&language=en-US&safesearch=0";
        using var resp = await Http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) throw new Exception($"SearXNG answered {(int)resp.StatusCode}" + ((int)resp.StatusCode == 403 ? " (is \"json\" in search: formats in its settings.yml?)" : ""));
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var list = new List<SearchHit>();
        if (doc.RootElement.TryGetProperty("results", out var res))
            foreach (var r in res.EnumerateArray())
            {
                var u = OpenAiEngine.Str(r, "url") ?? "";
                if (u.Length == 0 || list.Any(x => x.Url == u)) continue;
                list.Add(new SearchHit(OpenAiEngine.Str(r, "title") ?? u, u, (OpenAiEngine.Str(r, "content") ?? "").Trim()));
                if (list.Count >= 8) break;
            }
        return list;
    }

    static async Task StartSearxAsync(Action<string> progress, CancellationToken ct)
    {
        var cmd = Profile.S.SearxStartCommand;
        if (cmd.Length == 0) throw new Exception($"SearXNG isn't running at {SearxBase} (and no start command is set in Settings > Web).");
        await _startLock.WaitAsync(ct);
        try
        {
            if (await SearxUpAsync(ct)) return;
            progress("Starting the search engine (SearXNG)…");
            if (_started == null || _started.HasExited)
            {
                // as the engine's start command: its own minimized console window; what it prints goes to <data>\searxng.log
                // (like start-ai.log), for when it fails
                var logPath = System.IO.Path.Combine(Paths.Data, "searxng.log");
                File.WriteAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} start: {cmd}\n");
                _started = AIMonitor.Commands.Cmd.Start(AIMonitor.Commands.Cmd.VisibleShell($"{cmd} >> \"{logPath}\" 2>&1", $"Tired's AI Monitor: search engine (SearXNG)"), "start the search engine");
            }
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(60))
            {
                if (await SearxUpAsync(ct)) return;
                if (_started is { HasExited: true }) throw new Exception("SearXNG's start command ended without starting it.");
                await Task.Delay(500, ct);
            }
            throw new Exception("SearXNG didn't start within a minute.");
        }
        finally { _startLock.Release(); }
    }

    /// <summary>On close: stop SearXNG if this app started it.</summary>
    public static void StopIfStarted()
    {
        try { if (_started is { HasExited: false }) _started.Kill(entireProcessTree: true); } catch { }
    }

    // ---------- Brave Search API (needs the user's own key) ----------
    static async Task<List<SearchHit>> Brave(string query, CancellationToken ct)
    {
        var key = Profile.S.BraveKey;
        if (key.Length == 0) throw new Exception("No Brave Search API key is saved (Settings > Web).");
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.search.brave.com/res/v1/web/search?q={Uri.EscapeDataString(query)}&count=8");
        req.Headers.Add("Accept", "application/json"); req.Headers.Add("X-Subscription-Token", key);
        using var resp = await Http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) throw new Exception($"Brave Search answered {(int)resp.StatusCode}");
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var list = new List<SearchHit>();
        if (doc.RootElement.TryGetProperty("web", out var web) && web.TryGetProperty("results", out var res))
            foreach (var r in res.EnumerateArray())
                list.Add(new SearchHit(OpenAiEngine.Str(r, "title") ?? "", OpenAiEngine.Str(r, "url") ?? "",
                    System.Text.RegularExpressions.Regex.Replace(OpenAiEngine.Str(r, "description") ?? "", "<[^>]+>", "")));
        return list.Where(h => h.Url.Length > 0).Take(8).ToList();
    }
}
