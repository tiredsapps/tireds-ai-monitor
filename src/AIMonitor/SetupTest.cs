#if DEVTOOLS
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AIMonitor.Downloading;
using AIMonitor.Services;

namespace AIMonitor;

/// <summary>DEVTOOLS: --setup-test=DIR drives the web reader card the way a person would (button, confirm, failure, RETRY,
/// success) and photographs the Workspace card in Settings and in the wizard. Run with --data-root= (a test LOCALAPPDATA)
/// and --browser-download-host=http://127.0.0.1:9 (a dead host, so the first try fails).</summary>
public partial class MainWindow
{
    public string? SetupTestDir { get; set; }

    IEnumerable<Button> AllButtons(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is Button b) yield return b;
            foreach (var x in AllButtons(c)) yield return x;
        }
    }
    Button? FindButton(DependencyObject root, string startsWith) =>
        AllButtons(root).FirstOrDefault(b => b.IsVisible && (b.Content as string ?? "").StartsWith(startsWith, StringComparison.Ordinal));
    void Press(Button b) => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, b));

    async Task RunSetupTestAsync()
    {
        var dir = SetupTestDir!;
        SelfTestDir = dir; Directory.CreateDirectory(dir);
        var results = new List<string>();
        void Check(string name, bool ok, string detail = "") { results.Add($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  · " + detail : "")}"); Log($"{(ok ? "PASS" : "FAIL")} {name} {detail}"); }
        async Task Settle(int ms = 600) { await Task.Delay(ms); await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); }
        try
        {
            var badHost = Environment.GetEnvironmentVariable("PLAYWRIGHT_DOWNLOAD_HOST");
            Log($"setup test: browsers in {Browser.Folder}, download host {badHost ?? "(official)"}");
            Check("web reader starts not installed", !Browser.Installed(), Browser.Folder);

            Settings_Click(this, new RoutedEventArgs()); await Settle(900);
            SetWebReader.BringIntoView(); await Settle();
            await SnapAsync("s1-settings-web-reader");
            var install = FindButton(SetWebReader, "INSTALL WEB READER");
            Check("Settings shows INSTALL WEB READER (ABOUT 110 MB)", install != null && (string)install.Content == "INSTALL WEB READER (ABOUT 110 MB)", install?.Content as string ?? "no button");
            if (install == null) return;
            Press(install); await Settle();
            await SnapAsync("s2-confirm");
            var text = string.Join(" ", AllText(SetWebReader));
            Check("confirm card says what, from where, size and where to",
                  text.Contains("What") && text.Contains("Playwright's official browser download") && text.Contains("About 110 MB") && text.Contains(Browser.Folder), "");

            // 1. failure (dead download host): plain message, WEB off, RETRY, no crash
            WebToggle.IsChecked = true;
            Press(FindButton(SetWebReader, "INSTALL")!);
            await Settle(300);
            await SnapAsync("s3-progress");
            var t0 = DateTime.Now;
            while (_webReaderBusy && DateTime.Now - t0 < TimeSpan.FromMinutes(3)) await Task.Delay(300);
            await Settle();
            await SnapAsync("s4-failed");
            Check("bad host: fails with a plain message", !Browser.Installed() && _webReaderNote.Contains("couldn't be downloaded"), _webReaderNote);
            Check("bad host: 🌐 WEB is turned off", WebToggle.IsChecked != true);
            var retry = FindButton(SetWebReader, "RETRY");
            Check("bad host: RETRY is offered", retry != null);
            if (retry == null) return;

            // 2. retry against the real download
            Environment.SetEnvironmentVariable("PLAYWRIGHT_DOWNLOAD_HOST", null);
            Press(retry); await Settle();
            Press(FindButton(SetWebReader, "INSTALL")!);
            t0 = DateTime.Now;
            var midShot = false;
            while (_webReaderBusy && DateTime.Now - t0 < TimeSpan.FromMinutes(20))
            {
                await Task.Delay(300);
                if (!midShot && _webReaderPct > 0.2) { await SnapAsync("s5-downloading"); midShot = true; Log("progress: " + _webReaderStatus); }
            }
            await Settle();
            await SnapAsync("s6-installed");
            Check("RETRY: installs", Browser.Installed(), $"{(DateTime.Now - t0).TotalSeconds:0} s, note '{_webReaderNote}'");
            Check("RETRY: progress was shown", midShot, _webReaderStatus);

            // Workspace in Settings: the explanation, SET UP and SKIP (the setup itself is tested in Windows Sandbox)
            SetWorkspace.BringIntoView(); await Settle();
            await SnapAsync("s7-settings-workspace");
            var wtext = string.Join(" ", AllText(SetWorkspace));
            if (Profile.S.WorkspaceAccount.Length > 0 && !Profile.S.WorkspaceManaged)
                Check("hand-made Workspace: shown, no setup or remove buttons", wtext.Contains("Set up by hand") && FindButton(SetWorkspace, "REMOVE") == null && FindButton(SetWorkspace, "SET UP") == null, wtext);
            else
            {
                Check("Workspace card explains it first", wtext.Contains("own limited Windows account") && wtext.Contains("admin permission once"), "");
                Check("SET UP SAFE WORKSPACE and SKIP FOR NOW", FindButton(SetWorkspace, "SET UP SAFE WORKSPACE") != null && FindButton(SetWorkspace, "SKIP FOR NOW") != null);
                Press(FindButton(SetWorkspace, "SKIP FOR NOW")!); await Settle();
                await SnapAsync("s8-workspace-skipped");
                Check("SKIP leaves Workspace off", string.Join(" ", AllText(SetWorkspace)).Contains("Workspace stays off") && !WorkspaceReady);
                _wsSetupState = WsSetupState.Idle; WsSetupChanged?.Invoke();
            }
            SettingsClose_Click(this, new RoutedEventArgs()); await Settle();

            // wizard: SKIP SETUP → extras (web reader + Workspace)
            ShowWizard(); await Settle(1200);
            await SnapAsync("s9-wizard-start");
            WzSkip_Click(this, new RoutedEventArgs()); await Settle(1200);
            await SnapAsync("s10-wizard-extras");
            Check("wizard: SKIP SETUP leads to the extras", _wzStep == WzExtras && _wzNoEngine, WzStep.Text);
            WzSkip_Click(this, new RoutedEventArgs()); await Settle();
            Check("wizard: closes after the extras", WizardOverlay.Visibility != Visibility.Visible);
        }
        catch (Exception ex) { Check("no crash", false, ex.ToString()); }
        finally
        {
            File.WriteAllLines(Path.Combine(dir, "results.txt"), results);
            Log($"setup test done: {results.Count(r => r.StartsWith("PASS"))}/{results.Count} PASS");
            Application.Current.Shutdown();
        }
    }

    static IEnumerable<string> AllText(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is TextBlock tb) yield return tb.Text;
            foreach (var x in AllText(c)) yield return x;
        }
    }
}
#endif
