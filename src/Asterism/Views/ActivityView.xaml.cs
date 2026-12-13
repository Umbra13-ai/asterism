using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Asterism.Core;

namespace Asterism;

public partial class ActivityView : System.Windows.Controls.UserControl
{
    private IHubShell _shell = null!;
    private string _filter = "all";
    private string _signature = "";
    private readonly HashSet<string> _expanded = [];

    public ActivityView()
    {
        InitializeComponent();
    }

    public void Init(IHubShell shell) => _shell = shell;

    public void Refresh()
    {
        if (_shell is null) return;
        var now = TimeHelper.UnixNow();
        var q = TxtSearch.Text.Trim();
        var rows = _shell.Snapshot.RecentAlerts
            .Select(a => Rows.Activity(a, now))
            .Where(a => _filter switch
            {
                "ok" => !a.Failed,
                "fail" => a.Failed,
                "session" => a.UsedSession,
                "email" => a.UsedEmail,
                "mcp" => a.UsedMcp,
                "held" => a.Held,
                "scheduled" => a.Scheduled,
                _ => true
            })
            .Where(a => q.Length == 0
                || a.File.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.RecipientsText.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.FolderPath.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Rebuild only when the rows or their times changed, keeping expanded rows open.
        var signature = _filter + "|" + q + "|" + string.Join("|", rows.Select(r => r.Signature));
        if (signature != _signature)
        {
            _signature = signature;
            foreach (var r in rows) r.IsExpanded = _expanded.Contains(r.Id);
            RowsList.ItemsSource = rows;
        }
        TxtEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Shows every alert with one of them opened (from the dashboard feed).</summary>
    public void Expand(string alertId)
    {
        _expanded.Add(alertId);
        TxtSearch.Text = "";
        ChipAll.IsChecked = true;
        _filter = "all";
        _signature = "";
        Refresh();
        Dispatcher.BeginInvoke(() =>
        {
            if (RowsList.ItemsSource is List<ActivityRowVm> rows && rows.FindIndex(r => r.Id == alertId) is var i and >= 0
                && RowsList.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement fe)
                fe.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.RadioButton { Tag: string tag }) _filter = tag;
        Refresh();
    }

    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ActivityRowVm vm) return;
        vm.IsExpanded = !vm.IsExpanded;
        if (vm.IsExpanded) _expanded.Add(vm.Id);
        else _expanded.Remove(vm.Id);
    }

    private void OnCopyPathClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path } && path.Length > 0) _shell.CopyToClipboard(path, "Copied local path");
    }

    private void OnCopyLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string url } && url.Length > 0) _shell.CopyToClipboard(url, "Copied Google Drive link");
    }

    private void OnOpenLogClick(object sender, RoutedEventArgs e) => _shell.OpenLog();

    private async void OnResendClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ActivityRecipientVm vm || vm.AlertId.Length == 0) return;
        if (sender is System.Windows.Controls.Button b) b.IsEnabled = false;
        _shell.ShowToast($"Resending to {vm.Name}…");
        var engine = _shell.Engine;
        var (ok, detail) = await Task.Run(() => engine.ResendAlert(vm.AlertId, vm.Name));
        _shell.ShowToast(ok ? $"Resent to {vm.Name}. {detail}" : $"Not resent to {vm.Name}: {detail}");
        _shell.RefreshNow();
    }

    private void OnClearLogClick(object sender, RoutedEventArgs e)
    {
        var answer = System.Windows.MessageBox.Show(_shell.Window,
            "Clear the activity log?\n\nThis empties the Activity list and deletes Asterism's log files. Which files were already handled, queued alerts and settings are kept, so nothing is sent again.",
            "Clear log", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        var (_, detail) = _shell.Engine.ClearLogs();
        _expanded.Clear();
        _signature = "";
        _shell.RefreshNow();
        _shell.ShowToast(detail);
    }
}
