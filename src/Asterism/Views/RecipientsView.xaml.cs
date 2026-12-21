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
            _qbExpanded = rec.QuietHours.Enabled || rec.Batching.Enabled || rec.OwnerHoldMinutes is not null;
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
        var schedules = _shell.Schedules;
        var sig = $"{_tab}|{Config.Revision}|{schedules.Revision}|{_shell.Engine.LastConnected(rec.Name)}|{Math.Floor(TimeHelper.UnixNow() / 60)}";
        if (sig == _tabSignature) return;
        _tabSignature = sig;
        if (_tab == "summary")
        {
            var top = IsDirty ? Kit.Text("The summary shows the saved settings. Save or discard your changes to see them here.", 12, "AmberBrush", wrap: true).Margin(0, 0, 0, 10) : null;
            var body = Summaries.Agent(_shell, rec, ShowTab);
            SummaryHost.Content = top is null ? body : Kit.Col(top, body);
        }
        else SchedulesHost.Content = AgentSchedules(rec, schedules.Items);
    }

    private UIElement AgentSchedules(RecipientConfig rec, IReadOnlyList<ScheduleConfig> all)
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

    private void OnWelcomeNoteClick(object sender, RoutedEventArgs e)
    {
        if (_selectedId is null) return;
        if (IsDirty)
        {
            _shell.ShowToast("Save or discard your changes first, so the note describes what is saved.");
            return;
        }
        _shell.SendWelcomeNote(_selectedId);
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
            TxtAliases.Text = string.Join(", ", r.OtherNames());

            var preset = Platforms.Preset(r.Provider);
            var card = preset ?? Platforms.Other;
            foreach (var (name, rb) in _platformCards) rb.IsChecked = name == card.Name;
            TxtCustomProvider.Text = preset is null ? r.Provider : "";

            FillFolders();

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
            TxtOwnerHold.Text = r.OwnerHoldMinutes?.ToString(CultureInfo.InvariantCulture) ?? "";
            TxtOwnerHoldDesc.Text = $"Blank uses the time in Settings, Your inbox ({_shell.Engine.Config.Data.Settings.OwnerInbox.HoldMinutes} min). " +
                "Shorter for an agent whose chat you rarely open, longer for one you work in. 0 shows its questions at once.";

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

    /// <summary>
    /// The Folders tab: the agent's home folder first, then the groups it is in (joining a group is how it follows the
    /// group's folders), then any other folders it follows on its own.
    /// </summary>
    private void FillFolders()
    {
        if (_base is null || _draft is null) return;
        HomeFolderHost.Content = HomeFolderCard();
        GroupsHost.Content = GroupsCard();
        OtherFoldersHost.Content = OtherFoldersCard();
    }

    private static Border FolderRow(UIElement left, UIElement? right) =>
        new Border { Child = Kit.Split(left, right), Margin = new Thickness(0, 0, 0, 6) }.Styled("FolderItem");

    private UIElement FolderText(string path)
    {
        var name = Kit.Text(Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : path, 13, bold: true);
        var full = Kit.Mono(path, 11, "Text3Brush", wrap: false);
        var col = Kit.Col(name, full);
        col.ToolTip = path;
        return col;
    }

    private Button? CopyDriveButton(string path) =>
        GoogleDriveResolver.ResolveFolderUrl(path) is { Length: > 0 } url
            ? Kit.Btn("Copy Drive link", () => _shell.CopyToClipboard(url, "Copied Google Drive link"), tip: url)
            : null;

    private static void OpenInExplorer(string path)
    {
        if (Directory.Exists(path)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    private Border HomeFolderCard()
    {
        var r = _draft!;
        var cfg = Config.Data;
        var col = Kit.Col(Kit.Section("Home folder").Margin(0, 0, 0, 4),
            Kit.Desc($"Where notes sent straight to {(r.Name.Length > 0 ? r.Name : "this agent")} land: messages from other agents, the local API and MCP.").Margin(0, 0, 0, 10));
        if (r.ExtraFolders.Count > 0)
        {
            var home = r.ExtraFolders[0];
            var buttons = Kit.Row();
            if (CopyDriveButton(home) is { } copy) buttons.Children.Add(copy);
            buttons.Children.Add(Kit.Btn("Open", () => OpenInExplorer(home), tip: "Open the folder in File Explorer"));
            buttons.Children.Add(Kit.Btn("Change…", ChooseHomeFolder));
            buttons.Children.Add(Kit.Btn("Remove", RemoveHomeFolder, "BtnSmGhost", "Stop using this folder as the home folder (the folder itself is kept)"));
            var row = FolderRow(FolderText(home), buttons);
            row.SetResourceReference(Border.BackgroundProperty, "AccentBgBrush");
            row.SetResourceReference(Border.BorderBrushProperty, "AccentLineBrush");
            if (!Directory.Exists(home)) col.Children.Add(Kit.Text("This folder doesn't exist right now.", 12, "AmberBrush").Margin(0, 0, 0, 6));
            col.Children.Add(row);
        }
        else
        {
            col.Children.Add(Kit.Text("No home folder yet, so notes sent straight to this agent have nowhere to land.", 12.5, "AmberBrush", wrap: true).Margin(0, 0, 0, 8));
            var suggested = GuidedSetup.SuggestedHomeFolder(cfg, _base!.Name);
            var buttons = Kit.Row();
            if (suggested is not null) buttons.Children.Add(Kit.Btn("Make a home folder", () => MakeHomeFolder(suggested), "BtnSmPrimary", suggested));
            buttons.Children.Add(Kit.Btn("Use an existing folder…", ChooseHomeFolder));
            col.Children.Add(buttons);
            col.Children.Add(suggested is not null
                ? Kit.Mono("Makes " + suggested, 11, "Text3Brush").Margin(0, 6, 0, 0)
                : Kit.Text("To make one, set the hub folder in Settings → General → Folders first.", 12, "Text3Brush", wrap: true).Margin(0, 6, 0, 0));
        }
        return new Border { Child = col }.Styled("EditorCard");
    }

    private void MakeHomeFolder(string path)
    {
        if (_draft is null) return;
        if (Directory.Exists(path))
        {
            var use = System.Windows.MessageBox.Show(Window.GetWindow(this), $"The folder {path} already exists.\n\nUse it as {_draft.Name}'s home folder? Anything already in it stays.",
                "Home folder", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (use != MessageBoxResult.Yes) return;
        }
        else
        {
            try { Directory.CreateDirectory(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _shell.ShowToast($"Couldn't make {path}: {ex.Message}");
                return;
            }
        }
        SetHomeFolder(path, replace: false);
    }

    private void ChooseHomeFolder()
    {
        if (_draft is null) return;
        var start = _draft.ExtraFolders.FirstOrDefault() ?? GuidedSetup.MailboxesParent(Config.Data) ?? "";
        var picked = InputDialogs.BrowseFolder($"Choose {_draft.Name}'s home folder", start);
        if (!string.IsNullOrEmpty(picked)) SetHomeFolder(picked, replace: true);
    }

    /// <summary>
    /// Makes the folder the agent's home folder (first in its own folders), replacing the current one or going in
    /// front of the others. Saved with Save changes.
    /// </summary>
    private void SetHomeFolder(string path, bool replace)
    {
        if (_draft is null) return;
        var norm = ConfigStore.NormalizeFolderPath(path, Config.Data.Settings.FeedbackRoot);
        var list = _draft.ExtraFolders;
        if (replace && list.Count > 0) list.RemoveAt(0);
        list.RemoveAll(f => f.Equals(norm, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, norm);
        FillFolders();
        AfterChange();
    }

    private void RemoveHomeFolder()
    {
        if (_draft is null || _draft.ExtraFolders.Count == 0) return;
        _draft.ExtraFolders.RemoveAt(0);
        if (_draft.ExtraFolders.Count > 0) _shell.ShowToast($"{_draft.ExtraFolders[0]} is now the home folder");
        FillFolders();
        AfterChange();
    }

    private Border GroupsCard()
    {
        var cfg = Config.Data;
        var name = _base!.Name;
        var col = Kit.Col(Kit.Split(Kit.Section("Groups"), Kit.Btn("Open Folders & Groups", () => _shell.Navigate("groups"), "BtnSmGhost")).Margin(0, 0, 0, 4),
            Kit.Desc("A group shares its folders with every member: joining one is how an agent follows them. Ticking or clearing a group applies at once.").Margin(0, 0, 0, 10));
        if (cfg.Groups.Count == 0)
            col.Children.Add(Kit.Desc("No groups yet. Make one on the Folders & Groups page."));
        foreach (var g in cfg.Groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase))
        {
            bool member = g.Members.Any(m => m.Equals(name, StringComparison.OrdinalIgnoreCase));
            var folders = g.Folders.Count == 0 ? "No folders yet"
                : string.Join(", ", g.Folders.Select(f => Summaries.FolderName(cfg, ConfigStore.NormalizeFolderPath(f, cfg.Settings.FeedbackRoot))));
            var box = new CheckBox
            {
                IsChecked = member,
                Content = Kit.Col(Kit.Text(g.Name, 13, bold: true), Kit.Text(folders, 11.5, "Text3Brush")),
                ToolTip = member ? $"Leave {g.Name}" : $"Join {g.Name}",
                VerticalAlignment = VerticalAlignment.Center
            };
            var group = g.Name;
            box.Click += (_, _) => SetGroupMember(group, box.IsChecked == true);
            var right = Kit.Row(Kit.Text($"{g.Members.Count} member{(g.Members.Count == 1 ? "" : "s")}", 12, "Text3Brush"));
            if (member && g.IsPaused(name)) right.Children.Insert(0, Kit.Pill("paused here", "amber", "Alerts from this group are paused for this agent (Folders & Groups).").Margin(0, 0, 8, 0));
            col.Children.Add(FolderRow(box, right));
        }
        return new Border { Child = col }.Styled("EditorCard");
    }

    private void SetGroupMember(string group, bool join)
    {
        if (_base is null) return;
        var name = _base.Name;
        bool ok = _shell.UpdateConfig(c =>
        {
            var g = c.Groups.FirstOrDefault(x => x.Name.Equals(group, StringComparison.Ordinal));
            if (g is null) return;
            g.Members.RemoveAll(m => m.Equals(name, StringComparison.OrdinalIgnoreCase));
            g.PausedMembers.RemoveAll(m => m.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (join) g.Members.Add(name);
        });
        if (ok) _shell.ShowToast(join ? $"{name} joined {group}" : $"{name} left {group}");
        FillFolders();
    }

    private Border OtherFoldersCard()
    {
        var r = _draft!;
        var cfg = Config.Data;
        var root = cfg.Settings.FeedbackRoot;
        var col = Kit.Col(Kit.Split(Kit.Section("Other folders"), Kit.Btn("+ Add Folder…", AddOwnFolder)).Margin(0, 0, 0, 4),
            Kit.Desc("Folders it follows on its own, outside any group.").Margin(0, 0, 0, 10));

        // Shared folders no group uses can be followed one by one; a group's folders are followed by joining the group.
        var groupFolders = cfg.Groups.SelectMany(g => g.Folders).Select(f => ConfigStore.NormalizeFolderPath(f, root)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Follows(string path) => r.Folders.Any(f => f.Equals(path, StringComparison.OrdinalIgnoreCase));
        int rows = 0;
        foreach (var w in cfg.Settings.WatchFolders.Where(w => !groupFolders.Contains(ConfigStore.NormalizeFolderPath(w.Path, root)) || Follows(w.Path)))
        {
            var path = w.Path;
            var box = new CheckBox { IsChecked = Follows(path), Content = FolderText(path), VerticalAlignment = VerticalAlignment.Center,
                ToolTip = groupFolders.Contains(ConfigStore.NormalizeFolderPath(path, root)) ? $"{path}\nA group also uses this folder: joining the group is the usual way to follow it." : path };
            box.Click += (_, _) =>
            {
                r.Folders.RemoveAll(f => f.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (box.IsChecked == true) r.Folders.Add(path);
                AfterChange();
            };
            col.Children.Add(FolderRow(box, CopyDriveButton(path)));
            rows++;
        }

        for (int i = 1; i < r.ExtraFolders.Count; i++)
        {
            var path = r.ExtraFolders[i];
            var index = i;
            var buttons = Kit.Row();
            if (CopyDriveButton(path) is { } copy) buttons.Children.Add(copy);
            buttons.Children.Add(Kit.Btn("Make home", () => { r.ExtraFolders.RemoveAt(index); r.ExtraFolders.Insert(0, path); FillFolders(); AfterChange(); },
                tip: "Make this the agent's home folder"));
            buttons.Children.Add(Kit.Btn("Remove", () => { r.ExtraFolders.RemoveAt(index); FillFolders(); AfterChange(); }, "BtnSmGhost", "Stop following this folder (the folder itself is kept)"));
            col.Children.Add(FolderRow(FolderText(path), buttons));
            rows++;
        }
        if (rows == 0) col.Children.Add(Kit.Desc("None."));
        return new Border { Child = col }.Styled("EditorCard");
    }

    private void AddOwnFolder()
    {
        if (_draft is null) return;
        var picked = InputDialogs.BrowseFolder($"Choose a folder for {_draft.Name} to follow on its own");
        if (string.IsNullOrEmpty(picked)) return;
        var norm = ConfigStore.NormalizeFolderPath(picked, Config.Data.Settings.FeedbackRoot);
        if (_draft.ExtraFolders.Any(f => f.Equals(norm, StringComparison.OrdinalIgnoreCase)))
        {
            _shell.ShowToast("That folder is already in the list.");
            return;
        }
        _draft.ExtraFolders.Add(norm); // with no home folder yet, the first one added becomes it
        FillFolders();
        AfterChange();
    }

    /// <summary>Copies the text fields and check boxes into the draft.</summary>
    private void ReadForm()
    {
        if (_draft is null || _loading) return;
        var r = _draft;
        r.Name = TxtName.Text.Trim(); // checked on save; the id keeps history attached
        r.SetOtherNames(TxtAliases.Text, _base?.Name);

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
        // Blank uses the global time; a number that does not parse is kept as an invalid value, so the save is refused with a message.
        var holdText = TxtOwnerHold.Text.Trim();
        r.OwnerHoldMinutes = holdText.Length == 0 ? null
            : int.TryParse(holdText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var oh) ? oh : -1;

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
        if (r.OwnerHoldMinutes is { } hold and >= 0)
            TxtQbSummary.Text = (TxtQbSummary.Text == "Off" ? "" : TxtQbSummary.Text + " · ") + $"Questions wait {hold} min";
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
        BtnChangePlatform.Content = _platformExpanded ? "Done" : "Change platform…";
        _loading = true;
        SwEnabled.IsChecked = r.Enabled;
        _loading = false;
        TxtEnabledWord.Text = r.Enabled ? "Enabled" : "Disabled";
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
        if (GuidedSetup.WelcomeIsDue(draft))
            _shell.SendWelcomeNote(id); // clears the flag once the note is written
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
