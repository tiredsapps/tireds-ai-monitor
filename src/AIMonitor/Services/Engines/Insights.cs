using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIMonitor.Services.Engines;

/// <summary>Checks that keep a number honest: a value outside its possible range is treated as not reported (and named in
/// a note), so a dial never shows garbage after an engine update changes a format.</summary>
public static class Sane
{
    /// <summary>A share 0–1, else null.</summary>
    public static double? Frac(double? v) => v is double d && !double.IsNaN(d) && d >= 0 && d <= 1 ? d : null;
    /// <summary>A size in MiB that a PC can have (0 to 1 TiB), else null.</summary>
    public static double? Mib(double? v) => v is double d && !double.IsNaN(d) && d >= 0 && d < 1 << 20 ? d : null;
    public static int? Count(int? v, int max = 10_000_000) => v is int i && i >= 0 && i <= max ? i : null;
    internal static double? Num(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
}

/// <summary>Reads Strata's engine log (%LOCALAPPDATA%\Strata\launch\PRESET.engine.log, the engine's own console output):
/// the start-up lines say where each part of the model went (RAM or the card), and after each reply the engine writes its
/// expert-cache hit rate and the share of KV cache reads that hit VRAM. Read-only; the file is opened shared.</summary>
public sealed class StrataLog
{
    /// <summary>One reply as the engine log records it.</summary>
    public sealed record Reply(int Prompt, int Reused, int Generated, double? ExpertHit, double? KvHit, long Order);

    public sealed class Facts
    {
        public double? PleGib; public bool PleLocked;
        public int? KvCellsVram, KvCellsTotal; public double? KvRamGib;
        public double? DraftHeadMib, VramFreeMib;
        public string? EnginePath, Cuda;
        public bool Started;                       // an "engine started" line was found
        public List<Reply> Replies = new();
        public HashSet<string> Seen = new();       // which kinds of line were found (for the format check)
    }

    readonly string _path;
    long _len = -1; DateTime _mtime;
    Facts _last = new();
    public StrataLog(string path) { _path = path; }
    public string Path_ => _path;

    public static string PathFor(string preset) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Strata", "launch", preset + ".engine.log");

    static readonly Regex RxStart = new(@"engine started: (?<exe>.+?\.exe)\b", RegexOptions.Compiled);
    static readonly Regex RxPle = new(@"--ple-io ram chosen .*?the table is (?<g>[\d.]+) GiB", RegexOptions.Compiled);
    static readonly Regex RxPleLocked = new(@"PLE table locked in RAM", RegexOptions.Compiled);
    static readonly Regex RxKvCells = new(@"KV streaming: (?<v>\d+) of (?<t>\d+) cells per \w+ layer in VRAM, the K/V in (?<g>[\d.]+) GiB of pinned RAM", RegexOptions.Compiled);
    static readonly Regex RxDraft = new(@"strata mtp: draft layer loaded .*?, (?<m>\d+) MiB of VRAM", RegexOptions.Compiled);
    static readonly Regex RxFree = new(@"strata serve: (?<m>\d+) MiB of VRAM free with everything loaded", RegexOptions.Compiled);
    static readonly Regex RxPrompt = new(@"strata serve: prompt (?<p>\d+) tokens = (?<r>\d+) reused \+ \d+ read in [^,]*, (?<g>\d+) generated in", RegexOptions.Compiled);
    static readonly Regex RxHit = new(@"strata serve: decode expert cache hit rate: (?<h>[\d.]+)%", RegexOptions.Compiled);
    static readonly Regex RxKvHit = new(@"strata serve: KV streaming: (?<h>[\d.]+)% of \d+ block reads hit VRAM", RegexOptions.Compiled);

    /// <summary>The facts of the engine's latest start. Re-reads only when the file changed. Never throws.</summary>
    public Facts Read()
    {
        try
        {
            var fi = new FileInfo(_path);
            if (!fi.Exists) return _last = new Facts();
            if (fi.Length == _len && fi.LastWriteTimeUtc == _mtime) return _last;
            const long Tail = 8L << 20;                       // the latest start is near the end; 8 MB is plenty
            using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > Tail) fs.Seek(-Tail, SeekOrigin.End);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            var text = sr.ReadToEnd();
            _len = fi.Length; _mtime = fi.LastWriteTimeUtc;
            return _last = Parse(text);
        }
        catch { return _last; }
    }

    public static Facts Parse(string text)
    {
        var f = new Facts();
        var lines = text.Split('\n');
        int start = 0;
        for (int i = lines.Length - 1; i >= 0; i--)
            if (lines[i].Contains(" engine started: ") && lines[i].Contains(".exe")) { start = i; f.Started = true; break; }
        Reply? cur = null; long order = 0;
        for (int i = start; i < lines.Length; i++)
        {
            var l = lines[i].TrimEnd('\r');
            Match m;
            if (f.EnginePath == null && (m = RxStart.Match(l)).Success) { f.EnginePath = m.Groups["exe"].Value; f.Seen.Add("engine_path"); continue; }
            if ((m = RxPrompt.Match(l)).Success)
            {
                if (cur != null) f.Replies.Add(cur);
                cur = new Reply(int.Parse(m.Groups["p"].Value), int.Parse(m.Groups["r"].Value), int.Parse(m.Groups["g"].Value), null, null, order++);
                f.Seen.Add("reply_line");
                continue;
            }
            if ((m = RxHit.Match(l)).Success)
            {
                f.Seen.Add("expert_hit");
                if (cur != null && cur.ExpertHit == null) cur = cur with { ExpertHit = Sane.Frac(Sane.Num(m.Groups["h"].Value) / 100) };
                continue;
            }
            if ((m = RxKvHit.Match(l)).Success)
            {
                f.Seen.Add("kv_hit");
                if (cur != null && cur.KvHit == null) cur = cur with { KvHit = Sane.Frac(Sane.Num(m.Groups["h"].Value) / 100) };
                continue;
            }
            if ((m = RxKvCells.Match(l)).Success)
            {
                f.KvCellsVram = Sane.Count(int.Parse(m.Groups["v"].Value)); f.KvCellsTotal = Sane.Count(int.Parse(m.Groups["t"].Value));
                f.KvRamGib = Sane.Mib(Sane.Num(m.Groups["g"].Value) * 1024) / 1024; f.Seen.Add("kv_ram"); continue;
            }
            if ((m = RxPle.Match(l)).Success) { f.PleGib = Sane.Mib(Sane.Num(m.Groups["g"].Value) * 1024) / 1024; f.Seen.Add("ple"); continue; }
            if (RxPleLocked.IsMatch(l)) { f.PleLocked = true; continue; }
            if ((m = RxDraft.Match(l)).Success) { f.DraftHeadMib = Sane.Mib(Sane.Num(m.Groups["m"].Value)); f.Seen.Add("draft_head"); continue; }
            if ((m = RxFree.Match(l)).Success) { f.VramFreeMib = Sane.Mib(Sane.Num(m.Groups["m"].Value)); continue; }
        }
        if (cur != null) f.Replies.Add(cur);
        if (f.EnginePath != null)
        {
            try
            {
                var build = Path.Combine(Path.GetDirectoryName(f.EnginePath) ?? "", "BUILD.json");
                if (File.Exists(build))
                {
                    using var d = JsonDocument.Parse(File.ReadAllText(build));
                    if (d.RootElement.TryGetProperty("cuda", out var c) && c.ValueKind == JsonValueKind.String) { f.Cuda = c.GetString(); f.Seen.Add("cuda"); }
                }
            }
            catch { }
        }
        return f;
    }

    /// <summary>The log's record of one reply: the newest line with the same prompt, reused and generated counts.</summary>
    public static Reply? Match(Facts f, int prompt, int reused, int generated) =>
        f.Replies.LastOrDefault(r => r.Prompt == prompt && r.Reused == reused && r.Generated == generated);
}

/// <summary>The update watchdog's stats-format check. For each engine it remembers which stats the current version
/// reports; after an update (a new version), a stat the old version reported and the new one doesn't is named in a
/// plain note, and its dial stays hidden. Stats that only appear after a reply are only judged once a reply was seen.
/// Kept in the data folder (engine-stats-format.json).</summary>
public sealed class StatsFormat
{
    public sealed class Entry
    {
        public string Version { get; set; } = "";
        public List<string> Seen { get; set; } = new();
        public string? PrevVersion { get; set; }
        public List<string> PrevSeen { get; set; } = new();
    }

    public Dictionary<string, Entry> Engines { get; set; } = new();

    /// <summary>The stats each engine can report, by key, with the plain name used in a note. Reply stats need a reply.</summary>
    public static readonly Dictionary<string, (string name, bool reply)> Names = new()
    {
        ["expert_hit"] = ("the expert hit rate", true), ["mtp"] = ("the MTP drafts", true), ["kv_hit"] = ("the KV cache hit rate", true),
        ["expert_slots"] = ("how many experts are on the card", false), ["arena"] = ("the RAM copy of the experts", false),
        ["ple"] = ("the PLE table size", false), ["kv_ram"] = ("the KV cache split", false), ["vram_free"] = ("free VRAM", false),
        ["workers"] = ("the CPU workers", false), ["cuda"] = ("the CUDA version", false), ["draft_head"] = ("the MTP draft layer size", false),
        ["placement"] = ("how much of the model is on the card", false),
    };

    static string FilePath => Path.Combine(Paths.Data, "engine-stats-format.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static StatsFormat Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<StatsFormat>(File.ReadAllText(FilePath)) ?? new(); } catch { }
        return new();
    }

    void Save() { try { Directory.CreateDirectory(Paths.Data); File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json)); } catch { } }

    /// <summary>Records what this version reports and returns a note for each stat the previous version reported and
    /// this one doesn't. hadReply: a reply was seen since the engine started (so reply stats can be judged).</summary>
    public List<string> Check(string engine, string version, ICollection<string> present, bool hadReply)
    {
        var notes = new List<string>();
        if (version.Length == 0) return notes;
        if (!Engines.TryGetValue(engine, out var e)) { Engines[engine] = e = new Entry { Version = version }; }
        bool changed = false;
        if (e.Version != version)
        {   // an update: what the old version reported becomes the yardstick
            e.PrevVersion = e.Version; e.PrevSeen = e.Seen.ToList(); e.Version = version; e.Seen = new(); changed = true;
        }
        foreach (var k in present) if (!e.Seen.Contains(k)) { e.Seen.Add(k); changed = true; }
        if (changed) Save();
        if (e.PrevVersion != null)
            foreach (var k in e.PrevSeen)
                if (!e.Seen.Contains(k) && Names.TryGetValue(k, out var n) && (!n.reply || hadReply))
                    notes.Add($"Since the update to {engine} {version}, the engine no longer reports {n.name} ({e.PrevVersion} did), so it is hidden.");
        return notes;
    }
}
