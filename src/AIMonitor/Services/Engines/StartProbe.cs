using System.Text;
using System.Text.Json;

namespace AIMonitor.Services.Engines;

/// <summary>One look at an engine that is starting: is anything answering yet, is the model loaded, does it report a
/// load fraction, and (Strata) which load step its log is on.</summary>
public sealed record StartState(bool Answering, bool? Loaded, double? Progress, string? Step, string Raw);

public static class StartProbe
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    public static async Task<StartState> ProbeAsync(IEngine e, CancellationToken ct)
    {
        var baseUrl = e.BaseUrl.TrimEnd('/') + "/";
        // a closed port on Windows takes ~2 s to refuse: check it quickly first
        if (!await PortOpenAsync(baseUrl, ct)) return new StartState(false, null, null, e.Kind == "Strata" ? StrataStep() : null, "port closed");
        // Ollama has no /health: its version answers as soon as it's up, and models load on first use
        var path = e.Kind == "Ollama" ? "api/version" : "health";
        int code = 0; string body = "";
        try
        {
            using var r = await Http.GetAsync(baseUrl + path, ct);
            code = (int)r.StatusCode; body = await r.Content.ReadAsStringAsync(ct);
        }
        catch { }
        if (code == 0 && e.Kind != "Ollama")
        {   // some servers have no /health: a model list means it's up
            try { using var r = await Http.GetAsync(baseUrl + "v1/models", ct); code = (int)r.StatusCode; } catch { }
        }
        bool answering = code != 0;
        bool? loaded = code == 0 ? null : code == 200;           // llama.cpp answers 503 while it loads
        double? progress = null;
        try
        {
            using var j = JsonDocument.Parse(body);
            var root = j.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("loaded", out var l) && l.ValueKind is JsonValueKind.True or JsonValueKind.False) loaded = l.GetBoolean() && code == 200;
                if (root.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String && s.GetString() is "loading" or "starting") loaded = false;
                foreach (var k in new[] { "progress", "load_progress", "loading_progress" })
                    if (root.TryGetProperty(k, out var p) && p.ValueKind == JsonValueKind.Number)
                    { var v = p.GetDouble(); progress = v > 1 ? v / 100 : v; break; }
            }
        }
        catch { }
        return new StartState(answering, loaded, progress, e.Kind == "Strata" ? StrataStep() : null, $"{code} {(body.Length > 300 ? body[..300] : body)}");
    }

    public static async Task<bool> PortOpenAsync(string baseUrl, CancellationToken ct)
    {
        try
        {
            var u = new Uri(baseUrl);
            using var c = new System.Net.Sockets.TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(400);
            await c.ConnectAsync(u.Host, u.Port, cts.Token);
            return true;
        }
        catch { return false; }
    }

    public static string StrataLogDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Strata", "launch");

    /// <summary>The engine log of the newest Strata launch (the one being started).</summary>
    public static string? StrataLog()
    {
        if (!Directory.Exists(StrataLogDir)) return null;
        return new DirectoryInfo(StrataLogDir).GetFiles("*.engine.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
    }

    /// <summary>The newest launch file's model files, in bytes (for "Loading model · 37 GB").</summary>
    public static long? StrataModelBytes()
    {
        if (!Directory.Exists(StrataLogDir)) return null;
        var f = new DirectoryInfo(StrataLogDir).GetFiles("*.json").Where(x => !x.Name.EndsWith(".choices.json", StringComparison.OrdinalIgnoreCase))
                                               .OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
        var l = f == null ? null : StrataLaunch.Load(Path.GetFileNameWithoutExtension(f.Name));
        if (l == null || l.ModelFiles.Count == 0) return null;
        return l.ModelFiles.Sum(p => { try { return new FileInfo(p).Length; } catch { return 0L; } });
    }

    static long _since;   // log length when this start began: only lines written after it count
    public static void MarkStrataLogStart() { try { _since = StrataLog() is { } p ? new FileInfo(p).Length : 0; } catch { _since = 0; } }

    /// <summary>The last line Strata wrote since the start began, without its "strata generate:" prefix.</summary>
    static string? StrataStep()
    {
        try
        {
            var p = StrataLog(); if (p == null) return null;
            using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < _since) _since = 0;                        // a new log replaced the old one
            var from = Math.Max(_since, fs.Length - 4096);
            fs.Seek(from, SeekOrigin.Begin);
            var buf = new byte[fs.Length - from]; fs.ReadExactly(buf);
            var lines = Encoding.UTF8.GetString(buf).Split('\n').Select(x => x.TrimEnd('\r')).Where(x => x.Length > 0 && !char.IsWhiteSpace(x[0])).ToList();
            var last = lines.LastOrDefault(); if (last == null) return null;
            var colon = last.IndexOf(": ", StringComparison.Ordinal);
            if (last.StartsWith("strata", StringComparison.OrdinalIgnoreCase) && colon > 0 && colon < 30) last = last[(colon + 2)..];
            return last.Length > 110 ? last[..107] + "…" : last;
        }
        catch { return null; }
    }
}
