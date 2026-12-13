using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Asterism.Core;
using TextBox = System.Windows.Controls.TextBox;

namespace Asterism;

/// <summary>
/// New Scheduled Wake, and editing one: who to wake, when, the prompt, and a live preview of the exact text sent,
/// the next runs and who will be woken. Saving goes through the engine's one rule set (AsterismEngine.SaveSchedule).
/// </summary>
public sealed class ScheduleEditorWindow : Window
{
    private readonly AsterismEngine _engine;
    private readonly string? _id;
    private readonly ScheduleConfig _draft;

    private readonly TextBox _name = new();
    private readonly TextBox _prompt = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _at = new() { Width = 160 };
    private readonly TextBox _every = new() { Width = 70 };
    private readonly TextBox _winStart = new() { Width = 70 };
    private readonly TextBox _winEnd = new() { Width = 70 };
    private readonly TextBox _times = new() { Width = 220 };
    private readonly TextBox _maxRuns = new() { Width = 70 };
    private readonly TextBox _endAt = new() { Width = 160 };
    private readonly ContentControl _targetPick = new();
    private readonly StackPanel _whenFields = new();
    private readonly StackPanel _preview = new();
    private readonly TextBlock _error = Kit.Text("", 12, "RedBrush", wrap: true);
    private bool _loading = true;

    /// <summary>Opens the editor. <paramref name="existing"/> null makes a new schedule; <paramref name="target"/> and
    /// <paramref name="targetIsGroup"/> preselect who to wake for a new one.</summary>
    public ScheduleEditorWindow(AsterismEngine engine, ScheduleConfig? existing, string? target = null, bool targetIsGroup = false, bool duplicate = false)
    {
        _engine = engine;
        var cfg = engine.Config.Data;
        _id = existing is null || duplicate ? null : existing.Id;
        _draft = existing is null
            ? new ScheduleConfig
            {
                Target = target ?? (targetIsGroup ? cfg.Groups.FirstOrDefault()?.Name : cfg.Recipients.FirstOrDefault()?.Name) ?? "",
                TargetIsGroup = targetIsGroup,
                Timing = new ScheduleTiming { Kind = "daily", Times = ["09:00"] }
            }
            : new ScheduleConfig
            {
                Name = duplicate ? existing.Name + " (copy)" : existing.Name,
                Target = ScheduleTargets.Name(cfg, existing),
                TargetId = existing.TargetId,
                TargetIsGroup = existing.TargetIsGroup,
                // A changed schedule keeps counting its runs; an ended one starts again from zero.
                RunCount = duplicate || existing.State == "ended" ? 0 : existing.RunCount,
                Timing = new ScheduleTiming
                {
                    Kind = existing.Timing.Kind, At = existing.Timing.At, EveryMinutes = existing.Timing.EveryMinutes,
                    WindowStart = existing.Timing.WindowStart, WindowEnd = existing.Timing.WindowEnd, Times = [.. existing.Timing.Times]
                },
                Prompt = existing.Prompt, IfMissed = existing.IfMissed, MaxRuns = existing.MaxRuns, EndAt = existing.EndAt
            };

        Title = _id is null ? "New Scheduled Wake" : "Edit Scheduled Wake";
        Width = 760;
        Height = 720;
        MinWidth = 640;
        MinHeight = 520;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "CanvasBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        FontFamily = (System.Windows.Media.FontFamily)FindResource("SansFont");
        FontSize = 13;
        SourceInitialized += (_, _) => ThemeHelper.ApplyTitleBarTheme(this);

        var c = CultureInfo.InvariantCulture;
        _name.Text = _draft.Name;
        _prompt.Text = _draft.Prompt;
        var t = _draft.Timing;
        _at.Text = TimeHelper.FromUnixSecondsEastern(t.At > 0 ? t.At : TimeHelper.EasternToUnix(TimeHelper.NowEastern().Date.AddDays(1).AddHours(9))).ToString("yyyy-MM-dd HH:mm", c);
        _every.Text = t.EveryMinutes.ToString(c);
        _winStart.Text = t.WindowStart;
        _winEnd.Text = t.WindowEnd;
        _times.Text = string.Join(", ", t.Times);
        _maxRuns.Text = _draft.MaxRuns > 0 ? _draft.MaxRuns.ToString(c) : "";
        _endAt.Text = _draft.EndAt > 0 ? TimeHelper.FromUnixSecondsEastern(_draft.EndAt).ToString("yyyy-MM-dd HH:mm", c) : "";
        Ui.SetPlaceholder(_name, "Morning check-in");
        Ui.SetPlaceholder(_prompt, "What should the agent do when it wakes?");
        Ui.SetPlaceholder(_times, "08:00, 21:00");
        Ui.SetPlaceholder(_winStart, "08:00");
        Ui.SetPlaceholder(_winEnd, "22:00");
        Ui.SetPlaceholder(_maxRuns, "no limit");
        Ui.SetPlaceholder(_endAt, "never");
        foreach (var box in new[] { _name, _prompt, _at, _every, _winStart, _winEnd, _times, _maxRuns, _endAt })
            box.TextChanged += (_, _) => UpdatePreview();

        Content = Build();
        _loading = false;
        UpdatePreview();
    }

    private UIElement Build()
    {
        var cfg = _engine.Config.Data;
        var form = new StackPanel();

        // Who
        form.Children.Add(Kit.Label("Wake"));
        form.Children.Add(Kit.Row(
            Kit.Seg("One agent", "tgt", !_draft.TargetIsGroup, () => SetTargetKind(false)),
            Kit.Seg("Whole group", "tgt", _draft.TargetIsGroup, () => SetTargetKind(true)),
            new Border { Width = 12 }, _targetPick).Margin(0, 0, 0, 4));
        RefreshTargetPick();

        form.Children.Add(Kit.Label("Name").Margin(0, 12, 0, 5));
        form.Children.Add(_name);

        // When
        form.Children.Add(Kit.Label("When (Eastern time)").Margin(0, 12, 0, 5));
        var k = _draft.Timing.Kind;
        form.Children.Add(Kit.Row(
            Kit.Seg("Once", "when", k == "once", () => SetKind("once")),
            Kit.Seg("Every N minutes", "when", k == "every", () => SetKind("every")),
            Kit.Seg("Daily", "when", k == "daily", () => SetKind("daily")),
            Kit.Seg("Weekdays", "when", k == "weekdays", () => SetKind("weekdays"))));
        form.Children.Add(_whenFields);
        RefreshWhenFields();

        form.Children.Add(Kit.Label("Prompt").Margin(0, 12, 0, 5));
        form.Children.Add(_prompt);
        form.Children.Add(Kit.Desc($"Sent word for word after a fixed first line that names the schedule and who set it up. One paragraph, up to {ScheduleConfig.MaxPromptLength} characters; line breaks become spaces, and everything else is sent exactly as written."));

        // If missed and ends
        form.Children.Add(Kit.Label("If the PC was asleep or Asterism wasn't running").Margin(0, 12, 0, 5));
        form.Children.Add(Kit.Row(
            Kit.Seg("Skip missed runs", "miss", _draft.IfMissed != "once", () => { _draft.IfMissed = "skip"; UpdatePreview(); }),
            Kit.Seg("Run once when back", "miss", _draft.IfMissed == "once", () => { _draft.IfMissed = "once"; UpdatePreview(); })));
        form.Children.Add(Kit.Label("Ends (optional)").Margin(0, 12, 0, 5));
        form.Children.Add(Kit.Row(Kit.Text("After", 12, "Text2Brush"), _maxRuns.Margin(6, 0, 6, 0), Kit.Text("runs, or at", 12, "Text2Brush"), _endAt.Margin(6, 0, 0, 0)));

        // Preview
        var previewCard = Kit.Card(_preview, 0, "AccentLineBrush");

        var save = Kit.Btn(_id is null ? "Save & Activate" : "Save", Save, "BtnPrimary");
        save.IsDefault = true;
        var cancel = Kit.Btn("Cancel", Close, "BtnGhost");
        cancel.IsCancel = true;
        var footer = Kit.Split(_error, Kit.Row(cancel, save)).Margin(24, 12, 24, 16);

        var body = Kit.Col(
            Kit.PageHeader(Title, "Asterism wakes the agent, or each active member of a group, at the times you set."),
            Kit.Card(form),
            Kit.Section("Preview").Margin(0, 0, 0, 8),
            previewCard);
        var line = new Border { Height = 1 }.Brush(Border.BackgroundProperty, "LineBrush");
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        DockPanel.SetDock(line, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(line);
        root.Children.Add(Kit.Page(body));
        return root;
    }

    private void SetTargetKind(bool group)
    {
        if (_loading || _draft.TargetIsGroup == group) return;
        var cfg = _engine.Config.Data;
        _draft.TargetIsGroup = group;
        _draft.Target = group ? cfg.Groups.FirstOrDefault()?.Name ?? "" : cfg.Recipients.FirstOrDefault()?.Name ?? "";
        _draft.TargetId = "";
        RefreshTargetPick();
        UpdatePreview();
    }

    private void RefreshTargetPick()
    {
        var cfg = _engine.Config.Data;
        // Chosen by id, so a new agent or group that took a removed one's name is never picked for it without asking.
        var items = _draft.TargetIsGroup ? cfg.Groups.Select(g => (Value: g.Id, Label: g.Name)).ToList()
                                         : cfg.Recipients.Select(r => (Value: r.Id, Label: r.Name)).ToList();
        if (items.Count == 0)
        {
            _targetPick.Content = Kit.Text(_draft.TargetIsGroup ? "No groups yet" : "No agents yet", 12, "Text3Brush");
            return;
        }
        if (_draft.TargetId.Length == 0) // a new schedule, or one saved before ids were kept: found by name
            _draft.TargetId = items.FirstOrDefault(i => i.Label.Equals(_draft.Target, StringComparison.OrdinalIgnoreCase)).Value ?? items[0].Value;
        if (items.All(i => i.Value != _draft.TargetId))
        {
            // The agent or group it woke was removed: nothing is chosen until the owner picks one.
            items.Insert(0, ("", $"{_draft.Target} (removed): choose"));
            _draft.TargetId = "";
            _draft.Target = "";
        }
        else _draft.Target = items.First(i => i.Value == _draft.TargetId).Label;
        _targetPick.Content = Kit.Pick(items, _draft.TargetId, v =>
        {
            _draft.TargetId = v;
            _draft.Target = items.First(i => i.Value == v).Label;
            if (v.Length == 0) _draft.Target = "";
            UpdatePreview();
        }, 180);
    }

    private void SetKind(string kind)
    {
        if (_loading) return;
        _draft.Timing.Kind = kind;
        RefreshWhenFields();
        UpdatePreview();
    }

    private void RefreshWhenFields()
    {
        _whenFields.Children.Clear();
        _whenFields.Margin = new Thickness(0, 8, 0, 0);
        UIElement row = _draft.Timing.Kind switch
        {
            "once" => Kit.Row(Kit.Text("At", 12, "Text2Brush"), _at.Margin(8, 0, 8, 0), Kit.Text("yyyy-MM-dd HH:mm", 11.5, "Text3Brush")),
            "every" => Kit.Row(Kit.Text("Every", 12, "Text2Brush"), _every.Margin(8, 0, 8, 0), Kit.Text("minutes, between", 12, "Text2Brush"),
                _winStart.Margin(8, 0, 6, 0), Kit.Text("and", 12, "Text2Brush"), _winEnd.Margin(6, 0, 8, 0), Kit.Text("(leave empty for all day)", 11.5, "Text3Brush")),
            _ => Kit.Row(Kit.Text("At", 12, "Text2Brush"), _times.Margin(8, 0, 8, 0), Kit.Text("24-hour times, separated by commas", 11.5, "Text3Brush"))
        };
        _whenFields.Children.Add(row);
    }

    /// <summary>The schedule as the form describes it now, or the reason it can't be read.</summary>
    private (ScheduleRequest? Req, string Error) Read()
    {
        var c = CultureInfo.InvariantCulture;
        var t = new ScheduleTiming { Kind = _draft.Timing.Kind };
        switch (t.Kind)
        {
            case "once":
                if (!DateTime.TryParseExact(_at.Text.Trim(), "yyyy-MM-dd HH:mm", c, DateTimeStyles.None, out var at)) return (null, "Write the time as yyyy-MM-dd HH:mm, such as 2026-12-15 09:00.");
                t.At = TimeHelper.EasternToUnix(at);
                break;
            case "every":
                if (!int.TryParse(_every.Text.Trim(), NumberStyles.Integer, c, out var m)) return (null, "Write the minutes between runs as a number.");
                t.EveryMinutes = m;
                t.WindowStart = _winStart.Text.Trim();
                t.WindowEnd = _winEnd.Text.Trim();
                break;
            default:
                t.Times = _times.Text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).ToList();
                break;
        }
        int maxRuns = 0;
        if (_maxRuns.Text.Trim().Length > 0 && !int.TryParse(_maxRuns.Text.Trim(), NumberStyles.Integer, c, out maxRuns)) return (null, "Write the number of runs as a number, or leave it empty.");
        double endAt = 0;
        if (_endAt.Text.Trim().Length > 0)
        {
            if (!DateTime.TryParseExact(_endAt.Text.Trim(), "yyyy-MM-dd HH:mm", c, DateTimeStyles.None, out var e)) return (null, "Write the end time as yyyy-MM-dd HH:mm, or leave it empty.");
            endAt = TimeHelper.EasternToUnix(e);
        }
        return (new ScheduleRequest
        {
            Name = _name.Text, Target = _draft.Target, TargetId = _draft.TargetId, TargetIsGroup = _draft.TargetIsGroup, Timing = t,
            Prompt = _prompt.Text, IfMissed = _draft.IfMissed, MaxRuns = maxRuns, EndAt = endAt
        }, "");
    }

    private void UpdatePreview()
    {
        if (_loading) return;
        var cfg = _engine.Config.Data;
        var now = TimeHelper.UnixNow();
        _preview.Children.Clear();
        var (req, readError) = Read();
        if (req is null)
        {
            _preview.Children.Add(Kit.Text(readError, 12, "AmberBrush", wrap: true));
            return;
        }
        var candidate = new ScheduleConfig { Id = _id ?? "", Name = "", Target = "", RunCount = _draft.RunCount };
        req.ApplyTo(candidate);
        var others = _engine.Schedules.All().Where(s => s.Id != _id).ToList();
        var problem = ScheduleStore.Problem(candidate, others, cfg, now);

        // Who is woken
        string who;
        if (candidate.TargetIsGroup && ScheduleTargets.Group(cfg, candidate) is { } g)
        {
            var active = g.Members.Where(g.IsActiveMember).ToList();
            var paused = g.Members.Except(active, StringComparer.OrdinalIgnoreCase).ToList();
            who = $"Wakes {active.Count} active member{(active.Count == 1 ? "" : "s")}: {(active.Count == 0 ? "none" : string.Join(", ", active))}"
                  + (paused.Count > 0 ? $". Paused here (skipped): {string.Join(", ", paused)}" : "");
        }
        else who = $"Wakes {candidate.Target}";
        _preview.Children.Add(Kit.Text(who, 12.5, "TextBrush", bold: true, wrap: true));
        int used = others.Count(s => s.State != "ended" && s.TargetIsGroup == candidate.TargetIsGroup
                                     && s.Target.Equals(candidate.Target, StringComparison.OrdinalIgnoreCase));
        var how = candidate.TargetIsGroup
            ? "Each member is woken its own way, and its own quiet hours and wake limits apply. "
            : "Woken its usual way; its quiet hours and wake limits apply. ";
        _preview.Children.Add(Kit.Text(how +
                                       $"Uses {used + 1} of {cfg.Settings.ScheduleMaxPerTarget} schedules for {candidate.Target}.", 11.5, "Text3Brush", wrap: true));

        var shown = candidate.Name.Length > 0 ? candidate : new ScheduleConfig { Id = candidate.Id, Name = "(name)", Target = candidate.Target, Prompt = candidate.Prompt, MadeBy = candidate.MadeBy };
        var text = ScheduleText.Build(shown, cfg.Settings.OwnerName);
        var fixedPart = text[..(text.Length - candidate.Prompt.Length)].TrimEnd();
        _preview.Children.Add(Kit.ExactText(fixedPart, candidate.Prompt.Length > 0 ? candidate.Prompt : "(your prompt)"));

        var runs = ScheduleClock.UpcomingRuns(candidate, now, 3);
        _preview.Children.Add(Kit.Text(runs.Count == 0 ? "No upcoming runs." : "Next runs: " + string.Join("  ·  ", runs.Select(Kit.When)) + " (Eastern)",
            12, "Text2Brush", wrap: true).Margin(0, 8, 0, 0));
        if (problem is not null) _preview.Children.Add(Kit.Text(problem, 12, "AmberBrush", wrap: true).Margin(0, 6, 0, 0));
        _error.Text = "";
    }

    private void Save()
    {
        var (req, readError) = Read();
        if (req is null) { _error.Text = readError; return; }
        var (ok, error, _) = _engine.SaveSchedule(ScheduleCaller.Window, _id, req);
        if (!ok) { _error.Text = error; return; }
        DialogResult = true;
        Close();
    }
}
