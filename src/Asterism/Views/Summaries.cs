using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Asterism.Core;
using TextBox = System.Windows.Controls.TextBox;

namespace Asterism;

/// <summary>
/// The Summary tabs: everything about one agent or one group on one screen, from the saved settings, with an Edit
/// link on each card to the place it is changed.
/// </summary>
internal static class Summaries
{
    /// <summary>A folder as people read it: the part under the hub folder when it is inside it, otherwise the whole path.</summary>
    public static string FolderName(HubConfig cfg, string path)
    {
        var root = cfg.Settings.FeedbackRoot;
        if (!string.IsNullOrEmpty(root) && path.StartsWith(root.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return path[(root.TrimEnd('\\', '/').Length + 1)..].Replace('\\', '/');
        return path;
    }

    private static Border SummaryCard(string title, Action? edit, string editText, params UIElement[] body)
    {
        var head = Kit.Split(Kit.Section(title), edit is null ? null : Kit.Btn(editText, edit, "BtnSmGhost"));
        var col = Kit.Col(head.Margin(0, 0, 0, 8));
        foreach (var b in body) col.Children.Add(b);
        return Kit.Card(col, 12);
    }

    private static UIElement Line(string label, string value, string brush = "TextBrush")
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var l = Kit.Text(label, 12, "Text3Brush");
        var v = Kit.Text(value, 12, brush, wrap: true);
        Grid.SetColumn(v, 1);
        g.Children.Add(l);
        g.Children.Add(v);
        return g;
    }

    private static Grid TwoColumns(UIElement a, UIElement b)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(b, 2);
        g.Children.Add(a);
        g.Children.Add(b);
        return g;
    }

    public static string AccessWords(ConnectorAccess c)
    {
        if (c.KeyHash.Length == 0 || !c.Enabled) return "No access: can't connect to Asterism";
        var doors = string.Join(" + ", new[] { c.UseMcp ? "MCP" : null, c.UseApi ? "API" : null }.Where(x => x is not null));
        return (c.FullControl ? "Full control" : "Limited") + (doors.Length > 0 ? " · " + doors : "");
    }

    // ----- Agent ---------------------------------------------------------------------------------------

    /// <summary>The agent Summary tab. <paramref name="goTab"/> opens one of the agent's other tabs.</summary>
    public static UIElement Agent(IHubShell shell, RecipientConfig r, Action<string> goTab)
    {
        var engine = shell.Engine;
        var cfg = engine.Config.Data;
        var now = TimeHelper.UnixNow();

        // How it's woken
        var d = r.Delivery;
        var how = new List<UIElement>();
        if (d.SessionWake.Enabled) how.Add(Line("Session wake", d.SessionWake.Target.Length > 0 ? d.SessionWake.Target : "on (no session chosen yet)"));
        if (d.McpTask.Enabled) how.Add(Line("MCP task", d.McpTask.ServerUrl.Length > 0 ? d.McpTask.ServerUrl : "on"));
        if (d.Email.Enabled) how.Add(Line("Email", d.Email.Address.Length > 0 ? d.Email.Address : "on (no address yet)"));
        if ((d.SessionWake.Enabled && d.SessionWake.BackupEmailOnFailure) || (d.McpTask.Enabled && d.McpTask.BackupEmailOnFailure))
            how.Add(Line("Backup", "Email if the wake fails"));
        if (how.Count == 0) how.Add(Kit.Text("No way to reach it is turned on, so it gets no alerts.", 12, "AmberBrush", wrap: true));
        how.Add(Line("Quiet hours", r.QuietHours.Enabled ? $"{r.QuietHours.Start}–{r.QuietHours.End} (alerts wait)" : "Off"));
        how.Add(Line("Batching", r.Batching.Enabled ? $"Every {r.Batching.Minutes} min" : "Off: alerts go right away"));
        if (!r.Enabled) how.Insert(0, Kit.Text("Turned off: it gets no alerts at all.", 12, "AmberBrush", wrap: true));
        var howCard = SummaryCard("How it's woken", () => goTab("delivery"), "Edit →", [.. how]);

        // Permissions
        var c = r.Connector;
        var perm = new List<UIElement> { Line("Access", AccessWords(c)) };
        if (c.KeyHash.Length > 0)
        {
            var last = engine.LastConnected(r.Name);
            perm.Add(Line("Key", "ast_…" + c.KeyHint));
            perm.Add(Line("Last connected", last is { } t ? Kit.Relative(t, now) : "not yet"));
            perm.Add(Line("Schedules", c.NeedsScheduleOk(cfg.Settings) ? "Ones it makes wait for your OK" : "Ones it makes start at once"));
        }
        var permCard = SummaryCard("Permissions (API / MCP)", () => shell.Navigate("permissions"), "Open Permissions →", [.. perm]);

        // Folders and why
        var folders = new StackPanel();
        var effective = GroupRouting.EffectiveFolders(cfg, r);
        var primary = r.ExtraFolders.FirstOrDefault();
        foreach (var f in effective)
        {
            var reasons = new List<UIElement>();
            if (f.IsOwn)
            {
                bool isPrimary = primary is not null && ConfigStore.NormalizeFolderPath(primary, cfg.Settings.FeedbackRoot).Equals(f.Path, StringComparison.OrdinalIgnoreCase);
                bool isExtra = r.ExtraFolders.Any(x => ConfigStore.NormalizeFolderPath(x, cfg.Settings.FeedbackRoot).Equals(f.Path, StringComparison.OrdinalIgnoreCase));
                reasons.Add(Kit.Pill(isPrimary ? "★ Own inbox" : isExtra ? "Own folder" : "Followed directly", isPrimary ? "accent" : ""));
            }
            foreach (var g in f.Groups) reasons.Add(Kit.Pill("via group " + g, "green"));
            var rule = AlertRule.For(cfg, r, f.Path, now);
            var ruleText = rule.Note.Length > 0 ? char.ToUpperInvariant(rule.Note[0]) + rule.Note[1..] : "App limits · " + (rule.Batch ? $"batched every {rule.BatchMinutes} min" : "sent right away");
            folders.Children.Add(Kit.Col(
                Kit.Split(Kit.Mono(FolderName(cfg, f.Path), 12, "TextBrush", false), Kit.Wrap(reasons)),
                Kit.Text(ruleText, 11, rule.Note.Length > 0 ? "AmberBrush" : "Text3Brush")).Margin(0, 3, 0, 5));
        }
        foreach (var g in cfg.Groups.Where(g => g.HasMember(r.Name) && !g.IsActiveMember(r.Name)))
            foreach (var p in g.Folders)
                folders.Children.Add(Kit.Split(Kit.Mono(FolderName(cfg, p), 12, "Text3Brush", false), Kit.Pill($"Paused in group {g.Name}", "amber")).Margin(0, 3, 0, 5));
        if (folders.Children.Count == 0) folders.Children.Add(Kit.Text("It follows no folders yet, so no notes alert it.", 12, "AmberBrush", wrap: true));
        var folderCard = SummaryCard("Every folder it gets alerts for, and why", () => goTab("folders"), "Edit →", folders);

        // Schedules
        var schedules = engine.Schedules.All().Where(s => s.State != "ended" && (
            (!s.TargetIsGroup && ScheduleTargets.Name(cfg, s).Equals(r.Name, StringComparison.OrdinalIgnoreCase)) ||
            (s.TargetIsGroup && ScheduleTargets.Group(cfg, s)?.HasMember(r.Name) == true))).ToList();
        var sched = new StackPanel();
        foreach (var s in schedules.OrderBy(s => s.NextRun)) sched.Children.Add(ScheduleLine(cfg, s, r.Name));
        if (schedules.Count == 0) sched.Children.Add(Kit.Text("No scheduled wakes.", 12, "Text3Brush"));
        sched.Children.Add(Kit.Row(Kit.Btn("+ Schedule Wake", () => shell.NewSchedule(r.Name, false), "BtnSm")).Margin(0, 8, 0, 0));
        var schedCard = SummaryCard("Scheduled wakes", () => goTab("schedules"), "Edit →", sched);

        return Kit.Col(TwoColumns(howCard, permCard), folderCard, schedCard);
    }

    /// <summary>One schedule in a Summary: name, who it wakes, when, next run and state.</summary>
    public static UIElement ScheduleLine(HubConfig cfg, ScheduleConfig s, string? forAgent = null)
    {
        var who = s.TargetIsGroup ? $"group {ScheduleTargets.Name(cfg, s)}" + (forAgent is not null && ScheduleTargets.Group(cfg, s)?.IsActiveMember(forAgent) == false ? " (paused here: skipped)" : "") : "";
        var state = s.State switch
        {
            "active" => Kit.Pill("Next: " + Kit.When(s.NextRun), "accent"),
            "waiting" => Kit.Pill("Waiting for your OK", "amber"),
            "paused" => Kit.Pill("Paused", "amber"),
            _ => Kit.Pill("Ended")
        };
        var text = Kit.Col(
            Kit.Row(Kit.Text(s.Name, 12.5, bold: true), Kit.Text("  " + ScheduleClock.Describe(s.Timing) + (who.Length > 0 ? " · " + who : "") + " · set up by " + ScheduleText.MakerLabel(s, cfg.Settings.OwnerName), 11.5, "Text3Brush")),
            Kit.Text(s.Prompt, 11.5, "Text2Brush"));
        return Kit.Split(text, state).Margin(0, 3, 0, 6);
    }

    // ----- Group ---------------------------------------------------------------------------------------

    /// <summary>The group Summary tab: alert rules, folders, members and schedules.</summary>
    public static UIElement Group(IHubShell shell, GroupConfig g, Action editFoldersAndMembers, Action changed)
    {
        var engine = shell.Engine;
        var cfg = engine.Config.Data;

        // Members
        var members = new StackPanel();
        foreach (var name in g.Members)
        {
            var r = cfg.Recipients.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            bool active = g.IsActiveMember(name);
            var left = Kit.Row(
                new PlatformAvatar { Provider = r?.Provider ?? "", Size = 22, Margin = new Thickness(0, 0, 8, 0) },
                Kit.Col(Kit.Text(name, 12.5, bold: true),
                Kit.Text((r is null ? "unknown agent" : !r.Enabled ? "turned off" : active ? $"gets this group's {g.Folders.Count} folder{(g.Folders.Count == 1 ? "" : "s")}" : "gets nothing from this group"), 11.5, "Text3Brush")));
            left.Cursor = System.Windows.Input.Cursors.Hand;
            if (r is not null) left.MouseLeftButtonUp += (_, _) => shell.OpenRecipient(r.Id);
            var right = Kit.Row(
                Kit.Pill(r is null ? "" : AccessWords(r.Connector).Split(':')[0]),
                active ? Kit.Pill("Active", "green") : Kit.Pill("Paused here", "amber"));
            members.Children.Add(Kit.Split(left, right).Margin(0, 3, 0, 3));
        }
        if (g.Members.Count == 0) members.Children.Add(Kit.Text("No members yet.", 12, "AmberBrush"));
        var memberCard = SummaryCard($"Members ({g.Members.Count(g.IsActiveMember)} active of {g.Members.Count})", editFoldersAndMembers, "Edit members →", members);

        var folders = new StackPanel();
        foreach (var f in g.Folders) folders.Children.Add(Kit.Mono(FolderName(cfg, ConfigStore.NormalizeFolderPath(f, cfg.Settings.FeedbackRoot)), 12, "TextBrush", false).Margin(0, 2, 0, 2));
        if (g.Folders.Count == 0) folders.Children.Add(Kit.Text("No folders yet, so this group sends no alerts.", 12, "AmberBrush", wrap: true));
        var folderCard = SummaryCard("Group folders", editFoldersAndMembers, "Edit folders →", folders);

        var schedules = engine.Schedules.All().Where(s => s.State != "ended" && (
            (s.TargetIsGroup && ScheduleTargets.Group(cfg, s)?.Id == g.Id) ||
            (!s.TargetIsGroup && g.HasMember(ScheduleTargets.Name(cfg, s))))).OrderByDescending(s => s.TargetIsGroup).ThenBy(s => s.NextRun).ToList();
        var sched = new StackPanel();
        foreach (var s in schedules) sched.Children.Add(ScheduleLine(cfg, s));
        if (schedules.Count == 0) sched.Children.Add(Kit.Text("No scheduled wakes for this group or its members.", 12, "Text3Brush"));
        sched.Children.Add(Kit.Row(Kit.Btn("+ Schedule Group Wake", () => shell.NewSchedule(g.Name, true), "BtnSm")).Margin(0, 8, 0, 0));
        var schedCard = SummaryCard("Scheduled wakes (group and members)", () => shell.Navigate("schedules"), "Open Schedules →", sched);

        return Kit.Col(AlertRulesCard(shell, g, changed), memberCard, folderCard, schedCard);
    }

    /// <summary>
    /// The group's Alert rules card: wake limits and email batching for alerts from this group's folders, each a
    /// plain three-way choice with optional numbers and an optional end time.
    /// </summary>
    private static Border AlertRulesCard(IHubShell shell, GroupConfig g, Action changed)
    {
        var cfg = shell.Engine.Config.Data;
        var s = cfg.Settings;
        var rules = g.AlertRules;
        var c = CultureInfo.InvariantCulture;
        var now = TimeHelper.UnixNow();
        bool Save(Action<GroupAlertRules> change)
        {
            bool ok = shell.UpdateConfig(h => change(h.Groups.First(x => x.Id == g.Id).AlertRules));
            if (ok) changed();
            return ok;
        }
        static string Until(double t) => t > 0 ? TimeHelper.FromUnixSecondsEastern(t).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
        static bool ReadUntil(string text, out double value)
        {
            value = 0;
            if (text.Trim().Length == 0) return true;
            if (!DateTime.TryParseExact(text.Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) return false;
            value = TimeHelper.EasternToUnix(dt);
            return true;
        }

        // Wake limits
        var wakeMode = rules.WakeMode;
        var perHour = new TextBox { Width = 60, Text = rules.WakesPerHour.ToString(c) };
        var perDay = new TextBox { Width = 60, Text = rules.WakesPerDay.ToString(c) };
        var hops = new TextBox { Width = 60, Text = rules.RepliesInARow.ToString(c) };
        var wakeUntil = new TextBox { Width = 140, Text = Until(rules.WakeUntil) };
        Ui.SetPlaceholder(wakeUntil, "no end");
        var customWake = Kit.Col(
            Kit.Row(Kit.Text("Per agent:", 12, "Text2Brush"), perHour.Margin(8, 0, 6, 0), Kit.Text("an hour,", 12, "Text2Brush"),
                perDay.Margin(8, 0, 6, 0), Kit.Text("a day ·", 12, "Text2Brush"), hops.Margin(8, 0, 6, 0), Kit.Text("replies in a row", 12, "Text2Brush")),
            Kit.Text("0 means no limit.", 11, "Text3Brush")).Margin(0, 8, 0, 0);
        var wakeUntilRow = Kit.Row(Kit.Text("Until (optional, Eastern)", 12, "Text2Brush"), wakeUntil.Margin(8, 0, 8, 0),
            Kit.Btn("Apply", () =>
            {
                if (!ReadUntil(wakeUntil.Text, out var u)) { shell.ShowToast("Write the time as yyyy-MM-dd HH:mm, or leave it empty."); return; }
                if (!int.TryParse(perHour.Text, NumberStyles.Integer, c, out var ph) || !int.TryParse(perDay.Text, NumberStyles.Integer, c, out var pd) || !int.TryParse(hops.Text, NumberStyles.Integer, c, out var hp))
                { shell.ShowToast("Write the limits as whole numbers."); return; }
                if (Save(r => { r.WakeMode = wakeMode; r.WakesPerHour = ph; r.WakesPerDay = pd; r.RepliesInARow = hp; r.WakeUntil = u; }))
                    shell.ShowToast("Wake limits saved for " + g.Name + ".");
            })).Margin(0, 8, 0, 0);
        customWake.Visibility = wakeMode == "custom" ? Visibility.Visible : Visibility.Collapsed;
        wakeUntilRow.Visibility = wakeMode == "app" ? Visibility.Collapsed : Visibility.Visible;
        void PickWake(string m)
        {
            wakeMode = m;
            customWake.Visibility = m == "custom" ? Visibility.Visible : Visibility.Collapsed;
            wakeUntilRow.Visibility = m == "app" ? Visibility.Collapsed : Visibility.Visible;
            if (m != "custom" && Save(r => { r.WakeMode = m; if (m == "app") r.WakeUntil = 0; }))
                shell.ShowToast(m == "off" ? $"Wake limits are off for {g.Name}'s folders." : $"{g.Name} uses the app's wake limits.");
        }
        var wakeSection = Kit.Col(
            Kit.Split(Kit.Col(Kit.Text("Wake limits", 12.5, bold: true),
                    Kit.Text($"App limits now: {(s.WakeGuardsEnabled ? $"{s.WakeLimitPerHour} an hour, {s.WakeLimitPerDay} a day per agent" : "off (sidebar switch)")}", 11, "Text3Brush")),
                Kit.Row(Kit.Seg("App limits", "wm" + g.Id, wakeMode == "app", () => PickWake("app")),
                    Kit.Seg("Off here", "wm" + g.Id, wakeMode == "off", () => PickWake("off")),
                    Kit.Seg("Custom", "wm" + g.Id, wakeMode == "custom", () => PickWake("custom")))),
            customWake, wakeUntilRow);
        if (rules.WakeMode != "app" && rules.EffectiveWakeMode(now) == "app")
            wakeSection.Children.Add(Kit.Text("Its end time has passed, so the app's limits apply again.", 11, "Text3Brush").Margin(0, 4, 0, 0));

        // Email batching
        var batchMode = rules.BatchMode;
        var minutes = new TextBox { Width = 60, Text = rules.BatchMinutes.ToString(c) };
        var batchUntil = new TextBox { Width = 140, Text = Until(rules.BatchUntil) };
        Ui.SetPlaceholder(batchUntil, "no end");
        var customBatch = Kit.Row(Kit.Text("Every", 12, "Text2Brush"), minutes.Margin(8, 0, 6, 0), Kit.Text("minutes", 12, "Text2Brush")).Margin(0, 8, 0, 0);
        var batchUntilRow = Kit.Row(Kit.Text("Until (optional, Eastern)", 12, "Text2Brush"), batchUntil.Margin(8, 0, 8, 0),
            Kit.Btn("Apply", () =>
            {
                if (!ReadUntil(batchUntil.Text, out var u)) { shell.ShowToast("Write the time as yyyy-MM-dd HH:mm, or leave it empty."); return; }
                if (!int.TryParse(minutes.Text, NumberStyles.Integer, c, out var mins)) { shell.ShowToast("Write the minutes as a whole number."); return; }
                if (Save(r => { r.BatchMode = batchMode; r.BatchMinutes = mins; r.BatchUntil = u; }))
                    shell.ShowToast("Batching saved for " + g.Name + ".");
            })).Margin(0, 8, 0, 0);
        customBatch.Visibility = batchMode == "custom" ? Visibility.Visible : Visibility.Collapsed;
        batchUntilRow.Visibility = batchMode == "agent" ? Visibility.Collapsed : Visibility.Visible;
        void PickBatch(string m)
        {
            batchMode = m;
            customBatch.Visibility = m == "custom" ? Visibility.Visible : Visibility.Collapsed;
            batchUntilRow.Visibility = m == "agent" ? Visibility.Collapsed : Visibility.Visible;
            if (m != "custom" && Save(r => { r.BatchMode = m; if (m == "agent") r.BatchUntil = 0; }))
                shell.ShowToast(m == "now" ? $"Alerts from {g.Name}'s folders go right away." : $"{g.Name} uses each agent's own batching.");
        }
        int sent = shell.Engine.EmailPlugin.SentLastDay();
        var batchSection = Kit.Col(
            Kit.Split(Kit.Col(Kit.Text("Email batching", 12.5, bold: true),
                    Kit.Text(s.EmailLimitPerDay > 0 ? $"{sent} of {s.EmailLimitPerDay} AgentMail emails sent in the last 24 hours. Past the limit, emails wait (and show in Activity)." : $"{sent} AgentMail emails sent in the last 24 hours.", 11, "Text3Brush", wrap: true)),
                Kit.Row(Kit.Seg("Agent's own", "bm" + g.Id, batchMode == "agent", () => PickBatch("agent")),
                    Kit.Seg("Send right away", "bm" + g.Id, batchMode == "now", () => PickBatch("now")),
                    Kit.Seg("Custom", "bm" + g.Id, batchMode == "custom", () => PickBatch("custom")))),
            customBatch, batchUntilRow).Margin(0, 14, 0, 0);

        var badges = rules.Badges(now);
        var head = Kit.Split(Kit.Row(Kit.Section("Alert rules"), Kit.Wrap(badges.Select(b => (UIElement)Kit.Pill(b, "amber").Margin(8, 0, 0, 0)))), null);
        return Kit.Card(Kit.Col(head.Margin(0, 0, 0, 4),
            Kit.Desc("For alerts from this group's folders, to its active members. When an agent is in several groups that share a folder, the most generous rule wins. The sidebar's Wake limits switch still turns limits off everywhere.").Margin(0, 0, 0, 12),
            wakeSection, batchSection), 12, badges.Count > 0 ? "AmberLineBrush" : null);
    }
}
