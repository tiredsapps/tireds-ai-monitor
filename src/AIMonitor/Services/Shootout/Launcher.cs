using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIMonitor.Services.Engines;

namespace AIMonitor.Services.Shootout;

/// <summary>One engine the Shootout started for one combo.</summary>
public sealed class EngineSession
{
    public EngineInstall Engine = null!;
    public ModelItem Model = null!;
    public int Context, Port;
    public string BaseUrl = "", ChatModel = "", Log = "";
    public Process? Proc;                 // what the Shootout started (llama-server, cmd for Basalt/Strata, ollama serve)
    public bool OllamaStartedByUs;
    public string? OllamaImport;          // aimon-shootout-xxxx, removed after the run
    public List<string> RestoreFiles = new();   // Strata launch files put back after the combo
    public IEngine Driver = null!;
}

/// <summary>Starts and stops the engines for the Shootout. Every process it starts is written down (process id, name and
/// start time) so a crash of AI Monitor can never leave an engine holding the graphics card: the list is checked and
/// cleared at the next start.</summary>
public static class Launcher
{
    public sealed record LiveProc(int Pid, string Name, long StartTicks);
    static readonly object L = new();
    static string LivePath => Path.Combine(Paths.Data, "shootout", "live-engines.json");

    static List<LiveProc> Live()
    {
        lock (L) { try { return File.Exists(LivePath) ? JsonSerializer.Deserialize<List<LiveProc>>(File.ReadAllText(LivePath)) ?? new() : new(); } catch { return new(); } }
    }
    static void SaveLive(List<LiveProc> l)
    {
        lock (L) { Directory.CreateDirectory(Path.GetDirectoryName(LivePath)!); File.WriteAllText(LivePath, JsonSerializer.Serialize(l)); }
    }

    static string ImportsPath => Path.Combine(Paths.Data, "shootout", "ollama-imports.json");
    public static List<string> PendingImports() { try { return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(ImportsPath)) ?? new(); } catch { return new(); } }
    static void AddImport(string n) { lock (L) { var l = PendingImports(); if (!l.Contains(n)) l.Add(n); Directory.CreateDirectory(Path.GetDirectoryName(ImportsPath)!); File.WriteAllText(ImportsPath, JsonSerializer.Serialize(l)); } }
    static void RemoveImport(string n) { lock (L) { var l = PendingImports(); if (l.Remove(n)) File.WriteAllText(ImportsPath, JsonSerializer.Serialize(l)); } }

    public static void Track(Process? p)
    {
        if (p == null) return;
        try { var l = Live(); if (!l.Any(x => x.Pid == p.Id)) { l.Add(new LiveProc(p.Id, p.ProcessName, p.StartTime.Ticks)); SaveLive(l); } } catch { }
    }
    static void Untrack(int pid) { var l = Live(); if (l.RemoveAll(x => x.Pid == pid) > 0) SaveLive(l); }

    /// <summary>End every engine process the Shootout started that is still running (same id, same name, same start time:
    /// never a process that merely reused the number). Returns what it ended.</summary>
    public static List<string> KillLeftovers()
    {
        var ended = new List<string>();
        foreach (var lp in Live())
        {
            try
            {
                using var p = Process.GetProcessById(lp.Pid);
                if (p.ProcessName == lp.Name && p.StartTime.Ticks == lp.StartTicks) { p.Kill(entireProcessTree: true); p.WaitForExit(10000); ended.Add($"{lp.Name} ({lp.Pid})"); }
            }
            catch { }
        }
        SaveLive(new());
        return ended;
    }

    /// <summary>The Shootout's processes still alive right now (tests).</summary>
    public static List<string> AliveTracked() => Live().Where(lp =>
    {
        try { using var p = Process.GetProcessById(lp.Pid); return p.ProcessName == lp.Name && p.StartTime.Ticks == lp.StartTicks && !p.HasExited; } catch { return false; }
    }).Select(lp => $"{lp.Name} ({lp.Pid})").ToList();

    public static int FreePort(int from = 18180)
    {
        for (int p = from; p < from + 200; p++)
        {
            try { var l = new TcpListener(IPAddress.Loopback, p); l.Start(); l.Stop(); if (OwnerOfPort(p) == null) return p; } catch { }
        }
        throw new InvalidOperationException("No free local port for the engine.");
    }

    // ---------------- start ----------------

    public static async Task<EngineSession> StartAsync(EngineInstall e, ModelItem m, int ctx, string runDir, Action<string> say, CancellationToken ct)
    {
        Directory.CreateDirectory(runDir);
        var s = new EngineSession { Engine = e, Model = m, Context = ctx };
        var stamp = DateTime.Now.ToString("HHmmss");
        s.Log = Path.Combine(runDir, $"{e.Kind.ToLowerInvariant()}-{stamp}.log");
        try { await StartInnerAsync(s, e, m, ctx, runDir, stamp, say, ct); }
        catch
        {   // a start that failed halfway: stop what did start (and the Ollama import) before reporting it
            if (s.Port > 0) { s.BaseUrl = $"http://127.0.0.1:{s.Port}/"; try { s.Driver = Engines.Engines.Create(e.Kind, s.BaseUrl); } catch { } }
            try { await StopAsync(s); } catch { }
            throw;
        }
        s.BaseUrl = $"http://127.0.0.1:{s.Port}/";
        s.Driver = Engines.Engines.Create(e.Kind, s.BaseUrl);
        return s;
    }

    static async Task StartInnerAsync(EngineSession s, EngineInstall e, ModelItem m, int ctx, string runDir, string stamp, Action<string> say, CancellationToken ct)
    {
        switch (e.Kind)
        {
            case "LlamaCpp":
                {
                    s.Port = FreePort();
                    var args = $"-m \"{m.Path}\" -c {ctx} --host 127.0.0.1 --port {s.Port} -a shootout -fit on -fitt 1024 -fa on -np 1 -ctk q8_0 -ctv q8_0 --no-webui --log-file \"{s.Log}\"";
                    s.Proc = Start(e.Exe, args, Path.GetDirectoryName(e.Exe)!, null, null);
                    s.ChatModel = "shootout";
                    break;
                }
            case "Basalt":
                {
                    s.Port = FreePort();
                    var cfg = BasaltConfig(e, m, ctx, s.Port);
                    var cfgPath = Path.Combine(runDir, $"basalt-config-{stamp}.json");
                    File.WriteAllText(cfgPath, cfg.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    var rel = Path.GetDirectoryName(Path.GetDirectoryName(e.Exe)!)!;
                    s.Proc = Start("cmd.exe", $"/d /s /c \"\"{e.Exe}\" serve --config \"{cfgPath}\" > \"{s.Log}\" 2>&1\"", rel, CudaPath(), null);
                    s.ChatModel = "shootout";
                    break;
                }
            case "Strata":
                {
                    s.Port = FreePort();
                    var preset = m.StrataPreset!;
                    // Strata rewrites its launch file at every start: keep the user's copy and put it back afterwards
                    var launchDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Strata", "launch");
                    // (and its control files, which a launch also rewrites, with their .bak: vision and context of this start)
                    var strataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Strata");
                    var keep = new[] { preset + ".json", preset + ".choices.json" }.Select(x => Path.Combine(launchDir, x)).Where(File.Exists).ToList();
                    var control = Path.Combine(strataDir, "components", "control");
                    if (Directory.Exists(control))
                        keep.AddRange(Directory.GetFiles(control, "strata-*.json*", SearchOption.AllDirectories).Where(f => f.EndsWith(".json") || f.EndsWith(".json.bak")));
                    var backupDir = Path.Combine(runDir, $"strata-backup-{stamp}");
                    foreach (var f in keep)
                    {
                        var b = Path.Combine(backupDir, Path.GetRelativePath(strataDir, f));
                        Directory.CreateDirectory(Path.GetDirectoryName(b)!);
                        File.Copy(f, b, true);
                        s.RestoreFiles.Add(f + "|" + b);
                    }
                    var env = new Dictionary<string, string> { ["STRATA_DATA_DIR"] = StrataDataDir() };
                    var args = $"/d /s /c \"\"{e.Exe}\" launch --preset {preset} --context {ctx} --port {s.Port} --access local --vision off --no-tui --yes > \"{s.Log}\" 2>&1\"";
                    s.Proc = Start("cmd.exe", args, Path.GetDirectoryName(e.Exe)!, null, env);
                    s.ChatModel = "";
                    break;
                }
            case "Ollama":
                {
                    const int std = 11434;
                    bool up = await OllamaUp($"http://127.0.0.1:{std}/", ct);
                    s.Port = up || OwnerOfPort(std) == null ? std : FreePort(11500);
                    if (!up)
                    {
                        var env = new Dictionary<string, string> { ["OLLAMA_HOST"] = $"127.0.0.1:{s.Port}", ["OLLAMA_KEEP_ALIVE"] = "10m" };
                        s.Proc = Start("cmd.exe", $"/d /s /c \"\"{e.Exe}\" serve > \"{s.Log}\" 2>&1\"", Path.GetDirectoryName(e.Exe)!, null, env);
                        s.OllamaStartedByUs = true;
                        for (int i = 0; i < 60 && !await OllamaUp($"http://127.0.0.1:{s.Port}/", ct); i++) await Task.Delay(500, ct);
                        if (OwnerOfPort(s.Port) is int op) { try { Track(Process.GetProcessById(op)); } catch { } }
                    }
                    if (m.Format == Inventory.FmtGguf)
                    {   // Ollama runs a GGUF only from its own store: import it for the test (removed again afterwards)
                        s.OllamaImport = Inventory.OllamaImportPrefix + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(m.Path.ToLowerInvariant())))[..10].ToLowerInvariant();
                        var mf = Path.Combine(runDir, $"Modelfile-{stamp}");
                        File.WriteAllText(mf, string.Concat(SplitParts(m.Path).Select(p => $"FROM \"{p}\"\n")));   // a split GGUF: Ollama wants every part
                        say("Ollama: importing the GGUF for this test (removed afterwards)…");
                        AddImport(s.OllamaImport);     // written down before it exists, so a crash can't leave it behind
                        var (code, outp) = await Inventory.RunAsync(e.Exe, $"create {s.OllamaImport} -f \"{mf}\"", 1800, ct, new() { ["OLLAMA_HOST"] = $"127.0.0.1:{s.Port}" });
                        try { File.WriteAllText(s.Log + ".import.txt", outp); } catch { }   // the serve log stays open by Ollama
                        if (code != 0) throw new ComboFailure("Failed to load", "Ollama couldn't import the GGUF: " + Tail(outp, 200));
                        s.ChatModel = s.OllamaImport;
                    }
                    else s.ChatModel = m.OllamaName!;
                    break;
                }
            default: throw new ComboFailure("Failed to load", $"the Shootout can't start {e.Name}");
        }
    }

    /// <summary>All parts of a split GGUF (name-00001-of-00003.gguf …), given its first part; otherwise just the file.</summary>
    static IEnumerable<string> SplitParts(string path)
    {
        var mm = Regex.Match(Path.GetFileName(path), @"^(.*)-00001-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase);
        if (!mm.Success) return new[] { path };
        var dir = Path.GetDirectoryName(path)!; var n = int.Parse(mm.Groups[2].Value);
        return Enumerable.Range(1, n).Select(i => Path.Combine(dir, $"{mm.Groups[1].Value}-{i:D5}-of-{mm.Groups[2].Value}.gguf"));
    }

    static Process Start(string exe, string args, string cwd, string? pathPrefix, Dictionary<string, string>? env)
    {
        var psi = AIMonitor.Commands.Cmd.Visible(exe, args, cwd);   // its own minimized console window: its output shows there
        if (pathPrefix is { Length: > 0 }) psi.Environment["PATH"] = pathPrefix + ";" + psi.Environment["PATH"];
        if (env != null) foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
        psi.Environment["AI_NOPAUSE"] = "1";
        var proc = AIMonitor.Commands.Cmd.Start(psi, "Shootout: start an engine") ?? throw new ComboFailure("Failed to load", "the engine program didn't start");
        Track(proc);              // recorded at once, so a failure or crash a moment later still can't leave it running
        return proc;
    }

    static string StrataDataDir() => Profile.StrataDataDir();

    /// <summary>The CUDA toolkit's program folders (Basalt needs its runtime and cuBLAS on PATH), newest first.</summary>
    static string CudaPath()
    {
        var dirs = new List<string>();
        if (Environment.GetEnvironmentVariable("CUDA_PATH") is { Length: > 0 } cp) dirs.Add(cp);
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA GPU Computing Toolkit", "CUDA");
        if (Directory.Exists(root)) dirs.AddRange(Directory.GetDirectories(root, "v*").OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase));
        return string.Join(";", dirs.Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(d => new[] { Path.Combine(d, "bin", "x64"), Path.Combine(d, "bin") }).Where(Directory.Exists));
    }

    /// <summary>Basalt's config for this combo: the user's own engine settings and model entry when there is one (so it
    /// runs the way they run it), with this combo's context and a port of its own.</summary>
    static JsonObject BasaltConfig(EngineInstall e, ModelItem m, int ctx, int port)
    {
        JsonObject? engineSection = null, modelEntry = null;
        foreach (var f in Inventory.BasaltConfigs(e))
        {
            var j = Inventory.ReadJsonc(f); if (j == null) continue;
            if (j["models"] is JsonArray ms)
                foreach (var x in ms.OfType<JsonObject>())
                    if ((x["model"]?.ToString() ?? "").Replace('/', '\\').Equals(m.Path, StringComparison.OrdinalIgnoreCase)) { modelEntry = (JsonObject)x.DeepClone(); engineSection ??= j["engine"]?.DeepClone() as JsonObject; }
            engineSection ??= j["engine"]?.DeepClone() as JsonObject;
        }
        modelEntry ??= new JsonObject { ["gpu"] = "0", ["kv"] = "int8", ["max-running"] = 1 };
        modelEntry["model"] = m.Path.Replace('\\', '/');
        modelEntry["alias"] = "shootout";
        modelEntry["max-context"] = ctx;
        modelEntry.Remove("vision");                        // pictures off: the same text-only test for every engine
        return new JsonObject
        {
            ["version"] = 2, ["models"] = new JsonArray(modelEntry), ["engine"] = engineSection ?? new JsonObject(),
            ["server"] = new JsonObject { ["host"] = "127.0.0.1", ["port"] = port },
        };
    }

    static async Task<bool> OllamaUp(string url, CancellationToken ct)
    {
        try { using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(2) }; using var r = await h.GetAsync(url + "api/version", ct); return r.IsSuccessStatusCode; }
        catch { return false; }
    }

    // ---------------- ready / alive ----------------

    static readonly Regex Oom = new(@"out of memory|cudaMalloc failed|CUDA_ERROR_OUT_OF_MEMORY|failed to allocate|unable to allocate|ErrorOutOfDeviceMemory|insufficient memory|bad_alloc|not enough memory", RegexOptions.IgnoreCase);

    public static string Tail(string s, int n) { s = s.Trim(); return s.Length > n ? "…" + s[^n..] : s; }
    public static string LogTail(EngineSession s, int n = 600) { try { using var fs = new FileStream(s.Log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var r = new StreamReader(fs); return Tail(System.Text.RegularExpressions.Regex.Replace(r.ReadToEnd(), @"\x1B\[[0-9;]*[A-Za-z]", ""), n); } catch { return ""; } }
    public static bool LogSaysOom(EngineSession s) => Oom.IsMatch(LogTail(s, 4000));

    /// <summary>Is the engine still there? (Its process, or for Strata whatever listens on its port.)</summary>
    public static bool Alive(EngineSession s)
    {
        if (s.Engine.Kind == "Strata") return OwnerOfPort(s.Port) != null;
        if (s.Engine.Kind == "Ollama" && !s.OllamaStartedByUs) return true;
        return s.Proc is { HasExited: false } && (s.Engine.Kind != "Basalt" || true);
    }

    /// <summary>Wait until the model is loaded and answering. Throws ComboFailure with a plain label when it can't.</summary>
    public static async Task WaitReadyAsync(EngineSession s, TimeSpan timeout, Action<string> say, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        bool sawPort = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (s.Engine.Kind == "Ollama") return;          // Ollama loads on the first request (timed by the warm-up)
            var st = await StartProbe.ProbeAsync(s.Driver, ct);
            if (st.Answering) sawPort = true;
            if (st.Answering && st.Loaded == true)
            {
                if (OwnerOfPort(s.Port) is int pid) { try { Track(Process.GetProcessById(pid)); } catch { } }
                if (s.ChatModel.Length == 0)
                {
                    try { s.ChatModel = (await s.Driver.ListModelsAsync(ct)).FirstOrDefault()?.Id ?? ""; } catch { }
                }
                return;
            }
            bool launcherDone = s.Proc is { HasExited: true };
            if (launcherDone && (s.Engine.Kind != "Strata" || (sw.Elapsed.TotalSeconds > 20 && OwnerOfPort(s.Port) == null && (s.Proc!.ExitCode != 0 || sw.Elapsed.TotalSeconds > 90))))
            {
                var tail = LogTail(s);
                throw new ComboFailure(Oom.IsMatch(tail) ? "Didn't fit (VRAM)" : "Failed to load", tail.Length > 0 ? tail : $"the engine stopped while loading (exit code {s.Proc!.ExitCode})");
            }
            if (sw.Elapsed > timeout) throw new ComboFailure("Timed out", $"not ready after {timeout.TotalMinutes:0} minutes{(sawPort ? " (it answered but never finished loading)" : "")}");
            if (st.Step is { Length: > 0 } step) say(step);
            await Task.Delay(1000, ct);
        }
    }

    // ---------------- stop ----------------

    public static async Task StopAsync(EngineSession s)
    {
        try
        {
            switch (s.Engine.Kind)
            {
                case "Strata":
                    await Inventory.RunAsync("cmd.exe", $"/d /s /c \"\"{s.Engine.Exe}\" launch --stop --preset {s.Model.StrataPreset}\"", 60, CancellationToken.None, new() { ["STRATA_DATA_DIR"] = StrataDataDir() });
                    break;
                case "Ollama":
                    try { await s.Driver.UnloadAsync(s.ChatModel, _ => { }, new CancellationTokenSource(15000).Token); } catch { }
                    break;
            }
        }
        catch { }
        // whatever still holds the port, and the process tree the Shootout started
        for (int i = 0; i < 3; i++)
        {
            if (OwnerOfPort(s.Port) is int pid && (s.Engine.Kind != "Ollama" || s.OllamaStartedByUs))
                try { using var p = Process.GetProcessById(pid); p.Kill(true); p.WaitForExit(10000); } catch { }
            else break;
        }
        if (s.Proc != null && (s.Engine.Kind != "Ollama" || s.OllamaStartedByUs))
        {
            try { if (!s.Proc.HasExited) { s.Proc.Kill(true); s.Proc.WaitForExit(10000); } } catch { }
        }
        // Strata: put the user's launch files back as they were
        foreach (var pair in s.RestoreFiles)
        {
            var (f, b) = (pair.Split('|')[0], pair.Split('|')[1]);
            try { if (File.Exists(b) && (!File.Exists(f) || !File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(b)))) File.Copy(b, f, true); } catch { }
        }
        if (s.Engine.Kind != "Ollama" || s.OllamaStartedByUs)
        {
            foreach (var lp in Live()) { try { using var p = Process.GetProcessById(lp.Pid); if (p.HasExited) Untrack(lp.Pid); } catch { Untrack(lp.Pid); } }
        }
        for (int i = 0; i < 20 && OwnerOfPort(s.Port) != null; i++) await Task.Delay(500);
        await Task.Delay(1500);   // let the card's memory come back before the next combo
    }

    /// <summary>After the last combo: stop an Ollama the Shootout started and remove its temporary imports.</summary>
    public static async Task FinishOllamaAsync(EngineInstall e, IEnumerable<string> imports, bool startedByUs, int port)
    {
        var all = imports.Concat(PendingImports()).Where(n => n.StartsWith(Inventory.OllamaImportPrefix)).Distinct().ToList();
        if (all.Count > 0 && !await OllamaUp($"http://127.0.0.1:{port}/", CancellationToken.None))
        {   // removing needs a running Ollama: start one just for that
            startedByUs = true;
            Start(e.Exe, "serve", Path.GetDirectoryName(e.Exe)!, null, new() { ["OLLAMA_HOST"] = $"127.0.0.1:{port}" });
            for (int i = 0; i < 40 && !await OllamaUp($"http://127.0.0.1:{port}/", CancellationToken.None); i++) await Task.Delay(500);
        }
        foreach (var name in all)
        {
            var (code, o) = await Inventory.RunAsync(e.Exe, $"rm {name}", 120, CancellationToken.None, new() { ["OLLAMA_HOST"] = $"127.0.0.1:{port}" });
            if (code == 0 || o.Contains("not found", StringComparison.OrdinalIgnoreCase)) RemoveImport(name);
        }
        if (startedByUs && OwnerOfPort(port) is int pid) try { using var p = Process.GetProcessById(pid); p.Kill(true); } catch { }
        KillLeftovers();
    }

    // ---------------- which process owns a port ----------------

    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen, bool sort, int ipVersion, int tblClass, uint reserved);

    /// <summary>The process listening on 127.0.0.1/0.0.0.0:port, if any.</summary>
    public static int? OwnerOfPort(int port)
    {
        int len = 0; const int AF_INET = 2, TCP_TABLE_OWNER_PID_LISTENER = 3;
        GetExtendedTcpTable(IntPtr.Zero, ref len, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0);
        var buf = Marshal.AllocHGlobal(len);
        try
        {
            if (GetExtendedTcpTable(buf, ref len, false, AF_INET, TCP_TABLE_OWNER_PID_LISTENER, 0) != 0) return null;
            int n = Marshal.ReadInt32(buf);
            for (int i = 0; i < n; i++)
            {
                var row = buf + 4 + i * 24;     // state, localAddr, localPort, remoteAddr, remotePort, pid
                int p = (Marshal.ReadByte(row + 8) << 8) | Marshal.ReadByte(row + 9);
                if (p == port) return Marshal.ReadInt32(row + 20);
            }
            return null;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}

/// <summary>A combo that couldn't be measured, with the plain label shown in its row ("Failed to load", "Timed out"…).</summary>
public sealed class ComboFailure : Exception
{
    public string Label { get; }
    public ComboFailure(string label, string detail) : base(detail) { Label = label; }
}
