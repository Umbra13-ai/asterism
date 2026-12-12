using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Asterism.Core;

namespace Asterism;

/// <summary>General settings. Every change is saved as soon as it is made (text fields when they lose focus or on Enter).</summary>
public partial class SettingsView : System.Windows.Controls.UserControl
{
    private IHubShell _shell = null!;
    private int _shownRevision = -1;
    private bool _loading;
    private bool _inboxAutoDetected;

    public SettingsView()
    {
        InitializeComponent();
    }

    public void Init(IHubShell shell) => _shell = shell;

    private ConfigStore Config => _shell.Engine.Config;

    public void Refresh()
    {
        if (_shell is null) return;
        // Reload when the settings changed (here, by the API or by hand), but never under a field being typed in.
        if (Config.Revision == _shownRevision || IsKeyboardFocusWithin && Keyboard.FocusedElement is System.Windows.Controls.TextBox) return;
        Load();
    }

    private void Load()
    {
        _loading = true;
        try
        {
            _shownRevision = Config.Revision;
            var s = Config.Data.Settings;
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var path = Config.FilePath.StartsWith(local, StringComparison.OrdinalIgnoreCase)
                ? "%LOCALAPPDATA%" + Config.FilePath[local.Length..]
                : Config.FilePath;
            TxtSub.Text = Config.LoadError is null
                ? $"Saved automatically to {path}"
                : $"subscribers.json has a problem and cannot be changed here until it is fixed: {Config.LoadError}";
            TxtSub.SetResourceReference(TextBlock.ForegroundProperty, Config.LoadError is null ? "Text2Brush" : "RedBrush");

            var folders = s.WatchFolders.Select(w =>
            {
                var role = FolderRoles.Resolve(Config.Data, w.Path, w.Name);
                return new FolderVm
                {
                    Path = w.Path,
                    DriveUrl = w.DriveUrl,
                    RoleLabel = FolderRoles.Label(role),
                    RoleTooltip = FolderRoles.Description(role) + (w.Role.Length == 0 ? " (Taken from the folder's name; click to choose.)" : "")
                };
            }).ToList();
            GlobalFolders.ItemsSource = folders;
            TxtNoFolders.Visibility = folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            TxtInbox.Text = s.AgentMailInbox;
            TxtAutoDetected.Visibility = _inboxAutoDetected ? Visibility.Visible : Visibility.Collapsed;
            TxtKeyFile.Text = s.AgentMailKeyFile;
            TxtKeyStatus.Text = string.IsNullOrWhiteSpace(s.AgentMailKeyFile)
                ? "No API key set yet. Emails cannot be sent until one is set."
                : File.Exists(s.AgentMailKeyFile)
                    ? "Key file found. Keys set here are stored encrypted for your Windows account."
                    : "The key file was not found. Set the key again or browse to the file.";
            bool haveKey = !string.IsNullOrWhiteSpace(s.AgentMailKeyFile) && File.Exists(s.AgentMailKeyFile);
            BtnSetKey.Style = (Style)FindResource(haveKey ? "BtnSm" : "BtnSmPrimary");
            BtnSetKey.Content = haveKey ? "Replace API Key…" : "Set API Key…";

            TxtMailPerDay.Text = LimitText(s.EmailLimitPerDay);
            TxtMailPer5Min.Text = LimitText(s.EmailLimitPer5Min);
            TxtMailPerMonth.Text = LimitText(s.EmailLimitPerMonth);
            TxtWakePerHour.Text = LimitText(s.WakeLimitPerHour);
            TxtWakePerDay.Text = LimitText(s.WakeLimitPerDay);
            TxtTeamWakePerHour.Text = LimitText(s.TeamWakeLimitPerHour);
            TxtLoopHops.Text = LimitText(s.LoopHopLimit);
            TxtPoll.Text = s.PollIntervalSec.ToString(CultureInfo.InvariantCulture);
            TxtStable.Text = s.StableSeconds.ToString(CultureInfo.InvariantCulture);
            SegOff.IsChecked = s.PopupMode == "off";
            SegFailures.IsChecked = s.PopupMode == "failures";
            SegAll.IsChecked = s.PopupMode == "all";

            SwApi.IsChecked = s.ApiEnabled;
            TxtApiTitle.Text = $"Local HTTP API (127.0.0.1:{s.ApiPort})";
            TxtPort.Text = s.ApiPort.ToString(CultureInfo.InvariantCulture);
            BtnCopyApi.IsEnabled = s.ApiEnabled;
            SwConnector.IsChecked = s.ConnectorEnabled;
            TxtConnectorPort.Text = s.ConnectorPort.ToString(CultureInfo.InvariantCulture);
            BtnCopyConnector.IsEnabled = s.ConnectorEnabled;
            var running = (_shell.Window as MainWindow)?.Connector?.IsRunning == true;
            var keys = Config.Data.Recipients.Count(r => r.Connector.Enabled && r.Connector.KeyHash.Length > 0);
            TxtConnectorStatus.Text = !s.ConnectorEnabled
                ? "Off. Agents can't connect."
                : (running ? $"Listening on http://127.0.0.1:{s.ConnectorPort}/mcp. " : $"Not listening on port {s.ConnectorPort}; see the log. ")
                  + $"{keys} agent(s) have a key. Only programs on this PC can reach it.";
            TxtApiToken.Text = $"Callers must send the header {ApiToken.HeaderName} with the contents of {ApiToken.PathFor(_shell.Engine.DataDir)}. Requests from web pages are refused.";

            SegThemeSystem.IsChecked = s.Theme == "system";
            SegThemeLight.IsChecked = s.Theme == "light";
            SegThemeDark.IsChecked = s.Theme == "dark";
            SwTooltips.IsChecked = s.ShowTooltips;
            SwTray.IsChecked = s.MinimizeToTray;
            SwUpdates.IsChecked = s.CheckForUpdates;
            TxtUpdateStatus.Text = $"This is {AppInfo.Version}. {_shell.UpdateStatus}";
            var startup = StartupRegistry.IsEnabled();
            SwStartup.IsChecked = startup == true;
            SwStartup.IsEnabled = startup is not null;
            TxtStartupDesc.Text = startup is null ? "The Windows startup list could not be read." : "Runs quietly in the tray when you sign in.";

            TxtApproval.Text = s.ApprovalNote;
            TxtOwnerName.Text = s.OwnerName;
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Saves one change. When it is refused (the shell shows why), the page goes back to the saved values.</summary>
    private void Save(Action<HubSettings> change, string? toast = null)
    {
        if (_loading) return;
        if (_shell.UpdateConfig(c => change(c.Settings)))
        {
            if (toast is not null) _shell.ShowToast(toast);
            _shell.RefreshNow();
        }
        Load();
    }

    // ----- Switches and choices -------------------------------------------------------------

    private void OnPopupClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.RadioButton { Tag: string mode }) Save(s => s.PopupMode = mode);
    }

    private void OnThemeClick(object sender, RoutedEventArgs e)
    {
        // Save() refreshes the window, which applies the new theme at once.
        if (sender is System.Windows.Controls.RadioButton { Tag: string theme }) Save(s => s.Theme = theme);
    }

    private void OnApiClick(object sender, RoutedEventArgs e)
    {
        bool on = SwApi.IsChecked == true;
        Save(s => s.ApiEnabled = on, on ? "Local API turned on" : "Local API turned off");
    }

    private void OnConnectorClick(object sender, RoutedEventArgs e)
    {
        bool on = SwConnector.IsChecked == true;
        Save(s => s.ConnectorEnabled = on, on ? "MCP connector turned on" : "MCP connector turned off");
    }

    /// <summary>The address agents on this PC use to reach the connector.</summary>
    public static string ConnectorAddress(HubSettings s) => $"http://127.0.0.1:{s.ConnectorPort}/mcp";

    private void OnCopyConnectorClick(object sender, RoutedEventArgs e) =>
        _shell.CopyToClipboard(ConnectorAddress(Config.Data.Settings), "Copied connector address");

    private void OnUpdatesClick(object sender, RoutedEventArgs e)
    {
        bool on = SwUpdates.IsChecked == true;
        Save(s => s.CheckForUpdates = on, on ? "Daily update check on" : "Daily update check off");
    }

    private void OnCheckUpdatesClick(object sender, RoutedEventArgs e) => _shell.CheckForUpdatesNow();

    private async void OnBackupClick(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.Now;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Back up Asterism",
            FileName = Backup.SuggestedFileName(now),
            DefaultExt = ".zip",
            Filter = "Asterism backup (*.zip)|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        bool keys = ChkBackupKeys.IsChecked == true;
        var dataDir = _shell.Engine.DataDir;
        SetBackupBusy(true, "Backing up…");
        try
        {
            var info = await Task.Run(() => Backup.Create(dataDir, dlg.FileName, keys, AppInfo.Version, now));
            _shell.Engine.LogLine("INFO", $"Backed up the settings to {dlg.FileName} ({info.Recipients} agent(s), {info.Groups} group(s), keys {(keys ? "included" : "left out")}).");
            SetBackupBusy(false, $"Saved {Path.GetFileName(dlg.FileName)}: {Count(info.Recipients, "agent")}, {Count(info.Groups, "group")}.");
            _shell.ShowToast("Backup saved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetBackupBusy(false, "");
            MessageBox.Show(Window.GetWindow(this), $"The backup wasn't saved: {ex.Message}", "Back up Asterism", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Restore Asterism from a backup",
            Filter = "Asterism backup (*.zip)|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        SetBackupBusy(true, "Checking the backup…");
        var info = await Task.Run(() => Backup.Inspect(dlg.FileName));
        SetBackupBusy(false, "");
        var owner = Window.GetWindow(this);
        if (info.Error is not null)
        {
            MessageBox.Show(owner, info.Error, "Restore Asterism", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var made = info.CreatedUtc is { } c ? c.ToLocalTime().ToString("MMM d, yyyy h:mm tt", CultureInfo.CurrentCulture) : "an unknown date";
        var unsaved = (_shell.Window as MainWindow)?.UnsavedRecipientName is { } n ? $"\n\nChanges to {n} are not saved and will be lost." : "";
        var question =
            $"Restore this backup?\n\nMade {made}{(info.AppVersion is { } v ? $" by Asterism {v}" : "")}\n" +
            $"{Count(info.Recipients, "agent")}, {Count(info.Groups, "group")}, {Count(info.Folders, "watched folder")}\n" +
            (info.IncludesKeys ? "Keys and sign-ins: included" : "Keys and sign-ins: not included (the ones on this PC are kept)") +
            "\n\nIts settings, agents and groups replace the ones in place. Notes already alerted on this PC aren't alerted again." +
            $"\n\nAsterism restarts to restore it. Your current setup is saved first in {Path.Combine(_shell.Engine.DataDir, Backup.BackupsFolder)}, so you can undo this.{unsaved}";
        if (MessageBox.Show(owner, question, "Restore Asterism", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        try
        {
            Backup.StageRestore(dlg.FileName, _shell.Engine.DataDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(owner, $"The backup couldn't be prepared: {ex.Message}", "Restore Asterism", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _shell.Engine.LogLine("INFO", $"Restoring the backup {dlg.FileName}; Asterism restarts to apply it.");
        (_shell.Window as MainWindow)?.RestartForRestore();
    }

    private void SetBackupBusy(bool busy, string status)
    {
        BtnBackup.IsEnabled = BtnRestore.IsEnabled = !busy;
        TxtBackupStatus.Text = status;
    }

    private static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    private void OnTooltipsClick(object sender, RoutedEventArgs e)
    {
        bool on = SwTooltips.IsChecked == true;
        Save(s => s.ShowTooltips = on);
    }

    private void OnTrayClick(object sender, RoutedEventArgs e)
    {
        bool on = SwTray.IsChecked == true;
        Save(s => s.MinimizeToTray = on);
    }

    private void OnStartupClick(object sender, RoutedEventArgs e)
    {
        bool on = SwStartup.IsChecked == true;
        var error = StartupRegistry.SetStartWithWindows(on);
        if (error is null)
        {
            _shell.Engine.LogLine("INFO", on ? "Start with Windows turned on." : "Start with Windows turned off.");
            _shell.ShowToast(on ? "Asterism will start with Windows" : "Asterism will not start with Windows");
        }
        else
        {
            _shell.Engine.LogLine("ERROR", error);
            _shell.ShowToast(error);
        }
        Load();
    }

    private void OnCopyApiClick(object sender, RoutedEventArgs e) =>
        _shell.CopyToClipboard($"http://127.0.0.1:{Config.Data.Settings.ApiPort}/api/docs", "Copied local API URL");

    // ----- Text fields ------------------------------------------------------------------------

    private void OnTextKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter) CommitText(sender);
    }

    private void OnTextCommit(object sender, KeyboardFocusChangedEventArgs e) => CommitText(sender);

    /// <summary>
    /// Saves a text field if it changed. A number that does not parse is saved as an invalid value,
    /// so ConfigStore.Validate (the one owner of the rules) refuses it with a clear message.
    /// </summary>
    private void CommitText(object sender)
    {
        if (_loading || _shell is null) return;
        var s = Config.Data.Settings;
        var text = ((System.Windows.Controls.TextBox)sender).Text.Trim();
        if (sender == TxtInbox && text != s.AgentMailInbox) { _inboxAutoDetected = false; Save(x => x.AgentMailInbox = text, "Sender inbox saved"); }
        else if (sender == TxtApproval && text != s.ApprovalNote) Save(x => x.ApprovalNote = text, "Approval note saved");
        else if (sender == TxtOwnerName && text != s.OwnerName) Save(x => x.OwnerName = text, "Name saved");
        else if (sender == TxtMailPerDay && text != LimitText(s.EmailLimitPerDay))
        {
            int v = ParseLimit(text);
            Save(x => x.EmailLimitPerDay = v, "Emails per day saved");
        }
        else if (sender == TxtMailPer5Min && text != LimitText(s.EmailLimitPer5Min))
        {
            int v = ParseLimit(text);
            Save(x => x.EmailLimitPer5Min = v, "Emails per 5 minutes saved");
        }
        else if (sender == TxtMailPerMonth && text != LimitText(s.EmailLimitPerMonth))
        {
            int v = ParseLimit(text);
            Save(x => x.EmailLimitPerMonth = v, "Emails per month saved");
        }
        else if (sender == TxtWakePerHour && text != LimitText(s.WakeLimitPerHour))
        {
            int v = ParseLimit(text);
            Save(x => x.WakeLimitPerHour = v, "Wakes per agent per hour saved");
        }
        else if (sender == TxtWakePerDay && text != LimitText(s.WakeLimitPerDay))
        {
            int v = ParseLimit(text);
            Save(x => x.WakeLimitPerDay = v, "Wakes per agent per day saved");
        }
        else if (sender == TxtTeamWakePerHour && text != LimitText(s.TeamWakeLimitPerHour))
        {
            int v = ParseLimit(text);
            Save(x => x.TeamWakeLimitPerHour = v, "Wakes for all agents per hour saved");
        }
        else if (sender == TxtLoopHops && text != LimitText(s.LoopHopLimit))
        {
            int v = ParseLimit(text);
            Save(x => x.LoopHopLimit = v, "Agent replies in a row saved");
        }
        else if (sender == TxtPoll && text != s.PollIntervalSec.ToString(CultureInfo.InvariantCulture))
        {
            int v = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
            Save(x => x.PollIntervalSec = v, "Poll interval saved");
        }
        else if (sender == TxtStable && text != s.StableSeconds.ToString(CultureInfo.InvariantCulture))
        {
            double v = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : -1;
            Save(x => x.StableSeconds = v, "File stability wait saved");
        }
        else if (sender == TxtPort && text != s.ApiPort.ToString(CultureInfo.InvariantCulture))
        {
            int v = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
            Save(x => x.ApiPort = v, "API port saved");
        }
        else if (sender == TxtConnectorPort && text != s.ConnectorPort.ToString(CultureInfo.InvariantCulture))
        {
            int v = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
            Save(x => x.ConnectorPort = v, "Connector port saved");
        }
    }

    /// <summary>An email limit as shown in its box: empty for 0 (no limit).</summary>
    private static string LimitText(int limit) => limit > 0 ? limit.ToString(CultureInfo.InvariantCulture) : "";

    /// <summary>Empty means no limit (0). Thousands separators are allowed; anything else that does not parse is saved
    /// as -1, so ConfigStore.Validate refuses it with a clear message.</summary>
    private static int ParseLimit(string text) =>
        text.Length == 0 ? 0
        : int.TryParse(text.Replace(",", "").Replace(" ", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1;

    // ----- Folders ----------------------------------------------------------------------------

    private void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        var picked = InputDialogs.BrowseFolder("Choose a folder to add to the global watched list");
        if (string.IsNullOrEmpty(picked)) return;
        var s = Config.Data.Settings;
        var norm = ConfigStore.NormalizeFolderPath(picked, s.FeedbackRoot);
        if (s.WatchFolders.Any(w => w.Path.Equals(norm, StringComparison.OrdinalIgnoreCase)))
        {
            _shell.ShowToast("That folder is already in the list.");
            return;
        }
        Save(x => x.WatchFolders.Add(new WatchFolderConfig
        {
            Name = Path.GetFileName(norm) is { Length: > 0 } n ? n : norm,
            Path = norm,
            DriveUrl = GoogleDriveResolver.ResolveFolderUrl(norm) ?? ""
        }), "Folder added. Choose which agents follow it on the Agents page.");
    }

    /// <summary>Opens the role menu for one global folder: each role with what it is for.</summary>
    private void OnFolderRoleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string path } button) return;
        var cfg = Config.Data;
        var current = FolderRoles.Resolve(cfg, path);
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var role in FolderRoles.All)
        {
            var item = new System.Windows.Controls.MenuItem
            {
                Header = FolderRoles.Label(role) + (role == current ? "  ✓" : ""),
                ToolTip = FolderRoles.Description(role)
            };
            item.Click += (_, _) => Save(x =>
            {
                var wf = x.WatchFolders.FirstOrDefault(w => w.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (wf is not null) wf.Role = role;
            }, $"Role set to {FolderRoles.Label(role)}");
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OnRemoveFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string path }) return;
        var followers = Config.Data.Recipients.Where(r => r.Folders.Any(f => f.Equals(path, StringComparison.OrdinalIgnoreCase))).Select(r => r.Name).ToList();
        var question = $"Remove '{path}' from the global watched folders?"
            + (followers.Count > 0 ? $"\n\n{string.Join(", ", followers)} will stop getting alerts from it." : "");
        if (System.Windows.MessageBox.Show(_shell.Window, question, "Remove Folder", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (_shell.UpdateConfig(c =>
        {
            c.Settings.WatchFolders.RemoveAll(w => w.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            foreach (var r in c.Recipients) r.Folders.RemoveAll(f => f.Equals(path, StringComparison.OrdinalIgnoreCase));
        }))
        {
            _shell.Engine.LogLine("INFO", $"Global watched folder removed: {path}");
            _shell.ShowToast("Folder removed");
            _shell.RefreshNow();
        }
        Load();
    }

    private void OnCopyDriveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && url.Length > 0) _shell.CopyToClipboard(url, "Copied Google Drive link");
    }

    // ----- AgentMail key ------------------------------------------------------------------------

    private async void OnSetKeyClick(object sender, RoutedEventArgs e)
    {
        var key = InputDialogs.AskSecret(
            _shell.Window,
            "Set AgentMail API Key",
            "Paste your AgentMail API key below.\nIt is stored encrypted for your Windows account in Asterism's .secrets folder, and is never shown or logged:");
        if (string.IsNullOrWhiteSpace(key)) return;
        key = key.Trim();

        var keyPath = Path.Combine(_shell.Engine.DataDir, ".secrets", "agentmail.json");
        try
        {
            AgentMailKey.SaveProtected(keyPath, key);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            _shell.ShowToast($"Could not save the API key: {ex.Message}");
            return;
        }
        _shell.Engine.LogLine("INFO", "AgentMail API key saved (encrypted) from Settings.");
        Save(s => s.AgentMailKeyFile = keyPath, "API key saved. Looking for the sender inbox…");

        var (inboxes, error) = await Task.Run(() => EmailPlugin.DiscoverInboxes(key));
        string? inbox = null;
        if (error is not null)
            _shell.ShowToast($"API key saved, but its inboxes could not be listed ({error}). Check the sender inbox.");
        else if (inboxes.Count == 1)
            inbox = inboxes[0];
        else if (inboxes.Count > 1)
            inbox = InputDialogs.AskChoice(_shell.Window, "Select Sender Inbox", "Choose which AgentMail inbox to send from:", inboxes, "Use Inbox");
        else
            _shell.ShowToast("API key saved, but it has no inboxes. Enter the sender inbox by hand.");

        if (!string.IsNullOrWhiteSpace(inbox))
        {
            _inboxAutoDetected = true;
            Save(s => s.AgentMailInbox = inbox, $"API key saved & sender inbox set: {inbox}");
        }
    }

    private void OnBrowseKeyClick(object sender, RoutedEventArgs e)
    {
        var picked = InputDialogs.BrowseFile("Select AgentMail key file", "JSON files (*.json)|*.json|All files (*.*)|*.*", TxtKeyFile.Text);
        if (!string.IsNullOrEmpty(picked)) Save(s => s.AgentMailKeyFile = picked, "Key file set");
    }
}
