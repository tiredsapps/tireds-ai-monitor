using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIMonitor.Services.Shootout;

public sealed record CatalogFile(string Path, long Size, string Sha256);

/// <summary>One approved download: a model (from a known Hugging Face publisher, pinned to a revision) or an engine
/// release (from the engine's own GitHub project). URLs are never stored: they're built from repo + revision + path,
/// and only for repos on the allow-lists below.</summary>
public sealed class CatalogEntry
{
    public string Id = "", Kind = "", Name = "", Repo = "", Revision = "", Format = "", Quant = "", License = "", Params = "", Note = "", Needs = "", EngineKind = "";
    public bool IsEngine;
    public int? Context;
    public long? KvBytesPerToken;
    public List<string> Engines = new();
    public List<CatalogFile> Files = new();
    public long Size => Files.Sum(f => f.Size);
    public string Publisher => Repo.Split('/')[0];

    public string UrlOf(CatalogFile f) => IsEngine
        ? $"https://github.com/{Repo}/releases/download/{Uri.EscapeDataString(Revision)}/{Uri.EscapeDataString(f.Path)}"
        : $"https://huggingface.co/{Repo}/resolve/{Revision}/{string.Join('/', f.Path.Split('/').Select(Uri.EscapeDataString))}";
}

public sealed class Catalog
{
    /// <summary>Hugging Face publishers whose models may be on the list: the makers themselves and well-known quantizers.</summary>
    public static readonly HashSet<string> Publishers = new(StringComparer.OrdinalIgnoreCase)
    {
        "unsloth", "bartowski", "ggml-org", "lmstudio-community", "Qwen", "google", "mistralai", "meta-llama", "microsoft", "openai",
        "nvidia", "deepseek-ai", "ibm-granite", "allenai", "HuggingFaceTB",
    };
    /// <summary>The only GitHub projects engines may come from: each engine's own.</summary>
    public static readonly Dictionary<string, string> EngineRepos = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ggml-org/llama.cpp"] = "LlamaCpp", ["ollama/ollama"] = "Ollama", ["jesdga95/basalt"] = "Basalt", ["Niko1221/Strata"] = "Strata",
    };

    public int Version; public string Updated = "", Source = "built in";
    public List<CatalogEntry> Models = new(), Engines = new();
    public List<string> Rejected = new();          // entries dropped because they broke a rule (shown in the log, never downloaded)
    public IEnumerable<CatalogEntry> All => Models.Concat(Engines);

    public static string BuiltInPath => Path.Combine(AppContext.BaseDirectory, "assets", "shootout", "shootout-catalog.json");
    public static string UpdatedPath => Path.Combine(Paths.Data, "shootout", "shootout-catalog.json");

    /// <summary>The list to use: the newer of the built-in one and the last update fetched from the maintainer's GitHub.</summary>
    public static Catalog Load()
    {
        var b = Parse(File.Exists(BuiltInPath) ? File.ReadAllText(BuiltInPath) : "{}", "built in");
        if (File.Exists(UpdatedPath))
        {
            var u = Parse(File.ReadAllText(UpdatedPath), "updated from " + Profile.S.ShootoutCatalogUrl);
            if (u.Version > b.Version) return u;
        }
        return b;
    }

    static readonly Regex Sha = new("^[0-9a-f]{64}$"), Rev = new("^[0-9a-f]{40}$"), SafePath = new(@"^[A-Za-z0-9._\-]+(/[A-Za-z0-9._\-]+)*$");

    public static Catalog Parse(string json, string source)
    {
        var c = new Catalog { Source = source };
        JsonObject root; try { root = JsonNode.Parse(json) as JsonObject ?? new(); } catch { return c; }
        c.Version = root["version"]?.GetValue<int>() ?? 0; c.Updated = root["updated"]?.ToString() ?? "";
        foreach (var m in root["models"] as JsonArray ?? new())
        {
            var e = new CatalogEntry
            {
                Id = S(m, "id"), Name = S(m, "name"), Repo = S(m, "repo"), Revision = S(m, "revision"), Format = S(m, "format"), Quant = S(m, "quant"),
                License = S(m, "license"), Params = S(m, "params"), Note = S(m, "note"), Kind = "model",
                Context = m?["context"]?.GetValue<int?>(), KvBytesPerToken = m?["kv_bytes_per_token"]?.GetValue<long?>(),
            };
            foreach (var x in m?["engines"] as JsonArray ?? new()) e.Engines.Add(x!.ToString());
            foreach (var f in m?["files"] as JsonArray ?? new()) e.Files.Add(new CatalogFile(S(f, "path"), f?["size"]?.GetValue<long>() ?? 0, S(f, "sha256").ToLowerInvariant()));
            if (Check(e) is { } why) c.Rejected.Add($"{e.Id}: {why}"); else c.Models.Add(e);
        }
        foreach (var m in root["engines"] as JsonArray ?? new())
        {
            var e = new CatalogEntry
            {
                Id = S(m, "id"), Name = S(m, "name"), Repo = S(m, "repo"), Revision = S(m, "tag"), License = S(m, "license"), Needs = S(m, "needs"),
                EngineKind = S(m, "kind"), Kind = "engine", IsEngine = true, Format = "engine",
            };
            foreach (var f in m?["files"] as JsonArray ?? new()) e.Files.Add(new CatalogFile(S(f, "name"), f?["size"]?.GetValue<long>() ?? 0, S(f, "sha256").ToLowerInvariant()));
            if (Check(e) is { } why) c.Rejected.Add($"{e.Id}: {why}"); else c.Engines.Add(e);
        }
        return c;
    }

    static string S(JsonNode? n, string k) => n?[k]?.ToString() ?? "";

    /// <summary>Why an entry breaks the rules (null = fine): unknown publisher or repo, no checksum, an odd path, no license.</summary>
    public static string? Check(CatalogEntry e)
    {
        if (e.Id.Length == 0 || e.Files.Count == 0) return "no id or no files";
        if (e.License.Length == 0) return "no license given";
        if (e.Files.Any(f => !Sha.IsMatch(f.Sha256))) return "a file has no SHA-256 checksum";
        if (e.Files.Any(f => f.Size <= 0)) return "a file has no size";
        if (e.Files.Any(f => !SafePath.IsMatch(f.Path) || f.Path.Contains(".."))) return "a file path isn't plain";
        if (e.IsEngine)
        {
            if (!EngineRepos.TryGetValue(e.Repo, out var kind)) return $"{e.Repo} isn't an engine's own GitHub project";
            if (kind != e.EngineKind) return $"{e.Repo} is {kind}, not {e.EngineKind}";
            if (!Regex.IsMatch(e.Revision, @"^[A-Za-z0-9._\-]+$")) return "odd release tag";
            if (e.Files.Any(f => f.Path.Contains('/') || !f.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))) return "engine files must be release .zip files";
        }
        else
        {
            var parts = e.Repo.Split('/');
            if (parts.Length != 2 || !Publishers.Contains(parts[0])) return $"{e.Publisher} isn't a known model publisher";
            if (!Rev.IsMatch(e.Revision)) return "not pinned to a revision";
            if (e.Files.Any(f => !f.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && !f.Path.EndsWith(".basalt", StringComparison.OrdinalIgnoreCase))) return "model files must be .gguf or .basalt";
        }
        return null;
    }

    /// <summary>Fetch the maintainer's newer list (only from the address in settings; HTTPS on GitHub only). It replaces
    /// the list as a whole and only when it is newer and every entry passes the same rules.</summary>
    public static async Task<string> UpdateAsync(CancellationToken ct)
    {
        var url = Profile.S.ShootoutCatalogUrl.Trim();
        if (url.Length == 0) return "no update address set";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Host is not ("raw.githubusercontent.com" or "github.com"))
            return "the update address must be an https address on GitHub";
        try
        {
            using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("TiredsAIMonitor-Shootout");
            var text = await h.GetStringAsync(u, ct);
            var c = Parse(text, "update");
            var cur = Load();
            if (c.Rejected.Count > 0) return "the update was refused: " + string.Join("; ", c.Rejected);
            if (c.Version <= cur.Version) return $"already up to date (version {cur.Version})";
            Directory.CreateDirectory(Path.GetDirectoryName(UpdatedPath)!);
            File.WriteAllText(UpdatedPath, text);
            return $"updated to version {c.Version}";
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { return "couldn't check: " + ex.Message; }
    }

    /// <summary>Will this model run here? (fits, why). Judged on the model's files plus a 32K conversation against the
    /// card's memory plus most of the RAM.</summary>
    public static (bool fits, string why) Fits(long modelBytes, long? kvPerToken, long vram, long ramTotal)
    {
        double gb(long b) => b / 1073741824.0;
        long kv = (kvPerToken ?? 65536) * 32768;
        long need = modelBytes + kv + (1L << 30);
        long have = vram + (long)(ramTotal * 0.75) - (4L << 30);
        if (need > have) return (false, $"too big for this PC: needs about {gb(need):0} GB, and about {gb(Math.Max(0, have)):0} GB is free for AI ({gb(vram):0} GB on the card + {gb(ramTotal):0} GB RAM, less what Windows needs)");
        if (need > vram) return (true, $"fits, partly from RAM (slower): {gb(need):0} GB vs {gb(vram):0} GB on the card");
        return (true, $"fits on the card ({gb(need):0} of {gb(vram):0} GB)");
    }
}
