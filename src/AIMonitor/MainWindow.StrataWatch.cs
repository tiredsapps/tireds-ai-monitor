using System.Windows;
using System.Windows.Controls;
using AIMonitor.Services;
using AIMonitor.Services.Engines;

namespace AIMonitor;

/// <summary>Strata updates its engine by itself (auto-update stays on). When the engine version changes, AI Monitor runs a
/// quick speed check at the next start (once the AI is idle), compares it with the previous version's last numbers, warns
/// when it is more than 5% slower, and offers a one-click rollback to the previous engine (Strata's own
/// `strata components use VERSION`; USE NEWEST goes back to following updates). See Services/StrataVersions.cs.</summary>
public partial class MainWindow
{
    StrataVersions _sv = new();
    bool _svBusy;
    DateTime _svNotBefore = DateTime.MinValue;
    /// <summary>Test runs leave Strata's versions alone unless this is set (--strata-watch).</summary>
    public bool StrataWatchInTests { get; set; }

    void InitStrataWatch()
    {
        _sv = StrataVersions.FromSettings();
        _sv.Load();
        // a slower version that is still in use: the warning stays until dismissed
        if (_sv.S.Checks.LastOrDefault() is { Verdict: "slower", Dismissed: false } c && _sv.S.LastVersion == c.Version && _sv.S.RolledBackFrom == null) ShowCheckCard(c);
        else if (_sv.S.RolledBackFrom != null) ShowRolledBackCard();
    }

    bool StrataWatchOn => Profile.S.StrataSpeedCheck && (!TestMode || StrataWatchInTests);
    /// <summary>A fresh start runs slower for a minute or so (measured: 165 then 195 tok/s on the same prompt 10 s apart),
    /// so the check waits until the AI has been up this long.</summary>
    public static TimeSpan StrataSettle = TimeSpan.FromMinutes(2);
    DateTime? _svUpSince;

    void StrataWatchTick()
    {
        if (!_live.Up) { _svUpSince = null; return; }
        _svUpSince ??= DateTime.Now;
        if (!StrataWatchOn || _svBusy || _engine is not StrataEngine || _live.Version.Length == 0) return;
        if (_sv.Seen(_live.Version, _store))
            Card($"STRATA UPDATED: {_sv.S.PreviousVersion} → {_live.Version}", "Tired's AI Monitor checks its speed in a few minutes, when the AI has settled and is free (under a minute of tests).", ("cyan", null));
        if (_sv.S.PendingCheck == _live.Version && DateTime.Now >= _svNotBefore && DateTime.Now - _svUpSince >= StrataSettle && !_benchRunning && !_appStreaming && !_sending && !_starting
            && _live.State is "idle" or "loaded" or "unknown" && _model.Length > 0)
            _ = RunStrataCheckAsync();
    }

    async Task RunStrataCheckAsync()
    {
        _svBusy = true;
        var version = _live.Version; var prev = _sv.S.PreviousVersion ?? "?";
        try
        {
            Card($"STRATA {version}: CHECKING SPEED…", $"Updated from {prev}. A short speed test runs now (under a minute); answers may be a little slower meanwhile.", ("cyan", null));
            // keep the previous engine for a rollback (Strata's updater removes old ones)
            var keepLine = "";
            try { keepLine = await _sv.KeepPreviousAsync(await _sv.EnginesAsync(_closing.Token), version, _closing.Token); }
            catch (Exception ex) { App.LogError("strata keep previous", ex); keepLine = "Couldn't keep a copy of the previous engine: " + ex.Message; }

            var (newWrite, newRead, runId) = await QuickSpeedAsync();
            if (newWrite == null) { Card($"STRATA {version}", "The speed check didn't finish (the AI was busy or stopped). It runs again at the next start.", ("amber", null)); _svNotBefore = DateTime.Now.AddMinutes(10); return; }
            var check = new StrataVersions.Check { Version = version, Against = prev, Date = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), RunId = runId, NewWrite = newWrite.Value, NewRead = newRead };
            if (StrataVersions.BaselineRun(_store, prev, _model) is long baseId && baseId != runId && StrataVersions.Speed(_store, baseId) is { } old)
            {
                check.OldWrite = old.write; check.OldRead = old.read;
                check.Ratio = check.NewWrite / old.write;
                if (check.Ratio < StrataVersions.SlowerLimit)
                {   // one run can be off by a few percent: measure once more before warning, and keep the better one
                    Card($"STRATA {version}: CHECKING AGAIN…", $"The first run was {100 * (1 - check.Ratio):0}% slower than {prev}; measuring once more to be sure.", ("amber", null));
                    var (w2, r2, id2) = await QuickSpeedAsync();
                    if (w2 is double w && w > check.NewWrite) { check.NewWrite = w; check.NewRead = r2; check.RunId = id2; check.Ratio = w / old.write; }
                }
                check.Verdict = check.Ratio < StrataVersions.SlowerLimit ? "slower" : "ok";
            }
            else check.Verdict = "no-baseline";
            _sv.S.Checks.Add(check);
            if (_sv.S.Checks.Count > 20) _sv.S.Checks.RemoveAt(0);
            _sv.S.PendingCheck = null;
            _sv.Save();
            ShowCheckCard(check, keepLine);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.LogError("strata speed check", ex); Card($"STRATA {version}", "The speed check failed: " + ex.Message, ("amber", null)); _svNotBefore = DateTime.Now.AddMinutes(10); }
        finally { _svBusy = false; }
    }

    /// <summary>The quick benchmark (500 and 20K tokens, cold and warm), saved like any other run. Returns its comparable speed.</summary>
    async Task<(double? write, double? read, long runId)> QuickSpeedAsync()
    {
        if (_engine == null || _benchRunning) return (null, null, 0);
        _benchRunning = true;
        _benchCts = new CancellationTokenSource();
        try
        {
            var runner = new BenchmarkRunner(_engine, _model, _store, _gpu, _gpuLock, quick: true, runsPerSize: 3);
            runner.Progress += p => Dispatcher.BeginInvoke(() => StrataText.Text = $"Speed check: {p.Text}");
            var (runId, _, _) = await Task.Run(() => runner.RunAsync(_benchCts.Token));
            return StrataVersions.Speed(_store, runId) is { } s ? (s.write, s.read, runId) : (null, null, runId);
        }
        catch (Exception ex) { App.LogError("strata quick benchmark", ex); return (null, null, 0); }
        finally
        {
            _benchRunning = false;
            // the benchmark's own requests are already saved; don't count them again from the engine's record
            try { foreach (var r in (await _engine!.ReadLiveAsync(_model, CancellationToken.None)).Requests) _seen.Add(r.Id + r.Time); } catch { }
        }
    }

    void ShowCheckCard(StrataVersions.Check c, string keepLine = "")
    {
        string Pct(double r) => r >= 1 ? $"{100 * (r - 1):0.#}% faster" : $"{100 * (1 - r):0.#}% slower";
        var detail = $" ({c.NewWrite:0} vs {c.OldWrite:0} tokens a second" + (c.Verdict == "slower" ? ", measured twice" : "") + ")";
        var nums = c.OldWrite <= 0
            ? $"Strata updated itself to {c.Version}. It writes {c.NewWrite:0} tokens a second; there were no numbers from {c.Against} to compare with, so this is the yardstick for the next update."
            : c.Verdict == "slower"
                ? $"Strata updated itself to {c.Version}, and it answers about {100 * (1 - c.Ratio):0}% slower than {c.Against}{detail}."
                : $"Strata updated itself to {c.Version}. It answers {(Math.Abs(c.Ratio - 1) < 0.02 ? "about as fast as" : Pct(c.Ratio) + " than")} {c.Against}{detail}.";
        var kept = keepLine.Length > 0 ? " " + keepLine : "";
        var rollback = CanRollBack ? ("GO BACK TO " + _sv.S.PreviousVersion, (Action?)(() => _ = RollBackAsync())) : ((string, Action?)?)null;
        var dismiss = ("OK", (Action?)(() => { c.Dismissed = true; _sv.Save(); HideStrataCard(); }));
        if (c.Verdict == "slower")
            Card("⚠ THE NEW STRATA IS SLOWER", nums + kept, ("red", null), rollback, ("KEEP " + c.Version, dismiss.Item2));
        else
            Card($"STRATA {c.Version}: SPEED CHECKED", nums + kept, ("cyan", null), dismiss, rollback);
    }

    bool CanRollBack => _sv.CliFound && _sv.S.PreviousVersion != null && _sv.S.PreviousFolder != null && _sv.S.Family != null && _sv.S.RolledBackFrom == null;

    void ShowRolledBackCard() =>
        Card($"BACK ON STRATA {_sv.S.PreviousVersion}",
             $"New updates still download, but {_sv.S.PreviousVersion} stays in use until you press USE NEWEST to switch to {_sv.S.RolledBackFrom}.",
             ("cyan", null), ("USE NEWEST", () => _ = UseNewestAsync()), ("HIDE", () => HideStrataCard()));

    async Task RollBackAsync()
    {
        if (_svBusy || _sv.S.PreviousFolder == null || _sv.S.Family == null) return;
        if (_appStreaming || _benchRunning) { Card("NOT NOW", "Wait until the current answer or benchmark has finished, then roll back.", ("amber", null)); return; }
        _svBusy = true;
        var from = _sv.S.LastVersion; var to = _sv.S.PreviousVersion;
        try
        {
            var ok = await SwitchEngineAsync(_sv.S.PreviousFolder, $"Rolling back to {to}");
            if (ok) { _sv.S.RolledBackFrom = from; _sv.Save(); ShowRolledBackCard(); }
        }
        finally { _svBusy = false; }
    }

    async Task UseNewestAsync()
    {
        if (_svBusy || _sv.S.Family == null) return;
        if (_appStreaming || _benchRunning) { Card("NOT NOW", "Wait until the current answer or benchmark has finished.", ("amber", null)); return; }
        _svBusy = true;
        try
        {
            var ok = await SwitchEngineAsync("newest", "Going back to the newest engine");
            if (ok) { _sv.S.RolledBackFrom = null; _sv.Save(); Card("STRATA FOLLOWS UPDATES AGAIN", $"The newest engine ({_sv.S.LastVersion}) is in use.", ("cyan", null), ("OK", () => HideStrataCard())); }
        }
        finally { _svBusy = false; }
    }

    /// <summary>Stop the AI, switch Strata's engine (`strata components use X`), start the AI again with the usual start command.</summary>
    async Task<bool> SwitchEngineAsync(string folderOrNewest, string what)
    {
        try
        {
            Card(what.ToUpperInvariant() + "…", "Stopping the AI…", ("cyan", null));
            var wasUp = _live.Up;
            if (Profile.S.StopCommand.Trim().Length > 0) StopEngine(); else await _sv.RunAsync("launch --stop", _closing.Token, 120);
            for (int i = 0; i < 90 && _engine != null && (await _engine.ReadLiveAsync(_model, _closing.Token)).Up; i++) await Task.Delay(1000);
            StrataText.Text = "Switching the engine…";
            var engines = await _sv.EnginesAsync(_closing.Token);
            if (folderOrNewest != "newest") await Task.Run(() => _sv.RestorePreviousIfMissing(engines));
            var (ok, msg) = await _sv.UseAsync(folderOrNewest, _sv.S.Family!, _closing.Token);
            if (!ok) Card("COULDN'T SWITCH THE ENGINE", $"Strata said: {msg}\nNothing was changed.", ("red", null), ("OK", () => HideStrataCard()));
            if (wasUp)
            {
                StrataText.Text = "Starting the AI again…";
                if (Profile.S.StartCommand.Trim().Length > 0) await StartWithScreenAsync();
                else StrataText.Text = "Start the AI again yourself (no start command is set in Settings).";
            }
            return ok;
        }
        catch (Exception ex)
        {
            App.LogError("strata switch engine", ex);
            Card("COULDN'T SWITCH THE ENGINE", ex.Message, ("red", null), ("OK", () => HideStrataCard()));
            return false;
        }
    }

    void Card(string title, string text, (string color, object? _) look, params (string label, Action? click)?[] buttons)
    {
        var (border, bg, fg) = look.color switch
        {
            "red" => ("#AAFF4D6A", "#22FF4D6A", "#FF9AAA"),
            "amber" => ("#AAFFB020", "#18FFB020", "#FFD27F"),
            _ => ("#5500E5FF", "#1400E5FF", "#7FF3FF"),
        };
        var conv = new System.Windows.Media.BrushConverter();
        StrataCard.BorderBrush = (System.Windows.Media.Brush)conv.ConvertFromString(border)!;
        StrataCard.Background = (System.Windows.Media.Brush)conv.ConvertFromString(bg)!;
        StrataTitle.Foreground = (System.Windows.Media.Brush)conv.ConvertFromString(fg)!;
        StrataTitle.Text = title; StrataText.Text = text;
        StrataButtons.Children.Clear();
        foreach (var b in buttons)
        {
            if (b is not { } x || x.click == null) continue;
            var btn = new Button { Content = x.label, Style = (Style)FindResource("SmallGhostButton"), Margin = new Thickness(0, 4, 6, 0) };
            var act = x.click;
            btn.Click += (_, _) => act();
            StrataButtons.Children.Add(btn);
        }
        StrataCard.Visibility = Visibility.Visible;
        SideCardsChanged();
    }

    void HideStrataCard() { StrataCard.Visibility = Visibility.Collapsed; SideCardsChanged(); }

    /// <summary>A card in the chat side panel takes room: the small speed chart hides and the big number shrinks, so the
    /// gauges and the bottom lines (last request, today, the buttons) still fit.</summary>
    void SideCardsChanged()
    {
        var cards = (StrataCard.Visibility == Visibility.Visible ? 1 : 0) + (UpdateCard.Visibility == Visibility.Visible ? 1 : 0);
        SChart.Visibility = cards > 0 ? Visibility.Collapsed : Visibility.Visible;
        SBig.FontSize = cards switch { 0 => 104, 1 => 72, _ => 56 };
    }
}
