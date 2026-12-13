using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Asterism.Core;

namespace Asterism;

/// <summary>
/// Groups: teams of recipients with shared watched folders. Every change is saved at once through ConfigStore.Update,
/// like the Settings page; there is no draft.
/// </summary>
public partial class GroupsView : System.Windows.Controls.UserControl
{
    private sealed class GroupItemVm
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Summary { get; init; } = "";
    }

    private sealed class MemberVm
    {
        public string Name { get; init; } = "";
        public string Provider { get; init; } = "";
        public bool IsMember { get; init; }
        public bool IsPaused { get; init; }
        public string Note { get; init; } = "";
    }

    private IHubShell _shell = null!;
    private string? _selectedId;
    private int _shownRevision = -1;
    private bool _loading;
    /// <summary>Show only the group's members instead of every recipient. Kept while the app runs, for every group.</summary>
    private static bool _membersOnly;

    /// <summary>The tab shown (folders or groups), kept while the app runs.</summary>
    private static string _tab = "folders";

    public GroupsView() => InitializeComponent();

    public void Init(IHubShell shell) => _shell = shell;

    private ConfigStore Config => _shell.Engine.Config;

    private GroupConfig? Selected => _selectedId is null ? null : Config.Data.Groups.FirstOrDefault(g => g.Id == _selectedId);

    public void Refresh()
    {
        if (_shell is null) return;
        if (Config.Revision == _shownRevision) { ShowGroupTab(); return; }
        _shownRevision = Config.Revision;
        ApplyTab();
        FillShared();
        var groups = Config.Data.Groups;
        if (Selected is null) _selectedId = groups.FirstOrDefault()?.Id;

        _loading = true;
        try
        {
            MasterList.ItemsSource = groups.Select(g => new GroupItemVm { Id = g.Id, Name = g.Name, Summary = Summary(g) }).ToList();
            MasterList.SelectedItem = ((List<GroupItemVm>)MasterList.ItemsSource).FirstOrDefault(i => i.Id == _selectedId);
        }
        finally { _loading = false; }
        Fill();
    }

    /// <summary>Shows the Shared Folders tab or the Groups tab.</summary>
    public void ShowTab(string tab)
    {
        _tab = tab == "groups" ? "groups" : "folders";
        _shownRevision = -1;
        Refresh();
    }

    private void OnTabChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.RadioButton { Tag: string tag } || FoldersPanel is null) return;
        _tab = tag;
        ApplyTab();
    }

    private void ApplyTab()
    {
        bool folders = _tab != "groups";
        _loading = true;
        TabFolders.IsChecked = folders;
        TabGroups.IsChecked = !folders;
        _loading = false;
        FoldersPanel.Visibility = folders ? Visibility.Visible : Visibility.Collapsed;
        GroupsPanel.Visibility = folders ? Visibility.Collapsed : Visibility.Visible;
        BtnAddShared.Visibility = folders ? Visibility.Visible : Visibility.Collapsed;
        BtnAddGroup.Visibility = folders ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The Shared Folders tab: each folder with its role, Drive link and who follows it.</summary>
    private void FillShared()
    {
        var cfg = Config.Data;
        var s = cfg.Settings;
        RunFolderCount.Text = $"  {s.WatchFolders.Count}";
        RunGroupCount.Text = $"  {cfg.Groups.Count}";
        var folders = s.WatchFolders.Select(w =>
        {
            var role = FolderRoles.Resolve(cfg, w.Path, w.Name);
            var followers = cfg.Recipients.Where(r => r.Folders.Any(f => f.Equals(w.Path, StringComparison.OrdinalIgnoreCase))).Select(r => r.Name).ToList();
            var groups = cfg.Groups.Where(g => g.Folders.Any(f => f.Equals(w.Path, StringComparison.OrdinalIgnoreCase))).Select(g => g.Name).ToList();
            var who = new List<string>();
            if (followers.Count > 0) who.Add($"Followed by {string.Join(", ", followers)}");
            if (groups.Count > 0) who.Add($"{(followers.Count > 0 ? "and" : "Used by")} group{(groups.Count == 1 ? "" : "s")} {string.Join(", ", groups)}");
            return new FolderVm
            {
                Path = w.Path,
                DriveUrl = w.DriveUrl,
                RoleLabel = FolderRoles.Label(role),
                RoleTooltip = FolderRoles.Description(role) + (w.Role.Length == 0 ? " (Taken from the folder's name; click to choose.)" : ""),
                Via = who.Count == 0 ? "No agent follows this folder yet" : string.Join(" ", who)
            };
        }).ToList();
        GlobalFolders.ItemsSource = folders;
        TxtNoShared.Visibility = folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RoleList.ItemsSource = FolderRoles.All.Select(r => new { Label = FolderRoles.Label(r), Description = FolderRoles.Description(r) }).ToList();
    }

    /// <summary>Selects a group by name (after it was created) and shows it.</summary>
    public void Select(string groupId)
    {
        _tab = "groups";
        _selectedId = groupId;
        _shownRevision = -1;
        Refresh();
    }

    private string _groupTab = "summary";
    private string _summarySig = "";

    private void OnGroupTabChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.RadioButton { Tag: string tab } || GroupSummaryHost is null) return;
        _groupTab = tab;
        _summarySig = "";
        ShowGroupTab();
    }

    /// <summary>Shows the Summary or the Folders &amp; members editor, rebuilding the Summary when what it shows changed.</summary>
    private void ShowGroupTab()
    {
        GroupSummaryHost.Visibility = _groupTab == "summary" ? Visibility.Visible : Visibility.Collapsed;
        GroupEditTab.Visibility = _groupTab == "edit" ? Visibility.Visible : Visibility.Collapsed;
        var g = Selected;
        if (g is null || _groupTab != "summary") return;
        var sig = $"{g.Id}|{Config.Revision}|{System.Text.Json.JsonSerializer.Serialize(_shell.Engine.Schedules.All())}|{Math.Floor(TimeHelper.UnixNow() / 60)}";
        if (sig == _summarySig) return;
        _summarySig = sig;
        GroupSummaryHost.Content = Summaries.Group(_shell, g, () => GTabEdit.IsChecked = true, () => { _summarySig = ""; _shell.RefreshNow(); });
    }

    private static string Summary(GroupConfig g)
    {
        string members = g.Members.Count == 1 ? "1 member" : $"{g.Members.Count} members";
        string folders = g.Folders.Count == 1 ? "1 folder" : $"{g.Folders.Count} folders";
        var text = g.PausedMembers.Count > 0 ? $"{members} ({g.PausedMembers.Count} paused) · {folders}" : $"{members} · {folders}";
        var badges = g.AlertRules.Badges(TimeHelper.UnixNow());
        return badges.Count > 0 ? text + " · " + string.Join(", ", badges) : text;
    }

    private void Fill()
    {
        var g = Selected;
        Editor.Visibility = g is null ? Visibility.Collapsed : Visibility.Visible;
        EmptyCard.Visibility = g is null ? Visibility.Visible : Visibility.Collapsed;
        if (g is null) return;

        _loading = true;
        try
        {
            TxtHeaderName.Text = g.Name;
            TxtHeaderSub.Text = Summary(g);
            if (!TxtName.IsKeyboardFocused) TxtName.Text = g.Name;

            var all = Config.Data.Recipients;
            var recipients = _membersOnly ? all.Where(r => g.HasMember(r.Name)).ToList() : all;
            SegMembersOnly.IsChecked = _membersOnly;
            SegEveryone.IsChecked = !_membersOnly;
            MemberList.ItemsSource = recipients.Select(r => new MemberVm
            {
                Name = r.Name,
                Provider = r.Provider,
                IsMember = g.HasMember(r.Name),
                IsPaused = g.IsPaused(r.Name),
                Note = r.Enabled ? "" : "turned off: gets no alerts at all"
            }).ToList();
            TxtNoRecipients.Text = all.Count == 0
                ? "No agents yet. Add them on the Agents page."
                : "No members yet. Choose All agents and tick the ones to add.";
            TxtNoRecipients.Visibility = recipients.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            FolderList.ItemsSource = g.Folders.Select(f => new FolderVm
            {
                Path = f,
                DriveUrl = Config.GetDriveUrlForFolder(f) ?? ""
            }).ToList();
            TxtNoFolders.Visibility = g.Folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _loading = false; }
        ShowGroupTab();
    }

    /// <summary>Saves a change to the selected group; on refusal the reason is shown and the page shows the saved state again.</summary>
    private bool Change(Action<GroupConfig> change, string toast)
    {
        var id = _selectedId;
        if (id is null) return false;
        bool ok = _shell.UpdateConfig(c =>
        {
            var target = c.Groups.FirstOrDefault(x => x.Id == id);
            if (target is not null) change(target); // deleted elsewhere meanwhile: nothing to change
        });
        if (ok) _shell.ShowToast(toast);
        _shownRevision = -1;
        Refresh();
        return ok;
    }

    private void OnMemberFilterClick(object sender, RoutedEventArgs e)
    {
        _membersOnly = (sender as FrameworkElement)?.Tag as string == "members";
        Fill();
    }

    private void OnMasterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MasterList.SelectedItem is not GroupItemVm item) return;
        _selectedId = item.Id;
        Fill();
    }

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        var name = InputDialogs.AskText(_shell.Window, "Add Group", "Name the group (for example, Research Team):");
        if (string.IsNullOrWhiteSpace(name)) return;
        var clean = name.Trim();
        if (!GroupRouting.IsValidGroupName(clean, out var reason)) { _shell.ShowToast(reason); return; }
        var group = new GroupConfig { Id = ConfigStore.NewId(), Name = clean, Created = TimeHelper.UnixNow() };
        if (!_shell.UpdateConfig(c => c.Groups.Add(group))) return;
        _shell.Engine.LogLine("INFO", $"Group '{clean}' created.");
        _shell.ShowToast($"Created group '{clean}'. Tick its members and add its folders.");
        Select(group.Id);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        var g = Selected;
        if (g is null) return;
        var members = g.Members.Count == 0 ? "It has no members." : $"Members affected: {string.Join(", ", g.Members)}.";
        var confirm = System.Windows.MessageBox.Show(_shell.Window,
            $"Delete group '{g.Name}'?\n\n{members}\nThey stop getting alerts from this group's folders. Their own folders are not changed.",
            "Delete Group", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        var id = g.Id;
        if (!_shell.UpdateConfig(c => c.Groups.RemoveAll(x => x.Id == id))) return;
        _shell.Engine.LogLine("INFO", $"Group '{g.Name}' deleted (members: {string.Join(", ", g.Members)}).");
        _shell.ShowToast($"Deleted group '{g.Name}'");
        _selectedId = null;
        _shownRevision = -1;
        Refresh();
    }

    private void OnNameKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter) CommitName();
    }

    private void OnNameCommit(object sender, KeyboardFocusChangedEventArgs e) => CommitName();

    private void CommitName()
    {
        var g = Selected;
        if (_loading || g is null) return;
        var clean = TxtName.Text.Trim();
        if (clean == g.Name) return;
        if (!GroupRouting.IsValidGroupName(clean, out var reason)) { _shell.ShowToast(reason); TxtName.Text = g.Name; return; }
        Change(x => x.Name = clean, $"Renamed group to '{clean}'");
    }

    private void OnMemberClick(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not System.Windows.Controls.CheckBox { Tag: string name } cb) return;
        bool add = cb.IsChecked == true;
        Change(g =>
        {
            g.Members.RemoveAll(m => m.Equals(name, StringComparison.OrdinalIgnoreCase));
            g.PausedMembers.RemoveAll(m => m.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (add) g.Members.Add(name);
        }, add ? $"Added {name} to the group" : $"Removed {name} from the group");
    }

    private void OnPauseClick(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not System.Windows.Controls.CheckBox { Tag: string name } cb) return;
        bool pause = cb.IsChecked == true;
        Change(g =>
        {
            g.PausedMembers.RemoveAll(m => m.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (pause) g.PausedMembers.Add(name);
        }, pause ? $"{name} is paused in this group" : $"{name} gets this group's alerts again");
    }

    private void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        var g = Selected;
        if (g is null) return;
        var picked = InputDialogs.BrowseFolder($"Choose a folder for the group {g.Name}");
        if (string.IsNullOrEmpty(picked)) return;
        var norm = ConfigStore.NormalizeFolderPath(picked, Config.Data.Settings.FeedbackRoot);
        if (g.Folders.Any(f => f.Equals(norm, StringComparison.OrdinalIgnoreCase)))
        {
            _shell.ShowToast("That folder is already in this group.");
            return;
        }
        Change(x => x.Folders.Add(norm), "Added folder to the group");
    }

    private void OnRemoveFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string path }) return;
        Change(g => g.Folders.RemoveAll(f => f.Equals(path, StringComparison.OrdinalIgnoreCase)), "Removed folder from the group");
    }

    // ----- Shared folders (moved here from Settings) ---------------------------------------------

    private void OnAddSharedFolderClick(object sender, RoutedEventArgs e)
    {
        var picked = InputDialogs.BrowseFolder("Choose a folder to share with your agents");
        if (string.IsNullOrEmpty(picked)) return;
        var s = Config.Data.Settings;
        var norm = ConfigStore.NormalizeFolderPath(picked, s.FeedbackRoot);
        if (s.WatchFolders.Any(w => w.Path.Equals(norm, StringComparison.OrdinalIgnoreCase)))
        {
            _shell.ShowToast("That folder is already in the list.");
            return;
        }
        if (_shell.UpdateConfig(c => c.Settings.WatchFolders.Add(new WatchFolderConfig
            {
                Name = System.IO.Path.GetFileName(norm) is { Length: > 0 } n ? n : norm,
                Path = norm,
                DriveUrl = GoogleDriveResolver.ResolveFolderUrl(norm) ?? ""
            })))
        {
            _shell.ShowToast("Folder added. Choose which agents follow it on the Agents page.");
            _shell.RefreshNow();
        }
        _shownRevision = -1;
        Refresh();
    }

    /// <summary>Opens the role menu for one shared folder: each role with what it is for.</summary>
    private void OnFolderRoleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string path } button) return;
        var current = FolderRoles.Resolve(Config.Data, path);
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var role in FolderRoles.All)
        {
            var item = new System.Windows.Controls.MenuItem
            {
                Header = FolderRoles.Label(role) + (role == current ? "  ✓" : ""),
                ToolTip = FolderRoles.Description(role)
            };
            item.Click += (_, _) =>
            {
                if (_shell.UpdateConfig(c =>
                    {
                        var wf = c.Settings.WatchFolders.FirstOrDefault(w => w.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                        if (wf is not null) wf.Role = role;
                    }))
                    _shell.ShowToast($"Role set to {FolderRoles.Label(role)}");
                _shownRevision = -1;
                Refresh();
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OnRemoveSharedFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string path }) return;
        var followers = Config.Data.Recipients.Where(r => r.Folders.Any(f => f.Equals(path, StringComparison.OrdinalIgnoreCase))).Select(r => r.Name).ToList();
        var question = $"Remove '{path}' from the shared folders?"
            + (followers.Count > 0 ? $"\n\n{string.Join(", ", followers)} will stop getting alerts from it." : "")
            + "\n\nThe folder and its notes are not deleted.";
        if (System.Windows.MessageBox.Show(_shell.Window, question, "Remove Folder", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (_shell.UpdateConfig(c =>
        {
            c.Settings.WatchFolders.RemoveAll(w => w.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            foreach (var r in c.Recipients) r.Folders.RemoveAll(f => f.Equals(path, StringComparison.OrdinalIgnoreCase));
        }))
        {
            _shell.Engine.LogLine("INFO", $"Shared folder removed: {path}");
            _shell.ShowToast("Folder removed");
            _shell.RefreshNow();
        }
        _shownRevision = -1;
        Refresh();
    }

    private void OnCopyDriveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && url.Length > 0) _shell.CopyToClipboard(url, "Copied Google Drive link");
    }
}
