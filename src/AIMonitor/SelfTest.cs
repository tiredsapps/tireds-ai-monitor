using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIMonitor.Services;
using AIMonitor.Services.Engines;

namespace AIMonitor;

/// <summary>Test aid (--selftest=DIR): the app drives its own chat (no mouse or keyboard taken over) and saves a
/// picture of its window at each step, plus a log. Used to prove the chat works; never runs otherwise.</summary>
public partial class MainWindow
{
    public string? SelfTestDir { get; set; }
    readonly StringBuilder _log = new();

    void Log(string s) { _log.AppendLine($"{DateTime.Now:HH:mm:ss.fff}  {s}"); File.WriteAllText(Path.Combine(SelfTestDir!, "selftest.txt"), _log.ToString()); }

    async Task SnapAsync(string name)
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var root = (FrameworkElement)Content;
        root.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        var bmp = new RenderTargetBitmap((int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(SelfTestDir!, name + ".png"));
        enc.Save(fs);
        Log("screenshot " + name);
    }

    /// <summary>The first persona of these that exists in the persona folder (the profile's own names, then the starter set).</summary>
    string Pick(params string[] names) => names.FirstOrDefault(n => _personas.Any(p => p.Name == n)) ?? "none";

    const string SampleFile = """
        /// <summary>Reads persona folders.</summary>
        public static class PersonaStore
        {
            public static List<string> Names(string dir) => Directory.GetDirectories(dir).Select(Path.GetFileName).Where(n => n != null && !n.StartsWith("_")).Select(n => n!).ToList();
            public static string Prompt(string dir, string name) => File.ReadAllText(Path.Combine(dir, name, "system.txt"));
        }
        """;

    void PickPersona(string name)
    {
        foreach (RadioButton rb in PersonaBar.Children) if (((Persona)rb.Tag).Name == name) rb.IsChecked = true;
        Log($"persona -> {name}");
    }

    async Task<string> LastStatsAsync()
    {
        await Task.Delay(300);
        var last = MsgPanel.Children.OfType<Border>().LastOrDefault();
        var s = last?.Child is StackPanel sp ? sp.Children.OfType<TextBlock>().LastOrDefault()?.Text : null;
        return s ?? "";
    }

    /// <summary>--tour=DIR: screenshots of the setup screens (wizard steps, persona editor making a persona, settings), then close.
    /// Uses a test profile (--profile) so nothing of the real setup is touched.</summary>
    public string? TourDir { get; set; }

    async Task RunTourAsync()
    {
        SelfTestDir = TourDir;
        Directory.CreateDirectory(TourDir!);
        Log("tour start, profile " + Profile.Dir);
        // a profile that is already set up (e.g. the user's own): no wizard, and nothing is written into its persona folder
        var fresh = !Profile.S.SetupDone;
        if (fresh)
        {
        ShowWizard();
        for (int i = 0; i < 80 && _wzFound.Count == 0; i++) await Task.Delay(250);
        await Task.Delay(800);
        Log("found: " + string.Join("; ", _wzFound.Select(d => $"{d.Name} {d.Version} at {d.BaseUrl} ({d.ModelCount} models)")));
        await SnapAsync("tour-1-wizard-scan");
        // pick the engine named by --tour-engine=Kind if given, else keep the default pick
        if (TourEngine != null && _wzFound.FirstOrDefault(d => d.Kind.Equals(TourEngine, StringComparison.OrdinalIgnoreCase)) is { } want) _wzEngine = want;
        _wzStep = 1; await WzShowAsync(); await Task.Delay(1500);
        Log($"engine picked: {_wzEngine}; model: {_wzModel}");
        await SnapAsync("tour-2-wizard-model");
        _wzStep = 2; await WzShowAsync(); await Task.Delay(300);
        await SnapAsync("tour-3-wizard-gpu");
        _wzStep = 3; await WzShowAsync(); await Task.Delay(300);
        await SnapAsync("tour-4-wizard-benchmark");
        _wzQuickBench = false; _wzStep = 4; await WzShowAsync(); await Task.Delay(300);
        await SnapAsync("tour-5-wizard-done");
        await WzFinishAsync();
        await Task.Delay(2500);
        await SnapAsync("tour-6-chat-after-setup");
        }

        if (fresh)
        {   // persona editor: make a new persona from scratch
        ShowPersonaEditor(null);
        await Task.Delay(300);
        await SnapAsync("tour-7-personas-list");
        PeNew_Click(this, new RoutedEventArgs());
        PeName.Text = "chef"; PeLabel.Text = "Chef"; PeRole.Text = "cooking: recipes, swaps, timings"; PeTemp.Text = "0.6"; PeTopP.Text = "0.9"; PeBudget.Text = "1500";
        PePrompt.Text = "You are a practical home-cooking helper.\n\nHow to answer:\n- Give recipes as a short ingredient list, then numbered steps with times and temperatures.\n- Offer one easy swap for anything hard to find.\n- Say plainly when something is a food-safety issue (undercooked meat, leaving food out).\n";
        await Task.Delay(200);
        await SnapAsync("tour-8-persona-new-filled");
        PeSave_Click(this, new RoutedEventArgs());
        await Task.Delay(300);
        Log("persona editor: " + PeStatus.Text);
        await SnapAsync("tour-9-persona-saved");
        PersonaClose_Click(this, new RoutedEventArgs());
        Log("persona pills now: " + string.Join(", ", _personas.Select(p => p.Name)));
        await Task.Delay(300);
        await SnapAsync("tour-10-chat-with-new-persona");
        }
        else { ShowView(chat: true); await Task.Delay(2500); Log($"existing setup: {EngineTitle} at {_engine?.BaseUrl}, model {_model}, personas: {string.Join(", ", _personas.Select(p => p.Name))}"); await SnapAsync("tour-6-chat-existing-setup"); }

        Settings_Click(this, new RoutedEventArgs());
        await Task.Delay(300);
        await SnapAsync("tour-11-settings");
        SetAdult.BringIntoView(); await Task.Delay(300);
        await SnapAsync("tour-11b-settings-images");
        SetScroll.ScrollToEnd(); await Task.Delay(300);
        await SnapAsync("tour-11c-settings-about");
        SettingsClose_Click(this, new RoutedEventArgs());

        if (TourChat)
        {   // one short chat with the new persona, and the dashboard while it's fresh
            PickPersona(TourPersona ?? "chef");
            Input.Text = TourPersona == null ? "Give me a 3-ingredient pancake recipe. Keep it short." : "In two sentences: who are you, and what can you help me with?";
            var send = SendAsync();
            for (int i = 0; i < 100 && !_appStreaming; i++) await Task.Delay(100);
            await Task.Delay(1500); await SnapAsync("tour-12-chat-writing");
            await send;
            Log("chat stats: " + await LastStatsAsync());
            await SnapAsync("tour-13-chat-answer");
            ShowView(chat: false); await Task.Delay(1500);
            await SnapAsync("tour-14-dashboard");
        }
        if (TourBench)
        {   // the benchmark on this engine (speed, quality or both), then the results screens and the share images
            for (int i = 0; i < 1500 && !(_live.Up && _model.Length > 0); i++) await Task.Delay(400);   // an engine the app is starting: wait for it
            if (!_live.Up || _model.Length == 0) { Log("benchmark skipped: the engine isn't running (add --start-ai to start it)"); Close(); return; }
            Log($"benchmark start ({TourBenchMode ?? "speed"}) on {EngineTitle}, model {_model}");
            ScreensDir = TourDir;
            ShowStartPanel();
            (TourBenchMode switch { "quality" => ModeQuality, "both" => ModeBoth, _ => ModeSpeed }).IsChecked = true;
            await Task.Delay(300); await ShotAsync("bench-0-start");
            var bench = StartBenchmarkAsync(ask: false, mode: TourBenchMode ?? "speed");
            for (int i = 0; i < 200 && !OvProgress.Text.StartsWith("Quality", StringComparison.Ordinal) && !bench.IsCompleted; i++) await Task.Delay(1000);
            if (!bench.IsCompleted) { await Task.Delay(1500); await ShotAsync("bench-1-running"); }
            await bench;
            var run = _store.Runs(1).FirstOrDefault();
            Log($"benchmark done: run #{run?.Id} status {run?.Status} · {OvProgress.Text}");
            if (run != null) { ShowRun(run.Id); await SaveScreensAsync(run.Id); await QualityScreensAsync(run.Id); }
            Log("results screens saved");
        }
        if (TourResults && !TourBench && _store.Runs(1).FirstOrDefault() is { } lastRun)
        {   // redraw the latest run's results screens (no new benchmark)
            ScreensDir = TourDir; ShowView(chat: false); ShowOverlay(); ShowRun(lastRun.Id); await SaveScreensAsync(lastRun.Id); await QualityScreensAsync(lastRun.Id);
            Log($"results screens for run #{lastRun.Id} saved");
        }
        Log("tour done");
        Close();
    }
    public string? TourEngine { get; set; }
    public string? TourModel { get; set; }
    public bool TourChat { get; set; }
    public bool TourBench { get; set; }
    public string? TourBenchMode { get; set; }   // speed | quality | both
    public bool TourResults { get; set; }
    public string? TourPersona { get; set; }

    async Task RunSelfTestAsync()
    {
        Directory.CreateDirectory(SelfTestDir!);
        Log("self-test start");
        var existingChats = _store.Chats().Select(c => c.Id).ToHashSet();
        for (int i = 0; i < 600 && !_live.Up; i++) await Task.Delay(500);   // a big model can take minutes to load (--start-ai)
        for (int i = 0; i < 20 && _model.Length == 0; i++) await Task.Delay(500);
        Log($"engine: {EngineTitle} at {_engine?.BaseUrl}, model {_model}");
        if (!_live.Up) { Log("AI not running: stop"); return; }
        ShowView(chat: true);
        NewChat_Click(this, new RoutedEventArgs());

        // 1. a real coding question with a coder persona; snapshots while it writes (side dials live) and after
        PickPersona(Pick(_personas.Select(p => p.Name).Where(n => n.EndsWith("coder")).Append("coder").ToArray()));
        ThinkToggle.IsChecked = false;
        Input.Text = "Write a C# method that checks whether a string is a palindrome, ignoring case and spaces. Show the code and a short usage example, then explain it in two sentences.";
        var send = SendAsync();
        for (int i = 0; i < 40 && !_appStreaming; i++) await Task.Delay(100);
        await Task.Delay(700); await SnapAsync("1-chat-while-writing");
        await send;
        Log("answer 1 stats: " + await LastStatsAsync());
        await SnapAsync("2-chat-answer-code");

        // 2. persona switch: same chat, ask who it is, as the first persona then "no persona"
        PickPersona(Pick(_personas.Select(p => p.Name).Where(n => n != "none").Take(1).Append("assistant").ToArray()));
        Input.Text = "In one or two sentences: who are you and what do you usually help me with?";
        await SendAsync();
        Log("answer 2 (first persona) stats: " + await LastStatsAsync());
        PickPersona("none");
        Input.Text = "Same question again, in one or two sentences: who are you and what do you usually help me with?";
        await SendAsync();
        Log("answer 3 (no persona) stats: " + await LastStatsAsync());
        await SnapAsync("3-persona-switch");

        // 3. Stop mid-answer
        NewChat_Click(this, new RoutedEventArgs());
        PickPersona("none");
        Input.Text = "Write a long story (at least 2,000 words) about a lighthouse keeper who repairs an old radio.";
        send = SendAsync();
        for (int i = 0; i < 40 && !_appStreaming; i++) await Task.Delay(100);
        await Task.Delay(1500);
        Log("pressing Stop");
        Stop_Click(this, new RoutedEventArgs());
        await send;
        await Task.Delay(800);
        var after = await _engine!.ReadLiveAsync(_model, CancellationToken.None);
        Log($"after Stop: engine state = {after.State}, app streaming = {_appStreaming}, last app record finish = {_lastApp?.Finish}, output tokens = {_lastApp?.OutputTokens}");
        Log("answer 4 (stopped) stats: " + await LastStatsAsync());
        await SnapAsync("4-stopped");

        // 3b. a long reply, to the end: streaming keeps up and the whole answer is saved and shown
        NewChat_Click(this, new RoutedEventArgs());
        PickPersona("none");
        Input.Text = "Write a detailed guide of about 1,200 words on caring for a sourdough starter: feeding, schedules, storage, reviving a neglected one, and five common problems with fixes. Use headings and lists.";
        var longSw = System.Diagnostics.Stopwatch.StartNew();
        await SendAsync();
        var longText = _chatId is long lc ? _store.Messages(lc).LastOrDefault()?.Content ?? "" : "";
        Log($"answer 4b (long reply) in {longSw.Elapsed.TotalSeconds:0} s, saved {longText.Length} chars / about {longText.Split((char[])null!, StringSplitOptions.RemoveEmptyEntries).Length} words, stats: " + await LastStatsAsync());
        await SnapAsync("4b-long-reply");

        // 4. attach a file (our own source file) and ask about it
        NewChat_Click(this, new RoutedEventArgs());
        PickPersona(Pick(_personas.Select(p => p.Name).Where(n => n.EndsWith("coder")).Append("coder").ToArray()));
        var file = Path.Combine(SelfTestDir!, "sample-Personas.cs");
        File.WriteAllText(file, SampleFile);
        var attachTask = AttachPathAsync(file);
        await attachTask;
        await SnapAsync("5-attached-token-count");
        Log($"attached {Path.GetFileName(file)}: {_attach?.tokens} tokens (exact: {_attach?.exact})");
        Input.Text = "What does this file do? Answer in three short bullet points.";
        await SendAsync();
        Log("answer 5 (attachment) stats: " + await LastStatsAsync());
        await SnapAsync("6-attachment-answer");

        // 5. thinking on (only where the engine has a switch for it)
        if (_engine!.Caps.ThinkingToggle) {
        ThinkToggle.IsChecked = true;
        Input.Text = "A shop sells pens at 3 for $2. How much do 18 pens cost? Give just the answer and one line of working.";
        await SendAsync();
        Log("answer 6 (thinking on) stats: " + await LastStatsAsync());
        await SnapAsync("7-thinking");
        ThinkToggle.IsChecked = false;
        }

        // 6. history list after the test
        ReloadChatList();
        await SnapAsync("8-history");
        // remove the chats this test made, so they don't clutter the real history
        foreach (var c in _store.Chats().Where(c => !existingChats.Contains(c.Id))) _store.DeleteChat(c.Id);
        NewChat_Click(this, new RoutedEventArgs()); ReloadChatList();
        Log("self-test done (its test chats were deleted)");
    }
}
