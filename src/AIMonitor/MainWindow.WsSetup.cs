using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AIMonitor.Services;
using AIMonitor.Services.Workspace;

namespace AIMonitor;

/// <summary>The safe Workspace set up (and removed) with one button: a plain explanation first, then the steps live, then a
/// result screen ("Workspace ready ✓" with the checks, or exactly what failed and RETRY). A Workspace someone set up by hand
/// (settings.json) is shown but never changed or removed from here.</summary>
public partial class MainWindow
{
    enum WsSetupState { Idle, Busy, Result, Skipped }
    WsSetupState _wsSetupState;
    readonly List<string> _wsSetupDone = new();
    string _wsSetupNow = "";
    double _wsSetupPct = -1;
    WsInstaller.Result? _wsSetupResult;
    string? _wsRemoveResult;
    event Action? WsSetupChanged;

    Border WorkspaceCard()
    {
        var body = new StackPanel();
        var card = new Border
        {
            Child = body, CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(0, 0, 0, 12),
            BorderThickness = new Thickness(1), BorderBrush = Neon.B(Neon.Cyan, 0.35), Background = Neon.B(Neon.Cyan, 0.05),
        };
        Action changed = () => Dispatcher.Invoke(() => FillWorkspaceCard(body));
        card.Loaded += (_, _) => { WsSetupChanged -= changed; WsSetupChanged += changed; FillWorkspaceCard(body); };
        card.Unloaded += (_, _) => WsSetupChanged -= changed;
        FillWorkspaceCard(body);
        return card;
    }

    Button WsButton(string text, bool main, Action click)
    {
        var b = new Button { Content = text, Style = (Style)FindResource(main ? "NeonButton" : "GhostButton"), Margin = new Thickness(0, 10, 10, 0) };
        b.Click += (_, _) => click();
        return b;
    }

    void FillWorkspaceCard(StackPanel body)
    {
        body.Children.Clear();
        var title = T("🛠 SAFE WORKSPACE", 15, "#7FF3FF", false); title.FontFamily = new FontFamily("Bahnschrift");
        body.Children.Add(title);
        var s = Profile.S;
        var row = new WrapPanel();

        if (_wsSetupState == WsSetupState.Busy)
        {
            foreach (var d in _wsSetupDone) body.Children.Add(T("✓ " + d, 13, "#8DFFC6"));
            body.Children.Add(T("… " + _wsSetupNow, 13, "#DCEEFF"));
            if (_wsSetupPct >= 0)
            {
                var track = new Border { Style = (Style)FindResource("Bar"), Margin = new Thickness(0, 8, 0, 4) };
                var fill = new Border { CornerRadius = new CornerRadius(6), Background = (Brush)FindResource("BarFill"), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
                track.Child = fill;
                track.SizeChanged += (_, _) => fill.Width = track.ActualWidth * _wsSetupPct;
                body.Children.Add(track);
            }
            body.Children.Add(T("This can take a few minutes on a PC with big drives. Keep Tired's AI Monitor open.", 12, "#7F9BB8"));
            return;
        }

        // set up by hand: shown, never touched
        if (!s.WorkspaceManaged && s.WorkspaceAccount.Length > 0)
        {
            body.Children.Add(T($"Set up by hand on this PC: the AI works as {s.WorkspaceAccount} in {s.WorkspaceRoot}." +
                                (WorkspaceReady ? " Ready." : $" Not ready: {_wsMissing}."), 13, "#DCEEFF"));
            body.Children.Add(T("The one-click setup and REMOVE are only for a Workspace made by Tired's AI Monitor, so this one is left exactly as it is.", 12, "#7F9BB8"));
            return;
        }

        if (_wsRemoveResult != null) body.Children.Add(T(_wsRemoveResult, 13, _wsRemoveResult.StartsWith("Workspace removed") ? "#8DFFC6" : "#FFB36B"));

        if (_wsSetupState == WsSetupState.Result && _wsSetupResult is { } r)
        {
            if (r.Ok) body.Children.Add(T("Workspace ready ✓", 17, "#8DFFC6"));
            else
            {
                var bad = T("The Workspace isn't ready. What failed: " + r.Failed, 14, "#FFB36B"); body.Children.Add(bad);
                if (r.How != null) body.Children.Add(T(r.How, 13, "#DCEEFF"));
            }
            foreach (var c in r.Checks) body.Children.Add(T($"{(c.Ok ? "✓" : "✗")} {c.Name}: {c.Detail}", 13, c.Ok ? "#C8DCF0" : "#FFB36B"));
            if (r.Ok)
                body.Children.Add(T($"Turn it on with the 🛠 WORKSPACE button above the message box. It starts in Ask mode: the AI asks before anything risky.", 12, "#9FC4E8"));
        }

        if (s.WorkspaceManaged)
        {
            if (_wsSetupState != WsSetupState.Result)
                body.Children.Add(T($"Ready: the AI works as its own limited Windows account ({s.WorkspaceAccount}), locked into {s.WorkspaceRoot}." + (WorkspaceReady ? "" : $" Something is missing: {_wsMissing}."), 13, "#DCEEFF"));
            if (_wsSetupState == WsSetupState.Result && _wsSetupResult is { Ok: false }) row.Children.Add(WsButton("RETRY", true, () => _ = WsSetupAsync()));
            row.Children.Add(WsButton("RUN THE SELF-CHECK", false, () => _ = WsSelfCheckAsync()));
            row.Children.Add(WsButton("REMOVE WORKSPACE", false, () => _ = WsRemoveAsync()));
            body.Children.Add(row);
            return;
        }

        // not set up
        if (_wsSetupState == WsSetupState.Skipped)
        {
            body.Children.Add(T("Skipped: Workspace stays off. You can set it up any time in Settings › Workspace.", 13, "#9FC4E8"));
            row.Children.Add(WsButton("SET UP SAFE WORKSPACE", false, () => _ = WsSetupAsync()));
            body.Children.Add(row);
            return;
        }
        if (_wsSetupState != WsSetupState.Result)
        {
            body.Children.Add(T("Workspace lets the AI make files, write code and run builds for you, in a folder of its own.", 13, "#DCEEFF"));
            body.Children.Add(T("To keep your files safe, the AI gets its own limited Windows account, locked into one work folder " +
                                $"({WsPlaces.Work}). It can't open your documents, your passwords, your browser or your other drives, " +
                                "and it can't reach other devices on your home network.", 13, "#C8DCF0"));
            body.Children.Add(T("Setting that up needs admin permission once, so Windows will show a prompt. It also downloads opencode " +
                                $"{WsInstaller.OpencodeVersion} (about 80 MB) from its official GitHub release: the open-source tool the AI uses to work with files.", 13, "#C8DCF0"));
        }
        row.Children.Add(WsButton(_wsSetupResult is { Ok: false } ? "RETRY" : "SET UP SAFE WORKSPACE", true, () => _ = WsSetupAsync()));
        row.Children.Add(WsButton("SKIP FOR NOW", false, () => { _wsSetupState = WsSetupState.Skipped; _wsSetupResult = null; WsSetupChanged?.Invoke(); }));
        body.Children.Add(row);
    }

    async Task WsSetupAsync()
    {
        if (_wsSetupState == WsSetupState.Busy) return;
        _wsSetupState = WsSetupState.Busy; _wsSetupDone.Clear(); _wsSetupNow = "Starting…"; _wsSetupPct = -1; _wsRemoveResult = null;
        WsSetupChanged?.Invoke();
        var r = await WsInstaller.SetupAsync(
            step => Dispatcher.Invoke(() => { if (_wsSetupNow is { Length: > 0 } prev && prev != "Starting…" && !prev.StartsWith("Windows will ask")) _wsSetupDone.Add(prev.TrimEnd('…')); _wsSetupNow = step; _wsSetupPct = -1; WsSetupChanged?.Invoke(); }),
            pct => Dispatcher.Invoke(() => { var redraw = _wsSetupPct < 0; _wsSetupPct = pct; if (redraw || Math.Abs(pct * 100 % 5) < 0.2) WsSetupChanged?.Invoke(); }),
            CancellationToken.None);
        _wsSetupResult = r;
        _wsSetupState = WsSetupState.Result;
        WsLog(r.Ok ? "set up: ready" : "set up failed: " + r.Failed);
        InitWorkspace();
        WsSetupChanged?.Invoke();
    }

    async Task WsSelfCheckAsync()
    {
        if (_wsSetupState == WsSetupState.Busy) return;
        _wsSetupState = WsSetupState.Busy; _wsSetupDone.Clear(); _wsSetupNow = "Checking the walls as the AI's own account…"; _wsSetupPct = -1;
        WsSetupChanged?.Invoke();
        var r = new WsInstaller.Result();
        try { r.Checks = await WsInstaller.SelfCheckAsync(Profile.S.WorkspaceAccount, CancellationToken.None); r.Ok = r.Checks.All(c => c.Ok); if (!r.Ok) r.Failed = "the self-check"; }
        catch (Exception ex) { r.Ok = false; r.Failed = "the self-check: " + ex.Message; r.How = "Set it up again (REMOVE WORKSPACE, then SET UP SAFE WORKSPACE)."; }
        _wsSetupResult = r; _wsSetupState = WsSetupState.Result;
        WsLog(r.Ok ? "self-check: all passed" : "self-check failed: " + r.Failed);
        WsSetupChanged?.Invoke();
    }

    async Task WsRemoveAsync()
    {
        if (_wsSetupState == WsSetupState.Busy) return;
        var s = Profile.S;
        if (MessageBox.Show(this, $"Remove the safe Workspace?\n\nThis removes the AI's Windows account ({s.WorkspaceAccount}), its permissions on your folders and drives, its firewall rules and opencode. Windows will ask for admin permission once.",
                            "Tired's AI Monitor: remove Workspace", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var work = WsPlaces.Work;
        var hasFiles = Directory.Exists(work) && Directory.EnumerateFileSystemEntries(work).Any();
        var deleteWork = hasFiles && MessageBox.Show(this, $"Also delete the work folder and everything the AI made in it?\n\n{work}\n\nChoose No to keep it (No is the default).",
                                                    "Tired's AI Monitor: remove Workspace", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        if (!hasFiles) deleteWork = true;     // empty: nothing to keep
        _wsSetupState = WsSetupState.Busy; _wsSetupDone.Clear(); _wsSetupNow = "Windows will ask for admin permission once…"; _wsSetupPct = -1;
        WsSetupChanged?.Invoke();
        try
        {
            if (WorkspaceToggle.IsChecked == true) WorkspaceToggle.IsChecked = false;
            _chatJob?.Dispose(); _chatJob = null;          // nothing may still run as the account
            await WsInstaller.RemoveAsync(deleteWork, step => Dispatcher.Invoke(() => { _wsSetupDone.Add(_wsSetupNow.TrimEnd('…')); _wsSetupNow = step; WsSetupChanged?.Invoke(); }), CancellationToken.None);
            _wsRemoveResult = "Workspace removed ✓  The account, its permissions, its firewall rules and opencode are gone." + (deleteWork ? "" : $" Your work folder was kept: {work}");
            WsLog("removed" + (deleteWork ? "" : " (work folder kept)"));
        }
        catch (Exception ex)
        {
            _wsRemoveResult = "Couldn't remove the Workspace: " + ex.Message + (ex is WsInstaller.AdminDeclined ? " Nothing was changed." : " Press REMOVE WORKSPACE to try again.");
            WsLog("remove failed: " + ex.Message);
        }
        _wsSetupState = WsSetupState.Idle; _wsSetupResult = null;
        InitWorkspace();
        WsSetupChanged?.Invoke();
    }

    static void WsLog(string line)
    {
        try
        {
            var logs = Path.Combine(Paths.Data, "logs"); Directory.CreateDirectory(logs);
            File.AppendAllText(Path.Combine(logs, "workspace-setup.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}\n");
        }
        catch { }
    }
}
