using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AIMonitor.Services.Workspace;

/// <summary>AI Monitor only READS the workspace (to list and show files, and to serve a static page to the preview browser).
/// The AI's account can make links (junctions, symlinks) inside the workspace, so every read is checked on the open file
/// itself: the real path Windows opened must still be inside the workspace, and folders that are links are never entered.
/// That way a link can't make AI Monitor read one of the user's own files on the AI's behalf.</summary>
public static class WsFiles
{
    public sealed record Entry(string FullPath, string Rel, long Size, DateTime Modified);

    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".vs", "node_modules", "__pycache__", ".venv", "venv", "packages" };

    /// <summary>The project's own files (not build output), newest first; links are not followed.</summary>
    public static List<Entry> List(string dir, int max = 400)
    {
        var list = new List<Entry>();
        if (!Directory.Exists(dir)) return list;
        var stack = new Stack<DirectoryInfo>(); stack.Push(new DirectoryInfo(dir));
        while (stack.Count > 0 && list.Count < max * 4)
        {
            var d = stack.Pop();
            try
            {
                foreach (var f in d.EnumerateFiles())
                    if ((f.Attributes & FileAttributes.ReparsePoint) == 0)
                        list.Add(new Entry(f.FullName, WorkspaceRunner.Rel(dir, f.FullName), f.Length, f.LastWriteTime));
                foreach (var sub in d.EnumerateDirectories())
                    if ((sub.Attributes & FileAttributes.ReparsePoint) == 0 && !SkipDirs.Contains(sub.Name)) stack.Push(sub);
            }
            catch { }
        }
        return list.OrderByDescending(e => e.Modified).Take(max).ToList();
    }

    /// <summary>Files with these names anywhere under dir (build output included), links not followed.</summary>
    public static List<FileInfo> Find(string dir, Func<FileInfo, bool> match, bool includeBuild = true)
    {
        var found = new List<FileInfo>();
        if (!Directory.Exists(dir)) return found;
        var stack = new Stack<DirectoryInfo>(); stack.Push(new DirectoryInfo(dir));
        int seen = 0;
        while (stack.Count > 0 && seen < 20000)
        {
            var d = stack.Pop();
            try
            {
                foreach (var f in d.EnumerateFiles()) { seen++; if ((f.Attributes & FileAttributes.ReparsePoint) == 0 && match(f)) found.Add(f); }
                foreach (var sub in d.EnumerateDirectories())
                    if ((sub.Attributes & FileAttributes.ReparsePoint) == 0 && (includeBuild || !SkipDirs.Contains(sub.Name)) && sub.Name is not (".git" or "node_modules" or ".vs")) stack.Push(sub);
            }
            catch { }
        }
        return found;
    }

    /// <summary>Read a file inside <paramref name="root"/>, checking the path Windows really opened (links resolved).</summary>
    public static byte[] Read(string root, string path, int maxBytes = 4_000_000)
    {
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException("That file isn't in the workspace.");
        using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var real = FinalPath(fs.SafeFileHandle);
        if (!real.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException($"Not read: that file is a link to {real}, outside the workspace.");
        if (fs.Length > maxBytes) throw new IOException($"The file is {fs.Length / 1048576.0:0.0} MB: too big to show.");
        var buf = new byte[fs.Length];
        fs.ReadExactly(buf);
        return buf;
    }

    static string FinalPath(SafeFileHandle h)
    {
        var sb = new StringBuilder(1024);
        var n = GetFinalPathNameByHandle(h, sb, sb.Capacity, 0);
        if (n == 0 || n > sb.Capacity) throw new IOException("Couldn't check where the file really is.");
        var s = sb.ToString();
        return s.StartsWith(@"\\?\UNC\") ? @"\\" + s[8..] : s.StartsWith(@"\\?\") ? s[4..] : s;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder path, int len, int flags);

    /// <summary>Copy a project to a folder the user picked (outside the workspace), without build output; links are skipped.
    /// This is the user's own action, done as the user.</summary>
    public static int CopyOut(string root, string from, string to)
    {
        int n = 0;
        foreach (var e in List(from, 100_000))
        {
            var bytes = Read(root, e.FullPath, 200_000_000);
            var dest = Path.Combine(to, e.Rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.WriteAllBytes(dest, bytes);
            n++;
        }
        return n;
    }
}
