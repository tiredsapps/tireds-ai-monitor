using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace AIMonitor.Services.Shootout;

/// <summary>One thing the Shootout downloaded (a model file, or an engine's unpacked folder with the files it holds).</summary>
public sealed class DownloadRecord
{
    public string CatalogId { get; set; } = "";
    public string Kind { get; set; } = "";          // model | engine
    public string Path { get; set; } = "";          // the file, or the engine's folder
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public List<string> Files { get; set; } = new();   // engine folders: every file put there (relative), so nothing else is ever deleted
    public string At { get; set; } = "";
}

public sealed record DownloadProgress(string Text, long Done, long Total);

/// <summary>Downloads only catalog entries, into the Shootout cache, resuming broken downloads and checking each file's
/// SHA-256. Keeps a list of exactly what it put there; clean-up deletes only those files, and only inside the cache.</summary>
public static class Downloads
{
    static readonly object L = new();

    /// <summary>The cache: the setting, else a folder on the drive with the most free space.</summary>
    public static string CacheFolder
    {
        get
        {
            if (Profile.S.ShootoutCacheFolder.Trim().Length > 0) return Profile.S.ShootoutCacheFolder.Trim();
            var best = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).OrderByDescending(d => d.AvailableFreeSpace).FirstOrDefault();
            var root = best?.RootDirectory.FullName ?? Path.GetPathRoot(AppContext.BaseDirectory)!;
            return Directory.Exists(Path.Combine(root, "AI")) ? Path.Combine(root, "AI", "shootout-cache") : (Directory.Exists(Path.Combine(root, "AIMonitor-shootout-cache")) ? Path.Combine(root, "AIMonitor-shootout-cache") : Path.Combine(root, "TiredsAIMonitor-shootout-cache"));
        }
    }

    static string ManifestPath => Path.Combine(CacheFolder, "downloaded.json");

    public static List<DownloadRecord> Manifest()
    {
        lock (L)
        {
            try { return File.Exists(ManifestPath) ? JsonSerializer.Deserialize<List<DownloadRecord>>(File.ReadAllText(ManifestPath)) ?? new() : new(); }
            catch { return new(); }
        }
    }

    static void SaveManifest(List<DownloadRecord> m)
    {
        lock (L)
        {
            Directory.CreateDirectory(CacheFolder);
            var tmp = ManifestPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(m, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, ManifestPath, true);
        }
    }

    public static bool IsDownloaded(string path) => Manifest().Any(r => r.Kind == "model" && r.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    static bool Inside(string path, string folder)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\') + "\\"; var f = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        return p.StartsWith(f, StringComparison.OrdinalIgnoreCase) && p.Length > f.Length;
    }

    // ---------------- what may be fetched ----------------

    static readonly string[] CdnHosts =
    {
        // Hugging Face's and GitHub's own domains (their CDNs change names: us.aws.cdn.hf.co, cas-bridge.xethub.hf.co, …);
        // what arrives is still checked against the list's SHA-256
        "huggingface.co", "hf.co", "github.com", "githubusercontent.com",
    };

    /// <summary>Is this address one the catalog could have produced? (An address pasted from a chat, a web page or a
    /// model card is refused unless it is exactly a listed file.)</summary>
    public static string? Refuse(string url, Catalog cat)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https") return "not an https address";
        foreach (var e in cat.All) foreach (var f in e.Files) if (e.UrlOf(f) == url) return null;
        return "it isn't on Tired's AI Monitor's approved download list";
    }

    // ---------------- room ----------------

    public sealed record Room(bool Ok, long FreeBefore, long FreeAfter, long KeepFree, string Drive);

    /// <summary>Would this much more fit, leaving 10% of the drive free?</summary>
    public static Room RoomFor(long bytes)
    {
        Directory.CreateDirectory(CacheFolder);
        var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(CacheFolder))!);
        long keep = d.TotalSize / 10, free = d.AvailableFreeSpace;
        return new Room(free - bytes >= keep, free, free - bytes, keep, d.Name);
    }

    /// <summary>Bytes still to fetch for an entry (files already complete in the cache don't count).</summary>
    public static long Remaining(CatalogEntry e) => e.Files.Sum(f =>
    {
        var dest = Dest(e, f);
        if (e.IsEngine && Manifest().Any(r => r.CatalogId == e.Id && r.Kind == "engine")) return 0;
        if (File.Exists(dest) && new FileInfo(dest).Length == f.Size && IsDownloaded(dest)) return 0;
        var part = dest + ".part";
        return f.Size - (File.Exists(part) ? Math.Min(new FileInfo(part).Length, f.Size) : 0);
    });

    public static string Dest(CatalogEntry e, CatalogFile f) => e.IsEngine
        ? Path.Combine(CacheFolder, "downloads", e.Id, f.Path)
        : Path.Combine(CacheFolder, "models", e.Publisher, e.Id, Path.GetFileName(f.Path));

    /// <summary>The model files of a catalog entry, where they are (or will be) in the cache.</summary>
    public static List<string> ModelFiles(CatalogEntry e) => e.Files.Select(f => Dest(e, f)).ToList();
    public static string EngineFolder(CatalogEntry e) => Path.Combine(CacheFolder, "engines", e.Id);

    /// <summary>Fetch every file of a catalog entry (resuming .part files), check each SHA-256, and for an engine unpack it.
    /// <paramref name="gate"/> is awaited between chunks: the Shootout pauses downloads while it measures speed.</summary>
    public static async Task DownloadAsync(CatalogEntry e, Catalog cat, Action<DownloadProgress> progress, Func<CancellationToken, Task> gate, CancellationToken ct)
    {
        if (Catalog.Check(e) is { } bad) throw new InvalidOperationException("Not downloaded: " + bad);
        long total = e.Size, before = 0;
        foreach (var f in e.Files)
        {
            var url = e.UrlOf(f);
            if (Refuse(url, cat) is { } why) throw new InvalidOperationException($"Not downloaded ({why}): {url}");
            var dest = Dest(e, f);
            if (e.IsEngine && Manifest().Any(r => r.CatalogId == e.Id && r.Kind == "engine")) { before += f.Size; continue; }
            if (File.Exists(dest) && new FileInfo(dest).Length == f.Size && (IsDownloaded(dest) || e.IsEngine)) { before += f.Size; continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var part = dest + ".part";
            for (int attempt = 1; ; attempt++)
            {
                try { await FetchAsync(url, part, f.Size, b => progress(new($"Downloading {Path.GetFileName(f.Path)}", before + b, total)), gate, ct); break; }
                catch (Exception ex) when (ex is HttpRequestException or IOException && !ct.IsCancellationRequested && attempt < 6)
                { progress(new($"Connection lost ({ex.Message}); resuming in {attempt * 5} s…", before, total)); await Task.Delay(attempt * 5000, ct); }
            }
            progress(new($"Checking {Path.GetFileName(f.Path)} (SHA-256)…", before + f.Size, total));
            var sha = await HashAsync(part, ct);
            if (!sha.Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(part);
                throw new InvalidOperationException($"{Path.GetFileName(f.Path)} failed its checksum (got {sha[..12]}…, expected {f.Sha256[..12]}…): deleted, not used.");
            }
            File.Move(part, dest, true);
            if (!e.IsEngine)
            {
                var m = Manifest(); m.RemoveAll(r => r.Path.Equals(dest, StringComparison.OrdinalIgnoreCase));
                m.Add(new DownloadRecord { CatalogId = e.Id, Kind = "model", Path = dest, Size = f.Size, Sha256 = sha, At = DateTime.Now.ToString("s") });
                SaveManifest(m);
            }
            before += f.Size;
        }
        if (e.IsEngine && !Manifest().Any(r => r.CatalogId == e.Id && r.Kind == "engine"))
        {
            var folder = EngineFolder(e);
            if (Directory.Exists(folder)) throw new InvalidOperationException($"{folder} already exists but isn't on the download list: left alone.");
            progress(new("Unpacking " + e.Name, total, total));
            var files = new List<string>();
            foreach (var f in e.Files)
            {
                using var z = ZipFile.OpenRead(Dest(e, f));
                foreach (var ent in z.Entries)
                {
                    if (ent.FullName.EndsWith('/')) continue;
                    var to = Path.GetFullPath(Path.Combine(folder, ent.FullName));
                    if (!Inside(to, folder)) throw new InvalidOperationException("The engine zip has a file outside its folder: not unpacked.");
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    ent.ExtractToFile(to, true);
                    files.Add(Path.GetRelativePath(folder, to));
                }
            }
            var m = Manifest();
            m.Add(new DownloadRecord { CatalogId = e.Id, Kind = "engine", Path = folder, Size = files.Sum(x => new FileInfo(Path.Combine(folder, x)).Length), Files = files.Distinct().ToList(), At = DateTime.Now.ToString("s") });
            SaveManifest(m);
            foreach (var f in e.Files) { try { File.Delete(Dest(e, f)); } catch { } }   // the zips: unpacked now
            try { Directory.Delete(Path.Combine(CacheFolder, "downloads", e.Id)); } catch { }
        }
    }

    // the fetching itself, and the hashing, are in AIMonitor.Downloads.dll
    static Task FetchAsync(string url, string part, long size, Action<long> progress, Func<CancellationToken, Task> gate, CancellationToken ct) =>
        AIMonitor.Downloading.Fetcher.FetchAsync(url, part, size, CdnHosts, progress, gate, ct);

    public static Task<string> HashAsync(string path, CancellationToken ct) => AIMonitor.Downloading.Fetcher.HashAsync(path, ct);

    // ---------------- clean-up ----------------

    /// <summary>After a run: delete what the Shootout downloaded, except entries the user ticked "Keep this", which move
    /// to their normal models or engines folder. Only files on the download list, only inside the cache, only when their
    /// size still matches; anything else is left alone and reported.</summary>
    public static List<string> CleanUp(IReadOnlyCollection<string> keepIds)
    {
        var report = new List<string>();
        var m = Manifest();
        foreach (var r in m.ToList())
        {
            try
            {
                if (!Inside(r.Path, CacheFolder)) { report.Add($"left alone (outside the cache): {r.Path}"); m.Remove(r); continue; }
                if (keepIds.Contains(r.CatalogId))
                {
                    var to = r.Kind == "engine"
                        ? Path.Combine(KeepEnginesFolder, Path.GetFileName(r.Path))
                        : Path.Combine(KeepModelsFolder, Path.GetFileName(r.Path));
                    if (File.Exists(to) || Directory.Exists(to)) { report.Add($"kept in the cache ({to} already exists): {r.Path}"); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    if (r.Kind == "engine") MoveDir(r.Path, to); else File.Move(r.Path, to);
                    report.Add($"kept: moved to {to}");
                    m.Remove(r);
                    continue;
                }
                if (r.Kind == "model")
                {
                    if (File.Exists(r.Path) && new FileInfo(r.Path).Length != r.Size) { report.Add($"left alone (its size changed): {r.Path}"); m.Remove(r); continue; }
                    if (File.Exists(r.Path)) File.Delete(r.Path);
                    report.Add($"deleted: {Path.GetFileName(r.Path)}");
                    RemoveEmptyDirs(Path.GetDirectoryName(r.Path)!);
                }
                else
                {
                    foreach (var rel in r.Files)
                    {
                        var p = Path.GetFullPath(Path.Combine(r.Path, rel));
                        if (Inside(p, r.Path) && File.Exists(p)) File.Delete(p);
                    }
                    RemoveEmptyDirs(r.Path, deep: true);
                    report.Add(Directory.Exists(r.Path) ? $"engine files deleted; {r.Path} kept (something else is in it)" : $"deleted: {Path.GetFileName(r.Path)}");
                }
                m.Remove(r);
            }
            catch (Exception ex) { report.Add($"couldn't remove {r.Path}: {ex.Message} (it stays on the list for next time)"); }
        }
        SaveManifest(m);
        // half-finished downloads (.part) are the Shootout's own too
        var models = Path.Combine(CacheFolder, "models");
        if (Directory.Exists(models))
            foreach (var p in Directory.GetFiles(models, "*.part", SearchOption.AllDirectories)) { try { File.Delete(p); report.Add("deleted unfinished download: " + Path.GetFileName(p)); } catch { } }
        if (Directory.Exists(models)) RemoveEmptyDirs(models, deep: true);
        foreach (var sub in new[] { "downloads", "engines" }) { var d = Path.Combine(CacheFolder, sub); if (Directory.Exists(d)) RemoveEmptyDirs(d, deep: true); }
        return report;
    }

    /// <summary>"Keep this" right now for these downloads only (e.g. for "Use this setup"): each moves to the models or
    /// engines folder and leaves the list. Returns old path → new path. Other downloads are not touched.</summary>
    public static Dictionary<string, string> KeepNow(IReadOnlyCollection<string> ids)
    {
        var moved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var m = Manifest();
        foreach (var r in m.Where(r => ids.Contains(r.CatalogId) && Inside(r.Path, CacheFolder)).ToList())
        {
            var to = Path.Combine(r.Kind == "engine" ? KeepEnginesFolder : KeepModelsFolder, Path.GetFileName(r.Path));
            if (File.Exists(to) || Directory.Exists(to)) throw new IOException($"{to} already exists");
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (r.Kind == "engine") MoveDir(r.Path, to); else File.Move(r.Path, to);
            moved[r.Path] = to;
            m.Remove(r);
            SaveManifest(m);
            RemoveEmptyDirs(Path.GetDirectoryName(r.Path)!);
        }
        return moved;
    }

    /// <summary>Unfinished .part files (resumable): size in bytes.</summary>
    public static long PartialBytes()
    {
        var d = CacheFolder; if (!Directory.Exists(d)) return 0;
        return Directory.GetFiles(d, "*.part", SearchOption.AllDirectories).Sum(p => new FileInfo(p).Length);
    }

    public static string KeepModelsFolder => Profile.S.ShootoutKeepModelsFolder.Trim().Length > 0 ? Profile.S.ShootoutKeepModelsFolder.Trim()
        : Inventory.ModelFolders().FirstOrDefault(f => !Inside(f, CacheFolder) && !f.Equals(CacheFolder, StringComparison.OrdinalIgnoreCase)) ?? Path.Combine(Path.GetDirectoryName(CacheFolder)!, "models");
    public static string KeepEnginesFolder => Profile.S.ShootoutKeepEnginesFolder.Trim().Length > 0 ? Profile.S.ShootoutKeepEnginesFolder.Trim()
        : Path.Combine(Path.GetDirectoryName(CacheFolder)!, "engines");

    static void MoveDir(string from, string to)
    {
        if (Path.GetPathRoot(from)!.Equals(Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase)) { Directory.Move(from, to); return; }
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var t = Path.Combine(to, Path.GetRelativePath(from, f)); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.Copy(f, t); File.Delete(f);
        }
        RemoveEmptyDirs(from, deep: true);
    }

    static void RemoveEmptyDirs(string dir, bool deep = false)
    {
        try
        {
            if (!Directory.Exists(dir) || !Inside(dir, CacheFolder)) return;
            if (deep) foreach (var s in Directory.GetDirectories(dir)) RemoveEmptyDirs(s, true);
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) { Directory.Delete(dir); RemoveEmptyDirs(Path.GetDirectoryName(dir)!); }
        }
        catch { }
    }
}
