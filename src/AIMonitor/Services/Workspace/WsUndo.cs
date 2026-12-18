using System.Runtime.InteropServices;
using System.Text.Json;

namespace AIMonitor.Services.Workspace;

/// <summary>One "before" copy of a chat's project folder, taken before a Workspace answer.</summary>
public sealed class WsSnapshot
{
    public string Dir { get; set; } = "";            // where the copy is: <data>\workspace-undo\<chat>\<time>
    public string Project { get; set; } = "";
    public bool Existed { get; set; }                // the project folder was there before the answer
    public bool Complete { get; set; } = true;       // false: something was too big or couldn't be read (said on Undo)
    public string Skipped { get; set; } = "";
    public List<string> SkippedFiles { get; set; } = new();   // too big to copy: Undo leaves them as they are
    public DateTime At { get; set; }
    public string Label { get; set; } = "";          // the message that answer was for (first words)
    public Dictionary<string, WsFileStamp> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Dirs { get; set; } = new();
}
public sealed record WsFileStamp(long Size, long Ticks);

/// <summary>UNDO LAST TURN: before every Workspace answer AI Monitor copies the chat's project (not build output: bin, obj,
/// node_modules, .venv…) into its own data folder, and keeps the last 10 copies per chat that really changed something.
/// Copying is reading, done as the user, never following links out of the project. Putting files back is done AS THE
/// WORKSPACE ACCOUNT (robocopy, links excluded), so even then nothing is written outside its walls by anyone but it.</summary>
public static class WsUndo
{
    public const int Keep = 10;
    const long MaxFile = 100L << 20, MaxTotal = 600L << 20;

    static string ChatDir(long chatId) => Path.Combine(Paths.Data, "workspace-undo", chatId.ToString());

    /// <summary>The project's own files and folders (relative), without build output and without following links.</summary>
    public static (Dictionary<string, WsFileStamp> files, List<string> dirs) Walk(string project)
    {
        var files = new Dictionary<string, WsFileStamp>(StringComparer.OrdinalIgnoreCase);
        var dirs = new List<string>();
        if (!Directory.Exists(project)) return (files, dirs);
        var stack = new Stack<DirectoryInfo>(); stack.Push(new DirectoryInfo(project));
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            IEnumerable<FileSystemInfo> items;
            try { items = d.EnumerateFileSystemInfos().ToList(); } catch { continue; }
            foreach (var e in items)
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;           // links and junctions: never followed
                var rel = Path.GetRelativePath(project, e.FullName);
                if (e is DirectoryInfo sub)
                {
                    if (WsPolicy.BuildDirs.Contains(sub.Name, StringComparer.OrdinalIgnoreCase)) continue;
                    dirs.Add(rel); stack.Push(sub);
                }
                else if (e is FileInfo f) files[rel] = new WsFileStamp(f.Length, f.LastWriteTimeUtc.Ticks);
            }
        }
        return (files, dirs);
    }

    /// <summary>Copy the project now (unchanged files are hard links to the previous copy, so it's quick and small).</summary>
    public static WsSnapshot Take(long chatId, string project, string label)
    {
        var snap = new WsSnapshot { Project = project, At = DateTime.Now, Label = label.Length > 80 ? label[..80] + "…" : label, Existed = Directory.Exists(project) };
        var dir = Path.Combine(ChatDir(chatId), DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        snap.Dir = dir;
        var into = Path.Combine(dir, "files");
        Directory.CreateDirectory(into);
        var prev = List(chatId, project).FirstOrDefault();
        var (files, dirs) = Walk(project);
        snap.Dirs = dirs;
        foreach (var d in dirs) Directory.CreateDirectory(Path.Combine(into, d));
        long total = 0;
        var skipped = new List<string>();
        foreach (var (rel, st) in files)
        {
            var src = Path.Combine(project, rel); var dst = Path.Combine(into, rel);
            if (st.Size > MaxFile || total + st.Size > MaxTotal) { skipped.Add(rel); continue; }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                var linked = prev != null && prev.Files.TryGetValue(rel, out var ps) && ps == st && File.Exists(Path.Combine(prev.Dir, "files", rel))
                             && CreateHardLink(dst, Path.Combine(prev.Dir, "files", rel), IntPtr.Zero);
                if (!linked)
                {
                    using (var i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var o = new FileStream(dst, FileMode.CreateNew, FileAccess.Write))
                        i.CopyTo(o);
                    File.SetLastWriteTimeUtc(dst, new DateTime(st.Ticks, DateTimeKind.Utc));
                    total += st.Size;
                }
                snap.Files[rel] = st;
            }
            catch { skipped.Add(rel); }
        }
        snap.SkippedFiles = skipped;
        if (skipped.Count > 0) { snap.Complete = false; snap.Skipped = string.Join(", ", skipped.Take(8)) + (skipped.Count > 8 ? $" and {skipped.Count - 8} more" : ""); }
        File.WriteAllText(Path.Combine(dir, "snapshot.json"), JsonSerializer.Serialize(snap));
        return snap;
    }

    /// <summary>Did the project change since this copy? (Files too big to copy aren't compared.)</summary>
    public static bool Changed(WsSnapshot s)
    {
        if (!s.Existed)       // the answer made the project folder: only worth undoing if something is in it
            return Directory.Exists(s.Project) && Directory.EnumerateFileSystemEntries(s.Project).Any();
        if (!Directory.Exists(s.Project)) return true;
        var (files, dirs) = Walk(s.Project);
        var skip = s.SkippedFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (rel, st) in s.Files) if (!files.TryGetValue(rel, out var now) || now != st) return true;
        foreach (var rel in files.Keys) if (!s.Files.ContainsKey(rel) && !skip.Contains(rel)) return true;
        return !dirs.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(s.Dirs);
    }

    /// <summary>After the answer: keep the copy only if the answer changed something, and only the last 10.</summary>
    public static void Finish(long chatId, WsSnapshot s)
    {
        try { if (!Changed(s)) Delete(s); } catch { }
        foreach (var old in List(chatId, null).Skip(Keep)) Delete(old);
    }

    /// <summary>This chat's copies, newest first (only those of this project folder when one is given).</summary>
    public static List<WsSnapshot> List(long chatId, string? project)
    {
        var l = new List<WsSnapshot>();
        var d = ChatDir(chatId);
        if (!Directory.Exists(d)) return l;
        foreach (var sd in Directory.GetDirectories(d).OrderByDescending(x => x, StringComparer.Ordinal))
        {
            try
            {
                var s = JsonSerializer.Deserialize<WsSnapshot>(File.ReadAllText(Path.Combine(sd, "snapshot.json")));
                if (s == null) continue;
                s.Dir = sd;
                s.Files = new Dictionary<string, WsFileStamp>(s.Files, StringComparer.OrdinalIgnoreCase);
                if (project == null || s.Project.Equals(project, StringComparison.OrdinalIgnoreCase)) l.Add(s);
            }
            catch { }
        }
        return l;
    }

    public static void Delete(WsSnapshot s) { try { Directory.Delete(s.Dir, recursive: true); } catch { } }
    public static void DeleteChat(long chatId) { try { Directory.Delete(ChatDir(chatId), recursive: true); } catch { } }

    /// <summary>Put the project back as it was in this copy. The copy goes into a fresh folder in the workspace, then the
    /// workspace account mirrors it over the project (robocopy /MIR, links excluded, build output left alone) and removes
    /// the fresh folder. Returns what happened, in a sentence.</summary>
    public static async Task<(bool ok, string message)> RestoreAsync(WsSnapshot s, WsSetup ws, AiAccount.JobSet jobs, CancellationToken ct)
    {
        if (!ws.Inside(s.Project)) return (false, "That copy isn't of a folder inside the workspace.");
        var stage = Path.Combine(ws.Root, ".aimonitor-undo-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(6)).ToLowerInvariant());
        string cmd;
        if (!s.Existed)
            cmd = $"\"{Environment.SystemDirectory}\\cmd.exe\" /d /s /c \"rmdir /s /q \"{s.Project}\" & echo RESTORE_RC=0\"";
        else
        {
            var di = Directory.CreateDirectory(stage);
            if ((di.Attributes & FileAttributes.ReparsePoint) != 0) return (false, "Couldn't make a clean folder to restore from.");
            foreach (var d in s.Dirs) Directory.CreateDirectory(Path.Combine(stage, d));
            foreach (var rel in s.Files.Keys)
            {
                var dst = Path.Combine(stage, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(Path.Combine(s.Dir, "files", rel), dst);       // keeps the file's time
            }
            var xd = string.Join(" ", WsPolicy.BuildDirs.Select(b => "\"" + b + "\""));
            var xf = s.SkippedFiles.Count > 0 ? " /XF " + string.Join(" ", s.SkippedFiles.Select(f => "\"" + Path.GetFileName(f) + "\"")) : "";
            cmd = $"\"{Environment.SystemDirectory}\\cmd.exe\" /d /v:on /s /c \"\"{Environment.SystemDirectory}\\robocopy.exe\" \"{stage}\" \"{s.Project}\" /MIR /XJ /COPY:DAT /DCOPY:T /R:0 /W:0 /NP /NFL /NDL /NJH /NJS /XD {xd}{xf} & echo RESTORE_RC=!errorlevel! & rmdir /s /q \"{stage}\"\"";
        }
        var job = jobs.New("undo");
        using var p = AiAccount.Start(ws.Account, ws.CredFile, cmd, ws.Root, redirect: true, minimized: true, job);
        p.StdIn?.Close();
        var outText = await p.StdOut!.ReadToEndAsync(ct);
        _ = await p.StdErr!.ReadToEndAsync(ct);
        await p.Exited;
        try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
        var rc = System.Text.RegularExpressions.Regex.Match(outText, @"RESTORE_RC=(\d+)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : -1;
        if (rc < 0 || rc >= 8) return (false, $"The restore didn't finish (robocopy code {rc}). The copy is kept: try again.");
        // check: exactly what the copy has
        var (files, dirs) = Walk(s.Project);
        var skip = s.SkippedFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wrong = files.Where(f => !skip.Contains(f.Key) && (!s.Files.TryGetValue(f.Key, out var st) || st.Size != f.Value.Size)).Select(f => f.Key)
                         .Concat(s.Files.Keys.Where(k => !files.ContainsKey(k))).Distinct().ToList();
        if (!s.Existed) wrong = Directory.Exists(s.Project) ? new() { s.Project } : new();
        if (wrong.Count > 0) return (false, $"Undo put most files back, but these differ: {string.Join(", ", wrong.Take(6))}. The copy is kept.");
        Delete(s);
        return (true, !s.Existed ? "Undone: the project folder didn't exist before that answer, so it was removed."
                                 : $"Undone: put back {s.Files.Count} file{(s.Files.Count == 1 ? "" : "s")} as they were before the {s.At:HH:mm} answer" + (s.Complete ? "." : $" (not in the copy, left as they are: {s.Skipped})."));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}

/// <summary>A plain-text day log of everything Auto mode did: <data>\logs\workspace-auto-YYYY-MM-DD.log.</summary>
public static class WsAutoLog
{
    static readonly object L = new();
    public static string Dir => Path.Combine(Paths.Data, "logs");
    public static string Today => Path.Combine(Dir, $"workspace-auto-{DateTime.Now:yyyy-MM-dd}.log");

    public static void Write(long? chat, string folder, string what, string text)
    {
        try
        {
            lock (L)
            {
                Directory.CreateDirectory(Dir);
                var line = text.ReplaceLineEndings(" ").Trim();
                if (line.Length > 600) line = line[..600] + "…";
                File.AppendAllText(Today, $"{DateTime.Now:HH:mm:ss}  chat {chat?.ToString() ?? "-",-6} {what,-15} {line}   [{folder}]{Environment.NewLine}");
            }
        }
        catch { }
    }
}
