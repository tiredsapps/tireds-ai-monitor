using System.Diagnostics;
using System.Text;

namespace AIMonitor.Commands;

/// <summary>
/// How AI Monitor starts other programs. The rules, kept in this one place:
/// <list type="bullet">
/// <item>Plain, readable command lines (the user's own engine start/stop commands, an engine's exe with its arguments).
/// No PowerShell, no encoded commands, nothing that changes execution policies.</item>
/// <item>No hidden windows. A program that keeps running (an engine, the search engine, the image engine) gets its own
/// console window, minimized to the taskbar and titled with what it is, so it can be looked at or closed by hand.</item>
/// <item>A short tool whose output AI Monitor reads (a version check, the tokenizer, a <c>strata</c> or <c>ollama</c>
/// command) runs with its output piped into AI Monitor, the way any program reads another's output; it has no console
/// window of its own because there is nothing to show in it: what it printed appears in AI Monitor.</item>
/// <item>Every command line is written to <c>commands.log</c> in AI Monitor's data folder, with the time.</item>
/// </list>
/// </summary>
public static class Cmd
{
    /// <summary>The log of every command AI Monitor runs (set at start-up to &lt;data&gt;\commands.log).</summary>
    public static string? LogPath { get; set; }
    static readonly object L = new();

    /// <summary>A program that keeps running: its own console window, minimized to the taskbar, not taking the focus.</summary>
    public static ProcessStartInfo Visible(string exe, string args, string? workDir = null)
    {
        var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = false, WindowStyle = ProcessWindowStyle.Minimized };
        if (workDir != null) psi.WorkingDirectory = workDir;
        return psi;
    }

    /// <summary>A command line run by cmd.exe in its own minimized console window titled <paramref name="title"/>.
    /// /s strips exactly one outer pair of quotes, so quoted paths in the command survive.</summary>
    public static ProcessStartInfo VisibleShell(string commandLine, string title) =>
        Visible(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/s /c \"title {TitleSafe(title)} & {commandLine}\"");

    /// <summary>A short tool whose output AI Monitor reads: output piped into AI Monitor (no console window: nothing would show in it).</summary>
    public static ProcessStartInfo Captured(string exe, string? args = null)
    {
        var psi = args == null ? new ProcessStartInfo(exe) : new ProcessStartInfo(exe, args);
        psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        return psi;
    }

    /// <summary>Start it, after writing its command line to commands.log.</summary>
    public static Process? Start(ProcessStartInfo psi, string why)
    {
        var args = psi.ArgumentList.Count > 0 ? string.Join(" ", psi.ArgumentList.Select(Quote)) : psi.Arguments;
        Log($"{why}: \"{psi.FileName}\" {args}".TrimEnd());
        return Process.Start(psi);
    }

    public static void Log(string line)
    {
        if (LogPath is not { Length: > 0 } path) return;
        try
        {
            lock (L)
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 2_000_000) File.Move(path, path + ".old", true);   // keep it small: the last ~2 MB plus one older file
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}\r\n", new UTF8Encoding(false));
            }
        }
        catch { }
    }

    static string Quote(string a) => a.Length == 0 || a.Any(char.IsWhiteSpace) || a.Contains('"') ? "\"" + a.Replace("\"", "\\\"") + "\"" : a;

    /// <summary>cmd's title takes the rest of its line: keep out the characters cmd would treat as commands.</summary>
    static string TitleSafe(string t) => new string(t.Where(c => c is not ('&' or '|' or '<' or '>' or '^' or '"' or '%' or '\r' or '\n')).ToArray()).Trim();
}
