using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIMonitor.Services;

/// <summary>What the last update checks found, kept in the profile folder (update-state.json), apart from settings.json so a
/// check never rewrites the user's settings.</summary>
public sealed class UpdateState
{
    public DateTime? LastCheckUtc { get; set; }        // the last attempt (success or not): at most one a day
    public string LastResult { get; set; } = "";        // short plain-English line for Settings › Updates
    public string LatestVersion { get; set; } = "";     // the newest release seen ("" = none yet)
    public string LatestPage { get; set; } = "";        // its GitHub release page
    public string LatestNotes { get; set; } = "";       // the first lines of its release notes
    public string SkipVersion { get; set; } = "";       // "Skip this version"
    public DateTime? RemindAfterUtc { get; set; }       // "Remind me later"
    public bool RepoIsLive { get; set; }                // the repo answered once (About shows the link instead of "coming soon")
    public string RepoChecked { get; set; } = "";       // which repo RepoIsLive was seen for
}

/// <summary>The update check: notify only. At most once a day, when it's on (Settings › Updates), it asks GitHub's public
/// "latest release" API of the repository in settings. Nothing about the user is sent: no ID, no stats, no settings; just a
/// plain GET with a generic User-Agent (GitHub requires one). It never downloads or runs anything: a newer version shows
/// a card with a link to its download page. Every failure (offline, a 404 while the repository isn't public, rate limits)
/// is one line in &lt;data&gt;\logs\update-check.log and nothing on screen.</summary>
public static class UpdateCheck
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);
    public static readonly TimeSpan RemindLater = TimeSpan.FromDays(3);
    public const string DefaultRepo = "tiredsapps/tireds-ai-monitor";
    static readonly Regex RepoRx = new(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$");

    /// <summary>Where the API lives. Only test builds can point it somewhere else (a local stand-in for GitHub).</summary>
    public static string ApiBase { get; set; } = "https://api.github.com/";

    static string StateFile => Path.Combine(Profile.Dir, "update-state.json");
    public static string LogFile => Path.Combine(Paths.Data, "logs", "update-check.log");

    public static UpdateState Load()
    {
        try { if (File.Exists(StateFile)) return JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(StateFile)) ?? new(); } catch { }
        return new();
    }

    public static void Save(UpdateState s)
    {
        try
        {
            var tmp = StateFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, StateFile, overwrite: true);
        }
        catch (Exception ex) { Log("couldn't save update-state.json: " + ex.Message); }
    }

    public static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            var fi = new FileInfo(LogFile);
            if (fi.Exists && fi.Length > 200_000) File.Move(LogFile, LogFile + ".old", overwrite: true);   // stays small
            File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}\n");
        }
        catch { }
    }

    /// <summary>The repository from settings, if it looks like "owner/name"; else the default.</summary>
    public static string Repo => RepoRx.IsMatch(Profile.S.UpdateRepo.Trim()) ? Profile.S.UpdateRepo.Trim() : DefaultRepo;
    public static bool IsValidRepo(string r) => RepoRx.IsMatch(r.Trim());

    /// <summary>The page people go to: the repo's releases on github.com (never a link from the response that points elsewhere).</summary>
    public static string ReleasesPage(string repo) => $"https://github.com/{repo}/releases/latest";
    public static string RepoPage(string repo) => $"https://github.com/{repo}";

    public static Version Current => Norm(typeof(UpdateCheck).Assembly.GetName().Version ?? new Version(0, 0, 0));
    /// <summary>The version as people see it: "1.5.0 Beta" (the ReleaseLabel in Directory.Build.props), or just "1.5.0".</summary>
    public static string Shown => Current.ToString(3) + (Label.Length > 0 ? " " + Label : "");
    static string Label => typeof(UpdateCheck).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "ReleaseLabel")?.Value?.Trim() ?? "";

    static Version Norm(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    /// <summary>"v1.4.1", "1.4.1-beta", "Tired's AI Monitor 1.5" → a version; null when there's no number.</summary>
    public static Version? ParseTag(string? tag)
    {
        var m = Regex.Match(tag ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?");
        if (!m.Success) return null;
        return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
    }

    public static bool Due(UpdateState s, DateTime nowUtc) => s.LastCheckUtc is not { } last || nowUtc - last >= Interval || last > nowUtc.AddMinutes(5);

    /// <summary>Whether a found version should show the card now (newer than this copy, not skipped, not snoozed).</summary>
    public static bool ShouldShow(UpdateState s, DateTime nowUtc) =>
        ParseTag(s.LatestVersion) is { } v && v > Current
        && !string.Equals(s.SkipVersion, s.LatestVersion, StringComparison.OrdinalIgnoreCase)
        && (s.RemindAfterUtc is not { } r || nowUtc >= r);

    /// <summary>One check. Records the attempt (so there's at most one a day) and returns the state. Never throws.</summary>
    public static async Task<UpdateState> CheckAsync(UpdateState s, CancellationToken ct)
    {
        var repo = Repo;
        s.LastCheckUtc = DateTime.UtcNow;
        if (s.RepoChecked != repo) { s.RepoChecked = repo; s.RepoIsLive = false; }
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = true, MaxAutomaticRedirections = 3 })
            { BaseAddress = new Uri(ApiBase), Timeout = TimeSpan.FromSeconds(20) };
            using var req = new HttpRequestMessage(HttpMethod.Get, $"repos/{repo}/releases/latest");
            req.Headers.UserAgent.ParseAdd("TiredsAIMonitor");                 // GitHub refuses requests without one; nothing else is sent
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await http.SendAsync(req, ct);
            var code = (int)resp.StatusCode;
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {   // no such repository yet (not public), or no release yet
                s.LastResult = "No release found yet.";
                Log($"{repo}: 404 (the repository isn't public yet, or has no release)");
                return s;
            }
            if (code is 403 or 429)
            {
                var left = resp.Headers.TryGetValues("X-RateLimit-Remaining", out var v) ? v.FirstOrDefault() : null;
                s.LastResult = "GitHub said to try later.";
                Log($"{repo}: {code}" + (left == "0" ? " (rate limit reached)" : "") + "; trying again tomorrow");
                return s;
            }
            if (!resp.IsSuccessStatusCode)
            {
                s.LastResult = $"GitHub answered {code}.";
                Log($"{repo}: HTTP {code}");
                return s;
            }
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (body.Length > 2_000_000) { Log($"{repo}: answer too large, ignored"); s.LastResult = "The answer couldn't be read."; return s; }
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            var draft = root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True;
            var pre = root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True;
            s.RepoIsLive = true;
            if (ParseTag(tag) is not { } ver || draft || pre)
            {
                s.LastResult = "No usable release found.";
                Log($"{repo}: latest release '{tag}' has no version number (or is a draft/pre-release); ignored");
                return s;
            }
            var html = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
            s.LatestVersion = $"{ver.Major}.{ver.Minor}.{ver.Build}";
            // only a release page on github.com of this very repository is ever opened
            s.LatestPage = html.StartsWith($"https://github.com/{repo}/releases/", StringComparison.OrdinalIgnoreCase) ? html : ReleasesPage(repo);
            s.LatestNotes = Notes(root.TryGetProperty("body", out var b) ? b.GetString() : null);
            s.LastResult = ver > Current ? $"Version {s.LatestVersion} is available." : $"You have the newest version ({Shown}).";
            Log($"{repo}: latest {s.LatestVersion}, this copy {Current.ToString(3)}");
            return s;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { s.LastResult = "Check cancelled."; return s; }
        catch (Exception ex)
        {   // offline, DNS, TLS, timeouts, bad JSON: one line in the log, nothing on screen
            s.LastResult = "Couldn't reach GitHub (no internet?).";
            var msg = ex is TaskCanceledException ? "timed out" : (ex.InnerException?.Message ?? ex.Message).Split('\n')[0];
            Log($"{repo}: couldn't check ({ex.GetType().Name}: {msg})");
            return s;
        }
    }

    /// <summary>The first few lines of the release notes as plain text (Markdown marks dropped), at most ~400 characters.</summary>
    public static string Notes(string? md)
    {
        if (string.IsNullOrWhiteSpace(md)) return "";
        var lines = md.Replace("\r", "").Split('\n')
            .Select(l => Regex.Replace(l, @"^\s{0,3}(#{1,6}\s*|[-*+]\s+|>\s*)", "").Trim())
            .Select(l => Regex.Replace(l, @"\[([^\]]*)\]\([^)]*\)", "$1"))
            .Select(l => l.Replace("**", "").Replace("__", "").Replace("`", ""))
            .Where(l => l.Length > 0).Take(6);
        var text = string.Join("\n", lines);
        return text.Length > 400 ? text[..400].TrimEnd() + "…" : text;
    }
}
