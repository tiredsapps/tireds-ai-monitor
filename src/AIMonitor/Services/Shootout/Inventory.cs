using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIMonitor.Services.Shootout;

/// <summary>An engine the Shootout can start by itself (not just talk to): its program, version and where it came from.</summary>
public sealed class EngineInstall
{
    public string Kind = "", Exe = "", Version = "", Source = "installed";   // installed | downloaded
    public string? CatalogId;                                                // set for a Shootout download
    public string Id => Kind + "|" + Exe.ToLowerInvariant();
    public string Name => Kind switch { "LlamaCpp" => "llama.cpp", "Strata" => "Strata", "Basalt" => "Basalt", "Ollama" => "Ollama", _ => Kind };
    public string Label => $"{Name} {Version}".Trim() + (Source == "downloaded" ? " (test download)" : "");
    public string Loads => Kind switch
    {
        "LlamaCpp" => "GGUF", "Ollama" => "Ollama models, GGUF (imported for the test)", "Strata" => "Strata presets", "Basalt" => "Basalt packs (NVFP4)", _ => "",
    };
}

/// <summary>A model the Shootout can test: a file (or set of shards) on disk, a Strata preset, an Ollama model, or a
/// catalog entry that would be downloaded first.</summary>
public sealed class ModelItem
{
    public string Id = "", Name = "", Format = "", Quant = "", Path = "";
    public List<string> Files = new();
    public long SizeBytes;
    public int? MaxContext;
    public long? KvBytesPerToken;
    public string? Problem;            // why it can't run at all (files missing, incomplete shards)
    public string? CatalogId;          // not on disk yet: downloaded by the Shootout first
    public bool Downloaded;            // on disk because the Shootout downloaded it
    public string? StrataPreset, OllamaName, License, Publisher;
    public string SizeText => SizeBytes <= 0 ? "" : SizeBytes >= 1L << 30 ? $"{SizeBytes / 1073741824.0:0.0} GB" : $"{SizeBytes / 1048576.0:0} MB";
}

public static class Inventory
{
    public const string FmtGguf = "GGUF", FmtStrata = "Strata preset", FmtBasalt = "Basalt (NVFP4)", FmtOllama = "Ollama";
    public const string OllamaImportPrefix = "aimon-shootout-";

    /// <summary>Can this engine load this model? (false, reason) in plain words when not.</summary>
    public static (bool ok, string why) Compat(EngineInstall e, ModelItem m)
    {
        if (m.Problem != null) return (false, m.Problem);
        return e.Kind switch
        {
            "LlamaCpp" => m.Format == FmtGguf ? (true, "") : (false, $"llama.cpp can't load {Fmt(m)}"),
            "Ollama" => m.Format is FmtGguf or FmtOllama ? (true, "") : (false, $"Ollama can't load {Fmt(m)}"),
            "Strata" => m.Format == FmtStrata ? (true, "") : (false, m.Format == FmtGguf ? "Strata runs its own saved presets: set this GGUF up in Strata first" : $"Strata can't load {Fmt(m)}"),
            "Basalt" => m.Format == FmtBasalt ? (true, "") : (false, $"Basalt can't load {Fmt(m)}"),
            _ => (false, "the Shootout can't start this engine"),
        };
    }

    static string Fmt(EngineInstall e) => e.Name;
    static string Fmt(ModelItem m) => m.Format switch { FmtGguf => "GGUF", FmtStrata => "a Strata preset", FmtBasalt => "Basalt packs", FmtOllama => "Ollama's own models", _ => m.Format };

    // ---------------- engines ----------------

    static IEnumerable<string> DriveRoots() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName);

    static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string LocalApp => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Files named <paramref name="exe"/> under the roots, at most <paramref name="depth"/> folders down.</summary>
    static IEnumerable<string> FindExe(IEnumerable<string> roots, string exe, int depth)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(Directory.Exists))
        {
            var q = new Queue<(string dir, int d)>(); q.Enqueue((root, 0));
            while (q.Count > 0)
            {
                var (dir, d) = q.Dequeue();
                string[] files = Array.Empty<string>(), dirs = Array.Empty<string>();
                try { files = Directory.GetFiles(dir, exe); if (d < depth) dirs = Directory.GetDirectories(dir); } catch { }
                foreach (var f in files) if (seen.Add(System.IO.Path.GetFullPath(f))) yield return System.IO.Path.GetFullPath(f);
                foreach (var sub in dirs)
                {
                    var n = System.IO.Path.GetFileName(sub);
                    if (n.StartsWith('.') || n is "node_modules" or "src" or "__pycache__" or "venv" or ".venv" or "models") continue;
                    q.Enqueue((sub, d + 1));
                }
            }
        }
    }

    static IEnumerable<string> OnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Where(p => p.Length > 0)
            .Select(p => { try { return System.IO.Path.Combine(p.Trim('"'), exe); } catch { return ""; } }).Where(File.Exists);

    public static string EnginesCache => System.IO.Path.Combine(Downloads.CacheFolder, "engines");

    public static async Task<List<EngineInstall>> FindEnginesAsync(CancellationToken ct)
    {
        var list = new List<EngineInstall>();
        var extra = Profile.S.ShootoutEnginePaths.Where(File.Exists).ToList();
        var roots = DriveRoots().SelectMany(r => new[] { System.IO.Path.Combine(r, "AI"), System.IO.Path.Combine(r, "llama.cpp"), System.IO.Path.Combine(r, "llama") })
            .Concat(new[] { System.IO.Path.Combine(Home, "llama.cpp"), System.IO.Path.Combine(LocalApp, "llama.cpp"), EnginesCache }).ToList();

        // llama.cpp: llama-server.exe
        foreach (var exe in extra.Where(p => p.EndsWith("llama-server.exe", StringComparison.OrdinalIgnoreCase))
                     .Concat(OnPath("llama-server.exe")).Concat(FindExe(roots, "llama-server.exe", 3)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var (_, o) = await RunAsync(exe, "--version", 15, ct);
            var b = Regex.Match(o, @"build[:\s]+(\d+)", RegexOptions.IgnoreCase);
            if (!b.Success) continue;                       // not a working build (missing DLLs etc.)
            list.Add(new EngineInstall { Kind = "LlamaCpp", Exe = exe, Version = "b" + b.Groups[1].Value });
        }

        // Basalt: bin\basalt.exe
        foreach (var exe in extra.Where(p => p.EndsWith("basalt.exe", StringComparison.OrdinalIgnoreCase))
                     .Concat(FindExe(DriveRoots().Select(r => System.IO.Path.Combine(r, "AI", "basalt")).Concat(DriveRoots().Select(r => System.IO.Path.Combine(r, "basalt")))
                         .Append(System.IO.Path.Combine(LocalApp, "basalt")).Append(EnginesCache), "basalt.exe", 3)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var v = Regex.Match(exe, @"basalt-v?(\d+\.\d+\.\d+)", RegexOptions.IgnoreCase);
            var ver = v.Success ? "v" + v.Groups[1].Value : "";
            if (ver.Length == 0) { var (_, o) = await RunAsync(exe, "--version", 15, ct); var m = Regex.Match(o, @"(\d+\.\d+\.\d+)"); ver = m.Success ? "v" + m.Value : "?"; }
            list.Add(new EngineInstall { Kind = "Basalt", Exe = exe, Version = ver });
        }

        // Ollama
        foreach (var exe in extra.Where(p => p.EndsWith("ollama.exe", StringComparison.OrdinalIgnoreCase))
                     .Concat(new[] { System.IO.Path.Combine(LocalApp, "Programs", "Ollama", "ollama.exe") }.Where(File.Exists))
                     .Concat(OnPath("ollama.exe")).Concat(FindExe(new[] { EnginesCache }, "ollama.exe", 3)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var (_, o) = await RunAsync(exe, "--version", 15, ct);
            var m = Regex.Match(o, @"(\d+\.\d+\.\d+)");
            if (!m.Success) continue;
            list.Add(new EngineInstall { Kind = "Ollama", Exe = exe, Version = m.Value });
        }

        // Strata: its command line (presets are its models)
        var strata = Profile.StrataCli();
        if (strata.Length > 0 && File.Exists(strata))
        {
            string ver = "";
            try
            {
                var engines = await StrataVersions.FromSettings().EnginesAsync(ct);
                ver = engines.FirstOrDefault(e => e.Active)?.Version ?? engines.FirstOrDefault()?.Version ?? "";
            }
            catch { }
            list.Add(new EngineInstall { Kind = "Strata", Exe = strata, Version = ver });
        }

        foreach (var e in list)
            if (e.Exe.StartsWith(EnginesCache, StringComparison.OrdinalIgnoreCase))
            { e.Source = "downloaded"; e.CatalogId = Downloads.Manifest().FirstOrDefault(d => e.Exe.StartsWith(d.Path, StringComparison.OrdinalIgnoreCase))?.CatalogId; }
        return list;
    }

    public static async Task<(int code, string output)> RunAsync(string exe, string args, int timeoutS, CancellationToken ct, Dictionary<string, string>? env = null)
    {
        try
        {
            var psi = AIMonitor.Commands.Cmd.Captured(exe, args);
            if (env != null) foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
            using var p = AIMonitor.Commands.Cmd.Start(psi, "Shootout")!;
            var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromSeconds(timeoutS));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } return (-1, ""); }
            return (p.ExitCode, (await o) + (await e));
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }

    // ---------------- models ----------------

    /// <summary>The folders searched for model files: the user's own list, the usual places, and the Shootout's cache.</summary>
    public static List<string> ModelFolders()
    {
        var l = new List<string>(Profile.S.ShootoutModelFolders);
        foreach (var r in DriveRoots()) { l.Add(System.IO.Path.Combine(r, "AI", "models")); l.Add(System.IO.Path.Combine(r, "models")); }
        l.Add(System.IO.Path.Combine(Home, "models"));
        l.Add(System.IO.Path.Combine(Home, ".lmstudio", "models"));
        l.Add(System.IO.Path.Combine(Home, ".cache", "lm-studio", "models"));
        l.Add(System.IO.Path.Combine(Downloads.CacheFolder, "models"));
        if (Profile.S.ShootoutKeepModelsFolder.Length > 0) l.Add(Profile.S.ShootoutKeepModelsFolder);
        return l.Where(Directory.Exists).Select(System.IO.Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A folder of Strata's own prepared files (trunk, expert profile): its models are Strata presets, not GGUFs to load elsewhere.</summary>
    static bool IsStrataFolder(string dir)
    {
        try { return Directory.EnumerateFiles(dir, "*.prepared.json").Any() || Directory.EnumerateFiles(dir, "expert-profile*.bin").Any(); } catch { return false; }
    }

    public static List<ModelItem> FindModels(IEnumerable<EngineInstall> engines)
    {
        var list = new List<ModelItem>();
        var folders = ModelFolders();
        // Basalt configs name their packs: their folders count too
        foreach (var b in engines.Where(e => e.Kind == "Basalt"))
            foreach (var cfg in BasaltConfigs(b))
                foreach (var m in BasaltConfigModels(cfg))
                    if (File.Exists(m) && System.IO.Path.GetDirectoryName(m) is { } d) folders.Add(d);
        folders = folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in folders)
        {
            var q = new Queue<(string dir, int d)>(); q.Enqueue((f, 0));
            while (q.Count > 0)
            {
                var (dir, depth) = q.Dequeue();
                if (depth > 0 && IsStrataFolder(dir)) continue;
                try
                {
                    foreach (var x in Directory.EnumerateFiles(dir)) if (x.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || x.EndsWith(".basalt", StringComparison.OrdinalIgnoreCase)) files.Add(System.IO.Path.GetFullPath(x));
                    if (depth < 4) foreach (var s in Directory.EnumerateDirectories(dir)) if (!System.IO.Path.GetFileName(s).StartsWith('.')) q.Enqueue((s, depth + 1));
                }
                catch { }
            }
        }

        var splitRx = new Regex(@"^(?<base>.+)-(?<no>\d{5})-of-(?<n>\d{5})\.gguf$", RegexOptions.IgnoreCase);
        foreach (var path in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var name = System.IO.Path.GetFileName(path);
            if (path.EndsWith(".basalt", StringComparison.OrdinalIgnoreCase))
            {
                var bn = System.IO.Path.GetFileNameWithoutExtension(path);
                list.Add(new ModelItem
                {
                    Id = "file:" + path.ToLowerInvariant(), Name = bn, Format = FmtBasalt, Path = path, Files = { path }, SizeBytes = new FileInfo(path).Length,
                    Quant = Regex.IsMatch(bn, "nvfp4", RegexOptions.IgnoreCase) ? "NVFP4" : GgufInfo.Quant(bn, null), MaxContext = 131072,
                });
                continue;
            }
            var lower = name.ToLowerInvariant();
            if (lower.StartsWith("mmproj") || lower.StartsWith("mtp-") || lower.StartsWith("dflash") || lower.Contains("vocab")) continue;
            long size; try { size = new FileInfo(path).Length; } catch { continue; }
            var sm = splitRx.Match(name);
            if (sm.Success && sm.Groups["no"].Value != "00001") continue;              // the first shard stands for the set
            if (!sm.Success && size < 100L << 20) continue;                            // tiny: a vocab or test file
            var g = GgufInfo.Read(path);
            if (g == null || g.IsAdapterOrProjector) continue;
            var item = new ModelItem
            {
                Id = "file:" + path.ToLowerInvariant(), Format = FmtGguf, Path = path, Files = { path },
                Name = sm.Success ? sm.Groups["base"].Value : System.IO.Path.GetFileNameWithoutExtension(path),
                Quant = GgufInfo.Quant(name, g.FileType), MaxContext = g.ContextLength, KvBytesPerToken = g.KvBytesPerToken,
            };
            item.SizeBytes = size;
            if (sm.Success)
            {
                int n = int.Parse(sm.Groups["n"].Value);
                for (int i = 2; i <= n; i++)
                {
                    var p = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, $"{sm.Groups["base"].Value}-{i:D5}-of-{n:D5}.gguf");
                    if (File.Exists(p)) { item.Files.Add(p); item.SizeBytes += new FileInfo(p).Length; }
                    else item.Problem = $"incomplete: shard {i} of {n} is missing";
                }
            }
            item.Downloaded = Downloads.IsDownloaded(path);
            list.Add(item);
        }

        // Strata presets (Strata's models): launch files whose model files are all still there
        var launchDir = System.IO.Path.Combine(LocalApp, "Strata", "launch");
        if (engines.Any(e => e.Kind == "Strata") && Directory.Exists(launchDir))
            foreach (var f in Directory.GetFiles(launchDir, "*.json").Where(x => !x.EndsWith(".choices.json", StringComparison.OrdinalIgnoreCase)))
            {
                var preset = System.IO.Path.GetFileNameWithoutExtension(f);
                var l = StrataLaunch.Load(preset);
                if (l == null) continue;
                var item = new ModelItem
                {
                    Id = "strata:" + preset, Name = l.DisplayName.Length > 0 ? l.DisplayName : preset, Format = FmtStrata, StrataPreset = preset,
                    Quant = l.Quant, Path = f, Files = l.ModelFiles.ToList(),
                };
                var wanted = new List<string>();
                for (int i = 0; i + 1 < l.Args.Count; i++)
                    if (l.Args[i] is "--native" or "--ple-gguf" or "--expert-profile" or "--native-dense-gguf") wanted.Add(l.Args[i + 1]);
                var missing = wanted.Where(w => !File.Exists(w)).ToList();
                if (missing.Count > 0 || wanted.Count == 0 && l.ModelFiles.Count == 0)
                    item.Problem = missing.Count > 0 ? $"its model files are gone ({System.IO.Path.GetFileName(missing[0])})" : "no model files named in the preset";
                item.SizeBytes = l.ModelFiles.Distinct(StringComparer.OrdinalIgnoreCase).Sum(p => { try { return new FileInfo(p).Length; } catch { return 0L; } });
                var mc = l.Args.IndexOf("--max-context");
                if (mc >= 0 && mc + 1 < l.Args.Count && int.TryParse(l.Args[mc + 1], out var ctx)) item.MaxContext = ctx;
                list.Add(item);
            }

        // Ollama's own models (from its manifest folder: works with Ollama stopped)
        if (engines.Any(e => e.Kind == "Ollama")) list.AddRange(OllamaModels());
        return list;
    }

    public static IEnumerable<string> BasaltConfigs(EngineInstall b)
    {
        // basalt_config.json next to the release folder (e.g. C:\basalt\basalt_config.json) or inside it
        var bin = System.IO.Path.GetDirectoryName(b.Exe)!; var rel = System.IO.Path.GetDirectoryName(bin)!; var parent = System.IO.Path.GetDirectoryName(rel);
        foreach (var d in new[] { rel, parent }.Where(x => x != null))
        {
            string[] fs; try { fs = Directory.GetFiles(d!, "*config*.json"); } catch { continue; }
            foreach (var f in fs) if (!f.EndsWith(".totals.json", StringComparison.OrdinalIgnoreCase)) yield return f;
        }
    }

    public static JsonObject? ReadJsonc(string path)
    {
        try
        {
            var text = string.Join("\n", File.ReadAllLines(path).Where(l => !l.TrimStart().StartsWith("//")));
            return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        }
        catch { return null; }
    }

    static IEnumerable<string> BasaltConfigModels(string cfg)
    {
        if (ReadJsonc(cfg)?["models"] is not JsonArray ms) yield break;
        foreach (var m in ms) if (m?["model"]?.ToString() is { Length: > 0 } p) yield return p.Replace('/', '\\');
    }

    static string OllamaModelsDir => Environment.GetEnvironmentVariable("OLLAMA_MODELS") is { Length: > 0 } d ? d : System.IO.Path.Combine(Home, ".ollama", "models");

    static IEnumerable<ModelItem> OllamaModels()
    {
        var man = System.IO.Path.Combine(OllamaModelsDir, "manifests");
        if (!Directory.Exists(man)) yield break;
        foreach (var f in Directory.EnumerateFiles(man, "*", SearchOption.AllDirectories))
        {
            var rel = System.IO.Path.GetRelativePath(man, f).Split('\\');
            if (rel.Length < 4) continue;
            var ns = rel[1] == "library" ? "" : rel[1] + "/";
            var name = $"{ns}{rel[2]}:{rel[3]}";
            if (rel[2].StartsWith(OllamaImportPrefix)) continue;     // the Shootout's own temporary imports
            long size = 0;
            try { if (JsonNode.Parse(File.ReadAllText(f))?["layers"] is JsonArray ls) size = ls.Sum(x => x?["size"]?.GetValue<long>() ?? 0); } catch { }
            yield return new ModelItem { Id = "ollama:" + name, Name = name, Format = FmtOllama, OllamaName = name, SizeBytes = size, Quant = GgufInfo.Quant(rel[3], null) };
        }
    }
}
