using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Asterism.Core;

namespace Asterism;

/// <summary>
/// The Schedules page: the next 24 hours, filters, and every scheduled wake grouped by who it wakes, each with its
/// exact text and its actions. Agents' schedules that wait for the owner's OK are shown with Approve and Reject.
/// </summary>
public sealed class SchedulesView : UserControl
{
    private IHubShell _shell = null!;
    private string _filter = "all";
    private string _search = "";
    private string _signature = "";
    private readonly StackPanel _list = new();
    private readonly Canvas _timeline = new() { Height = 58, ClipToBounds = true };
    private readonly TextBlock _timelineSub = Kit.Text("", 11.5, "Text3Brush");
    private readonly TextBlock _nowText = Kit.Text("", 11.5, "Text3Brush");
    private readonly WrapPanel _chips = new();
    private List<(double Time, string Label, bool Group)> _timelineRuns = [];

    public void Init(IHubShell shell)
    {
        _shell = shell;
        var search = new System.Windows.Controls.TextBox { Width = 220 }.Styled("SearchBox");
        Ui.SetPlaceholder(search, "Filter by agent, group or name…");
        search.TextChanged += (_, _) => { _search = search.Text.Trim(); Refresh(force: true); };

        _timeline.SizeChanged += (_, _) => DrawTimeline();
        var timelineCard = Kit.Card(Kit.Col(
            Kit.Split(Kit.Row(Kit.Text("Next 24 hours", 13.5, bold: true), _timelineSub.Margin(8, 0, 0, 0)), _nowText),
            _timeline.Margin(0, 10, 0, 0)));

        var content = Kit.Col(
            Kit.PageHeader("Schedules", "Timed wakes for agents or whole groups. The exact text each one sends is shown in full.",
                Kit.Btn("+ New Scheduled Wake", () => NewSchedule(null, false), "BtnPrimary")),
            timelineCard,
            Kit.Split(_chips, search).Margin(0, 0, 0, 14),
            _list);
        Content = Kit.Page(content);
    }

    public void NewSchedule(string? target, bool isGroup)
    {
        var w = new ScheduleEditorWindow(_shell.Engine, null, target, isGroup) { Owner = _shell.Window };
        if (w.ShowDialog() == true) { _shell.ShowToast("Scheduled wake saved."); _shell.RefreshNow(); }
    }

    private void Edit(ScheduleConfig s, bool duplicate)
    {
        var w = new ScheduleEditorWindow(_shell.Engine, s, duplicate: duplicate) { Owner = _shell.Window };
        if (w.ShowDialog() == true) { _shell.ShowToast(duplicate ? "Copy saved." : "Changes saved."); _shell.RefreshNow(); }
    }

    public void Refresh() => Refresh(false);

    private void Refresh(bool force)
    {
        if (_shell is null) return;
        var engine = _shell.Engine;
        var cfg = engine.Config.Data;
        var all = engine.Schedules.All();
        var now = TimeHelper.UnixNow();
        var sig = JsonSerializer.Serialize(all) + "|" + _shell.Engine.Config.Revision + "|" + _filter + "|" + _search + "|" + Math.Floor(now / 60);
        if (!force && sig == _signature) return;
        _signature = sig;

        // Filters
        int Count(string f) => all.Count(s => Matches(s, f));
        _chips.Children.Clear();
        foreach (var (key, label) in new[] { ("all", "All"), ("group", "Group wakes"), ("active", "Active"), ("waiting", "Waiting for OK"), ("paused", "Paused"), ("ended", "Ended") })
        {
            var n = Count(key);
            if (n == 0 && key != "all" && key != _filter) continue;
            var chip = Kit.Chip($"{label} ({n})", "schedFilter", _filter == key, () => { _filter = key; Refresh(force: true); });
            if (key == "waiting" && n > 0) chip.Brush(Control.ForegroundProperty, "AmberBrush");
            _chips.Children.Add(chip);
        }

        // Timeline
        _timelineRuns = all.Where(s => s.State == "active")
            .SelectMany(s => ScheduleClock.NextRuns(s.Timing, now, 48).Where(t => t <= now + 86400)
                .Select(t => (t, $"{Kit.When(t)} · {s.Name} → {(s.TargetIsGroup ? "group " : "")}{ScheduleTargets.Name(cfg, s)}", s.TargetIsGroup)))
            .ToList();
        var targets = all.Where(s => s.State == "active").Select(s => (s.TargetIsGroup, s.Target)).Distinct().ToList();
        _timelineSub.Text = $"· {_timelineRuns.Count} upcoming wake{(_timelineRuns.Count == 1 ? "" : "s")}" +
                            (targets.Count > 0 ? " (" + Plural(targets.Count(t => t.TargetIsGroup), "group") + ", " + Plural(targets.Count(t => !t.TargetIsGroup), "agent") + ")" : "");
        _nowText.Text = "Now: " + TimeHelper.FromUnixSecondsEastern(now).ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture) + " Eastern";
        DrawTimeline();

        // Cards, grouped by who they wake
        _list.Children.Clear();
        var shown = all.Where(s => Matches(s, _filter) && MatchesSearch(s, cfg)).ToList();
        if (all.Count == 0)
        {
            _list.Children.Add(Kit.Card(Kit.Col(
                Kit.Text("No scheduled wakes yet.", 13, bold: true),
                Kit.Desc("A scheduled wake wakes an agent, or every active member of a group, at the times you choose with a prompt you write. " +
                         "Agents can also set up their own through the local API or the MCP connector; you see the exact text and approve them first."),
                Kit.Row(Kit.Btn("+ New Scheduled Wake", () => NewSchedule(null, false), "BtnSmPrimary")).Margin(0, 10, 0, 0))));
            return;
        }
        if (shown.Count == 0)
        {
            _list.Children.Add(Kit.Desc("Nothing matches this filter."));
            return;
        }
        foreach (var grp in shown.GroupBy(s => (s.TargetIsGroup, Name: ScheduleTargets.Name(cfg, s))).OrderByDescending(g => g.Key.TargetIsGroup).ThenBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase))
        {
            _list.Children.Add(TargetHeader(cfg, grp.Key.TargetIsGroup, grp.Key.Name, all));
            foreach (var s in grp.OrderBy(s => s.State == "waiting" ? 0 : s.State == "active" ? 1 : 2).ThenBy(s => s.NextRun))
                _list.Children.Add(ScheduleCard(cfg, s, now));
        }
    }

    private static bool Matches(ScheduleConfig s, string f) => f switch
    {
        "group" => s.TargetIsGroup,
        "active" or "waiting" or "paused" or "ended" => s.State == f,
        _ => true
    };

    private bool MatchesSearch(ScheduleConfig s, HubConfig cfg) =>
        _search.Length == 0 || s.Name.Contains(_search, StringComparison.OrdinalIgnoreCase)
                            || ScheduleTargets.Name(cfg, s).Contains(_search, StringComparison.OrdinalIgnoreCase)
                            || s.MadeBy.Contains(_search, StringComparison.OrdinalIgnoreCase)
                            || s.Prompt.Contains(_search, StringComparison.OrdinalIgnoreCase);

    private UIElement TargetHeader(HubConfig cfg, bool isGroup, string name, List<ScheduleConfig> all)
    {
        int n = all.Count(s => s.State != "ended" && s.TargetIsGroup == isGroup && s.Target.Equals(name, StringComparison.OrdinalIgnoreCase));
        string sub;
        if (isGroup && cfg.Groups.FirstOrDefault(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } g)
        {
            var active = g.Members.Where(g.IsActiveMember).ToList();
            var paused = g.Members.Except(active, StringComparer.OrdinalIgnoreCase).ToList();
            sub = $"Wakes active members ({(active.Count == 0 ? "none" : string.Join(", ", active))})" + (paused.Count > 0 ? $" · skips paused ({string.Join(", ", paused)})" : "");
        }
        else if (!isGroup && cfg.Recipients.FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } r)
            sub = $"{r.Provider} · {n} schedule{(n == 1 ? "" : "s")} (of {cfg.Settings.ScheduleMaxPerTarget} max)";
        else sub = isGroup ? "This group no longer exists" : "This agent no longer exists";
        var title = Kit.Text(isGroup ? "Group: " + name : name, 13.5, bold: true);
        title.Cursor = System.Windows.Input.Cursors.Hand;
        title.MouseLeftButtonUp += (_, _) =>
        {
            if (isGroup) { var id = cfg.Groups.FirstOrDefault(x => x.Name == name)?.Id; if (id is not null) _shell.OpenGroup(id); }
            else { var id = cfg.Recipients.FirstOrDefault(x => x.Name == name)?.Id; if (id is not null) _shell.OpenRecipient(id); }
        };
        return Kit.Row(title, Kit.Text(sub, 11.5, "Text3Brush").Margin(10, 0, 0, 0)).Margin(0, 6, 0, 8);
    }

    private UIElement ScheduleCard(HubConfig cfg, ScheduleConfig s, double now)
    {
        var engine = _shell.Engine;
        var owner = cfg.Settings.OwnerName;
        var pills = new List<UIElement> { Kit.Text(s.Name, 13.5, bold: true).Margin(0, 0, 8, 0) };
        if (s.TargetIsGroup && ScheduleTargets.Group(cfg, s) is { } g)
            pills.Add(Kit.Pill($"Group · {g.Members.Count(g.IsActiveMember)} active", "accent"));
        pills.Add(s.State switch
        {
            "active" => Kit.Pill("Active", "green"),
            "waiting" => Kit.Pill("Waiting for your OK", "amber"),
            "paused" => Kit.Pill("Paused", "amber"),
            _ => Kit.Pill("Ended")
        });
        pills.Add(Kit.Pill("Set up by " + ScheduleText.MakerLabel(s, owner) + (s.MadeVia is "api" or "mcp" ? $" ({s.MadeVia.ToUpperInvariant()})" : "")));
        if (s.State == "active" && s.NextRun > 0) pills.Add(Kit.Pill($"Next: {Kit.When(s.NextRun)} ({Kit.Relative(s.NextRun, now)})", "accent"));

        var actions = new List<UIElement>();
        if (s.State == "waiting")
        {
            actions.Add(Kit.Btn("Approve", () => Act(engine.ApproveSchedule(s.Id), "Approved: it is active now."), "BtnSmPrimary"));
            actions.Add(Kit.Btn("Edit", () => Edit(s, false)));
            actions.Add(Kit.Btn("Reject", () => Delete(s, reject: true), "BtnSmDanger"));
        }
        else
        {
            if (s.State != "ended") actions.Add(Kit.Btn("▶ Run now", () => RunNow(s), tip: "Send it once now. Quiet hours and wake limits don't apply to a run you start."));
            if (s.State == "active") actions.Add(Kit.Btn("Pause", () => Act(engine.SetSchedulePaused(ScheduleCaller.Window, s.Id, true), "Paused.")));
            if (s.State == "paused") actions.Add(Kit.Btn("Resume", () => Act(engine.SetSchedulePaused(ScheduleCaller.Window, s.Id, false), "Resumed.")));
            actions.Add(Kit.Btn("Edit", () => Edit(s, false)));
            actions.Add(Kit.Btn("Duplicate", () => Edit(s, true)));
            actions.Add(Kit.Btn("Delete", () => Delete(s, reject: false), "BtnSmGhost"));
        }

        var last = s.LastRun;
        var detail = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        void Field(string label, string value, string brush = "Text2Brush")
        {
            detail.Children.Add(Kit.Text(label + ": ", 11.5, "Text3Brush", bold: true));
            detail.Children.Add(Kit.Text(value, 11.5, brush).Margin(0, 0, 16, 0));
        }
        Field("When", ScheduleClock.Describe(s.Timing) + " Eastern");
        Field("If asleep", s.IfMissed == "once" ? "Run once when back" : "Skip missed");
        if (s.MaxRuns > 0) Field("Runs", $"{s.RunCount} of {s.MaxRuns}");
        if (s.EndAt > 0) Field("Ends", Kit.When(s.EndAt));
        if (last is not null)
            Field("Last run", $"{Kit.When(last.Time)} · {LastRunWords(last)}", last.Outcome is "delivered" ? "GreenBrush" : last.Outcome is "failed" ? "RedBrush" : "AmberBrush");
        else Field("Last run", "never");

        var text = ScheduleText.Build(s, owner);
        var fixedPart = text[..(text.Length - s.Prompt.Length)].TrimEnd();
        var body = Kit.Col(
            Kit.Split(Kit.Wrap(pills), Kit.Row([.. actions])),
            detail,
            Kit.ExactText(fixedPart, s.Prompt));
        return Kit.Card(body, 10, s.State == "waiting" ? "AmberLineBrush" : s.TargetIsGroup ? "AccentLineBrush" : null);
    }

    private static string LastRunWords(ScheduleRun r) => r.Outcome switch
    {
        "delivered" => "Delivered" + (r.Manual ? " (run now)" : "") + (r.Detail.Length > 0 ? $": {r.Detail}" : ""),
        "partly" => "Partly delivered: " + r.Detail,
        "failed" => "Failed: " + r.Detail,
        "skipped" => "Skipped: " + r.Detail,
        _ => r.Outcome
    };

    private void Act((bool Ok, string Error) result, string done)
    {
        _shell.ShowToast(result.Ok ? done : result.Error);
        Refresh(force: true);
    }

    private void RunNow(ScheduleConfig s)
    {
        var (ok, detail) = _shell.Engine.RunScheduleNow(ScheduleCaller.Window, s.Id);
        _shell.ShowToast(ok ? $"Sent: {detail}" : detail);
        Refresh(force: true);
    }

    private void Delete(ScheduleConfig s, bool reject)
    {
        var q = reject ? $"Reject '{s.Name}'? It is deleted and never runs." : $"Delete the scheduled wake '{s.Name}'?";
        if (System.Windows.MessageBox.Show(_shell.Window, q, reject ? "Reject" : "Delete", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Act(_shell.Engine.DeleteSchedule(ScheduleCaller.Window, s.Id), reject ? "Rejected." : "Deleted.");
    }

    /// <summary>A strip from now to 24 hours ahead, with a tick every 3 hours and a mark for each run.</summary>
    private void DrawTimeline()
    {
        _timeline.Children.Clear();
        double w = _timeline.ActualWidth;
        if (w < 50) return;
        var now = TimeHelper.UnixNow();
        var start = TimeHelper.FromUnixSecondsEastern(now);
        var axis = new Rectangle { Width = w, Height = 1 }.Brush(Shape.FillProperty, "LineBrush");
        Canvas.SetTop(axis, 30);
        _timeline.Children.Add(axis);
        var firstTick = start.Date.AddHours(Math.Ceiling(start.TimeOfDay.TotalHours / 3) * 3);
        for (var t = firstTick; t < start.AddHours(24); t = t.AddHours(3))
        {
            double x = (TimeHelper.EasternToUnix(t) - now) / 86400 * w;
            var tick = new Rectangle { Width = 1, Height = 8 }.Brush(Shape.FillProperty, "LineStrongBrush");
            Canvas.SetLeft(tick, x);
            Canvas.SetTop(tick, 26);
            _timeline.Children.Add(tick);
            var label = Kit.Text(t.ToString("h tt", System.Globalization.CultureInfo.InvariantCulture), 10, "Text3Brush");
            Canvas.SetLeft(label, Math.Min(Math.Max(0, x - 12), w - 34));
            Canvas.SetTop(label, 38);
            _timeline.Children.Add(label);
        }
        foreach (var (run, label, group) in _timelineRuns)
        {
            double x = (run - now) / 86400 * w;
            var dot = new Ellipse { Width = 9, Height = 9, ToolTip = label }.Brush(Shape.FillProperty, group ? "GreenBrush" : "AccentBrush");
            Canvas.SetLeft(dot, x - 4.5);
            Canvas.SetTop(dot, 26);
            _timeline.Children.Add(dot);
        }
        if (_timelineRuns.Count == 0)
        {
            var none = Kit.Text("No wakes in the next 24 hours.", 11.5, "Text3Brush");
            Canvas.SetLeft(none, 0);
            Canvas.SetTop(none, 6);
            _timeline.Children.Add(none);
        }
    }
    private static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";
}
