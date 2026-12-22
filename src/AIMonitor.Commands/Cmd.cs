using System.Diagnostics;
using System.Text;

namespace AIMonitor.Commands;

/// <summary>
/// How AI Monitor starts other programs: plain readable command lines (no PowerShell, no encoded commands), no hidden
/// windows for long-running programs, and every command line logged to <c>commands.log</c>.
/// </summary>
public static class Cmd
{
    /// <summary>&lt;data&gt;\commands.log, set at start-up.</summary>
    public static string? LogPath { get; set; }
    static readonly object L = new();

    /// <summary>A long-running program in its own console window, minimized to the taskbar.</summary>
    public static ProcessStartInfo Visible(string exe, string args, string? workDir = null)
    {
        var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = false, WindowStyle = ProcessWindowStyle.Minimized };
        if (workDir != null) psi.WorkingDirectory = workDir;
        return psi;
    }

    /// <summary>A command line run by cmd.exe in a minimized console window titled <paramref name="title"/>.</summary>
    // /s strips exactly one outer pair of quotes, so quoted paths inside the command survive
    public static ProcessStartInfo VisibleShell(string commandLine, string title) =>
        Visible(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/s /c \"title {TitleSafe(title)} & {commandLine}\"");

    /// <summary>A short tool whose output AI Monitor reads; no console window, since the output is piped.</summary>
    public static ProcessStartInfo Captured(string exe, string? args = null)
    {
        var psi = args == null ? new ProcessStartInfo(exe) : new ProcessStartInfo(exe, args);
        psi.UseShellExecute = false; psi.CreateNoWindow = true;
        psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
        return psi;
    }

    /// <summary>Logs the command line to commands.log, then starts it.</summary>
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
                if (fi.Exists && fi.Length > 2_000_000) File.Move(path, path + ".old", true);   // keep ~2 MB plus one older file
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}\r\n", new UTF8Encoding(false));
            }
        }
        catch { }
    }

    static string Quote(string a) => a.Length == 0 || a.Any(char.IsWhiteSpace) || a.Contains('"') ? "\"" + a.Replace("\"", "\\\"") + "\"" : a;

    /// <summary>cmd's title takes the rest of its line: keep out the characters cmd would treat as commands.</summary>
    static string TitleSafe(string t) => new string(t.Where(c => c is not ('&' or '|' or '<' or '>' or '^' or '"' or '%' or '\r' or '\n')).ToArray()).Trim();
}
