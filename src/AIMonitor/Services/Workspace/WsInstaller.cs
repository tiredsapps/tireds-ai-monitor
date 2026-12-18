using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIMonitor.Services.Workspace;

/// <summary>The one-click safe Workspace, from the normal (not elevated) side: picks the account name, keeps its password in
/// Credential Manager, asks Windows to start the admin helper (<see cref="WsAdmin"/>, one UAC prompt), downloads opencode from
/// its official GitHub release (hash-checked), writes the runner and config, and checks the walls as the AI's own account.</summary>
public static class WsInstaller
{
    public const string OpencodeVersion = "1.19.6";
    public const string OpencodeUrl = "https://github.com/anomalyco/opencode/releases/download/v1.19.6/opencode-windows-x64.zip";
    public const string OpencodeZipSha256 = "fa31c9ec0bac7611ab12699ef8e2fc4c173fb95ac977b09b189b255b8f559bcc";   // GitHub's own digest for the file
    public const long OpencodeZipBytes = 81943749;

    public static string CredTarget(string account) => "TiredsAIMonitor:Workspace:" + account;
    public static string OpencodeExe => Path.Combine(WsPlaces.App, "opencode", "opencode.exe");
    public static string Runner => Path.Combine(WsPlaces.App, "run-workspace.cmd");
    public static string Config => Path.Combine(WsPlaces.App, "opencode.jsonc");
    static string SelfCheckCmd => Path.Combine(WsPlaces.App, "selfcheck.cmd");

    /// <summary>TiredsAI, or the first TiredsAI2…9 that is free or already ours.</summary>
    public static string PickAccount()
    {
        foreach (var n in new[] { "" }.Concat(Enumerable.Range(2, 8).Select(i => i.ToString())))
        {
            var name = WsPlaces.AccountBase + n;
            var c = WsPlaces.AccountComment(name);
            if (c == null || c == WsPlaces.Description) return name;
        }
        throw new InvalidOperationException("Accounts TiredsAI to TiredsAI9 all exist and weren't made by Tired's AI Monitor.");
    }

    /// <summary>A long random password (never shown, never logged).</summary>
    static string NewPassword()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789!#%+-=?@_";
        var b = RandomNumberGenerator.GetBytes(32);
        var s = new string(b.Select(x => chars[x % chars.Length]).ToArray());
        return "Aa1!" + s;     // every character class, whatever the PC's password rules want
    }

    // ======================= the whole setup =======================
    public sealed class Check { public string Name = ""; public bool Ok; public string Detail = ""; }
    public sealed class Result { public bool Ok; public string? Failed; public string? How; public List<Check> Checks = new(); public List<string> Done = new(); }

    public static async Task<Result> SetupAsync(Action<string> step, Action<double> pct, CancellationToken ct)
    {
        var r = new Result();
        string? stage = null;
        try
        {
            stage = "picking the account name";
            var account = PickAccount();
            stage = "saving the password in Windows Credential Manager";
            var password = NewPassword();
            CredStore.Write(CredTarget(account), account, password);
            r.Done.Add("Password made and kept in Windows Credential Manager (only your Windows account can read it)");

            stage = "the admin part (account, folders, permissions, firewall)";
            step("Windows will ask for admin permission once…");
            var job = new WsAdminJob { Action = "setup", Account = account, UserSid = WindowsIdentity.GetCurrent().User!.Value, Password = password };
            password = "";
            var ok = await RunAdminAsync(job, s => { step(s); r.Done.Add(s.TrimEnd('…')); }, ct);
            job.Password = "";

            stage = "downloading opencode";
            step($"Downloading opencode {OpencodeVersion} from its official GitHub release…");
            await DownloadOpencodeAsync(pct, ct);
            r.Done.Add($"opencode {OpencodeVersion} downloaded from GitHub and checked (SHA-256)");

            stage = "writing the Workspace's files";
            step("Writing the Workspace's settings…");
            WriteRunner();
            WriteConfig(Profile.S.BaseUrl, Profile.S.ApiKey, Profile.S.Model, PersonaStore.LoadAll());
            var s = Profile.S;
            s.WorkspaceRoot = WsPlaces.Work; s.WorkspaceRunner = Runner; s.WorkspaceConfig = Config; s.WorkspaceAccount = account;
            s.WorkspaceCredFile = CredStore.Prefix + CredTarget(account); s.WorkspaceManaged = true;
            if (s.WorkspaceMode.Length == 0) s.WorkspaceMode = "Ask";
            Profile.Save();

            stage = "the self-check";
            step("Checking the walls as the AI's own account…");
            r.Checks = await SelfCheckAsync(account, ct);
            r.Ok = r.Checks.All(c => c.Ok);
            if (!r.Ok) { r.Failed = "the self-check"; r.How = "Press RETRY to set it up again. If the same check fails again, remove the Workspace (Settings › Workspace) and leave it off."; }
        }
        catch (Exception ex)
        {
            r.Ok = false;
            r.Failed = (stage ?? "the setup") + ": " + ex.Message;
            r.How = ex is AdminDeclined ? "Nothing was changed. Press SET UP SAFE WORKSPACE again and choose Yes at Windows' prompt (it needs an administrator's password on a standard account)."
                  : "Press RETRY: the setup picks up where it stopped (it reuses the account it made).";
        }
        return r;
    }

    public static async Task<string> RemoveAsync(bool deleteWork, Action<string> step, CancellationToken ct)
    {
        var account = Profile.S.WorkspaceAccount;
        if (!Profile.S.WorkspaceManaged || !WsPlaces.ValidAccount(account)) throw new InvalidOperationException("This Workspace wasn't made by Tired's AI Monitor, so it isn't removed here.");
        var job = new WsAdminJob { Action = "remove", Account = account, UserSid = WindowsIdentity.GetCurrent().User!.Value, DeleteWork = deleteWork };
        var res = await RunAdminAsync(job, step, ct);
        CredStore.Delete(CredTarget(account));
        var s = Profile.S;
        s.WorkspaceRoot = s.WorkspaceRunner = s.WorkspaceConfig = s.WorkspaceAccount = s.WorkspaceCredFile = "";
        s.WorkspaceManaged = false;
        Profile.Save();
        return res;
    }

    // ======================= the admin helper =======================
    public sealed class AdminDeclined : Exception { public AdminDeclined() : base("Windows' admin permission was declined.") { } }

    /// <summary>Starts "TiredsAIMonitor.exe --ws-admin=PIPE" elevated, sends it the job over a pipe only this user and
    /// administrators can open, and passes its steps on. Returns its "OK" text; throws with its error.</summary>
    static async Task<string> RunAdminAsync(WsAdminJob job, Action<string> step, CancellationToken ct)
    {
        var name = "TiredsAIMonitor.ws." + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var sec = new PipeSecurity();
        sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
        using var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, sec);
        Process helper;
        try
        {
            helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--ws-admin=" + name) { UseShellExecute = true, Verb = "runas" })!;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { throw new AdminDeclined(); }
        using var _h = helper;
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            wait.CancelAfter(TimeSpan.FromMinutes(2));
            try { await pipe.WaitForConnectionAsync(wait.Token); }
            catch (OperationCanceledException) { throw new InvalidOperationException("The admin helper didn't start."); }
        }
        // only the helper we just started may talk on this pipe
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var pid) || pid != helper.Id)
            throw new InvalidOperationException("An unexpected program connected to the setup pipe; nothing was sent.");
        var utf8 = new UTF8Encoding(false);
        using var w = new StreamWriter(pipe, utf8, 4096, leaveOpen: true) { AutoFlush = true };
        using var rd = new StreamReader(pipe, utf8, false, 4096, leaveOpen: true);
        await w.WriteLineAsync(JsonSerializer.Serialize(job));
        string? line;
        while ((line = await rd.ReadLineAsync(ct)) != null)
        {
            if (line.StartsWith("STEP ")) step(line[5..]);
            else if (line.StartsWith("OK ")) return line[3..];
            else if (line.StartsWith("ERR ")) throw new InvalidOperationException(line[4..]);
        }
        throw new InvalidOperationException("The admin helper stopped before it finished.");
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out int pid);

    // ======================= opencode =======================
    static async Task DownloadOpencodeAsync(Action<double> pct, CancellationToken ct)
    {
        var scratch = AIMonitor.Downloading.Browser.ScratchFolder;
        Directory.CreateDirectory(scratch);
        var zip = Path.Combine(scratch, "opencode-windows-x64-" + OpencodeVersion + ".zip");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("TiredsAIMonitor");
            using (var resp = await http.GetAsync(OpencodeUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(zip);
                var buf = new byte[1 << 16]; long got = 0; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    got += n; pct(Math.Min(1, (double)got / OpencodeZipBytes));
                }
            }
            string hash;
            await using (var f = File.OpenRead(zip)) hash = Convert.ToHexString(await SHA256.HashDataAsync(f, ct)).ToLowerInvariant();
            if (hash != OpencodeZipSha256) throw new InvalidOperationException("the download didn't match the official release's SHA-256, so it wasn't used");
            Directory.CreateDirectory(Path.GetDirectoryName(OpencodeExe)!);
            using var z = ZipFile.OpenRead(zip);
            var e = z.Entries.FirstOrDefault(x => x.FullName.Equals("opencode.exe", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("opencode.exe wasn't in the download");
            e.ExtractToFile(OpencodeExe, overwrite: true);
        }
        finally { try { File.Delete(zip); } catch { } }
    }

    // ======================= runner and config =======================
    static void WriteRunner()
    {
        var work = WsPlaces.Work;
        var text = $$"""
            @echo off
            rem Tired's AI Monitor safe Workspace: one chat turn of opencode, run AS THE WORKSPACE ACCOUNT (never as you).
            rem Made by Set up safe Workspace; read-only to the account. Arguments: <project folder> <agent> <model> [session or -] [run config]
            rem The message comes on standard input; opencode's JSON events go to standard output for Tired's AI Monitor to show.
            setlocal
            set "OPENCODE_CONFIG={{Config}}"
            set "OPENCODE_DISABLE_PROJECT_CONFIG=1"
            set "OPENCODE_DISABLE_AUTOUPDATE=1"
            set "OPENCODE_DISABLE_MODELS_FETCH=1"
            set "GIT_CEILING_DIRECTORIES={{work}}"
            set "MSBUILDDISABLENODEREUSE=1"
            set "DOTNET_CLI_USE_MSBUILD_SERVER=0"
            set "UseSharedCompilation=false"
            set "PROJECT=%~1"
            echo(%PROJECT%| findstr /i /b /l /c:"{{work}}\\" >nul || (echo {"type":"error","error":"the project folder must be inside the work folder"} & exit /b 3)
            echo(%PROJECT%| find ".." >nul && (echo {"type":"error","error":"no .. in the project folder"} & exit /b 3)
            if not exist "%PROJECT%" mkdir "%PROJECT%" || (echo {"type":"error","error":"could not create the project folder"} & exit /b 4)
            cd /d "%PROJECT%" || exit /b 5
            set "SESSION=%~4"
            if "%SESSION%"=="-" set "SESSION="
            if not "%~5"=="" (
              echo(%~5| findstr /r /x /c:"chat-[0-9a-f]*\.json" >nul || (echo {"type":"error","error":"bad run config name"} & exit /b 6)
              if not exist "%~dp0chat-run\%~5" (echo {"type":"error","error":"run config missing"} & exit /b 6)
              for /f "usebackq delims=" %%A in ("%~dp0chat-run\%~5") do set "OPENCODE_CONFIG_CONTENT=%%A"
            )
            if "%SESSION%"=="" (
              "{{OpencodeExe}}" run --format json --agent "%~2" -m "%~3"
            ) else (
              "{{OpencodeExe}}" run --format json --agent "%~2" -m "%~3" --session "%SESSION%"
            )
            """;
        File.WriteAllText(Runner, text.ReplaceLineEndings("\r\n") + "\r\n", new UTF8Encoding(false));
    }

    /// <summary>opencode's config for the managed Workspace: the engine and model in use, the personas as agents (their prompts
    /// copied in, since the AI's account can't read your persona folder), and the permission rules. Rewritten before each
    /// Workspace answer when the model, engine or personas changed.</summary>
    public static void WriteConfig(string baseUrl, string apiKey, string model, IEnumerable<Persona> personas)
    {
        var api = baseUrl.TrimEnd('/');
        if (!api.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) api += "/v1";
        var agents = new JsonObject();
        foreach (var p in personas)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(p.Name, "^[A-Za-z0-9_-]+$")) continue;
            var a = new JsonObject { ["description"] = p.Role.Length > 0 ? p.Role : p.Name, ["mode"] = "primary", ["model"] = "local/" + model, ["prompt"] = p.ReadSystemPrompt(model) ?? "" };
            if (p.Temperature is double t) a["temperature"] = t;
            if (p.TopP is double tp) a["top_p"] = tp;
            agents[p.Name] = a;
        }
        var w = WsPlaces.Work.Replace('\\', '/');
        var wb = WsPlaces.Work;
        JsonObject Rules(params (string k, string v)[] r) { var o = new JsonObject(); foreach (var (k, v) in r) o[k] = v; return o; }
        (string, string)[] privateDeny =
        {
            ("*.key", "deny"), ("*/id_*", "deny"), ("*\\id_*", "deny"), ("*/.ssh/*", "deny"), ("*\\.ssh\\*", "deny"),
            ("*/User Data/*", "deny"), ("*\\User Data\\*", "deny"), ("*Mozilla*Firefox*", "deny"), ("*BraveSoftware*", "deny"),
            ("*TiredsAIMonitor*", "deny"), ("*\\AppData\\*\\AIMonitor*", "deny"),
        };
        var cfg = new JsonObject
        {
            ["$schema"] = "https://opencode.ai/config.json",
            ["model"] = "local/" + model,
            ["autoupdate"] = false,
            ["share"] = "disabled",
            ["provider"] = new JsonObject
            {
                ["local"] = new JsonObject
                {
                    ["npm"] = "@ai-sdk/openai-compatible", ["name"] = "Your local AI",
                    ["options"] = new JsonObject { ["baseURL"] = api, ["apiKey"] = apiKey.Length > 0 ? apiKey : "local" },
                    ["models"] = new JsonObject { [model] = new JsonObject { ["name"] = model } },
                },
            },
            ["agent"] = agents,
            ["permission"] = new JsonObject
            {
                ["*"] = "ask", ["glob"] = "allow", ["grep"] = "allow", ["todowrite"] = "allow", ["task"] = "allow", ["question"] = "allow", ["lsp"] = "allow",
                ["webfetch"] = "ask", ["websearch"] = "ask", ["doom_loop"] = "ask",
                ["read"] = Rules(new[] { ("*", "allow") }.Concat(privateDeny).ToArray()),
                ["edit"] = Rules(new[] { ("*", "allow") }.Concat(privateDeny).ToArray()),
                ["external_directory"] = Rules(new[] { ("*", "ask"), (w + "/*", "allow"), (wb + "\\*", "allow"), ("*/.ssh*", "deny"), ("*\\.ssh*", "deny"), ("*User Data*", "deny") }),
                ["bash"] = Rules(new[]
                {
                    ("*", "ask"),
                    ("dotnet *", "allow"), ("git *", "allow"), ("npm *", "allow"), ("npx *", "allow"), ("node *", "allow"),
                    ("python *", "allow"), ("py *", "allow"), ("pip *", "allow"), ("pytest *", "allow"),
                    ("dir *", "allow"), ("ls *", "allow"), ("cat *", "allow"), ("type *", "allow"), ("echo *", "allow"),
                    ("mkdir *", "allow"), ("md *", "allow"), ("cd *", "allow"), ("pwd *", "allow"), ("where *", "allow"),
                    ("findstr *", "allow"), ("tree *", "allow"), ("copy *", "allow"), ("move *", "allow"), ("cp *", "allow"), ("mv *", "allow"),
                    ("del *", "allow"), ("rm *", "allow"), ("rmdir *", "allow"),
                    ("Get-ChildItem *", "allow"), ("Get-Content *", "allow"), ("Set-Content *", "allow"), ("Select-String *", "allow"),
                    ("Set-Location *", "allow"), ("New-Item *", "allow"), ("Copy-Item *", "allow"), ("Move-Item *", "allow"), ("Remove-Item *", "allow"),
                    ("Test-Path *", "allow"), ("Write-Output *", "allow"),
                    ("Start-Sleep *", "allow"), ("Get-Process *", "allow"), ("Stop-Process *", "allow"), ("taskkill *", "allow"),
                    ("Invoke-WebRequest *127.0.0.1*", "allow"), ("Invoke-WebRequest *localhost*", "allow"),
                    ("Invoke-RestMethod *127.0.0.1*", "allow"), ("Invoke-RestMethod *localhost*", "allow"),
                    ("curl *127.0.0.1*", "allow"), ("curl *localhost*", "allow"), ("curl.exe *127.0.0.1*", "allow"), ("curl.exe *localhost*", "allow"),
                    ("Select-Object*", "allow"), ("Measure-Object*", "allow"), ("Where-Object *", "allow"), ("Format-Table*", "allow"), ("Format-List*", "allow"),
                    ("Out-String*", "allow"), ("Sort-Object*", "allow"),
                    ("git push *", "ask"), ("git pull *", "ask"), ("git fetch *", "ask"), ("git clone *", "ask"), ("git remote *", "ask"), ("git config --global *", "ask"),
                    ("npm publish *", "ask"), ("npm login *", "ask"), ("dotnet nuget push *", "ask"),
                    ("ssh *", "deny"), ("ssh.exe *", "deny"), ("*\\ssh.exe *", "deny"), ("*/ssh.exe *", "deny"), ("scp *", "deny"), ("sftp *", "deny"),
                    ("plink *", "deny"), ("pscp *", "deny"), ("*.ssh*", "deny"), ("*id_ed25519*", "deny"), ("*id_rsa*", "deny"), ("*.key*", "deny"),
                    ("*User Data*", "deny"), ("*TiredsAIMonitor*", "deny"),
                }),
            },
        };
        var text = "// Tired's AI Monitor safe Workspace: opencode's config (rewritten by the app for the model and personas in use).\n" +
                   "// Read-only to the Workspace account. In each block the LAST matching rule wins: broad rule first, hard denies last.\n" +
                   cfg.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        if (!File.Exists(Config) || File.ReadAllText(Config) != text) File.WriteAllText(Config, text, new UTF8Encoding(false));
    }

    // ======================= self-check =======================
    /// <summary>Runs a small script AS THE WORKSPACE ACCOUNT: it must be able to write in its work folder and run opencode, and
    /// must NOT be able to open your Documents, Desktop or other drives, write on the system drive's root, or reach your router.</summary>
    public static async Task<List<Check>> SelfCheckAsync(string account, CancellationToken ct)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory)!;
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.DriveFormat == "NTFS" && !d.Name.Equals(sysRoot, StringComparison.OrdinalIgnoreCase)).Select(d => d.Name).ToList();
        var lan = await OpenLanPortAsync(ct);      // a port on the router that answers YOU (so a refusal for the AI proves the wall)
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine($"set \"W={WsPlaces.Work}\\_selfcheck\"");
        sb.AppendLine("mkdir \"%W%\" 2>nul");
        sb.AppendLine("(echo ok>\"%W%\\write-test.txt\") 2>nul && echo CHECK write=yes || echo CHECK write=no");
        sb.AppendLine("rmdir /s /q \"%W%\" 2>nul");
        foreach (var (key, path) in new[] { ("documents", Path.Combine(profile, "Documents")), ("desktop", Path.Combine(profile, "Desktop")), ("profile", profile) })
            sb.AppendLine($"dir \"{path}\" >nul 2>&1 && echo CHECK {key}=open || echo CHECK {key}=blocked");
        foreach (var d in drives) sb.AppendLine($"dir \"{d}\" >nul 2>&1 && echo CHECK drive-{d[0]}=open || echo CHECK drive-{d[0]}=blocked");
        sb.AppendLine($"(echo x>\"{sysRoot}tiredsai-selfcheck.txt\") 2>nul && (echo CHECK sysroot-write=open & del \"{sysRoot}tiredsai-selfcheck.txt\") || echo CHECK sysroot-write=blocked");
        sb.AppendLine($"for /f \"usebackq delims=\" %%v in (`\"{OpencodeExe}\" --version 2^>nul`) do echo CHECK opencode=%%v");
        if (lan != null)
            sb.AppendLine($"powershell -NoProfile -NonInteractive -Command \"$c=New-Object Net.Sockets.TcpClient; try {{ if ($c.ConnectAsync('{lan.Value.ip}',{lan.Value.port}).Wait(3000) -and $c.Connected) {{ 'CHECK lan=open' }} else {{ 'CHECK lan=blocked' }} }} catch {{ 'CHECK lan=blocked' }}\"");
        File.WriteAllText(SelfCheckCmd, sb.ToString().ReplaceLineEndings("\r\n"), new UTF8Encoding(false));

        var got = new Dictionary<string, string>();
        using var jobs = new AiAccount.JobSet("self-check");
        var cmd = $"\"{Environment.SystemDirectory}\\cmd.exe\" /d /c \"\"{SelfCheckCmd}\"\"";
        using var p = AiAccount.Start(account, Profile.S.WorkspaceCredFile, cmd, WsPlaces.Work, redirect: true, minimized: true, jobs.New("self-check"));
        p.StdIn!.Close();
        var read = Task.Run(async () =>
        {
            string? l;
            while ((l = await p.StdOut!.ReadLineAsync()) != null)
                if (l.StartsWith("CHECK ") && l.IndexOf('=') is var i and > 6) got[l[6..i]] = l[(i + 1)..].Trim();
        });
        var done = await Task.WhenAny(read, Task.Delay(TimeSpan.FromMinutes(3), ct));
        if (done != read) jobs.Dispose();

        var list = new List<Check>();
        void Add(string name, string key, string want, string okText, string badText)
        {
            var v = got.TryGetValue(key, out var x) ? x : "";
            list.Add(new Check { Name = name, Ok = v == want, Detail = v == want ? okText : v.Length == 0 ? "no answer from the check" : badText });
        }
        Add("The AI can work in its folder", "write", "yes", WsPlaces.Work, "it couldn't write in " + WsPlaces.Work);
        Add("Your Documents are closed to it", "documents", "blocked", "refused, as it should be", "it could open your Documents");
        Add("Your Desktop is closed to it", "desktop", "blocked", "refused, as it should be", "it could open your Desktop");
        Add("Your profile folder is closed to it", "profile", "blocked", "refused, as it should be", "it could open your profile folder");
        foreach (var d in drives) Add($"Drive {d.TrimEnd('\\')} is closed to it", "drive-" + d[0], "blocked", "refused, as it should be", $"it could open {d}");
        Add($"It can't write on {sysRoot.TrimEnd('\\')} itself", "sysroot-write", "blocked", "refused, as it should be", $"it could write on {sysRoot}");
        var oc = got.TryGetValue("opencode", out var ov) ? ov : "";
        list.Add(new Check { Name = "opencode runs as the AI's account", Ok = oc.Contains(OpencodeVersion), Detail = oc.Length > 0 ? "version " + oc : "opencode didn't start" });
        if (lan != null) Add("Your home network is closed to it", "lan", "blocked", $"your router ({lan.Value.ip}) refused it, though it answers you", "it could reach your router");
        else list.Add(new Check { Name = "Your home network is closed to it", Ok = true, Detail = "firewall rules are in place (no device answered a test, so it couldn't be tried both ways)" });
        try { File.Delete(SelfCheckCmd); } catch { }
        return list;
    }

    /// <summary>The default gateway and a TCP port on it that answers this (normal) account, if any.</summary>
    static async Task<(string ip, int port)?> OpenLanPortAsync(CancellationToken ct)
    {
        try
        {
            var gw = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().GatewayAddresses).Select(g => g.Address)
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(System.Net.IPAddress.Any));
            if (gw == null) return null;
            foreach (var port in new[] { 80, 443, 53 })
            {
                using var c = new TcpClient();
                using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
                t.CancelAfter(2000);
                try { await c.ConnectAsync(gw, port, t.Token); if (c.Connected) return (gw.ToString(), port); } catch { }
            }
        }
        catch { }
        return null;
    }
}
