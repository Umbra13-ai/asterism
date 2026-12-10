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

    private const string EyeOpen = "M1,12 C1,12 5,4 12,4 C19,4 23,12 23,12 C23,12 19,20 12,20 C5,20 1,12 1,12 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12 Z";
    private const string EyeClosed = EyeOpen + " M3,3 L21,21";

    public GroupsView() => InitializeComponent();

    public void Init(IHubShell shell) => _shell = shell;

    private ConfigStore Config => _shell.Engine.Config;

    private GroupConfig? Selected => _selectedId is null ? null : Config.Data.Groups.FirstOrDefault(g => g.Id == _selectedId);

    public void Refresh()
    {
        if (_shell is null || Config.Revision == _shownRevision) return;
        _shownRevision = Config.Revision;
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

    /// <summary>Selects a group by name (after it was created) and shows it.</summary>
    public void Select(string groupId)
    {
        _selectedId = groupId;
        _shownRevision = -1;
        Refresh();
    }

    private static string Summary(GroupConfig g)
    {
        string members = g.Members.Count == 1 ? "1 member" : $"{g.Members.Count} members";
        string folders = g.Folders.Count == 1 ? "1 folder" : $"{g.Folders.Count} folders";
        return g.PausedMembers.Count > 0 ? $"{members} ({g.PausedMembers.Count} paused) · {folders}" : $"{members} · {folders}";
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
            EyeIcon.Data = System.Windows.Media.Geometry.Parse(_membersOnly ? EyeClosed : EyeOpen);
            TxtShowMembers.Text = _membersOnly ? "Members only" : "Everyone";
            System.Windows.Automation.AutomationProperties.SetName(BtnShowMembers, _membersOnly ? "Show every recipient" : "Show members only");
            BtnShowMembers.ToolTip = _membersOnly
                ? "Showing only this group's members. Click to show every recipient, to add more."
                : "Showing every recipient. Click to show only this group's members.";
            MemberList.ItemsSource = recipients.Select(r => new MemberVm
            {
                Name = r.Name,
                Provider = r.Provider,
                IsMember = g.HasMember(r.Name),
                IsPaused = g.IsPaused(r.Name),
                Note = r.Enabled ? "" : "turned off: gets no alerts at all"
            }).ToList();
            TxtNoRecipients.Text = all.Count == 0
                ? "No recipients yet. Add them on the Recipients page."
                : "No members yet. Click the eye to show every recipient and tick the ones to add.";
            TxtNoRecipients.Visibility = recipients.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            FolderList.ItemsSource = g.Folders.Select(f => new FolderVm
            {
                Path = f,
                DriveUrl = Config.GetDriveUrlForFolder(f) ?? ""
            }).ToList();
            TxtNoFolders.Visibility = g.Folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _loading = false; }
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

    private void OnToggleMembersOnlyClick(object sender, RoutedEventArgs e)
    {
        _membersOnly = !_membersOnly;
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
        var name = InputDialogs.AskText(_shell.Window, "New Group", "Name the group (for example, Research Team):");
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

    private void OnCopyDriveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && url.Length > 0) _shell.CopyToClipboard(url, "Copied Google Drive link");
    }
}
