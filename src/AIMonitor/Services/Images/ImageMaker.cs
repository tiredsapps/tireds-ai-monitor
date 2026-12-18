using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIMonitor.Services.Engines;

namespace AIMonitor.Services.Images;

public sealed record MadeImage(string Path, string Engine, string Model, int Width, int Height, double Seconds, string Prompt);

/// <summary>Makes pictures with an image engine on this PC (127.0.0.1 only): SwarmUI, ComfyUI or Automatic1111/Forge.
/// The feature is only offered when one is found (or a start command is set). Images are saved in &lt;data&gt;\images.</summary>
public sealed class ImageMaker
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    static readonly HttpClient Quick = new() { Timeout = TimeSpan.FromSeconds(3) };
    static Process? _started;

    public string Kind { get; private set; } = "";      // SwarmUI | ComfyUI | A1111
    public string Url { get; private set; } = "";
    public string Name => Kind switch { "A1111" => "Automatic1111", _ => Kind };
    string? _swarmSession;

    static readonly (string kind, string url)[] Known = { ("SwarmUI", "http://127.0.0.1:7801"), ("ComfyUI", "http://127.0.0.1:8188"), ("A1111", "http://127.0.0.1:7860") };

    /// <summary>Which image engine to use: one that answers now, or the configured one with a start command. Null = none (feature hidden).</summary>
    public static async Task<ImageMaker?> FindAsync(CancellationToken ct)
    {
        var s = Profile.S;
        if (s.ImageEngine == "none") return null;
        var list = s.ImageEngine == "auto" ? Known : Known.Where(k => k.kind == s.ImageEngine).ToArray();
        foreach (var (kind, url0) in list)
        {
            var url = (s.ImageEngine == kind && s.ImageEngineUrl.Length > 0 ? s.ImageEngineUrl : url0).TrimEnd('/');
            if (await AnswersAsync(kind, url, ct)) return new ImageMaker { Kind = kind, Url = url };
        }
        // not running: usable if a start command is set for a named engine
        if (s.ImageEngine != "auto" && s.ImageStartCommand.Length > 0)
        {
            var url = (s.ImageEngineUrl.Length > 0 ? s.ImageEngineUrl : Known.First(k => k.kind == s.ImageEngine).url).TrimEnd('/');
            return new ImageMaker { Kind = s.ImageEngine, Url = url };
        }
        return null;
    }

    static async Task<bool> AnswersAsync(string kind, string url, CancellationToken ct)
    {
        try
        {
            using var r = kind switch
            {
                "SwarmUI" => await Quick.PostAsync(url + "/API/GetNewSession", Json(new JsonObject()), ct),
                "ComfyUI" => await Quick.GetAsync(url + "/system_stats", ct),
                _ => await Quick.GetAsync(url + "/sdapi/v1/sd-models", ct),
            };
            if (!r.IsSuccessStatusCode) return false;
            var body = await r.Content.ReadAsStringAsync(ct);
            return kind switch { "SwarmUI" => body.Contains("session_id"), "ComfyUI" => body.Contains("system"), _ => body.TrimStart().StartsWith('[') };
        }
        catch { return false; }
    }

    static StringContent Json(JsonNode n) => new(n.ToJsonString(), Encoding.UTF8, "application/json");

    async Task<JsonDocument> PostAsync(string path, JsonObject body, CancellationToken ct)
    {
        using var r = await Http.PostAsync(Url + path, Json(body), ct);
        var text = await r.Content.ReadAsStringAsync(ct);
        if (!r.IsSuccessStatusCode) throw new Exception($"{Name} answered {(int)r.StatusCode}: {(text.Length > 300 ? text[..300] : text)}");
        return JsonDocument.Parse(text);
    }

    /// <summary>Start the engine (hidden) if it isn't answering, and wait until it can make pictures.</summary>
    public async Task EnsureRunningAsync(Action<string> progress, CancellationToken ct)
    {
        if (!await AnswersAsync(Kind, Url, ct))
        {
            var cmd = Profile.S.ImageStartCommand;
            if (cmd.Length == 0) throw new Exception($"{Name} isn't running at {Url}.");
            progress($"Starting {Name}…");
            if (_started == null || _started.HasExited)
            {
                // as the engine's start command: its own minimized console window; what it prints goes to <data>\image-engine.log
                // (like start-ai.log), for when it fails
                var logPath = System.IO.Path.Combine(Paths.Data, "image-engine.log");
                File.WriteAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} start: {cmd}\n");
                _started = AIMonitor.Commands.Cmd.Start(AIMonitor.Commands.Cmd.VisibleShell($"{cmd} >> \"{logPath}\" 2>&1", $"Tired's AI Monitor: image engine ({Name})"), "start the image engine");
            }
            var sw = Stopwatch.StartNew();
            while (!await AnswersAsync(Kind, Url, ct))
            {
                if (sw.Elapsed > TimeSpan.FromMinutes(3)) throw new Exception($"{Name} didn't start within 3 minutes.");
                if (_started is { HasExited: true }) throw new Exception($"{Name}'s start command ended without starting it.");
                await Task.Delay(1000, ct);
            }
        }
        if (Kind == "SwarmUI")
        {   // its generation backend (ComfyUI inside SwarmUI) takes a while after the API is up
            var sw = Stopwatch.StartNew();
            while (true)
            {
                using var b = await PostAsync("/API/ListBackends", new JsonObject { ["session_id"] = await SwarmSession(ct) }, ct);
                var states = b.RootElement.EnumerateObject().Select(p => OpenAiEngine.Str(p.Value, "status") ?? "").ToList();
                if (states.Contains("running")) break;
                if (states.Count > 0 && states.All(st => st is "errored" or "disabled")) throw new Exception("SwarmUI's backend isn't working (" + string.Join(", ", states) + ").");
                if (sw.Elapsed > TimeSpan.FromMinutes(3)) throw new Exception("SwarmUI's backend didn't get ready within 3 minutes.");
                progress($"Waiting for {Name}'s backend ({states.FirstOrDefault()})…");
                await Task.Delay(1500, ct);
            }
        }
    }

    async Task<string> SwarmSession(CancellationToken ct)
    {
        if (_swarmSession != null) return _swarmSession;
        using var d = await PostAsync("/API/GetNewSession", new JsonObject(), ct);
        return _swarmSession = OpenAiEngine.Str(d.RootElement, "session_id") ?? throw new Exception("SwarmUI gave no session");
    }

    // ---------- models ----------
    public sealed record ModelInfo(string Name, string Arch, int Steps, double Cfg, int Rank);

    /// <summary>Picture models the engine has, fastest-good first. Editing, video, inpaint and refiner models are left out.</summary>
    public async Task<List<ModelInfo>> ModelsAsync(CancellationToken ct) =>
        (await RawModelsAsync(ct)).Select(m => Classify(m.name, m.arch)).Where(m => m.Rank > 0).OrderByDescending(m => m.Rank).ThenBy(m => m.Name).ToList();

    /// <summary>The picture-editing model (Flux Kontext), if the engine has one. Editing is SwarmUI only for now.</summary>
    public async Task<string?> EditModelAsync(CancellationToken ct) =>
        Kind != "SwarmUI" ? null : (await RawModelsAsync(ct)).Select(m => m.name).FirstOrDefault(n => n.Contains("kontext", StringComparison.OrdinalIgnoreCase));

    async Task<List<(string name, string arch)>> RawModelsAsync(CancellationToken ct)
    {
        var list = new List<(string name, string arch)>();
        if (Kind == "SwarmUI")
        {
            using var d = await PostAsync("/API/ListModels", new JsonObject { ["session_id"] = await SwarmSession(ct), ["path"] = "", ["depth"] = 4 }, ct);
            if (d.RootElement.TryGetProperty("files", out var files))
                foreach (var f in files.EnumerateArray()) list.Add((OpenAiEngine.Str(f, "name") ?? "", OpenAiEngine.Str(f, "architecture") ?? ""));
        }
        else if (Kind == "ComfyUI")
        {
            using var r = await Http.GetAsync(Url + "/object_info/CheckpointLoaderSimple", ct);
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            var names = d.RootElement.GetProperty("CheckpointLoaderSimple").GetProperty("input").GetProperty("required").GetProperty("ckpt_name")[0];
            foreach (var n in names.EnumerateArray()) list.Add((n.GetString() ?? "", ""));
        }
        else
        {
            using var r = await Http.GetAsync(Url + "/sdapi/v1/sd-models", ct);
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            foreach (var m in d.RootElement.EnumerateArray()) list.Add((OpenAiEngine.Str(m, "title") ?? "", ""));
        }
        return list.Where(m => m.name.Length > 0).ToList();
    }

    static ModelInfo Classify(string name, string arch)
    {
        var n = (name + " " + arch).ToLowerInvariant();
        if (n.Contains("kontext") || n.Contains("wan") || n.Contains("video") || n.Contains("inpaint") || n.Contains("refiner") || n.Contains("svd") || n.Contains("edit")) return new(name, arch, 0, 0, 0);
        if (n.Contains("z-image") || n.Contains("zimage")) return new(name, arch, 8, 1, 100);
        if (n.Contains("schnell")) return new(name, arch, 4, 1, 90);
        if (n.Contains("turbo") || n.Contains("lightning") || n.Contains("hyper")) return new(name, arch, 8, 2, 80);
        if (n.Contains("flux")) return new(name, arch, 20, 1, 70);
        if (n.Contains("realvis") || n.Contains("juggernaut")) return new(name, arch, 30, 5, 60);
        if (n.Contains("xl")) return new(name, arch, 30, 6, 50);
        return new(name, arch, 25, 7, 30);
    }

    public static (int w, int h) SizeFor(string? aspect) => (aspect ?? "").Replace(" ", "").ToLowerInvariant() switch
    {
        var a when a.Contains("16:9") || a.Contains("wide") || a.Contains("landscape") => (1536, 864),      // exactly 16:9, sides multiples of 16
        var a when a.Contains("9:16") || a.Contains("portrait") || a.Contains("tall") || a.Contains("phone") => (864, 1536),
        var a when a.Contains("4:3") => (1152, 896),
        var a when a.Contains("3:4") => (896, 1152),
        var a when a.Contains("3:2") => (1216, 832),
        var a when a.Contains("2:3") => (832, 1216),
        _ => (1024, 1024),
    };

    // ---------- making one ----------
    public async Task<MadeImage> MakeAsync(string prompt, string? aspect, Action<string> progress, CancellationToken ct)
    {
        var models = await ModelsAsync(ct);
        var m = (Profile.S.ImageModel.Length > 0 ? models.FirstOrDefault(x => x.Name.Equals(Profile.S.ImageModel, StringComparison.OrdinalIgnoreCase)) : null)
                ?? models.FirstOrDefault() ?? throw new Exception($"{Name} has no picture model.");
        var (w, h) = SizeFor(aspect);
        // image models put made-up lettering on signs: unless exact words were asked for (in quotes), say no text
        if (!prompt.Contains('"') && !prompt.Contains('“'))
            prompt = prompt.TrimEnd('.', ' ') + ". No text, no letters, no words, no writing anywhere; signs and shapes are plain symbols only.";
        var short_ = System.IO.Path.GetFileNameWithoutExtension(m.Name.Split('/', '\\').Last());
        progress($"Making image with {short_} ({w}×{h})…");
        var sw = Stopwatch.StartNew();
        byte[] png = Kind switch
        {
            "SwarmUI" => await SwarmMake(m, prompt, w, h, ct),
            "ComfyUI" => await ComfyMake(m, prompt, w, h, ct),
            _ => await A1111Make(m, prompt, w, h, ct),
        };
        var secs = sw.Elapsed.TotalSeconds;
        var path = NewPath(prompt);
        await File.WriteAllBytesAsync(path, png, ct);
        return new MadeImage(path, Name, short_, w, h, secs, prompt);
    }

    /// <summary>A new file in &lt;data&gt;\images named after the prompt.</summary>
    /// <summary>With adult content off, the image model is steered away from nudity it might add on its own (not a refusal).</summary>
    static string Negative => Profile.S.AllowAdultContent ? "" : "nsfw, nude, nudity, naked, explicit, sexual";

    public static string NewPath(string prompt)
    {
        var dir = System.IO.Path.Combine(Paths.Data, "images"); Directory.CreateDirectory(dir);
        var slug = new string(prompt.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray());
        slug = System.Text.RegularExpressions.Regex.Replace(slug, "-+", "-").Trim('-');
        if (slug.Length > 40) slug = slug[..40].TrimEnd('-');
        var path = System.IO.Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{slug}.png");
        for (int i = 2; File.Exists(path); i++) path = System.IO.Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{slug}-{i}.png");
        return path;
    }

    // ---------- editing one (Flux Kontext in SwarmUI) ----------
    /// <summary>Change an existing picture as described ("make the mic gold"), keeping the rest. The source picture is sent as
    /// Kontext's reference image; the size keeps its shape (sides multiples of 16, about 1.4 megapixels at most).</summary>
    public async Task<MadeImage> EditAsync(string sourcePath, string instruction, Action<string> progress, CancellationToken ct)
    {
        var model = await EditModelAsync(ct) ?? throw new Exception($"{Name} has no picture-editing model (Flux Kontext).");
        var src = System.Windows.Media.Imaging.BitmapDecoder.Create(new Uri(sourcePath), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
        double sw0 = src.PixelWidth, sh0 = src.PixelHeight, k = Math.Min(1.0, Math.Sqrt(1_400_000 / (sw0 * sh0)));
        int w = Math.Max(256, (int)Math.Round(sw0 * k / 16) * 16), h = Math.Max(256, (int)Math.Round(sh0 * k / 16) * 16);
        var short_ = System.IO.Path.GetFileNameWithoutExtension(model.Split('/', '\\').Last());
        progress($"Editing the picture with {short_} ({w}×{h})…");
        var mime = sourcePath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || sourcePath.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : "image/png";
        var sw = Stopwatch.StartNew();
        using var d = await PostAsync("/API/GenerateText2Image", new JsonObject
        {
            ["session_id"] = await SwarmSession(ct), ["images"] = 1, ["prompt"] = instruction, ["negativeprompt"] = Negative,
            ["model"] = model, ["width"] = w, ["height"] = h, ["steps"] = 24, ["cfgscale"] = 1, ["fluxguidancescale"] = 2.5, ["seed"] = -1,
            ["promptimages"] = new JsonArray($"data:{mime};base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(sourcePath, ct))}"),
        }, ct);
        if (OpenAiEngine.Str(d.RootElement, "error") is { } err) throw new Exception("SwarmUI: " + err);
        var img = d.RootElement.GetProperty("images")[0].GetString() ?? throw new Exception("SwarmUI returned no image");
        var bytes = img.StartsWith("data:") ? Convert.FromBase64String(img[(img.IndexOf(',') + 1)..])
            : await Http.GetByteArrayAsync(Url + "/" + string.Join('/', img.Split('/').Select(Uri.EscapeDataString)), ct);
        var path = NewPath("edit " + instruction);
        await File.WriteAllBytesAsync(path, bytes, ct);
        return new MadeImage(path, Name, short_, w, h, sw.Elapsed.TotalSeconds, "Edit: " + instruction);
    }

    async Task<byte[]> SwarmMake(ModelInfo m, string prompt, int w, int h, CancellationToken ct)
    {
        using var d = await PostAsync("/API/GenerateText2Image", new JsonObject
        {
            ["session_id"] = await SwarmSession(ct), ["images"] = 1, ["prompt"] = prompt, ["negativeprompt"] = Negative,
            ["model"] = m.Name, ["width"] = w, ["height"] = h, ["steps"] = m.Steps, ["cfgscale"] = m.Cfg, ["seed"] = -1,
        }, ct);
        if (OpenAiEngine.Str(d.RootElement, "error") is { } err) throw new Exception("SwarmUI: " + err);
        var img = d.RootElement.GetProperty("images")[0].GetString() ?? throw new Exception("SwarmUI returned no image");
        if (img.StartsWith("data:")) return Convert.FromBase64String(img[(img.IndexOf(',') + 1)..]);
        return await Http.GetByteArrayAsync(Url + "/" + string.Join('/', img.Split('/').Select(Uri.EscapeDataString)), ct);
    }

    async Task<byte[]> ComfyMake(ModelInfo m, string prompt, int w, int h, CancellationToken ct)
    {
        var seed = Random.Shared.NextInt64(1, int.MaxValue);
        var graph = JsonNode.Parse("""
        {
          "1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": ""}},
          "2": {"class_type": "CLIPTextEncode", "inputs": {"text": "", "clip": ["1", 1]}},
          "3": {"class_type": "CLIPTextEncode", "inputs": {"text": "", "clip": ["1", 1]}},
          "4": {"class_type": "EmptyLatentImage", "inputs": {"width": 1024, "height": 1024, "batch_size": 1}},
          "5": {"class_type": "KSampler", "inputs": {"seed": 1, "steps": 20, "cfg": 7.0, "sampler_name": "euler", "scheduler": "normal", "denoise": 1.0,
                "model": ["1", 0], "positive": ["2", 0], "negative": ["3", 0], "latent_image": ["4", 0]}},
          "6": {"class_type": "VAEDecode", "inputs": {"samples": ["5", 0], "vae": ["1", 2]}},
          "7": {"class_type": "SaveImage", "inputs": {"filename_prefix": "aimonitor", "images": ["6", 0]}}
        }
        """)!.AsObject();
        graph["4"]!["inputs"]!["width"] = w; graph["4"]!["inputs"]!["height"] = h;
        graph["5"]!["inputs"]!["seed"] = seed; graph["5"]!["inputs"]!["steps"] = m.Steps; graph["5"]!["inputs"]!["cfg"] = m.Cfg;
        graph["1"]!["inputs"]!["ckpt_name"] = m.Name;
        graph["2"]!["inputs"]!["text"] = prompt;
        graph["3"]!["inputs"]!["text"] = Negative;
        using var d = await PostAsync("/prompt", new JsonObject { ["prompt"] = graph, ["client_id"] = "aimonitor" }, ct);
        var id = OpenAiEngine.Str(d.RootElement, "prompt_id") ?? throw new Exception("ComfyUI gave no prompt id");
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromMinutes(10))
        {
            await Task.Delay(1000, ct);
            using var r = await Http.GetAsync($"{Url}/history/{id}", ct);
            using var hd = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            if (!hd.RootElement.TryGetProperty(id, out var entry) || !entry.TryGetProperty("outputs", out var outs)) continue;
            foreach (var o in outs.EnumerateObject())
                if (o.Value.TryGetProperty("images", out var imgs) && imgs.GetArrayLength() > 0)
                {
                    var i = imgs[0];
                    return await Http.GetByteArrayAsync($"{Url}/view?filename={Uri.EscapeDataString(OpenAiEngine.Str(i, "filename") ?? "")}&subfolder={Uri.EscapeDataString(OpenAiEngine.Str(i, "subfolder") ?? "")}&type=output", ct);
                }
            if (entry.TryGetProperty("status", out var st) && OpenAiEngine.Str(st, "status_str") == "error") throw new Exception("ComfyUI reported an error making the image.");
        }
        throw new Exception("ComfyUI took longer than 10 minutes.");
    }

    async Task<byte[]> A1111Make(ModelInfo m, string prompt, int w, int h, CancellationToken ct)
    {
        using var d = await PostAsync("/sdapi/v1/txt2img", new JsonObject
        {
            ["prompt"] = prompt, ["negative_prompt"] = Negative, ["steps"] = m.Steps, ["cfg_scale"] = m.Cfg, ["width"] = w, ["height"] = h, ["seed"] = -1,
            ["override_settings"] = new JsonObject { ["sd_model_checkpoint"] = m.Name },
        }, ct);
        return Convert.FromBase64String(d.RootElement.GetProperty("images")[0].GetString()!);
    }

    /// <summary>Give the graphics card back (models out of VRAM) so the chat model can load again.</summary>
    public async Task FreeMemoryAsync(CancellationToken ct)
    {
        try
        {
            if (Kind == "SwarmUI") (await PostAsync("/API/FreeBackendMemory", new JsonObject { ["session_id"] = await SwarmSession(ct), ["system_ram"] = false, ["backend"] = "all" }, ct)).Dispose();
            else if (Kind == "ComfyUI") { using var _ = await Http.PostAsync(Url + "/free", Json(new JsonObject { ["unload_models"] = true, ["free_memory"] = true }), ct); }
            else { using var _ = await Http.PostAsync(Url + "/sdapi/v1/unload-checkpoint", Json(new JsonObject()), ct); }
        }
        catch (Exception ex) { App.LogError("image free memory", ex); }
    }

    /// <summary>On close: stop the image engine if this app started it.</summary>
    public static void StopIfStarted()
    {
        try { if (_started is { HasExited: false }) _started.Kill(entireProcessTree: true); } catch { }
    }
}
