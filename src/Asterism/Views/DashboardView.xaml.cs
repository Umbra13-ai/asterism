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
    private int _ownerShown = -1;
    private string _agentSignature = "";
    private string _recentSignature = "";
    private string _needsYouSignature = "";
    private bool _redeliveringAll;
    private string _whatsNextSignature = "";

    public DashboardView()
    {
        InitializeComponent();
    }

    public void Init(IHubShell shell) => _shell = shell;

    /// <summary>The "What's next" card: what is still worth setting up, until each is done or the card is dismissed.</summary>
    private void RenderWhatsNext(HubConfig cfg)
    {
        var s = cfg.Settings;
        bool mailKey = !string.IsNullOrWhiteSpace(s.AgentMailKeyFile) && System.IO.File.Exists(s.AgentMailKeyFile);
        // Settings still to finish show until done; the optional suggestions follow guided setup and Dismiss.
        var finish = cfg.Recipients.Count > 0 ? GuidedSetup.SettingsToFinish(cfg) : [];
        var optional = s.GuidedSetupDone && !s.WhatsNextDismissed && cfg.Recipients.Count > 0
            ? GuidedSetup.WhatsNext(cfg, _shell.Schedules.Items.Count, mailKey)
            : [];
        var steps = finish.Concat(optional).ToList();
        var signature = string.Join("|", steps.Select(x => x.Action + x.Detail));
        if (signature == _whatsNextSignature) return;
        _whatsNextSignature = signature;
        if (steps.Count == 0) { WhatsNextHost.Content = null; return; }

        var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = steps.Count };
        foreach (var step in steps)
        {
            var go = Kit.Btn(SetupWindow.NextStepButton(step.Action), () => SetupWindow.RunNextStep(_shell, step.Action)).Margin(0, 10, 0, 0);
            go.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            var item = new Border
            {
                Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 0),
                Child = Kit.Col(Kit.Text(step.Title, 13, bold: true), Kit.Text(step.Detail, 12, "Text2Brush", wrap: true).Margin(0, 4, 0, 0), go)
            };
            item.SetResourceReference(Border.BackgroundProperty, "Surface2Brush");
            item.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            row.Children.Add(item);
        }
        var dismiss = optional.Count == 0 ? null
            : Kit.Btn("Dismiss", () => _shell.UpdateConfig(c => c.Settings.WhatsNextDismissed = true), "BtnSmGhost",
                finish.Count > 0 ? "Hide the suggestions. Settings still to finish stay until they're done." : "Hide this card. Each item also goes by itself once it's done.");
        var head = Kit.Split(Kit.Col(Kit.Text(optional.Count == 0 ? "Finish setting up Asterism" : "What's next in Asterism", 14, bold: true),
            Kit.Text(optional.Count == 0 ? "A setting that needs a choice from you, such as one added by an update." : "A few things worth setting up now that your agents are in.", 12, "Text2Brush").Margin(0, 2, 0, 10)), dismiss);
        WhatsNextHost.Content = Kit.Card(Kit.Col(head, row));
    }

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
        var settings = cfg.Settings;
        var now = TimeHelper.UnixNow();

        // Header line
        int folderCount = settings.WatchFolders.Count
            + cfg.Recipients.SelectMany(r => r.ExtraFolders).Concat(cfg.Groups.SelectMany(g => g.Folders)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var lastCheck = engine.LastCheck.HasValue ? $"last checked {Rows.Ago(now, engine.LastCheck.Value)}" : "not checked yet";
        TxtSub.Text = $"Watching {Plural(folderCount, "folder")} · {lastCheck}";

        RenderWhatsNext(cfg);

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

        // Paused, or wake limits off
        int queued = snap.Agents.Sum(a => a.PendingCount);
        PausedBanner.Visibility = snap.Paused ? Visibility.Visible : Visibility.Collapsed;
        PausedBannerTitle.Text = queued > 0 ? $"Alerts are paused · {Plural(queued, "alert")} waiting" : "Alerts are paused";
        LimitsBanner.Visibility = settings.WakeGuardsEnabled ? Visibility.Collapsed : Visibility.Visible;

        // Hub problems
        var lines = new List<string>();
        if (snap.ConfigError.Length > 0) lines.Add($"Settings file problem (the last good settings stay in use): {snap.ConfigError}");
        if (snap.PollError.Length > 0) lines.Add($"Folder check problem: {snap.PollError}");
        lines.AddRange(snap.Warnings.Select(w => $"{TimeHelper.FormatShortTime(w.Time)}  {w.Message}"));
        WarningBanner.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtWarnings.Text = string.Join(Environment.NewLine, lines);
        BtnDismiss.IsEnabled = snap.Warnings.Count > 0;

        // Needs you: agents' questions in the owner's inbox
        var ownerCount = _shell.Engine.OwnerOpenCount();
        if (ownerCount != _ownerShown)
        {
            _ownerShown = ownerCount;
            OwnerInboxHost.Content = ownerCount == 0 ? null : Kit.Card(Kit.Split(
                Kit.Col(Kit.Text($"Needs you: {Plural(ownerCount, "question")} from agents in your inbox", 13, bold: true),
                    Kit.Text("Answer them in the inbox panel; your answer goes straight back to the agent.", 11.5, "Text2Brush", wrap: true)),
                Kit.Btn("Open your inbox", _shell.ShowOwnerInbox, "BtnSmPrimary")), 14, "AccentLineBrush");
        }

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
        BtnRedeliverAll.Visibility = failedCount > 1 || _redeliveringAll ? Visibility.Visible : Visibility.Collapsed;

        // Agents that need a look
        var problems = new List<ProblemAgentVm>();
        int quietNow = 0;
        foreach (var a in snap.Agents.Where(a => a.Enabled))
        {
            var rec = cfg.Recipients.FirstOrDefault(r => r.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase));
            if (rec is null) continue;
            bool quiet = TimeHelper.InQuietHours(rec.QuietHours, now);
            if (quiet) quietNow++;
            string? tag = null, reason = null;
            if (a.NeedsAttention)
            {
                tag = a.NoMethod ? "NO METHOD" : a.MethodFailed ? "FAILING" : a.HeartbeatState is "stale" or "missing" ? "HEARTBEAT" : "CHECK";
                reason = a.AttentionReason.Length > 0 ? a.AttentionReason : "Needs a check.";
            }
            else if (a.PendingCount > 0 && !snap.Paused)
            {
                tag = quiet ? "QUIET HOURS" : "WAITING";
                reason = quiet
                    ? $"{Plural(a.PendingCount, "alert")} waiting until quiet hours end at {rec.QuietHours.End}."
                    : $"{Plural(a.PendingCount, "alert")} waiting for batching or a retry.";
            }
            if (tag is null) continue;
            if (a.PendingCount > 0 && a.NeedsAttention) reason += $" {Plural(a.PendingCount, "alert")} waiting.";
            problems.Add(new ProblemAgentVm(rec.Id, a.Name, a.Provider, tag, reason!));
        }
        var probSig = string.Join("|", problems.Select(p => p.Signature));
        if (probSig != _agentSignature)
        {
            _agentSignature = probSig;
            ProblemList.ItemsSource = problems;
        }
        int total = cfg.Recipients.Count, active = cfg.Recipients.Count(r => r.Enabled);
        NoProblems.Visibility = problems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtNoProblems.Text = total == 0 ? "No agents yet. Click \"+ Add Agent\" to add the first one." : $"All {Plural(active, "active agent")} are ready.";
        var off = cfg.Recipients.Where(r => !r.Enabled).Select(r => r.Name).ToList();
        TxtTurnedOff.Text = off.Count > 0 ? $"Turned off (get no alerts): {string.Join(", ", off)}" : "";
        TxtTurnedOff.Visibility = off.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var schedules = _shell.Schedules;
        RefreshSchedules(cfg, now, schedules);
        AllClear.Visibility = needs.Count == 0 && schedules.Waiting.Count == 0 && problems.Count == 0 && lines.Count == 0 && total > 0 && !snap.Paused && settings.WakeGuardsEnabled ? Visibility.Visible : Visibility.Collapsed;
        TxtAllClear.Text = "All clear. Nothing needs you right now.";

        // At a glance: alerts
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
        TxtAlertsBig.Text = snap.Paused ? "Paused" : queued > 0 ? $"{queued} queued" : "Nothing queued";
        TxtAlertsMeta.Text = $"{Plural(folderCount, "folder")} watched · every {settings.PollIntervalSec}s · up {TimeHelper.FormatDuration(now - engine.StartedAt)}";

        // At a glance: agents
        int needLook = problems.Count(p => p.Tag is not ("QUIET HOURS" or "WAITING"));
        TxtAgentsBig.Text = total == 0 ? "None yet" : $"{active - needLook} of {active} ready";
        var agentParts = new List<string>();
        if (needLook > 0) agentParts.Add($"{needLook} need{(needLook == 1 ? "s" : "")} a check");
        if (quietNow > 0) agentParts.Add($"{quietNow} in quiet hours");
        if (off.Count > 0) agentParts.Add($"{off.Count} turned off");
        TxtAgentsMeta.Text = agentParts.Count > 0 ? string.Join(" · ", agentParts) : (total == 0 ? "Add an agent to start." : "Every active agent can be reached.");

        // At a glance: last 24 hours (the hub keeps the last 50 alerts)
        var day = snap.RecentAlerts.Where(a => a.Time >= now - 86400).ToList();
        bool capped = day.Count == snap.RecentAlerts.Count && day.Count >= 50;
        int failed = day.Count(a => a.AnyFailed || a.Blocked);
        TxtDayBig.Text = $"{day.Count}{(capped ? "+" : "")} alert{(day.Count == 1 ? "" : "s")}";
        TxtHealth.Text = day.Count == 0 ? "" : failed == 0 ? "None failed" : $"{failed} failed";
        TxtHealth.SetResourceReference(TextBlock.ForegroundProperty, failed == 0 ? "GreenBrush" : "RedBrush");
        int Count(string m) => day.Count(a => a.Recipients.Values.Any(o => o.Methods.Contains(m, StringComparer.OrdinalIgnoreCase)));
        TxtDayMeta.Text = day.Count == 0 ? "No alerts in the last day." : $"{Count("session_wake")} session · {Count("mcp_task")} MCP · {Count("email") + Count("backup_email")} email";

        // Recent activity
        var recent = snap.RecentAlerts.Take(6).Select(a => Rows.Activity(a, now)).ToList();
        var recentSig = string.Join("|", recent.Select(r => r.Signature));
        if (recentSig != _recentSignature)
        {
            _recentSignature = recentSig;
            RecentFeed.ItemsSource = recent;
        }
        TxtNoRecent.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Plural(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

    private void OnResumeClick(object sender, RoutedEventArgs e) => _shell.TogglePause();
    private void OnLimitsOnClick(object sender, RoutedEventArgs e) => _shell.SetWakeLimits(true);
    private void OnAgentsCardClick(object sender, MouseButtonEventArgs e) => _shell.Navigate("recipients");
    private void OnDayCardClick(object sender, MouseButtonEventArgs e) => _shell.Navigate("activity");
    private void OnAllAgentsClick(object sender, RoutedEventArgs e) => _shell.Navigate("recipients");

    private void OnProblemTestClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ProblemAgentVm vm) _shell.SendTestAlert(vm.Id);
    }

    private void OnProblemOpenClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ProblemAgentVm vm) _shell.OpenRecipient(vm.Id);
    }

    private void OnRecentClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ActivityRowVm vm) _shell.ShowActivity(vm.Id);
    }

    private void OnDismissWarningsClick(object sender, RoutedEventArgs e)
    {
        _shell.Engine.DismissWarnings();
        _shell.RefreshNow();
    }

    private async void OnNeedsYouSendClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not NeedsYouVm vm) return;
        if (sender is System.Windows.Controls.Button b) b.IsEnabled = false;
        var engine = _shell.Engine;
        // A wake can take several seconds, so it runs off the window's thread.
        var (ok, detail) = vm.IsHeld ? engine.ReleaseHeld(vm.Id) : await Task.Run(() => engine.Redeliver(vm.Id));
        if (!ok) System.Windows.MessageBox.Show(Window.GetWindow(this), detail, "Asterism", MessageBoxButton.OK, MessageBoxImage.Warning);
        _needsYouSignature = "";
        _shell.RefreshNow();
    }

    private async void OnRedeliverAllClick(object sender, RoutedEventArgs e)
    {
        if (_redeliveringAll) return;
        _redeliveringAll = true;
        BtnRedeliverAll.IsEnabled = false;
        var engine = _shell.Engine;
        var progress = new Progress<(int Number, int Total)>(p =>
        {
            if (!_redeliveringAll) return;
            BtnRedeliverAll.Content = $"Sending {p.Number} of {p.Total}…";
            _shell.RefreshNow();
        });
        try
        {
            var (delivered, failed) = await Task.Run(() => engine.RedeliverAll((n, total) => ((IProgress<(int, int)>)progress).Report((n, total))));
            _shell.ShowToast(failed == 0 ? $"{Plural(delivered, "alert")} delivered." : $"{delivered} delivered, {failed} still not delivered.");
        }
        finally
        {
            _redeliveringAll = false;
            BtnRedeliverAll.Content = "Redeliver all";
            BtnRedeliverAll.IsEnabled = true;
            _needsYouSignature = "";
            _shell.RefreshNow();
        }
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

    private void OnNewScheduleClick(object sender, RoutedEventArgs e) => _shell.NewSchedule(null, false);

    private string _scheduleSignature = "";

    /// <summary>
    /// The scheduled wakes that wait for the owner's OK (with the exact text, Approve, Edit and Reject), and the next
    /// few wakes. Rebuilt only when they change, so buttons don't flicker under the mouse.
    /// </summary>
    private void RefreshSchedules(HubConfig cfg, double now, ScheduleSnapshot schedules)
    {
        var engine = _shell.Engine;
        var all = schedules.Items;
        var waiting = schedules.Waiting;
        var sig = schedules.Revision + "|" + engine.Config.Revision + "|" + Math.Floor(now / 60);
        if (sig == _scheduleSignature) return;
        _scheduleSignature = sig;

        if (waiting.Count == 0) ApprovalsHost.Content = null;
        else
        {
            var list = Kit.Col(Kit.Text($"Needs you: {Plural(waiting.Count, "scheduled wake")} waiting for your OK", 13, bold: true).Margin(0, 0, 0, 4));
            foreach (var s in waiting)
            {
                var text = ScheduleText.Build(s, cfg.Settings.OwnerName);
                var head = Kit.Split(
                    Kit.Col(Kit.Text($"{s.Name} → {(s.TargetIsGroup ? "group " : "")}{ScheduleTargets.Name(cfg, s)}", 12.5, bold: true),
                        Kit.Text($"Set up by {ScheduleText.MakerLabel(s, cfg.Settings.OwnerName)} ({s.MadeVia.ToUpperInvariant()})"
                                 + (ScheduleText.EditorLabel(s, cfg.Settings.OwnerName) is { } editor ? $", changed by {editor}" : "")
                                 + $" · {ScheduleClock.Describe(s.Timing)} Eastern", 11.5, "Text3Brush")),
                    Kit.Row(
                        Kit.Btn("Approve", () => { var r = engine.ApproveSchedule(s.Id, s.Revision); _shell.ShowToast(r.Ok ? "Approved: it is active now." : r.Error); _shell.RefreshNow(); }, "BtnSmPrimary"),
                        Kit.Btn("Edit", () => _shell.EditSchedule(s)),
                        Kit.Btn("Reject", () =>
                        {
                            if (MessageBox.Show(_shell.Window, $"Reject '{s.Name}'? It is deleted and never runs.", "Reject", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                            var r = engine.DeleteSchedule(ScheduleCaller.Window, s.Id);
                            _shell.ShowToast(r.Ok ? "Rejected." : r.Error);
                            _shell.RefreshNow();
                        }, "BtnSmDanger")));
                list.Children.Add(Kit.Col(head, Kit.ExactText(text[..(text.Length - s.Prompt.Length)].TrimEnd(), s.Prompt)).Margin(0, 8, 0, 4));
            }
            ApprovalsHost.Content = Kit.Card(list, 14, "AmberLineBrush");
        }

        var upcoming = all.Where(s => s.State == "active" && s.NextRun > 0)
            .SelectMany(s => ScheduleClock.UpcomingRuns(s, now, 3, ScheduleStore.MinGapMinutes(cfg)).Where(t => t <= now + 86400).Select(t => (Time: t, S: s)))
            .OrderBy(x => x.Time).Take(5).ToList();
        var body = new StackPanel();
        foreach (var (t, s) in upcoming)
        {
            var left = Kit.Row(
                Kit.Text(Kit.When(t), 12, "AccentBrush", bold: true).Margin(0, 0, 10, 0),
                Kit.Text(s.Name, 12.5, bold: true),
                Kit.Text($"  → {(s.TargetIsGroup ? "group " : "")}{ScheduleTargets.Name(cfg, s)} · {Kit.Relative(t, now)}", 11.5, "Text3Brush"));
            body.Children.Add(Kit.Split(left, null).Margin(4, 4, 4, 4));
        }
        if (upcoming.Count == 0)
            body.Children.Add(Kit.Text(all.Count == 0 ? "No scheduled wakes yet. Use + New Scheduled Wake to wake an agent or a group at set times." : "No scheduled wakes in the next 24 hours.", 12, "Text3Brush", wrap: true).Margin(4, 4, 4, 4));
        NextWakesHost.Content = Kit.Col(
            Kit.Split(Kit.Section("Next scheduled wakes"), Kit.Btn("All schedules →", () => _shell.Navigate("schedules"), "BtnSmGhost")).Margin(0, 0, 0, 10),
            Kit.Card(body, 18));
    }

    private void OnViewAllClick(object sender, RoutedEventArgs e) => _shell.Navigate("activity");
}

/// <summary>One agent on the Now page's "Agents that need a look" list.</summary>
public sealed record ProblemAgentVm(string Id, string Name, string Provider, string Tag, string Reason)
{
    public string Signature => $"{Id}|{Tag}|{Reason}";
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
        CanAct = !a.Sending;
        SendLabel = a.Sending ? "Sending…" : IsHeld ? "Send now" : "Redeliver";
        DropLabel = IsHeld ? "Discard" : "Dismiss";
        SendTip = a.Kind == "loop" ? "Send it, and let this reply chain start counting again from zero"
            : IsHeld ? "Send it now, past the wake budget" : "Try to deliver it again now";
        DropTip = IsHeld ? "Never send it" : "Remove it from this list without sending";
        SendAutomationName = $"{SendLabel} {File} to {Recipient}";
        DropAutomationName = $"{DropLabel} {File} to {Recipient}";
        Signature = $"{Id}|{a.Kind}|{Reason}|{ToAndTime}|{a.Sending}";
    }

    public string Id { get; }
    public bool IsHeld { get; }
    public bool CanAct { get; }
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
