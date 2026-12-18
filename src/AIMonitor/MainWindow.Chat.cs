using System.Text;
using System.Text.RegularExpressions;
using AIMonitor.Services.Images;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using AIMonitor.Services;
using AIMonitor.Services.Engines;

namespace AIMonitor;

/// <summary>The chat: talks to our build through Strata on 127.0.0.1 only, like any other user of the engine.</summary>
public partial class MainWindow
{
    List<Persona> _personas = new();
    Persona _persona = Persona.None;
    long? _chatId;
    /// <summary>One turn as the model sees it: text, plus pictures for user turns.</summary>
    sealed record Turn(string Role, string Content, List<string>? Images = null, List<ToolLogRef>? Tools = null);
    readonly List<Turn> _history = new();
    (string name, string text, int tokens, bool exact)? _attach;
    CancellationTokenSource? _sendCts;
    bool _sending, _loadingChat;

    // ---------- views ----------
    public bool StartInDashboard { get; set; }
    void ShowChat_Click(object s, RoutedEventArgs e) => ShowView(chat: true);
    void ShowDash_Click(object s, RoutedEventArgs e) => ShowView(chat: false);
    void ShowView(bool chat)
    {
        HideShootout(); HideHood();
        ChatView.Visibility = chat ? Visibility.Visible : Visibility.Collapsed;
        DashView.Visibility = chat ? Visibility.Collapsed : Visibility.Visible;
        if (chat) Input.Focus();
    }

    void InitChat()
    {
        LoadPersonaPills();
        ReloadChatList();
        WebToggle.IsChecked = Profile.S.WebOnByDefault; WebToggle_Changed(this, new RoutedEventArgs());
        _loadingChat = true; UnsureToggle.IsChecked = Profile.S.HighlightUnsure; _loadingChat = false;
        UnsureToggle.Content = Profile.S.HighlightUnsure ? "UNSURE WORDS ON" : "UNSURE WORDS OFF";
        UpdateConfidencePill();
        _ = Task.Run(DetectImageEngineAsync);
        InitWorkspace();
        ShowView(chat: !StartInDashboard);
    }

    /// <summary>(Re)build the persona pills from the user's persona folder; keeps the current pick if it still exists.</summary>
    void LoadPersonaPills()
    {
        var keep = _persona.Name;
        _personas = PersonaStore.LoadAll();
        PersonaBar.Children.Clear();
        var pick = _personas.FirstOrDefault(p => p.Name == keep)
                   ?? _personas.FirstOrDefault(p => p.Name == Profile.S.DefaultPersona) ?? Persona.None;
        foreach (var p in _personas)
        {
            var rb = new RadioButton
            {
                Content = p.Name == "none" ? "no persona" : p.Label, Tag = p, GroupName = "persona", Style = (Style)FindResource("SizePill"), Margin = new Thickness(4, 3, 4, 3),
                ToolTip = p.Name == "none"
                    ? (Profile.S.IdentityLine.Length > 0 ? "No persona: only your identity line (Settings)." : "No persona: the model as it is.")
                    : $"{p.Role}\n({p.Folder})",
            };
            rb.Checked += (_, _) => { _persona = (Persona)rb.Tag; if (!_loadingChat && _chatId is long id) _store.UpdateChat(id, persona: _persona.Name); };
            PersonaBar.Children.Add(rb);
        }
        _persona = pick;
        foreach (RadioButton rb in PersonaBar.Children) if (((Persona)rb.Tag).Name == pick.Name) rb.IsChecked = true;
    }

    // ---------- chat list ----------
    void ReloadChatList()
    {
        var keep = _chatId;
        _loadingChat = true;
        ChatList.Items.Clear();
        foreach (var c in _store.Chats(ChatSearch.Text))
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = c.Title, Foreground = Neon.B(Color.FromRgb(0xDC, 0xEE, 0xFF)), FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = $"{c.Updated[..16]} · {(c.Persona == "none" ? "no persona" : c.Persona)}", Foreground = Neon.B(Neon.Dim), FontSize = 11 });
            var item = new ListBoxItem { Content = sp, Tag = c };
            ChatList.Items.Add(item);
            if (c.Id == keep) item.IsSelected = true;
        }
        _loadingChat = false;
    }

    void ChatSearch_Changed(object s, TextChangedEventArgs e) => ReloadChatList();

    void ChatList_Changed(object s, SelectionChangedEventArgs e)
    {
        if (_loadingChat || ChatList.SelectedItem is not ListBoxItem { Tag: ChatInfo c } || c.Id == _chatId) return;
        if (_sending) { ReloadChatList(); return; }      // finish or stop the answer first
        OpenChat(c);
    }

    void OpenChat(ChatInfo c)
    {
        _loadingChat = true;
        WorkspaceForChat(c.Id); _wsTurnIdx.Clear();
        _chatId = c.Id; _history.Clear(); _chatImages.Clear(); _overlays.Clear(); _confBubbles.Clear(); MsgPanel.Children.Clear(); ClearAttachment(); _attachImages.Clear(); ShowPictureChips();
        var radios = PersonaBar.Children.OfType<RadioButton>().ToList();
        // a chat saved with a persona that no longer exists opens with the default persona (else the first)
        var pick = radios.FirstOrDefault(rb => ((Persona)rb.Tag).Name == c.Persona) ?? radios.FirstOrDefault(rb => ((Persona)rb.Tag).Name == Profile.S.DefaultPersona) ?? radios[0];
        pick.IsChecked = true;
        ThinkToggle.IsChecked = c.Thinking;
        foreach (var m in _store.Messages(c.Id))
        {
            var ex = MsgExtras.Parse(m.Extras);
            var pics = ex?.Images?.Where(File.Exists).ToList();
            // tool use goes back to the model as real tool calls and results (never as text it could copy)
            _history.Add(new Turn(m.Role, m.Content, pics, ex?.ToolLog));
            if (pics != null) _chatImages.AddRange(pics);
            foreach (var mi in ex?.Made ?? new()) if (File.Exists(mi.Path)) _chatImages.Add(mi.Path);
            if (ex?.ToolLog is { } tl) RebuildOverlays(tl);
            if (m.Role == "user") AddUserBubble(VisibleUserText(m), m.AttachmentName, pics);
            else
            {
                var b = AddAnswerBubble(c.Persona);
                if (ex?.Ws is { } ws)
                {   // a workspace answer: its steps with their output folded, and the screenshots of what it built
                    foreach (var st in ws.Work ?? new()) b.AddWorkStep(st.Line, st.Output, st.Failed);
                    foreach (var sh in ws.Shots ?? new()) if (File.Exists(sh)) b.AddShot(sh, Path.GetFileName(sh), this);
                    _wsTurnIdx.Add(_history.Count - 1);
                }
                else foreach (var st in ex?.Steps ?? new()) b.AddStep(st);
                b.SetText(m.Content, m.Reasoning ?? "", final: true);
                foreach (var mi in ex?.Made ?? new()) if (File.Exists(mi.Path)) b.AddImage(new MadeImage(mi.Path, mi.Engine, mi.Model, mi.Width, mi.Height, mi.Seconds, mi.Prompt), this);
                if (ex?.Sources is { Count: > 0 } src) b.SetSources(src);
                if (ex?.Conf is { } cf) { b.SetConfidence(cf, Profile.S.HighlightUnsure); _confBubbles.Add(b); }
                b.SetStats(m.Stats);
            }
        }
        _loadingChat = false;
        UpdateEmptyHint();
        MsgScroll.ScrollToEnd();
    }

    void NewChat_Click(object s, RoutedEventArgs e)
    {
        if (_sending) return;
        WorkspaceForChat(null); _wsTurnIdx.Clear();
        _chatId = null; _history.Clear(); _chatImages.Clear(); _overlays.Clear(); _confBubbles.Clear(); MsgPanel.Children.Clear(); ClearAttachment(); _attachImages.Clear(); ShowPictureChips();
        ChatList.SelectedItem = null; UpdateEmptyHint(); Input.Focus();
    }

    ChatInfo? ContextChat() => ChatList.SelectedItem is ListBoxItem { Tag: ChatInfo c } ? c : null;

    void RenameChat_Click(object s, RoutedEventArgs e)
    {
        if (ContextChat() is not { } c) return;
        var name = Prompt("Rename chat", "New name:", c.Title);
        if (string.IsNullOrWhiteSpace(name)) return;
        _store.UpdateChat(c.Id, title: name.Trim());
        ReloadChatList();
    }

    void DeleteChat_Click(object s, RoutedEventArgs e)
    {
        if (ContextChat() is not { } c || _sending) return;
        if (MessageBox.Show(this, $"Delete the chat \"{c.Title}\"? This can't be undone.", "Tired's AI Monitor", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        _store.DeleteChat(c.Id);
        Services.Workspace.WsUndo.DeleteChat(c.Id);          // its undo copies go with it
        if (_chatId == c.Id) NewChat_Click(s, e);
        ReloadChatList();
    }

    string? Prompt(string title, string label, string value)
    {
        var w = new Window
        {
            Title = title, Owner = this, Width = 460, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, Background = Neon.B(Color.FromRgb(0x0A, 0x10, 0x20)),
        };
        var box = new TextBox { Text = value, Style = (Style)FindResource("InputBox"), Margin = new Thickness(0, 8, 0, 14) };
        var ok = new Button { Content = "SAVE", Style = (Style)FindResource("NeonButton"), IsDefault = true };
        var cancel = new Button { Content = "CANCEL", Style = (Style)FindResource("GhostButton"), IsCancel = true };
        ok.Click += (_, _) => w.DialogResult = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel); buttons.Children.Add(ok);
        var sp = new StackPanel { Margin = new Thickness(20) };
        sp.Children.Add(new TextBlock { Text = label, Foreground = Neon.B(Neon.Muted), FontSize = 14 });
        sp.Children.Add(box); sp.Children.Add(buttons);
        w.Content = sp;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text : null;
    }

    void Think_Changed(object s, RoutedEventArgs e)
    {
        var on = ThinkToggle.IsChecked == true;
        ThinkToggle.Content = on ? "THINKING ON" : "THINKING OFF";
        if (!_loadingChat && _chatId is long id) _store.UpdateChat(id, thinking: on);
    }

    void UpdateEmptyHint()
    {
        EmptyHint.Visibility = MsgPanel.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var strata = _engine as StrataEngine;
        var parts = new List<string?>
        {
            ModelLabel,
            _live.ShapeTitle?.Replace("Qwen Qwen", "Qwen"), _live.Quant,
            _engine == null ? null : EngineTitle + (_live.Version.Length > 0 ? " " + Short(_live.Version) : ""),
        };
        EmptyModel.Text = _engine == null ? "No AI engine set yet: open Settings to connect one."
            : !_live.Up ? $"waiting for {EngineTitle} at {_engine.BaseUrl}…"
            : string.Join(" · ", parts.Where(x => !string.IsNullOrWhiteSpace(x)));
        ThinkToggle.Visibility = _engine?.Caps.ThinkingToggle == true ? Visibility.Visible : Visibility.Collapsed;
        var host = _engine != null && Uri.TryCreate(_engine.BaseUrl, UriKind.Absolute, out var u) ? u.Host : "127.0.0.1";
        EmptyWhere.Text = (host is "127.0.0.1" or "localhost" or "[::1]" ? "Runs on this PC only (127.0.0.1)." : $"Talks only to {host}.") + $" Chats are saved in {Paths.Data}.";
    }

    /// <summary>The model name shown on each answer.</summary>
    string ModelLabel => (_engine as StrataEngine)?.Launch?.Preset is { Length: > 0 } preset ? preset : Engines.ShortModel(_model.Length > 0 ? _model : _live.Model);

    // ---------- attachments ----------
    async void Attach_Click(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Attach a picture, or a text or code file",
            Filter = "Pictures and text|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.txt;*.md;*.cs;*.json;*.py;*.js;*.ts;*.html;*.css;*.log;*.csv|Pictures|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif|Text and code|*.txt;*.md;*.cs;*.xaml;*.csproj;*.sln;*.json;*.xml;*.yaml;*.yml;*.ini;*.cfg;*.toml;*.py;*.js;*.ts;*.tsx;*.jsx;*.html;*.css;*.sql;*.lua;*.c;*.h;*.cpp;*.hpp;*.java;*.kt;*.go;*.rs;*.ps1;*.psm1;*.bat;*.cmd;*.sh;*.log;*.csv|All files|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;
        if (IsPicture(dlg.FileName))
        {
            try { await AttachPictureAsync(LoadBitmap(dlg.FileName), Path.GetFileName(dlg.FileName)); }
            catch (Exception ex) { MessageBox.Show(this, "That picture couldn't be opened: " + ex.Message, "Tired's AI Monitor"); }
            return;
        }
        await AttachPathAsync(dlg.FileName);
    }

    async Task AttachPathAsync(string path)
    {
        var fi = new FileInfo(path);
        if (fi.Length > 2_000_000) { MessageBox.Show(this, "That file is over 2 MB. Attach a smaller text or code file.", "Tired's AI Monitor"); return; }
        var bytes = await File.ReadAllBytesAsync(fi.FullName);
        if (bytes.Take(8192).Any(b => b == 0)) { MessageBox.Show(this, "That looks like a binary file. Only text and code files can be attached.", "Tired's AI Monitor"); return; }
        var text = Encoding.UTF8.GetString(bytes).TrimStart('﻿');
        _attach = (fi.Name, text, 0, false);
        ShowAttachChip($"{fi.Name}  ·  counting tokens…");
        var (tokens, how) = await TokenCounter.CountAsync(_engine, _model, FileBlock(fi.Name, text));
        if (_attach?.name != fi.Name) return;
        var exact = how != TokenCounter.How.Estimate;
        _attach = (fi.Name, text, tokens, exact);
        var ctx = _live.Context;
        ShowAttachChip($"{fi.Name}  ·  adds {(exact ? "" : "about ")}{tokens:N0} tokens{(exact ? "" : " (estimate)")}" +
                       (ctx is int c && tokens > c * 0.8 ? $"  ·  ⚠ close to the model's {c / 1024}K limit" : ""));
    }

    static string Lang(string file) => Path.GetExtension(file).TrimStart('.').ToLowerInvariant() switch
    {
        "cs" => "csharp", "py" => "python", "js" => "javascript", "ts" => "typescript", "ps1" or "psm1" => "powershell",
        "md" => "markdown", "yml" => "yaml", "sh" => "bash", "bat" or "cmd" => "batch", var x => x,
    };

    static string FileBlock(string name, string text) => $"Attached file: {name}\n\n```{Lang(name)}\n{text}\n```\n\n";

    void ShowAttachChip(string label)
    {
        ClearAttachmentChip();
        var x = new Button { Content = "✕", Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Neon.B(Neon.Muted), Cursor = Cursors.Hand, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Remove the attachment" };
        x.Click += (_, _) => ClearAttachment();
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = "FILE  ", Foreground = Neon.B(Neon.Cyan), FontFamily = new FontFamily("Bahnschrift"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = label, Foreground = Neon.B(Color.FromRgb(0xDC, 0xEE, 0xFF)), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(x);
        AttachBar.Children.Add(new Border { Child = sp, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 4, 4, 4), Margin = new Thickness(0, 0, 0, 10), Background = Neon.B(Neon.Cyan, 0.08), BorderBrush = Neon.B(Neon.Cyan, 0.4), BorderThickness = new Thickness(1) });
    }

    void ClearAttachmentChip() { foreach (var el in AttachBar.Children.OfType<FrameworkElement>().Where(e => e.Tag as string != "pic").ToList()) AttachBar.Children.Remove(el); }
    void ClearAttachment() { _attach = null; foreach (var el in AttachBar.Children.OfType<FrameworkElement>().Where(e => e.Tag as string != "pic").ToList()) AttachBar.Children.Remove(el); }

    /// <summary>What the user typed, without the attached file's text (shown as a chip instead).</summary>
    static string VisibleUserText(ChatMessage m) =>
        m.AttachmentName != null && m.Content.StartsWith("Attached file: ") && m.Content.LastIndexOf("```\n\n", StringComparison.Ordinal) is int i and >= 0
            ? m.Content[(i + 5)..] : m.Content;

    // ---------- sending ----------
    void Input_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { e.Handled = true; Send_Click(s, e); }
        else if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && (Clipboard.ContainsImage() || Clipboard.ContainsFileDropList()))
        { e.Handled = true; _ = TryPastePictureAsync(); }
    }

    void Stop_Click(object s, RoutedEventArgs e) => _sendCts?.Cancel();

    async void Send_Click(object s, RoutedEventArgs e) => await SendAsync();

    async Task SendAsync()
    {
        if (_sending) return;
        var typed = Input.Text.Trim();
        var pics = _attachImages.ToList();
        if (typed.Length == 0 && _attach == null && pics.Count == 0) return;
        if (_engine == null || !_live.Up || _model.Length == 0)
        { MessageBox.Show(this, _engine == null ? "No AI engine is set. Open Settings to connect one." : $"{EngineTitle} isn't answering at {_engine.BaseUrl}. Start it, then try again.", "Tired's AI Monitor"); return; }
        if (_attach is { tokens: 0 } && _attach is { } pending) { MessageBox.Show(this, $"Still counting the tokens of {pending.name}. Try again in a moment.", "Tired's AI Monitor"); return; }
        var att = _attach;
        var ask = typed.Length > 0 ? typed : pics.Count > 0 ? "What's in this picture?" : "Please look at the attached file.";
        var content = (att != null ? FileBlock(att.Value.name, att.Value.text) : "") + ask;
        var thinking = ThinkToggle.IsChecked == true;
        var web = WebToggle.IsChecked == true;
        var images = ImagesToggle.IsChecked == true && ImagesToggle.Visibility == Visibility.Visible && _imageMaker != null;
        if (_chatId == null)
        {
            var title = typed.Length > 0 ? typed : att?.name ?? "Picture";
            title = title.ReplaceLineEndings(" ");
            _chatId = _store.NewChat(title.Length > 60 ? title[..57] + "…" : title, _persona.Name, thinking);
        }
        _store.AddMessage(_chatId.Value, "user", content, null, att?.name, null, pics.Count > 0 ? new MsgExtras { Images = pics }.ToJson() : null);
        _history.Add(new Turn("user", content, pics.Count > 0 ? pics : null));
        _chatImages.AddRange(pics);
        AddUserBubble(ask, att?.name, pics);
        Input.Clear(); ClearAttachment(); _attachImages.Clear(); ShowPictureChips(); UpdateEmptyHint(); ReloadChatList();

        var bubble = AddAnswerBubble(_persona.Name, ModelLabel);
        _sending = true; SendButton.Visibility = Visibility.Collapsed; StopButton.Visibility = Visibility.Visible;
        _sendCts = new CancellationTokenSource();

        if (WorkspaceOn)
        {   // 🛠 the work is done by opencode as the restricted account, in this chat's folder
            var (wtext, wstats, wex, wstopped, werr) = await WorkspaceTurnAsync(typed, content, bubble, _sendCts.Token);
            if (werr != null) { bubble.SetError(werr); bubble.SetStats(werr); }
            else
            {
                if (wtext.Length == 0) wtext = wstopped ? "(stopped)" : "(no answer)";
                bubble.SetText(wtext, "", final: true);
                bubble.SetStats(wstats);
                _store.AddMessage(_chatId.Value, "assistant", wtext, null, null, wstats, wex.ToJson());
                _history.Add(new Turn("assistant", wtext));
                _wsTurnIdx.Add(_history.Count - 1);
            }
            _sending = false; SendButton.Visibility = Visibility.Visible; StopButton.Visibility = Visibility.Collapsed;
            UpdateUndoButton();                         // the answer is over: UNDO can be used now
            MsgScroll.ScrollToEnd(); ReloadChatList(); Input.Focus();
            return;
        }

        // stream: collect pieces on the worker thread, redraw ~12 times a second on the UI thread
        var contentSb = new StringBuilder(); var reasonSb = new StringBuilder(); var dirty = 0;
        var pieces = 0; var sw = System.Diagnostics.Stopwatch.StartNew(); double firstAt = 0;
        _appStreaming = true; _appLiveTokS = null;
        var redraw = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        redraw.Tick += (_, _) =>
        {
            if (Interlocked.Exchange(ref dirty, 0) == 0) return;
            string c, r; lock (contentSb) { c = contentSb.ToString(); r = reasonSb.ToString(); }
            var atBottom = MsgScroll.VerticalOffset >= MsgScroll.ScrollableHeight - 40;
            bubble.SetText(c, r, final: false);
            if (atBottom) MsgScroll.ScrollToEnd();
        };
        redraw.Start();
        var persona = _persona; var hist = _history.ToList();
        var call = new ChatCall
        {
            Model = _model, Temperature = persona.Temperature, TopP = persona.TopP, TopK = persona.TopK, PresencePenalty = persona.PresencePenalty,
            MaxTokens = (persona.AnswerBudget ?? 4096) + (thinking ? 8192 : 0),
            Thinking = _engine.Caps.ThinkingToggle ? thinking : null,
        };
        // the persona, then exactly which tools are on right now (it must never offer what's switched off)
        var sys = ((persona.ReadSystemPrompt(_model.Length > 0 ? Engines.ShortModel(_model) : _live.Model) ?? "") + CapabilityNote(web, images)).Trim();
        var useTools = web || images;
        var anyPics = hist.Any(t => t.Images is { Count: > 0 } || t.Tools is { Count: > 0 });
        var engine = _engine; var model = _model;
        var run = new ToolRun { LastUser = typed };
        if (useTools || anyPics)
        {   // OpenAI-style messages: pictures as content parts, tool calls and results
            call.Raw = new List<System.Text.Json.Nodes.JsonObject>();
            var sysText = sys + (useTools ? ToolNote(web, images) : "");
            if (sysText.Trim().Length > 0) call.Raw.Add(new() { ["role"] = "system", ["content"] = sysText.Trim() });
            // pictures go with the last 2 user turns that have them (older ones: a short note), to keep the CPU vision reader quick
            var picTurns = hist.Select((t, i) => (t, i)).Where(x => x.t.Images is { Count: > 0 }).Select(x => x.i).TakeLast(2).ToHashSet();
            for (int i = 0; i < hist.Count; i++)
            {
                var t = hist[i];
                if (t.Role == "user")
                    foreach (Match m in UrlRx.Matches(t.Content)) run.Allow(m.Value.TrimEnd('.', ',', ';', ':', '!', '?'));
                if (t.Images is { Count: > 0 } im && picTurns.Contains(i))
                {
                    var parts = new System.Text.Json.Nodes.JsonArray { new System.Text.Json.Nodes.JsonObject { ["type"] = "text", ["text"] = t.Content } };
                    foreach (var path in im.Where(File.Exists))
                        parts.Add(new System.Text.Json.Nodes.JsonObject { ["type"] = "image_url", ["image_url"] = new System.Text.Json.Nodes.JsonObject { ["url"] = DataUrl(path) } });
                    call.Raw.Add(new() { ["role"] = t.Role, ["content"] = parts });
                }
                else if (t.Role == "assistant" && t.Tools is { Count: > 0 } log)
                {   // the tools it used in that answer, as the real call/result pair, then what it said
                    call.Raw.Add(new()
                    {
                        ["role"] = "assistant", ["content"] = "",
                        ["tool_calls"] = new System.Text.Json.Nodes.JsonArray(log.Select(l => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
                        { ["id"] = l.Id, ["type"] = "function", ["function"] = new System.Text.Json.Nodes.JsonObject { ["name"] = l.Name, ["arguments"] = l.Args } }).ToArray()),
                    });
                    foreach (var l in log) call.Raw.Add(new() { ["role"] = "tool", ["tool_call_id"] = l.Id, ["name"] = l.Name, ["content"] = l.Result });
                    call.Raw.Add(new() { ["role"] = "assistant", ["content"] = t.Content });
                }
                else call.Raw.Add(new() { ["role"] = t.Role, ["content"] = t.Images is { Count: > 0 } ? $"[{t.Images.Count} picture(s) attached earlier: {string.Join(", ", t.Images.Select(Path.GetFileName))}]\n" + t.Content : t.Content });
            }
            if (useTools) call.Tools = ToolDefs(web, images);
            // the latest message carries a one-line tool reminder (sent only, never saved)
            if (call.Raw.Count > 0 && call.Raw[^1]["role"]?.ToString() == "user")
            {
                var last = call.Raw[^1];
                if (last["content"] is System.Text.Json.Nodes.JsonArray parts && parts.Count > 0 && parts[0] is System.Text.Json.Nodes.JsonObject p0)
                    p0["text"] = p0["text"]?.ToString() + ToolReminder(web, images);
                else last["content"] = last["content"]?.ToString() + ToolReminder(web, images);
            }
        }
        else
        {
            if (sys.Length > 0) call.Messages.Add(("system", sys));
            call.Messages.AddRange(hist.Select(t => (t.Role, t.Content)));
            if (call.Messages.Count > 0 && call.Messages[^1].Item1 == "user")
                call.Messages[^1] = ("user", call.Messages[^1].Item2 + ToolReminder(web, images));
        }

        // confidence meter: ask for each word's probability and the 3 words it almost wrote
        var wantConf = ConfidenceWanted;
        if (wantConf) { call.TopLogprobs = 3; call.OnToken = OnLiveToken; ResetLiveConf(); }
        StreamResult res;
        var reasoningAll = new StringBuilder();
        var earlier = new StringBuilder();              // answer text from rounds that ended in a tool call
        var allTokens = new List<TokenProb>();          // and its word probabilities
        var ct = _sendCts.Token;
        while (true)
        {
            // text written in earlier rounds (before a tool call) stays part of the answer
            lock (contentSb) { contentSb.Clear(); contentSb.Append(earlier); }
            Interlocked.Exchange(ref dirty, 1);
            res = await Task.Run(() => engine.ChatAsync(call, (c, r) =>
            {
                lock (contentSb) { if (c != null) contentSb.Append(c); if (r != null) reasonSb.Append(r); }
                // this app's own live speed (roughly one streamed piece per token), for engines that don't report one
                var n = Interlocked.Increment(ref pieces); var t = sw.Elapsed.TotalSeconds;
                if (n == 1) firstAt = t; else if (t > firstAt) _appLiveTokS = (n - 1) / (t - firstAt);
                Interlocked.Exchange(ref dirty, 1);
            }, ct));
            if (!engine.Caps.RecentRequests && res.Error == null) { _store.AddRequest(res.Stats, false); _today = _store.Today(); }
            if (res.Error == null && !res.Stopped && res.ToolCalls.Count == 0 && call.Raw != null && images && !run.ImageToolRan && !run.ClaimRetried && ClaimsImage(res.Content))
            {   // it says it made or changed a picture but no image tool ran: ask once more, with the real tool
                run.ClaimRetried = true;
                await Dispatcher.InvokeAsync(() => bubble.AddStep("⚠ The AI said it made a picture without making one; asking it to use the image tool…"));
                call.Raw.Add(new() { ["role"] = "assistant", ["content"] = res.Content });
                call.Raw.Add(new() { ["role"] = "user", ["content"] = "[Tired's AI Monitor] No picture was made: no image tool was called, so nothing was shown. If I asked for a picture, call make_image, edit_image or add_text now. Otherwise answer without saying a picture was made." });
                call.Tools ??= ToolDefs(web, images);
                continue;
            }
            string? fileNote = null;
            if (res.Error == null && !res.Stopped && !run.FileClaimRetried && ClaimsFileWork(res.Content, ignoreWorkspaceTip: true))
            {   // it claimed a file/run tool or offered file work it can't do (also in a round that searched the web): correct it once
                run.FileClaimRetried = true;
                await Dispatcher.InvokeAsync(() => bubble.AddStep("⚠ The AI claimed or offered a file or run tool it doesn't have (Workspace is off); correcting it…"));
                fileNote = "[Tired's AI Monitor] You have no file, folder, terminal or run tool" + (useTools ? " (your only tools: " + string.Join(", ", ToolNames(web, images)) + ")" : "")
                    + ", nothing was written or run, and there is no folder for you to check. Don't claim, try or offer file writing or running, and don't ask for a folder path. "
                    + "Give the user the complete code to copy" + (WorkspaceReady ? ", and say they can turn on 🛠 Workspace if they want you to build it." : ".");
                if (res.ToolCalls.Count == 0)
                {
                    if (call.Raw != null) { call.Raw.Add(new() { ["role"] = "assistant", ["content"] = res.Content }); call.Raw.Add(new() { ["role"] = "user", ["content"] = fileNote }); }
                    else { call.Messages.Add(("assistant", res.Content)); call.Messages.Add(("user", fileNote)); }
                    continue;
                }
                res.Content = "";   // its made-up claim isn't kept in the answer; the tools it asked for still run, then the note follows
            }
            if (res.Error != null || res.Stopped || res.ToolCalls.Count == 0 || call.Raw == null) break;
            // the model asked for tools: run them, feed the results back, and let it continue
            run.Rounds++;
            if (res.Content.Trim().Length > 0) earlier.Append(res.Content.TrimEnd()).Append("\n\n");
            allTokens.AddRange(res.Tokens);
            var tcs = res.ToolCalls.Where(t => t.Name.Length > 0).ToList();
            foreach (var t in tcs) if (t.Id.Length == 0) t.Id = "call_" + Guid.NewGuid().ToString("N")[..12];
            call.Raw.Add(new()
            {
                ["role"] = "assistant", ["content"] = res.Content,
                ["tool_calls"] = new System.Text.Json.Nodes.JsonArray(tcs.Select(t => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject
                {
                    ["id"] = t.Id, ["type"] = "function",
                    ["function"] = new System.Text.Json.Nodes.JsonObject { ["name"] = t.Name, ["arguments"] = t.Arguments.Length > 0 ? t.Arguments : "{}" },
                }).ToArray()),
            });
            try
            {
                foreach (var t in tcs)
                {
                    var result = await Task.Run(() => RunToolAsync(t, run, bubble, engine, model, ct));
                    call.Raw.Add(new() { ["role"] = "tool", ["tool_call_id"] = t.Id, ["name"] = t.Name, ["content"] = result });
                }
            }
            catch (OperationCanceledException) { res.Stopped = true; break; }
            if (fileNote != null) call.Raw.Add(new() { ["role"] = "user", ["content"] = fileNote });
            // made-up links twice: read_page is taken away for the rest of this answer (searching still works)
            if (run.ReadPageOff && call.Tools != null) call.Tools = ToolDefs(web, images, readPage: false);
            // too many rounds: no more tools, it has to answer now (over a single limit, the tool itself answers "limit reached")
            if (run.Rounds >= MaxRounds) call.Tools = null;
        }
        redraw.Stop();
        _appStreaming = false;
        // a tool call written as text (no tools left to call) is never shown as the answer
        if (res.Content.Contains("<tool_call>"))
        {
            res.Content = Regex.Replace(res.Content, @"<tool_call>.*?(</tool_call>|$)", "", RegexOptions.Singleline).Trim();
            if (res.Content.Length == 0) res.Content = "(The AI tried to use another tool after its limit. Ask again if you need more.)";
        }
        if (run.Reader != null) _ = run.Reader.DisposeAsync().AsTask();
        if (res.Error == null && !res.Stopped && images && !run.ImageToolRan && ClaimsImage(res.Content))
        {   // still only words: say so plainly instead of letting a made-up "here's your image" stand
            bubble.AddStep("⚠ No image was made, try again.");
            run.Steps.Add("⚠ No image was made, try again.");
            res.Content += "\n\n*(No image was made, try again.)*";
        }
        if (earlier.Length > 0)
        {   // keep text written before a tool call, unless the last round says it all again (then only the last one)
            static string Letters(string x) => new string(x.Where(char.IsLetter).Take(40).ToArray()).ToLowerInvariant();
            if (Letters(earlier.ToString()) == Letters(res.Content)) { earlier.Clear(); allTokens.Clear(); }
            else res.Content = (earlier + res.Content).Trim();
        }
        if (res.Error == null && !res.Stopped && ClaimsFileWork(res.Content, ignoreWorkspaceTip: true))
        {   // still claiming after the correction (anywhere in the answer): say so plainly under it
            var w = WorkspaceReady ? "⚠ No file was written and nothing was run: the AI has no file or run tool while 🛠 Workspace is off."
                                   : "⚠ No file was written and nothing was run: the AI has no file or run tool.";
            bubble.AddStep(w); run.Steps.Add(w);
            res.Content += "\n\n*(" + w.TrimStart('⚠', ' ') + ")*";
        }
        allTokens.AddRange(res.Tokens);
        bubble.SetText(res.Content, reasonSb.ToString(), final: true);
        ConfRef? conf = null;
        if (wantConf && res.Error == null && res.Content.Length > 0)
        {
            if (Confidence.Analyze(allTokens, res.Content) is { } ac) conf = ToRef(ac);
            else if (allTokens.Count == 0 && !res.Stopped)
            {   // asked, got nothing: this engine (or model) doesn't give word probabilities. Never guess: turn it off for it.
                _noProbs.Add(EngineKey);
                bubble.AddStep($"ⓘ {EngineTitle} didn't send word probabilities, so the confidence meter is off for it.");
            }
        }
        ResetLiveConf();
        if (conf != null) { bubble.SetConfidence(conf, Profile.S.HighlightUnsure); _confBubbles.Add(bubble); }
        var shown = ShownSources(run, res.Content);
        if (shown.Count > 0) bubble.SetSources(shown);

        string stats;
        if (res.Error != null) { stats = res.Error; bubble.SetError(res.Error); }
        else
        {
            _lastApp = res.Stats;
            if (res.Error == null && !res.Stopped) NoteRealReply(res.Stats, fromApp: true);
            // engines with their own request record: the answer's stats ARE that record (same id and time). Store it now
            // unless the 1-second poll already did; marking it seen without storing it lost every quick reply from "Today"
            if (engine.Caps.RecentRequests && res.Stats.Id.Length > 0 && _seen.Add(res.Stats.Id + res.Stats.Time))
            { _store.AddRequest(res.Stats, false); _today = _store.Today(); }
            stats = StatsLine(res);
            if (conf != null) stats += "  ·  " + ConfLine(conf);
            if (run.Rounds > 0)
            {
                var bits = new List<string>();
                if (run.Searches > 0) bits.Add($"{run.Searches} search{(run.Searches == 1 ? "" : "es")}");
                if (run.Reads > 0) bits.Add($"{run.Reads} page{(run.Reads == 1 ? "" : "s")}");
                if (run.Made.Count > 0) bits.Add($"{run.Made.Count} image{(run.Made.Count == 1 ? "" : "s")}");
                stats += $"  ·  tools: {string.Join(", ", bits)} · {run.Clock.Elapsed.TotalSeconds:0} s in all";
            }
            if (res.Content.Length > 0 || reasonSb.Length > 0 || run.Made.Count > 0)
            {
                // what it did (searches, pages, pictures) is kept for its next turns as real tool calls and results,
                // never as text in its answer that it could copy instead of calling a tool
                var ex = new MsgExtras
                {
                    Steps = run.Steps.Count > 0 ? run.Steps : null, Sources = shown.Count > 0 ? shown : null,
                    Made = run.Made.Count > 0 ? run.Made.Select(m => new MadeRef(m.Path, m.Prompt, m.Engine, m.Model, m.Width, m.Height, m.Seconds)).ToList() : null,
                    ToolLog = run.Log.Count > 0 ? run.Log : null,
                    Conf = conf,
                };
                _store.AddMessage(_chatId.Value, "assistant", res.Content, reasonSb.Length > 0 ? reasonSb.ToString() : null, null, stats,
                    ex.Steps != null || ex.Sources != null || ex.Made != null || ex.ToolLog != null || ex.Conf != null ? ex.ToJson() : null);
                _history.Add(new Turn("assistant", res.Content, null, ex.ToolLog));
            }
        }
        bubble.SetStats(stats);
        try { Render(); } catch { }   // update the side panel now, not on the next tick
        _sending = false; SendButton.Visibility = Visibility.Visible; StopButton.Visibility = Visibility.Collapsed;
        MsgScroll.ScrollToEnd(); ReloadChatList(); Input.Focus();
    }

    /// <summary>"212 tok/s (engine) · first word 0.42 s (app) · cold · 385 in · 180 out". The source is shown for every speed.</summary>
    static string StatsLine(StreamResult res)
    {
        var r = res.Stats;
        var parts = new List<string>();
        if (res.Stopped) parts.Add("stopped by you");
        if (r.DecodeTokS is double d) parts.Add($"{d:0} tok/s ({r.DecodeSrc.Short()})");
        if (r.TtftS is double f) parts.Add($"first word {f:0.00} s ({r.TtftSrc.Short()})");
        if (r.Warm is bool w) parts.Add(w ? $"warm ({r.CachedTokens:N0} of {r.PromptTokens:N0} tokens cached)" : "cold");
        if (r.PromptTokens != null || r.OutputTokens != null) parts.Add($"{r.PromptTokens?.ToString("N0") ?? "?"} in · {r.OutputTokens?.ToString("N0") ?? "?"} out");
        if (parts.Count <= 1) parts.Add($"{r.TotalS:0.0} s");
        return string.Join("  ·  ", parts);
    }

    // ---------- bubbles ----------
    void AddUserBubble(string text, string? attachment, List<string>? pictures = null)
    {
        var sp = new StackPanel();
        if (pictures is { Count: > 0 })
        {
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            foreach (var p in pictures)
            {
                System.Windows.Media.Imaging.BitmapSource? bmp = null; try { bmp = LoadBitmap(p); } catch { }
                row.Children.Add(new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Margin = new Thickness(0, 0, 6, 0), Child = new Image { Source = bmp, MaxHeight = 180, MaxWidth = 320, Stretch = Stretch.Uniform }, ToolTip = p });
            }
            sp.Children.Add(row);
        }
        if (attachment != null)
            sp.Children.Add(new TextBlock { Text = "FILE  " + attachment, Foreground = Neon.B(Neon.Cyan), FontFamily = new FontFamily("Bahnschrift"), FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
        sp.Children.Add(new TextBox
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 15, Foreground = Brushes.White, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), FontFamily = new FontFamily("Segoe UI"), SelectionBrush = Neon.B(Neon.Cyan, 0.4),
        });
        MsgPanel.Children.Add(new Border
        {
            Child = sp, HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 720, Margin = new Thickness(80, 8, 0, 8),
            Padding = new Thickness(16, 10, 16, 10), CornerRadius = new CornerRadius(16, 16, 4, 16),
            Background = new LinearGradientBrush(Color.FromArgb(0x55, 0x00, 0x8C, 0xC8), Color.FromArgb(0x55, 0x6A, 0x2C, 0xB8), 20),
            BorderBrush = Neon.B(Neon.Cyan, 0.35), BorderThickness = new Thickness(1),
        });
    }

    AnswerBubble AddAnswerBubble(string persona, string model = "")
    {
        var b = new AnswerBubble(persona, model);
        MsgPanel.Children.Add(b.Root);
        MsgScroll.ScrollToEnd();
        return b;
    }

    /// <summary>One answer: persona label, a collapsible "thinking" box, the formatted answer, and a speed line.</summary>
    sealed partial class AnswerBubble
    {
        public readonly Border Root;
        readonly StackPanel _stack = new();
        readonly ContentControl _body = new();
        readonly StackPanel _think = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
        readonly TextBlock _thinkHead;
        readonly Border _thinkBox;
        readonly TextBlock _thinkText, _stats;
        readonly StackPanel _steps = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
        readonly StackPanel _media = new() { Visibility = Visibility.Collapsed };
        readonly StackPanel _sources = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
        string _lastContent = "\0";
        bool _thinkOpen;

        void ThinkOpen(bool open)
        {
            _thinkOpen = open;
            _thinkBox.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _thinkHead.Text = (open ? "▾ " : "▸ ") + "THINKING" + (open ? "" : "  (click to show)");
        }

        public AnswerBubble(string persona, string model)
        {
            var head = new TextBlock
            {
                Text = (persona == "none" ? "AI" : persona.ToUpperInvariant()) + (model.Length > 0 ? "  ·  " + model : ""), FontFamily = new FontFamily("Bahnschrift"),
                FontSize = 12, Foreground = Neon.B(Color.FromRgb(0x6F, 0xA8, 0xD8)), Margin = new Thickness(0, 0, 0, 6),
            };
            _thinkText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Neon.B(Neon.Muted), FontStyle = FontStyles.Italic, Margin = new Thickness(0, 4, 0, 4) };
            _thinkHead = new TextBlock { FontFamily = new FontFamily("Bahnschrift"), FontSize = 12, Foreground = Neon.B(Neon.Violet), Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 4) };
            _thinkHead.MouseLeftButtonUp += (_, _) => ThinkOpen(!_thinkOpen);
            _thinkBox = new Border { Child = _thinkText, BorderBrush = Neon.B(Neon.Violet, 0.5), BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(10, 0, 0, 0) };
            _think.Children.Add(_thinkHead); _think.Children.Add(_thinkBox);
            ThinkOpen(false);
            _stats = new TextBlock { FontSize = 12, Foreground = Neon.B(Color.FromRgb(0x7A, 0x95, 0xB4)), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            _body.Content = new TextBlock { Text = "…", Foreground = Neon.B(Neon.Cyan), FontSize = 18 };
            _stack.Children.Add(head); _stack.Children.Add(_steps); _stack.Children.Add(_think); _stack.Children.Add(_body); _stack.Children.Add(_media); _stack.Children.Add(_sources); _stack.Children.Add(_stats);
            Root = new Border
            {
                Child = _stack, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 8, 40, 8), Padding = new Thickness(18, 12, 18, 12),
                CornerRadius = new CornerRadius(16, 16, 16, 4), Background = Neon.B(Colors.White, 0.04), BorderBrush = Neon.B(Color.FromRgb(127, 200, 255), 0.18),
                BorderThickness = new Thickness(1),
            };
        }

        public void SetText(string content, string reasoning, bool final)
        {
            if (reasoning.Length > 0)
            {
                _think.Visibility = Visibility.Visible;
                _thinkText.Text = reasoning;
                if (!final && content.Length == 0 && !_thinkOpen) ThinkOpen(true);     // open while it's thinking
                else if (final && _thinkOpen) ThinkOpen(false);
            }
            if (content == _lastContent) return;
            _lastContent = content;
            _body.Content = content.Length == 0
                ? new TextBlock { Text = final ? "(no answer)" : reasoning.Length > 0 ? "thinking…" : "…", Foreground = Neon.B(Neon.Cyan), FontSize = 15 }
                : SafeRender(content);
        }

        static UIElement SafeRender(string md)
        {
            try { return MarkdownView.Render(md); }
            catch (Exception ex)
            {
                App.LogError("render", ex);
                return new TextBlock { Text = md, TextWrapping = TextWrapping.Wrap, FontSize = 15, Foreground = Brushes.White };
            }
        }

        public void SetStats(string? stats)
        {
            _stats.Text = stats ?? "";
            // a stopped answer is marked in amber so it stands out
            _stats.Foreground = stats?.StartsWith("stopped") == true ? Neon.B(Neon.Amber) : Neon.B(Color.FromRgb(0x7A, 0x95, 0xB4));   // brighter than before, still quieter than the answer
        }
        /// <summary>A progress line: "Searching: …", "Reading: site.com", "Making image…", "Reloading AI…".</summary>
        public void AddStep(string line)
        {
            _steps.Visibility = Visibility.Visible;
            // repeated "⏳ Waiting for …" lines update in place instead of piling up
            if (line.StartsWith("⏳ Waiting") && _steps.Children.Count > 0 && _steps.Children[^1] is TextBlock prev && prev.Text.StartsWith("⏳ Waiting")) { prev.Text = line; return; }
            // Workspace Auto: a small AUTO tag in front: nobody clicked for this
            var auto = line.StartsWith(AutoTag);
            var rest = auto ? line[AutoTag.Length..] : line;
            var tb = new TextBlock
            {
                FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1),
                Foreground = rest.StartsWith("⛔") || rest.StartsWith("⚠") ? Neon.B(Neon.Amber) : Neon.B(Color.FromRgb(0x8F, 0xB8, 0xDC)),
            };
            if (auto)
            {
                var chip = new Border
                {
                    CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(0, 0, 6, 0), BorderThickness = new Thickness(1),
                    BorderBrush = Neon.B(Neon.Cyan, 0.55), Background = Neon.B(Neon.Cyan, 0.12), ToolTip = "Workspace Auto mode: this ran without a card (nobody clicked Allow).",
                    Child = new TextBlock { Text = "AUTO", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Neon.B(Neon.Cyan) },
                };
                tb.Inlines.Add(new System.Windows.Documents.InlineUIContainer(chip) { BaselineAlignment = BaselineAlignment.Center });
                tb.Inlines.Add(new System.Windows.Documents.Run(rest));
            }
            else tb.Text = line;
            _steps.Children.Add(tb);
        }

        /// <summary>A picture the AI made, with SAVE (a copy wherever you like) and COPY (to the clipboard).</summary>
        public void AddImage(MadeImage img, Window owner)
        {
            _media.Visibility = Visibility.Visible;
            System.Windows.Media.Imaging.BitmapSource? bmp = null; try { bmp = LoadBitmap(img.Path); } catch { }
            var pic = new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 6),
                BorderBrush = Neon.B(Neon.Cyan, 0.35), BorderThickness = new Thickness(1), Child = new Image { Source = bmp, MaxHeight = 460, MaxWidth = 820, Stretch = Stretch.Uniform }, ToolTip = img.Prompt };
            var save = new Button { Content = "SAVE", Style = (Style)owner.FindResource("GhostButton"), Margin = new Thickness(0, 0, 8, 0) };
            var copy = new Button { Content = "COPY", Style = (Style)owner.FindResource("GhostButton"), Margin = new Thickness(0, 0, 12, 0) };
            var info = new TextBlock { Text = $"{img.Width}×{img.Height} · {img.Model} ({img.Engine}) · {img.Seconds:0.0} s · {Path.GetFileName(img.Path)}", FontSize = 12, Foreground = Neon.B(Neon.Dim), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            save.Click += (_, _) =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog { FileName = Path.GetFileName(img.Path), Filter = "PNG picture|*.png", InitialDirectory = Path.GetDirectoryName(img.Path) };
                if (dlg.ShowDialog(owner) == true) try { File.Copy(img.Path, dlg.FileName, overwrite: true); info.Text = "Saved: " + dlg.FileName; } catch (Exception ex) { info.Text = "Couldn't save: " + ex.Message; }
            };
            copy.Click += (_, _) => { if (bmp != null) try { Clipboard.SetImage(bmp); info.Text = "Copied: paste it anywhere with Ctrl+V"; } catch (Exception ex) { info.Text = "Couldn't copy: " + ex.Message; } };
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            bar.Children.Add(save); bar.Children.Add(copy);
            var addText = new Button { Content = "ADD TEXT", Style = (Style)owner.FindResource("GhostButton"), Margin = new Thickness(0, 0, 8, 0),
                ToolTip = "Put your own words on this picture: drawn by Tired's AI Monitor with a real font, so they're always spelled right." };
            addText.Click += (_, _) => (owner as MainWindow)?.AddTextByHand(img.Path);
            bar.Children.Insert(2, addText);
            info.Margin = new Thickness(0, 0, 0, 6);
            _media.Children.Add(pic); _media.Children.Add(bar); _media.Children.Add(info);   // the details on their own line, wrapping
        }

        /// <summary>SOURCES: numbered, clickable; they open in your normal browser only when you click.</summary>
        public void SetSources(List<SourceRef> sources)
        {
            _sources.Children.Clear();
            _sources.Visibility = Visibility.Visible;
            _sources.Children.Add(new TextBlock { Text = "SOURCES", FontFamily = new FontFamily("Bahnschrift"), FontSize = 12, Foreground = Neon.B(Neon.Cyan), Margin = new Thickness(0, 0, 0, 4) });
            foreach (var src in sources.OrderBy(x => x.N))
            {
                var host = Uri.TryCreate(src.Url, UriKind.Absolute, out var u) ? u.Host : src.Url;
                var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(src.Title.Length > 0 ? src.Title : host)) { Foreground = Neon.B(Color.FromRgb(0x7F, 0xD8, 0xFF)), ToolTip = src.Url + "\n(click to open in your browser)" };
                var url = src.Url;
                link.Click += (_, _) => OpenLink(url);
                var tb = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1), Foreground = Neon.B(Neon.Muted) };
                tb.Inlines.Add(new System.Windows.Documents.Run($"[{src.N}] "));
                tb.Inlines.Add(link);
                tb.Inlines.Add(new System.Windows.Documents.Run($"  ·  {host}") { Foreground = Neon.B(Neon.Dim) });
                _sources.Children.Add(tb);
            }
        }

        public void SetError(string err) => _body.Content = new TextBlock { Text = err, Foreground = Neon.B(Neon.Red), TextWrapping = TextWrapping.Wrap, FontSize = 14 };
    }

    // ---------- side panel (live stats beside the chat) ----------
    void RenderSide(EngineLive s, RequestStats? last, bool live, double? big, string note, Color stateColor, string stateLabel,
                    double? core, double? util, double? power, double plimit, double vu, double vt, string? warn, bool hot, string? queue)
    {
        SState.Text = stateLabel; SState.Foreground = Neon.B(stateColor); SDot.Fill = Neon.B(stateColor);
        SPill.BorderBrush = Neon.B(stateColor, 0.6); SPill.Background = Neon.B(stateColor, 0.1);
        SQueue.Text = s.Up ? queue ?? "" : "";
        SBig.Text = big is > 0 ? big.Value.ToString("0") : "–";
        SBig.Opacity = live ? 1 : 0.55; SBigGlow.Opacity = live ? 1 : 0.4;
        SNote.Text = note;
        if (live && s.MaxTokens is > 0) { SProg.Text = $"writing: {s.Generated ?? 0:N0} tokens"; SetBar(SProgTrack, SProgFill, (s.Generated ?? 0) / (double)s.MaxTokens.Value); }
        else if (s.State == "reading" && s.PromptTotal is > 0) { SProg.Text = $"reading: {s.PromptRead ?? 0:N0} of {s.PromptTotal:N0} tokens"; SetBar(SProgTrack, SProgFill, (s.PromptRead ?? 0) / (double)s.PromptTotal.Value); }
        else { SProg.Text = " "; SetBar(SProgTrack, SProgFill, 0); }
        SProgTrack.Visibility = SProg.Text == " " ? Visibility.Hidden : Visibility.Visible;   // no empty bar when nothing is happening
        var lv = Level(core, CoreWarm, CoreHot);
        SG1.Set((core ?? 0) / 100, core.HasValue ? $"{core:0}°" : "–", "of 100°C", lv.c1, lv.c2);
        SG2.Set((util ?? 0) / 100, util.HasValue ? $"{util:0}%" : "–", "load", Neon.Green, Neon.Cyan);
        SG3.Set((power ?? 0) / plimit, power.HasValue ? $"{power:0}" : "–", $"of {plimit:0} W", Neon.Blue, Neon.Cyan);
        SG4.Set(vt > 0 ? vu / vt : 0, vt > 0 ? vu.ToString("0.0") : "–", vt > 0 ? $"of {vt:0} GB" : "GB", Neon.Violet, Neon.Pink);
        // a dial the card can't report is hidden, never shown as zero
        Show((FrameworkElement)SG1.Parent, core != null);
        Show((FrameworkElement)SG2.Parent, util != null);
        Show((FrameworkElement)SG3.Parent, power != null);
        Show((FrameworkElement)SG4.Parent, vt > 0);
        SNoGpu.Visibility = core == null && util == null && power == null && vt <= 0 ? Visibility.Visible : Visibility.Collapsed;
        SWarn.Visibility = warn == null ? Visibility.Collapsed : Visibility.Visible;
        if (warn != null)
        {
            var warnColor = hot ? Neon.Red : Neon.Amber;
            SWarnText.Text = warn; SWarnText.Foreground = Neon.B(warnColor); SWarn.BorderBrush = Neon.B(warnColor); SWarn.Background = Neon.B(warnColor, 0.15);
        }
        // a line in the narrow side panel breaks only between its parts, never inside "196 tok/s"
        static string Nb(string part) => part.Replace(" ", " ").Replace("/", "/⁠");
        if (last == null) SLast.Text = "–";
        else
        {   // only the parts this request has (no stray separators)
            var l1 = new List<string>(); var l2 = new List<string>();
            if (last.DecodeTokS is double d) l1.Add($"{d:0} tok/s ({last.DecodeSrc.Short()})");
            if (last.TtftS is double f) l1.Add($"first word {f:0.00} s ({last.TtftSrc.Short()})");
            if (last.Warm is bool w) l1.Add(w ? "warm" : "cold");
            if (last.PromptTokS is double rs) l2.Add($"reading {rs:N0} tok/s ({last.PromptSrc.Short()})");
            l2.Add($"{last.PromptTokens?.ToString("N0") ?? "?"} in · {last.OutputTokens?.ToString("N0") ?? "?"} out");
            SLast.Text = string.Join(" · ", l1.Select(Nb)) + (l1.Count > 0 ? "\n" : "") + string.Join(" · ", l2.Select(Nb));
        }
        var chartTok = live ? (s.LiveTokS ?? (_appStreaming ? _appLiveTokS : null) ?? 0) : 0;
        SChart.Add(chartTok, util ?? 0, core ?? 0, _appStreaming && _liveConf is double lc ? lc : -1);
        SToday.Text = string.Join(" · ", new[] { $"Today: {_today.Requests:N0} request{(_today.Requests == 1 ? "" : "s")}", $"{K(_today.TokensIn)} in", $"{K(_today.TokensOut)} out", $"peak {Math.Max(_today.PeakTokS, _livePeak):0} tok/s" }.Select(Nb));
        SSelf.Text = $"Tired's AI Monitor itself: CPU {_sys.SelfCpuPct:0.0}% · {_sys.SelfMemMb:0} MB";
        if (EmptyHint.Visibility == Visibility.Visible) UpdateEmptyHint();
        else ThinkToggle.Visibility = _engine?.Caps.ThinkingToggle == true ? Visibility.Visible : Visibility.Collapsed;
    }
}
