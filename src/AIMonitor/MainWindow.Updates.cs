using System.Windows;
using System.Windows.Documents;
using System.Windows.Threading;
using AIMonitor.Services;

namespace AIMonitor;

/// <summary>Update check (notify only; Services/UpdateCheck.cs) and the About screen.</summary>
public partial class MainWindow
{
    UpdateState _upd = new();
    readonly DispatcherTimer _updTimer = new() { Interval = TimeSpan.FromMinutes(30) };
    bool _updBusy;
    /// <summary>Test runs leave the update check alone unless a test asks for it.</summary>
    bool UpdatesInTests { get; set; }

    void InitUpdates()
    {
        _upd = UpdateCheck.Load();
        ShowUpdateCardIfDue();
        // first look a little after start (start-up stays quick), then every 30 minutes see whether a day has passed
        _updTimer.Tick += (_, _) => { _updTimer.Interval = TimeSpan.FromMinutes(30); _ = MaybeCheckForUpdateAsync(); };
        _updTimer.Interval = TimeSpan.FromSeconds(20);
        _updTimer.Start();
    }

    bool UpdatesOn => Profile.S.UpdateCheck && (!TestMode || UpdatesInTests);

    /// <summary>The daily check: only when it's on and a day has passed since the last one.</summary>
    async Task MaybeCheckForUpdateAsync()
    {
        if (!UpdatesOn || _updBusy || !UpdateCheck.Due(_upd, DateTime.UtcNow)) { ShowUpdateCardIfDue(); return; }
        await RunUpdateCheckAsync();
    }

    async Task RunUpdateCheckAsync()
    {
        _updBusy = true;
        try
        {
            _upd = await UpdateCheck.CheckAsync(_upd, _closing.Token);
            UpdateCheck.Save(_upd);
            ShowUpdateCardIfDue();
        }
        catch (Exception ex) { UpdateCheck.Log("check failed: " + ex.Message); }   // never a popup
        finally { _updBusy = false; }
    }

    void ShowUpdateCardIfDue()
    {
        if (!Profile.S.UpdateCheck || !UpdateCheck.ShouldShow(_upd, DateTime.UtcNow)) { HideUpdateCard(); return; }
        UpdateTitle.Text = $"VERSION {_upd.LatestVersion} IS AVAILABLE";
        UpdateText.Text = $"You have {UpdateCheck.Shown}." + (_upd.LatestNotes.Length > 0 ? "\nWhat's new: " + _upd.LatestNotes : "");
        UpdateCard.Visibility = Visibility.Visible;
        SideCardsChanged();
        UpdatePillText.Text = $"⬆ {_upd.LatestVersion} AVAILABLE";   // the dashboard's header: the card itself is in the chat view
        UpdatePill.Visibility = Visibility.Visible;
    }

    void HideUpdateCard()
    {
        UpdatePill.Visibility = Visibility.Collapsed;
        if (UpdateCard.Visibility != Visibility.Visible) return;
        UpdateCard.Visibility = Visibility.Collapsed;
        SideCardsChanged();
    }

    void UpdatePill_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => ShowView(chat: true);

    /// <summary>The page the OPEN DOWNLOAD PAGE button opens (a release page of the repository in settings, on github.com).</summary>
    string UpdatePage => _upd.LatestPage.Length > 0 ? _upd.LatestPage : UpdateCheck.ReleasesPage(UpdateCheck.Repo);

    void UpdateOpen_Click(object sender, RoutedEventArgs e)
    {
        UpdateCheck.Log("opened the download page " + UpdatePage);
#if DEVTOOLS
        if (UpdatesInTests) return;     // tests never open a browser
#endif
        OpenInBrowser(UpdatePage);
    }

    void UpdateSkip_Click(object sender, RoutedEventArgs e)
    {
        _upd.SkipVersion = _upd.LatestVersion; UpdateCheck.Save(_upd);
        UpdateCheck.Log("skipped version " + _upd.LatestVersion);
        HideUpdateCard();
    }

    void UpdateLater_Click(object sender, RoutedEventArgs e)
    {
        _upd.RemindAfterUtc = DateTime.UtcNow + UpdateCheck.RemindLater; UpdateCheck.Save(_upd);
        UpdateCheck.Log($"remind later: hidden until {_upd.RemindAfterUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm}");
        HideUpdateCard();
    }

    // ---- Settings › Updates ----
    void LoadUpdateSettings()
    {
        SetUpdateOn.IsChecked = Profile.S.UpdateCheck;
        SetUpdateRepo.Text = Profile.S.UpdateRepo;
        SetUpdateStatus.Text = UpdateStatusLine();
    }

    string UpdateStatusLine() =>
        $"This copy: {UpdateCheck.Shown}. " + (_upd.LastCheckUtc is { } t
            ? $"Last check: {t.ToLocalTime():d MMM yyyy HH:mm}" + (_upd.LastResult.Length > 0 ? $" ({_upd.LastResult.TrimEnd('.')})." : ".")
            : "Not checked yet.");

    /// <summary>Reads the Updates section into settings; false (and a message) when the repository isn't owner/name.</summary>
    bool SaveUpdateSettings()
    {
        var repo = SetUpdateRepo.Text.Trim();
        if (repo.Length > 0 && !UpdateCheck.IsValidRepo(repo))
        {
            SetUpdateStatus.Text = "The repository must look like owner/name (for example tiredsapps/tireds-ai-monitor).";
            return false;
        }
        Profile.S.UpdateRepo = repo.Length > 0 ? repo : UpdateCheck.DefaultRepo;
        Profile.S.UpdateCheck = SetUpdateOn.IsChecked == true;
        if (!Profile.S.UpdateCheck) HideUpdateCard(); else ShowUpdateCardIfDue();
        return true;
    }

    /// <summary>CHECK NOW: the user asked, so the once-a-day limit doesn't apply (the result shows in Settings, not a popup).</summary>
    async void UpdateCheckNow_Click(object sender, RoutedEventArgs e)
    {
        var repo = SetUpdateRepo.Text.Trim();
        if (repo.Length > 0 && !UpdateCheck.IsValidRepo(repo)) { SetUpdateStatus.Text = "The repository must look like owner/name."; return; }
        if (_updBusy) return;
        var before = Profile.S.UpdateRepo;
        Profile.S.UpdateRepo = repo.Length > 0 ? repo : UpdateCheck.DefaultRepo;   // for this check (kept only if SAVE is pressed)
        SetUpdateNow.IsEnabled = false; SetUpdateStatus.Text = "Checking…";
        try { await RunUpdateCheckAsync(); }
        finally { Profile.S.UpdateRepo = before; SetUpdateNow.IsEnabled = true; SetUpdateStatus.Text = UpdateStatusLine(); }
    }

    // ---- About ----
    void ShowAbout_Click(object sender, RoutedEventArgs e) => ShowAbout();

    void ShowAbout()
    {
        AboutVersion.Text = $"Version {UpdateCheck.Shown}";
        var repo = UpdateCheck.Repo;
        AboutRepo.Inlines.Clear();
        if (_upd.RepoIsLive && _upd.RepoChecked == repo)
        {
            var link = new Hyperlink(new Run("github.com/" + repo)) { Foreground = Neon.B(Neon.Cyan), Tag = UpdateCheck.RepoPage(repo) };
            link.Click += (_, _) => OpenInBrowser(UpdateCheck.RepoPage(repo));
            AboutRepo.Inlines.Add(link);
        }
        else
        {
            AboutRepo.Inlines.Add(new Run("github.com/" + repo) { Foreground = Neon.B(Neon.Cyan, 0.6) });
            AboutRepo.Inlines.Add(new Run("   (coming soon)") { Foreground = Neon.B(Neon.Cyan, 0.45) });
        }
        AboutImages.Text = Services.Images.ImageRules.Plain;
        AboutWarranty.Text = "This program is provided \"as is\", without warranty of any kind, either expressed or implied, including, but not limited to, "
            + "the implied warranties of merchantability and fitness for a particular purpose. The entire risk as to the quality and performance of the "
            + "program is with you (GPLv3, sections 15 and 16).";
        AboutOverlay.Visibility = Visibility.Visible;
    }

    void AboutClose_Click(object sender, RoutedEventArgs e) => AboutOverlay.Visibility = Visibility.Collapsed;

    /// <summary>Opens LICENSE, THIRD-PARTY-NOTICES.md or KNOWN-ISSUES.md from the program folder (shipped beside the exe).</summary>
    void AboutFile_Click(object sender, RoutedEventArgs e)
    {
        var name = (sender as Hyperlink)?.Tag as string ?? "";
        var f = Path.Combine(AppContext.BaseDirectory, name);
        if (!File.Exists(f)) { MessageBox.Show(this, $"{name} isn't in the program folder ({AppContext.BaseDirectory}).", "Tired's AI Monitor"); return; }
        try
        {   // a file with no program for its type (LICENSE has no extension) opens in Notepad
            var psi = Path.GetExtension(f).Length == 0
                ? new System.Diagnostics.ProcessStartInfo("notepad.exe", "\"" + f + "\"") { UseShellExecute = false }
                : new System.Diagnostics.ProcessStartInfo(f) { UseShellExecute = true };
            System.Diagnostics.Process.Start(psi);
        }
        catch
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", "\"" + f + "\"") { UseShellExecute = false }); }
            catch (Exception ex) { MessageBox.Show(this, $"Couldn't open {name}: {ex.Message}", "Tired's AI Monitor"); }
        }
    }

    static void OpenInBrowser(string url)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
