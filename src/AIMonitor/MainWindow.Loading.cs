using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Ellipse = System.Windows.Shapes.Ellipse;
using Path = System.IO.Path;
using AIMonitor.Services;
using AIMonitor.Services.Engines;

namespace AIMonitor;

/// <summary>Neon loading screen while AI Monitor starts the engine: Starting engine → Loading model (size) → Warming up →
/// Ready, then chat. The bar is the engine's own load fraction when it reports one, else an estimate from the last start
/// (labelled as such), else just the elapsed time. A failure shows the reason and an OPEN LOG button.</summary>
public partial class MainWindow
{
    static readonly string[] LoadStepNames = { "Starting engine", "Loading model", "Warming up", "Ready" };
    readonly List<(Ellipse dot, TextBlock name, TextBlock detail)> _loadRows = new();
    string? _loadLogPath;         // what OPEN LOG opens (the engine's own log if it has one, else the start command's output)
    bool _starting;

    string StartLogPath => Path.Combine(Paths.Data, "start-ai.log");

    async Task StartWithScreenAsync()
    {
        if (_starting || _engine == null) return;
        var cmd = Profile.S.StartCommand.Trim();
        if (cmd.Length == 0) return;
        var engine = _engine;
        var first = await StartProbe.ProbeAsync(engine, _closing.Token);
        if (first.Answering && first.Loaded != false) return;          // already running: straight to chat

        _starting = true;
        try
        {
            ShowLoadScreen();
            var isStrata = engine.Kind == "Strata";
            if (isStrata) StartProbe.MarkStrataLogStart();
            long? bytes = isStrata ? StartProbe.StrataModelBytes() : null;
            SetStepDetail(1, bytes is long b ? $"{b / 1073741824.0:0.#} GB" : "");
            Directory.CreateDirectory(Paths.Data);
            // the start command's own output goes to a file (not a pipe: the engine keeps running after AI Monitor closes)
            try
            {
                File.WriteAllText(StartLogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {cmd}\r\n");
                _startedProc = AIMonitor.Commands.Cmd.Start(Shell($"{cmd} >> \"{StartLogPath}\" 2>&1", "Tired's AI Monitor: AI engine start (its output goes to start-ai.log)"), "start the engine");
                _weStarted = true;
            }
            catch (Exception ex) { LoadFailed($"The start command didn't run: {ex.Message}\n{cmd}"); return; }

            var sw = Stopwatch.StartNew();
            var estimate = Profile.S.LastStartSeconds;
            int phase = 0; double lastPing = -10; string? exitNote = null;
            while (!_closing.IsCancellationRequested)
            {
                await Task.Delay(500);
                var t = sw.Elapsed.TotalSeconds;
                var st = await StartProbe.ProbeAsync(engine, _closing.Token);
                // which step: nothing answering and no engine log yet = starting; the engine logging or answering
                // "loading" = loading the model; its warm-up lines (Strata) or loaded = warming up; ready when it says
                // it's loaded (engine-reported) or, if it can't say, when a one-token request is answered
                int now = !st.Answering ? (st.Step != null ? 1 : 0) : st.Loaded == false ? 1 : 2;
                if (now < 2 && st.Step != null && st.Step.Contains("warm", StringComparison.OrdinalIgnoreCase)) now = 2;   // Strata: "warmed the ... libraries", "window warm-up"
                phase = Math.Max(phase, now);
                if (phase == 2 && st.Loaded == true) phase = 3;
                else if (phase == 2 && st.Loaded == null && t - lastPing >= 3)
                {
                    lastPing = t;
                    if (await PingAsync(engine)) phase = 3;
                }
                ShowPhase(phase, t, st, estimate);
                if (phase == 3)
                {
                    Profile.S.LastStartSeconds = Math.Round(t, 1); try { Profile.Save(); } catch { }
                    await Task.Delay(900);
                    LoadOverlay.Visibility = Visibility.Collapsed;
                    await TickAsync();
                    if (engine is StrataEngine) foreach (var r in _live.Requests) _seen.Add(r.Id + r.Time);   // the warm-up ping isn't a real request
                    ShowView(chat: true);
                    return;
                }
                // failure: the start command ended without the engine answering, or it never got ready
                if (_startedProc is { HasExited: true } p && !st.Answering)
                {
                    exitNote ??= $"exit code {p.ExitCode}";
                    if (t > 15 || p.ExitCode != 0) { LoadFailed($"{EngineTitle} didn't start ({exitNote})."); return; }
                }
                if (t > 600) { LoadFailed($"{EngineTitle} wasn't ready after 10 minutes."); return; }
            }
        }
        finally { _starting = false; }
    }

    /// <summary>A one-token request; true when the model answers.</summary>
    async Task<bool> PingAsync(IEngine engine)
    {
        try
        {
            var model = _model.Length > 0 ? _model : (await engine.ListModelsAsync(_closing.Token)).FirstOrDefault()?.Id ?? "";
            if (model.Length == 0) return false;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token); cts.CancelAfter(TimeSpan.FromSeconds(60));
            var call = new ChatCall { Model = model, MaxTokens = 1, Thinking = engine.Caps.ThinkingToggle ? false : null };
            call.Messages.Add(("user", "Hi"));
            var res = await engine.ChatAsync(call, (_, _) => { }, cts.Token);
            return res.Error == null;
        }
        catch { return false; }
    }

    void ShowLoadScreen()
    {
        LoadError.Visibility = Visibility.Collapsed; LoadProgressBox.Visibility = Visibility.Visible;
        LoadTitle.Text = "Starting the AI";
        var strata = _engine as StrataEngine;
        LoadEngine.Text = $"{EngineTitle} · {(Profile.S.Model.Length > 0 ? Engines.ShortModel(Profile.S.Model) : _engine is StrataEngine ? StartPresetName() ?? "" : "")}".TrimEnd(' ', '·');
        LoadSteps.Children.Clear(); _loadRows.Clear();
        foreach (var n in LoadStepNames)
        {
            var dot = new Ellipse { Width = 14, Height = 14, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = n, FontFamily = new FontFamily("Bahnschrift"), FontSize = 22, VerticalAlignment = VerticalAlignment.Center };
            var detail = new TextBlock { FontSize = 15, Foreground = Neon.B(Neon.Muted), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 2, 0, 0) };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
            row.Children.Add(dot); row.Children.Add(name); row.Children.Add(detail);
            LoadSteps.Children.Add(row); _loadRows.Add((dot, name, detail));
        }
        _loadLogPath = _engine?.Kind == "Strata" ? StartProbe.StrataLog() ?? StartLogPath : StartLogPath;
        ShowPhase(0, 0, null, Profile.S.LastStartSeconds);
        LoadOverlay.Visibility = Visibility.Visible;
    }

    /// <summary>For Strata, the preset the start command names (e.g. "my-preset" → its launch file), else null.</summary>
    static string? StartPresetName()
    {
        try
        {
            var f = new DirectoryInfo(StartProbe.StrataLogDir).GetFiles("*.json").Where(x => !x.Name.EndsWith(".choices.json")).OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
            return f == null ? null : Path.GetFileNameWithoutExtension(f.Name);
        }
        catch { return null; }
    }

    void SetStepDetail(int i, string text) { if (i < _loadRows.Count) _loadRows[i].detail.Text = text; }

    void ShowPhase(int phase, double t, StartState? st, double estimate)
    {
        for (int i = 0; i < _loadRows.Count; i++)
        {
            var (dot, name, _) = _loadRows[i];
            var c = i < phase || phase == 3 ? Neon.Green : i == phase ? Neon.Cyan : Neon.Dim;
            dot.Fill = Neon.B(c, i <= phase ? 1 : 0.25); dot.Stroke = Neon.B(c); dot.StrokeThickness = 1.5;
            dot.Effect = i == phase ? new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 0, BlurRadius = 14, Color = c } : null;
            name.Foreground = Neon.B(i <= phase ? Color.FromRgb(0xEA, 0xFF, 0xFF) : Neon.Dim);
        }
        if (phase == 2 && _loadRows.Count > 2) _loadRows[2].detail.Text = "first answer";
        LoadElapsed.Text = $"{(int)t / 60}:{(int)t % 60:00}";
        // bar: the engine's own fraction > an estimate from the last start > none (the counter says it all)
        if (phase == 3) { SetBar(LoadTrack, LoadFill, 1); LoadBarNote.Text = "ready"; }
        else if (st?.Progress is double p) { SetBar(LoadTrack, LoadFill, p); LoadBarNote.Text = $"{p * 100:0}% · reported by {EngineTitle}"; }
        else if (estimate > 5) { SetBar(LoadTrack, LoadFill, Math.Min(0.95, t / estimate)); LoadBarNote.Text = $"estimate: the last start took {FormatSecs(estimate)}"; }
        else { SetBar(LoadTrack, LoadFill, 0); LoadBarNote.Text = "first start: no estimate yet"; }
        LoadTrack.Visibility = st?.Progress != null || estimate > 5 || phase == 3 ? Visibility.Visible : Visibility.Hidden;
        LoadStep.Text = st?.Step is { Length: > 0 } s ? "now: " + s : " ";
    }

    static string FormatSecs(double s) => s >= 60 ? $"{(int)s / 60} min {(int)s % 60:00} s" : $"{s:0} s";

    void LoadFailed(string why)
    {
        LoadTitle.Text = "The AI didn't start";
        LoadProgressBox.Visibility = Visibility.Collapsed;
        // the engine's own last words (e.g. "error: --config: not valid JSON") say more than "see the log"
        string? said = null;
        try
        {
            said = File.ReadLines(StartLogPath).Skip(1).Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
            if (said is { Length: > 300 }) said = said[..300] + "…";
        }
        catch { }
        LoadErrorText.Text = why + (said != null ? $"\n\nIt said: {said}\n\nSTART OUTPUT shows everything it printed." : "\n\nThe log has the details.");
        LoadError.Visibility = Visibility.Visible;
        LoadOverlay.Visibility = Visibility.Visible;
    }

    void LoadOpenLog_Click(object s, RoutedEventArgs e)
    {
        var p = _loadLogPath is { } lp && File.Exists(lp) ? lp : StartLogPath;
        try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, $"Couldn't open {p}: {ex.Message}", "Tired's AI Monitor"); }
    }

    void LoadStartLog_Click(object s, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(StartLogPath) { UseShellExecute = true }); } catch { }
    }

    async void LoadRetry_Click(object s, RoutedEventArgs e) { LoadOverlay.Visibility = Visibility.Collapsed; await StartWithScreenAsync(); }
    void LoadClose_Click(object s, RoutedEventArgs e) => LoadOverlay.Visibility = Visibility.Collapsed;

    /// <summary>A second start with --start-ai while AI Monitor is open: start the engine in this window.</summary>
    public async void StartFromSecondLaunch() { BringToFront(); if (Profile.S.StartCommand.Trim().Length > 0) await StartWithScreenAsync(); }
}
