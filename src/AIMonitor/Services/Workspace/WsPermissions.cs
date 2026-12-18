using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIMonitor.Services.Workspace;

/// <summary>One thing the workspace rules said needs the user's OK ("ask"), as opencode logged it. In Auto, Reason and Kind
/// say why AI Monitor still asks.</summary>
public sealed record WsAsk(string Permission, List<string> Patterns)
{
    public string? Reason { get; init; }
    public string Kind { get; init; } = "";
    public string Key => Permission + "\u0001" + string.Join("\u0001", Patterns);
    /// <summary>"Run a command", "Delete the whole project folder", …</summary>
    public string Title => Kind switch
    {
        "delete-project" => "Delete the whole project folder",
        "delete-many" => "Delete a lot of files at once",
        "delete" => "Delete files",
        "downloaded" => "Run something it downloaded",
        "textcode" => "Run code made from text",
        "admin" => "Use administrator rights",
        "outside" => "Use a folder outside the workspace",
        "publish" => "Send to or fetch from the internet",
        _ => Permission switch
        {
            "bash" => "Run a command",
            "external_directory" => "Use a folder outside this chat's project",
            "edit" => "Change a file",
            "read" => "Read a file",
            "webfetch" or "websearch" => "Use opencode's own web access",
            "doom_loop" => "Keep repeating the same step",
            _ => "Use the tool \"" + Permission + "\"",
        },
    };
}

/// <summary>A rule the user gave from a card: this exact request, allowed for one run or for the rest of the chat.</summary>
public sealed record WsGrant(string Permission, string Pattern);

/// <summary>Builds the extra opencode config for one chat run (passed as OPENCODE_CONFIG_CONTENT, which opencode loads after
/// the workspace's own config, opencode.jsonc). It can only add rules on top of opencode.jsonc, and in opencode the LAST
/// matching rule wins, so the order is:
///  1. the mode's own rules (Auto: run everything, but send deletes, downloads, iex and admin to AI Monitor to decide;
///     Read-only: refuse every change and every command that isn't a pure look),
///  2. a few read-only commands that never need asking (Get-Location, pwd),
///  3. the user's grants from the cards, and AI Monitor's one-run "allow" decisions in Auto (the exact pattern opencode asked about),
///  4. Auto and Read-only: what's refused for good (this PC's accounts, firewall, services, AI Monitor itself, the home network),
///  5. every "deny" rule of opencode.jsonc again,
/// so no grant can ever undo a hard deny. Every key added is new (one "*" doubled when needed: ".*.*" matches what ".*" does),
/// because a key opencode.jsonc already has keeps its old place in the order.</summary>
public static class WsPermissions
{
    /// <summary>Read-only commands that never need asking (no path arguments, so nothing outside the workspace).
    /// Path-taking ones like dir, Get-ChildItem, type and Get-Content are already allowed by opencode.jsonc, with paths outside
    /// the workspace folder still asking (external_directory) and Windows' walls around the account underneath.</summary>
    public static readonly string[] SafeReads = { "Get-Location", "gl", "pwd", "Get-Date", "whoami", "hostname", "Get-ChildItem", "gci", "dir", "ls" };

    /// <summary>cmd's limit for one environment variable line is 8191 characters; this leaves room for the name.</summary>
    public const int MaxLength = 7800;

    public static string Build(string configPath, IEnumerable<WsGrant> grants, string? webBridgeUrl, WsMode mode = WsMode.Ask,
                               IEnumerable<string>? downloaded = null, string? accountProfile = null)
    {
        var baseRules = Rules(configPath);
        var perm = new JsonObject
        {
            // the web goes through AI Monitor (same search, home-network block and link rules as the chat), never opencode's own
            ["webfetch"] = "deny",
            ["websearch"] = "deny",
        };
        // (no top-level "*": "allow" in Auto: tested 14 Dec, it outranked the bash asks and external_directory, so a whole-project
        //  delete and D:\Z* ran with no check. Other tools that ask come to AI Monitor's check instead.)
        if (webBridgeUrl != null) perm["aimonitor_*"] = "allow";

        var blocks = new Dictionary<string, JsonObject>();
        JsonObject Block(string p) => blocks.TryGetValue(p, out var b) ? b : blocks[p] = new JsonObject();
        // a key that neither opencode.jsonc's block nor ours has yet, meaning the same as the pattern
        void Add(string p, string pattern, string action)
        {
            var b = Block(p);
            var used = baseRules.TryGetValue(p, out var br) ? br.Select(r => r.key).ToHashSet(StringComparer.Ordinal) : new HashSet<string>();
            var key = pattern;
            while (used.Contains(key) || b.ContainsKey(key))
            {
                if (!key.Contains('*')) { b.Remove(key); break; }       // an exact command: same meaning only as itself; move it to the end
                key = key[..key.IndexOf('*')] + "*" + key[key.IndexOf('*')..];
            }
            b.Remove(key); b[key] = action;
        }

        // 1. the mode's own rules
        if (mode == WsMode.Auto)
        {
            foreach (var a in WsPolicy.AutoAllow) Add("bash", a, "allow");
            foreach (var a in WsPolicy.AutoAskPaths) Add("bash", a, "ask");
            foreach (var a in WsPolicy.AutoAllowPaths) Add("bash", a, "allow");
            if (accountProfile is { Length: > 3 })
            {
                var ap = accountProfile.TrimEnd('\\');
                foreach (var v in WsPolicy.Spellings("*" + ap + "\\*")) Add("bash", v, "allow");
                foreach (var v in new[] { ap + "\\*", ap.Replace('\\', '/') + "/*" }.SelectMany(WsPolicy.Spellings)) Add("external_directory", v, "allow");
            }
            foreach (var a in WsPolicy.AutoAsk) Add("bash", a, "ask");
            foreach (var a in WsPolicy.AutoLocalAllow) Add("bash", a, "allow");
            foreach (var n in downloaded ?? Enumerable.Empty<string>())
                if (n.Length > 1 && !n.Contains('"')) foreach (var s in WsPolicy.Spellings("*" + n + "*")) Add("bash", s, "ask");
        }
        if (mode == WsMode.ReadOnly)
        {
            Add("edit", "*", "deny");                                     // a new key after opencode.jsonc's allows: every write, edit and patch
            Add("bash", "*", "deny");                                     // the same for the shell: after all of opencode.jsonc's allows
            foreach (var a in WsPolicy.ReadOnlyAllow) Add("bash", a, "allow");
            foreach (var a in WsPolicy.ReadOnlyDeny) Add("bash", a, "deny");
        }

        // 2. looks that never ask
        foreach (var r in SafeReads) Add("bash", r, "allow");

        // 3. grants (never in Read-only)
        if (mode != WsMode.ReadOnly)
            foreach (var g in grants)
            {
                if (g.Permission is "webfetch" or "websearch") continue;     // stays off: the web is AI Monitor's tools
                Add(g.Permission, g.Pattern, "allow");                        // the exact pattern opencode asked about, after the asks above
            }

        // 4. refused for good
        if (mode != WsMode.Ask)
            foreach (var d in WsPolicy.AutoDeny) foreach (var v in WsPolicy.Spellings(d)) Add("bash", v, "deny");

        // 5. opencode.jsonc's hard denies again, last
        foreach (var (p, rules) in baseRules)
        {
            if (!blocks.ContainsKey(p)) continue;
            foreach (var (k, act) in rules) if (act == "deny") Add(p, k, "deny");
        }
        foreach (var (p, b) in blocks) perm[p] = b;

        var root = new JsonObject { ["permission"] = perm };
        if (webBridgeUrl != null)
            root["mcp"] = new JsonObject
            {
                ["aimonitor"] = new JsonObject { ["type"] = "remote", ["url"] = webBridgeUrl, ["enabled"] = true, ["oauth"] = false, ["timeout"] = 120000 },
            };
        var json = root.ToJsonString();  // one line: the runner reads it with for /f into one environment variable
        if (json.Length > MaxLength) throw new InvalidOperationException($"The workspace rules for this run are {json.Length} characters; cmd passes at most {MaxLength} safely, so opencode would not get them.");
        return json;
    }

    /// <summary>Every "deny" pattern in opencode.jsonc's permission blocks.</summary>
    public static Dictionary<string, List<string>> Denies(string configPath) =>
        Rules(configPath).ToDictionary(kv => kv.Key, kv => kv.Value.Where(r => r.action == "deny").Select(r => r.key).ToList());

    /// <summary>opencode.jsonc's permission blocks, in order: (pattern, action).</summary>
    public static Dictionary<string, List<(string key, string action)>> Rules(string configPath)
    {
        var d = new Dictionary<string, List<(string, string)>>();
        var cfg = JsonNode.Parse(File.ReadAllText(configPath), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        if (cfg?["permission"] is not JsonObject perms) return d;
        foreach (var (p, v) in perms)
            if (v is JsonObject rules)
                d[p] = rules.Select(r => (r.Key, r.Value?.ToString() ?? "")).ToList();
        return d;
    }
}
