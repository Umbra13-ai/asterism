namespace Asterism.Core;

/// <summary>Who is asking for a schedule change: the owner (the window or the owner's API token) or an agent.</summary>
/// <param name="Agent">The agent's name, or "" for the owner.</param>
/// <param name="FullControl">An agent the owner gave full control. Always true for the owner.</param>
/// <param name="Via">window, api or mcp.</param>
public sealed record ScheduleCaller(string Agent, bool FullControl, string Via)
{
    public static readonly ScheduleCaller Window = new("", true, "window");
    public static readonly ScheduleCaller OwnerApi = new("", true, "api");
    public bool IsOwner => Agent.Length == 0;
}

public sealed partial class AsterismEngine
{
    public ScheduleStore Schedules { get; private set; } = null!;

    /// <summary>A run more than this late counts as missed (Asterism wasn't running, or the PC was asleep).</summary>
    private const double MissedAfterSeconds = 180;

    // ----- Rules for who may do what ----------------------------------------------------------------------

    /// <summary>
    /// Whether <paramref name="caller"/> may see this schedule: the owner and full-control agents see all; another
    /// agent sees the schedules that wake it (directly or through one of its groups) and the ones it made.
    /// </summary>
    public bool CanSee(ScheduleCaller caller, ScheduleConfig s, HubConfig cfg)
    {
        if (caller.FullControl) return true;
        if (s.MadeBy.Equals(caller.Agent, StringComparison.OrdinalIgnoreCase)) return true;
        if (!s.TargetIsGroup) return ScheduleTargets.Name(cfg, s).Equals(caller.Agent, StringComparison.OrdinalIgnoreCase);
        return ScheduleTargets.Group(cfg, s)?.HasMember(caller.Agent) == true;
    }

    /// <summary>Whether <paramref name="caller"/> may change, pause, run or delete it: an agent without full control
    /// only the schedules it made for itself.</summary>
    private static bool CanChange(ScheduleCaller caller, ScheduleConfig s) =>
        caller.FullControl || (!s.TargetIsGroup && s.Target.Equals(caller.Agent, StringComparison.OrdinalIgnoreCase)
                               && s.MadeBy.Equals(caller.Agent, StringComparison.OrdinalIgnoreCase));

    private bool NeedsOwnerOk(ScheduleCaller caller, HubConfig cfg)
    {
        if (caller.IsOwner) return false;
        var agent = cfg.Recipients.FirstOrDefault(r => r.Name.Equals(caller.Agent, StringComparison.OrdinalIgnoreCase));
        // The agent's own setting, or the app-wide one for the access level this request was made with.
        return agent?.Connector.SchedulesNeedOk ?? ConnectorAccess.DefaultNeedsScheduleOk(cfg.Settings, caller.FullControl);
    }

    // ----- Connections ----------------------------------------------------------------------------------------

    private readonly Dictionary<string, double> _connectorSeen = new(StringComparer.OrdinalIgnoreCase);
    private double _connectorSeenSaved;

    /// <summary>Records that an agent connected with its key (for the Permissions page). Saved at most once a minute.</summary>
    public void NoteConnectorUse(string agent)
    {
        var now = _clock();
        lock (_sync)
        {
            if (_connectorSeen.Count == 0 && _connectorSeenSaved == 0)
                foreach (var kv in LoadState("connector-seen.json", new Dictionary<string, double>(), out _)) _connectorSeen[kv.Key] = kv.Value;
            _connectorSeen[agent] = now;
            if (now - _connectorSeenSaved < 60) return;
            _connectorSeenSaved = now;
            SaveState("connector-seen.json", _connectorSeen);
        }
    }

    /// <summary>When the agent last connected with its key, or null if never (since this was recorded).</summary>
    public double? LastConnected(string agent)
    {
        lock (_sync)
        {
            if (_connectorSeen.Count == 0 && _connectorSeenSaved == 0)
            {
                foreach (var kv in LoadState("connector-seen.json", new Dictionary<string, double>(), out _)) _connectorSeen[kv.Key] = kv.Value;
                _connectorSeenSaved = 1;
            }
            return _connectorSeen.TryGetValue(agent, out var t) ? t : null;
        }
    }

    public List<ScheduleConfig> SchedulesFor(ScheduleCaller caller)
    {
        var cfg = Config.Data;
        return Schedules.All().Where(s => CanSee(caller, s, cfg)).ToList();
    }

    // ----- Changes -----------------------------------------------------------------------------------------

    /// <summary>
    /// Makes a schedule (<paramref name="id"/> null) or changes one. A change from an agent whose schedules need the
    /// owner's OK makes the schedule wait for it, with the new text shown.
    /// </summary>
    public (bool Ok, string Error, ScheduleConfig? Schedule) SaveSchedule(ScheduleCaller caller, string? id, ScheduleRequest req)
    {
        var cfg = Config.Data;
        var now = _clock();
        if (!caller.IsOwner && cfg.Recipients.All(r => !r.Name.Equals(caller.Agent, StringComparison.OrdinalIgnoreCase)))
            return (false, "Unknown agent.", null);
        var result = Schedules.Change(id, (s, others) =>
        {
            if (id is null)
            {
                s.Created = now;
                s.MadeBy = caller.Agent;
                s.MadeVia = caller.Via;
                s.State = "active";
                if (req.Target is null && !caller.IsOwner) s.Target = caller.Agent;
            }
            else if (!CanChange(caller, s))
                return "You can change only the schedules you made for yourself.";
            req.ApplyTo(s);
            if (!caller.FullControl && (s.TargetIsGroup || !s.Target.Equals(caller.Agent, StringComparison.OrdinalIgnoreCase)))
                return "Without full control you can schedule wakes for yourself only.";
            // Kept by id as well as by its exact name, so a rename is followed.
            if (req.Target is not null) s.TargetId = "";
            if (s.TargetIsGroup && ScheduleTargets.Group(cfg, s) is { } tg) { s.Target = tg.Name; s.TargetId = tg.Id; }
            else if (!s.TargetIsGroup && ScheduleTargets.Agent(cfg, s) is { } ta) { s.Target = ta.Name; s.TargetId = ta.Id; }
            s.Updated = now;
            if (s.State == "ended" && id is not null) s.State = "active"; // an edited ended schedule starts again
            if (NeedsOwnerOk(caller, cfg)) s.State = "waiting";
            if (ScheduleStore.Problem(s, others, cfg, now) is { } problem) return problem;
            s.NextRun = ScheduleClock.NextAfter(s.Timing, now) ?? 0;
            return null;
        });
        if (!result.Ok) return (false, result.Error, null);
        var saved = result.Saved!;
        var who = caller.IsOwner ? (caller.Via == "window" ? "the owner" : "the owner (local API)") : $"{caller.Agent} ({caller.Via})";
        Log.Write("INFO", $"Schedule '{saved.Name}' for {saved.Target} {(id is null ? "made" : "changed")} by {who}"
            + (saved.State == "waiting" ? "; it waits for the owner's OK." : $"; next run {FormatRun(saved.NextRun)}."));
        if (saved.State == "waiting")
            RaiseNotification("warning", $"{caller.Agent} set up a scheduled wake '{saved.Name}' for {saved.Target}. It waits for your OK on the Now page.");
        return (true, "", saved);
    }

    /// <summary>The owner approves a waiting schedule: it becomes active.</summary>
    public (bool Ok, string Error) ApproveSchedule(string id)
    {
        var now = _clock();
        var cfg = Config.Data;
        var r = Schedules.Change(id, (s, others) =>
        {
            if (s.State != "waiting") return "This schedule isn't waiting for an OK.";
            s.State = "active";
            if (ScheduleStore.Problem(s, others, cfg, now) is { } problem) return problem;
            s.NextRun = ScheduleClock.NextAfter(s.Timing, now) ?? 0;
            if (s.NextRun == 0) s.State = "ended";
            return null;
        });
        if (r.Ok) Log.Write("INFO", $"Schedule '{r.Saved!.Name}' for {r.Saved.Target} approved by the owner.");
        return (r.Ok, r.Error);
    }

    public (bool Ok, string Error) SetSchedulePaused(ScheduleCaller caller, string id, bool paused)
    {
        var now = _clock();
        var r = Schedules.Change(id, (s, _) =>
        {
            if (!CanChange(caller, s)) return "You can change only the schedules you made for yourself.";
            if (s.State is "waiting") return "This schedule waits for the owner's OK first.";
            if (s.State is "ended" && !paused) return "This schedule has ended. Edit it to set it up again.";
            s.State = paused ? "paused" : "active";
            s.NextRun = paused ? s.NextRun : ScheduleClock.NextAfter(s.Timing, now) ?? 0;
            s.Updated = now;
            return null;
        });
        if (r.Ok) Log.Write("INFO", $"Schedule '{r.Saved!.Name}' {(paused ? "paused" : "resumed")}.");
        return (r.Ok, r.Error);
    }

    public (bool Ok, string Error) DeleteSchedule(ScheduleCaller caller, string id)
    {
        var s = Schedules.Get(id);
        if (s is null) return (false, "There is no schedule with that id.");
        if (!CanChange(caller, s)) return (false, "You can delete only the schedules you made for yourself.");
        var r = Schedules.Delete(id);
        if (r.Ok) Log.Write("INFO", $"Schedule '{s.Name}' for {s.Target} deleted{(caller.IsOwner ? "" : $" by {caller.Agent}")}.");
        return r;
    }

    /// <summary>Runs a schedule once now, as a test. The owner's run skips quiet hours and wake limits, like a test alert.</summary>
    public (bool Ok, string Detail) RunScheduleNow(ScheduleCaller caller, string id)
    {
        var s = Schedules.Get(id);
        if (s is null) return (false, "There is no schedule with that id.");
        if (!CanChange(caller, s)) return (false, "You can run only the schedules you made for yourself.");
        if (s.State == "waiting") return (false, "This schedule waits for the owner's OK first.");
        var run = RunSchedule(Config.Data, s, _clock(), manual: caller.IsOwner, ownerRun: caller.IsOwner, _cts.Token);
        Schedules.Change(id, (c, _) =>
        {
            c.History.Insert(0, run);
            if (c.History.Count > ScheduleConfig.MaxHistory) c.History.RemoveRange(ScheduleConfig.MaxHistory, c.History.Count - ScheduleConfig.MaxHistory);
            return null;
        });
        return (run.Outcome is "delivered" or "partly", $"{run.Outcome}: {run.Detail}");
    }

    private static string FormatRun(double t) => t > 0 ? TimeHelper.FormatDateTime(t) : "none";

    // ----- Running -----------------------------------------------------------------------------------------

    /// <summary>Runs every active schedule that is due. A run missed by more than three minutes follows its "if missed" choice.</summary>
    private void RunDueSchedules(HubConfig cfg, double now, CancellationToken cancel)
    {
        foreach (var s in Schedules.All())
        {
            if (cancel.IsCancellationRequested) return;
            if (s.State == "active" && s.NextRun <= 0)
            {
                // No next run recorded (a restored or hand-edited file): work it out from now, without a catch-up run.
                Schedules.Change(s.Id, (c, _) =>
                {
                    c.NextRun = ScheduleClock.NextAfter(c.Timing, now) ?? 0;
                    if (c.NextRun == 0) c.State = "ended";
                    return null;
                });
                continue;
            }
            if (s.State != "active" || s.NextRun <= 0 || s.NextRun > now) continue;

            ScheduleRun run;
            bool counted = true;
            if (now - s.NextRun > MissedAfterSeconds && s.IfMissed == "skip")
            {
                run = new ScheduleRun
                {
                    Time = now,
                    Outcome = "skipped",
                    Detail = $"missed while Asterism wasn't running (was due {TimeHelper.FormatShortTime(s.NextRun)}); this schedule skips missed runs",
                    Text = ScheduleText.Build(s, cfg.Settings.OwnerName)
                };
                counted = false;
                Log.Write("INFO", $"Schedule '{s.Name}': {run.Detail}.");
            }
            else
            {
                run = RunSchedule(cfg, s, now, manual: false, ownerRun: false, cancel);
            }

            Schedules.Change(s.Id, (c, _) =>
            {
                c.History.Insert(0, run);
                if (c.History.Count > ScheduleConfig.MaxHistory) c.History.RemoveRange(ScheduleConfig.MaxHistory, c.History.Count - ScheduleConfig.MaxHistory);
                if (counted) c.RunCount++;
                var next = ScheduleClock.NextAfter(c.Timing, now);
                c.NextRun = next ?? 0;
                if (run.Outcome == "failed" && (run.Detail.StartsWith("no agent", StringComparison.Ordinal) || run.Detail.StartsWith("no group", StringComparison.Ordinal)))
                    c.State = "paused";
                else if (next is null || (c.MaxRuns > 0 && c.RunCount >= c.MaxRuns) || (c.EndAt > 0 && next > c.EndAt))
                {
                    c.State = "ended";
                    c.NextRun = 0;
                }
                return null;
            });
        }
    }

    /// <summary>
    /// Sends one run of a schedule to its agent, or to each active member of its group that is turned on. Quiet hours,
    /// a paused hub and the wake limits apply to a timed run (a skipped member is recorded with the reason, never
    /// silently); an owner's "Run now" skips quiet hours and wake limits. Scheduled wakes never count in reply chains.
    /// </summary>
    private ScheduleRun RunSchedule(HubConfig cfg, ScheduleConfig s, double now, bool manual, bool ownerRun, CancellationToken cancel)
    {
        var text = ScheduleText.Build(s, cfg.Settings.OwnerName);
        var maker = ScheduleText.MakerLabel(s, cfg.Settings.OwnerName);
        var run = new ScheduleRun { Time = now, Text = text, Manual = ownerRun };

        List<RecipientConfig> targets;
        if (s.TargetIsGroup)
        {
            var g = ScheduleTargets.Group(cfg, s);
            if (g is null)
            {
                run.Outcome = "failed";
                run.Detail = $"no group named {s.Target}; the schedule was paused";
                Log.Write("WARN", $"Schedule '{s.Name}': {run.Detail}.");
                return run;
            }
            targets = ScheduleTargets.Members(cfg, s);
        }
        else
        {
            var r = ScheduleTargets.Agent(cfg, s);
            if (r is null)
            {
                run.Outcome = "failed";
                run.Detail = $"no agent named {s.Target}; the schedule was paused";
                Log.Write("WARN", $"Schedule '{s.Name}': {run.Detail}.");
                return run;
            }
            targets = [r];
        }

        var notice = new NoticePayload
        {
            Sender = "Asterism",
            Subject = $"Scheduled wake: {s.Name}",
            TopicSlug = SafetyChecks.MakeTopicSlug($"scheduled-{s.Id}-{(long)now}"),
            Body = text,
            Summary = text,
            Title = $"Scheduled wake: {s.Name}",
            Author = maker,
            SourceFileName = $"Scheduled wake: {s.Name}",
            SourceFolder = "Schedules",
            NoticeType = "scheduled",
            PostedAt = now,
            BypassRateLimit = true,
            ScheduledText = text
        };

        var outcomes = new Dictionary<string, RecipientAlertOutcome>();
        foreach (var r in targets)
        {
            if (cancel.IsCancellationRequested) break;
            string? skip = null;
            if (!r.Enabled) skip = $"{r.Name} is turned off";
            else if (cfg.Settings.Paused && !ownerRun) skip = "alerts are paused";
            else if (!manual && TimeHelper.InQuietHours(r.QuietHours, now)) skip = $"quiet hours for {r.Name}";
            else if (!manual && cfg.Settings.WakeGuardsEnabled)
            {
                (string Why, double? FreeAt) block;
                lock (_sync) { block = _guards.BudgetBlock(r.Name, cfg.Settings, now); }
                if (block.Why.Length > 0) skip = $"wake limit: {block.Why}";
            }
            if (skip is not null)
            {
                outcomes[r.Name] = new RecipientAlertOutcome { Ok = true, Outcome = "skipped", Detail = skip };
                Log.Write("INFO", $"Schedule '{s.Name}' -> {r.Name}: skipped ({skip}).", null, r.Name);
                continue;
            }
            var results = DeliverToRecipient(r, notice, new DeliveryContext(cfg.Settings, Simulate, cancel));
            var outcome = Summarize(results);
            outcomes[r.Name] = outcome;
            if (results.Values.Any(x => x.Outcome is DeliveryOutcome.Delivered or DeliveryOutcome.Simulated or DeliveryOutcome.Unknown))
                lock (_sync) { _guards.CountWake(r.Name, now); _guards.Save(); }
            if (!outcome.Ok) AddUndelivered(r, notice, outcome);
        }

        if (targets.Count == 0)
        {
            run.Outcome = "skipped";
            run.Detail = $"{s.Target} has no active members";
        }
        else
        {
            int sent = outcomes.Values.Count(o => o.Ok && o.Outcome is "delivered" or "simulated" or "held");
            int failed = outcomes.Values.Count(o => !o.Ok);
            run.Outcome = sent == outcomes.Count ? "delivered" : sent > 0 ? "partly" : failed > 0 ? "failed" : "skipped";
            run.Detail = string.Join("; ", outcomes.Select(kv => $"{kv.Key}: {kv.Value.Outcome}{(kv.Value.Outcome is "delivered" or "simulated" ? "" : $" ({kv.Value.Detail})")}"));
        }
        var note = $"scheduled wake set up by {maker}" + (ownerRun ? ", run now by the owner" : "");
        if (outcomes.Count > 0) RecordRecentAlert(notice, Simulate, outcomes, note);
        Log.Write(run.Outcome is "delivered" ? "ALERT" : "INFO", $"Schedule '{s.Name}' for {s.Target}: {run.Outcome} ({run.Detail}).");
        return run;
    }
}
