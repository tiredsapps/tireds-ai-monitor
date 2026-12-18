using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AIMonitor.Services.Workspace;

/// <summary>What the admin helper is asked to do (sent over the private pipe, never on the command line).</summary>
public sealed class WsAdminJob
{
    public string Action { get; set; } = "";        // "setup" or "remove"
    public string Account { get; set; } = "";       // TiredsAI, TiredsAI2, …
    public string UserSid { get; set; } = "";       // the Windows user the Workspace is for
    public string Password { get; set; } = "";      // setup only: the account's new password (from Credential Manager)
    public bool DeleteWork { get; set; }            // remove only: also delete the work folder
}

/// <summary>Where the safe Workspace lives: fixed, never taken from the request.</summary>
public static class WsPlaces
{
    public const string AccountBase = "TiredsAI";
    public const string Description = "Tired's AI Monitor safe Workspace account (made by Set up safe Workspace)";
    public const string FirewallGroup = "Tired's AI Monitor Workspace";
    public static string Root => Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "TiredsAIWorkspace");
    public static string Work => Path.Combine(Root, "work");
    public static string App => Path.Combine(Root, "app");
    public static string StateFile => Path.Combine(App, "workspace-state.json");
    public static bool ValidAccount(string a) => Regex.IsMatch(a, @"^TiredsAI\d{0,2}$");

    /// <summary>The account's comment, or null when there is no such account (needs no admin rights).</summary>
    public static string? AccountComment(string account)
    {
        if (NetUserGetInfo(null, account, 1, out var buf) != 0) return null;
        try { return Marshal.PtrToStructure<USER_INFO_1>(buf).usri1_comment ?? ""; }
        finally { NetApiBufferFree(buf); }
    }
    public static bool IsOurs(string account) => AccountComment(account) == Description;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct USER_INFO_1
    {
        public string usri1_name; public string? usri1_password; public uint usri1_password_age, usri1_priv;
        public string? usri1_home_dir, usri1_comment; public uint usri1_flags; public string? usri1_script_path;
    }
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] internal static extern int NetUserGetInfo(string? server, string user, int level, out IntPtr buf);
    [DllImport("netapi32.dll")] internal static extern int NetApiBufferFree(IntPtr buf);
}

/// <summary>The part of the safe Workspace setup that needs admin rights, run in a second copy of Tired's AI Monitor that Windows
/// starts elevated (one UAC prompt). It reads its job from a pipe the normal copy made, reports each step back on the same
/// pipe, and touches only the account it made (TiredsAI…, marked by its description), never any other.</summary>
public static class WsAdmin
{
    static StreamWriter? _out;
    static void Say(string line) { try { _out?.WriteLine(line); _out?.Flush(); } catch { } }
    static void Step(string text) => Say("STEP " + text);

    /// <summary>--ws-admin=PIPE. Returns the exit code.</summary>
    public static int Run(string pipeName)
    {
        if (!Regex.IsMatch(pipeName, "^TiredsAIMonitor.ws.[0-9a-f]{32}$")) return 2;
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
        try { pipe.Connect(15000); } catch { return 3; }
        var utf8 = new UTF8Encoding(false);
        using var rd = new StreamReader(pipe, utf8, false, 4096, leaveOpen: true);
        _out = new StreamWriter(pipe, utf8, 4096, leaveOpen: true);
        WsAdminJob? job;
        try { job = JsonSerializer.Deserialize<WsAdminJob>(rd.ReadLine() ?? ""); } catch { job = null; }
        if (job == null || !WsPlaces.ValidAccount(job.Account) || !Regex.IsMatch(job.UserSid, @"^S-1-5-21(-\d+){4}$"))
        { Say("ERR The request wasn't valid."); return 4; }
        try
        {
            var result = job.Action switch
            {
                "setup" => Setup(job),
                "remove" => Remove(job),
                _ => throw new InvalidOperationException("Unknown action."),
            };
            Say("OK " + result);
            return 0;
        }
        catch (Exception ex)
        {
            Say("ERR " + ex.Message.ReplaceLineEndings(" "));
            return 1;
        }
        finally { job.Password = ""; }
    }

    // ======================= set up =======================
    static string Setup(WsAdminJob job)
    {
        if (job.Password.Length < 16) throw new InvalidOperationException("The password wasn't sent.");
        var profile = ProfileOf(job.UserSid);
        var account = job.Account;

        Step($"Creating the AI's own Windows account ({account})…");
        var comment = WsPlaces.AccountComment(account);
        if (comment == null) AddUser(account, job.Password);
        else if (comment == WsPlaces.Description) SetPassword(account, job.Password);     // set up again: same account, new password
        else throw new InvalidOperationException($"A Windows account called {account} already exists and wasn't made by Tired's AI Monitor, so it was left alone.");
        AddToUsers(account);
        using (var k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList"))
            k.SetValue(account, 0, RegistryValueKind.DWord);       // not on the sign-in screen
        var sid = ((SecurityIdentifier)new NTAccount(Environment.MachineName, account).Translate(typeof(SecurityIdentifier))).Value;

        Step("Making the work folder and its permissions…");
        Directory.CreateDirectory(WsPlaces.Work);
        Directory.CreateDirectory(Path.Combine(WsPlaces.App, "chat-run"));
        Directory.CreateDirectory(Path.Combine(WsPlaces.App, "opencode"));
        var user = new SecurityIdentifier(job.UserSid);
        var ai = new SecurityIdentifier(sid);
        var all = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var rootAcl = new DirectorySecurity();
        rootAcl.SetAccessRuleProtection(true, false);                                          // only these, nothing inherited
        rootAcl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        rootAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
        rootAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
        rootAcl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
        rootAcl.AddAccessRule(new FileSystemAccessRule(ai, FileSystemRights.ReadAndExecute, all, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(WsPlaces.Root).SetAccessControl(rootAcl);
        var workAcl = new DirectoryInfo(WsPlaces.Work).GetAccessControl();
        workAcl.AddAccessRule(new FileSystemAccessRule(ai, FileSystemRights.Modify, all, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(WsPlaces.Work).SetAccessControl(workAcl);

        var blocked = new List<string>();
        Step("Closing your private folders to the AI (keys, passwords, browser profiles)…");
        foreach (var p in PrivatePlaces(profile))
            if (Directory.Exists(p) && Deny(p, sid, "(OI)(CI)F")) blocked.Add("F|" + p);
        if (Deny(profile, sid, "F")) blocked.Add("F0|" + profile);                        // the profile folder itself (its files are private already)
        var pub = Path.Combine(Path.GetDirectoryName(profile)!, "Public");
        if (Directory.Exists(pub) && Deny(pub, sid, "(OI)(CI)F")) blocked.Add("F|" + pub);

        Step("Closing system folders to writes…");
        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory)!;
        if (Deny(sysRoot, sid, "(WD,AD)")) blocked.Add("W0|" + sysRoot);                   // no new files or folders on C:\ itself
        var pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (Directory.Exists(pd) && Deny(pd, sid, "(OI)(CI)(WD,AD,WEA,WA,DE,DC)")) blocked.Add("W|" + pd);

        Step($"Closing your other folders on {sysRoot.TrimEnd('\\')} to the AI…");
        foreach (var d in OtherTopFolders(sysRoot))
            if (Deny(d, sid, "(OI)(CI)F")) blocked.Add("F|" + d);

        foreach (var drive in OtherDrives(sysRoot))
        {
            Step($"Closing drive {drive.TrimEnd('\\')} to the AI (a big drive can take a few minutes)…");
            if (Deny(drive, sid, "(OI)(CI)F")) blocked.Add("F|" + drive);
        }

        Step("Keeping the AI off your home network (firewall)…");
        Firewall(account, sid);

        File.WriteAllText(WsPlaces.StateFile, JsonSerializer.Serialize(new { account, sid, made = DateTime.Now.ToString("s"), blocked }, new JsonSerializerOptions { WriteIndented = true }));
        return JsonSerializer.Serialize(new { sid, blocked = blocked.Count });
    }

    /// <summary>The user's own private places: keys, saved passwords and certificates, browser profiles, this app's own data.</summary>
    static IEnumerable<string> PrivatePlaces(string profile)
    {
        string P(params string[] parts) => Path.Combine(new[] { profile }.Concat(parts).ToArray());
        return new[]
        {
            P(".ssh"), P(".gnupg"), P(".aws"), P(".azure"), P(".kube"), P(".docker"), P(".config", "gh"),
            P("AppData", "Roaming", "Microsoft", "Credentials"), P("AppData", "Roaming", "Microsoft", "Protect"),
            P("AppData", "Roaming", "Microsoft", "Crypto"), P("AppData", "Roaming", "Microsoft", "SystemCertificates"),
            P("AppData", "Local", "Microsoft", "Credentials"), P("AppData", "Local", "Microsoft", "Vault"),
            P("AppData", "Local", "Google", "Chrome", "User Data"), P("AppData", "Local", "Microsoft", "Edge", "User Data"),
            P("AppData", "Local", "BraveSoftware", "Brave-Browser", "User Data"), P("AppData", "Local", "Vivaldi", "User Data"),
            P("AppData", "Roaming", "Opera Software"), P("AppData", "Roaming", "Mozilla", "Firefox"), P("AppData", "Local", "Mozilla", "Firefox"),
            P("AppData", "Local", "TiredsAIMonitor"), P("AppData", "Local", "AIMonitor"), P("AppData", "Roaming", "AIMonitor"), P("AppData", "Roaming", "TiredsAIMonitor"),
        };
    }

    static readonly HashSet<string> SystemTop = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users", "$Recycle.Bin", "System Volume Information", "Recovery",
        "PerfLogs", "Documents and Settings", "$WinREAgent", "Config.Msi", "$SysReset", "$Windows.~BT", "$Windows.~WS", "$GetCurrent", "TiredsAIWorkspace",
    };

    /// <summary>Folders people and programs made on the system drive's root (C:\Games, C:\Tools…): by default every account may use them.</summary>
    static IEnumerable<string> OtherTopFolders(string sysRoot)
    {
        foreach (var d in new DirectoryInfo(sysRoot).EnumerateDirectories())
        {
            if (SystemTop.Contains(d.Name) || d.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            yield return d.FullName;
        }
    }

    static IEnumerable<string> OtherDrives(string sysRoot) =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.DriveFormat == "NTFS" && !d.Name.Equals(sysRoot, StringComparison.OrdinalIgnoreCase))
                             .Select(d => d.Name);

    /// <summary>icacls /deny for the AI account (other ACEs untouched; inherited copies reach the subfolders). True if it applied.</summary>
    static bool Deny(string path, string sid, string perm) => Icacls(path, "/deny", $"*{sid}:{perm}");

    static bool Icacls(string path, params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "icacls.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add(path.TrimEnd('\\') + (path.EndsWith(":\\") ? "\\" : ""));
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("/C"); psi.ArgumentList.Add("/Q");
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0 || p.ExitCode == 5;     // 5: done, but some files deep inside refused (their own permissions)
    }

    static void Firewall(string account, string sid)
    {
        var ps = $$"""
            $g = '{{WsPlaces.FirewallGroup.Replace("'", "''")}}'
            Get-NetFirewallRule -Group $g -ErrorAction SilentlyContinue | Remove-NetFirewallRule
            $u = 'D:(A;;CC;;;{{sid}}'
            $u = $u + ')'
            New-NetFirewallRule -DisplayName "$g ({{account}}): block home network (out)" -Group $g -Direction Outbound -Action Block -Profile Any -LocalUser $u -RemoteAddress 10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,169.254.0.0/16,100.64.0.0/10,224.0.0.0/4,255.255.255.255,fc00::/7,fe80::/10,ff00::/8 | Out-Null
            New-NetFirewallRule -DisplayName "$g ({{account}}): block this PC's own network (out)" -Group $g -Direction Outbound -Action Block -Profile Any -LocalUser $u -RemoteAddress LocalSubnet | Out-Null
            New-NetFirewallRule -DisplayName "$g ({{account}}): block all inbound from other computers" -Group $g -Direction Inbound -Action Block -Profile Any -LocalUser $u -RemoteAddress 0.0.0.0-126.255.255.255,128.0.0.0-255.255.255.255,::2-ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff | Out-Null
            if (@(Get-NetFirewallRule -Group $g).Count -ne 3) { throw 'the firewall rules could not be added' }
            """;
        PowerShell(ps, "the firewall rules");
    }

    static void PowerShell(string script, string what)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference='Stop'\n" + script)) })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"Couldn't set {what}: " + FirstLine(e.Result + o.Result));
    }

    static string FirstLine(string s) => (s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("#< CLIXML")) ?? "no details").Replace("_x000D__x000A_", " ");

    /// <summary>The user's profile folder, as Windows itself records it for that SID (never taken from the request).</summary>
    static string ProfileOf(string sid)
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid);
        var p = k?.GetValue("ProfileImagePath") as string;
        if (p == null) throw new InvalidOperationException("Couldn't find your Windows profile folder.");
        p = Environment.ExpandEnvironmentVariables(p);
        if (!Directory.Exists(p)) throw new InvalidOperationException("Your Windows profile folder isn't there: " + p);
        return p;
    }

    // ======================= remove =======================
    static string Remove(WsAdminJob job)
    {
        var account = job.Account;
        var comment = WsPlaces.AccountComment(account);
        if (comment != null && comment != WsPlaces.Description)
            throw new InvalidOperationException($"The account {account} wasn't made by Tired's AI Monitor, so it was left alone.");
        string? sid = null; var blocked = new List<string>();
        try
        {
            using var st = JsonDocument.Parse(File.ReadAllText(WsPlaces.StateFile));
            if (st.RootElement.GetProperty("account").GetString() == account)
            {
                sid = st.RootElement.GetProperty("sid").GetString();
                blocked = st.RootElement.GetProperty("blocked").EnumerateArray().Select(x => x.GetString() ?? "").ToList();
            }
        }
        catch { }
        if (comment != null)
            try { sid ??= ((SecurityIdentifier)new NTAccount(Environment.MachineName, account).Translate(typeof(SecurityIdentifier))).Value; } catch { }

        Step("Stopping anything still running as the AI's account…");
        if (comment != null)
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "/F", "/T", "/FI", $"USERNAME eq {account}" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!; p.StandardOutput.ReadToEnd(); p.WaitForExit();
        }

        Step("Removing the firewall rules…");
        PowerShell($"Get-NetFirewallRule -Group '{WsPlaces.FirewallGroup.Replace("'", "''")}' -ErrorAction SilentlyContinue | Remove-NetFirewallRule", "the firewall rules");

        if (sid != null && Regex.IsMatch(sid, @"^S-1-5-21(-\d+){4}$"))
        {
            Step("Taking the AI's account back out of your folders' permissions (a big drive can take a few minutes)…");
            foreach (var b in blocked)
            {
                var path = b[(b.IndexOf('|') + 1)..];
                if (Directory.Exists(path)) Icacls(path, "/remove:d", "*" + sid);
            }
            if (Directory.Exists(WsPlaces.Work)) Icacls(WsPlaces.Work, "/remove:g", "*" + sid);
            if (Directory.Exists(WsPlaces.Root)) Icacls(WsPlaces.Root, "/remove:g", "*" + sid);

            Step("Removing the AI account's profile folder…");
            try { PowerShell($"Get-CimInstance Win32_UserProfile -Filter \"SID='{sid}'\" | Remove-CimInstance", "the account's profile"); } catch { }
        }

        if (comment != null)
        {
            Step($"Removing the account {account}…");
            var r = NetUserDel(null, account);
            if (r != 0) throw new InvalidOperationException($"Couldn't remove the account {account} (error {r}).");
        }
        using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList", true))
            k?.DeleteValue(account, false);

        Step("Removing opencode and the Workspace's settings files…");
        if (Directory.Exists(WsPlaces.App)) Directory.Delete(WsPlaces.App, true);
        if (job.DeleteWork)
        {
            Step("Deleting the work folder…");
            if (Directory.Exists(WsPlaces.Root)) Directory.Delete(WsPlaces.Root, true);
        }
        return JsonSerializer.Serialize(new { removed = account, workKept = !job.DeleteWork && Directory.Exists(WsPlaces.Work) });
    }

    // ======================= accounts =======================
    const uint UF_SCRIPT = 0x1, UF_PASSWD_CANT_CHANGE = 0x40, UF_NORMAL_ACCOUNT = 0x200, UF_DONT_EXPIRE_PASSWD = 0x10000, USER_PRIV_USER = 1;

    static void AddUser(string account, string password)
    {
        var u = new WsPlaces.USER_INFO_1
        {
            usri1_name = account, usri1_password = password, usri1_priv = USER_PRIV_USER, usri1_comment = WsPlaces.Description,
            usri1_flags = UF_SCRIPT | UF_NORMAL_ACCOUNT | UF_DONT_EXPIRE_PASSWD | UF_PASSWD_CANT_CHANGE,
        };
        var r = NetUserAdd(null, 1, ref u, out _);
        if (r != 0) throw new InvalidOperationException($"Windows didn't create the account {account} (error {r}{(r == 2245 ? ": the password doesn't meet this PC's password rules" : "")}).");
    }

    static void SetPassword(string account, string password)
    {
        var i = new USER_INFO_1003 { usri1003_password = password };
        var r = NetUserSetInfo(null, account, 1003, ref i, out _);
        if (r != 0) throw new InvalidOperationException($"Couldn't set the password of {account} (error {r}).");
    }

    static void AddToUsers(string account)
    {
        var users = ((NTAccount)new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null).Translate(typeof(NTAccount))).Value;
        var group = users[(users.IndexOf('\\') + 1)..];
        var m = new LOCALGROUP_MEMBERS_INFO_3 { lgrmi3_domainandname = Environment.MachineName + "\\" + account };
        var r = NetLocalGroupAddMembers(null, group, 3, ref m, 1);
        if (r != 0 && r != 1378) throw new InvalidOperationException($"Couldn't add {account} to the Users group (error {r}).");   // 1378: already in it
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct USER_INFO_1003 { public string usri1003_password; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct LOCALGROUP_MEMBERS_INFO_3 { public string lgrmi3_domainandname; }
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] static extern int NetUserAdd(string? server, int level, ref WsPlaces.USER_INFO_1 buf, out int parmErr);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] static extern int NetUserSetInfo(string? server, string user, int level, ref USER_INFO_1003 buf, out int parmErr);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] static extern int NetUserDel(string? server, string user);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] static extern int NetLocalGroupAddMembers(string? server, string group, int level, ref LOCALGROUP_MEMBERS_INFO_3 buf, int total);
}
