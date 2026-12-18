using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIMonitor.Services;

/// <summary>One engine package Strata has installed (from `strata components engines --output json`).</summary>
public sealed record StrataEngineEntry(string Family, string Folder, string Version, string Path, bool Active, bool Newest, bool Pinned, bool CanUse);

/// <summary>Strata updates its engine by itself. This keeps an eye on it for the user:
///  - notices when the engine version changes (live, from the engine; the first time from the last benchmark's receipt),
///  - after a change, a quick speed check is run once (MainWindow.StrataWatch) and compared with the last numbers of the
///    previous version, warning when it is more than 5% slower,
///  - keeps a copy of the previous engine folder in AI Monitor's data (Strata's updater keeps only one older engine and
///    removes old ones), so a rollback stays possible,
///  - rolls back with Strata's own switch (`strata components use VERSION`), and back with `use newest`.
/// Auto-update stays on: Strata keeps downloading; a pinned (rolled-back) engine just stays in use until "use newest".</summary>
public sealed class StrataVersions
{
    public const double SlowerLimit = 0.95;            // more than 5% slower = warn

    // ---------- where Strata's command line is ----------
    public string Cli = "", DataDir = "";

    public static StrataVersions FromSettings()
    {
        var s = Profile.S;
        string Or(string v, string d) => string.IsNullOrWhiteSpace(v) ? d : Environment.ExpandEnvironmentVariables(v.Trim());
        return new StrataVersions
        {
            Cli = Profile.StrataCli(),
            DataDir = Profile.StrataDataDir(),
        };
    }

    public bool CliFound => File.Exists(Cli);

    /// <summary>Runs one `strata` command, its output read by AI Monitor. Returns the exit code and its standard output.</summary>
    public async Task<(int code, string output)> RunAsync(string args, CancellationToken ct, int timeoutS = 180)
    {
        var psi = AIMonitor.Commands.Cmd.Captured(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /s /c \"\"{Cli}\" {args}\"");
        psi.StandardOutputEncoding = Encoding.UTF8; psi.StandardErrorEncoding = Encoding.UTF8;
        if (DataDir.Length > 0) psi.Environment["STRATA_DATA_DIR"] = DataDir;
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        using var p = AIMonitor.Commands.Cmd.Start(psi, "Strata")!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutS));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(entireProcessTree: true); } catch { } throw; }
        var o = await outTask; var e = await errTask;
        return (p.ExitCode, o.Length > 0 ? o : e);
    }

    /// <summary>The installed engines (all families). Empty when the command line isn't there or fails.</summary>
    public async Task<List<StrataEngineEntry>> EnginesAsync(CancellationToken ct)
    {
        var list = new List<StrataEngineEntry>();
        if (!CliFound) return list;
        var (code, output) = await RunAsync("components engines --output json", ct, 60);
        if (code != 0) return list;
        var json = output[output.IndexOf('{')..];
        if (JsonNode.Parse(json)?["families"] is not JsonArray fams) return list;
        foreach (var f in fams.OfType<JsonObject>())
            foreach (var e in (f["engines"] as JsonArray ?? new()).OfType<JsonObject>())
                list.Add(new StrataEngineEntry(e["family"]?.ToString() ?? f["family"]?.ToString() ?? "", e["folder"]?.ToString() ?? "", e["version"]?.ToString() ?? "",
                    e["path"]?.ToString() ?? "", B(e, "active"), B(e, "newest"), B(e, "pinned"), B(e, "can_use")));
        return list;
        static bool B(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    }

    /// <summary>Switch to an installed engine (a rollback pins it), or "newest" to follow updates again. The model must be stopped.</summary>
    public async Task<(bool ok, string message)> UseAsync(string folderOrNewest, string family, CancellationToken ct)
    {
        var (code, output) = await RunAsync($"components use {folderOrNewest} --family {family} --output json", ct, 120);
        if (code == 0) return (true, "");
        try { var j = JsonNode.Parse(output[output.IndexOf('{')..]); return (false, j?["error"]?.ToString() ?? j?["message"]?.ToString() ?? output.Trim()); }
        catch { return (false, output.Trim()); }
    }

    // ---------- what AI Monitor remembers (<data>\strata-versions.json) ----------
    public sealed class State
    {
        public string? LastVersion { get; set; }        // the engine version seen last
        public string? PreviousVersion { get; set; }    // the one before it (what a rollback returns to)
        public string? PreviousFolder { get; set; }     // its package folder name
        public string? Family { get; set; }             // its family for `strata components use` (e.g. shape:q4_lite)
        public string? PendingCheck { get; set; }       // a version whose speed check hasn't run yet
        public string? KeptCopy { get; set; }           // AI Monitor's own copy of the previous engine folder
        public string? RolledBackFrom { get; set; }     // set while a rollback is in effect (the newer version)
        public List<Check> Checks { get; set; } = new();
    }

    public sealed class Check
    {
        public string Version { get; set; } = "";
        public string Against { get; set; } = "";
        public string Date { get; set; } = "";
        public string Verdict { get; set; } = "";       // ok | slower | no-baseline
        public long RunId { get; set; }
        public double NewWrite { get; set; }
        public double OldWrite { get; set; }
        public double Ratio { get; set; }
        public double? NewRead { get; set; }
        public double? OldRead { get; set; }
        public bool Dismissed { get; set; }
    }

    static string StateFile => System.IO.Path.Combine(Paths.Data, "strata-versions.json");
    static readonly JsonSerializerOptions Js = new() { WriteIndented = true };
    public State S = new();

    public void Load()
    {
        try { if (File.Exists(StateFile)) S = JsonSerializer.Deserialize<State>(File.ReadAllText(StateFile)) ?? new(); } catch { S = new(); }
    }
    public void Save()
    {
        try { Directory.CreateDirectory(Paths.Data); File.WriteAllText(StateFile, JsonSerializer.Serialize(S, Js)); }
        catch (Exception ex) { App.LogError("strata versions", ex); }
    }

    /// <summary>The live engine reported this version. Returns true when it differs from the last one seen (a change to check).
    /// The very first time, the last benchmark's engine version stands in for "last seen", so an update that came before
    /// AI Monitor started watching is still noticed.</summary>
    public bool Seen(string version, Store store)
    {
        if (version.Length == 0) return false;
        if (S.LastVersion == null)
            S.LastVersion = LastBenchVersion(store) ?? version;
        if (S.LastVersion == version)
        {   // the version we know (also: back on the newer one after a rollback)
            if (S.RolledBackFrom != null) { S.RolledBackFrom = null; Save(); }
            return false;
        }
        if (S.RolledBackFrom != null && version == S.PreviousVersion) return false;      // our own rollback, not an update
        S.PreviousVersion = S.LastVersion;
        S.LastVersion = version;
        S.PendingCheck = version;
        S.PreviousFolder = null; S.Family = null;
        Save();
        return true;
    }

    /// <summary>The engine version of the newest finished benchmark of Strata (from its receipt).</summary>
    public static string? LastBenchVersion(Store store)
    {
        foreach (var r in store.Runs(200).Where(r => r.Status == "done"))
            try
            {
                var e = JsonNode.Parse(r.ReceiptJson)?["engine"];
                if (e?["name"]?.ToString() == "Strata" && e["version"]?.ToString() is { Length: > 0 } v) return v;
            }
            catch { }
        return null;
    }

    /// <summary>Speed of a benchmark run, comparable between a quick and a full run: the average writing speed over the
    /// 500- and 20K-token prompts (cold and warm), and the 20K reading speed.</summary>
    public static (double write, double? read)? Speed(Store store, long runId)
    {
        var stats = store.Results(runId).Where(s => s.Size is "short" or "medium").ToList();
        var writes = stats.Where(s => s.Write.Avg > 0).Select(s => s.Write.Avg).ToList();
        if (writes.Count == 0) return null;
        var read = stats.FirstOrDefault(s => s.Size == "medium" && s.Kind == "cold")?.Read?.Avg;
        return (writes.Average(), read is > 0 ? read : null);
    }

    /// <summary>The newest finished benchmark run of this Strata version on this model, or null.</summary>
    public static long? BaselineRun(Store store, string version, string model)
    {
        foreach (var r in store.Runs(200).Where(r => r.Status == "done"))
            try
            {
                var e = JsonNode.Parse(r.ReceiptJson)?["engine"];
                if (e?["name"]?.ToString() == "Strata" && e["version"]?.ToString() == version && (model.Length == 0 || e["model"]?.ToString() == model)
                    && Speed(store, r.Id) != null) return r.Id;
            }
            catch { }
        return null;
    }

    // ---------- keeping the previous engine ----------
    static string KeepDir => System.IO.Path.Combine(Paths.Data, "strata-engines");

    /// <summary>Copy the previous engine's folder into AI Monitor's data (once), and drop older copies. Returns a line for the user.</summary>
    public async Task<string> KeepPreviousAsync(List<StrataEngineEntry> engines, string currentVersion, CancellationToken ct)
    {
        var current = engines.FirstOrDefault(e => e.Active && e.Version == currentVersion) ?? engines.FirstOrDefault(e => e.Version == currentVersion);
        if (current == null || S.PreviousVersion == null) return "";
        var prev = engines.FirstOrDefault(e => e.Family == current.Family && e.Version == S.PreviousVersion);
        S.Family = current.Family;
        if (prev == null)
        {
            if (S.KeptCopy != null && Directory.Exists(S.KeptCopy) && System.IO.Path.GetFileName(S.KeptCopy).StartsWith(S.PreviousVersion + "-"))
            { S.PreviousFolder = System.IO.Path.GetFileName(S.KeptCopy); Save(); return $"Strata removed {S.PreviousVersion}; Tired's AI Monitor's copy is kept for a rollback."; }
            Save();
            return $"Strata {S.PreviousVersion} is no longer on this PC, so a rollback isn't possible.";
        }
        S.PreviousFolder = prev.Folder;
        var dest = System.IO.Path.Combine(KeepDir, prev.Folder);
        if (S.KeptCopy == dest && Directory.Exists(dest)) { Save(); return ""; }
        await Task.Run(() =>
        {
            var tmp = dest + ".copying";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            CopyDir(prev.Path, tmp, ct);
            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            Directory.Move(tmp, dest);
            foreach (var old in Directory.GetDirectories(KeepDir).Where(d => !d.Equals(dest, StringComparison.OrdinalIgnoreCase)))
                try { Directory.Delete(old, true); } catch { }
        }, ct);
        S.KeptCopy = dest;
        Save();
        return $"A copy of {S.PreviousVersion} is kept.";
    }

    static void CopyDir(string from, string to, CancellationToken ct)
    {
        Directory.CreateDirectory(to);
        foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(d.Replace(from, to));
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            File.Copy(f, f.Replace(from, to), overwrite: true);
        }
    }

    /// <summary>Before a rollback: if Strata removed the previous engine, put AI Monitor's copy back where Strata keeps engines
    /// (beside the current one), so Strata can switch to it. Its signature is checked by Strata as usual.</summary>
    public void RestorePreviousIfMissing(List<StrataEngineEntry> engines)
    {
        if (S.PreviousFolder == null || engines.Any(e => e.Folder == S.PreviousFolder)) return;
        if (S.KeptCopy == null || !Directory.Exists(S.KeptCopy)) throw new InvalidOperationException($"Strata {S.PreviousVersion} is no longer on this PC and there is no copy of it.");
        var current = engines.FirstOrDefault(e => e.Active) ?? throw new InvalidOperationException("Strata's engine folder wasn't found.");
        var target = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(current.Path)!, S.PreviousFolder);
        CopyDir(S.KeptCopy, target, CancellationToken.None);
    }
}
