namespace AIMonitor.Downloading;

/// <summary>The headless browser AI Monitor reads web pages with (Playwright's Chromium headless shell). It is downloaded
/// into AI Monitor's own folder (%LOCALAPPDATA%\AIMonitor\browsers) and run only from there; the download's scratch
/// files go to %LOCALAPPDATA%\AIMonitor\temp, never to the Windows Temp folder.</summary>
public static class Browser
{
    /// <summary>%LOCALAPPDATA%\TiredsAIMonitor; an install from before the rename keeps %LOCALAPPDATA%\AIMonitor (its browser is there).</summary>
    /// <summary>Tests only (set by a DEVTOOLS build): a stand-in for %LOCALAPPDATA%\TiredsAIMonitor.</summary>
    public static string? RootOverride { get; set; }

    public static string Root
    {
        get
        {
            if (RootOverride != null) return RootOverride;
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var old = Path.Combine(local, "AIMonitor");
            return Directory.Exists(old) ? old : Path.Combine(local, "TiredsAIMonitor");
        }
    }
    public static string Folder => Path.Combine(Root, "browsers");
    public static string ScratchFolder => Path.Combine(Root, "temp");

    /// <summary>Point Playwright (and this process's scratch files) at AI Monitor's own folders. Call once at start-up,
    /// before anything uses Playwright; programs AI Monitor starts inherit it.</summary>
    public static void UseOwnFolders()
    {
        Directory.CreateDirectory(Folder); Directory.CreateDirectory(ScratchFolder);
        Environment.SetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH", Folder);
        Environment.SetEnvironmentVariable("TEMP", ScratchFolder);
        Environment.SetEnvironmentVariable("TMP", ScratchFolder);
        // old scratch left by a crash: only AI Monitor's own folder, only things older than two days
        try
        {
            foreach (var d in new DirectoryInfo(ScratchFolder).EnumerateFileSystemInfos())
                if (d.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-2))
                    try { if (d is DirectoryInfo di) di.Delete(true); else d.Delete(); } catch { }
        }
        catch { }
    }

    /// <summary>Is the headless browser there (Playwright's chromium_headless_shell-NNNN folder with its program)?</summary>
    public static bool Installed()
    {
        try
        {
            return Directory.Exists(Folder) && Directory.EnumerateDirectories(Folder, "chromium_headless_shell-*")
                .Any(d => File.Exists(Path.Combine(d, "INSTALLATION_COMPLETE")) && Directory.EnumerateFiles(d, "chrome-headless-shell.exe", SearchOption.AllDirectories).Any());
        }
        catch { return false; }
    }

    /// <summary>Download the headless browser (about 110 MB) into <see cref="Folder"/>. Returns 0 on success.</summary>
    public static int Install()
    {
        UseOwnFolders();
        // Playwright downloads with its own Node.js, which by default trusts only its built-in certificates. Behind antivirus
        // web scanning, a company proxy or a filtering gateway (anything that re-signs HTTPS with a certificate Windows trusts)
        // the download then fails. Let Node use the Windows certificate store as well, like every other download in the app.
        Environment.SetEnvironmentVariable("NODE_USE_SYSTEM_CA", "1");
        return Microsoft.Playwright.Program.Main(new[] { "install", "--only-shell", "chromium" });
    }
}
