using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using AIMonitor.Services;
using AIMonitor.Services.Engines;

namespace AIMonitor;

/// <summary>Starting the engine when AI Monitor opens (optional start command) and stopping it when AI Monitor closes
/// (setting StopOnClose: off / started = only an engine AI Monitor started itself / always). Before stopping, other
/// apps' work is checked: if anything else is running or waiting, the user is asked first.</summary>
public partial class MainWindow
{
    Process? _startedProc;      // the start command AI Monitor ran (its process tree is ended on close if there's no stop command)
    bool _weStarted;            // AI Monitor started the engine in this session
    bool _reallyClose, _closeCheckRunning;
    TaskCompletionSource<string>? _askTcs;

#if DEVTOOLS
    bool TestMode => TourDir != null || SelfTestDir != null || ScreensDir != null || WebTestDir != null || ShootoutTestDir != null || HoodTestDir != null || IsUpdateTest;
#else
    bool TestMode => false;
#endif

    /// <summary>Set by --start-ai (a start-the-AI shortcut): start the engine now even if StartOnOpen is off.</summary>
    public bool StartRequested { get; set; }

    /// <summary>Called once at start: run the start command (with the loading screen) when asked to.</summary>
    async Task MaybeStartEngineAsync()
    {
        if ((TestMode && !StartRequested) || Profile.S.StartCommand.Trim().Length == 0) return;   // test runs start the engine only with --start-ai
        if (Profile.S.StartOnOpen || StartRequested) await StartWithScreenAsync();
    }

    /// <summary>cmd.exe /c COMMAND in its own console window, minimized to the taskbar and titled <paramref name="title"/>;
    /// not waited for (it keeps running after AI Monitor closes).</summary>
    static ProcessStartInfo Shell(string cmd, string title)
    {
        var psi = AIMonitor.Commands.Cmd.VisibleShell(cmd, title);
        psi.Environment["AI_NOPAUSE"] = "1";
        psi.Environment["AI_MONITOR"] = "0";   // a start script that would open AI Monitor itself (Start-AI) doesn't need to
        return psi;
    }

    public void SessionIsEnding() => _reallyClose = true;   // Windows is shutting down: never hold it up with a question

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_reallyClose) return;
        if (TestMode)
        {   // a test run that started the engine (--start-ai) stops it again, without questions
            if (StartRequested && _weStarted && Profile.S.StopOnClose.ToLowerInvariant() != "never") StopEngine();
            return;
        }
        var mode = Profile.S.StopOnClose.ToLowerInvariant();
        var want = mode == "always" || (mode == "started" && _weStarted);
        if (!want || _engine == null) return;
        e.Cancel = true;                      // decide (and maybe ask) first, then close for real
        if (!_closeCheckRunning) _ = CloseAndStopAsync();
    }

    async Task CloseAndStopAsync()
    {
        _closeCheckRunning = true;
        try
        {
            EngineLive live;
            try { live = await _engine!.ReadLiveAsync(_model, CancellationToken.None); } catch { live = new EngineLive(); }
            if (live.Up || _startedProc is { HasExited: false })
            {
                var (others, known) = OthersBusy(live);
                if (others > 0 || !known)
                {
                    var what = known
                        ? $"{EngineTitle} is still working for another app ({others} request{(others == 1 ? "" : "s")} running or waiting)."
                        : $"Tired's AI Monitor can't see whether other apps are using {EngineTitle} right now.";
                    var choice = await AskAsync("STILL WORKING", what + "\n\nStop the AI anyway, or leave it running?");
                    if (choice == "cancel") return;                  // keep AI Monitor open
                    if (choice == "leave") { _reallyClose = true; Close(); return; }
                }
                StopEngine();
            }
            _reallyClose = true;
            Close();
        }
        finally { _closeCheckRunning = false; }
    }

    /// <summary>Requests from other apps: running + waiting, not counting this app's own chat or benchmark
    /// (those are cancelled by closing anyway). known = false when the engine can't show other apps' work.</summary>
    (int others, bool known) OthersBusy(EngineLive live)
    {
        if (!live.Up) return (0, true);
        if (_engine?.Caps.OtherClientsVisible != true && live.Running == null && live.Queued == null) return (0, false);
        int running = live.Running ?? (live.State is "generating" or "reading" ? 1 : 0);
        int mine = (_appStreaming ? 1 : 0) + (_benchRunning ? 1 : 0);
        return (Math.Max(0, running - mine) + (live.Queued ?? 0), true);
    }

    void StopEngine()
    {
        var cmd = Profile.S.StopCommand.Trim();
        try
        {
            _benchCts?.Cancel(); _sendCts?.Cancel();
            if (cmd.Length > 0) AIMonitor.Commands.Cmd.Start(Shell(cmd, "Tired's AI Monitor: stopping the AI engine"), "stop the engine");                                  // e.g. "C:\MyEngine\stop-engine.cmd"
            else if (_startedProc is { HasExited: false } p) p.Kill(entireProcessTree: true); // the engine AI Monitor started
        }
        catch (Exception ex) { App.LogError("stop on close", ex); }
    }

    /// <summary>Neon question box inside the window: STOP ANYWAY / LEAVE RUNNING / CANCEL.</summary>
    Task<string> AskAsync(string title, string text)
    {
        AskTitle.Text = title; AskText.Text = text;
        AskOverlay.Visibility = Visibility.Visible;
        _askTcs = new TaskCompletionSource<string>();
        // test aid: AIMONITOR_TEST_ASK=stop|leave|cancel answers after 2 s (time for a screenshot), without taking focus
#if DEVTOOLS
        if (Environment.GetEnvironmentVariable("AIMONITOR_TEST_ASK") is { Length: > 0 } auto)
            _ = Task.Delay(2000).ContinueWith(_ => Dispatcher.Invoke(() => { AskOverlay.Visibility = Visibility.Collapsed; _askTcs.TrySetResult(auto); }));
        else
#endif
        BringToFront();
        return _askTcs.Task;
    }

    void Ask_Click(object sender, RoutedEventArgs e)
    {
        AskOverlay.Visibility = Visibility.Collapsed;
        _askTcs?.TrySetResult((string)((FrameworkElement)sender).Tag);
    }
}
