namespace AIMonitor.Downloading;

/// <summary>The headless browser (Playwright's Chromium headless shell) used to read web pages. It is downloaded to and
/// run from AI Monitor's own folder, with scratch files kept out of the Windows Temp folder.</summary>
public static class Browser
{
    /// <summary>Tests only: a stand-in for <see cref="Root"/>.</summary>
    public static string? RootOverride { get; set; }

    /// <summary>%LOCALAPPDATA%\TiredsAIMonitor, or %LOCALAPPDATA%\AIMonitor for installs from before the rename.</summary>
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

    /// <summary>Points Playwright and TEMP at AI Monitor's own folders. Call once at start-up, before anything uses Playwright.</summary>
    public static void UseOwnFolders()
    {
        Directory.CreateDirectory(Folder); Directory.CreateDirectory(ScratchFolder);
        Environment.SetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH", Folder);
        Environment.SetEnvironmentVariable("TEMP", ScratchFolder);
        Environment.SetEnvironmentVariable("TMP", ScratchFolder);
        // clear scratch left by a crash (only our own folder, only items older than two days)
        try
        {
            foreach (var d in new DirectoryInfo(ScratchFolder).EnumerateFileSystemInfos())
                if (d.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-2))
                    try { if (d is DirectoryInfo di) di.Delete(true); else d.Delete(); } catch { }
        }
        catch { }
    }

    /// <summary>True when a complete chromium_headless_shell-NNNN folder is present.</summary>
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
        // Playwright's Node.js trusts only its built-in certificates, so the download fails behind antivirus web scanning or
        // proxies that re-sign HTTPS. Let it use the Windows certificate store too.
        Environment.SetEnvironmentVariable("NODE_USE_SYSTEM_CA", "1");
        return Microsoft.Playwright.Program.Main(new[] { "install", "--only-shell", "chromium" });
    }
}
