using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIMonitor.Services.Workspace;

/// <summary>Where the workspace lives and how it's run. Everything comes from settings; nothing is assumed.</summary>
public sealed class WsSetup
{
    public string Root = "", Runner = "", Config = "", Account = "", CredFile = "";

    public static WsSetup FromSettings()
    {
        var s = Profile.S;
        string Or(string v, string d) => string.IsNullOrWhiteSpace(v) ? d : Environment.ExpandEnvironmentVariables(v.Trim());
        return new WsSetup
        {
            // nothing is assumed: each part comes from Settings (empty = not set up, and the WORKSPACE pill stays hidden)
            Root = s.WorkspaceRoot.Trim().Length > 0 ? Path.GetFullPath(Or(s.WorkspaceRoot, "")).TrimEnd('\\') : "",
            Runner = Or(s.WorkspaceRunner, ""),
            Config = Or(s.WorkspaceConfig, ""),
            Account = Or(s.WorkspaceAccount, ""),
            CredFile = Or(s.WorkspaceCredFile, ""),
        };
    }

    /// <summary>Null when everything is there; else what's missing (the WORKSPACE pill stays hidden).</summary>
    public string? Missing()
    {
        if (Root.Length == 0 || Runner.Length == 0 || Config.Length == 0 || Account.Length == 0 || CredFile.Length == 0)
            return "the workspace setup (folder, runner, opencode config, account and its password file in Settings)";
        if (!Directory.Exists(Root)) return $"the workspace folder {Root}";
        if (!File.Exists(Runner)) return $"the workspace runner {Runner}";
        if (!File.Exists(Config)) return $"the opencode config {Config}";
        if (CredStore.IsRef(CredFile) ? !CredStore.Exists(CredStore.Target(CredFile)) : !File.Exists(CredFile)) return $"the {Account} password ({CredFile})";
        if (!Regex.IsMatch(Account, @"^[A-Za-z0-9_.-]{1,20}$")) return "a valid account name";
        return null;
    }

    /// <summary>Is this folder inside the workspace (after resolving "..")? Folder names with characters the runner's
    /// command line can't carry safely are refused too.</summary>
    public bool Inside(string path)
    {
        try
        {
            var full = Path.GetFullPath(path).TrimEnd('\\');
            return full.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase) && SafeChars.IsMatch(full) && !full.Contains("..");
        }
        catch { return false; }
    }
    static readonly Regex SafeChars = new(@"^[A-Za-z]:\\[A-Za-z0-9 _.\-\\()]+$");

    /// <summary>The persona names opencode knows as agents (from its config).</summary>
    public HashSet<string> Agents()
    {
        try
        {
            var cfg = JsonNode.Parse(File.ReadAllText(Config), null, new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
            if (cfg?["agent"] is JsonObject a) return a.Select(kv => kv.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        try
        {
            var text = File.ReadAllText(Config);
            var m = Regex.Match(text, "\"agent\"\\s*:\\s*\\{(.*?)\\n\\s*\\}", RegexOptions.Singleline);
            return Regex.Matches(m.Groups[1].Value, "^\\s*\"([A-Za-z0-9_-]+)\"\\s*:\\s*\\{", RegexOptions.Multiline).Select(x => x.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch { return new(); }
    }

    /// <summary>Does opencode's config list this model (under its "local" provider)?</summary>
    public bool HasModel(string model)
    {
        try { return File.ReadAllText(Config).Contains("\"" + model + "\"", StringComparison.Ordinal); } catch { return false; }
    }
}

/// <summary>One thing the AI did in a workspace turn, as shown in the chat.</summary>
public sealed class WsStep
{
    public string Tool = "", Line = "", Output = "", Path = "";
    public string Command = "";        // bash: the whole command as the AI wrote it
    public bool Failed;
    public double Seconds;
}

public sealed class WsTurn
{
    public string? SessionId;
    public string Text = "";
    public readonly List<WsStep> Steps = new();
    public readonly List<string> Refused = new();        // permissions opencode's rules say need the user's OK: refused automatically
    public readonly List<WsAsk> Asks = new();            // the same, with the exact patterns opencode asked about (for the cards)
    public readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);   // files it wrote or edited (full paths)
    public int ToolsUsed;                                // completed write/edit/bash calls
    public int ExitCode;
    public string? Error;
    public bool Stopped;
    public int InTokens, OutTokens;
    public double Seconds;
}

/// <summary>Runs one chat turn in the workspace: opencode's agent with the same persona and model, started as the
/// restricted account through the read-only runner. The message goes in on standard input; opencode's JSON events (tool calls,
/// text) come back on standard output, and its log (on standard error) says live which tool is about to run.
/// No server port is opened, and anything opencode's rules mark "ask" is refused (there is nobody to ask).</summary>
public static class WorkspaceRunner
{
    static readonly Regex Evaluated = new(@"message=evaluated permission=(\w+) pattern=(""(?:[^""\\]|\\.)*""|\S+).*?action\.action=(\w+)");
    static readonly Regex Rejected = new(@"permission requested: (\w+) \((.*)\); auto-rejecting");
    /// <summary>Tests only: opencode's permission log lines, as they come.</summary>
    public static Action<string>? PermissionLog;

    public static async Task<WsTurn> RunAsync(WsSetup ws, string projectDir, string agent, string model, string? session, string message,
                                              string? runConfig, AiAccount.JobSet chat, Action<string?> live, Action<WsStep> done, CancellationToken ct)
    {
        if (!ws.Inside(projectDir)) throw new InvalidOperationException($"The project folder must be inside {ws.Root}.");
        if (!Regex.IsMatch(agent, "^[A-Za-z0-9_-]+$") || !Regex.IsMatch(model, @"^[\w./:-]+$") || (session != null && !Regex.IsMatch(session, "^ses_[A-Za-z0-9]+$")))
            throw new InvalidOperationException("Bad agent, model or session name.");
        var turn = new WsTurn { SessionId = session };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var turnJob = chat.New("turn");          // Stop ends this turn's programs; the chat ending ends them all
        // cmd /d: no AutoRun; the runner checks the folder again on the account's side
        // this run's extra rules (grants, web tools) go in a one-line file next to the runner, read-only to the account
        string? cfgName = null, cfgPath = null;
        if (runConfig != null)
        {
            cfgName = "chat-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant() + ".json";
            var dir = Path.Combine(Path.GetDirectoryName(ws.Runner)!, "chat-run");
            Directory.CreateDirectory(dir);
            cfgPath = Path.Combine(dir, cfgName);
            File.WriteAllText(cfgPath, runConfig.ReplaceLineEndings(" "));
        }
        using var _cfg = new Cleanup(() => { if (cfgPath != null) try { File.Delete(cfgPath); } catch { } });
        var cmd = $"\"{Environment.SystemDirectory}\\cmd.exe\" /d /s /c \"\"{ws.Runner}\" \"{projectDir}\" {agent} local/{model} {session ?? "-"}{(cfgName != null ? " " + cfgName : "")}\"";
        using var p = AiAccount.Start(ws.Account, ws.CredFile, cmd, ws.Root, redirect: true, minimized: true, turnJob);
        await p.StdIn!.WriteAsync(message);
        p.StdIn.Close();
        using var reg = ct.Register(() => { turn.Stopped = true; turnJob.Kill(); });

        var asking = new List<(string perm, string pat)>();
        var errTask = Task.Run(async () =>
        {
            string? l;
            while ((l = await p.StdErr!.ReadLineAsync()) != null)
            {
                if (PermissionLog != null && l.Contains("permission", StringComparison.OrdinalIgnoreCase)) PermissionLog(l.Length > 1500 ? l[..1500] + "…" : l);
                var m = Evaluated.Match(l);
                if (m.Success && m.Groups[3].Value == "allow")
                {
                    var pat = Unquote(m.Groups[2].Value);
                    var what = m.Groups[1].Value switch
                    {
                        "bash" => $"Running {Short(pat, 90)}…",
                        "edit" => $"Writing {Rel(projectDir, pat)}…",
                        "read" => $"Reading {Rel(projectDir, pat)}…",
                        "glob" or "grep" or "list" => "Looking through the files…",
                        _ => null,
                    };
                    if (what != null) live(what);
                }
                if (m.Success && m.Groups[3].Value == "ask")
                    lock (asking) asking.Add((m.Groups[1].Value, Unquote(m.Groups[2].Value)));
                var r = Rejected.Match(l);
                if (r.Success)
                {
                    var why = $"{r.Groups[1].Value}: {Short(r.Groups[2].Value, 140)}";
                    lock (turn.Refused) turn.Refused.Add(why);      // the tool's own error event shows it in the chat
                    // the exact patterns come from the "evaluated ... action=ask" lines just before it
                    List<string> pats;
                    lock (asking) { pats = asking.Where(a => a.perm == r.Groups[1].Value).Select(a => a.pat).Distinct().ToList(); asking.Clear(); }
                    // opencode 1.19.6 logs no per-pattern lines at its default level: its summary joins the commands with ", "
                    if (pats.Count == 0) pats = r.Groups[1].Value == "bash" ? WsPolicy.SplitCommands(r.Groups[2].Value) : new() { r.Groups[2].Value };
                    lock (turn.Asks) turn.Asks.Add(new WsAsk(r.Groups[1].Value, pats));
                }
            }
        });

        string? line;
        while ((line = await p.StdOut!.ReadLineAsync()) != null)
        {
            JsonObject? e;
            try { e = JsonNode.Parse(line) as JsonObject; } catch { continue; }
            if (e == null) continue;
            turn.SessionId ??= e["sessionID"]?.ToString();
            var part = e["part"] as JsonObject;
            switch (e["type"]?.ToString())
            {
                case "step_start": live("Thinking…"); break;
                case "text":
                    var t = part?["text"]?.ToString() ?? "";
                    if (t.Trim().Length > 0) turn.Text = turn.Text.Length == 0 ? t.Trim() : turn.Text + "\n\n" + t.Trim();
                    break;
                case "step_finish":
                    if (part?["tokens"] is JsonObject tk) { turn.InTokens += (int?)tk["input"] ?? 0; turn.OutTokens += (int?)tk["output"] ?? 0; }
                    break;
                case "tool_use":
                    if (part == null) break;
                    var step = ToStep(projectDir, part, turn);
                    if (step != null) { live(null); done(step); lock (turn.Steps) turn.Steps.Add(step); }
                    break;
                case "error":
                    turn.Error = e["error"]?["data"]?["message"]?.ToString() ?? e["error"]?["message"]?.ToString() ?? e["error"]?.ToString() ?? "opencode reported an error";
                    break;
            }
        }
        turn.ExitCode = await p.Exited;
        try { await errTask.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        live(null);
        if (turn.ExitCode != 0 && !turn.Stopped && turn.Error == null && turn.Text.Length == 0)
            turn.Error = $"opencode stopped with code {turn.ExitCode}.";
        turn.Seconds = sw.Elapsed.TotalSeconds;
        return turn;
    }

    static WsStep? ToStep(string projectDir, JsonObject part, WsTurn turn)
    {
        var tool = part["tool"]?.ToString() ?? "";
        var st = part["state"] as JsonObject;
        var status = st?["status"]?.ToString() ?? "";
        var input = st?["input"] as JsonObject;
        var failed = status == "error";
        var err = st?["error"]?.ToString() ?? "";
        var output = st?["output"]?.ToString() ?? "";
        double secs = 0;
        if (st?["time"] is JsonObject tm && (long?)tm["start"] is long a && (long?)tm["end"] is long b) secs = (b - a) / 1000.0;
        var file = input?["filePath"]?.ToString() ?? input?["path"]?.ToString() ?? "";
        var rel = file.Length > 0 ? Rel(projectDir, file) : "";
        var refused = failed && err.Contains("rejected permission", StringComparison.OrdinalIgnoreCase);
        if (refused && tool != "bash" && file.Length > 0) lock (turn.Refused) turn.Refused.Add($"{tool}: {file}");
        var denied = failed && (err.Contains("denied", StringComparison.OrdinalIgnoreCase) || err.Contains("not allowed", StringComparison.OrdinalIgnoreCase) || err.Contains("prevents you", StringComparison.OrdinalIgnoreCase));
        WsStep S(string ok, string? fail = null) => new()
        {
            Tool = tool, Path = file, Seconds = secs, Failed = failed,
            Line = !failed ? ok : refused ? $"✋ {fail ?? ok} — needs your OK" : denied ? $"⛔ {fail ?? ok} — blocked: {Short(err, 200)}" : $"⚠ {fail ?? ok} failed: {Short(err, 200)}",
            Output = refused ? "" : failed ? err : output,     // opencode's "the user rejected…" comes before the user has answered the card
        };
        switch (tool)
        {
            case "write":
                if (!failed && file.Length > 0) { turn.Files.Add(Path.GetFullPath(file)); turn.ToolsUsed++; }
                return S($"📝 Wrote {rel}", $"Writing {rel}");
            case "edit":
            case "multiedit":
            case "patch":
            case "apply_patch":
                if (!failed && file.Length > 0) { turn.Files.Add(Path.GetFullPath(file)); }
                if (!failed) turn.ToolsUsed++;
                return S($"✏ Edited {(rel.Length > 0 ? rel : "files")}", $"Editing {rel}");
            case "bash":
            {
                var c = input?["command"]?.ToString() ?? "";
                var exit = (st?["metadata"] as JsonObject)?["exit"];
                if (!failed) turn.ToolsUsed++;
                if (failed && err.Contains("rejected permission", StringComparison.OrdinalIgnoreCase)) lock (turn.Refused) turn.Refused.Add("bash: " + Short(c, 140));
                var ex = exit != null && exit.ToString() != "0" ? $", exit code {exit}" : "";
                var s = S($"▶ Ran {Short(c, 120)}  ({secs:0.0} s{ex})", $"Running {Short(c, 120)}");
                s.Command = c;
                if (exit != null && exit.ToString() != "0") s.Failed = true;
                return s;
            }
            case "read": return failed ? S("", $"Reading {rel}") : new WsStep { Tool = tool, Path = file, Line = $"📖 Read {rel}", Seconds = secs };
            case "glob": case "grep": case "list": return failed ? S("", "Searching the files") : null;
            case "todowrite": case "todoread": return null;
            case var t when t.StartsWith("aimonitor_"): return failed ? S("", "Tired's AI Monitor web tool") : null;   // AI Monitor shows its own web steps
            case "webfetch": case "websearch": return S("🌐 Web", "Web access");
            default: return S($"🔧 {tool}", tool);
        }
    }

    sealed class Cleanup(Action a) : IDisposable { public void Dispose() => a(); }

    static string Unquote(string s) => s.Length >= 2 && s[0] == '"' ? Regex.Unescape(s[1..^1]) : s;
    static string Short(string s, int n) { s = s.ReplaceLineEndings(" ").Trim(); return s.Length > n ? s[..n] + "…" : s; }
    public static string Rel(string dir, string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            return full.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) ? full[(dir.TrimEnd('\\').Length + 1)..] : full;
        }
        catch { return path; }
    }
}
