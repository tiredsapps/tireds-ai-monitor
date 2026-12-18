using System.IO.Pipes;
using System.Windows;

namespace AIMonitor;

public partial class App : Application
{
    // one window per profile; the normal profile keeps the original names, so an older copy and this one never run side by side
    static string MutexName => Services.Profile.IsDefault ? @"Local\AIMonitor.SingleInstance" : @"Local\AIMonitor." + Services.Profile.InstanceKey;
    static string PipeName => Services.Profile.IsDefault ? "AIMonitor.Show" : "AIMonitor.Show." + Services.Profile.InstanceKey;
    Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // --profile=DIR: a separate settings + data folder (tests, or a second setup); default %APPDATA%\AIMonitor
#if DEVTOOLS
        if (Arg(e, "--quality-verify=") is { } qv)
        {   // developer check of the quality graders: no window, no profile, no history, no engine
            Shutdown(Services.QualityVerify.Run(qv, Arg(e, "--quality-selfcheck=") ?? ""));
            return;
        }
#endif
        if (Arg(e, "--ws-admin=") is { } wsPipe)
        {   // the admin part of Set up / Remove safe Workspace (started elevated by the app itself; its job comes over the pipe)
            Shutdown(Services.Workspace.WsAdmin.Run(wsPipe));
            return;
        }
#if DEVTOOLS
        // tests: a stand-in for %LOCALAPPDATA%\TiredsAIMonitor (the web reader goes there), and a download host that fails
        if (Arg(e, "--data-root=") is { } dr) AIMonitor.Downloading.Browser.RootOverride = dr;
        if (Arg(e, "--browser-download-host=") is { } bh) Environment.SetEnvironmentVariable("PLAYWRIGHT_DOWNLOAD_HOST", bh);
#endif
        // the headless browser and this process's scratch files live in AI Monitor's own folders, never in Windows' Temp
        AIMonitor.Downloading.Browser.UseOwnFolders();
        if (e.Args.Contains("--install-web-browser"))
        {   // downloads Playwright's headless Chromium (about 110 MB) for reading web pages; no window
            Shutdown(Services.Web.PageReader.InstallBrowser());
            return;
        }
        Services.Profile.Load(e.Args.FirstOrDefault(a => a.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))?["--profile=".Length..]);
        // every program AI Monitor starts is written to <data>\commands.log
        AIMonitor.Commands.Cmd.LogPath = System.IO.Path.Combine(Services.Paths.Data, "commands.log");
#if DEVTOOLS
        if (Arg(e, "--shootout-refuse-test=") is { } rt)
        {   // test 10: addresses and list entries that aren't approved are refused (no download is started)
            Shutdown(Task.Run(() => Services.Shootout.ShootoutCli.RefuseTestAsync(rt)).GetAwaiter().GetResult());
            return;
        }
        if (Arg(e, "--shootout-inventory=") is { } inv)
        {   // developer check: which engines and models the Shootout finds (read-only; writes one text file)
            Shutdown(Task.Run(() => Services.Shootout.ShootoutCli.InventoryAsync(inv)).GetAwaiter().GetResult());
            return;
        }
#endif
#if DEVTOOLS
        // test modes add and delete chats: never against the real history (they need a --profile with its own data folder)
        if (Services.Profile.UsesRealHistory && e.Args.Any(a => a.StartsWith("--selftest=", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--shootout-test=", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--tour=", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--webtest=", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--hood-test=", StringComparison.OrdinalIgnoreCase) || a.StartsWith("--update-test=", StringComparison.OrdinalIgnoreCase)))
        {
            Console.Error.WriteLine("Tired's AI Monitor: --selftest and --tour need --profile=DIR with its own data folder; they never run on the real chat history.");
            Shutdown(3);
            return;
        }
        if (Arg(e, "--confidence-eval=") is { } ce)
        {   // developer check: quality tasks with word probabilities on; never on the real history (needs a test --profile)
            if (Services.Profile.UsesRealHistory) { Shutdown(3); return; }
            var runs = int.TryParse(Arg(e, "--confidence-runs="), out var cr) ? cr : 3;
            Shutdown(Task.Run(() => Services.ConfidenceEval.RunAsync(ce, runs)).GetAwaiter().GetResult());   // on a worker thread: no UI-thread deadlock
            return;
        }
#endif
        // one window only: a second start (e.g. Start-AI again) just brings the open one to the front
        _mutex = new Mutex(true, MutexName, out var first);
        if (!first)
        {
            // 1 = come to the front; 2 = also start the AI (--start-ai, e.g. the Start-AI shortcut)
            try { using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out); c.Connect(1500); c.WriteByte((byte)(StartAiArg(e) ? 2 : 1)); } catch { }
            Shutdown();
            return;
        }
        base.OnStartup(e);
        // a text box that has nothing to scroll still swallows the mouse wheel, so long pages (Settings) stopped scrolling
        // whenever the pointer was over one: pass the wheel on to the page instead
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.TextBox), UIElement.PreviewMouseWheelEvent,
            new System.Windows.Input.MouseWheelEventHandler(PassWheelOn));
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.PasswordBox), UIElement.PreviewMouseWheelEvent,
            new System.Windows.Input.MouseWheelEventHandler(PassWheelOn));
        // --benchmark: start the benchmark as soon as the AI answers (no confirm box), for scripted runs
        var w = new MainWindow
        {
            AutoBenchmark = e.Args.Any(a => a.Equals("--benchmark", StringComparison.OrdinalIgnoreCase)),
#if DEVTOOLS
            ScreensDir = e.Args.FirstOrDefault(a => a.StartsWith("--screens=", StringComparison.OrdinalIgnoreCase))?["--screens=".Length..],
            SelfTestDir = e.Args.FirstOrDefault(a => a.StartsWith("--selftest=", StringComparison.OrdinalIgnoreCase))?["--selftest=".Length..],
#endif
            // chat view is the default; the dashboard view for --dashboard (and for scripted benchmark runs)
            StartInDashboard = e.Args.Any(a => a.Equals("--dashboard", StringComparison.OrdinalIgnoreCase) || a.Equals("--benchmark", StringComparison.OrdinalIgnoreCase)),
#if DEVTOOLS
            // --tour=DIR: screenshots of the setup screens (use with a test --profile)
            TourDir = Arg(e, "--tour="), TourEngine = Arg(e, "--tour-engine="), TourModel = Arg(e, "--tour-model="), TourChat = e.Args.Contains("--tour-chat"), TourBench = e.Args.Contains("--tour-bench") || Arg(e, "--tour-bench=") != null, TourBenchMode = Arg(e, "--tour-bench="), TourCompare = Arg(e, "--tour-compare="), TourClipboard = e.Args.Contains("--tour-clipboard"), TourResults = e.Args.Contains("--tour-results"), TourPersona = Arg(e, "--tour-persona="),
#endif
            StartRequested = StartAiArg(e),
            OpenShootout = e.Args.Contains("--shootout"),
#if DEVTOOLS
            WebTestDir = Arg(e, "--webtest="), WebTestOnly = Arg(e, "--webtest-only=") ?? "all",
            StrataWatchInTests = e.Args.Contains("--strata-watch"),
            ShootoutTestDir = Arg(e, "--shootout-test="), ShootoutPlanFile = Arg(e, "--shootout-plan="),
            HoodTestDir = Arg(e, "--hood-test="), HoodStay = e.Args.Contains("--hood-stay"),
            UpdateTestDir = Arg(e, "--update-test="), SetupTestDir = Arg(e, "--setup-test="),
#endif
        };
#if DEVTOOLS
        if (w.ScreensDir != null) w.StartInDashboard = true;   // screen runs show the dashboard
        if (w.SelfTestDir != null || w.TourDir != null || w.WebTestDir != null || w.ShootoutTestDir != null || w.HoodTestDir != null || w.UpdateTestDir != null || w.SetupTestDir != null || Environment.GetEnvironmentVariable("AIMONITOR_TEST_ASK") != null) w.ShowActivated = false;   // test modes: don't take focus from whatever the user is doing
#endif
        MainWindow = w;
        w.Show();
        _ = ListenAsync(w);
        SessionEnding += (_, _) => w.SessionIsEnding();   // Windows shutting down: no questions
    }

    static bool StartAiArg(StartupEventArgs e) => e.Args.Any(a => a.Equals("--start-ai", StringComparison.OrdinalIgnoreCase));

    static string? Arg(StartupEventArgs e, string prefix) =>
        e.Args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];

    async Task ListenAsync(MainWindow w)
    {
        while (true)
        {
            try
            {
                using var s = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await s.WaitForConnectionAsync();
                var b = s.ReadByte();
                Dispatcher.Invoke(() => { if (b == 2) w.StartFromSecondLaunch(); else w.BringToFront(); });
            }
            catch { await Task.Delay(1000); }
        }
    }

    static void PassWheelOn(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not FrameworkElement tb) return;
        if (tb is System.Windows.Controls.TextBox t && t.ExtentHeight > t.ViewportHeight + 1) return;   // a box with its own text to scroll keeps the wheel
        e.Handled = true;
        if (System.Windows.Media.VisualTreeHelper.GetParent(tb) is UIElement parent)
            parent.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = tb });
    }

    protected override void OnExit(ExitEventArgs e) { _mutex?.Dispose(); base.OnExit(e); }

    /// <summary>Unexpected errors go to <data>\error.log and a message, instead of closing the window.</summary>
    public App()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            LogError("ui", e.Exception);
            e.Handled = true;
            try { MessageBox.Show(MainWindow, "Something went wrong: " + e.Exception.Message + "\n\nDetails are in " + Path.Combine(Services.Paths.Data, "error.log") + ".", "Tired's AI Monitor"); } catch { }
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { LogError("task", e.Exception); e.SetObserved(); };
    }

    public static void LogError(string where, Exception ex)
    {
        try { File.AppendAllText(Path.Combine(Services.Paths.Data, "error.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{where}] {ex}\n\n"); } catch { }
    }
}
