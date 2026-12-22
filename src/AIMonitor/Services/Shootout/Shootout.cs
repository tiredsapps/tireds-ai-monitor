using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AIMonitor.Services.Engines;
using Microsoft.Win32;

namespace AIMonitor.Services.Shootout;

/// <summary>One row of the results: one model on one engine at one context size.</summary>
public sealed class ComboRow
{
    public string Key { get; set; } = "";
    public string ModelId { get; set; } = "";
    public string ModelName { get; set; } = "";
    public string ModelFile { get; set; } = "";
    public string Format { get; set; } = "";
    public string Quant { get; set; } = "";
    public long SizeBytes { get; set; }
    public string EngineId { get; set; } = "";
    public string EngineKind { get; set; } = "";
    public string EngineName { get; set; } = "";
    public string EngineVersion { get; set; } = "";
    public string EngineSource { get; set; } = "installed";
    public int Context { get; set; }
    public string ContextLabel { get; set; } = "";
    public string Status { get; set; } = "pending";      // pending | done | failed | skipped
    public string Label { get; set; } = "";              // "Didn't fit (RAM)", "Failed to load", "Crashed", "Timed out", "Ran out of memory partway"
    public string Detail { get; set; } = "";
    public double? Write { get; set; }
    public double? Read { get; set; }
    public List<double> WriteRuns { get; set; } = new();
    public List<double> ReadRuns { get; set; } = new();
    public int? PromptTokens { get; set; }
    public int? OutputTokens { get; set; }
    public double? LoadSeconds { get; set; }
    public string StartKind { get; set; } = "";          // cold (first load of these files in the run) | warm
    public double? Quality { get; set; }
    public string QualitySet { get; set; } = "";         // quick | full
    public string QualityNote { get; set; } = "";
    public JsonObject? QualityDetail { get; set; }
    public double? GpuTempMax { get; set; }
    public double? VramUsedGb { get; set; }
    public double? RamFreeMinGb { get; set; }
    /// <summary>Expert hit % during the speed runs (engine-reported, Strata and Basalt): how often the experts a token
    /// needed were already on the card. Null = the engine doesn't report it.</summary>
    public double? ExpertHitPct { get; set; }
    /// <summary>MTP / draft tokens accepted and drafted over the speed runs (engine-reported). Null = no drafting reported.</summary>
    public int? DraftsAccepted { get; set; }
    public int? DraftsOffered { get; set; }
    [JsonIgnore] public double? MtpAcceptPct => DraftsOffered is > 0 ? 100.0 * (DraftsAccepted ?? 0) / DraftsOffered : null;
    /// <summary>Lowest free graphics-card memory during the combo (measured by AI Monitor), in GB.</summary>
    public double? VramFreeMinGb { get; set; }
    public string When { get; set; } = "";
    public string? CatalogId { get; set; }
    public bool Keep { get; set; }
    [JsonIgnore] public bool Failed => Status is "failed" or "skipped";
}

public sealed class ShootoutSettings
{
    public List<string> Models { get; set; } = new();
    public List<string> Engines { get; set; } = new();
    public List<string> Contexts { get; set; } = new();     // short | 32k | 128k | max | a number of tokens
    public bool Writing { get; set; } = true;
    public bool Reading { get; set; } = true;
    public string Quality { get; set; } = "quick";           // none | quick | full
}

/// <summary>A Shootout: its choices, every row (saved after each combo), and what it downloaded.</summary>
public sealed class ShootoutRun
{
    public string Id { get; set; } = "";
    public string Started { get; set; } = "";
    public string Finished { get; set; } = "";
    public string Status { get; set; } = "planned";            // planned | running | paused | cancelled | done | interrupted
    public ShootoutSettings Settings { get; set; } = new();
    public JsonObject Hardware { get; set; } = new();
    public List<ComboRow> Rows { get; set; } = new();
    public List<string> Skipped { get; set; } = new();          // combos not run at all, with the reason
    public List<string> OllamaImports { get; set; } = new();
    public List<string> Notes { get; set; } = new();
    public double EstimateMinutes { get; set; }
    public double? Seconds { get; set; }
    public string CatalogVersion { get; set; } = "";

    public static string Folder => Path.Combine(Paths.Data, "shootout", "runs");
    [JsonIgnore] public string Dir => Path.Combine(Folder, Id);
    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    static readonly object SaveLock = new();

    public void Save()
    {
        lock (SaveLock)
        {
            Directory.CreateDirectory(Dir);
            var p = Path.Combine(Dir, "shootout.json"); var tmp = p + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opt));
            File.Move(tmp, p, true);
        }
    }

    public static ShootoutRun? Load(string id)
    {
        try { return JsonSerializer.Deserialize<ShootoutRun>(File.ReadAllText(Path.Combine(Folder, id, "shootout.json")), Opt); } catch { return null; }
    }

    /// <summary>Every saved Shootout, newest first. One left "running" by a closed or crashed app shows as interrupted.</summary>
    public static List<ShootoutRun> All()
    {
        if (!Directory.Exists(Folder)) return new();
        var l = Directory.GetDirectories(Folder).Select(d => Load(Path.GetFileName(d))).Where(r => r != null).Select(r => r!).OrderByDescending(r => r.Id).ToList();
        foreach (var r in l) if (r.Status is "running" or "paused" && !ShootoutRunner.IsActive(r.Id)) r.Status = "interrupted";
        return l;
    }

    [JsonIgnore] public bool CanResume => Status is "cancelled" or "interrupted" && Rows.Any(x => x.Status == "pending");
}

/// <summary>The picks shown above the table, each with a one-line reason.</summary>
public sealed record Pick(string Title, ComboRow? Row, string Why);

public static class Picks
{
    public static List<Pick> Of(ShootoutRun run)
    {
        var ok = run.Rows.Where(r => r.Status == "done").ToList();
        var l = new List<Pick>();
        var fastest = ok.Where(r => r.Write != null).OrderByDescending(r => r.Write).FirstOrDefault();
        l.Add(new Pick("FASTEST", fastest, fastest == null ? "No combo finished a writing-speed test." :
            $"{fastest.ModelName} on {fastest.EngineName} {fastest.EngineVersion} writes {fastest.Write:0} tokens a second at {fastest.ContextLabel}, the most of any combo."));
        var withQ = ok.Where(r => r.Quality != null).ToList();
        var best = withQ.OrderByDescending(r => r.Quality).ThenByDescending(r => r.Write ?? 0).FirstOrDefault();
        bool qTested = run.Settings.Quality != "none";
        l.Add(new Pick("BEST QUALITY", best, best == null ? (qTested ? "No combo finished the quality check." : "Quality wasn't tested in this Shootout.") :
            // one model on one engine is quality-checked once, so its rows at other contexts share that score
            withQ.Where(r => Math.Abs(r.Quality!.Value - best.Quality!.Value) < 0.05)
                .Select(r => (r.ModelName, r.EngineName, r.EngineVersion)).Distinct().Count() is var tied && tied > 1
                ? $"{tied} combos tie at {best.Quality:0.#} out of 100 on the {best.QualitySet} quality check; {best.ModelName} on {best.EngineName} {best.EngineVersion} is the fastest of them."
                : $"{best.ModelName} on {best.EngineName} {best.EngineVersion} scored {best.Quality:0.#} out of 100 on the {best.QualitySet} quality check, the highest."));
        if (best == null) l.Add(new Pick("BEST BALANCE", null, qTested ? "No quality scores, so there's no balance pick." : "Quality wasn't tested, so there's no balance pick: the fastest pick is the answer."));
        else
        {
            var top = best.Quality!.Value;
            var bal = withQ.Where(r => r.Quality >= top - 2 && r.Write != null).OrderByDescending(r => r.Write).FirstOrDefault();
            l.Add(new Pick("BEST BALANCE", bal, bal == null ? "No combo with a top-quality score also has a writing speed." :
                $"The fastest combo within 2 points of the best quality: {bal.ModelName} on {bal.EngineName} {bal.EngineVersion}, {bal.Write:0} tok/s with a score of {bal.Quality:0.#}."));
        }
        return l;
    }
}

/// <summary>Runs a Shootout: one combo at a time (start the engine with the model, warm up, measure, stop it), saving after
/// every combo. A failed combo gets a plain label and the run carries on.</summary>
public sealed class ShootoutRunner
{
    static readonly HashSet<string> Active = new();
    public static bool IsActive(string id) { lock (Active) return Active.Contains(id); }

    public const int AnswerTokens = 256, Seed = 42, SpeedRuns = 3;

    readonly ShootoutRun _run; readonly List<EngineInstall> _engines; readonly List<ModelItem> _models; readonly Catalog _cat;
    readonly Store _store; readonly IGpuSource? _gpu; readonly object _gpuLock;
    readonly SemaphoreSlim _pause = new(1, 1);
    bool _paused;
    volatile bool _measuring;                // speed test running: downloads wait
    Task? _prefetch; CancellationTokenSource? _prefetchCts;
    readonly HashSet<string> _loadedFiles = new(StringComparer.OrdinalIgnoreCase);

    public event Action<string, double>? Progress;     // text, fraction of the whole run
    public event Action<ComboRow>? RowDone;
    public event Action<string>? DownloadProgress;
    public ShootoutRun Run => _run;
    public bool Paused => _paused;

    public ShootoutRunner(ShootoutRun run, List<EngineInstall> engines, List<ModelItem> models, Catalog cat, Store store, IGpuSource? gpu, object gpuLock)
    { _run = run; _engines = engines; _models = models; _cat = cat; _store = store; _gpu = gpu; _gpuLock = gpuLock; }

    public async Task PauseAsync() { if (_paused) return; await _pause.WaitAsync(); _paused = true; Save("paused"); }
    public void Resume() { if (!_paused) return; _paused = false; _pause.Release(); Save("running"); }
    async Task GateAsync(CancellationToken ct) { await _pause.WaitAsync(ct); _pause.Release(); }
    async Task DownloadGateAsync(CancellationToken ct) { await GateAsync(ct); while (_measuring) await Task.Delay(300, ct); }

    void Save(string? status = null) { if (status != null) _run.Status = status; _run.Save(); }
    void Say(string text, double f) => Progress?.Invoke(text, f);

    // ---------------- the plan ----------------

    public static readonly (string id, string label, int tokens)[] ContextChoices = { ("short", "Short (4K)", 4096), ("32k", "32K", 32768), ("128k", "128K", 131072), ("max", "Max", 0) };

    public static string CtxLabel(int tokens) => tokens >= 1024 && tokens % 1024 == 0 ? $"{tokens / 1024}K" : tokens.ToString("N0");

    /// <summary>Usable memory: the card plus RAM not needed by Windows and other apps.</summary>
    public static (long vram, long ramTotal, long ramAvail) Memory(IGpuSource? gpu)
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref m);
        return (gpu?.VramTotal ?? 0, (long)m.ullTotalPhys, (long)m.ullAvailPhys);
    }

    /// <summary>The combos for these choices, and the ones skipped with their reason. Rows that clearly won't fit in memory
    /// are kept with a "Didn't fit" label (they're part of the answer).</summary>
    public static (List<ComboRow> rows, List<string> skipped) Plan(ShootoutSettings s, List<EngineInstall> engines, List<ModelItem> models, IGpuSource? gpu)
    {
        var rows = new List<ComboRow>(); var skipped = new List<string>();
        var (vram, ramTotal, _) = Memory(gpu);
        long usable = vram + ramTotal - (6L << 30);            // Windows and the apps around it keep about 6 GB
        foreach (var m in models.Where(x => s.Models.Contains(x.Id)))
            foreach (var e in engines.Where(x => s.Engines.Contains(x.Id)))
            {
                var (ok, why) = Inventory.Compat(e, m);
                if (!ok) { skipped.Add($"{m.Name} on {e.Label}: {why}"); continue; }
                var ctxs = new List<(int tok, string label)>();
                foreach (var c in s.Contexts)
                {
                    var ch = ContextChoices.FirstOrDefault(x => x.id == c);
                    int tok = ch.id != null ? ch.tokens : int.TryParse(c, out var n) ? n : 0;
                    string label = ch.id != null ? ch.label : CtxLabel(tok);
                    if (c == "max")
                    {
                        int lim = m.MaxContext ?? 131072;
                        long kv = m.KvBytesPerToken ?? 65536;
                        long byMem = Math.Max(4096, (usable - m.SizeBytes - (2L << 30)) / kv);
                        tok = (int)Math.Min(lim, Math.Min(byMem, 1 << 20)) / 1024 * 1024;
                        label = $"Max ({CtxLabel(tok)})";
                    }
                    if (tok <= 0) continue;
                    if (m.MaxContext is int mx && tok > mx && c != "max") { skipped.Add($"{m.Name} on {e.Label} at {label}: the model allows {CtxLabel(mx)}"); continue; }
                    if (ctxs.Any(x => x.tok == tok)) { skipped.Add($"{m.Name} on {e.Label}: {label} is the same size as {ctxs.First(x => x.tok == tok).label}"); continue; }
                    ctxs.Add((tok, label));
                }
                foreach (var (tok, label) in ctxs.OrderBy(x => x.tok))
                {
                    var r = new ComboRow
                    {
                        Key = $"{m.Id}|{e.Id}|{tok}", ModelId = m.Id, ModelName = m.Name, ModelFile = m.Files.Count > 0 ? Path.GetFileName(m.Files[0]) : m.Name,
                        Format = m.Format, Quant = m.Quant, SizeBytes = m.SizeBytes, EngineId = e.Id, EngineKind = e.Kind, EngineName = e.Name, EngineVersion = e.Version,
                        EngineSource = e.Source, Context = tok, ContextLabel = label, CatalogId = m.CatalogId ?? e.CatalogId,
                    };
                    long need = m.SizeBytes + (m.KvBytesPerToken ?? 0) * tok + (1536L << 20);
                    if (need > usable)
                    {
                        r.Status = "skipped"; r.Label = "Didn't fit (RAM)";
                        r.Detail = $"needs about {need / 1073741824.0:0} GB; the card ({vram / 1073741824.0:0} GB) plus usable RAM ({(ramTotal - (6L << 30)) / 1073741824.0:0} GB) hold {usable / 1073741824.0:0} GB";
                    }
                    rows.Add(r);
                }
            }
        return (rows, skipped);
    }

    /// <summary>A rough time for the plan, in minutes: loading, the speed runs at each depth, the quality tasks, and
    /// downloads at about 40 MB/s. Uses earlier Shootout speeds for the same model and engine when there are any.</summary>
    public static double EstimateMinutes(ShootoutSettings s, List<ComboRow> rows, List<ModelItem> models, Catalog cat)
    {
        var history = ShootoutRun.All().SelectMany(r => r.Rows).Where(r => r.Status == "done").ToList();
        double sec = 0;
        var qualityPairs = new HashSet<string>();
        foreach (var r in rows.Where(x => x.Status == "pending"))
        {
            var past = history.LastOrDefault(h => h.ModelId == r.ModelId && h.EngineKind == r.EngineKind);
            double write = past?.Write ?? 50, read = past?.Read ?? 1200;
            sec += 25 + r.SizeBytes / 1073741824.0 * 4;                            // start and load
            if (s.Writing || s.Reading) sec += SpeedRuns * (r.Context * 0.85 / read + AnswerTokens / write + 2) + 15;
            if (s.Quality != "none" && qualityPairs.Add(r.ModelId + r.EngineId))
                sec += (s.Quality == "full" ? 114 * (300 / write + 1.5) + 2 * (78000 / read) : 30 * (300 / write + 1.5) + 2 * (8000 / read));
            sec += 10;                                                             // stop
        }
        long dl = models.Where(m => m.CatalogId != null && rows.Any(r => r.ModelId == m.Id)).Select(m => cat.Models.FirstOrDefault(c => c.Id == m.CatalogId)).Where(c => c != null).Sum(c => Downloads.Remaining(c!));
        dl += rows.Select(r => r.CatalogId).Distinct().Select(id => cat.Engines.FirstOrDefault(c => c.Id == id)).Where(c => c != null).Sum(c => Downloads.Remaining(c!));
        sec += dl / (40.0 * 1048576);
        return sec / 60;
    }

    // ---------------- the run ----------------

    public async Task RunAsync(CancellationToken ct)
    {
        lock (Active) Active.Add(_run.Id);
        var sw = Stopwatch.StartNew();
        double before = _run.Seconds ?? 0;
        try
        {
            var left = Launcher.KillLeftovers();
            if (left.Count > 0) _run.Notes.Add($"{DateTime.Now:HH:mm} ended engines left over from an earlier run: {string.Join(", ", left)}");
            if (_run.Started.Length == 0) _run.Started = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            Save("running");
            var todo = _run.Rows.Where(r => r.Status == "pending").ToList();
            int total = _run.Rows.Count, doneBefore = _run.Rows.Count(r => r.Status != "pending");
            for (int i = 0; i < todo.Count; i++)
            {
                await GateAsync(ct);
                var row = todo[i];
                double f0 = (doneBefore + i) / (double)Math.Max(1, total), f1 = (doneBefore + i + 1) / (double)Math.Max(1, total);
                _next = todo.Skip(i + 1).FirstOrDefault(r => NeedsDownload(r) && !SameFiles(r, row));
                await RunComboAsync(row, f0, f1, ct);
                row.When = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                _run.Seconds = before + sw.Elapsed.TotalSeconds;
                Save();
                RowDone?.Invoke(row);
            }
            _run.Finished = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            Save("done");
            Say("Shootout finished.", 1);
        }
        catch (OperationCanceledException)
        {
            _run.Seconds = before + sw.Elapsed.TotalSeconds;
            Save("cancelled");
            Say("Cancelled. Finished rows are saved; the rest can be resumed.", 0);
        }
        finally
        {
            _prefetchCts?.Cancel();
            try { if (_prefetch != null) await _prefetch; } catch { }
            await FinishOllamaAsync();
            var left = Launcher.KillLeftovers();
            if (left.Count > 0) { _run.Notes.Add($"{DateTime.Now:HH:mm} ended leftover engine processes: {string.Join(", ", left)}"); _run.Save(); }
            lock (Active) Active.Remove(_run.Id);
        }
    }

    async Task FinishOllamaAsync()
    {
        var o = _engines.FirstOrDefault(e => e.Kind == "Ollama");
        if (o == null || _run.OllamaImports.Count == 0 && _ollamaStartedPort == null && Launcher.PendingImports().Count == 0) return;
        await Launcher.FinishOllamaAsync(o, _run.OllamaImports, _ollamaStartedPort != null, _ollamaStartedPort ?? 11434);
        _run.Notes.Add($"Ollama: removed the test imports ({string.Join(", ", _run.OllamaImports)})");
        _run.OllamaImports.Clear(); _run.Save();
    }
    int? _ollamaStartedPort;

    ComboRow? _next;
    bool SameFiles(ComboRow a, ComboRow b) => a.ModelId == b.ModelId && (a.EngineId == b.EngineId || _engines.FirstOrDefault(e => e.Id == a.EngineId)?.CatalogId == null);

    bool NeedsDownload(ComboRow r)
    {
        var m = _models.FirstOrDefault(x => x.Id == r.ModelId);
        var e = _engines.FirstOrDefault(x => x.Id == r.EngineId);
        return m?.CatalogId != null && !m.Files.All(File.Exists) || e?.CatalogId != null && !File.Exists(e.Exe);
    }

    void StartPrefetch(ComboRow? next, CancellationToken ct)
    {
        if (next == null || _prefetch is { IsCompleted: false }) return;
        _prefetchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var t = _prefetchCts.Token;
        _prefetch = Task.Run(async () =>
        {
            try { await EnsureDownloadedAsync(next, t, prefetch: true); }
            catch (Exception ex) when (ex is not OperationCanceledException) { DownloadProgress?.Invoke("Download for the next combo paused: " + ex.Message); }
        }, t);
    }

    readonly SemaphoreSlim _dl = new(1, 1);

    async Task EnsureDownloadedAsync(ComboRow r, CancellationToken ct, bool prefetch = false)
    {
        var m = _models.First(x => x.Id == r.ModelId); var e = _engines.First(x => x.Id == r.EngineId);
        var entries = new List<CatalogEntry>();
        if (m.CatalogId != null && _cat.Models.FirstOrDefault(c => c.Id == m.CatalogId) is { } mc) entries.Add(mc);
        if (e.CatalogId != null && _cat.Engines.FirstOrDefault(c => c.Id == e.CatalogId) is { } ec) entries.Add(ec);
        await _dl.WaitAsync(ct);
        try
        {
            foreach (var c in entries)
            {
                long need = Downloads.Remaining(c);
                if (need <= 0) continue;
                var room = Downloads.RoomFor(need);
                if (!room.Ok)
                {
                    if (prefetch) { DownloadProgress?.Invoke($"Not downloading {c.Name} ahead: the disk would drop below 10% free."); return; }
                    throw new ComboFailure("Not enough disk space", $"{c.Name} needs {need / 1073741824.0:0.0} GB; {room.Drive} would fall below 10% free");
                }
                await Downloads.DownloadAsync(c, _cat, p => DownloadProgress?.Invoke($"{(prefetch ? "Next combo: " : "")}{p.Text} · {p.Done / 1073741824.0:0.0} of {p.Total / 1073741824.0:0.0} GB"), DownloadGateAsync, ct);
                DownloadProgress?.Invoke($"{c.Name}: downloaded and checked (SHA-256 OK).");
            }
            if (e.CatalogId != null && !File.Exists(e.Exe))
            {   // a downloaded engine: point at its program now that it's unpacked
                var c = _cat.Engines.First(x => x.Id == e.CatalogId);
                var exeName = e.Kind switch { "LlamaCpp" => "llama-server.exe", "Ollama" => "ollama.exe", "Basalt" => "basalt.exe", _ => "" };
                var found = Directory.Exists(Downloads.EngineFolder(c)) ? Directory.GetFiles(Downloads.EngineFolder(c), exeName, SearchOption.AllDirectories).FirstOrDefault() : null;
                if (found != null) e.Exe = found;
            }
        }
        finally { _dl.Release(); }
    }

    async Task RunComboAsync(ComboRow row, double f0, double f1, CancellationToken ct)
    {
        if (row.Status != "pending") return;
        var m = _models.FirstOrDefault(x => x.Id == row.ModelId); var e = _engines.FirstOrDefault(x => x.Id == row.EngineId);
        string head = $"{row.ModelName} · {row.EngineName} {row.EngineVersion} · {row.ContextLabel}";
        if (m == null || e == null) { Fail(row, "Failed to load", "the model or engine is no longer on this PC"); return; }
        EngineSession? s = null;
        var tel = new Telemetry(_gpu, _gpuLock);
        using var telCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var telTask = tel.RunAsync(telCts.Token);
        try
        {
            Say($"{head} · getting files…", f0);
            try { await EnsureDownloadedAsync(row, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not ComboFailure) { throw new ComboFailure("Download failed", ex.Message); }
            StartPrefetch(_next, ct);          // this combo's files are here: fetch the next one's while this one is tested
            // clearly too big for the memory free right now: don't try
            var (vram, _, avail) = Memory(_gpu);
            long need = row.SizeBytes + (m.KvBytesPerToken ?? 0) * row.Context + (1536L << 20);
            if (need > vram + avail - (2L << 30))
            { Fail(row, "Didn't fit (RAM)", $"needs about {need / 1073741824.0:0} GB; free right now: {vram / 1073741824.0:0} GB on the card + {avail / 1073741824.0:0} GB RAM"); return; }

            Say($"{head} · starting the engine…", f0);
            var load = Stopwatch.StartNew();
            s = await Launcher.StartAsync(e, m, row.Context, _run.Dir, t => Say($"{head} · {t}", f0), ct);
            if (s.OllamaImport != null && !_run.OllamaImports.Contains(s.OllamaImport)) { _run.OllamaImports.Add(s.OllamaImport); _run.Save(); }
            if (s.OllamaStartedByUs) _ollamaStartedPort = s.Port;
            var timeout = TimeSpan.FromSeconds(Math.Min(1500, 180 + row.SizeBytes / 1073741824.0 * 12));
            await Launcher.WaitReadyAsync(s, timeout, t => Say($"{head} · loading: {t}", f0), ct);
            var cold = !m.Files.All(_loadedFiles.Contains);
            Say($"{head} · warm-up (not counted)…", f0 + (f1 - f0) * 0.1);
            var warm = await ChatAsync(s, "Reply with the single word: ready.", 8, TimeSpan.FromMinutes(Math.Max(5, timeout.TotalMinutes)), ct);
            if (warm.Error != null) throw new ComboFailure(Launcher.LogSaysOom(s) ? "Didn't fit (VRAM)" : "Failed to load", warm.Error);
            row.LoadSeconds = Math.Round(load.Elapsed.TotalSeconds, 1);
            row.StartKind = cold ? "cold" : "warm";
            foreach (var f in m.Files) _loadedFiles.Add(f);

            if (_run.Settings.Writing || _run.Settings.Reading)
            {
                var prompt = DepthPrompt(row.Context);
                var hits = new List<double>(); int offered = 0, accepted = 0;
                for (int i = 1; i <= SpeedRuns; i++)
                {
                    await GateAsync(ct);
                    Say($"{head} · speed run {i} of {SpeedRuns} at {row.ContextLabel} (downloads paused)…", f0 + (f1 - f0) * (0.15 + 0.35 * (i - 1) / SpeedRuns));
                    _measuring = true;
                    StreamResult res;
                    try { res = await ChatAsync(s, $"Test {Guid.NewGuid():N} (ignore this line).\n\n" + prompt, AnswerTokens, TimeSpan.FromSeconds(120 + row.Context / 150.0), ct, row.Context); }
                    finally { _measuring = false; }
                    if (res.Error != null) throw new InvalidOperationException(res.Error);
                    var st = res.Stats;
                    row.PromptTokens = st.PromptTokens; row.OutputTokens = st.OutputTokens;
                    double? w = st.DecodeTokS ?? (st.OutputTokens is > 1 && st.TotalS is double tt && st.TtftS is double ft && tt > ft ? (st.OutputTokens - 1) / (tt - ft) : null);
                    int read = Math.Max(0, (st.PromptTokens ?? 0) - (st.CachedTokens ?? 0));
                    double? rd = st.PromptTokS ?? (read > 0 && st.TtftS is > 0 ? read / st.TtftS : null);
                    if (w != null) row.WriteRuns.Add(Math.Round(w.Value, 1));
                    if (rd != null) row.ReadRuns.Add(Math.Round(rd.Value, 0));
                    if (st.OutputTokens is > 0) _store.AddRequest(st, benchmark: true);
                    if (st.ExpertHit is double eh) hits.Add(eh);
                    if (st.DraftsOffered is int dOff && dOff > 0) { offered += dOff; accepted += st.DraftsAccepted ?? 0; }
                }
                row.ExpertHitPct = hits.Count > 0 ? Math.Round(100 * hits.Average(), 1) : null;
                row.DraftsOffered = offered > 0 ? offered : null; row.DraftsAccepted = offered > 0 ? accepted : null;
                if (_run.Settings.Writing && row.WriteRuns.Count > 0) row.Write = Median(row.WriteRuns);
                if (_run.Settings.Reading && row.ReadRuns.Count > 0) row.Read = Median(row.ReadRuns);
            }

            // quality: once per model and engine, at the largest context chosen for them (long-input tasks need room)
            if (_run.Settings.Quality != "none" && IsQualityRow(row))
            {
                var qr = new QualityRunner(s.Driver, s.ChatModel, _store) { FixedContext = row.Context };
                var only = _run.Settings.Quality == "quick" ? QualityRunner.QuickIds : null;
                var q = await qr.RunAsync((t, f) => Say($"{head} · {t}", f0 + (f1 - f0) * (0.5 + 0.48 * f)), ct, only);
                if (q["status"]?.ToString() == "cancelled") throw new OperationCanceledException();
                row.Quality = q["overall"]?.GetValue<double?>();
                row.QualitySet = _run.Settings.Quality;
                int skippedTasks = (q["skipped"] as JsonObject)?.Count ?? 0, ran = q["tasks_run"]?.GetValue<int>() ?? 0;
                row.QualityNote = $"{ran} tasks at {row.ContextLabel}" + (skippedTasks > 0 ? $"; {skippedTasks} long-input task{(skippedTasks == 1 ? "" : "s")} skipped (context too small)" : "");
                q.Remove("tasks");
                row.QualityDetail = q;
                if (!Launcher.Alive(s)) throw new InvalidOperationException("the engine stopped during the quality check");
                foreach (var other in _run.Rows.Where(x => x.ModelId == row.ModelId && x.EngineId == row.EngineId && x != row))
                { other.Quality = row.Quality; other.QualitySet = row.QualitySet; other.QualityNote = "measured at " + row.ContextLabel; }
            }
            row.Status = "done"; row.Label = "";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            row.WriteRuns.Clear(); row.ReadRuns.Clear(); row.Write = row.Read = null; row.Status = "pending";   // measured again on resume
            throw;
        }
        catch (ComboFailure cf) { Fail(row, cf.Label, cf.Message); }
        catch (Exception ex)
        {
            bool alive = s != null && Launcher.Alive(s);
            bool oom = s != null && Launcher.LogSaysOom(s) || tel.RamFreeMin is long rf && rf < (1L << 30);
            if (ex is TimeoutException) Fail(row, "Timed out", ex.Message);
            else if (oom) Fail(row, "Ran out of memory partway", ex.Message);
            else if (!alive) Fail(row, "Crashed", (s != null ? Launcher.LogTail(s, 300) + " · " : "") + ex.Message);
            else Fail(row, "Failed to load", ex.Message);
        }
        finally
        {
            telCts.Cancel(); try { await telTask; } catch { }
            row.GpuTempMax = tel.TempMax; row.VramUsedGb = tel.VramMax is long v ? Math.Round(v / 1073741824.0, 1) : null;
            row.RamFreeMinGb = tel.RamFreeMin is long r ? Math.Round(r / 1073741824.0, 1) : null;
            row.VramFreeMinGb = tel.VramMax is long vm && tel.VramTotal is long vt && vt >= vm ? Math.Round((vt - vm) / 1073741824.0, 2) : null;
            if (row.Status == "pending") { row.LoadSeconds = null; row.StartKind = ""; row.GpuTempMax = null; row.VramUsedGb = null; row.RamFreeMinGb = null; row.VramFreeMinGb = null; }
            if (row.Status != "done") { row.ExpertHitPct = null; row.DraftsOffered = row.DraftsAccepted = null; }
            if (s != null) { Say($"{head} · stopping the engine…", f1); await Launcher.StopAsync(s); }
        }
    }

    bool IsQualityRow(ComboRow row) =>
        _run.Rows.Where(x => x.ModelId == row.ModelId && x.EngineId == row.EngineId && x.Status is "pending" or "done").OrderByDescending(x => x.Context).FirstOrDefault() == row
        || _run.Rows.Where(x => x.ModelId == row.ModelId && x.EngineId == row.EngineId && x != row).All(x => x.Status != "done" && x.Status != "pending");

    /// <summary>An engine's log tail made readable: no colour codes or timestamps, the error line(s) first.</summary>
    public static string PlainDetail(string detail)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(detail, @"\x1B?\[[0-9;]*m", "");
        var lines = s.Split('\n').Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"^\s*…?\s*[\d.:]{6,}\s+([A-Z]\s+)?", "").Trim()).Where(l => l.Length > 0).ToList();
        var errs = lines.Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, "fail|error|out of memory|exception|cannot|can't", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
        var pick = string.Join(" · ", (errs.Count > 0 ? errs.Take(2) : lines.TakeLast(2)).Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"\s+", " ")));
        return pick.Length > 0 ? pick : s.Trim();
    }

    /// <summary>One plain sentence for the table; the engine's own words stay in the tooltip.</summary>
    public static string Reason(ComboRow r)
    {
        var d = r.Detail;
        bool Has(string x) => d.Contains(x, StringComparison.OrdinalIgnoreCase);
        return r.Label switch
        {
            "Didn't fit (RAM)" or "Not enough disk space" or "Download failed" when d.Length < 140 => d,
            "Didn't fit (VRAM)" => "the engine ran out of graphics-card memory while loading",
            "Ran out of memory partway" => "memory ran out during the test, so the engine was stopped",
            "Timed out" => "no answer in time: " + d,
            "Crashed" => "the engine closed by itself during the test",
            _ when Has("failed to load model") || Has("unknown model architecture") || Has("invalid") || Has("corrupt") => "couldn't read the model file",
            _ when Has("couldn't import") => "Ollama couldn't import this model file",
            _ when Has("can't start") || Has("didn't start") => "the engine program didn't start",
            _ => d.Length > 90 ? d[..90] + "…" : d,
        };
    }

    void Fail(ComboRow row, string label, string detail)
    {
        detail = PlainDetail(detail);
        row.Status = "failed"; row.Label = label; row.Detail = detail.Length > 400 ? detail[..400] + "…" : detail;
        row.WriteRuns.Clear(); row.ReadRuns.Clear(); row.Write = row.Read = null;
    }

    static double Median(List<double> xs) { var s = xs.OrderBy(x => x).ToList(); return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2; }

    async Task<StreamResult> ChatAsync(EngineSession s, string prompt, int maxTokens, TimeSpan timeout, CancellationToken ct, int? ctxTokens = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var call = new ChatCall
        {
            Model = s.ChatModel, Messages = { ("user", prompt) }, MaxTokens = maxTokens, Temperature = 0, Seed = Seed, Thinking = false,
            ContextTokens = ctxTokens ?? s.Context,
        };
        var watch = Task.Run(async () =>
        {   // the engine dying, or the PC running out of RAM, ends the request at once
            while (!cts.IsCancellationRequested)
            {
                await Task.Delay(1000);
                if (!Launcher.Alive(s)) { cts.Cancel(); return "dead"; }
                if (Memory(null).ramAvail < (700L << 20)) { await Launcher.StopAsync(s); cts.Cancel(); return "oom"; }
            }
            return "";
        });
        var res = await s.Driver.ChatAsync(call, (_, _) => { }, cts.Token);
        ct.ThrowIfCancellationRequested();
        cts.Cancel();
        var why = await watch;
        if (why == "oom") throw new ComboFailure("Ran out of memory partway", "the PC ran out of RAM during the test, so the engine was stopped");
        if (why == "dead") throw new ComboFailure(Launcher.LogSaysOom(s) ? "Ran out of memory partway" : "Crashed", "the engine stopped during the test: " + Launcher.LogTail(s, 300));
        if (res.Stopped) throw new TimeoutException($"no answer within {timeout.TotalSeconds:0} s");
        return res;
    }

    /// <summary>The fixed test document (Pride and Prejudice, the benchmark's text, repeated as needed) cut to fill the
    /// context, with a short task at the end. The same text for every engine; a unique first line defeats prompt caches.</summary>
    public static string DepthPrompt(int ctx)
    {
        var man = JsonNode.Parse(File.ReadAllText(Path.Combine(Paths.Prompts, "manifest.json")))!["prompts"]!["verylong"]!;
        double cpt = man["chars"]!.GetValue<double>() / man["tokens"]!.GetValue<double>();
        int tokens = (int)((ctx - AnswerTokens - 600) * 0.9);
        int chars = (int)(Math.Max(200, tokens) * cpt);
        var src = File.ReadAllText(Path.Combine(Paths.Prompts, "verylong.txt"), Encoding.UTF8);
        int a = src.IndexOf("<excerpt>", StringComparison.Ordinal), b = src.IndexOf("</excerpt>", StringComparison.Ordinal);
        var body = a >= 0 && b > a ? src[(a + 9)..b].Trim() : src;
        var sb = new StringBuilder();
        for (int part = 1; sb.Length < chars; part++) { if (part > 1) sb.Append($"\n\n[Part {part}]\n\n"); sb.Append(body); }
        var text = sb.ToString(0, chars);
        var cut = text.LastIndexOf("\n\n", StringComparison.Ordinal); if (cut > chars * 0.95) text = text[..cut];
        return "<document>\n" + text + "\n</document>\n\nWrite a plain summary of the document above in about 200 words.";
    }

    // ---------------- hardware ----------------

    public static JsonObject HardwareInfo(IGpuSource? gpu)
    {
        var (vram, ram, _) = Memory(gpu);
        string cpu = "";
        try { cpu = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "")?.ToString()?.Trim() ?? ""; } catch { }
        return new JsonObject
        {
            ["cpu"] = cpu, ["gpu"] = gpu?.Name ?? "none (CPU only)", ["vram_gb"] = vram > 0 ? Math.Round(vram / 1073741824.0, 0) : null,
            ["ram_gb"] = Math.Round(ram / 1073741824.0, 0), ["driver"] = gpu?.Driver,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    /// <summary>GPU temperature, card memory and free RAM through one combo (once a second).</summary>
    sealed class Telemetry
    {
        readonly IGpuSource? _gpu; readonly object _lock;
        public double? TempMax; public long? VramMax, RamFreeMin, VramTotal;
        public Telemetry(IGpuSource? gpu, object l) { _gpu = gpu; _lock = l; }
        public async Task RunAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (_gpu != null)
                    {
                        lock (_lock) _gpu.Update();
                        if (_gpu.CoreTemp is double t) TempMax = Math.Max(TempMax ?? 0, t);
                        if (_gpu.VramUsed is long v) VramMax = Math.Max(VramMax ?? 0, v);
                        VramTotal ??= _gpu.VramTotal;
                    }
                    var a = Memory(null).ramAvail;
                    RamFreeMin = Math.Min(RamFreeMin ?? long.MaxValue, a);
                }
                catch { }
                try { await Task.Delay(1000, ct); } catch { return; }
            }
        }
    }
}
