using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AIMonitor.Services;
using AIMonitor.Services.Engines;

namespace AIMonitor;

/// <summary>First-run wizard (scan → engine/model → graphics card → quick benchmark → chat), Settings and the persona editor.</summary>
public partial class MainWindow
{
    // ======================= wizard =======================
    int _wzStep;
    List<DetectedEngine> _wzFound = new();
    DetectedEngine? _wzEngine;
    string _wzModel = "";
    bool _wzQuickBench;
    bool _wzNoEngine;                 // SKIP SETUP on step 1: only the extras (web reader, Workspace), then done
    CancellationTokenSource? _wzCts;
    const int WzSteps = 6;
    const int WzExtras = 3, WzBench = 4, WzDone = 5;

    public void ShowWizard()
    {
        _wzStep = 0; _wzEngine = null; _wzModel = ""; _wzQuickBench = false; _wzNoEngine = false;
        WizardOverlay.Visibility = Visibility.Visible;
        _ = WzShowAsync();
    }

    void WzBack_Click(object s, RoutedEventArgs e)
    {
        if (_wzStep == 0) return;
        if (_wzNoEngine) { _wzNoEngine = false; _wzStep = 0; } else _wzStep--;
        _ = WzShowAsync();
    }
    void WzSkip_Click(object s, RoutedEventArgs e)
    {
        if (_wzStep == WzBench) { _wzQuickBench = false; _wzStep = WzDone; _ = WzShowAsync(); return; }
        if (_wzStep == 0 && !_wzNoEngine) { _wzNoEngine = true; _wzStep = WzExtras; _ = WzShowAsync(); return; }   // the extras still work without an engine
        WzCloseWithoutEngine();
    }

    /// <summary>Skip setup altogether: keep whatever is set now.</summary>
    void WzCloseWithoutEngine()
    {
        _wzCts?.Cancel(); WizardOverlay.Visibility = Visibility.Collapsed;
        Profile.S.SetupDone = true; Profile.Save();
        InitWorkspace();
    }

    async void WzNext_Click(object s, RoutedEventArgs e)
    {
        switch (_wzStep)
        {
            case 0 when _wzEngine == null:
                WzText.Text = _wzFound.Count == 0
                    ? "No engine yet: install and start one of the engines below, load a model in it, then press SCAN AGAIN. Or press SKIP SETUP to look around first."
                    : "Pick one of the engines found, or type its address and press CHECK.";
                return;
            case 1 when _wzModel.Length == 0: WzText.Text = "Pick a model first."; return;
            case WzExtras when _wzNoEngine: WzCloseWithoutEngine(); return;
            case WzBench: _wzQuickBench = true; break;
            case WzDone: await WzFinishAsync(); return;
        }
        _wzStep++;
        await WzShowAsync();
    }

    static TextBlock T(string text, double size = 15, string color = "#DCEEFF", bool wrap = true) =>
        new() { Text = text, FontSize = size, Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)), TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };

    /// <summary>A neon card button (engine or model choice).</summary>
    Border Card(string title, string sub, bool selected, Action onClick, string? badge = null)
    {
        var sp = new StackPanel();
        var top = new DockPanel();
        if (badge != null)
        {
            var b = T(badge, 12, "#05070F", false); b.FontFamily = new FontFamily("Bahnschrift");
            var bb = new Border { Child = b, Background = Neon.B(Neon.Green), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(bb, Dock.Right); top.Children.Add(bb);
        }
        var t = T(title, 19, "#EAFFFF", false); t.FontFamily = new FontFamily("Bahnschrift"); top.Children.Add(t);
        sp.Children.Add(top);
        if (sub.Length > 0) sp.Children.Add(T(sub, 13, "#7F9BB8"));
        var card = new Border
        {
            Child = sp, CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 10, 16, 10), Margin = new Thickness(0, 0, 0, 10), Cursor = Cursors.Hand,
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = selected ? Neon.B(Neon.Cyan) : Neon.B(Neon.Cyan, 0.3),
            Background = selected ? Neon.B(Neon.Cyan, 0.14) : Neon.B(Neon.Cyan, 0.04),
        };
        if (selected) card.Effect = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 0, BlurRadius = 18, Color = Neon.Cyan, Opacity = 0.6 };
        card.MouseLeftButtonUp += (_, _) => onClick();
        return card;
    }

    async Task WzShowAsync()
    {
        _wzCts?.Cancel(); _wzCts = new CancellationTokenSource(); var ct = _wzCts.Token;
        WzStep.Text = _wzNoEngine ? "EXTRAS (OPTIONAL)" : $"STEP {_wzStep + 1} OF {WzSteps}";
        WzBack.Visibility = _wzStep > 0 ? Visibility.Visible : Visibility.Hidden;
        WzSkip.Visibility = _wzStep is 0 or WzBench ? Visibility.Visible : Visibility.Collapsed;
        WzSkip.Content = _wzStep == WzBench ? "NO THANKS" : "SKIP SETUP";
        WzNext.Content = _wzStep switch { WzExtras when _wzNoEngine => "DONE", WzBench => "RUN QUICK BENCHMARK", WzDone => "START CHATTING", _ => "NEXT" };
        var body = new StackPanel();
        WzBody.Content = body;
        switch (_wzStep)
        {
            case 0:
                WzTitle.Text = "Find your AI engine";
                WzText.Text = "Tired's AI Monitor looks for AI engines running on this PC (127.0.0.1 only; nothing leaves your computer).";
                var status = T("Scanning ports " + string.Join(", ", Detector.Ports) + "…", 14, "#7FF3FF");
                body.Children.Add(status);
                var list = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
                body.Children.Add(list);
                var hintRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
                var keyHint = T("API key (only if needed)", 13, "#7F9BB8", false); keyHint.Width = 290; keyHint.Margin = new Thickness(10, 0, 0, 0);
                DockPanel.SetDock(keyHint, Dock.Right); hintRow.Children.Add(keyHint);
                hintRow.Children.Add(T("Or type its address:", 13, "#7F9BB8", false));
                body.Children.Add(hintRow);
                var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                var check = new Button { Content = "CHECK", Style = (Style)FindResource("GhostButton"), Margin = new Thickness(10, 0, 0, 0) };
                var key = new PasswordBox { Width = 180, Margin = new Thickness(10, 0, 0, 0), Background = Neon.B(Color.FromRgb(5, 11, 24), 0.7), Foreground = Neon.B(Neon.Cyan), BorderBrush = Neon.B(Neon.Cyan, 0.3), Padding = new Thickness(8, 6, 8, 6), ToolTip = "API key (optional)" };
                var url = new TextBox { Style = (Style)FindResource("InputBox"), Tag = "http://127.0.0.1:8080", Text = _wzEngine != null && !_wzFound.Contains(_wzEngine) ? _wzEngine.BaseUrl : "" };
                DockPanel.SetDock(check, Dock.Right); DockPanel.SetDock(key, Dock.Right);
                row.Children.Add(check); row.Children.Add(key); row.Children.Add(url);
                body.Children.Add(row);
                var checkNote = T("", 13, "#9FC4E8"); body.Children.Add(checkNote);
                void Fill()
                {
                    list.Children.Clear();
                    foreach (var d in _wzFound)
                        list.Children.Add(Card(d.Name + (d.Version.Length > 0 ? "  " + d.Version : ""), $"{d.BaseUrl} · {d.ModelCount} model{(d.ModelCount == 1 ? "" : "s")}" + (d.Note.Length > 0 ? " · " + d.Note : ""),
                            _wzEngine == d, () => { _wzEngine = d; Fill(); }, "FOUND"));
                }
                check.Click += async (_, _) =>
                {
                    var u = url.Text.Trim(); if (u.Length == 0) return;
                    if (!u.Contains("://")) u = "http://" + u;
                    checkNote.Text = "Checking " + u + "…";
                    var d = await Detector.IdentifyAsync(u, ct, key.Password);
                    if (d == null) { checkNote.Text = "Nothing answered at " + u + ". Is the engine running, and is the port right?"; return; }
                    if (key.Password.Length > 0) Profile.S.ApiKey = key.Password;
                    if (!_wzFound.Any(x => x.BaseUrl == d.BaseUrl)) _wzFound.Add(d);
                    _wzEngine = _wzFound.First(x => x.BaseUrl == d.BaseUrl);
                    checkNote.Text = $"Found {d.Name} at {d.BaseUrl}."; Fill();
                };
                Fill();
                try
                {
                    var found = await Detector.ScanAsync(ct);
                    if (ct.IsCancellationRequested) return;
                    foreach (var d in found) if (!_wzFound.Any(x => x.BaseUrl == d.BaseUrl)) _wzFound.Add(d);
                    // keep the current choice; else the engine already in settings; else the first found
                    _wzEngine ??= _wzFound.FirstOrDefault(d => d.BaseUrl.TrimEnd('/') == Profile.S.BaseUrl.TrimEnd('/')) ?? _wzFound.FirstOrDefault();
                    status.Text = _wzFound.Count == 0
                        ? "No AI engine is running on this PC yet. Tired's AI Monitor doesn't include one: it watches and chats with the engine you install."
                        : $"Found {_wzFound.Count} engine{(_wzFound.Count == 1 ? "" : "s")}. Pick the one to use:";
                    Fill();
                    if (_wzFound.Count == 0) WzGetEngine(list);
                }
                catch (OperationCanceledException) { }
                break;

            case 1:
                WzTitle.Text = "Pick a model";
                WzText.Text = $"Models {_wzEngine!.Name} has at {_wzEngine.BaseUrl}:";
                var loading = T("Loading the list…", 14, "#7FF3FF"); body.Children.Add(loading);
                var engine = Engines.Create(_wzEngine.Kind, _wzEngine.BaseUrl, Profile.S.ApiKey);
                List<ModelEntry> models;
                try { models = await engine.ListModelsAsync(ct); } catch (Exception ex) { loading.Text = "Couldn't list the models: " + ex.Message; return; }
                if (ct.IsCancellationRequested) return;
                body.Children.Remove(loading);
                if (models.Count == 0) { body.Children.Add(T("This engine has no models yet. Load or download one in it, then press BACK and NEXT.", 15)); return; }
                // embedding models can't chat: list them last and never pick one by default
                static bool Embed(ModelEntry m) => (m.Id + " " + m.Family).Contains("embed", StringComparison.OrdinalIgnoreCase) || (m.Family ?? "").Contains("bert", StringComparison.OrdinalIgnoreCase);
                models = models.OrderBy(Embed).ToList();
#if DEVTOOLS
                if (TourModel != null && models.Any(m => m.Id == TourModel)) _wzModel = TourModel;
#endif
                if (_wzModel.Length == 0 || !models.Any(m => m.Id == _wzModel))
                    _wzModel = models.Any(m => m.Id == Profile.S.Model) ? Profile.S.Model : (models.FirstOrDefault(m => !Embed(m)) ?? models[0]).Id;
                var mlist = new StackPanel(); body.Children.Add(mlist);
                void FillModels()
                {
                    mlist.Children.Clear();
                    foreach (var m in models)
                    {
                        var sub = string.Join(" · ", new[] { m.Family, m.ParamSize, m.Quant, m.SizeBytes is long b ? $"{b / 1073741824.0:0.0} GB" : null, Embed(m) ? "embedding model (can't chat)" : null }.Where(x => !string.IsNullOrEmpty(x)));
                        mlist.Children.Add(Card(Engines.ShortModel(m.Name.Length > 0 ? m.Name : m.Id), sub, m.Id == _wzModel, () => { _wzModel = m.Id; FillModels(); }));
                    }
                }
                FillModels();
                break;

            case 2:
                WzTitle.Text = "Your graphics card";
                WzText.Text = "Tired's AI Monitor reads the card the safe way: NVIDIA's own library for NVIDIA cards, Windows' built-in counters for AMD and Intel. No drivers are installed.";
                var g = _gpu;
                if (g == null)
                    body.Children.Add(Card("No graphics card readings", "Tired's AI Monitor will show CPU and RAM only. That's normal when the AI runs on the processor.", true, () => { }));
                else
                {
                    var have = new List<string>();
                    if (g.Util != null) have.Add("load"); if (g.VramTotal != null) have.Add("memory"); if (g.CoreTemp != null) have.Add("temperature");
                    if (g.Power != null) have.Add("power"); if (g.CoreClock != null) have.Add("clock"); if (g.FanPct != null) have.Add("fan");
                    body.Children.Add(Card(g.Name, $"{g.Vendor} driver {g.Driver}" + (g.VramTotal is long vt ? $" · {vt / 1073741824.0:0} GB" : "") + $" · read via {g.SourceName}", true, () => { }, "FOUND"));
                    body.Children.Add(T("Dials it can show: " + string.Join(", ", have) + ".", 14, "#9FC4E8"));
                    if (g.CoreTemp == null) body.Children.Add(T("Temperature isn't available without a driver for this card, so that dial is hidden.", 13, "#7F9BB8"));
                }
                break;

            case WzExtras:
                WzTitle.Text = "Extras (optional)";
                WzText.Text = (_wzNoEngine ? "No engine yet, but these work without one. " : "") +
                              "Both are optional and can be added or removed later in Settings. Skip them with " + (_wzNoEngine ? "DONE." : "NEXT.");
                body.Children.Add(WebReaderCard());
                body.Children.Add(WorkspaceCard());
                break;

            case WzBench:
                WzTitle.Text = "Quick benchmark (optional)";
                WzText.Text = "About a minute: two prompt sizes (500 and 20K tokens), one cold and one warm run each, 256-token answers. " +
                              "It shows how fast your setup reads and writes. Sizes your model can't hold are skipped. You can run the full benchmark later.";
                body.Children.Add(T($"Engine: {_wzEngine!.Name} at {_wzEngine.BaseUrl}\nModel: {_wzModel}", 15, "#DCEEFF"));
                break;

            case WzDone:
                WzTitle.Text = "All set";
                WzText.Text = _wzQuickBench ? "The quick benchmark starts when you press START. Chat opens when it's done." : "Your chat is ready.";
                body.Children.Add(T($"Engine  {_wzEngine!.Name} · {_wzEngine.BaseUrl}\nModel   {_wzModel}\nCard    {(_gpu?.Name is { Length: > 0 } n ? n : "none (CPU and RAM only)")}\nPersonas  {PersonaStore.Folder}", 15, "#DCEEFF"));
                body.Children.Add(T("Change any of this later in Settings (the ⚙ button). Settings > Run setup again brings this back.", 13, "#7F9BB8"));
                break;
        }
    }

    /// <summary>The engines people can install (official pages only), shown when the scan finds none, plus SCAN AGAIN.</summary>
    static readonly (string name, string what, string url)[] GetEngines =
    {
        ("Ollama", "The easiest start. Install it, then download a model in its app (or type  ollama pull llama3.2  in a terminal).", "https://ollama.com/download"),
        ("LM Studio", "An app with a model browser. Download a model, load it, then start its local server.", "https://lmstudio.ai"),
        ("llama.cpp", "For a GGUF model file you already have: download a release and run  llama-server -m your-model.gguf", "https://github.com/ggml-org/llama.cpp/releases"),
        ("Strata", "A fast engine for large models on NVIDIA cards; its  strata launch  command picks and downloads a model.", "https://github.com/Niko1221/Strata"),
        ("Basalt", "For NVIDIA RTX 50-series cards only; runs its own .basalt model packs.", "https://github.com/jesdga95/basalt"),
    };

    void WzGetEngine(System.Windows.Controls.Panel list)
    {
        var head = T("GET AN ENGINE  (click one to open its official website)", 13, "#7FF3FF", false); head.Margin = new Thickness(0, 14, 0, 6);
        list.Children.Add(head);
        foreach (var (name, what, url) in GetEngines)
            list.Children.Add(Card(name, what + "\n" + url, false, () => OpenInBrowser(url), "OFFICIAL SITE"));
        list.Children.Add(T("Or press SKIP SETUP and open the 🏁 Shootout: it can download llama.cpp and a small model from its approved list (you confirm every download) and find your fastest setup.", 13, "#9FC4E8"));
        var again = new Button { Content = "SCAN AGAIN", Style = (Style)FindResource("GhostButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        again.Click += (_, _) => { if (_wzStep == 0) _ = WzShowAsync(); };
        list.Children.Insert(0, again);
    }

    async Task WzFinishAsync()
    {
        var s = Profile.S;
        s.EngineKind = _wzEngine!.Kind; s.BaseUrl = _wzEngine.BaseUrl; s.Model = _wzModel; s.SetupDone = true;
        Profile.Save();
        ConnectEngine();
        WizardOverlay.Visibility = Visibility.Collapsed;
        await TickAsync();
        if (_wzQuickBench) { for (int i = 0; i < 20 && !_live.Up; i++) await Task.Delay(250); await StartBenchmarkAsync(ask: false, quick: true); }
        else ShowView(chat: true);
    }

    // ======================= settings =======================
    void Settings_Click(object s, RoutedEventArgs e)
    {
        var st = Profile.S;
        SetEngine.Text = _engine == null ? "No engine set." : $"{EngineTitle} at {_engine.BaseUrl}\nModel: {(_model.Length > 0 ? _model : "(the engine's own)")}" + (st.ApiKeyProtected != null ? "\nAPI key: saved (encrypted for your Windows account)" : "");
        SetPersonaFolder.Text = st.PersonaFolder;
        SetIdentity.Text = st.IdentityLine;
        SetGpuNow.Text = _gpu == null ? "No card readings (CPU and RAM only)." : $"{_gpu.Name} · {_gpu.Vendor} driver {_gpu.Driver} · read via {_gpu.SourceName}";
        SetGpuPills.Children.Clear();
        foreach (var (k, label) in new[] { ("auto", "auto"), ("nvml", "NVIDIA (NVML)"), ("windows", "Windows counters"), ("none", "none") })
        {
            var rb = new RadioButton { Content = label, Tag = k, GroupName = "gpusrc", Style = (Style)FindResource("SizePill"), Margin = new Thickness(0, 0, 8, 0), IsChecked = string.Equals(st.GpuSource, k, StringComparison.OrdinalIgnoreCase) };
            SetGpuPills.Children.Add(rb);
        }
        SetStopPills.Children.Clear();
        foreach (var (k, label) in new[] { ("off", "leave the AI running"), ("started", "stop it if Tired's AI Monitor started it"), ("always", "always stop it") })
            SetStopPills.Children.Add(new RadioButton { Content = label, Tag = k, GroupName = "stoponclose", Style = (Style)FindResource("SizePill"), Margin = new Thickness(0, 0, 8, 0),
                IsChecked = string.Equals(st.StopOnClose, k, StringComparison.OrdinalIgnoreCase) });
        SetStartCmd.Text = st.StartCommand; SetStopCmd.Text = st.StopCommand;
        SetConfOn.IsChecked = st.ConfidenceOn;
        SetConfNote.Text = _engine == null ? "" : _noProbs.Contains(EngineKey)
            ? $"{EngineTitle} didn't send word probabilities when asked, so the meter can't work with it (nothing is guessed)."
            : _engine is StrataEngine ? "Off by default: asking Strata for word probabilities slows writing by about a quarter (measured 187 → 139 tok/s on a 35B model). Drafting stays on."
            : $"Works if {EngineTitle} sends word probabilities (logprobs); if it doesn't, Tired's AI Monitor says so after the first answer and turns the meter off for it. It may slow writing.";
        SetConfPills.Children.Clear();
        foreach (var (k, label) in new[] { ("relaxed", "relaxed (only very unsure)"), ("normal", "normal"), ("strict", "strict (more marks)") })
            SetConfPills.Children.Add(new RadioButton { Content = label, Tag = k, GroupName = "confsens", Style = (Style)FindResource("SizePill"), Margin = new Thickness(0, 0, 8, 0), IsChecked = st.ConfidenceSensitivity == k });
        SetWebDefault.IsChecked = st.WebOnByDefault;
        SetSearchPills.Children.Clear();
        foreach (var (k, label) in new[] { ("searxng", "SearXNG on this PC (free, private)"), ("brave", "Brave Search API (your key)") })
            SetSearchPills.Children.Add(new RadioButton { Content = label, Tag = k, GroupName = "searchbe", Style = (Style)FindResource("SizePill"), Margin = new Thickness(0, 0, 8, 0), IsChecked = st.SearchBackend == k });
        SetSearxUrl.Text = st.SearxUrl; SetSearxCmd.Text = st.SearxStartCommand;
        SetWebReader.Children.Clear(); SetWebReader.Children.Add(WebReaderCard());
        SetWorkspace.Children.Clear(); SetWorkspace.Children.Add(WorkspaceCard());
        SetBraveKey.Password = st.BraveKey;
        SetImageNow.Text = _imageMaker == null ? "Making pictures: no image engine found (SwarmUI, ComfyUI or Automatic1111 on this PC), so the 🎨 button is hidden."
                                               : $"Making pictures: {_imageMaker.Name} at {_imageMaker.Url}" + (st.ImageModel.Length > 0 ? $" · model {st.ImageModel}" : " · model picked automatically (fast ones first)");
        SetImagePills.Children.Clear();
        foreach (var (k, label) in new[] { ("auto", "find it"), ("SwarmUI", "SwarmUI"), ("ComfyUI", "ComfyUI"), ("A1111", "Automatic1111"), ("none", "off") })
            SetImagePills.Children.Add(new RadioButton { Content = label, Tag = k, GroupName = "imgeng", Style = (Style)FindResource("SizePill"), Margin = new Thickness(0, 0, 8, 0), IsChecked = st.ImageEngine == k });
        SetImageCmd.Text = st.ImageStartCommand;
        SetFreeAi.IsChecked = st.FreeAiForImages;
        _adultLoading = true; SetAdult.IsChecked = st.AllowAdultContent; _adultLoading = false; AdultLabel();
        SetAdultNote.Text = Services.Images.ImageRules.Plain;
        LoadUpdateSettings();
        SetAbout.Text = $"Tired's AI Monitor {UpdateCheck.Shown} by Tired's. Free software under the GNU General Public License, version 3 (GPLv3), "
            + "with NO WARRANTY. The About screen has the licence, the third-party notices, the known issues and the picture rules.";
        SetData.Text = $"Settings: {Path.Combine(Profile.Dir, "settings.json")}\nChats and benchmark history: {Paths.Data}\nExported cards: {Paths.Exports}";
        SettingsOverlay.Visibility = Visibility.Visible;
    }

    void SettingsClose_Click(object s, RoutedEventArgs e) => SettingsOverlay.Visibility = Visibility.Collapsed;

    void SettingsSave_Click(object s, RoutedEventArgs e)
    {
        var st = Profile.S;
        if (!SaveUpdateSettings()) { SetUpdateRepo.BringIntoView(); return; }
        var folder = SetPersonaFolder.Text.Trim();
        if (folder.Length > 0 && !Directory.Exists(folder))
        {
            if (MessageBox.Show(this, $"{folder} doesn't exist. Create it (with the starter personas)?", "Tired's AI Monitor", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            Directory.CreateDirectory(folder);
        }
        st.PersonaFolder = folder;
        st.IdentityLine = SetIdentity.Text.Trim();
        var gpu = SetGpuPills.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "auto";
        var gpuChanged = !string.Equals(gpu, st.GpuSource, StringComparison.OrdinalIgnoreCase);
        st.GpuSource = gpu;
        st.StopOnClose = SetStopPills.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "started";
        st.StartCommand = SetStartCmd.Text.Trim(); st.StopCommand = SetStopCmd.Text.Trim();
        if (st.StopOnClose == "always" && st.StopCommand.Length == 0)
            MessageBox.Show(this, "\"Always stop it\" needs a stop command; without one Tired's AI Monitor can only end an engine it started itself.", "Tired's AI Monitor");
        st.ConfidenceOn = SetConfOn.IsChecked == true;
        st.ConfidenceSensitivity = SetConfPills.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "normal";
        UpdateConfidencePill();
        foreach (var b in _confBubbles) b.ShowConfidence(st.HighlightUnsure);
        st.WebOnByDefault = SetWebDefault.IsChecked == true;
        st.SearchBackend = SetSearchPills.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "searxng";
        st.SearxUrl = SetSearxUrl.Text.Trim(); st.SearxStartCommand = SetSearxCmd.Text.Trim();
        st.BraveKey = SetBraveKey.Password.Trim();
        st.ImageEngine = SetImagePills.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "auto";
        st.ImageStartCommand = SetImageCmd.Text.Trim();
        st.FreeAiForImages = SetFreeAi.IsChecked == true;
        st.AllowAdultContent = SetAdult.IsChecked == true;
        if (st.AllowAdultContent) st.AdultAgeConfirmed = true;
        if (st.SearchBackend == "brave" && st.BraveKey.Length == 0)
            MessageBox.Show(this, "Brave Search needs your own API key (from Brave's API dashboard). Until one is saved, web searches will fail.", "Tired's AI Monitor");
        Profile.Save();
        _ = Task.Run(DetectImageEngineAsync);
        PersonaStore.SeedIfEmpty();
        LoadPersonaPills();
        SettingsOverlay.Visibility = Visibility.Collapsed;
        if (gpuChanged) MessageBox.Show(this, "The graphics-card setting applies the next time Tired's AI Monitor starts.", "Tired's AI Monitor");
    }

    void SetupAgain_Click(object s, RoutedEventArgs e) { SettingsOverlay.Visibility = Visibility.Collapsed; ShowWizard(); }

    void BrowsePersonaFolder_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Persona folder", InitialDirectory = Directory.Exists(SetPersonaFolder.Text) ? SetPersonaFolder.Text : PersonaStore.Folder };
        if (dlg.ShowDialog(this) == true) SetPersonaFolder.Text = dlg.FolderName;
    }

    // ======================= persona editor =======================
    Persona? _peCurrent;

    void EditPersonas_Click(object s, RoutedEventArgs e) { SettingsOverlay.Visibility = Visibility.Collapsed; ShowPersonaEditor(null); }

    public void ShowPersonaEditor(string? select)
    {
        PersonaOverlay.Visibility = Visibility.Visible;
        PeFolder.Text = PersonaStore.Folder;
        PeFillList(select ?? _peCurrent?.Name);
    }

    void PeFillList(string? select)
    {
        PeList.Items.Clear();
        foreach (var p in PersonaStore.LoadAll().Where(p => p.Name != "none"))
        {
            var sp = new StackPanel();
            sp.Children.Add(T(p.Label, 15, "#EAFFFF", false));
            sp.Children.Add(T(p.Name, 11, "#6F8AA8", false));
            PeList.Items.Add(new ListBoxItem { Content = sp, Tag = p });
        }
        var item = PeList.Items.OfType<ListBoxItem>().FirstOrDefault(i => ((Persona)i.Tag).Name == select) ?? PeList.Items.OfType<ListBoxItem>().FirstOrDefault();
        if (item != null) PeList.SelectedItem = item; else PeLoad(null);
    }

    void PeList_Changed(object s, SelectionChangedEventArgs e)
    {
        if (PeList.SelectedItem is ListBoxItem { Tag: Persona p }) PeLoad(p);
    }

    static string Num(double? v) => v?.ToString(CultureInfo.InvariantCulture) ?? "";

    void PeLoad(Persona? p)
    {
        _peCurrent = p;
        PeName.Text = p?.Name ?? ""; PeLabel.Text = p?.Label ?? ""; PeRole.Text = p?.Role ?? "";
        PeTemp.Text = Num(p?.Temperature); PeTopP.Text = Num(p?.TopP); PeBudget.Text = p?.AnswerBudget?.ToString() ?? "";
        PePrompt.Text = p == null ? "" : PersonaStore.SystemText(p);
        PeStatus.Text = p == null ? "New persona: fill it in and press SAVE." : "";
    }

    void PeNew_Click(object s, RoutedEventArgs e) { PeList.SelectedItem = null; PeLoad(null); PeName.Focus(); }

    void PeSave_Click(object s, RoutedEventArgs e)
    {
        static double? D(string t) => double.TryParse(t.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        var name = PersonaStore.Slug(PeName.Text.Length > 0 ? PeName.Text : PeLabel.Text);
        if (name.Length == 0) { PeStatus.Text = "Give it a name."; return; }
        if (name == "none") { PeStatus.Text = "\"none\" is reserved for \"no persona\"."; return; }
        if (PePrompt.Text.Trim().Length == 0) { PeStatus.Text = "Write a system prompt."; return; }
        if (_peCurrent?.Name != name && PersonaStore.LoadAll().Any(p => p.Name == name)) { PeStatus.Text = $"There's already a persona called {name}."; return; }
        var saved = PersonaStore.Save(_peCurrent?.Name, name, PeLabel.Text.Trim().Length > 0 ? PeLabel.Text.Trim() : name, PeRole.Text.Trim(), PePrompt.Text,
            D(PeTemp.Text), D(PeTopP.Text), int.TryParse(PeBudget.Text.Trim(), out var b) ? b : null, _peCurrent?.Order ?? 500);
        PeFillList(saved.Name);
        LoadPersonaPills();
        PeStatus.Text = $"Saved: {saved.Label} ({saved.Name})"; PeStatus.ToolTip = saved.Folder;
    }

    void PeCopy_Click(object s, RoutedEventArgs e)
    {
        if (_peCurrent == null) return;
        var c = PersonaStore.Copy(_peCurrent);
        PeFillList(c.Name); LoadPersonaPills();   // (status set after the refresh, which clears it)
        PeStatus.Text = $"Copied to {c.Name}.";
    }

    void PeDelete_Click(object s, RoutedEventArgs e)
    {
        if (_peCurrent == null) return;
        if (MessageBox.Show(this, $"Delete the persona \"{_peCurrent.Label}\"?\n\nIt's moved to {Path.Combine(PersonaStore.Folder, "_deleted")}, so you can get it back.", "Tired's AI Monitor", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        PersonaStore.Delete(_peCurrent);
        _peCurrent = null; PeFillList(null); LoadPersonaPills();
    }

    void PeImport_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Import a persona", Filter = "Persona text|*.persona.txt;*.txt|All files|*.*" };
        if (dlg.ShowDialog(this) != true) return;
        var fallback = Path.GetFileName(dlg.FileName).Replace(".persona.txt", "").Replace(".txt", "");
        // never overwrites: a name that's taken gets -2, -3…
        var p = PersonaStore.FromText(File.ReadAllText(dlg.FileName), fallback);
        PeFillList(p.Name); LoadPersonaPills();
        PeStatus.Text = $"Imported as {p.Name}.";
    }

    void PeExport_Click(object s, RoutedEventArgs e)
    {
        if (_peCurrent == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Export persona", FileName = _peCurrent.Name + ".persona.txt", Filter = "Persona text|*.persona.txt" };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, PersonaStore.ToText(_peCurrent));
        PeStatus.Text = $"Exported to {dlg.FileName}";
    }

    void PersonaClose_Click(object s, RoutedEventArgs e) => PersonaOverlay.Visibility = Visibility.Collapsed;

    bool _adultLoading;

    /// <summary>Turning adult content on asks once to confirm the user is 18 or older.</summary>
    void AdultLabel() => SetAdult.Content = "Allow adult content (18+): " + (SetAdult.IsChecked == true ? "ON" : "OFF");
    void SetAdult_Unchecked(object sender, RoutedEventArgs e) => AdultLabel();
    void SetAdult_Checked(object sender, RoutedEventArgs e)
    {
        AdultLabel();
        if (_adultLoading || Profile.S.AdultAgeConfirmed) return;
        if (MessageBox.Show(this, "Allow adult content (18+)?\n\nOnly turn this on if you are 18 or older.\n\n" + Services.Images.ImageRules.Plain,
                "Tired's AI Monitor: adult content", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            SetAdult.IsChecked = false;
    }
}
