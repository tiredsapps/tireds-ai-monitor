using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AIMonitor.Services;
using AIMonitor.Services.Engines;

namespace AIMonitor;

/// <summary>Benchmark start (speed / quality / both) and the quality, speed × smarts and compare views.</summary>
public partial class MainWindow
{
    string _view = "speed";
    string _mode = "both";
    JsonObject? _shownQuality;
    JsonNode? _shownReceipt;
    string _qFilter = "all";
    bool _settingView;

    static JsonObject? QualityOf(JsonNode? receipt) => receipt?["quality"] as JsonObject;
    static double? D(JsonNode? n) { try { return n?.GetValue<double>(); } catch { return null; } }

    // ---------- start: what to measure ----------
    void ShowStartPanel()
    {
        ShowView(chat: false);
        ShowOverlay();
        OvTitle.Text = "RUN BENCHMARK";
        OvViews.Visibility = Visibility.Collapsed; OvBottom.Visibility = Visibility.Collapsed; OvProgressBox.Visibility = Visibility.Collapsed;
        OvExport.Visibility = Visibility.Collapsed; OvReceipt.Visibility = Visibility.Collapsed; OvCancel.Visibility = Visibility.Collapsed;
        foreach (var p in new UIElement[] { OvBody, QBody, SxSBody, CmpBody }) p.Visibility = Visibility.Collapsed;
        OvStart.Visibility = Visibility.Visible;
        try
        {
            var set = QualityTaskSet.Load();
            ModeCats.Text = $"Quality task set {set.Version}: " + string.Join(" · ", set.Categories.Select(c => $"{c.Name} ({set.Tasks.Count(t => t.Cat == c.Id)})")) +
                            ". Original tasks, each graded by code (no AI judge). Temperature 0, a fixed seed, thinking off, the same system prompt for every model.";
        }
        catch (Exception ex) { ModeCats.Text = "The quality task set couldn't be read: " + ex.Message; }
        Mode_Checked(this, new RoutedEventArgs());
    }

    void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (ModeAbout == null) return;
        _mode = ModeSpeed.IsChecked == true ? "speed" : ModeQuality.IsChecked == true ? "quality" : "both";
        int n = 0; try { n = QualityTaskSet.Load().Tasks.Count; } catch { }
        ModeAbout.Text = _mode switch
        {
            "speed" => "How fast your AI reads and writes: up to 4 prompt sizes (500 to 100K tokens; sizes your model can't hold are skipped), each 3 times cold and 3 times warm, with 256-token answers. About 10 minutes or more.",
            "quality" => $"How smart your AI is on your PC: {n} built-in tasks in 6 categories, each run twice. If the two runs disagree, the task is marked inconsistent. About 5–10 minutes on a fast setup.",
            _ => $"Speed first (about 10 minutes), then the {n} quality tasks (about 5–10 minutes), so you see the trade-off between speed and smarts on one screen.",
        };
    }

    async void ModeStart_Click(object sender, RoutedEventArgs e) => await StartBenchmarkAsync(ask: false, mode: _mode);

    // ---------- which results view ----------
    void View_Checked(object sender, RoutedEventArgs e)
    {
        if (_settingView || sender is not RadioButton { Tag: string v } || !IsLoaded) return;
        SetView(v);
    }

    void SetView(string v)
    {
        _view = v;
        _settingView = true;
        foreach (var rb in new[] { ViewSpeed, ViewQuality, ViewSxS, ViewCompare }) rb.IsChecked = (string)rb.Tag == v;
        _settingView = false;
        OvStart.Visibility = Visibility.Collapsed;
        OvBody.Visibility = v == "speed" ? Visibility.Visible : Visibility.Collapsed;
        QBody.Visibility = v == "quality" ? Visibility.Visible : Visibility.Collapsed;
        SxSBody.Visibility = v == "sxs" ? Visibility.Visible : Visibility.Collapsed;
        CmpBody.Visibility = v == "compare" ? Visibility.Visible : Visibility.Collapsed;
        OvBottom.Visibility = v == "speed" ? Visibility.Visible : Visibility.Collapsed;
        if (v == "compare") FillCompare(initial: true);
        if (v == "sxs") FillSxS();
    }

    /// <summary>Called by ShowRun: fills the quality views and picks a view that has something to show.</summary>
    void ShowRunQuality(long runId, JsonNode? receipt, bool hasSpeed)
    {
        _shownReceipt = receipt;
        _shownQuality = QualityOf(receipt);
        OvViews.Visibility = Visibility.Visible;
        ViewSpeed.IsEnabled = hasSpeed;
        ViewQuality.IsEnabled = _shownQuality != null;
        ViewSxS.IsEnabled = hasSpeed && _shownQuality != null;
        ViewCompare.IsEnabled = _shownQuality != null || hasSpeed;
        if (_shownQuality != null) FillQuality(_shownQuality);
        var want = _view;
        if (want == "speed" && !hasSpeed) want = "quality";
        if (want == "quality" && _shownQuality == null) want = "speed";
        if (want == "sxs" && !ViewSxS.IsEnabled) want = hasSpeed ? "speed" : "quality";
        SetView(want);
    }

    static (Color, Color) ScoreColors(double s) => s >= 75 ? (Neon.Cyan, Neon.Green) : s >= 50 ? (Neon.Cyan, Neon.Violet) : (Neon.Amber, Neon.Red);

    void FillQuality(JsonObject q)
    {
        var overall = D(q["overall"]);
        int runs = q["settings"]?["runs_per_task"]?.GetValue<int>() ?? 2;
        var (c1, c2) = ScoreColors(overall ?? 0);
        QDial.Set("QUALITY SCORE", (overall ?? 0) / 100, overall?.ToString("0") ?? "–", $"OUT OF 100 · TASK SET {q["task_set"]?.ToString().ToUpperInvariant()}",
            $"{q["tasks_run"]} tasks × {runs} runs · {q["inconsistent"]} inconsistent" + (q["status"]?.ToString() == "cancelled" ? " · CANCELLED" : ""), c1, c2);
        QMinis.Children.Clear();
        foreach (var (id, cat) in q["categories"]!.AsObject())
        {
            var s = D(cat!["score"]) ?? 0;
            var g = new RingGauge { HorizontalAlignment = HorizontalAlignment.Center };
            var (a, b) = ScoreColors(s);
            g.Set(s / 100, s.ToString("0"), "", a, b);
            var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 6), ToolTip = $"{cat["name"]}: {cat["passed_runs"]} of {(cat["tasks"]?.GetValue<int>() ?? 0) * runs} runs passed" };
            sp.Children.Add(g);
            sp.Children.Add(new TextBlock { Text = cat["name"]!.ToString(), FontSize = 13, Foreground = Neon.B(Color.FromRgb(0x9F, 0xC4, 0xE8)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -4, 0, 0) });
            QMinis.Children.Add(sp);
        }
        var skipped = q["skipped"] as JsonObject;
        QNote.Text = $"Temperature {q["settings"]?["temperature"]}, seed {q["settings"]?["seed"]}, thinking off, same system prompt for every model. Graded by code only; " +
                     "code runs in a sandbox with no file or network access. Scores compare only within the same task set." +
                     (skipped is { Count: > 0 } ? $" Skipped {skipped.Count} long-input task{(skipped.Count == 1 ? "" : "s")}: {skipped.First().Value}." : "") +
                     $" Took {TimeSpan.FromSeconds(D(q["seconds"]) ?? 0):m\\:ss}.";
        QDetail.Visibility = Visibility.Collapsed;
        FillQList();
    }

    void QFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string f }) _qFilter = f;
        if (IsLoaded && _shownQuality != null) FillQList();
    }

    void FillQList()
    {
        QList.Children.Clear();
        if (_shownQuality?["tasks"] is not JsonArray tasks) return;
        var cats = _shownQuality["categories"] as JsonObject;
        foreach (var t in tasks)
        {
            var score = D(t!["score"]) ?? 0; var incons = t["inconsistent"]?.GetValue<bool>() == true;
            if (_qFilter == "failed" && score >= 1) continue;
            if (_qFilter == "incons" && !incons) continue;
            var row = new Grid { Margin = new Thickness(0, 0, 0, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand, Tag = t };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var (mark, col) = score >= 1 ? ("✓", Neon.Green) : score <= 0 ? ("✗", Neon.Red) : ("½", Neon.Amber);
            TextBlock Cell(string text, int c, double size, Brush b, bool trim = false)
            {
                var tb = new TextBlock { Text = text, FontSize = size, Foreground = b, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 5, 10, 5) };
                if (trim) tb.TextTrimming = TextTrimming.CharacterEllipsis;
                Grid.SetColumn(tb, c); row.Children.Add(tb); return tb;
            }
            Cell(mark, 0, 18, Neon.B(col)).FontFamily = new FontFamily("Segoe UI Symbol");
            Cell(cats?[t["cat"]!.ToString()]?["short"]?.ToString() ?? t["cat"]!.ToString(), 1, 12, Neon.B(Neon.Muted)).FontFamily = new FontFamily("Bahnschrift");
            Cell(t["title"]!.ToString(), 2, 14, Neon.B(Color.FromRgb(0xE6, 0xF6, 0xFF)), true);
            var runs = t["runs"]!.AsArray();
            var reason = runs.Select(r => r!["reason"]!.ToString()).FirstOrDefault(r => score >= 1 || !string.IsNullOrEmpty(r)) ?? "";
            var firstFail = runs.FirstOrDefault(r => r!["pass"]!.GetValue<bool>() == false)?["reason"]?.ToString();
            Cell(score >= 1 ? reason : firstFail ?? reason, 3, 12.5, Neon.B(score >= 1 ? Neon.Dim : Color.FromRgb(0x9F, 0xB4, 0xCC)), true);
            if (incons)
            {
                var tag = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 1, 8, 1), BorderThickness = new Thickness(1), BorderBrush = Neon.B(Neon.Amber, 0.5), Background = Neon.B(Neon.Amber, 0.12), VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "INCONSISTENT", FontSize = 11, Foreground = Neon.B(Neon.Amber), FontFamily = new FontFamily("Bahnschrift") } };
                Grid.SetColumn(tag, 4); row.Children.Add(tag);
            }
            row.MouseEnter += (_, _) => row.Background = Neon.B(Neon.Cyan, 0.07);
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (_, _) => ShowTaskDetail((JsonObject)row.Tag);
            QList.Children.Add(row);
        }
        if (QList.Children.Count == 0)
            QList.Children.Add(new TextBlock { Text = _qFilter == "failed" ? "No failed tasks." : "No inconsistent tasks: every task gave the same result both times.", FontSize = 14, Foreground = Neon.B(Neon.Muted), Margin = new Thickness(4, 10, 0, 0) });
    }

    void ShowTaskDetail(JsonObject t)
    {
        QDetailTitle.Text = t["title"]!.ToString().ToUpperInvariant();
        QDetailBody.Children.Clear();
        void Add(string text, double size, Color c, bool mono = false, double top = 0)
            => QDetailBody.Children.Add(new TextBlock
            {
                Text = text, FontSize = size, Foreground = Neon.B(c), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0),
                FontFamily = new FontFamily(mono ? "Cascadia Mono, Consolas" : "Segoe UI"),
            });
        QualityTask? task = null;
        try { task = QualityTaskSet.Load(_shownQuality?["task_set"]?.ToString() ?? "v1").Tasks.FirstOrDefault(x => x.Id == t["id"]!.ToString()); } catch { }
        var cat = _shownQuality?["categories"]?[t["cat"]!.ToString()]?["name"]?.ToString() ?? t["cat"]!.ToString();
        Add($"{cat} · task {t["id"]}", 13, Neon.Muted);
        if (task != null)
        {
            Add("WHAT IT WAS ASKED", 12, Color.FromRgb(0x6F, 0xA8, 0xD8), top: 12);
            var p = task.Size != null
                ? $"(a {task.Size.ToUpperInvariant()}-token excerpt of Pride and Prejudice with three made-up sentences hidden in it)\n\n" + task.Prompt[(task.Prompt.LastIndexOf("</text>", StringComparison.Ordinal) + 7)..].Trim()
                : task.Prompt;
            Add(p.Length > 1800 ? p[..1800] + "…" : p, 13, Color.FromRgb(0xCF, 0xE8, 0xFF), mono: true, top: 4);
        }
        var runs = t["runs"]!.AsArray();
        for (int i = 0; i < runs.Count; i++)
        {
            var r = runs[i]!;
            bool pass = r["pass"]!.GetValue<bool>();
            Add($"RUN {i + 1}: {(pass ? "PASS" : "FAIL")}  ·  {r["reason"]}  ·  {r["answer_tokens"]} tokens, {r["seconds"]} s", 13.5, pass ? Neon.Green : Neon.Red, top: 14);
            var ans = r["answer"]?.ToString() ?? "";
            if (i > 0 && ans == runs[0]!["answer"]?.ToString()) { Add("Same answer as run 1.", 13, Neon.Muted, top: 4); continue; }
            Add(ans.Length == 0 ? "(empty answer)" : ans, 13, Color.FromRgb(0xE6, 0xF6, 0xFF), mono: true, top: 4);
        }
        QDetail.Visibility = Visibility.Visible;
    }

    void QDetailClose_Click(object sender, RoutedEventArgs e) => QDetail.Visibility = Visibility.Collapsed;

    // ---------- speed × smarts ----------
    static double? WriteSpeed(List<BenchStat> s) => s.FirstOrDefault(x => x.Size == "short" && x.Kind == "cold")?.Write.Avg;

    static string RunLabel(JsonNode? r, long id)
    {
        var e = r?["engine"];
        var q = e?["quant"]?.ToString();
        return $"#{id} {ModelName(e)}" + (string.IsNullOrEmpty(q) ? "" : " " + q);
    }

    void FillSxS()
    {
        if (_shownRun == null) return;
        var q = _shownQuality; var w = WriteSpeed(_shownStats);
        var allRuns = _store.Runs();
        var pts = new List<ScatterChart.Pt>(); int noSpeed = 0;
        string version = q?["task_set"]?.ToString() ?? "v1";
        double wMax = 1;
        foreach (var r in allRuns)
        {
            var rec = JsonNode.Parse(r.ReceiptJson); var rq = QualityOf(rec);
            if (rq?["overall"] == null || rq["task_set"]?.ToString() != version) continue;
            var ws = WriteSpeed(_store.Results(r.Id));
            if (ws == null) { noSpeed++; continue; }
            wMax = Math.Max(wMax, ws.Value);
            pts.Add(new(ws.Value, D(rq["overall"]) ?? 0, RunLabel(rec, r.Id), r.Id == _shownRun));
        }
        double wScale = NiceCeil(Math.Max(wMax, w ?? 0) * 1.05);
        SxSWrite.Set("WRITING SPEED", (w ?? 0) / wScale, w?.ToString("0") ?? "–", "TOK/S · COLD", "how fast it answers (500-token prompt)", Neon.Cyan, Neon.Violet);
        var o = D(q?["overall"]);
        var (c1, c2) = ScoreColors(o ?? 0);
        SxSQual.Set("QUALITY SCORE", (o ?? 0) / 100, o?.ToString("0") ?? "–", $"OUT OF 100 · TASK SET {version.ToUpperInvariant()}", "how often it gets things right", c1, c2);
        SxSChart.Title = "SPEED × SMARTS";
        SxSChart.Sub = $"Every saved run that measured both (task set {version}). This run glows." + (noSpeed > 0 ? $" {noSpeed} quality-only run{(noSpeed == 1 ? "" : "s")} not shown (no speed)." : "");
        SxSChart.XTitle = "writing speed, tok/s (500-token prompt, cold)"; SxSChart.YTitle = "quality score (0–100)";
        SxSChart.Empty = "Run Both on more models or quants to see the trade-off here.";
        SxSChart.Points = pts;
        SxSChart.Refresh();
    }

    // ---------- test aid: pictures of every quality view and both share images ----------
#if DEVTOOLS
    /// <summary>--tour-compare=ID,ID: the runs the tour's compare picture shows (default: this run and the one before).</summary>
    public string? TourCompare { get; set; }

    async Task QualityScreensAsync(long runId)
    {
        ShowView(chat: false); ShowOverlay(); ShowRun(runId);
        if (_shownQuality != null)
        {
            SetView("quality"); QfAll.IsChecked = true; await ShotAsync($"quality-{runId}-1-overview");
            QfFailed.IsChecked = true; await ShotAsync($"quality-{runId}-2-failed");
            if (_shownQuality["tasks"]!.AsArray().FirstOrDefault(t => D(t!["score"]) < 1) is JsonObject failed)
            { ShowTaskDetail(failed); await ShotAsync($"quality-{runId}-3-task-{failed["id"]}"); QDetail.Visibility = Visibility.Collapsed; }
            QfAll.IsChecked = true;
            Log($"quality #{runId}: overall {_shownQuality["overall"]} · " + string.Join(", ", _shownQuality["categories"]!.AsObject().Select(kv => $"{kv.Key} {kv.Value!["score"]}")) +
                $" · inconsistent {_shownQuality["inconsistent"]} · skipped {(_shownQuality["skipped"] as JsonObject)?.Count ?? 0} · {_shownQuality["seconds"]} s");
        }
        if (ViewSxS.IsEnabled) { SetView("sxs"); await ShotAsync($"sxs-{runId}"); }
        if (TourCompare != null)
        {
            SetView("compare");
            _cmpPicked.Clear(); _cmpPicked.AddRange(TourCompare.Split(',').Select(long.Parse));
            FillCompare();
            await ShotAsync($"compare-{string.Join("-", _cmpPicked)}");
        }
        // share images: the preview, then the saved PNGs (saved straight to the tour folder; the clipboard is tested once, separately)
        OvShare_Click(this, new RoutedEventArgs());
        foreach (var rb in new[] { ShareSquare, ShareWide })
        {
            rb.IsChecked = true; RenderSharePreview();
            await ShotAsync($"share-{runId}-preview-{rb.Tag}");
            var path = Path.Combine(ScreensDir!, $"share-{runId}-{rb.Tag}.png");
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(_shareBmp!));
            using (var fs = File.Create(path)) enc.Save(fs);
        }
        ShareHideModel.IsChecked = true; ShareHidePc.IsChecked = true; ShareSquare.IsChecked = true; RenderSharePreview();
        { var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(_shareBmp!)); using var fs = File.Create(Path.Combine(ScreensDir!, $"share-{runId}-square-private.png")); enc.Save(fs); }
        ShareHideModel.IsChecked = false; ShareHidePc.IsChecked = false;
        if (TourClipboard) ClipboardCheck();
        ShareOverlay.Visibility = Visibility.Collapsed;
    }

    public bool TourClipboard { get; set; }

    /// <summary>Copies the share image, checks the clipboard holds a PNG and a bitmap, then puts back the text that was there.</summary>
    void ClipboardCheck()
    {
        string? before = null;
        try { if (Clipboard.ContainsText()) before = Clipboard.GetText(); else if (!Clipboard.GetDataObject()?.GetFormats().Any() ?? true) before = ""; } catch { }
        if (before == null) { Log("clipboard check skipped: the clipboard holds something other than text, and it isn't mine to overwrite"); return; }
        try
        {
            ShareImage.Copy(_shareBmp!);
            var d = Clipboard.GetDataObject();
            Log($"clipboard after copy: PNG {d?.GetDataPresent("PNG")}, bitmap {Clipboard.ContainsImage()}, size {Clipboard.GetImage()?.PixelWidth}x{Clipboard.GetImage()?.PixelHeight}");
        }
        catch (Exception ex) { Log("clipboard copy failed: " + ex.Message); }
        finally
        {
            try { if (before.Length > 0) Clipboard.SetText(before); else Clipboard.Clear(); Log("clipboard put back as it was (text)"); } catch (Exception ex) { Log("clipboard restore failed: " + ex.Message); }
        }
    }

#endif

    // ---------- compare 2 to 4 runs ----------
    readonly List<long> _cmpPicked = new();

    void FillCompare(bool initial = false)
    {
        var version = _shownQuality?["task_set"]?.ToString() ?? "v1";
        var runs = _store.Runs().Where(r => r.Status is "done" or "cancelled").Select(r => (r, rec: JsonNode.Parse(r.ReceiptJson)))
                        .Where(x => QualityOf(x.rec) is { } q ? q["task_set"]?.ToString() == version : _store.Results(x.r.Id).Count > 0).Take(10).ToList();
        if (initial)
        {
            _cmpPicked.Clear();
            if (_shownRun is long me) _cmpPicked.Add(me);
            foreach (var x in runs.Where(x => x.r.Id != _shownRun && QualityOf(x.rec) != null).Take(1)) _cmpPicked.Add(x.r.Id);
            if (_cmpPicked.Count < 2) foreach (var x in runs.Where(x => !_cmpPicked.Contains(x.r.Id)).Take(2 - _cmpPicked.Count)) _cmpPicked.Add(x.r.Id);
        }
        CmpHint.Text = $"Pick 2 to 4 saved runs. Quality scores are compared only within task set {version}; the best in each row is highlighted.";
        CmpPick.Children.Clear();
        foreach (var (r, rec) in runs)
        {
            var tb = new ToggleButton
            {
                Content = RunLabel(rec, r.Id) + " · " + r.Started[5..16] + (QualityOf(rec) == null ? " · speed only" : QualityOf(rec)?["overall"] != null && _store.Results(r.Id).Count == 0 ? " · quality only" : ""),
                Style = (Style)FindResource("TogglePill"), Margin = new Thickness(0, 0, 8, 8), IsChecked = _cmpPicked.Contains(r.Id), Tag = r.Id, FontSize = 13,
            };
            tb.Click += (_, _) =>
            {
                var id = (long)tb.Tag;
                if (tb.IsChecked == true) { if (_cmpPicked.Count >= 4) { tb.IsChecked = false; return; } _cmpPicked.Add(id); }
                else _cmpPicked.Remove(id);
                FillCompare();
            };
            CmpPick.Children.Add(tb);
        }
        BuildCompareGrid(runs.Where(x => _cmpPicked.Contains(x.r.Id)).OrderBy(x => _cmpPicked.IndexOf(x.r.Id)).ToList());
    }

    void BuildCompareGrid(List<(Store.RunRow r, JsonNode? rec)> picked)
    {
        CmpGrid.Children.Clear(); CmpGrid.RowDefinitions.Clear(); CmpGrid.ColumnDefinitions.Clear();
        if (picked.Count < 2) { CmpFoot.Text = "Pick at least two runs."; return; }
        CmpGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        foreach (var _ in picked) CmpGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var stats = picked.ToDictionary(x => x.r.Id, x => _store.Results(x.r.Id));
        int row = 0;
        void NewRow(double h) { CmpGrid.RowDefinitions.Add(new RowDefinition { Height = h > 0 ? new GridLength(h) : GridLength.Auto }); row++; }
        void Put(UIElement el, int r, int c) { Grid.SetRow(el, r); Grid.SetColumn(el, c); CmpGrid.Children.Add(el); }

        // header: what each run is
        NewRow(0);
        Put(new TextBlock { Text = "", Margin = new Thickness(0, 0, 0, 8) }, row - 1, 0);
        for (int i = 0; i < picked.Count; i++)
        {
            var (r, rec) = picked[i]; var e = rec?["engine"]; var h = rec?["hardware"];
            var sp = new StackPanel { Margin = new Thickness(10, 0, 10, 10) };
            sp.Children.Add(new TextBlock { Text = $"#{r.Id} {ModelName(e)}", FontFamily = new FontFamily("Bahnschrift"), FontSize = 19, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = string.Join(" · ", new[] { e?["quant"]?.ToString(), $"{EngineName(e)} {e?["version"]}".Trim() }.Where(x => !string.IsNullOrWhiteSpace(x))), FontSize = 13, Foreground = Neon.B(Color.FromRgb(0x9F, 0xC4, 0xE8)), TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = $"{(h?["gpu"]?.ToString() ?? "").Replace("NVIDIA GeForce ", "")} · {r.Started[..16]}", FontSize = 12, Foreground = Neon.B(Neon.Muted), TextTrimming = TextTrimming.CharacterEllipsis });
            Put(sp, row - 1, i + 1);
        }

        void Metric(string label, Func<long, JsonNode?, double?> get, Func<double, string> fmt, bool lowerBetter = false, bool score = false, bool big = false)
        {
            var vals = picked.Select(x => get(x.r.Id, x.rec)).ToList();
            if (vals.All(v => v == null)) return;
            NewRow(big ? 64 : 46);
            Put(new TextBlock { Text = label, FontSize = big ? 17 : 14, Foreground = Neon.B(big ? Color.FromRgb(0x7F, 0xF3, 0xFF) : Color.FromRgb(0x9F, 0xC4, 0xE8)), VerticalAlignment = VerticalAlignment.Center, FontFamily = new FontFamily(big ? "Bahnschrift" : "Segoe UI") }, row - 1, 0);
            var present = vals.Where(v => v != null).Select(v => v!.Value).ToList();
            double best = lowerBetter ? present.Min() : present.Max();
            double scale = score ? 100 : Math.Max(1e-9, present.Max());
            bool someDiffer = present.Distinct().Count() > 1;
            for (int i = 0; i < vals.Count; i++)
            {
                var v = vals[i];
                bool win = v != null && someDiffer && Math.Abs(v.Value - best) < 1e-9;
                var cell = new Border { Margin = new Thickness(6, 3, 6, 3), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 2, 10, 2),
                    BorderThickness = new Thickness(1), BorderBrush = win ? Neon.B(Neon.Cyan, 0.8) : Neon.B(Colors.White, 0.06), Background = win ? Neon.B(Neon.Cyan, 0.12) : Brushes.Transparent };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(big ? 110 : 96) }); g.ColumnDefinitions.Add(new ColumnDefinition());
                var t = new TextBlock { Text = v == null ? "–" : fmt(v.Value), FontFamily = new FontFamily("Bahnschrift"), FontSize = big ? 30 : 20, Foreground = win ? Neon.B(Color.FromRgb(0xEA, 0xFF, 0xFF)) : Neon.B(Color.FromRgb(0xCF, 0xE8, 0xFF)), VerticalAlignment = VerticalAlignment.Center };
                if (win) t.Effect = new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 0, BlurRadius = 14, Color = Neon.Cyan, Opacity = 0.9 };
                g.Children.Add(t);
                if (v != null)
                {
                    double frac = Math.Clamp(v.Value / scale, 0, 1);   // bars always show the amount (also where lower is better; BEST marks the winner)
                    var track = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = Neon.B(Colors.White, 0.07), VerticalAlignment = VerticalAlignment.Center };
                    var fill = new Border { Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Background = win ? (Brush)FindResource("BarFill") : Neon.B(Neon.Violet, 0.6) };
                    var tg = new Grid(); tg.Children.Add(track); tg.Children.Add(fill);
                    tg.SizeChanged += (_, _) => fill.Width = tg.ActualWidth * frac;
                    Grid.SetColumn(tg, 1); g.Children.Add(tg);
                }
                if (win)
                {
                    var star = new TextBlock { Text = "BEST", FontSize = 10, FontFamily = new FontFamily("Bahnschrift"), Foreground = Neon.B(Neon.Cyan), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
                    Grid.SetColumn(star, 1); g.Children.Add(star);
                }
                cell.Child = g;
                Put(cell, row - 1, i + 1);
            }
        }

        static string F0(double v) => v.ToString("0");
        Metric("Quality score", (_, rec) => D(QualityOf(rec)?["overall"]), F0, score: true, big: true);
        var set = QualityTaskSet.Load(_shownQuality?["task_set"]?.ToString() ?? "v1");
        foreach (var c in set.Categories)
            Metric("  " + c.Name, (_, rec) => D(QualityOf(rec)?["categories"]?[c.Id]?["score"]), F0, score: true);
        Metric("Inconsistent tasks", (_, rec) => D(QualityOf(rec)?["inconsistent"]), F0, lowerBetter: true);
        Metric("Writing speed, tok/s", (id, _) => WriteSpeed(stats[id]), F0, big: true);
        Metric("Reading speed, tok/s (20K)", (id, _) => stats[id].FirstOrDefault(s => s.Size == "medium" && s.Kind == "cold")?.Read?.Avg, v => v.ToString("N0"));
        Metric("First word, s (500 tokens)", (id, _) => stats[id].FirstOrDefault(s => s.Size == "short" && s.Kind == "cold")?.Ttft.Avg, v => v.ToString("0.00"), lowerBetter: true);
        CmpFoot.Text = "Quality: each category = share of its runs that passed, 0–100 (each task runs twice); the quality score = average of the categories. Speeds: averages from the benchmark (cold). Highlighted = best in that row (lowest for first word and inconsistent tasks). \"–\" = not measured in that run.";
    }
}
