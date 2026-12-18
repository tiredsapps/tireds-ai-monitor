using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using AIMonitor.Services;

namespace AIMonitor;

/// <summary>Test aid (--update-test=DIR, test builds and a test --profile only): the update check against a local stand-in
/// for GitHub's API on 127.0.0.1. Newer release → card; Skip; Remind later; once a day; off; 404, rate limit, no
/// connection, bad answers → nothing on screen and a log line; what the request sends. Screenshots + update-test.txt.</summary>
public partial class MainWindow
{
    public string? UpdateTestDir { get; set; }
    bool IsUpdateTest => UpdateTestDir != null;

    sealed class FakeGitHub : IDisposable
    {
        readonly TcpListener _l = new(IPAddress.Loopback, 0);
        public int Port => ((IPEndPoint)_l.LocalEndpoint).Port;
        public int Requests;
        public readonly List<string> RawRequests = new();
        public string Mode = "newer";          // newer | 404 | 403 | 500 | garbage
        public string Tag = "v1.9.0";
        public string HtmlUrl = "";
        readonly CancellationTokenSource _cts = new();

        public FakeGitHub() { _l.Start(); _ = Task.Run(LoopAsync); }

        async Task LoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await _l.AcceptTcpClientAsync(_cts.Token); } catch { return; }
                _ = Task.Run(async () =>
                {
                    using var cl = c; var s = cl.GetStream();
                    var buf = new byte[16384]; var sb = new StringBuilder();
                    while (!sb.ToString().Contains("\r\n\r\n")) { var n = await s.ReadAsync(buf); if (n == 0) return; sb.Append(Encoding.ASCII.GetString(buf, 0, n)); }
                    lock (RawRequests) { Requests++; RawRequests.Add(sb.ToString()); }
                    var (code, reason, body, extra) = Mode switch
                    {
                        "404" => (404, "Not Found", "{\"message\":\"Not Found\"}", ""),
                        "403" => (403, "Forbidden", "{\"message\":\"API rate limit exceeded\"}", "X-RateLimit-Remaining: 0\r\n"),
                        "500" => (500, "Server Error", "oops", ""),
                        "garbage" => (200, "OK", "{not json", ""),
                        _ => (200, "OK", System.Text.Json.JsonSerializer.Serialize(new
                        {
                            tag_name = Tag, draft = false, prerelease = false,
                            html_url = HtmlUrl.Length > 0 ? HtmlUrl : $"https://github.com/{UpdateCheck.DefaultRepo}/releases/tag/{Tag}",
                            body = "## Beta\n- **Faster** dials\n- A [new](https://example.com) Shootout chart\n\nMore text here.",
                        }), ""),
                    };
                    var bytes = Encoding.UTF8.GetBytes(body);
                    var head = $"HTTP/1.1 {code} {reason}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\n{extra}Connection: close\r\n\r\n";
                    await s.WriteAsync(Encoding.ASCII.GetBytes(head)); await s.WriteAsync(bytes);
                });
            }
        }

        public void Dispose() { _cts.Cancel(); _l.Stop(); }
    }

    async Task RunUpdateTestAsync()
    {
        var dir = UpdateTestDir!;
        SelfTestDir = dir;                       // SnapAsync writes here
        Directory.CreateDirectory(dir);
        var results = new List<string>();
        void Check(string name, bool ok, string detail = "") { results.Add($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  · " + detail : "")}"); Log($"{(ok ? "PASS" : "FAIL")} {name} {detail}"); }
        bool CardOn() => UpdateCard.Visibility == Visibility.Visible;
        string LogText() { try { return File.ReadAllText(UpdateCheck.LogFile); } catch { return ""; } }
        int Windows() => Application.Current.Windows.Count;
        async Task Force() { _upd.LastCheckUtc = null; await MaybeCheckForUpdateAsync(); }

        using var gh = new FakeGitHub();
        UpdatesInTests = true;
        UpdateCheck.ApiBase = $"http://127.0.0.1:{gh.Port}/";
        Profile.S.UpdateCheck = true; Profile.S.UpdateRepo = UpdateCheck.DefaultRepo;   // in memory only
        _upd = new UpdateState(); UpdateCheck.Save(_upd);
        ShowView(chat: true); await Task.Delay(800);
        Log($"update test: this copy {UpdateCheck.Current.ToString(3)}, fake GitHub on port {gh.Port}");

        // 1. a newer release shows the card, once
        gh.Mode = "newer"; gh.Tag = "v1.9.0";
        await MaybeCheckForUpdateAsync(); await Task.Delay(300);
        Check("newer release shows the card", CardOn() && UpdateTitle.Text.Contains("1.9.0"), $"title '{UpdateTitle.Text}', requests {gh.Requests}");
        Check("what's new is plain text", UpdateText.Text.Contains("What's new: Beta") && !UpdateText.Text.Contains("**") && !UpdateText.Text.Contains("](") , UpdateText.Text.Replace("\n", " / "));
        await SnapAsync("upd-1-card");
        ShowView(chat: false); await Task.Delay(500); await SnapAsync("upd-1b-card-dashboard"); Check("dashboard header shows the update pill", UpdatePill.Visibility == Visibility.Visible, UpdatePillText.Text); ShowView(chat: true); await Task.Delay(300);
        Check("no popup window", Windows() == 1, $"{Windows()} window(s)");

        // what the request sent
        var raw = gh.RawRequests.FirstOrDefault() ?? "";
        File.WriteAllText(Path.Combine(dir, "request-sent.txt"), raw);
        var lines = raw.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var headerNames = lines.Skip(1).Select(l => l.Split(':')[0].Trim().ToLowerInvariant()).ToList();
        Check("request is a plain GET of the latest release", lines.FirstOrDefault()?.StartsWith($"GET /repos/{UpdateCheck.DefaultRepo}/releases/latest ") == true, lines.FirstOrDefault() ?? "");
        Check("request sends nothing about the user", headerNames.All(h => h is "host" or "user-agent" or "accept" or "accept-encoding" or "connection" or "traceparent")
              && !headerNames.Contains("cookie") && !headerNames.Contains("authorization"), "headers: " + string.Join(", ", headerNames));
        Check("User-Agent is generic", lines.Any(l => l.Equals("User-Agent: TiredsAIMonitor", StringComparison.OrdinalIgnoreCase)));

        // 2. once a day
        var n = gh.Requests;
        await MaybeCheckForUpdateAsync(); await MaybeCheckForUpdateAsync();
        Check("at most once a day (no second request)", gh.Requests == n, $"requests {gh.Requests}");

        // 3. open download page: only a github.com release page of the repo
        UpdateOpen_Click(this, new RoutedEventArgs());
        Check("download page = the release page on github.com", UpdatePage == $"https://github.com/{UpdateCheck.DefaultRepo}/releases/tag/v1.9.0", UpdatePage);

        // 4. skip this version
        UpdateSkip_Click(this, new RoutedEventArgs()); await Task.Delay(200);
        Check("Skip hides the card (and the pill)", !CardOn() && UpdatePill.Visibility != Visibility.Visible);
        await Force(); await Task.Delay(200);
        Check("a skipped version stays hidden after the next check", !CardOn() && UpdateCheck.Load().SkipVersion == "1.9.0", $"requests {gh.Requests}");
        await SnapAsync("upd-2-after-skip");
        gh.Tag = "v1.9.1"; await Force(); await Task.Delay(200);
        Check("a newer version than the skipped one shows again", CardOn() && UpdateTitle.Text.Contains("1.9.1"), UpdateTitle.Text);

        // 5. remind me later
        UpdateLater_Click(this, new RoutedEventArgs()); await Task.Delay(200);
        Check("Remind me later hides the card", !CardOn());
        await Force(); await Task.Delay(200);
        Check("still hidden during the 3 days", !CardOn());
        _upd.RemindAfterUtc = DateTime.UtcNow.AddMinutes(-1); ShowUpdateCardIfDue();
        Check("comes back after the 3 days", CardOn());

        // 6. a link elsewhere is never used
        gh.Tag = "v1.9.2"; gh.HtmlUrl = "https://evil.example/download"; await Force(); await Task.Delay(200);
        Check("a release link off github.com is replaced", UpdatePage == UpdateCheck.ReleasesPage(UpdateCheck.DefaultRepo), UpdatePage);
        gh.HtmlUrl = "";

        // 7. same version: no card
        gh.Tag = "v" + UpdateCheck.Current.ToString(3); await Force(); await Task.Delay(200);
        Check("same version: no card", !CardOn(), _upd.LastResult);

        // 8. turned off: no requests at all, and no card
        gh.Tag = "v1.9.3"; _upd = new UpdateState(); UpdateCheck.Save(_upd);
        Profile.S.UpdateCheck = false; n = gh.Requests;
        await MaybeCheckForUpdateAsync(); await MaybeCheckForUpdateAsync(); await Task.Delay(300);
        Check("off: no request is made", gh.Requests == n, $"requests {gh.Requests}");
        _upd.LatestVersion = "1.9.3"; ShowUpdateCardIfDue();
        Check("off: no card even with a newer version known", !CardOn());
        Profile.S.UpdateCheck = true; _upd = new UpdateState(); UpdateCheck.Save(_upd);

        // 9-13. errors: nothing on screen, one log line each
        foreach (var (mode, name, logWord, apiBase) in new[]
        {
            ("404", "404 (repository not public yet)", "404", ""),
            ("403", "rate limit (403)", "rate limit", ""),
            ("500", "server error (500)", "HTTP 500", ""),
            ("garbage", "unreadable answer", "couldn't check", ""),
            ("newer", "no connection (port closed)", "couldn't check", "http://127.0.0.1:1/"),
            ("newer", "no internet (name doesn't resolve)", "couldn't check", "https://no-such-host.invalid/"),
        })
        {
            gh.Mode = mode; gh.Tag = "v1.9.4";
            UpdateCheck.ApiBase = apiBase.Length > 0 ? apiBase : $"http://127.0.0.1:{gh.Port}/";
            _upd = new UpdateState();
            var before = LogText().Length;
            await Force(); await Task.Delay(300);
            var added = LogText()[before..].Trim();
            Check($"{name}: nothing shown, one log line", !CardOn() && Windows() == 1 && added.Contains(logWord, StringComparison.OrdinalIgnoreCase) && added.Split('\n').Length == 1, added);
        }
        UpdateCheck.ApiBase = $"http://127.0.0.1:{gh.Port}/";

        // 14. About: "coming soon" until the repository answers, then a link
        _upd = new UpdateState(); ShowAbout(); await Task.Delay(300);
        Check("About: repo shown as coming soon", AboutRepo.Inlines.OfType<System.Windows.Documents.Run>().Any(r => r.Text.Contains("coming soon")));
        await SnapAsync("upd-3-about-coming-soon");
        AboutClose_Click(this, new RoutedEventArgs());
        gh.Mode = "newer"; gh.Tag = "v1.9.5"; await Force(); await Task.Delay(200);
        ShowAbout(); await Task.Delay(300);
        Check("About: repo becomes a link once it answers", AboutRepo.Inlines.OfType<System.Windows.Documents.Hyperlink>().Any());
        Check("About: version, by Tired's, GPLv3, links, picture rules, no warranty",
              AboutVersion.Text.Contains(UpdateCheck.Current.ToString(3)) && AboutImages.Text == Services.Images.ImageRules.Plain && AboutWarranty.Text.Contains("as is")
              && new[] { "LICENSE", "THIRD-PARTY-NOTICES.md", "KNOWN-ISSUES.md" }.All(f => File.Exists(Path.Combine(AppContext.BaseDirectory, f))),
              "files beside the exe: " + string.Join(", ", new[] { "LICENSE", "THIRD-PARTY-NOTICES.md", "KNOWN-ISSUES.md" }.Where(f => File.Exists(Path.Combine(AppContext.BaseDirectory, f)))));
        await SnapAsync("upd-4-about-live");
        AboutClose_Click(this, new RoutedEventArgs());

        // 15. Settings › Updates
        Settings_Click(this, new RoutedEventArgs()); SetUpdateOn.BringIntoView(); await Task.Delay(400);
        Check("Settings shows the update switch on, and the repo", SetUpdateOn.IsChecked == true && SetUpdateRepo.Text == UpdateCheck.DefaultRepo);
        await SnapAsync("upd-5-settings");
        SetUpdateRepo.Text = "not a repo"; SettingsSave_Click(this, new RoutedEventArgs()); await Task.Delay(200);
        Check("a bad repo name isn't saved", SettingsOverlay.Visibility == Visibility.Visible && Profile.S.UpdateRepo == UpdateCheck.DefaultRepo, SetUpdateStatus.Text);
        SettingsClose_Click(this, new RoutedEventArgs());

        File.WriteAllText(Path.Combine(dir, "update-test.txt"), string.Join("\n", results) + $"\n\n{results.Count(r => r.StartsWith("PASS"))}/{results.Count} passed\n");
        try { File.Copy(UpdateCheck.LogFile, Path.Combine(dir, "update-check.log"), true); } catch { }
        Log("update test done");
        Close();
    }
}
