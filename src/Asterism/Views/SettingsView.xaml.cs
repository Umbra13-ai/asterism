using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Asterism.Core;

namespace Asterism;

/// <summary>Settings, in five sections. Every change is saved as soon as it is made (text fields when they lose focus or on Enter).</summary>
public partial class SettingsView : System.Windows.Controls.UserControl
{
    private IHubShell _shell = null!;
    private int _shownRevision = -1;
    private bool _loading;
    private bool _inboxAutoDetected;
    /// <summary>The section shown, kept while the app runs.</summary>
    private static string _section = "general";

    public SettingsView()
    {
        InitializeComponent();
        ApplySection(_section);
    }

    public void Init(IHubShell shell) => _shell = shell;

    /// <summary>Shows one section: general, alerts, email, integrations or advanced.</summary>
    public void ShowSection(string section)
    {
        var nav = section switch
        {
            "alerts" => NavAlerts,
            "email" => NavEmail,
            "integrations" => NavIntegrations,
            "advanced" => NavAdvanced,
            _ => NavGeneral
        };
        if (nav.IsChecked == true) ApplySection(section);
        else nav.IsChecked = true;
    }

    private void OnSectionChecked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.RadioButton { Tag: string tag } && SecGeneral is not null) ApplySection(tag);
    }

    private void ApplySection(string section)
    {
        _section = section;
        SecGeneral.Visibility = section == "general" ? Visibility.Visible : Visibility.Collapsed;
        SecAlerts.Visibility = section == "alerts" ? Visibility.Visible : Visibility.Collapsed;
        SecEmail.Visibility = section == "email" ? Visibility.Visible : Visibility.Collapsed;
        SecIntegrations.Visibility = section == "integrations" ? Visibility.Visible : Visibility.Collapsed;
        SecAdvanced.Visibility = section == "advanced" ? Visibility.Visible : Visibility.Collapsed;
        SettingsScroll.ScrollToTop();
    }

    private ConfigStore Config => _shell.Engine.Config;

    public void Refresh()
    {
        if (_shell is null) return;
        // Reload when the settings changed (here, by the API or by hand), but never under a field being typed in.
        if (Config.Revision == _shownRevision || IsKeyboardFocusWithin && Keyboard.FocusedElement is System.Windows.Controls.TextBox) return;
        Load();
    }

    /// <summary>The Your inbox card: on or off, its folder, how long questions wait, notifications and quiet hours.</summary>
    private void BuildOwnerInbox(HubSettings s)
    {
        var oi = s.OwnerInbox;
        var cfg = Config.Data;
        var col = new StackPanel();
        col.Children.Add(Kit.Split(Kit.Text("Your inbox", 14, bold: true),
            Kit.Switch(oi.Enabled, on => Save(x => x.OwnerInbox.Enabled = on, on ? "Your inbox is on" : "Your inbox is off"))));
        col.Children.Add(Kit.Desc("Agents leave their questions for you in one folder. Each waits for the time below, in case you answer it in the agent's own chat first " +
            "(the agent then takes it back), and then shows in the inbox panel, where you answer it. Your answer goes straight back to the agent, marked as yours.").Margin(0, 4, 0, 10));

        var folder = AsterismEngine.OwnerInboxFolder(cfg);
        col.Children.Add(Kit.Label("Folder"));
        col.Children.Add(Kit.Mono(folder ?? "Set the Hub folder first (Folders, above).", 12, folder is null ? "AmberBrush" : "TextBrush"));
        col.Children.Add(Kit.Row(
            Kit.Btn("Choose...", () =>
            {
                var picked = InputDialogs.BrowseFolder("Choose your inbox folder: agents put their questions for you here", folder ?? "");
                if (!string.IsNullOrEmpty(picked)) Save(x => x.OwnerInbox.Folder = picked, "Inbox folder saved");
            }),
            oi.Folder.Length > 0 ? Kit.Btn("Use the default", () => Save(x => x.OwnerInbox.Folder = "", "Your inbox uses a folder named for you in the agents' home folders"), "BtnSmGhost") : new TextBlock(),
            Kit.Btn("Open the panel", _shell.ShowOwnerInbox, "BtnSmGhost")).Margin(0, 6, 0, 12));

        var hold = new TextBox { Text = oi.HoldMinutes.ToString(CultureInfo.InvariantCulture), Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        void SaveHold()
        {
            if (int.TryParse(hold.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) && m is >= 0 and <= 1440)
            {
                if (m != Config.Data.Settings.OwnerInbox.HoldMinutes) Save(x => x.OwnerInbox.HoldMinutes = m, $"Questions wait {m} min before your inbox shows them");
            }
            else { _shell.ShowToast("Enter 0 to 1440 minutes."); hold.Text = Config.Data.Settings.OwnerInbox.HoldMinutes.ToString(CultureInfo.InvariantCulture); }
        }
        hold.LostKeyboardFocus += (_, _) => SaveHold();
        hold.KeyDown += (_, e) => { if (e.Key == Key.Enter) SaveHold(); };
        col.Children.Add(Kit.Label("Wait before showing a question (minutes)"));
        col.Children.Add(hold);
        var overrides = cfg.Recipients.Where(r => r.OwnerHoldMinutes is not null).Select(r => $"{r.Name} {r.OwnerHoldMinutes} min").ToList();
        col.Children.Add(Kit.Desc("Every agent uses this unless its own page sets another time" + (overrides.Count > 0 ? $" (now: {string.Join(", ", overrides)})." : ".") +
            " 0 shows questions at once.").Margin(0, 4, 0, 12));

        col.Children.Add(Kit.Label("Notifications"));
        col.Children.Add(Kit.Row(
            Kit.Seg("Every new item", "ownerNotify", oi.Notify == "new", () => Save(x => x.OwnerInbox.Notify = "new", "A notification for every new item")),
            Kit.Seg("Urgent only", "ownerNotify", oi.Notify == "urgent", () => Save(x => x.OwnerInbox.Notify = "urgent", "Notifications for urgent items only")),
            Kit.Seg("Off", "ownerNotify", oi.Notify == "off", () => Save(x => x.OwnerInbox.Notify = "off", "No notifications; items still appear in the panel"))));
        col.Children.Add(Kit.Desc("Shown when an item appears in the panel. The tray icon gets a yellow dot while anything waits for you.").Margin(0, 4, 0, 12));

        var qh = oi.QuietHours;
        var start = new TextBox { Text = qh.Start, Width = 70 };
        var end = new TextBox { Text = qh.End, Width = 70 };
        void SaveQuiet(bool on)
        {
            var a = start.Text.Trim();
            var b = end.Text.Trim();
            if (!TimeHelper.TryParseClockTime(a, out _) || !TimeHelper.TryParseClockTime(b, out _)) { _shell.ShowToast("Use 24-hour times like 23:00 and 07:00."); return; }
            var cur = Config.Data.Settings.OwnerInbox.QuietHours;
            if (cur.Enabled == on && cur.Start == a && cur.End == b) return;
            Save(x => { x.OwnerInbox.QuietHours.Enabled = on; x.OwnerInbox.QuietHours.Start = a; x.OwnerInbox.QuietHours.End = b; },
                on ? $"No inbox notifications {a} to {b}" : "Inbox notifications at any hour");
        }
        var quietSwitch = Kit.Switch(qh.Enabled, on => SaveQuiet(on));
        start.LostKeyboardFocus += (_, _) => SaveQuiet(quietSwitch.IsChecked == true);
        end.LostKeyboardFocus += (_, _) => SaveQuiet(quietSwitch.IsChecked == true);
        col.Children.Add(Kit.Row(quietSwitch, Kit.Text("Quiet hours, from", 12.5).Margin(8, 0, 6, 0), start, Kit.Text("to", 12.5).Margin(6, 0, 6, 0), end, Kit.Text("Eastern", 12, "Text2Brush").Margin(6, 0, 0, 0)));
        col.Children.Add(Kit.Desc("No notifications in these hours; items still wait in the panel.").Margin(0, 4, 0, 0));
        OwnerInboxHost.Content = col;
    }

    private void Load()
    {
        _loading = true;
        try
        {
            _shownRevision = Config.Revision;
            var s = Config.Data.Settings;
            BuildOwnerInbox(s);
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var path = Config.FilePath.StartsWith(local, StringComparison.OrdinalIgnoreCase)
                ? "%LOCALAPPDATA%" + Config.FilePath[local.Length..]
                : Config.FilePath;
            TxtSub.Text = Config.LoadError is null
                ? $"Saved automatically to {path}"
                : $"subscribers.json has a problem and cannot be changed here until it is fixed: {Config.LoadError}";
            TxtSub.SetResourceReference(TextBlock.ForegroundProperty, Config.LoadError is null ? "Text2Brush" : "RedBrush");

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
            TxtSchedMin.Text = s.ScheduleMinMinutes.ToString(CultureInfo.InvariantCulture);
            TxtSchedMax.Text = s.ScheduleMaxPerTarget.ToString(CultureInfo.InvariantCulture);
            ChkSchedOk.IsChecked = s.ScheduleAgentsNeedOk;
            ChkSchedOkFull.IsChecked = s.ScheduleFullControlNeedOk;
            TxtPoll.Text = s.PollIntervalSec.ToString(CultureInfo.InvariantCulture);
            TxtStable.Text = s.StableSeconds.ToString(CultureInfo.InvariantCulture);
            SegOff.IsChecked = s.PopupMode == "off";
            SegFailures.IsChecked = s.PopupMode == "failures";
            SegAll.IsChecked = s.PopupMode == "all";

            SwApi.IsChecked = s.ApiEnabled;
            TxtApiTitle.Text = $"Let programs on this PC connect (127.0.0.1:{s.ApiPort})";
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

            SwWakeLimits.IsChecked = s.WakeGuardsEnabled;
            TxtWakeLimitsState.Text = s.WakeGuardsEnabled
                ? "On. Alerts over a limit wait, and long agent-to-agent reply chains are held for you. The sidebar has the same switch."
                : "Off: every alert goes out, with no limits and no loop holds. Turn it back on when the busy brainstorm is over.";
            TxtWakeLimitsState.SetResourceReference(TextBlock.ForegroundProperty, s.WakeGuardsEnabled ? "Text2Brush" : "AmberBrush");
            TxtDataDir.Text = _shell.Engine.DataDir;
            TxtDataDir.ToolTip = _shell.Engine.DataDir;

            TxtApproval.Text = s.ApprovalNote;
            TxtOwnerName.Text = s.OwnerName;
            ShowFolders(s);
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Saves one change. When it is refused (the shell shows why), the page goes back to the saved values.</summary>
    private void OnSchedOkClick(object sender, RoutedEventArgs e)
    {
        bool on = ChkSchedOk.IsChecked == true;
        Save(x => x.ScheduleAgentsNeedOk = on, on ? "Limited agents' schedules wait for your OK" : "Limited agents' schedules start at once");
    }

    private void ShowFolders(HubSettings s)
    {
        TxtHubPath.Text = s.FeedbackRoot.Length > 0 ? s.FeedbackRoot : "Not set. Choose the folder that holds your shared folders.";
        var parent = GuidedSetup.MailboxesParent(Config.Data);
        TxtMailboxesPath.Text = s.MailboxesRoot.Length > 0 ? s.MailboxesRoot
            : parent is not null ? parent + "  (default: the hub folder's Mailboxes folder)"
            : "Not set. Choose a folder, or set the hub folder first.";
        BtnMailboxesDefault.Visibility = s.MailboxesRoot.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnHubBrowseClick(object sender, RoutedEventArgs e)
    {
        var picked = InputDialogs.BrowseFolder("Choose the hub folder: the folder that holds Asterism's shared folders", Config.Data.Settings.FeedbackRoot);
        if (string.IsNullOrEmpty(picked)) return;
        Save(x => x.FeedbackRoot = picked, "Hub folder saved");
        ShowFolders(Config.Data.Settings);
    }

    private void OnMailboxesBrowseClick(object sender, RoutedEventArgs e)
    {
        var picked = InputDialogs.BrowseFolder("Choose the folder that holds the agents' home folders", GuidedSetup.MailboxesParent(Config.Data) ?? "");
        if (string.IsNullOrEmpty(picked)) return;
        Save(x => x.MailboxesRoot = picked, "Agents' home folder location saved");
        ShowFolders(Config.Data.Settings);
    }

    private void OnMailboxesDefaultClick(object sender, RoutedEventArgs e)
    {
        Save(x => x.MailboxesRoot = "", "Agents' home folders go in the hub folder's Mailboxes folder");
        ShowFolders(Config.Data.Settings);
    }

    private void OnSchedOkFullClick(object sender, RoutedEventArgs e)
    {
        bool on = ChkSchedOkFull.IsChecked == true;
        Save(x => x.ScheduleFullControlNeedOk = on, on ? "Full-control agents' schedules wait for your OK" : "Full-control agents' schedules start at once");
    }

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
            _shell.Engine.LogLine("INFO", $"Backed up the settings to {dlg.FileName} ({info.Recipients} agent(s), {info.Groups} group(s), {info.Schedules} scheduled wake(s), keys {(keys ? "included" : "left out")}).");
            SetBackupBusy(false, $"Saved {Path.GetFileName(dlg.FileName)}: {Count(info.Recipients, "agent")}, {Count(info.Groups, "group")}, {Count(info.Schedules, "scheduled wake")}.");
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
            $"{Count(info.Recipients, "agent")}, {Count(info.Groups, "group")}, {Count(info.Folders, "watched folder")}, {Count(info.Schedules, "scheduled wake")}\n" +
            (info.IncludesKeys ? "Keys and sign-ins: included" : "Keys and sign-ins: not included (the ones on this PC are kept)") +
            "\n\nIts settings, agents and groups (and its scheduled wakes, if it has any) replace the ones in place. Notes already alerted on this PC aren't alerted again." +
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

    private void OnWakeLimitsClick(object sender, RoutedEventArgs e)
    {
        _shell.SetWakeLimits(SwWakeLimits.IsChecked == true);
        Load();
    }

    private void OnOpenDataClick(object sender, RoutedEventArgs e)
    {
        var dir = _shell.Engine.DataDir;
        if (Directory.Exists(dir)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private void OnOpenLogClick(object sender, RoutedEventArgs e) => _shell.OpenLog();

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
        else if (sender == TxtSchedMin && text != s.ScheduleMinMinutes.ToString(CultureInfo.InvariantCulture))
        {
            int v = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1;
            Save(x => x.ScheduleMinMinutes = v, "Shortest gap between scheduled runs saved");
        }
        else if (sender == TxtSchedMax && text != s.ScheduleMaxPerTarget.ToString(CultureInfo.InvariantCulture))
        {
            int v = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1;
            Save(x => x.ScheduleMaxPerTarget = v, "Schedules per agent or group saved");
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
