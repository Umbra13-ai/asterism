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

    /// <summary>The engine's own clock (a test's fake clock in the tests).</summary>
    internal double Now() => _clock();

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
        if (!s.TargetIsGroup) return IsFor(cfg, s, caller.Agent);
        return ScheduleTargets.Group(cfg, s)?.HasMember(caller.Agent) == true;
    }

    /// <summary>Whether the schedule wakes the agent named <paramref name="agent"/> itself (found by id, not by an old name).</summary>
    private static bool IsFor(HubConfig cfg, ScheduleConfig s, string agent) =>
        !s.TargetIsGroup && ScheduleTargets.Agent(cfg, s)?.Name.Equals(agent, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Whether <paramref name="caller"/> may change, pause, run or delete it: an agent without full control
    /// only the schedules it made for itself.</summary>
    private static bool CanChange(ScheduleCaller caller, ScheduleConfig s, HubConfig cfg) =>
        caller.FullControl || (IsFor(cfg, s, caller.Agent) && s.MadeBy.Equals(caller.Agent, StringComparison.OrdinalIgnoreCase));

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
    /// The schedule a save of <paramref name="req"/> by <paramref name="caller"/> would make, without saving it: the
    /// existing one changed (<paramref name="id"/> given) or a new one, with the same maker and editor a save records,
    /// so a preview of its text matches what is sent.
    /// </summary>
    public ScheduleConfig PreviewSchedule(ScheduleCaller caller, string? id, ScheduleRequest req)
    {
        var existing = id is null ? null : Schedules.Get(id);
        var s = existing ?? new ScheduleConfig();
        Stamp(s, caller, existing is null, _clock());
        req.ApplyTo(s);
        if (s.State == "ended" && existing is not null) s.RunCount = 0;
        return s;
    }

    /// <summary>Records who made a new schedule, or who changed an existing one: the one rule for both.</summary>
    private static void Stamp(ScheduleConfig s, ScheduleCaller caller, bool isNew, double now)
    {
        if (isNew)
        {
            s.Created = now;
            s.MadeBy = caller.Agent;
            s.MadeVia = caller.Via;
            s.State = "active";
        }
        else s.ChangedBy = caller.Agent;
    }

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
        var result = Schedules.ChangeChecked(id, cfg, now, s =>
        {
            if (id is not null && !CanChange(caller, s, cfg))
                return "You can change only the schedules you made for yourself.";
            Stamp(s, caller, id is null, now);
            if (id is null && req.Target is null && req.TargetId is null && !caller.IsOwner) s.Target = caller.Agent;
            var (oldTarget, oldIsGroup) = (s.Target, s.TargetIsGroup);
            req.ApplyTo(s);
            // Found by id from now on: a rename is followed, and a new agent that takes a removed one's name doesn't
            // get its schedules. Naming a different agent or group (or sending its id) chooses it afresh.
            if (req.TargetId is null && (s.TargetIsGroup != oldIsGroup || !s.Target.Equals(oldTarget, StringComparison.OrdinalIgnoreCase)))
                s.TargetId = "";
            if (s.TargetIsGroup && ScheduleTargets.Group(cfg, s) is { } tg) { s.Target = tg.Name; s.TargetId = tg.Id; }
            else if (!s.TargetIsGroup && ScheduleTargets.Agent(cfg, s) is { } ta) { s.Target = ta.Name; s.TargetId = ta.Id; }
            if (!caller.FullControl && !IsFor(cfg, s, caller.Agent))
                return "Without full control you can schedule wakes for yourself only.";
            s.Updated = now;
            if (s.State == "ended" && id is not null)
            {
                s.State = "active"; // an edited ended schedule starts again, its runs counted afresh
                s.RunCount = 0;
            }
            if (NeedsOwnerOk(caller, cfg)) s.State = "waiting";
            return null;
        }, s =>
        {
            s.NextRun = ScheduleClock.NextEligible(s, now, MinGapMinutes) ?? 0;
            if (s.NextRun == 0) return "With its times, end time and run limit, this schedule would never run. Change one of them.";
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
    /// <summary>
    /// The owner approves a waiting schedule: it becomes active. <paramref name="revision"/> is the revision the owner
    /// looked at; a schedule changed since then is refused, so an OK never covers text the owner hasn't seen.
    /// </summary>
    public (bool Ok, string Error) ApproveSchedule(string id, int revision)
    {
        var now = _clock();
        var cfg = Config.Data;
        var r = Schedules.ChangeChecked(id, cfg, now, s =>
        {
            if (s.State != "waiting") return "This schedule isn't waiting for an OK.";
            if (s.Revision != revision) return "This schedule was changed after you looked at it. Look at the new version, then approve it.";
            s.State = "active";
            return null;
        }, s =>
        {
            s.NextRun = ScheduleClock.NextEligible(s, now, MinGapMinutes) ?? 0;
            if (s.NextRun == 0) s.State = "ended";
            return null;
        });
        if (r.Ok) Log.Write("INFO", $"Schedule '{r.Saved!.Name}' for {r.Saved.Target} approved by the owner.");
        return (r.Ok, r.Error);
    }

    public (bool Ok, string Error) SetSchedulePaused(ScheduleCaller caller, string id, bool paused)
    {
        var now = _clock();
        var cfg = Config.Data;
        var r = Schedules.ChangeOne(id, s =>
        {
            if (!CanChange(caller, s, cfg)) return "You can change only the schedules you made for yourself.";
            if (s.State is "waiting") return "This schedule waits for the owner's OK first.";
            if (s.State is "ended" && !paused) return "This schedule has ended. Edit it to set it up again.";
            if (!paused)
            {
                int minimum = MinGapMinutes;
                if (ScheduleClock.ConflictsWithGap(s.Timing, minimum)) return GapAdvice(minimum);
                if (ScheduleClock.NextEligible(s, now, minimum) is not { } next)
                    return "This schedule has no runs left (its end time or run limit was reached). Edit it to set it up again.";
                s.NextRun = next;
            }
            s.State = paused ? "paused" : "active";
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
        if (!CanChange(caller, s, Config.Data)) return (false, "You can delete only the schedules you made for yourself.");
        var r = Schedules.Delete(id);
        if (r.Ok) Log.Write("INFO", $"Schedule '{s.Name}' for {s.Target} deleted{(caller.IsOwner ? "" : $" by {caller.Agent}")}.");
        return r;
    }

    /// <summary>Runs a schedule once now, as a test. The owner's run skips quiet hours and wake limits, like a test alert.</summary>
    public (bool Ok, string Detail) RunScheduleNow(ScheduleCaller caller, string id)
    {
        var s = Schedules.Get(id);
        if (s is null) return (false, "There is no schedule with that id.");
        var cfg = Config.Data;
        if (!CanChange(caller, s, cfg)) return (false, "You can run only the schedules you made for yourself.");
        if (s.State == "waiting") return (false, "This schedule waits for the owner's OK first.");
        var run = RunSchedule(cfg, s, _clock(), manual: caller.IsOwner, ownerRun: caller.IsOwner, _cts.Token);
        RecordScheduleRun(id, run, pause: false);
        return (run.Outcome is "delivered" or "partly", $"{run.Outcome}: {run.Detail}");
    }

    /// <summary>Adds a run to the schedule's history (and pauses it if asked). A history that can't be saved is
    /// reported: the run itself was already claimed, so it is not made again.</summary>
    private void RecordScheduleRun(string id, ScheduleRun run, bool pause)
    {
        var r = Schedules.ChangeOne(id, c =>
        {
            c.History.Insert(0, run);
            if (c.History.Count > ScheduleConfig.MaxHistory) c.History.RemoveRange(ScheduleConfig.MaxHistory, c.History.Count - ScheduleConfig.MaxHistory);
            if (pause) c.State = "paused";
            return null;
        });
        if (!r.Ok && r.Error != ScheduleStore.NoSuchSchedule)
            WarnScheduleSave($"The record of a run of schedule {id} could not be saved ({r.Error}).");
    }

    private double _scheduleSaveWarnedAt;

    /// <summary>Logs and shows a schedules.json save failure, at most once every ten minutes.</summary>
    private void WarnScheduleSave(string why)
    {
        var now = _clock();
        if (now - _scheduleSaveWarnedAt < 600) return;
        _scheduleSaveWarnedAt = now;
        Log.Write("WARN", "Scheduled wakes: " + why);
        RaiseNotification("warning", "Asterism couldn't save its scheduled wakes (schedules.json). Runs that are due wait until it can, so none is sent twice. " + why);
    }

    private static string FormatRun(double t) => t > 0 ? TimeHelper.FormatDateTime(t) : "none";

    // ----- Running -----------------------------------------------------------------------------------------

    /// <summary>
    /// Runs every active schedule that is due. Each run is first claimed in schedules.json (its next run moved on and
    /// counted), and only then sent: a schedule paused, changed or deleted after this pass read it is not sent, and a
    /// run is never sent twice, even when the file can't be saved. A run missed by more than three minutes follows
    /// its "if missed" choice, and none is made after the schedule's end time.
    /// </summary>
    private void RunDueSchedules(HubConfig cfg, double now, CancellationToken cancel)
    {
        _pollSchedules = Schedules.ReadSnapshot(_pollSchedules);
        foreach (var seen in _pollSchedules.Items)
        {
            if (cancel.IsCancellationRequested) return;
            if (seen.State == "active" && seen.NextRun <= 0)
            {
                // No next run recorded (a restored or hand-edited file): work it out from now, without a catch-up run.
                int minimum = MinGapMinutes;
                var set = Schedules.ChangeOne(seen.Id, c =>
                {
                    if (c.State != "active" || c.NextRun > 0) return NotClaimed;
                    if (ScheduleClock.ConflictsWithGap(c.Timing, minimum))
                    {
                        c.State = "paused";
                        return null;
                    }
                    c.NextRun = ScheduleClock.NextEligible(c, now, minimum) ?? 0;
                    if (c.NextRun == 0) c.State = "ended";
                    return null;
                });
                if (set.Saved is { State: "paused" } paused) ReportGapPause(paused.Name, GapAdvice(minimum));
                if (!set.Ok && set.Error is not (NotClaimed or ScheduleStore.NoSuchSchedule))
                    WarnScheduleSave($"Schedule '{seen.Name}' has no next run, and the one worked out could not be saved ({set.Error}).");
                continue;
            }
            if (seen.State != "active" || seen.NextRun > now) continue;

            // The time now, not when this pass began: an earlier delivery may have taken a while.
            now = _clock();
            var claim = ClaimScheduledRun(seen, now);
            if (claim.SaveError is not null)
                WarnScheduleSave($"A run of '{seen.Name}' was not sent, because it could not be marked as taken ({claim.SaveError}). It is sent once the file can be saved.");
            if (claim.Run is not { } s) continue;

            ScheduleRun run;
            bool pause = false;
            if (claim.NotSent is { } notSent)
            {
                run = new ScheduleRun { Time = now, Outcome = "skipped", Detail = notSent, Text = ScheduleText.Build(s, cfg.Settings.OwnerName) };
                Log.Write("INFO", $"Schedule '{s.Name}': {notSent}.");
            }
            else
            {
                run = RunSchedule(cfg, s, now, manual: false, ownerRun: false, cancel);
                if (TargetGone(cfg, s))
                {
                    pause = true;
                    run.Detail += "; the schedule was paused";
                }
            }
            RecordScheduleRun(s.Id, run, pause);
        }
    }

    private static string GapAdvice(int minimum) =>
        $"Runs must be at least {minimum} minutes apart. Edit the schedule or lower the shortest gap in Settings, then resume it.";

    private void ReportGapPause(string name, string reason)
    {
        var message = $"Scheduled wake '{name}' paused. {reason}";
        Log.Write("WARN", message);
        RaiseNotification("warning", message);
    }

    private ScheduleSnapshot? _pollSchedules;

    private const string NotClaimed = "not claimed";

    /// <summary>The shortest real time between two runs of a schedule (Settings, Safety &amp; Schedules).</summary>
    internal int MinGapMinutes => ScheduleStore.MinGapMinutes(Config.Data);

    /// <summary>What claiming a due run found: the schedule as claimed (null when it was not claimed), why the run is
    /// not sent (null to send it), and a save failure (null when there was none).</summary>
    internal sealed record ScheduleClaim(ScheduleConfig? Run, string? NotSent, string? SaveError);

    /// <summary>
    /// Claims the run <paramref name="seen"/> was due for, under schedules.json's lock: only if the schedule is still
    /// active and still due at that time. The claim moves its next run on (and counts the run when it will be sent)
    /// before anything is sent.
    /// </summary>
    internal ScheduleClaim ClaimScheduledRun(ScheduleConfig seen, double now)
    {
        var due = seen.NextRun;
        string? notSent = null;
        var r = Schedules.ChangeOne(seen.Id, c =>
        {
            if (c.State != "active" || due <= 0 || c.NextRun != due || due > now) return NotClaimed;
            int minimum = MinGapMinutes;
            bool late = now - due > MissedAfterSeconds;
            notSent = null;
            if (c.MaxRuns > 0 && c.RunCount >= c.MaxRuns)
                notSent = "its run limit was already reached";
            else if (c.EndAt > 0 && (due > c.EndAt || now > c.EndAt))
                notSent = $"was due {TimeHelper.FormatShortTime(due)}, but its end time ({TimeHelper.FormatDateTime(c.EndAt)}) has passed";
            else if (ScheduleClock.ConflictsWithGap(c.Timing, minimum))
            {
                c.State = "paused";
                c.NextRun = 0;
                notSent = GapAdvice(minimum);
                return null;
            }
            else if (late && c.IfMissed == "skip")
                notSent = $"missed while Asterism wasn't running (was due {TimeHelper.FormatShortTime(due)}); this schedule skips missed runs";
            else
                c.RunCount++;
            c.NextRun = ScheduleClock.NextEligible(c, now, minimum) ?? 0;
            if (c.NextRun == 0) c.State = "ended";
            return null;
        });
        if (r.Saved is { State: "paused" } paused && notSent is not null) ReportGapPause(paused.Name, notSent);
        if (r.Ok) return new(r.Saved, notSent, null);
        return new(null, null, r.Error is NotClaimed or ScheduleStore.NoSuchSchedule ? null : r.Error);
    }

    private static bool TargetGone(HubConfig cfg, ScheduleConfig s) =>
        s.TargetIsGroup ? ScheduleTargets.Group(cfg, s) is null : ScheduleTargets.Agent(cfg, s) is null;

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
            if (ScheduleTargets.Group(cfg, s) is null)
            {
                run.Outcome = "failed";
                run.Detail = s.TargetId.Length > 0 ? $"the group it wakes ({s.Target}) was removed" : $"no group named {s.Target}";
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
                run.Detail = s.TargetId.Length > 0 ? $"the agent it wakes ({s.Target}) was removed" : $"no agent named {s.Target}";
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
