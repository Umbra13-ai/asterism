using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Asterism.Core;

namespace Asterism;

public partial class DashboardView : System.Windows.Controls.UserControl
{
    private IHubShell _shell = null!;
    private string _agentSignature = "";
    private string _recentSignature = "";
    private string _needsYouSignature = "";

    public DashboardView()
    {
        InitializeComponent();
    }

    public void Init(IHubShell shell) => _shell = shell;

    private void OnUpdateNowClick(object sender, RoutedEventArgs e) => _shell.InstallUpdate();
    private void OnSkipUpdateClick(object sender, RoutedEventArgs e) => _shell.SkipUpdate();
    private void OnWhatsNewClick(object sender, RoutedEventArgs e)
    {
        if (_shell.AvailableUpdate?.PageUrl is { } url && url.StartsWith("https://github.com/", StringComparison.Ordinal))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    }

    public void Refresh()
    {
        var engine = _shell.Engine;
        var snap = _shell.Snapshot;
        var cfg = engine.Config.Data;
        var now = TimeHelper.UnixNow();

        // Header line
        int folderCount = cfg.Settings.WatchFolders.Count + cfg.Recipients.SelectMany(r => r.ExtraFolders).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var lastCheck = engine.LastCheck.HasValue ? $"Last checked {Rows.Ago(now, engine.LastCheck.Value)}" : "Not checked yet";
        TxtSub.Text = $"Monitoring {folderCount} watched folder{(folderCount == 1 ? "" : "s")} · {lastCheck}";

        // Update available
        if (_shell.AvailableUpdate is { } update)
        {
            UpdateBanner.Visibility = Visibility.Visible;
            TxtUpdateTitle.Text = $"Asterism {update.Version} is available";
            TxtUpdateSub.Text = _shell.UpdateProgress
                ?? $"You have {AppInfo.Version}. Updating keeps your settings; Asterism closes while it installs and starts again.";
            BtnUpdateNow.IsEnabled = BtnSkipUpdate.IsEnabled = _shell.UpdateProgress is null;
        }
        else UpdateBanner.Visibility = Visibility.Collapsed;

        // Hub problems
        var lines = new List<string>();
        if (snap.ConfigError.Length > 0) lines.Add($"Settings file problem (the last good settings stay in use): {snap.ConfigError}");
        if (snap.PollError.Length > 0) lines.Add($"Folder check problem: {snap.PollError}");
        lines.AddRange(snap.Warnings.Select(w => $"{TimeHelper.FormatShortTime(w.Time)}  {w.Message}"));
        WarningBanner.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtWarnings.Text = string.Join(Environment.NewLine, lines);
        BtnDismiss.IsEnabled = snap.Warnings.Count > 0;

        // Needs you
        var needs = snap.Attention.Select(a => new NeedsYouVm(a, now)).ToList();
        var needsSig = string.Join("|", needs.Select(n => n.Signature));
        if (needsSig != _needsYouSignature)
        {
            _needsYouSignature = needsSig;
            NeedsYouList.ItemsSource = needs;
        }
        NeedsYouCard.Visibility = needs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        int heldCount = needs.Count(n => n.IsHeld), failedCount = needs.Count - heldCount;
        var parts = new List<string>();
        if (heldCount > 0) parts.Add($"{heldCount} held");
        if (failedCount > 0) parts.Add($"{failedCount} undelivered");
        TxtNeedsYou.Text = $"Needs you: {string.Join(", ", parts)}";

        // KPI: hub status
        var (word, kind, dot) = snap.Color switch
        {
            "red" => ("ATTENTION", "danger", "attention"),
            "yellow" => ("PAUSED", "paused", "paused"),
            _ => ("RUNNING", "ok", "running")
        };
        TxtKpiWord.Text = word;
        KpiPill.DataContext = new { StatusKind = kind };
        KpiDot.State = dot;
        KpiPill.ToolTip = snap.StateWord;
        TxtUptime.Text = $"Up {TimeHelper.FormatDuration(now - engine.StartedAt)}";
        TxtHubMeta.Text = $"Poll every {cfg.Settings.PollIntervalSec}s · {engine.StartedVia}";

        // KPI: recipients
        int total = cfg.Recipients.Count, active = cfg.Recipients.Count(r => r.Enabled), disabled = total - active;
        TxtActive.Text = $"{active} of {total} active";
        TxtDisabledNote.Text = disabled > 0 ? $"{disabled} disabled" : "All active";
        TxtDisabledNote.SetResourceReference(TextBlock.ForegroundProperty, disabled > 0 ? "RedBrush" : "GreenBrush");
        PlatformBreakdown.ItemsSource = cfg.Recipients.Where(r => r.Enabled)
            .GroupBy(r => Platforms.ForDisplay(r.Provider))
            .Select(g => new { Dot = Platforms.DotBrush(g.Key), Text = $"{g.Count()} {g.Key.ShortName}" })
            .ToList();

        // KPI: deliveries in the last 24 hours (the hub keeps the last 50 alerts)
        var day = snap.RecentAlerts.Where(a => a.Time >= now - 86400).ToList();
        bool capped = day.Count == snap.RecentAlerts.Count && day.Count >= 50;
        int failed = day.Count(a => a.AnyFailed || a.Blocked);
        TxtDeliveries.Text = $"{day.Count}{(capped ? "+" : "")} alert{(day.Count == 1 ? "" : "s")} sent";
        TxtHealth.Text = day.Count == 0 ? "" : failed == 0 ? "100% healthy" : $"{failed} failed";
        TxtHealth.SetResourceReference(TextBlock.ForegroundProperty, failed == 0 ? "GreenBrush" : "RedBrush");

        // Recipient rows (rebuilt only when something shown changed)
        var q = TxtSearch.Text.Trim();
        var rows = snap.Agents
            .Select(a => Rows.Agent(a, cfg.Recipients.FirstOrDefault(r => r.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase)), now))
            .Where(r => q.Length == 0 || r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Provider.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var signature = string.Join("\n", rows.Select(r => r.Signature));
        if (signature != _agentSignature)
        {
            _agentSignature = signature;
            AgentList.ItemsSource = rows;
        }
        TxtNoAgents.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtNoAgents.Text = total == 0 ? "No recipients yet. Click \"+ Add Recipient\" to create one." : "No recipients match the filter.";

        // Recent deliveries
        var recent = snap.RecentAlerts.Take(10).Select(a => Rows.Activity(a, now)).ToList();
        var recentSig = string.Join("|", recent.Select(r => r.Signature));
        if (recentSig != _recentSignature)
        {
            _recentSignature = recentSig;
            RecentFeed.ItemsSource = recent;
        }
        TxtNoRecent.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string? RowId(object sender) => (sender as FrameworkElement)?.DataContext is AgentRowVm vm ? vm.Id : null;

    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        if (RowId(sender) is { } id) _shell.OpenRecipient(id);
    }

    private void OnRowRightClick(object sender, MouseButtonEventArgs e)
    {
        if (RowId(sender) is { } id && sender is FrameworkElement fe)
        {
            _shell.ShowRecipientMenu(id, fe, atMouse: true);
            e.Handled = true;
        }
    }

    private void OnToggleClick(object sender, RoutedEventArgs e)
    {
        if (RowId(sender) is { } id)
        {
            _agentSignature = ""; // redraw even if the change is refused, so the switch shows the real state
            _shell.ToggleRecipientEnabled(id);
        }
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (RowId(sender) is { } id && sender is FrameworkElement fe) _shell.ShowRecipientMenu(id, fe, atMouse: false);
    }

    private void OnRecentClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ActivityRowVm vm) _shell.ShowActivity(vm.Id);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_shell is not null) Refresh();
    }

    private void OnDismissWarningsClick(object sender, RoutedEventArgs e)
    {
        _shell.Engine.DismissWarnings();
        _shell.RefreshNow();
    }

    private void OnNeedsYouSendClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not NeedsYouVm vm) return;
        var (ok, detail) = vm.IsHeld ? _shell.Engine.ReleaseHeld(vm.Id) : _shell.Engine.Redeliver(vm.Id);
        if (!ok) System.Windows.MessageBox.Show(Window.GetWindow(this), detail, "Asterism", MessageBoxButton.OK, MessageBoxImage.Warning);
        _needsYouSignature = "";
        _shell.RefreshNow();
    }

    private void OnNeedsYouDropClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not NeedsYouVm vm) return;
        if (vm.IsHeld && System.Windows.MessageBox.Show(Window.GetWindow(this), $"Discard the held alert about {vm.File} for {vm.Recipient}? It will never be sent.",
                "Discard held alert", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var (ok, detail) = vm.IsHeld ? _shell.Engine.DiscardHeld(vm.Id) : _shell.Engine.DismissUndelivered(vm.Id);
        if (!ok) System.Windows.MessageBox.Show(Window.GetWindow(this), detail, "Asterism", MessageBoxButton.OK, MessageBoxImage.Warning);
        _needsYouSignature = "";
        _shell.RefreshNow();
    }

    private void OnAddClick(object sender, RoutedEventArgs e) => _shell.AddRecipient();
    private void OnViewLogClick(object sender, RoutedEventArgs e) => _shell.Navigate("activity");
    private void OnViewAllClick(object sender, RoutedEventArgs e) => _shell.Navigate("activity");
}

/// <summary>One row of the Dashboard's "Needs you" list.</summary>
public sealed class NeedsYouVm
{
    public NeedsYouVm(AttentionItem a, double now)
    {
        Id = a.Id;
        IsHeld = a.Kind is "loop" or "budget";
        Recipient = a.RecipientName;
        File = a.File;
        KindLabel = a.Kind switch { "loop" => "LOOP HELD", "budget" => "OVER BUDGET", _ => "NOT DELIVERED" };
        ToAndTime = $"to {a.RecipientName} · {Rows.Ago(now, a.Time)}";
        Reason = a.Reason;
        SendLabel = IsHeld ? "Send now" : "Redeliver";
        DropLabel = IsHeld ? "Discard" : "Dismiss";
        SendTip = a.Kind == "loop" ? "Send it, and let this reply chain start counting again from zero"
            : IsHeld ? "Send it now, past the wake budget" : "Try to deliver it again now";
        DropTip = IsHeld ? "Never send it" : "Remove it from this list without sending";
        SendAutomationName = $"{SendLabel} {File} to {Recipient}";
        DropAutomationName = $"{DropLabel} {File} to {Recipient}";
        Signature = $"{Id}|{a.Kind}|{Reason}|{ToAndTime}";
    }

    public string Id { get; }
    public bool IsHeld { get; }
    public string Recipient { get; }
    public string File { get; }
    public string KindLabel { get; }
    public string ToAndTime { get; }
    public string Reason { get; }
    public string SendLabel { get; }
    public string DropLabel { get; }
    public string SendTip { get; }
    public string DropTip { get; }
    public string SendAutomationName { get; }
    public string DropAutomationName { get; }
    public string Signature { get; }
}
