using System.IO;
using System.Net.Http;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Asterism.Core;

namespace Asterism;

/// <summary>
/// Inline editor for one recipient. Edits go into a draft copy; "Save changes" writes it through ConfigStore.Update.
/// The enable switch, Duplicate and Delete act at once, like the same actions on the dashboard.
/// </summary>
public partial class RecipientsView : System.Windows.Controls.UserControl
{
    private sealed class MasterItemVm
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Provider { get; init; } = "";
        public string ProviderLabel { get; init; } = "";
        public bool Enabled { get; init; }
    }

    private IHubShell _shell = null!;
    private string? _selectedId;
    private RecipientConfig? _draft;
    private RecipientConfig? _base; // the saved recipient the draft started from
    private int _shownRevision = -1;
    private string _masterSignature = "";
    private bool _loading;
    private int _sessionLookup;
    private (string Kind, DateTime At, List<DiscoveredSession> List)? _sessionCache;
    private bool _qbExpanded;
    private bool _hbExpanded;
    private bool _connExpanded;
    private bool _platformExpanded;
    private readonly Dictionary<string, System.Windows.Controls.RadioButton> _platformCards = [];

    public RecipientsView()
    {
        InitializeComponent();
        PillLocal.DataContext = new { Kind = "session" };
        PillActive.DataContext = new { StatusKind = "ok" };
        BuildPlatformCards();
    }

    public void Init(IHubShell shell) => _shell = shell;

    private ConfigStore Config => _shell.Engine.Config;

    private bool IsDirty => _draft is not null && _base is not null && Json(_draft) != Json(_base);

    /// <summary>The recipient with unsaved edits, if any (asked before quitting).</summary>
    public string? UnsavedRecipientName => IsDirty ? _base!.Name : null;

    private static string Json(RecipientConfig r) => JsonSerializer.Serialize(r);

    private void BuildPlatformCards()
    {
        foreach (var p in Platforms.All)
        {
            var avatar = new PlatformAvatar { Provider = p.Name, Size = 28 };
            var text = new StackPanel { Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = p.Label, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var cap = new TextBlock { Text = p.SessionCapable ? "Session + Email" : McpPlatforms.For(p.Name) is not null ? "MCP + Email" : "Email only", FontSize = 10.5 };
            cap.SetResourceReference(TextBlock.ForegroundProperty, "Text3Brush");
            text.Children.Add(cap);
            // A Grid (not a StackPanel) so a long name gets the card's width and trims with an ellipsis.
            var content = new Grid();
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(text, 1);
            content.Children.Add(avatar);
            content.Children.Add(text);

            var card = new System.Windows.Controls.RadioButton
            {
                Style = (Style)FindResource("PlatformCard"),
                GroupName = "Platform",
                Tag = p.Name,
                Content = content
            };
            card.Click += OnPlatformClick;
            _platformCards[p.Name] = card;
            PlatformGrid.Children.Add(card);
        }
    }

    // ----- Refresh and selection ----------------------------------------------------------------

    public void Refresh()
    {
        if (_shell is null) return;
        var recipients = Config.Data.Recipients;

        var items = recipients.Select(r => new MasterItemVm
        {
            Id = r.Id,
            Name = r.Name,
            Provider = r.Provider,
            ProviderLabel = string.IsNullOrWhiteSpace(r.Provider) ? Platforms.ForDisplay(r.Provider).Name : r.Provider,
            Enabled = r.Enabled
        }).ToList();
        var signature = string.Join("|", items.Select(i => $"{i.Id}/{i.Name}/{i.Provider}/{i.Enabled}"));
        if (signature != _masterSignature)
        {
            _masterSignature = signature;
            _loading = true;
            MasterList.ItemsSource = items;
            _loading = false;
        }

        if (Config.Revision != _shownRevision)
        {
            _shownRevision = Config.Revision;
            var current = _selectedId is null ? null : recipients.FirstOrDefault(r => r.Id == _selectedId);
            if (current is null)
            {
                if (IsDirty) _shell.ShowToast($"{_base!.Name} was deleted, so its unsaved changes were dropped.");
                LoadRecipient(recipients.FirstOrDefault());
            }
            else if (!IsDirty)
            {
                LoadRecipient(current); // pick up changes made elsewhere
            }
            else if (_base!.Enabled != current.Enabled && Json(WithEnabled(_base, current.Enabled)) == Json(current))
            {
                // Only the enable switch changed elsewhere: follow it without touching the edits.
                _base.Enabled = current.Enabled;
                _draft!.Enabled = current.Enabled;
                ShowHeader();
            }
        }
        SelectInList(_selectedId);
        ShowStatus();
        RefreshTabs();
    }

    private static RecipientConfig WithEnabled(RecipientConfig r, bool enabled)
    {
        var copy = ConfigStore.CloneRecipient(r);
        copy.Enabled = enabled;
        return copy;
    }

    private void SelectInList(string? id)
    {
        _loading = true;
        MasterList.SelectedItem = (MasterList.ItemsSource as List<MasterItemVm>)?.FirstOrDefault(i => i.Id == id);
        _loading = false;
    }

    /// <summary>Opens a recipient in the editor, asking first about unsaved changes to the one open now.</summary>
    public void Select(string id)
    {
        Refresh();
        if (id == _selectedId) return;
        if (!ConfirmLeave()) { SelectInList(_selectedId); return; }
        LoadRecipient(Config.Data.Recipients.FirstOrDefault(r => r.Id == id));
        SelectInList(_selectedId);
        DetailScroll.ScrollToTop();
    }

    /// <summary>Asked before another page opens: saves, discards or keeps the unsaved changes.</summary>
    public bool CanLeave() => ConfirmLeave();

    /// <summary>True when it is fine to leave the current draft (saved, discarded or unchanged).</summary>
    private bool ConfirmLeave()
    {
        if (!IsDirty) return true;
        var answer = System.Windows.MessageBox.Show(_shell.Window, $"Save changes to {_base!.Name}?", "Unsaved changes",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Cancel) return false;
        if (answer == MessageBoxResult.Yes) return SaveDraft();
        return true;
    }

    private void OnMasterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MasterList.SelectedItem is not MasterItemVm item) return;
        Select(item.Id);
    }

    private void OnMasterRightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MasterItemVm item && sender is FrameworkElement fe)
        {
            _shell.ShowRecipientMenu(item.Id, fe, atMouse: true);
            e.Handled = true;
        }
    }

    private void OnChangePlatformClick(object sender, RoutedEventArgs e)
    {
        _platformExpanded = !_platformExpanded;
        AfterChange();
    }

    private void LoadRecipient(RecipientConfig? rec)
    {
        _platformExpanded = false;
        WakeResult.Visibility = Visibility.Collapsed;
        EmailResult.Visibility = Visibility.Collapsed;
        if (rec is null)
        {
            _selectedId = null;
            _draft = _base = null;
            Editor.Visibility = Visibility.Collapsed;
            EmptyCard.Visibility = Visibility.Visible;
            UpdateSaveBar();
            return;
        }
        if (rec.Id != _selectedId)
        {
            _qbExpanded = rec.QuietHours.Enabled || rec.Batching.Enabled;
            _hbExpanded = rec.Heartbeat.IsEnabled;
            _connExpanded = false;
        }
        _selectedId = rec.Id;
        _base = ConfigStore.CloneRecipient(rec);
        _draft = ConfigStore.CloneRecipient(rec);
        Editor.Visibility = Visibility.Visible;
        EmptyCard.Visibility = Visibility.Collapsed;
        FillForm();
        _tabSignature = "";
        RefreshTabs();
    }

    // ----- Tabs: Summary, Delivery, Folders, Schedules, Safety & Access ------------------------------------

    private string _tab = "summary";
    private string _tabSignature = "";

    private void OnAgentTabChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.RadioButton { Tag: string tab } || SummaryHost is null) return;
        _tab = tab;
        ApplyTab();
        _tabSignature = "";
        RefreshTabs();
    }

    /// <summary>Opens one of the agent's tabs (the Summary's Edit links use this).</summary>
    public void ShowTab(string tab)
    {
        var rb = tab switch { "delivery" => TabDelivery, "folders" => TabFolders, "schedules" => TabSchedules, "safety" => TabSafety, _ => TabSummary };
        if (rb.IsChecked == true) { _tab = tab; ApplyTab(); } else rb.IsChecked = true;
        DetailScroll.ScrollToTop();
    }

    private void ApplyTab()
    {
        SummaryHost.Visibility = _tab == "summary" ? Visibility.Visible : Visibility.Collapsed;
        DeliveryTab.Visibility = _tab == "delivery" ? Visibility.Visible : Visibility.Collapsed;
        FoldersTab.Visibility = _tab == "folders" ? Visibility.Visible : Visibility.Collapsed;
        SchedulesHost.Visibility = _tab == "schedules" ? Visibility.Visible : Visibility.Collapsed;
        SafetyTab.Visibility = _tab == "safety" ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Rebuilds the Summary and Schedules tabs from the saved settings when something they show changed.</summary>
    private void RefreshTabs()
    {
        if (_shell is null || _selectedId is null) return;
        var rec = Config.Data.Recipients.FirstOrDefault(r => r.Id == _selectedId);
        if (rec is null) return;
        ApplyTab();
        if (_tab is not ("summary" or "schedules")) return;
        var schedules = _shell.Engine.Schedules.All();
        var sig = $"{_tab}|{Config.Revision}|{System.Text.Json.JsonSerializer.Serialize(schedules)}|{_shell.Engine.LastConnected(rec.Name)}|{Math.Floor(TimeHelper.UnixNow() / 60)}";
        if (sig == _tabSignature) return;
        _tabSignature = sig;
        if (_tab == "summary")
        {
            var top = IsDirty ? Kit.Text("The summary shows the saved settings. Save or discard your changes to see them here.", 12, "AmberBrush", wrap: true).Margin(0, 0, 0, 10) : null;
            var body = Summaries.Agent(_shell, rec, ShowTab);
            SummaryHost.Content = top is null ? body : Kit.Col(top, body);
        }
        else SchedulesHost.Content = AgentSchedules(rec, schedules);
    }

    private UIElement AgentSchedules(RecipientConfig rec, List<ScheduleConfig> all)
    {
        var cfg = Config.Data;
        var mine = all.Where(s => (!s.TargetIsGroup && ScheduleTargets.Name(cfg, s).Equals(rec.Name, StringComparison.OrdinalIgnoreCase))
                                  || (s.TargetIsGroup && ScheduleTargets.Group(cfg, s)?.HasMember(rec.Name) == true)).OrderBy(s => s.State == "ended").ThenBy(s => s.NextRun).ToList();
        var list = new StackPanel();
        foreach (var s in mine)
        {
            var edit = Kit.Btn("Edit", () => _shell.EditSchedule(s));
            list.Children.Add(Kit.Split(Summaries.ScheduleLine(cfg, s, rec.Name), edit).Margin(0, 0, 0, 4));
        }
        if (mine.Count == 0) list.Children.Add(Kit.Text($"No scheduled wakes for {rec.Name}.", 12, "Text3Brush"));
        list.Children.Add(Kit.Row(
            Kit.Btn("+ Schedule Wake", () => _shell.NewSchedule(rec.Name, false), "BtnSmPrimary"),
            Kit.Btn("Open Schedules page", () => _shell.Navigate("schedules"), "BtnSmGhost")).Margin(0, 10, 0, 0));
        int count = mine.Count(s => !s.TargetIsGroup && s.State != "ended");
        return Kit.Card(Kit.Col(
            Kit.Section("Scheduled wakes"),
            Kit.Desc($"Timed wakes for {rec.Name}, including group wakes it gets as a member. {count} of {cfg.Settings.ScheduleMaxPerTarget} of its own in use. Run, pause and approve them on the Schedules page.").Margin(0, 2, 0, 10),
            list));
    }

    private void OnHeaderTestClick(object sender, RoutedEventArgs e)
    {
        if (_selectedId is not null) _shell.SendTestAlert(_selectedId);
    }

    private void OnScheduleWakeClick(object sender, RoutedEventArgs e)
    {
        if (_base is not null) _shell.NewSchedule(_base.Name, false);
    }

    // ----- Form <-> draft -----------------------------------------------------------------------

    private void FillForm()
    {
        if (_draft is null) return;
        var r = _draft;
        _loading = true;
        try
        {
            TxtName.Text = r.Name;
            TxtAliases.Text = string.Join(", ", r.DisplayNames);

            var preset = Platforms.Preset(r.Provider);
            var card = preset ?? Platforms.Other;
            foreach (var (name, rb) in _platformCards) rb.IsChecked = name == card.Name;
            TxtCustomProvider.Text = preset is null ? r.Provider : "";

            FillExtraFolders();
            FillGroupFolders();

            SwWake.IsChecked = r.Delivery.SessionWake.Enabled;
            TxtWakeTarget.Text = r.Delivery.SessionWake.Target;
            TxtWakeNote.Text = r.Delivery.SessionWake.Note;
            _ = ShowSessionNameAsync();
            ChkBackup.IsChecked = r.Delivery.SessionWake.BackupEmailOnFailure;

            var m = r.Delivery.McpTask;
            SwMcp.IsChecked = m.Enabled;
            TxtMcpUrl.Text = m.ServerUrl;
            TxtMcpTool.Text = m.Tool;
            TxtMcpField.Text = m.MessageField;
            TxtMcpTemplate.Text = m.MessageTemplate;
            TxtMcpKinds.Text = string.Join(Environment.NewLine, m.KindsByFolder.Select(kv => $"{kv.Key} = {kv.Value}"));
            TxtMcpArgs.Text = string.Join(Environment.NewLine, m.ExtraArgs.Select(kv => $"{kv.Key} = {kv.Value}"));
            ChkMcpBackup.IsChecked = m.BackupEmailOnFailure;
            ChkMcpNotify.IsChecked = m.NotifyOwner;
            SwConnectorAccess.IsChecked = r.Connector.Enabled;
            ChkConnectorFull.IsChecked = r.Connector.FullControl;
            UpdateConnectorText();
            UpdateMcpPill();
            UpdateMcpConv();
            McpToolList.Children.Clear();
            McpToolList.Visibility = Visibility.Collapsed;
            TxtMcpToolDesc.Visibility = Visibility.Collapsed;
            McpResult.Visibility = Visibility.Collapsed;

            SwEmail.IsChecked = r.Delivery.Email.Enabled;
            TxtEmail.Text = r.Delivery.Email.Address;
            ChkSummary.IsChecked = r.Delivery.Email.IncludeSummary;

            ChkQuiet.IsChecked = r.QuietHours.Enabled;
            TxtQhStart.Text = r.QuietHours.Start;
            TxtQhEnd.Text = r.QuietHours.End;
            ChkBatch.IsChecked = r.Batching.Enabled;
            TxtBatchMin.Text = r.Batching.Minutes.ToString(CultureInfo.InvariantCulture);

            ChkHb.IsChecked = r.Heartbeat.IsEnabled;
            TxtHbPath.Text = r.Heartbeat.Path;
            TxtHbStale.Text = r.Heartbeat.StaleSeconds.ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _loading = false;
        }
        AfterChange();
    }

    private void FillExtraFolders()
    {
        if (_draft is null) return;
        var extras = _draft.ExtraFolders;
        ExtraList.ItemsSource = extras.Select((path, i) => new FolderVm
        {
            Path = path,
            DriveUrl = GoogleDriveResolver.ResolveFolderUrl(path) ?? "",
            IsPrimary = i == 0,
            IsFirst = i == 0,
            IsLast = i == extras.Count - 1,
            Index = i
        }).ToList();
        TxtNoExtra.Visibility = extras.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// The groups this recipient is in and the folders they add, labelled "via Group", so anyone can see why it got an
    /// alert. Group membership is edited on the Groups page and saved there, so this shows the saved recipient.
    /// </summary>
    private void FillGroupFolders()
    {
        if (_base is null || _draft is null) return;
        var cfg = Config.Data;
        var root = cfg.Settings.FeedbackRoot;
        var groups = GroupRouting.GroupsOf(cfg, _base.Name).ToList();
        TxtGroups.Text = groups.Count == 0
            ? "Groups: none. A group shares its folders with all its members."
            : "Groups: " + string.Join(", ", groups.Select(g => g.IsPaused(_base.Name) ? $"{g.Name} (paused here)" : g.Name)) + ".";
        var saved = cfg.Recipients.FirstOrDefault(r => r.Id == _base.Id) ?? _base;
        var viaGroups = GroupRouting.EffectiveFolders(cfg, saved).Where(f => f.Groups.Any()).ToList();
        string? GroupsFor(string path)
        {
            var norm = ConfigStore.NormalizeFolderPath(path, root);
            var hit = viaGroups.FirstOrDefault(f => f.Path.Equals(norm, StringComparison.OrdinalIgnoreCase));
            return hit is null ? null : string.Join(", ", hit.Groups);
        }

        // A global folder is ticked when its alerts reach the recipient, whether it follows the folder itself or through a group.
        var globals = cfg.Settings.WatchFolders.Select(w =>
        {
            bool own = _draft.Folders.Any(f => f.Equals(w.Path, StringComparison.OrdinalIgnoreCase));
            var groupNames = GroupsFor(w.Path);
            return new FolderVm
            {
                Path = w.Path,
                DriveUrl = w.DriveUrl,
                IsChecked = own || groupNames is not null,
                CanToggle = own || groupNames is null,
                Via = groupNames is null ? "" : "via " + groupNames,
                Tooltip = groupNames is null ? w.Path
                    : own ? $"{w.Path}\nFollowed here and through the group {groupNames}. Unticking leaves the group's alerts on."
                    : $"{w.Path}\nAlerts come through the group {groupNames}. Change it on the Groups page."
            };
        }).ToList();
        GlobalList.ItemsSource = globals;
        TxtNoGlobal.Visibility = globals.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Group folders that aren't global folders are listed under the groups line.
        var shown = globals.Select(g => ConfigStore.NormalizeFolderPath(g.Path, root)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fromGroups = viaGroups.Where(f => !shown.Contains(f.Path)).Select(f => new
        {
            f.Path,
            Via = "via " + string.Join(", ", f.Groups) + (f.IsOwn ? " · also own" : "")
        }).ToList();
        if (fromGroups.Count > 0) TxtGroups.Text += " Other folders from groups:";
        GroupFolderList.ItemsSource = fromGroups;
        GroupFolderList.Visibility = fromGroups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnOpenGroupsClick(object sender, RoutedEventArgs e) => _shell.Navigate("groups");

    /// <summary>Copies the text fields and check boxes into the draft.</summary>
    private void ReadForm()
    {
        if (_draft is null || _loading) return;
        var r = _draft;
        r.Name = TxtName.Text.Trim(); // checked on save; the id keeps history attached
        r.DisplayNames = TxtAliases.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        var checkedCard = _platformCards.FirstOrDefault(kv => kv.Value.IsChecked == true).Key ?? Platforms.Other.Name;
        var custom = TxtCustomProvider.Text.Trim();
        r.Provider = checkedCard == Platforms.Other.Name && custom.Length > 0 ? custom : checkedCard;
        r.Delivery.SessionWake.Kind = Platforms.KindFor(r.Provider);

        r.Delivery.SessionWake.Enabled = SwWake.IsChecked == true;
        r.Delivery.SessionWake.Target = TxtWakeTarget.Text.Trim();
        r.Delivery.SessionWake.Note = TxtWakeNote.Text.Trim();
        r.Delivery.SessionWake.BackupEmailOnFailure = ChkBackup.IsChecked == true;

        var m = r.Delivery.McpTask;
        m.Enabled = SwMcp.IsChecked == true;
        m.ServerUrl = TxtMcpUrl.Text.Trim();
        m.Tool = TxtMcpTool.Text.Trim();
        m.MessageField = TxtMcpField.Text.Trim();
        m.MessageTemplate = TxtMcpTemplate.Text.Replace("\r\n", "\n");
        m.KindsByFolder = PairLines(TxtMcpKinds.Text, StringComparer.OrdinalIgnoreCase);
        m.ExtraArgs = PairLines(TxtMcpArgs.Text, StringComparer.Ordinal);
        m.BackupEmailOnFailure = ChkMcpBackup.IsChecked == true;
        m.NotifyOwner = ChkMcpNotify.IsChecked == true;
        r.Connector.Enabled = SwConnectorAccess.IsChecked == true;
        r.Connector.FullControl = ChkConnectorFull.IsChecked == true;
        UpdateConnectorText();
        UpdateMcpPill();
        UpdateMcpConv();

        r.Delivery.Email.Enabled = SwEmail.IsChecked == true;
        r.Delivery.Email.Address = TxtEmail.Text.Trim();
        r.Delivery.Email.IncludeSummary = ChkSummary.IsChecked == true;

        r.QuietHours.Enabled = ChkQuiet.IsChecked == true;
        r.QuietHours.Start = TxtQhStart.Text.Trim();
        r.QuietHours.End = TxtQhEnd.Text.Trim();
        r.Batching.Enabled = ChkBatch.IsChecked == true;
        // A number that does not parse is kept as an invalid value, so ConfigStore.Validate refuses the save with a clear message.
        r.Batching.Minutes = int.TryParse(TxtBatchMin.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bm) ? bm : 0;

        r.Heartbeat.Enabled = ChkHb.IsChecked == true;
        r.Heartbeat.Path = TxtHbPath.Text.Trim();
        r.Heartbeat.StaleSeconds = int.TryParse(TxtHbStale.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var hs) ? hs : 0;
    }

    private void OnFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        if (ReferenceEquals(sender, TxtWakeTarget)) _ = ShowSessionNameAsync();
        ReadForm();
        AfterChange();
    }

    /// <summary>The connector card's key line and what this agent may do.</summary>
    private void UpdateConnectorText()
    {
        if (_draft is null) return;
        var c = _draft.Connector;
        var s = Config.Data.Settings;
        var address = SettingsView.ConnectorAddress(s);
        TxtConnectorKey.Text = c.KeyHash.Length == 0
            ? "No key yet. Create a key, give it to the agent with the address below, then turn this on and save."
            : $"Key ending …{c.KeyHint}. Address: {address}" + (s.ConnectorEnabled ? "" : " (the connector is off in Settings)");
        BtnConnectorKey.Content = c.KeyHash.Length == 0 ? "Create Key…" : "New Key…";
        BtnConnectorRevoke.IsEnabled = c.KeyHash.Length > 0;
        TxtConnectorAbout.Text = c.FullControl
            ? "With full control the agent can do anything the local API can, including changing the wake limits and other agents. It can't change connector keys or access."
            : "Without full control the agent can read and post notes in its folders, post to any agent or group, and change its own folders, quiet hours, batching and on/off switch.";
    }

    private void OnConnectorKeyClick(object sender, RoutedEventArgs e)
    {
        if (_draft is null) return;
        if (_draft.Connector.KeyHash.Length > 0 && System.Windows.MessageBox.Show(_shell.Window,
                $"Make a new key for {_draft.Name}? The old key stops working once you save.", "New key",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var (key, hash, hint) = ConnectorKeys.Create();
        _draft.Connector.KeyHash = hash;
        _draft.Connector.KeyHint = hint;
        _draft.Connector.Enabled = true;
        SwConnectorAccess.IsChecked = true;
        UpdateConnectorText();
        AfterChange();
        var address = SettingsView.ConnectorAddress(Config.Data.Settings);
        System.Windows.Clipboard.SetText(key);
        InputDialogs.AskText(_shell.Window, $"Connector key for {_draft.Name}",
            $"This key is shown only now, and it is already copied. Give it to {_draft.Name} with the address\n{address}\n\n" +
            "The agent sends it as 'Authorization: Bearer <key>'. If its app can only take an address, use the address followed by /<key>.\n\n" +
            "Click Save changes to turn the key on.", key);
    }

    private void OnConnectorRevokeClick(object sender, RoutedEventArgs e)
    {
        if (_draft is null) return;
        _draft.Connector.KeyHash = "";
        _draft.Connector.KeyHint = "";
        _draft.Connector.Enabled = false;
        SwConnectorAccess.IsChecked = false;
        UpdateConnectorText();
        AfterChange();
    }

    private void OnFieldClick(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender == ChkHb && ChkHb.IsChecked == true && TxtHbPath.Text.Trim().Length == 0)
            TxtHbPath.Text = ConfigStore.DefaultHeartbeatPath(TxtName.Text.Trim(), Config.Data.Settings.HeartbeatsRoot);
        ReadForm();
        AfterChange();
    }

    private void OnPlatformClick(object sender, RoutedEventArgs e)
    {
        if (_loading || _draft is null || sender is not System.Windows.Controls.RadioButton { Tag: string name }) return;
        if (name != Platforms.Other.Name) TxtCustomProvider.Text = "";
        _platformExpanded = name == Platforms.Other.Name; // stay open while a custom name is typed
        ReadForm();
        var builtIn = McpPlatforms.For(_draft.Provider);
        if (builtIn is not null)
            _shell.ShowToast($"{_draft.Name}: alerts can go straight to {builtIn.Label}. Sign in on the MCP Task card; email stays on until the test works.");
        if (!Platforms.SupportsSession(_draft.Provider))
        {
            // Email-only platform: the session wake no longer applies and email becomes the delivery method.
            _draft.Delivery.SessionWake.Enabled = false;
            _draft.Delivery.Email.Enabled = true;
            _loading = true;
            SwWake.IsChecked = false;
            SwEmail.IsChecked = true;
            _loading = false;
            if (builtIn is null)
                _shell.ShowToast($"{_draft.Name}: {Platforms.ForDisplay(_draft.Provider).Label} is email-only, so email delivery is turned on");
        }
        AfterChange();
    }

    /// <summary>Updates everything that depends on the draft: header, visibility, warnings, summaries and the save bar.</summary>
    private void AfterChange()
    {
        if (_draft is null) return;
        var r = _draft;
        bool session = Platforms.SupportsSession(r.Provider);
        SessionCard.Visibility = session ? Visibility.Visible : Visibility.Collapsed;
        McpCard.Visibility = session ? Visibility.Collapsed : Visibility.Visible;
        CustomPanel.Visibility = Platforms.Preset(r.Provider) is { } p && p != Platforms.Other ? Visibility.Collapsed : Visibility.Visible;
        TxtEmailWarn.Visibility = r.Delivery.Email.Enabled && r.Delivery.Email.Address.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        TxtQbSummary.Text = (r.QuietHours.Enabled, r.Batching.Enabled) switch
        {
            (false, false) => "Off",
            (true, false) => $"Quiet {r.QuietHours.Start}–{r.QuietHours.End}",
            (false, true) => $"Batch every {r.Batching.Minutes} min",
            _ => $"Quiet {r.QuietHours.Start}–{r.QuietHours.End} · Batch every {r.Batching.Minutes} min"
        };
        QbBody.Visibility = _qbExpanded ? Visibility.Visible : Visibility.Collapsed;
        TxtQbChevron.Text = _qbExpanded ? "▾" : "▸";
        HbBody.Visibility = _hbExpanded ? Visibility.Visible : Visibility.Collapsed;
        ConnBody.Visibility = _connExpanded ? Visibility.Visible : Visibility.Collapsed;
        TxtConnChevron.Text = _connExpanded ? "▾" : "▸";
        TxtConnSummary.Text = !r.Connector.Enabled || r.Connector.KeyHash.Length == 0
            ? "Off"
            : $"On · key …{r.Connector.KeyHint} · {(r.Connector.FullControl ? "full control" : "notes and own settings")}";
        bool wakeOn = r.Delivery.SessionWake.Enabled, mcpOn = SwMcp.IsChecked == true, emailOn = r.Delivery.Email.Enabled;
        WakeBody.Visibility = wakeOn ? Visibility.Visible : Visibility.Collapsed;
        TxtWakeOff.Visibility = wakeOn ? Visibility.Collapsed : Visibility.Visible;
        McpBody.Visibility = mcpOn ? Visibility.Visible : Visibility.Collapsed;
        TxtMcpOff.Visibility = mcpOn ? Visibility.Collapsed : Visibility.Visible;
        EmailBody.Visibility = emailOn ? Visibility.Visible : Visibility.Collapsed;
        TxtEmailOff.Visibility = emailOn ? Visibility.Collapsed : Visibility.Visible;
        TxtHbChevron.Text = _hbExpanded ? "▾" : "▸";

        ShowHeader();
        ShowStatus();
        UpdateSaveBar();
    }

    private void ShowHeader()
    {
        if (_draft is null) return;
        var r = _draft;
        HeaderAvatar.Provider = r.Provider;
        TxtHeaderName.Text = r.Name.Length > 0 ? r.Name : "(no name)";
        bool session = Platforms.SupportsSession(r.Provider);
        var providerText = string.IsNullOrWhiteSpace(r.Provider) ? Platforms.ForDisplay(r.Provider).Name : r.Provider;
        TxtHeaderSub.Text = $"{providerText} · {(session ? "Session wake and email" : McpPlatforms.For(r.Provider) is not null ? "MCP task and email" : "Email only")}";
        PlatformPicker.Visibility = _platformExpanded ? Visibility.Visible : Visibility.Collapsed;
        BtnChangePlatform.Content = _platformExpanded ? "Done" : "Change…";
        _loading = true;
        SwEnabled.IsChecked = r.Enabled;
        _loading = false;
        TxtEnabledWord.Text = r.Enabled ? "Enabled" : "Disabled";
        PillActive.Visibility = r.Enabled ? Visibility.Visible : Visibility.Collapsed;
        BadgeDisabled.Visibility = r.Enabled ? Visibility.Collapsed : Visibility.Visible;
        if (r.Enabled)
        {
            HeaderCard.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            HeaderCard.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        }
        else
        {
            HeaderCard.SetResourceReference(Border.BackgroundProperty, "DisabledBgBrush");
            HeaderCard.SetResourceReference(Border.BorderBrushProperty, "DisabledLineBrush");
        }
    }

    /// <summary>Live status from the engine for the saved recipient: attention reasons, queue and heartbeat.</summary>
    private void ShowStatus()
    {
        if (_base is null) return;
        var row = _shell.Snapshot.Agents.FirstOrDefault(a => a.Name.Equals(_base.Name, StringComparison.OrdinalIgnoreCase));
        var parts = new List<string>();
        if (row is not null && row.Enabled && row.AttentionReason.Length > 0) parts.Add($"⚠ Needs attention: {row.AttentionReason}");
        if (row is not null && row.PendingCount > 0) parts.Add($"{row.PendingCount} alert{(row.PendingCount == 1 ? "" : "s")} queued");
        TxtAttention.Text = string.Join(" · ", parts);
        TxtAttention.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var hb = _draft?.Heartbeat;
        TxtHbSummary.Text = hb is null || hb.Enabled != true
            ? "Off"
            : row is null || _base.Heartbeat.Enabled != true
                ? $"On · stale after {hb.StaleSeconds}s"
                : $"On · {(row.HeartbeatState == "alive" ? "alive" : row.HeartbeatDetail)}";
    }

    private void UpdateSaveBar()
    {
        bool dirty = IsDirty;
        SaveBar.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
        if (dirty) TxtUnsaved.Text = $"Unsaved changes to {_base!.Name}";
    }

    private void OnQuietHeaderClick(object sender, MouseButtonEventArgs e)
    {
        _qbExpanded = !_qbExpanded;
        AfterChange();
    }

    private void OnConnectorHeaderClick(object sender, MouseButtonEventArgs e)
    {
        _connExpanded = !_connExpanded;
        AfterChange();
    }

    private void OnHeartbeatHeaderClick(object sender, MouseButtonEventArgs e)
    {
        _hbExpanded = !_hbExpanded;
        AfterChange();
    }

    // ----- Save / discard -----------------------------------------------------------------------

    private void OnSaveClick(object sender, RoutedEventArgs e) => SaveDraft();

    private void OnDiscardClick(object sender, RoutedEventArgs e)
    {
        LoadRecipient(Config.Data.Recipients.FirstOrDefault(r => r.Id == _selectedId));
        _shell.ShowToast("Changes discarded");
    }

    /// <summary>Saves the draft. Returns false (and keeps the draft) when the save is refused or cancelled.</summary>
    private bool SaveDraft()
    {
        if (_draft is null || _base is null) return true;
        ReadForm();
        var draft = ConfigStore.CloneRecipient(_draft);
        var id = draft.Id;

        string? problem = null;
        if (!ConfigStore.IsValidRecipientName(draft.Name, out var reason)) problem = reason;
        else if (Config.Data.Recipients.Any(r => r.Id != id && r.Name.Equals(draft.Name, StringComparison.OrdinalIgnoreCase)))
            problem = $"An agent named '{draft.Name}' already exists.";
        if (problem is not null)
        {
            System.Windows.MessageBox.Show(_shell.Window, problem, "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var current = Config.Data.Recipients.FirstOrDefault(r => r.Id == id);
        if (current is null)
        {
            System.Windows.MessageBox.Show(_shell.Window, $"{_base.Name} was deleted elsewhere, so these changes cannot be saved.", "Not saved",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (Json(current) != Json(_base))
        {
            var answer = System.Windows.MessageBox.Show(_shell.Window,
                $"{_base.Name} was changed elsewhere (the dashboard, the local API or a hand edit) since you started editing.\n\n" +
                "Yes: save your version over it.\nNo: keep editing (Discard shows the latest saved version).",
                "Changed elsewhere", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return false;
        }

        var oldName = _base.Name;
        var res = Config.Update(c =>
        {
            int i = c.Recipients.FindIndex(r => r.Id == id);
            if (i >= 0) c.Recipients[i] = draft;
        });
        if (!res.Ok)
        {
            System.Windows.MessageBox.Show(_shell.Window, res.Error, "Not saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!oldName.Equals(draft.Name, StringComparison.Ordinal))
            _shell.Engine.SyncRecipientNames(); // carries history, queue and rate limits to the new name
        _shell.Engine.LogLine("INFO", $"Agent '{draft.Name}' saved.");
        _shell.ShowToast($"Saved {draft.Name}");
        LoadRecipient(Config.Data.Recipients.FirstOrDefault(r => r.Id == id));
        _shownRevision = Config.Revision;
        _shell.RefreshNow();
        return true;
    }

    // ----- Actions that apply at once -------------------------------------------------------------

    private void OnEnabledClick(object sender, RoutedEventArgs e)
    {
        if (_loading || _selectedId is null) return;
        _shell.ToggleRecipientEnabled(_selectedId); // Refresh() then carries the new state into the draft
        Refresh();
    }

    private void OnDuplicateClick(object sender, RoutedEventArgs e)
    {
        if (_selectedId is not null && ConfirmLeave()) _shell.DuplicateRecipient(_selectedId);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_selectedId is not null) _shell.DeleteRecipient(_selectedId);
    }

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        if (ConfirmLeave()) _shell.AddRecipient();
    }

    // ----- Folders --------------------------------------------------------------------------------

    private void OnGlobalFolderClick(object sender, RoutedEventArgs e)
    {
        if (_draft is null || sender is not System.Windows.Controls.CheckBox { Tag: string path } cb) return;
        _draft.Folders.RemoveAll(f => f.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (cb.IsChecked == true) _draft.Folders.Add(path);
        AfterChange();
        FillGroupFolders(); // a folder a group still sends stays ticked, marked via the group
    }

    private void OnAddExtraClick(object sender, RoutedEventArgs e)
    {
        if (_draft is null) return;
        var picked = InputDialogs.BrowseFolder($"Choose an extra folder to watch for {_draft.Name} only");
        if (string.IsNullOrEmpty(picked)) return;
        var norm = ConfigStore.NormalizeFolderPath(picked, Config.Data.Settings.FeedbackRoot);
        if (_draft.ExtraFolders.Any(f => f.Equals(norm, StringComparison.OrdinalIgnoreCase)))
        {
            _shell.ShowToast("That folder is already in the list.");
            return;
        }
        _draft.ExtraFolders.Add(norm);
        FillExtraFolders();
        AfterChange();
        _shell.ShowToast("Added extra watched folder");
    }

    private void MoveExtra(object sender, int delta)
    {
        if (_draft is null || sender is not FrameworkElement { Tag: int i }) return;
        int j = i + delta;
        var list = _draft.ExtraFolders;
        if (i < 0 || j < 0 || i >= list.Count || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        FillExtraFolders();
        AfterChange();
        if (i == 0 || j == 0) _shell.ShowToast($"Primary alert folder is now {list[0]}");
    }

    private void OnMoveUpClick(object sender, RoutedEventArgs e) => MoveExtra(sender, -1);
    private void OnMoveDownClick(object sender, RoutedEventArgs e) => MoveExtra(sender, 1);

    private void OnRemoveExtraClick(object sender, RoutedEventArgs e)
    {
        if (_draft is null || sender is not FrameworkElement { Tag: int i } || i < 0 || i >= _draft.ExtraFolders.Count) return;
        _draft.ExtraFolders.RemoveAt(i);
        FillExtraFolders();
        AfterChange();
    }

    private void OnCopyDriveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && url.Length > 0) _shell.CopyToClipboard(url, "Copied Google Drive link");
    }

    // ----- Session target -------------------------------------------------------------------------

    /// <summary>
    /// Shows the session's current name and state above its ID, looked up among this PC's sessions (cached for a
    /// minute), so the ID box isn't the only way to tell which session an agent wakes.
    /// </summary>
    private async Task ShowSessionNameAsync()
    {
        int mine = ++_sessionLookup;
        var target = TxtWakeTarget.Text.Trim();
        var kind = _draft is null ? "" : Platforms.KindFor(_draft.Provider);
        var platform = _draft is null ? "" : Platforms.ForDisplay(_draft.Provider).Label;
        if (target.Length == 0 || !AsterismEngine.ProviderSupportsSession(_draft?.Provider))
        {
            TxtWakeSession.Visibility = Visibility.Collapsed;
            return;
        }
        await Task.Delay(250); // typing: look up once it pauses
        if (mine != _sessionLookup) return;
        List<DiscoveredSession> list;
        if (_sessionCache is { } c && c.Kind == kind && DateTime.UtcNow - c.At < TimeSpan.FromMinutes(1)) list = c.List;
        else
        {
            try { list = await Task.Run(() => SessionDiscovery.Discover(kind, 60)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { list = []; }
            _sessionCache = (kind, DateTime.UtcNow, list);
        }
        if (mine != _sessionLookup) return;
        var hit = list.FirstOrDefault(s => s.Id.Equals(target, StringComparison.OrdinalIgnoreCase))
                  ?? list.FirstOrDefault(s => s.Name.Equals(target, StringComparison.OrdinalIgnoreCase));
        TxtWakeSession.Inlines.Clear();
        if (hit is not null)
        {
            TxtWakeSession.Inlines.Add(new System.Windows.Documents.Run(hit.Name) { FontWeight = FontWeights.SemiBold });
            var state = new System.Windows.Documents.Run("  ·  " + (hit.IsRunning ? hit.Status : "not running, last active " + hit.LastActiveDisplay));
            state.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, hit.IsRunning ? "GreenBrush" : "Text3Brush");
            TxtWakeSession.Inlines.Add(state);
            TxtWakeSession.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        }
        else if (File.Exists(target))
        {
            TxtWakeSession.Inlines.Add(new System.Windows.Documents.Run("A session file: " + Path.GetFileName(target)));
            TxtWakeSession.SetResourceReference(TextBlock.ForegroundProperty, "Text2Brush");
        }
        else
        {
            TxtWakeSession.Inlines.Add(new System.Windows.Documents.Run($"Not found among this PC's recent {platform} sessions. Use Select session… to pick one."));
            TxtWakeSession.SetResourceReference(TextBlock.ForegroundProperty, "AmberBrush");
        }
        TxtWakeSession.Visibility = Visibility.Visible;
    }

    private async void OnPickSessionClick(object sender, RoutedEventArgs e)
    {
        if (_draft is null) return;
        var kind = Platforms.KindFor(_draft.Provider);
        var label = Platforms.ForDisplay(_draft.Provider).Label;
        var picked = await _shell.PickSessionAsync(kind, label, _shell.Engine.PinnedCodexTargets());
        if (picked is null || _draft is null) return;
        TxtWakeTarget.Text = picked.Id;
        TxtWakeNote.Text = picked.Name; // always describes the session now selected
        _shell.ShowToast($"Selected session '{picked.Name}'");
    }

    private void OnBrowseTargetClick(object sender, RoutedEventArgs e)
    {
        var picked = InputDialogs.BrowseFile("Select session target file", "JSON files (*.json)|*.json|All files (*.*)|*.*", TxtWakeTarget.Text);
        if (!string.IsNullOrEmpty(picked)) TxtWakeTarget.Text = picked;
    }

    private void OnBrowseHeartbeatClick(object sender, RoutedEventArgs e)
    {
        var picked = InputDialogs.BrowseFile("Select heartbeat file", "All files (*.*)|*.*", TxtHbPath.Text);
        if (!string.IsNullOrEmpty(picked)) TxtHbPath.Text = picked;
    }

    // ----- Tests --------------------------------------------------------------------------------

    /// <summary>A copy of the draft for a test, under the saved name so its result is recorded for this recipient.</summary>
    private RecipientConfig? TestTarget()
    {
        if (_draft is null || _base is null) return null;
        ReadForm();
        var target = ConfigStore.CloneRecipient(_draft);
        target.Name = _base.Name;
        return target;
    }

    private async void OnTestWakeClick(object sender, RoutedEventArgs e)
    {
        var target = TestTarget();
        if (target is null) return;
        ShowResult(WakeResult, TxtWakeResult, true, "Sending test wake…");
        BtnTestWake.IsEnabled = false;
        try
        {
            var res = await Task.Run(() => _shell.Engine.TestWake(target));
            ShowResult(WakeResult, TxtWakeResult, res.Ok, $"{(res.Ok ? "✓" : "✕")} {res.Status}: {res.Detail}");
        }
        finally
        {
            BtnTestWake.IsEnabled = true;
            _shell.RefreshNow();
        }
    }

    private async void OnTestEmailClick(object sender, RoutedEventArgs e)
    {
        var target = TestTarget();
        if (target is null) return;
        if (target.Delivery.Email.Address.Length == 0)
        {
            ShowResult(EmailResult, TxtEmailResult, false, "✕ Enter an email address above before sending a test email.");
            return;
        }
        ShowResult(EmailResult, TxtEmailResult, true, "Sending test email…");
        BtnTestEmail.IsEnabled = false;
        try
        {
            var res = await Task.Run(() => _shell.Engine.TestEmail(target));
            ShowResult(EmailResult, TxtEmailResult, res.Ok, $"{(res.Ok ? "✓" : "✕")} {res.Status}: {res.Detail}");
        }
        finally
        {
            BtnTestEmail.IsEnabled = true;
            _shell.RefreshNow();
        }
    }

    // ----- MCP task -----------------------------------------------------------------------------

    /// <summary>"name = value" lines into a dictionary; lines without "=" are ignored, the first "=" splits.</summary>
    private static Dictionary<string, string> PairLines(string text, StringComparer comparer)
    {
        var d = new Dictionary<string, string>(comparer);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var k = line[..eq].Trim();
            if (k.Length > 0) d[k] = line[(eq + 1)..].Trim();
        }
        return d;
    }

    private void UpdateMcpPill()
    {
        var url = McpUrl();
        bool signedIn = url.Length > 0 && _shell.Engine.McpPlugin.SignedIn(url);
        if (_mcpBusy) return;
        // The badge names the action a click takes: "Sign out" while signed in, "Sign in" while signed out.
        TxtMcpPill.Text = url.Length == 0 ? "No server" : signedIn ? "Sign out" : "Sign in";
        PillMcp.ToolTip = url.Length == 0 ? "Enter the MCP server address first."
            : signedIn ? "Signed in. Click to sign out (Asterism forgets the saved sign-in)."
            : "Signed out. Click to sign in: the server's own sign-in page opens in your browser, and Asterism keeps the sign-in encrypted for your Windows account.";
    }

    /// <summary>The MCP server in use: the platform's built-in one, else the address typed in.</summary>
    private string McpUrl() => McpPlatforms.For(_draft?.Provider)?.ServerUrl ?? TxtMcpUrl.Text.Trim();

    /// <summary>
    /// For a platform whose MCP server is built in, hides the server, tool and field settings (only the sign-in is
    /// left), and shows the conversation choice when its tool has one.
    /// </summary>
    private void UpdateMcpConv()
    {
        var builtIn = McpPlatforms.For(_draft?.Provider);
        var custom = builtIn is null ? Visibility.Visible : Visibility.Collapsed;
        LblMcpUrl.Visibility = custom;
        TxtMcpUrl.Visibility = custom;
        McpToolGrid.Visibility = custom;
        McpArgsPanel.Visibility = custom;
        McpCustomPanel.Visibility = custom;
        TxtMcpAbout.Visibility = custom; // wording, kinds and tool fields: built in for such a platform
        if (builtIn is not null)
        {
            McpToolList.Visibility = Visibility.Collapsed;
            TxtMcpToolDesc.Visibility = Visibility.Collapsed;
        }
        TxtMcpBuiltIn.Visibility = builtIn is null ? Visibility.Collapsed : Visibility.Visible;
        ChkMcpNotify.Visibility = builtIn?.NotifyText is null ? Visibility.Collapsed : Visibility.Visible;
        if (builtIn is not null) TxtMcpNotify.Text = $"Have {builtIn.Label} text me (iMessage) each time an Asterism alert arrives";
        TxtMcpBuiltIn.Text = builtIn is null ? "" : $"Alerts go straight to {builtIn.Label}. Click Sign in above to sign in with the {builtIn.Label} account (it then reads Sign out); Asterism keeps the sign-in encrypted.";
    }

    private bool McpUrlUsable(out string url)
    {
        url = McpUrl();
        if (ConfigStore.McpServerUrlOk(url, out var why)) return true;
        ShowResult(McpResult, TxtMcpResult, false, $"✕ {why}");
        return false;
    }

    private bool _mcpBusy;

    /// <summary>The sign-in pill is the button: it signs in when signed out and signs out when signed in.</summary>
    private void OnMcpPillClick(object sender, MouseButtonEventArgs e)
    {
        if (!_mcpBusy) OnMcpSignInClick(sender, e);
    }

    private async void OnMcpSignInClick(object sender, RoutedEventArgs e)
    {
        var current = McpUrl();
        if (current.Length > 0 && _shell.Engine.McpPlugin.SignedIn(current))
        {
            OnMcpSignOutClick(sender, e);
            return;
        }
        if (!McpUrlUsable(out var url)) return;
        ShowResult(McpResult, TxtMcpResult, true, "Opening the server's sign-in page in your browser… finish signing in there (up to five minutes).");
        _mcpBusy = true;
        TxtMcpPill.Text = "Signing in…";
        try
        {
            await Task.Run(() => _shell.Engine.McpSignInAsync(url, OpenBrowser, CancellationToken.None));
            UpdateMcpPill();
            if (McpPlatforms.For(_draft?.Provider) is not null)
                ShowResult(McpResult, TxtMcpResult, true, "✓ Signed in. Use Test MCP Task to check it works.");
            else
                await LoadToolsAsync(url, afterSignIn: true);
            return;
        }
        catch (Exception ex) when (ex is McpException or HttpRequestException or IOException or System.Net.Sockets.SocketException)
        {
            ShowResult(McpResult, TxtMcpResult, false, $"✕ Sign-in failed: {ex.Message}");
        }
        finally
        {
            _mcpBusy = false;
            UpdateMcpPill();
        }
    }

    private static void OpenBrowser(string url) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });

    private void OnMcpSignOutClick(object sender, RoutedEventArgs e)
    {
        var url = McpUrl();
        if (url.Length == 0) return;
        _shell.Engine.McpSignOut(url);
        UpdateMcpPill();
        ShowResult(McpResult, TxtMcpResult, true, "Signed out. Asterism no longer holds a sign-in for this server.");
    }

    private async void OnMcpToolsClick(object sender, RoutedEventArgs e)
    {
        if (!McpUrlUsable(out var url)) return;
        await LoadToolsAsync(url, afterSignIn: false);
    }

    private async Task LoadToolsAsync(string url, bool afterSignIn)
    {
        BtnMcpTools.IsEnabled = false;
        ShowResult(McpResult, TxtMcpResult, true, "Asking the server for its tools…");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var tools = await Task.Run(() => _shell.Engine.McpListToolsAsync(url, cts.Token));
            McpToolList.Children.Clear();
            foreach (var t in tools.Where(t => t.Name.Length > 0).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
            {
                var b = new Button { Content = t.Name, Style = (Style)FindResource("BtnSmGhost"), Margin = new Thickness(0, 0, 6, 6), ToolTip = t.Description.Length > 0 ? t.Description : null };
                b.Click += (_, _) => PickTool(t);
                McpToolList.Children.Add(b);
            }
            McpToolList.Visibility = tools.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var lead = afterSignIn ? "✓ Signed in. " : "✓ ";
            ShowResult(McpResult, TxtMcpResult, true, tools.Count == 0 ? lead + "The server lists no tools." : $"{lead}{tools.Count} tool(s). Pick the one that hands the agent a task; point at a name to read its description. Then Test MCP Task.");
        }
        catch (Exception ex) when (ex is McpException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            ShowResult(McpResult, TxtMcpResult, false, $"{(afterSignIn ? "Signed in, but " : "✕ ")}could not list tools: {(ex is OperationCanceledException ? "the server did not answer in time" : ex.Message)}");
        }
        finally
        {
            BtnMcpTools.IsEnabled = true;
            UpdateMcpPill();
        }
    }

    private void PickTool(McpToolInfo t)
    {
        TxtMcpTool.Text = t.Name;
        // The likeliest text field: the only one, else the only required one, else a common name.
        var field = t.StringFields.Count == 1 ? t.StringFields[0]
            : t.StringFields.Intersect(t.Required).Count() == 1 ? t.StringFields.Intersect(t.Required).First()
            : t.StringFields.FirstOrDefault(f => f is "message" or "task" or "prompt" or "text" or "content" or "instructions");
        if (field is not null) TxtMcpField.Text = field;
        TxtMcpToolDesc.Text = $"{t.Name}: {(t.Description.Length > 0 ? t.Description : "(no description)")}" +
                              (t.StringFields.Count > 0 ? $"  Text fields: {string.Join(", ", t.StringFields)}." : "");
        TxtMcpToolDesc.Visibility = Visibility.Visible;
    }

    private void OnMcpResetTemplateClick(object sender, RoutedEventArgs e) => TxtMcpTemplate.Text = McpAlertText.DefaultTemplate;

    private void OnMcpPreviewClick(object sender, RoutedEventArgs e)
    {
        var target = TestTarget();
        if (target is null) return;
        ShowResult(McpResult, TxtMcpResult, true, _shell.Engine.PreviewMcp(target));
    }

    private async void OnTestMcpClick(object sender, RoutedEventArgs e)
    {
        var target = TestTarget();
        if (target is null) return;
        var eff = McpPlatforms.Effective(target);
        if (ConfigStore.McpTaskProblem(new McpTaskConfig
            {
                Enabled = true, ServerUrl = eff.ServerUrl, Tool = eff.Tool, MessageField = eff.MessageField, MessageTemplate = eff.MessageTemplate
            }) is { } problem)
        {
            ShowResult(McpResult, TxtMcpResult, false, $"✕ {problem}");
            return;
        }
        ShowResult(McpResult, TxtMcpResult, true, "Sending test task…");
        BtnTestMcp.IsEnabled = false;
        try
        {
            var res = await Task.Run(() => _shell.Engine.TestMcp(target));
            ShowResult(McpResult, TxtMcpResult, res.Ok, $"{(res.Ok ? "✓" : "✕")} {res.Status}: {res.Detail}");
        }
        finally
        {
            BtnTestMcp.IsEnabled = true;
            _shell.RefreshNow();
        }
    }

    private void ShowResult(Border box, TextBlock text, bool ok, string message)
    {
        box.Style = (Style)FindResource(ok ? "ResultOk" : "ResultErr");
        text.Text = message;
        box.Visibility = Visibility.Visible;
    }
}
