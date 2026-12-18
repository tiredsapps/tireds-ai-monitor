using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIMonitor.Services;

/// <summary>Everything that differs between users lives here, in the profile's settings.json, never in code.
/// Profile folder: %APPDATA%\AIMonitor by default, or --profile=DIR (a clean "new user" for testing).</summary>
public sealed class AppSettings
{
    // engine
    public string EngineKind { get; set; } = "";          // Strata, Ollama, LlamaCpp, LmStudio, KoboldCpp, Vllm, SGLang, OpenAI
    public string BaseUrl { get; set; } = "";             // e.g. http://127.0.0.1:11434
    public string? ApiKeyProtected { get; set; }          // only if the server needs one; encrypted for this Windows user (DPAPI)
    public string Model { get; set; } = "";               // chosen model id ("" = the engine's only/loaded model)

    // personas
    public string PersonaFolder { get; set; } = "";       // "" = <profile>\personas (seeded with the starter set)
    public string IdentityLine { get; set; } = DefaultIdentity;   // put first in every persona; alone for "no persona"; {model} = the model's name
    /// <summary>New users: the model says what it really is. It never claims to be a cloud AI or to be made by Tired's.</summary>
    public const string DefaultIdentity = "You are a local AI model running in Tired's AI Monitor on the user's own PC. Your model is {model}. "
        + "If asked what you are, say you're a local AI running in Tired's AI Monitor and give your real model name ({model}). "
        + "Never claim to be a cloud AI assistant or to be made by any AI company other than your real one, and don't say Tired's made you: Tired's AI Monitor only runs you.";
    public string DefaultPersona { get; set; } = "";

    // data
    public string DataFolder { get; set; } = "";          // "" = <profile>\data  (chats, benchmark history, receipts)
    public string ExportFolder { get; set; } = "";        // "" = <data>\exports

    // optional exact token counting for attachments when the engine can't count (a llama.cpp llama-tokenize + GGUF)
    public string TokenizerExe { get; set; } = "";
    public string TokenizerModel { get; set; } = "";

    // starting / stopping the engine
    public string StartCommand { get; set; } = "";        // optional: run when AI Monitor opens and the engine isn't answering
    public string StopCommand { get; set; } = "";         // optional: how to stop it (else: end the process AI Monitor started)
    public string StopOnClose { get; set; } = "started";  // off | started (only an engine AI Monitor started) | always
    public bool StartOnOpen { get; set; } = true;         // run the start command whenever AI Monitor opens (else only with --start-ai)
    public double LastStartSeconds { get; set; }          // how long the last start took (the loading bar's estimate)

    // Strata's own updates: a quick speed check after the engine version changes, with a one-click rollback
    public bool StrataSpeedCheck { get; set; } = true;
    public string StrataCli { get; set; } = "";           // "" = found on PATH (strata.cmd / strata.exe), else Strata's features stay hidden
    public string StrataDataDir { get; set; } = "";       // "" = STRATA_DATA_DIR if set (passed to its command line), else Strata's own default

    public string GpuSource { get; set; } = "auto";       // auto | nvml | windows | none (windows = what Windows reports, any vendor)
    public bool SetupDone { get; set; }

    // update check (notify only): at most once a day, GitHub's public "latest release" of this repository; never downloads anything
    public bool UpdateCheck { get; set; } = true;
    public string UpdateRepo { get; set; } = "tiredsapps/tireds-ai-monitor";   // owner/name on github.com

    // web tools in the chat (web_search, read_page)
    public bool WebOnByDefault { get; set; }              // the 🌐 WEB toggle's state when AI Monitor opens (off in the general version)
    public string SearchBackend { get; set; } = "searxng"; // searxng (on this PC, free) | brave (Brave Search API, your own key)
    public string SearxUrl { get; set; } = "";            // "" = http://127.0.0.1:8888
    public string SearxStartCommand { get; set; } = "";   // optional: starts SearXNG hidden when a search needs it (stopped on close)
    public string? BraveKeyProtected { get; set; }        // Brave Search API key, encrypted for this Windows user (DPAPI)

    // confidence meter: how sure the model was of each word (from the engine's own probabilities)
    public bool ConfidenceOn { get; set; }                // off by default: asking for probabilities slows writing (Strata: about a quarter)
    public string ConfidenceSensitivity { get; set; } = "normal";   // relaxed | normal | strict
    public bool HighlightUnsure { get; set; } = true;     // underline unsure words in answers (the chat's UNSURE pill)

    // making images (make_image): shown only when an image engine is found
    public string ImageEngine { get; set; } = "auto";     // auto (look for SwarmUI, ComfyUI, Automatic1111 on this PC) | none | SwarmUI | ComfyUI | A1111
    public string ImageEngineUrl { get; set; } = "";      // "" = that engine's usual address on 127.0.0.1
    public string ImageStartCommand { get; set; } = "";   // optional: starts the image engine hidden when needed
    public string ImageModel { get; set; } = "";          // "" = pick automatically (fast turbo models first)
    public bool FreeAiForImages { get; set; } = true;
    // "Allow adult content (18+)": off by default; turning it on asks once to confirm the user is 18 or older. The two
    // always-on blocks (anyone underage or young-looking; nude images from a real person's photo) don't depend on it.
    public bool AllowAdultContent { get; set; }
    public bool AdultAgeConfirmed { get; set; }     // unload the chat model while an image is made (when both don't fit the card)

    // 🛠 WORKSPACE: the AI makes files and runs builds in a folder, through opencode running as a restricted Windows
    // account. Shown only when all of it is set up and found (nothing is assumed: empty = not set up).
    public string WorkspaceRoot { get; set; } = "";       // the only folder the AI works in
    public string WorkspaceRunner { get; set; } = "";     // the wrapper that runs one opencode turn (read-only to the account)
    public string WorkspaceConfig { get; set; } = "";     // opencode's config (agents, model, permission rules)
    public string WorkspaceAccount { get; set; } = "";    // the restricted Windows account everything runs as
    public string WorkspaceCredFile { get; set; } = "";   // its password, encrypted for this Windows user (DPAPI file), or credman:<target>
    // true = made by Settings › Workspace › SET UP SAFE WORKSPACE (its config is rewritten for the model and personas in use,
    // and REMOVE WORKSPACE can undo it). A Workspace set up by hand is never changed or removed by the app.
    public bool WorkspaceManaged { get; set; }
    // Private places the AI must never reach, on top of the built-in ones (your user profile, credentials, browser profiles,
    // system folders, this app's own folders, the local network). Folders are checked by path; patterns are opencode-style
    // wildcards refused inside any command (e.g. *\private-notes*).
    // null = the generic defaults (system folders; this PC's local network ranges); a list replaces them.
    public List<string>? WorkspaceBlockedFolders { get; set; }
    public List<string>? WorkspaceBlockedPatterns { get; set; }
    public string WorkspaceDefaultAgent { get; set; } = "";   // opencode agent when no agent matches the persona ("" = build)
    public bool WorkspaceCheckApps { get; set; } = true;  // after a build: open the window app / web page, screenshot it and let the AI check it
    // Ask (a card for everything the rules don't allow on their own), Auto (runs inside the account's walls; asks only before
    // deleting a whole project, running something it downloaded, or admin), ReadOnly (looks, never changes). New users: Ask.
    public string WorkspaceMode { get; set; } = "Ask";
    public bool WorkspaceAutoExplained { get; set; }      // the one-line explanation was shown when Auto was first picked

    // 🏁 SHOOTOUT: every model x engine x context, back to back
    public List<string> ShootoutModelFolders { get; set; } = new();   // extra folders to look for model files in (the usual places are searched anyway)
    public List<string> ShootoutEnginePaths { get; set; } = new();    // extra engine programs (llama-server.exe, basalt.exe, ollama.exe)
    public string ShootoutCacheFolder { get; set; } = "";             // "" = <drive with most free space>\AI\shootout-cache
    public string ShootoutKeepModelsFolder { get; set; } = "";        // where "Keep this" moves a downloaded model ("" = your first models folder)
    public string ShootoutKeepEnginesFolder { get; set; } = "";       // where "Keep this" moves a downloaded engine ("" = beside the cache)
    public string ShootoutCatalogUrl { get; set; } = "";              // the maintainer's updated download list (https, GitHub only); "" = the built-in list
    public string ShootoutLast { get; set; } = "";                    // the last setup screen choices (JSON)

    [JsonIgnore] public string BraveKey
    {
        get
        {
            if (string.IsNullOrEmpty(BraveKeyProtected)) return "";
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(BraveKeyProtected), null, DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }
        set => BraveKeyProtected = string.IsNullOrEmpty(value) ? null
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }

    [JsonIgnore] public string ApiKey
    {
        get
        {
            if (string.IsNullOrEmpty(ApiKeyProtected)) return "";
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ApiKeyProtected), null, DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }
        set => ApiKeyProtected = string.IsNullOrEmpty(value) ? null
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }
}

public static class Profile
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static readonly string DefaultDir = ResolveDefaultDir(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>Where the normal profile lives. An install from before the rename (settings in %APPDATA%\AIMonitor) keeps its
    /// folder and data where they are; a new install uses %LOCALAPPDATA%\TiredsAIMonitor (data in its "data" folder).</summary>
    public static string ResolveDefaultDir(string roaming, string local)
    {
        var old = Path.Combine(roaming, "AIMonitor");
        return File.Exists(Path.Combine(old, "settings.json")) ? old : Path.Combine(local, "TiredsAIMonitor");
    }
    public static string Dir { get; private set; } = DefaultDir;
    public static bool IsDefault => string.Equals(Dir.TrimEnd('\\'), DefaultDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    public static AppSettings S { get; private set; } = new();
    static string File_ => Path.Combine(Dir, "settings.json");
    public static bool Exists => File.Exists(File_);

    public static void Load(string? profileDir)
    {
        if (!string.IsNullOrWhiteSpace(profileDir)) Dir = Path.GetFullPath(profileDir);
        Directory.CreateDirectory(Dir);
        if (File.Exists(File_))
            try { S = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(File_)) ?? new AppSettings(); }
            catch (Exception ex)
            {   // never lose a hand-edited file: keep it next to the new one, and say so
                var keep = File_ + $".broken-{DateTime.Now:yyyyMMdd-HHmmss}";
                try { File.Copy(File_, keep); } catch { }
                LoadError = $"settings.json couldn't be read ({ex.Message.Split('\n')[0]}). It was kept as {Path.GetFileName(keep)}; setup starts fresh.";
                S = new AppSettings();
            }
    }

    /// <summary>Set when settings.json existed but couldn't be read (shown once at start).</summary>
    public static string? LoadError { get; private set; }

    public static void Save()
    {
        Directory.CreateDirectory(Dir);
        var tmp = File_ + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(S, Json));
        File.Move(tmp, File_, overwrite: true);
    }

    public static string DataFolder => string.IsNullOrWhiteSpace(S.DataFolder) ? Path.Combine(Dir, "data") : S.DataFolder;
    public static string PersonaFolder => string.IsNullOrWhiteSpace(S.PersonaFolder) ? Path.Combine(Dir, "personas") : S.PersonaFolder;
    public static string ExportFolder => string.IsNullOrWhiteSpace(S.ExportFolder) ? Path.Combine(DataFolder, "exports") : S.ExportFolder;

    /// <summary>The normal profile's data folder (where the real chat history lives), whichever profile is loaded.</summary>
    public static string DefaultDataFolder()
    {
        try
        {
            var f = Path.Combine(DefaultDir, "settings.json");
            var d = File.Exists(f) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(f))?.DataFolder : null;
            return Path.GetFullPath(string.IsNullOrWhiteSpace(d) ? Path.Combine(DefaultDir, "data") : d);
        }
        catch { return Path.GetFullPath(Path.Combine(DefaultDir, "data")); }
    }

    /// <summary>True when this profile writes into the real history (the normal profile, or a test profile pointed at its data).</summary>
    public static bool UsesRealHistory => IsDefault ||
        string.Equals(Path.GetFullPath(DataFolder).TrimEnd('\\'), DefaultDataFolder().TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Strata's command line: the setting, else strata.cmd / strata.exe on PATH; "" when not found.</summary>
    public static string StrataCli()
    {
        if (S.StrataCli.Trim().Length > 0) return Environment.ExpandEnvironmentVariables(S.StrataCli.Trim());
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            foreach (var n in new[] { "strata.cmd", "strata.exe" })
                try { var f = Path.Combine(dir, n); if (File.Exists(f)) return f; } catch { }
        return "";
    }

    /// <summary>Strata's data folder (STRATA_DATA_DIR): the setting, else the environment's; "" = Strata's own default.</summary>
    public static string StrataDataDir() =>
        S.StrataDataDir.Trim().Length > 0 ? Environment.ExpandEnvironmentVariables(S.StrataDataDir.Trim())
        : Environment.GetEnvironmentVariable("STRATA_DATA_DIR") ?? "";

    /// <summary>Single-instance key: one window per profile (a test profile can run next to the normal one).</summary>
    public static string InstanceKey => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Dir.ToLowerInvariant())))[..16];
}
