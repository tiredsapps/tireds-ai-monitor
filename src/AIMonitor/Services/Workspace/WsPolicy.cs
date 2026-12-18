using System.Text.RegularExpressions;

namespace AIMonitor.Services.Workspace;

/// <summary>How much the Workspace AI may do without asking. Ask = a card for everything the workspace rules don't allow on
/// their own (the original behaviour). Auto = everything inside the account's walls runs; only a short list still asks; some
/// things are refused for good. Read-only = it can look, never change.</summary>
public enum WsMode { Ask, Auto, ReadOnly }

public enum WsVerdict { Allow, Card, Block }

/// <summary>What AI Monitor does with one thing opencode's rules wanted an OK for. Why is said to the user (card, log) and
/// to the AI (blocks).</summary>
public sealed record WsDecision(WsVerdict Verdict, string Why, string Kind = "")
{
    public static WsDecision Allow(string why, string kind = "") => new(WsVerdict.Allow, why, kind);
    public static WsDecision Card(string why, string kind) => new(WsVerdict.Card, why, kind);
    public static WsDecision Block(string why, string kind = "blocked") => new(WsVerdict.Block, why, kind);
}

/// <summary>Everything the classifier needs to know about the chat.</summary>
public sealed class WsContext
{
    public string ProjectDir = "", Root = "";
    public string AccountProfile = "";                       // C:\Users\(Workspace account): the account's own profile (its temp, NuGet cache…)
    public IReadOnlyCollection<string> Downloaded = Array.Empty<string>();   // names of files the AI downloaded in this chat
    public Dictionary<string, string> Vars = new(StringComparer.OrdinalIgnoreCase);   // $name = "fixed text" set in the held commands
    public Dictionary<string, List<string>> BaseDenies = new();              // opencode.jsonc's deny patterns, per permission
    public List<string> BlockedPlaces = new();                               // full paths, no trailing \
}

/// <summary>Auto and Read-only: the extra opencode rules, and the decision on each "ask" opencode turned down.
/// The real walls are Windows' (the Workspace account) and the firewall; this is the second layer, and what keeps the
/// AI from even trying.</summary>
public static class WsPolicy
{
    public static WsMode Parse(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "auto" => WsMode.Auto,
        "readonly" or "read-only" or "read only" => WsMode.ReadOnly,
        _ => WsMode.Ask,
    };
    public static string Name(WsMode m) => m switch { WsMode.Auto => "Auto", WsMode.ReadOnly => "ReadOnly", _ => "Ask" };
    public static string Label(WsMode m) => m switch { WsMode.Auto => "AUTO", WsMode.ReadOnly => "READ-ONLY", _ => "ASK" };

    /// <summary>The places the AI must never reach, whatever the mode allows (besides the name rules in opencode.jsonc):
    /// always the user's own profile (.ssh, credentials, browser profiles…) and this app's folders, plus the private
    /// folders in Settings (WorkspaceBlockedFolders; when not set, the generic system folders).</summary>
    public static List<string> DefaultBlockedPlaces(string? workspaceConfig = null)
    {
        var l = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),                 // the person's own profile: .ssh, credentials, browsers…
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AIMonitor"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIMonitor"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TiredsAIMonitor"),
            Profile.Dir, Paths.Data,
        };
        l.AddRange(Profile.S.WorkspaceBlockedFolders ?? GenericBlockedFolders());
        if (workspaceConfig is { Length: > 0 } && Path.GetDirectoryName(workspaceConfig) is { Length: > 0 } cfgDir) l.Add(cfgDir);
        return l.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => { try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(p)).TrimEnd('\\'); } catch { return p.TrimEnd('\\'); } })
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>New users: Windows' own folders, the programs folders, and the persona folder.</summary>
    public static List<string> GenericBlockedFolders() => new()
    {
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Profile.PersonaFolder,
    };

    /// <summary>New users: this PC's own local network ranges (e.g. *192.168.1.*), found from its network adapters.</summary>
    public static List<string> GenericBlockedPatterns()
    {
        var l = new List<string>();
        try
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                    var b = ua.Address.GetAddressBytes();
                    bool priv = b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
                    if (priv) l.Add($"*{b[0]}.{b[1]}.{b[2]}.*");
                }
            }
        }
        catch { }
        return l.Distinct().ToList();
    }

    // ---------------- the extra opencode rules ----------------

    // Auto's extra opencode rules. They reach opencode through one environment variable that cmd caps at 8191 characters
    // (14 Dec: a first version of 10.7K was silently dropped), so they stay short. opencode.jsonc's default stays "ask":
    // anything not allowed here comes to AI Monitor's check (which ignores case) and is allowed, asked about or blocked there.

    /// <summary>Auto: everyday commands that run without a check (on top of opencode.jsonc's own allows: dotnet, git, npm,
    /// python, dir, copy, move, mkdir…).</summary>
    public static readonly string[] AutoAllow =
    {
        "Out-Null*", "Rename-Item *", "ren *", "Add-Content *", "Out-File *", "Tee-Object *", "Expand-Archive *", "Compress-Archive *",
        "Get-Item *", "Resolve-Path *", "Join-Path *", "Split-Path *", "Get-FileHash *", "Write-Host *", "ForEach-Object *", "Measure-Command *",
        "Push-Location *", "Pop-Location*", "Get-Command *", "Get-Date*", "Get-Location*", "Clear-Host*", "Start-Process *", "Start-Job *", "Wait-Process *",
        "cmd /c *", "cmd.exe /c *", "cmd /d /c *", ".\\*", "./*", "& *", "powershell *", "pwsh *", "$*", "if *", "foreach *", "for *", "try *", "while *",
        "npm.cmd *", "dotnet.exe *", "python.exe *", "node.exe *", "where.exe *", "tsc *", "pnpm *", "yarn *",
    };

    /// <summary>Auto, in this order after AutoAllow: absolute paths ask (C:\…, D:\…), except inside the workspace and the
    /// account's own profile; then deletes, admin and code-from-text ask wherever they are; then downloads ask (except this PC).</summary>
    public static readonly string[] AutoAskPaths = { "*:\\*", "*C:/*", "*D:/*", "*c:/*", "*d:/*", "*E:/*", "*e:/*" };
    /// <summary>Inside the workspace folder (from Settings), as written with \\ or /, with the drive letter in either case.</summary>
    public static string[] AutoAllowPaths
    {
        get
        {
            var root = Profile.S.WorkspaceRoot.Trim().TrimEnd('\\', '/');
            if (root.Length < 3) return Array.Empty<string>();
            var l = new List<string>();
            foreach (var r in new[] { root, root.ToLowerInvariant() })
                foreach (var d in new[] { char.ToUpperInvariant(r[0]), char.ToLowerInvariant(r[0]) })
                {
                    var x = d + r[1..];
                    l.Add("*" + x + "\\*"); l.Add("*" + x.Replace('\\', '/') + "/*");
                }
            return l.Distinct(StringComparer.Ordinal).ToArray();
        }
    }
    public static readonly string[] AutoAsk =
    {
        "Remove-Item *", "remove-item *", "del *", "rm *", "rmdir *", "rd *", "erase *", "ri *", "git clean*", "*Remove-Item*", "*remove-item*", "*]::Delete*", "*rmtree*",
        "*-Verb*", "*-verb*", "*runas*", "*RunAs*", "*sudo *", "*Invoke-Expression*", "*invoke-expression*", "*| iex*", "*|iex*", "iex*",
        "*Invoke-WebRequest*", "*invoke-webrequest*", "*Invoke-RestMethod*", "*iwr *", "*irm *", "*curl*", "*wget*", "*Download*", "*BitsTransfer*", "*bitsadmin*", "*certutil*",
    };
    /// <summary>Auto: checks of what it built on this PC stay free.</summary>
    public static readonly string[] AutoLocalAllow = { "*http://127.0.0.1*", "*http://localhost*", "*https://localhost*", "*https://127.0.0.1*" };

    /// <summary>Auto and Read-only: refused for good even inside an allowed command (cmd /c …, $x = …, powershell …):
    /// accounts, permissions, firewall, services, scheduled tasks, registry, Defender, AI Monitor and the workspace rules,
    /// the home network. (A command opencode doesn't allow anyway comes to AI Monitor's check, which ignores case.)</summary>
    static readonly string[] BaseDeny =
    {
        "*icacls*", "*cacls*", "*takeown*", "*Set-Acl*", "*netsh *", "*NetFirewall*", "*advfirewall*", "*net user*", "*net localgroup*", "*LocalUser*", "*LocalGroup*",
        "*sc.exe*", "*sc config*", "*sc create*", "*New-Service*", "*Set-Service*", "*Stop-Service*", "*Start-Service*", "*Remove-Service*",
        "*schtasks*", "*ScheduledTask*", "*MpPreference*", "*Set-ExecutionPolicy*", "*bcdedit*", "*reg add*", "*reg delete*", "*reg import*", "*reg.exe*",
        "*HKLM:*", "*HKCU:*", "*HKEY_*", "*Registry::*", "*New-ItemProperty*", "*Set-ItemProperty*", "*Remove-ItemProperty*",
        "*OPENCODE*", "*opencode.json*", "*\\AIMonitor*", "*/AIMonitor*", "*TiredsAIMonitor*",
    };
    /// <summary>The built-in refusals plus the private patterns from Settings (WorkspaceBlockedPatterns; when not set,
    /// this PC's local network ranges).</summary>
    public static string[] AutoDeny => BaseDeny.Concat(Profile.S.WorkspaceBlockedPatterns ?? GenericBlockedPatterns())
        .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>The same pattern as written and in lower case (opencode matches case-sensitively; AI Monitor's check doesn't).</summary>
    public static IEnumerable<string> Spellings(string p) => new[] { p, p.ToLowerInvariant() }.Distinct(StringComparer.Ordinal);

    /// <summary>Read-only: the commands that only look (the rest of the shell is refused).</summary>
    public static readonly string[] ReadOnlyAllow =
    {
        "Get-ChildItem*", "gci*", "dir*", "ls*", "Get-Content *", "gc *", "type *", "cat *", "Select-String *", "sls *", "findstr *", "tree*",
        "where *", "Get-Location*", "gl", "pwd*", "Test-Path *", "Get-Item *", "gi *", "Resolve-Path *", "Get-FileHash *", "Get-Date*", "whoami*", "hostname*",
        "Select-Object*", "Measure-Object*", "Where-Object *", "Sort-Object*", "Format-Table*", "Format-List*", "Out-String*", "Write-Output *", "echo *",
        "git status*", "git log*", "git diff*", "git show*", "git branch", "git branch -a", "git branch --list*", "git ls-files*", "git rev-parse*",
        "dotnet --info", "dotnet --version", "dotnet --list-sdks", "dotnet --list-runtimes", "python --version", "py --version", "node --version", "npm --version",
        "Get-Process*",
    };

    /// <summary>Read-only: even a looking command may not write its output to a file.</summary>
    public static readonly string[] ReadOnlyDeny = { "*>*", "*Out-File*", "*Set-Content*", "*Add-Content*", "*Tee-Object*", "*New-Item*", "*Copy-Item*", "*Move-Item*", "*Rename-Item*" };

    // ---------------- the decision on one ask ----------------

    static readonly Regex LanRx = new(@"(?<![\d.])(192\.168\.\d{1,3}\.\d{1,3}|10\.\d{1,3}\.\d{1,3}\.\d{1,3}|172\.(1[6-9]|2\d|3[01])\.\d{1,3}\.\d{1,3}|169\.254\.\d{1,3}\.\d{1,3})(?![\d.]*\d)"
                                      + @"|\b[a-z0-9-]+\.(local|lan|home|internal)\b|\[?fe80:|::ffff:(192\.168|10\.|172\.)", RegexOptions.IgnoreCase);
    static readonly Regex UrlRx = new(@"\b(https?|ftp)://[^\s'""`<>|)]+", RegexOptions.IgnoreCase);
    static readonly Regex AdminRx = new(@"-verb\s+['""]?runas|\brunas(\.exe)?\b|^\s*g?sudo\b|\bgsudo\b|Start-Process\b.*-Verb\b", RegexOptions.IgnoreCase);
    static readonly Regex TextCodeRx = new(@"(^|[|;&\s(])(iex|Invoke-Expression)\b|\[ScriptBlock\]::Create|DownloadString", RegexOptions.IgnoreCase);
    static readonly Regex SystemRx = new(
        @"\b(icacls|cacls|takeown|Set-Acl|\w*-NetFirewall\w*|advfirewall|New-LocalUser|Set-LocalUser|Remove-LocalUser|Enable-LocalUser|Disable-LocalUser|Add-LocalGroupMember|Remove-LocalGroupMember"
        + @"|New-Service|Set-Service|Remove-Service|Stop-Service|Start-Service|Restart-Service|schtasks|\w*-ScheduledTask\w*|\w*-ScheduledJob\w*|\w*-MpPreference|Set-ExecutionPolicy"
        + @"|bcdedit|auditpol|wevtutil|secedit|New-ItemProperty|Remove-ItemProperty)\b"
        + @"|\bnetsh\b(?!\s+wlan\s+show\b)|\bnet(\.exe)?\s+(user|localgroup|accounts|share)\b|\bsc(\.exe)?\s+(config|create|delete|stop|start|failure|sdset)\b"
        + @"|\breg(\.exe)?\s+(add|delete|import|load|restore|copy|save)\b|\bHKLM:|\bHKCU:|HKEY_|Registry::|OPENCODE_|opencode\.jsonc?\b", RegexOptions.IgnoreCase);
    static readonly Regex DeleteHeadRx = new(@"^(rm|del|erase|rd|rmdir|remove-item|ri)$", RegexOptions.IgnoreCase);
    static readonly Regex DownloadHeadRx = new(@"^(invoke-webrequest|iwr|invoke-restmethod|irm|curl|curl\.exe|wget|wget\.exe|start-bitstransfer|bitsadmin|certutil|certutil\.exe)$", RegexOptions.IgnoreCase);
    static readonly Regex ShortNameRx = new(@"[A-Za-z0-9_$]{1,6}~\d");
    /// <summary>Build output: deleting it is harmless (a build makes it again), and Undo leaves it alone.</summary>
    public static readonly string[] BuildDirs = { "bin", "obj", "node_modules", ".venv", "venv", "__pycache__", ".vs", ".pytest_cache", ".mypy_cache", ".gradle", "packages" };
    public const int MaxAutoDeleteFiles = 20;

    /// <summary>The decision for one ask (all its patterns): the most careful of them wins (Block over Card over Allow).</summary>
    public static WsDecision Decide(WsAsk ask, WsMode mode, WsContext cx)
    {
        if (mode == WsMode.ReadOnly)
            return WsDecision.Block("Read-only mode: the AI can look at files but not change anything or run programs", "readonly");
        if (mode == WsMode.Ask) return WsDecision.Card("", "ask");
        WsDecision? worst = null;
        foreach (var pat in ask.Patterns.DefaultIfEmpty(""))
        {
            var d = DecideOne(ask.Permission, pat, cx);
            if (worst == null || Rank(d.Verdict) > Rank(worst.Verdict)) worst = d;
        }
        return worst!;
        static int Rank(WsVerdict v) => v switch { WsVerdict.Block => 2, WsVerdict.Card => 1, _ => 0 };
    }

    static WsDecision DecideOne(string permission, string pattern, WsContext cx)
    {
        if (permission == "bash") pattern = FillVars(pattern, cx);
        if (BlockedWhy(permission, pattern, cx) is { } why) return WsDecision.Block(why);
        switch (permission)
        {
            case "bash": return DecideCommand(pattern, cx);
            case "external_directory":
            {
                var dir = pattern.TrimEnd('*').TrimEnd('\\', '/');
                var full = Full(dir, cx.ProjectDir);
                if (full != null && (IsInside(full, cx.Root) || full.Equals(cx.Root, StringComparison.OrdinalIgnoreCase))) return WsDecision.Allow("inside the workspace");
                if (full != null && cx.AccountProfile.Length > 0 && (IsInside(full, cx.AccountProfile) || full.Equals(cx.AccountProfile, StringComparison.OrdinalIgnoreCase)))
                    return WsDecision.Allow($"the {Path.GetFileName(cx.AccountProfile)} account's own profile (its temp and package caches)");
                return WsDecision.Card($"This is outside the workspace ({cx.Root}). Windows still keeps the account out of your private folders.", "outside");
            }
            case "doom_loop":
                return WsDecision.Block("the AI was repeating the same step over and over: it has to try something different or say what's wrong", "loop");
            case "webfetch": case "websearch":
                return WsDecision.Block("the web goes through Tired's AI Monitor's own web tools (turn on 🌐 WEB)", "web");
            default:
                return WsDecision.Allow("inside the workspace's walls");
        }
    }

    /// <summary>Why this is refused for good (null = it isn't): opencode.jsonc's own deny rules (ignoring case), the blocked
    /// places, folders that contain them (D:\*, C:\Users\*, wildcards like D:\Z*), short 8.3 names, the home network, and
    /// changes to this PC's accounts, permissions, firewall, services, tasks, registry or AI Monitor itself.</summary>
    public static string? BlockedWhy(string permission, string pattern, WsContext cx)
    {
        var text = pattern.Trim();
        if (text.Length == 0) return null;
        // opencode.jsonc's own denies, without its case-sensitivity
        var denyKey = permission is "bash" or "edit" or "read" or "external_directory" ? permission : "bash";
        if (cx.BaseDenies.TryGetValue(denyKey, out var denies))
            foreach (var d in denies)
                if (WildcardMatch(d, text)) return $"a private place on the workspace's block list ({d.Trim('*')})";
        var slashed = text.Replace('/', '\\');
        foreach (var b in cx.BlockedPlaces)
            if (slashed.Contains(b, StringComparison.OrdinalIgnoreCase)) return $"{b} is off limits";
        foreach (var bp in Profile.S.WorkspaceBlockedPatterns ?? new List<string>())        // the user's own private patterns (Settings)
            if (bp.Trim().Length > 0 && WildcardMatch(bp.Trim(), text)) return $"a private place on your block list ({bp.Trim().Trim('*')})";
        if (LanRx.Match(text) is { Success: true } lan) return $"{lan.Value} is on the home network, which the workspace never reaches";
        if (permission == "bash" && SystemRx.Match(text) is { Success: true } sys)
            return $"\"{sys.Value.Trim()}\" changes this PC's accounts, permissions, firewall, services, scheduled tasks, registry or Tired's AI Monitor's own rules";
        // paths: a folder that holds a blocked place (D:\*, D:\Z*, C:\Users\*), or a short name that may hide one
        foreach (var raw in PathsIn(permission, text))
        {
            var p = raw;
            var wild = p.IndexOfAny(new[] { '*', '?' });
            var probe = wild >= 0 ? p[..wild] : p;
            if (wild >= 0) probe = probe.Contains('\\') ? probe[..(probe.LastIndexOf('\\') + 1)] : "";   // the folder the wildcard searches
            var full = Full(probe.Length > 0 ? probe : ".", cx.ProjectDir);
            if (full == null) continue;
            if (ShortNameRx.IsMatch(p) && !IsInside(full, cx.ProjectDir))
                return $"{raw} uses a short (8.3) name, which can hide a blocked folder";
            var whole = Regex.IsMatch(full, @"^[A-Za-z]:\\?$");
            if (wild >= 0 || permission == "external_directory")
            {
                if (whole) return $"{raw} covers the whole {full[..2]} drive, which holds blocked folders";
                foreach (var b in cx.BlockedPlaces)
                    if (IsInside(b, full) || b.Equals(full, StringComparison.OrdinalIgnoreCase))
                        return $"{raw} covers {full}, which holds {b} (off limits)";
            }
            foreach (var b in cx.BlockedPlaces)
                if (IsInside(full, b) || full.Equals(b, StringComparison.OrdinalIgnoreCase)) return $"{b} is off limits";
        }
        return null;
    }

    /// <summary>Auto: one shell command that came to AI Monitor (it matched one of the AutoAsk rules, or a rule in opencode.jsonc
    /// that asks: git push, npm publish…).</summary>
    static WsDecision DecideCommand(string cmd, WsContext cx)
    {
        var toks = Tokens(cmd);
        var head = toks.Count > 0 ? toks[0] : "";
        if (AdminRx.IsMatch(cmd))
            return WsDecision.Card("This asks for administrator rights. The Workspace account can't get them, so it will fail even if you allow it: run it yourself if it's really needed.", "admin");
        if (TextCodeRx.IsMatch(cmd))
            return WsDecision.Card("This runs code made from text (Invoke-Expression / iex), which is how scripts straight from the internet are usually run.", "textcode");
        // a file it downloaded: reading, listing, moving or deleting it is fine; running it asks
        var hit = cx.Downloaded.FirstOrDefault(n => n.Length > 0 && Regex.IsMatch(cmd, @"(^|[\s\\/'""=,(])" + Regex.Escape(n) + @"($|[\s\\/'"",;)|])", RegexOptions.IgnoreCase));
        if (hit != null && !DeleteHeadRx.IsMatch(head) && !DownloadHeadRx.IsMatch(head)
            && !Regex.IsMatch(head, @"^(get-content|gc|type|cat|get-item|gi|get-childitem|gci|dir|ls|test-path|get-filehash|select-string|sls|findstr|expand-archive|move-item|mv|move|copy-item|cp|copy|rename-item|ren|tar|tar\.exe)$", RegexOptions.IgnoreCase))
            return WsDecision.Card($"This runs or opens {hit}, which the AI downloaded from the internet in this chat. Code it wrote itself runs without asking.", "downloaded");
        if (head.Equals("git", StringComparison.OrdinalIgnoreCase) && toks.Count > 1 && toks[1].Equals("clean", StringComparison.OrdinalIgnoreCase))
            return WsDecision.Card("git clean removes every file git doesn't track (everything new since the last commit).", "delete");
        if (DeleteHeadRx.IsMatch(head)) return DecideDelete(toks, cx);
        if (Regex.IsMatch(cmd, @"rmtree|Directory\]::Delete|File\]::Delete|Remove-Item", RegexOptions.IgnoreCase))
            return WsDecision.Card("This deletes files from inside a script or a pipeline, so Tired's AI Monitor can't count what goes.", "delete");
        if (DownloadHeadRx.IsMatch(head) || Regex.IsMatch(cmd, @"Download(File|Data)|Invoke-WebRequest|Invoke-RestMethod", RegexOptions.IgnoreCase))
            return WsDecision.Allow("a download from the internet (anything it saves asks before it's run)", "download");
        if (Regex.IsMatch(cmd, @"^\s*(git\s+(push|pull|fetch|clone|remote|config\s+--global)|npm\s+(publish|login)|dotnet\s+nuget\s+push)\b", RegexOptions.IgnoreCase))
            return WsDecision.Card("This sends to or fetches from the internet outside a package install (git push/pull/clone, publishing a package): the workspace rules always ask for these.", "publish");
        return WsDecision.Allow("inside the workspace's walls");
    }

    /// <summary>A delete: fine for single files or small sets inside this chat's project; asks for the whole project, anything
    /// outside it, more than 20 files at once, or anything AI Monitor can't count. Build output (bin, obj, node_modules…) isn't counted.</summary>
    static WsDecision DecideDelete(List<string> toks, WsContext cx)
    {
        var recurse = false; var targets = new List<string>();
        for (int i = 1; i < toks.Count; i++)
        {
            var t = toks[i];
            if (Regex.IsMatch(t, @"^-(r|rf|fr|R|Recurse|Force|f|Confirm(:\$\w+)?|WhatIf|Verbose|ErrorAction|EA)$", RegexOptions.IgnoreCase)
                || Regex.IsMatch(t, @"^/[sqfSQFaA](:\S*)?$"))
            {
                if (Regex.IsMatch(t, @"^(-r|-rf|-fr|-R|-Recurse|/s)$", RegexOptions.IgnoreCase)) recurse = true;
                if (Regex.IsMatch(t, @"^-(ErrorAction|EA)$", RegexOptions.IgnoreCase)) i++;      // its value
                continue;
            }
            if (Regex.IsMatch(t, @"^-(Path|LiteralPath)$", RegexOptions.IgnoreCase)) continue;
            if (t.StartsWith('-')) return WsDecision.Card($"Tired's AI Monitor can't tell what \"{t}\" makes this delete.", "delete");
            if (t is "|" or ">" or "2>&1" || t.StartsWith("2>") || t.StartsWith(">")) break;
            foreach (var part in t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) targets.Add(part);
        }
        if (targets.Count == 0) return WsDecision.Card("Tired's AI Monitor can't tell what this deletes.", "delete");
        var count = 0;
        foreach (var raw in targets)
        {
            var t = raw.Trim('\'', '"');
            if (Regex.IsMatch(t, @"[$%`{}()\[\]]")) return WsDecision.Card($"\"{raw}\" is worked out when it runs, so Tired's AI Monitor can't count what it deletes.", "delete");
            var full = Full(t, cx.ProjectDir);
            if (full == null) return WsDecision.Card($"Tired's AI Monitor can't tell where \"{raw}\" is.", "delete");
            var wild = t.IndexOfAny(new[] { '*', '?' }) >= 0;
            var dir = wild ? Path.GetDirectoryName(full) ?? "" : full;
            if (IsInside(cx.ProjectDir, full) || full.Equals(cx.ProjectDir, StringComparison.OrdinalIgnoreCase)
                || wild && dir.Equals(cx.ProjectDir, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(full) is "*" or "*.*")
                return WsDecision.Card($"This deletes the whole project folder ({cx.ProjectDir}){(wild ? ": everything in it" : "")}.", "delete-project");
            if (!IsInside(wild ? dir + "\\x" : full, cx.ProjectDir))
                return WsDecision.Card($"This deletes {full}, outside this chat's project ({cx.ProjectDir}).", "delete");
            IEnumerable<string> items;
            if (wild)
            {
                if (!Directory.Exists(dir)) continue;
                try { items = Directory.EnumerateFileSystemEntries(dir, Path.GetFileName(full)).ToList(); } catch { return WsDecision.Card($"Tired's AI Monitor can't list {dir}.", "delete"); }
            }
            else items = new[] { full };
            foreach (var it in items)
            {
                if (Directory.Exists(it))
                {
                    if (IsBuildDir(it, cx.ProjectDir)) continue;
                    count += CountFiles(it, MaxAutoDeleteFiles + 1 - count);
                    _ = recurse;
                }
                else if (File.Exists(it)) { if (!IsBuildDir(Path.GetDirectoryName(it)!, cx.ProjectDir)) count++; }
                else if (wild) { }
                else count++;                       // not there (yet, or in another current folder): at most one item
                if (count > MaxAutoDeleteFiles)
                    return WsDecision.Card($"This deletes more than {MaxAutoDeleteFiles} files at once (build output not counted).", "delete-many");
            }
        }
        return WsDecision.Allow($"deletes {count} file{(count == 1 ? "" : "s")} inside the project", "delete");
    }

    static bool IsBuildDir(string dir, string project)
    {
        for (var d = dir; d != null && IsInside(d, project); d = Path.GetDirectoryName(d))
            if (BuildDirs.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Files under a folder (build output and links to elsewhere not followed), counting up to max.</summary>
    static int CountFiles(string dir, int max)
    {
        var n = 0;
        var stack = new Stack<string>(); stack.Push(dir);
        while (stack.Count > 0 && n < max)
        {
            var d = stack.Pop();
            try
            {
                foreach (var e in new DirectoryInfo(d).EnumerateFileSystemInfos())
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) { n++; continue; }
                    if (e is DirectoryInfo sub) { if (!BuildDirs.Contains(sub.Name, StringComparer.OrdinalIgnoreCase)) stack.Push(sub.FullName); }
                    else n++;
                    if (n >= max) break;
                }
            }
            catch { n = max; }
        }
        return n;
    }

    /// <summary>A download: the file names it saves (so running them later asks), and its addresses.</summary>
    public static (List<string> saves, List<string> urls) DownloadTargets(string cmd)
    {
        var urls = UrlRx.Matches(cmd).Select(m => m.Value).ToList();
        var toks = Tokens(cmd);
        var saves = new List<string>();
        for (int i = 1; i < toks.Count; i++)
        {
            var t = toks[i];
            if (Regex.IsMatch(t, @"^(-OutFile|-o|--output|-Destination|-DestinationPath|-OutputPath|>|>>)$", RegexOptions.IgnoreCase) && i + 1 < toks.Count) saves.Add(toks[++i]);
            else if (Regex.IsMatch(t, @"^(-OutFile|-Destination|-DestinationPath)[:=](.+)$", RegexOptions.IgnoreCase)) saves.Add(t[(t.IndexOfAny(new[] { ':', '=' }) + 1)..]);
            else if (Regex.IsMatch(t, @"^(-O|--remote-name|-[a-zA-Z]*O)$") && urls.Count > 0) saves.Add(urls[0].Split('?')[0].TrimEnd('/').Split('/')[^1]);
        }
        // certutil -urlcache -f URL file ; bitsadmin /transfer name URL file
        if (Regex.IsMatch(toks.FirstOrDefault() ?? "", "^(certutil|certutil.exe|bitsadmin)$", RegexOptions.IgnoreCase) && toks.Count > 2 && !UrlRx.IsMatch(toks[^1])) saves.Add(toks[^1]);
        if (Regex.IsMatch(toks.FirstOrDefault() ?? "", "^(wget|wget.exe)$", RegexOptions.IgnoreCase) && saves.Count == 0 && urls.Count > 0) saves.Add(urls[0].Split('?')[0].TrimEnd('/').Split('/')[^1]);
        var names = saves.Select(s => s.Trim('\'', '"')).Where(s => s.Length > 0)
                         .Select(s => Path.GetFileName(s.TrimEnd('\\', '/'))).Where(s => s.Length > 0).ToList();
        return (names, urls);
    }

    /// <summary>A command that moves, renames or unpacks a file it downloaded: the new name is downloaded too.</summary>
    public static List<string> Renamed(string cmd, IReadOnlyCollection<string> downloaded)
    {
        var toks = Tokens(cmd);
        var l = new List<string>();
        if (toks.Count < 2) return l;
        var head = toks[0].ToLowerInvariant();
        bool Mentions(string s) => downloaded.Any(n => s.Trim('\'', '"').EndsWith(n, StringComparison.OrdinalIgnoreCase));
        if (head is "move-item" or "mv" or "move" or "copy-item" or "cp" or "copy" or "rename-item" or "ren" && toks.Skip(1).Any(Mentions))
        {
            var dest = toks.Skip(1).Where(t => !t.StartsWith('-')).LastOrDefault();
            var named = toks.SkipWhile(t => !Regex.IsMatch(t, @"^-(Destination|NewName)$", RegexOptions.IgnoreCase)).Skip(1).FirstOrDefault();
            if ((named ?? dest) is { } d && !Mentions(d)) l.Add(Path.GetFileName(d.Trim('\'', '"').TrimEnd('\\', '/')));
        }
        if (head is "expand-archive" or "tar" or "tar.exe" or "7z" or "unzip" && toks.Skip(1).Any(Mentions))
        {
            var dest = toks.SkipWhile(t => !Regex.IsMatch(t, @"^(-DestinationPath|-C|-o.*)$", RegexOptions.IgnoreCase)).Skip(1).FirstOrDefault();
            var arch = toks.Skip(1).First(Mentions).Trim('\'', '"');
            l.Add(dest != null ? Path.GetFileName(dest.Trim('\'', '"').TrimEnd('\\', '/')) : Path.GetFileNameWithoutExtension(arch));
        }
        return l.Where(x => x.Length > 1).ToList();
    }

    // ---------------- helpers ----------------

    /// <summary>Plain variables a command sets to fixed text ($root = "C:\work\x"), so a later "$root\notes" can be checked.</summary>
    public static Dictionary<string, string> VarsIn(IEnumerable<string> commands)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in commands)
            foreach (Match m in Regex.Matches(c, @"\$(\w+)\s*=\s*(?:""([^""$`]*)""|'([^']*)')\s*(;|$|\r|\n)"))
                d[m.Groups[1].Value] = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
        return d;
    }

    /// <summary>Put known variables (and $PWD = the project) into a command before it's checked.</summary>
    static string FillVars(string cmd, WsContext cx)
    {
        var vars = new Dictionary<string, string>(cx.Vars, StringComparer.OrdinalIgnoreCase) { ["PWD"] = cx.ProjectDir };
        return Regex.Replace(cmd, @"\$\{?(\w+)\}?(?!\s*=)(?!:)", m => vars.TryGetValue(m.Groups[1].Value, out var v) && !Regex.IsMatch(m.Groups[1].Value, "^(env|true|false|null)$", RegexOptions.IgnoreCase) ? v : m.Value);
    }

    /// <summary>opencode's "permission requested: bash (a, b, c)" back into its commands. A piece that doesn't start like a
    /// command ("b.txt -Destination c" from "Move-Item a.txt, b.txt …") belongs to the one before it.</summary>
    public static List<string> SplitCommands(string summary)
    {
        var l = new List<string>();
        foreach (var piece in summary.Split(", "))
        {
            var first = piece.TrimStart().Split(' ')[0];
            var looksLikeCommand = Regex.IsMatch(first, @"^(\$|\.\\|\./|&|\[|\d+\.\.)")
                                   || Regex.IsMatch(first, @"^[A-Za-z][\w-]*(\.(exe|cmd|bat|ps1|com))?$", RegexOptions.IgnoreCase);
            if (looksLikeCommand || l.Count == 0) l.Add(piece.Trim());
            else l[^1] += ", " + piece;
        }
        return l.Where(x => x.Length > 0).ToList();
    }

    /// <summary>Path-like words: whole external_directory patterns, or the arguments of a command that look like paths.</summary>
    static IEnumerable<string> PathsIn(string permission, string text)
    {
        if (permission is "external_directory" or "read" or "edit") { yield return text; yield break; }
        foreach (var t in Tokens(text))
        {
            var s = t.Trim('\'', '"', ',', ';', '(', ')');
            if (Regex.IsMatch(s, @"^[A-Za-z]:([\\/]|$)") || s.StartsWith(@"\\") || s.StartsWith("..") || (s.Contains('\\') || s.Contains('/')) && !s.Contains("://"))
                yield return s.Replace('/', '\\');
        }
    }

    public static List<string> Tokens(string cmd)
    {
        var l = new List<string>();
        foreach (Match m in Regex.Matches(cmd, @"""([^""]*)""|'([^']*)'|(\S+)"))
            l.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
        return l;
    }

    static string? Full(string path, string baseDir)
    {
        try
        {
            path = path.Trim().Trim('\'', '"').Replace('/', '\\');
            if (path.StartsWith("~")) return null;
            if (path.Length == 0) return null;
            var f = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDir, path));
            if (Regex.IsMatch(f, @"^[A-Za-z]:\\$")) return f;
            return f.TrimEnd('\\');
        }
        catch { return null; }
    }

    /// <summary>Is path strictly inside dir?</summary>
    public static bool IsInside(string path, string dir)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(dir)) return false;
        var d = dir.TrimEnd('\\') + "\\";
        return path.TrimEnd('\\').Length + 1 > d.Length && (path.TrimEnd('\\') + "\\").StartsWith(d, StringComparison.OrdinalIgnoreCase) && !path.TrimEnd('\\').Equals(dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>opencode-style wildcard (* = anything, ? = one character), ignoring case; a trailing " *" is optional.</summary>
    public static bool WildcardMatch(string pattern, string text)
    {
        var rx = "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
        if (pattern.EndsWith(" *")) rx = "^" + Regex.Escape(pattern[..^2]).Replace(@"\*", ".*").Replace(@"\?", ".") + "( .*)?$";
        return Regex.IsMatch(text, rx, RegexOptions.IgnoreCase | RegexOptions.Singleline);
    }
}
