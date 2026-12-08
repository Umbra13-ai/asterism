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
    private bool _qbExpanded;
    private bool _hbExpanded;
    private readonly Dictionary<string, System.Windows.Controls.RadioButton> _platformCards = [];

    public RecipientsView()
    {
        InitializeComponent();
        PillLocal.DataContext = new { Kind = "session" };
        PillDrive.DataContext = new { Kind = "email" };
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
            var cap = new TextBlock { Text = p.SessionCapable ? "Session + Email" : "Email only", FontSize = 10.5 };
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

    private void LoadRecipient(RecipientConfig? rec)
    {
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
        }
        _selectedId = rec.Id;
        _base = ConfigStore.CloneRecipient(rec);
        _draft = ConfigStore.CloneRecipient(rec);
        Editor.Visibility = Visibility.Visible;
        EmptyCard.Visibility = Visibility.Collapsed;
        FillForm();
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

            var settings = Config.Data.Settings;
            GlobalList.ItemsSource = settings.WatchFolders.Select(w => new FolderVm
            {
                Path = w.Path,
                DriveUrl = w.DriveUrl,
                IsChecked = r.Folders.Any(f => f.Equals(w.Path, StringComparison.OrdinalIgnoreCase))
            }).ToList();
            TxtNoGlobal.Visibility = settings.WatchFolders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            FillExtraFolders();

            SwWake.IsChecked = r.Delivery.SessionWake.Enabled;
            TxtWakeTarget.Text = r.Delivery.SessionWake.Target;
            TxtWakeNote.Text = r.Delivery.SessionWake.Note;
            ChkBackup.IsChecked = r.Delivery.SessionWake.BackupEmailOnFailure;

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
        ReadForm();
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
        ReadForm();
        if (!Platforms.SupportsSession(_draft.Provider))
        {
            // Email-only platform: the session wake no longer applies and email becomes the delivery method.
            _draft.Delivery.SessionWake.Enabled = false;
            _draft.Delivery.Email.Enabled = true;
            _loading = true;
            SwWake.IsChecked = false;
            SwEmail.IsChecked = true;
            _loading = false;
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
        TxtHeaderSub.Text = $"{providerText} · {(session ? "Supports local session wake & email" : "Email-only provider (session wake hidden)")}";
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
            problem = $"A recipient named '{draft.Name}' already exists.";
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
        _shell.Engine.LogLine("INFO", $"Recipient '{draft.Name}' saved.");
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

    private void ShowResult(Border box, TextBlock text, bool ok, string message)
    {
        box.Style = (Style)FindResource(ok ? "ResultOk" : "ResultErr");
        text.Text = message;
        box.Visibility = Visibility.Visible;
    }
}
