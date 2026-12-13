using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Asterism.Core;

/// <summary>When a schedule runs. Every time is Eastern time, as on the rest of Asterism's screens.</summary>
public sealed class ScheduleTiming
{
    /// <summary>once, every, daily or weekdays.</summary>
    [JsonPropertyName("kind")] public string Kind { get; set; } = "daily";
    /// <summary>For "once": the Unix time to run.</summary>
    [JsonPropertyName("at")] public double At { get; set; }
    /// <summary>For "every": minutes between runs, counted from the start of the window (or from midnight).</summary>
    [JsonPropertyName("every_minutes")] public int EveryMinutes { get; set; } = 60;
    /// <summary>For "every": an optional daily window, such as 08:00 to 22:00. Empty means all day.</summary>
    [JsonPropertyName("window_start")] public string WindowStart { get; set; } = "";
    [JsonPropertyName("window_end")] public string WindowEnd { get; set; } = "";
    /// <summary>For "daily" and "weekdays": the times of day, such as ["08:00", "21:00"].</summary>
    [JsonPropertyName("times")] public List<string> Times { get; set; } = [];
    /// <summary>Fields this version doesn't know (saved by a newer one): kept as they are.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>One run of a schedule, as kept in its history and shown on the Schedules page.</summary>
public sealed class ScheduleRun
{
    [JsonPropertyName("time")] public double Time { get; set; }
    /// <summary>delivered, failed, skipped or partly (a group run where some members were reached).</summary>
    [JsonPropertyName("outcome")] public string Outcome { get; set; } = "";
    [JsonPropertyName("detail")] public string Detail { get; set; } = "";
    /// <summary>The exact text that was sent (or would have been, for a skipped run).</summary>
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("manual")] public bool Manual { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>A timed wake: at the set times, Asterism sends the prompt to an agent, or to each member of a group.</summary>
public sealed class ScheduleConfig
{
    public const int MaxPromptLength = 1000;
    public const int MaxNameLength = 60;
    public const int MaxHistory = 20;

    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    /// <summary>The agent or group to wake, by name. Used to find it only by schedules saved before ids were kept.</summary>
    [JsonPropertyName("target")] public string Target { get; set; } = "";
    [JsonPropertyName("target_is_group")] public bool TargetIsGroup { get; set; }
    /// <summary>The agent's or group's id: a rename keeps the schedule pointing at it, and a new agent or group that
    /// takes a removed one's name doesn't get its schedules.</summary>
    [JsonPropertyName("target_id")] public string TargetId { get; set; } = "";
    /// <summary>Who set it up: an agent's name, or "" for the owner (shown with the owner's name).</summary>
    [JsonPropertyName("made_by")] public string MadeBy { get; set; } = "";
    /// <summary>Who last changed what it sends or when: an agent's name, "" for the owner, or null if nobody has
    /// since it was set up. Named in the text it sends.</summary>
    [JsonPropertyName("changed_by")] public string? ChangedBy { get; set; }
    /// <summary>window, api or mcp.</summary>
    [JsonPropertyName("made_via")] public string MadeVia { get; set; } = "window";
    [JsonPropertyName("created")] public double Created { get; set; }
    [JsonPropertyName("updated")] public double Updated { get; set; }
    [JsonPropertyName("timing")] public ScheduleTiming Timing { get; set; } = new();
    /// <summary>The agent's part of the wake text. Saved in the form it is sent in (see <see cref="ScheduleText"/>).</summary>
    [JsonPropertyName("prompt")] public string Prompt { get; set; } = "";
    /// <summary>skip (missed runs are skipped) or once (one run when Asterism is back).</summary>
    [JsonPropertyName("if_missed")] public string IfMissed { get; set; } = "skip";
    /// <summary>0: no limit. Otherwise the schedule ends after this many runs.</summary>
    [JsonPropertyName("max_runs")] public int MaxRuns { get; set; }
    /// <summary>0: never. Otherwise the Unix time after which it ends.</summary>
    [JsonPropertyName("end_at")] public double EndAt { get; set; }
    /// <summary>active, paused, waiting (for the owner's OK) or ended.</summary>
    [JsonPropertyName("state")] public string State { get; set; } = "active";
    [JsonPropertyName("next_run")] public double NextRun { get; set; }
    [JsonPropertyName("run_count")] public int RunCount { get; set; }
    [JsonPropertyName("history")] public List<ScheduleRun> History { get; set; } = [];
    /// <summary>Goes up with every saved change. The owner's OK names the revision it was given for.</summary>
    [JsonPropertyName("revision")] public int Revision { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonIgnore] public bool MadeByOwner => string.IsNullOrEmpty(MadeBy);
    [JsonIgnore] public ScheduleRun? LastRun => History.Count > 0 ? History[0] : null;
}

/// <summary>The exact text a scheduled wake sends: a fixed first line the agent can't change, then the prompt.</summary>
public static class ScheduleText
{
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    /// <summary>
    /// The prompt in the form it is sent: one line (runs of spaces and line breaks become one space) with no control
    /// characters. Every other character, quotes and backticks included, is kept exactly as written.
    /// </summary>
    public static string CleanPrompt(string? prompt)
    {
        var s = new string((prompt ?? "").Where(c => !char.IsControl(c) || c is '\n' or '\r' or '\t').ToArray());
        return Spaces.Replace(s, " ").Trim();
    }

    /// <summary>A schedule's name, shown inside quotes in the first line of every run: no quote marks of its own.</summary>
    public static string CleanName(string? name) =>
        new string(CleanPrompt(name).Where(c => c is not ('"' or '“' or '”')).ToArray()).Trim();

    public static string MakerLabel(ScheduleConfig s, string ownerName) => Who(s.MadeBy, ownerName);

    /// <summary>Who last changed the schedule, when that isn't who set it up; otherwise null.</summary>
    public static string? EditorLabel(ScheduleConfig s, string ownerName)
    {
        if (s.ChangedBy is null) return null;
        var editor = Who(s.ChangedBy, ownerName);
        return editor.Equals(MakerLabel(s, ownerName), StringComparison.OrdinalIgnoreCase) ? null : editor;
    }

    private static string Who(string name, string ownerName) =>
        string.IsNullOrEmpty(name) ? (string.IsNullOrWhiteSpace(ownerName) ? "the owner" : ownerName.Trim()) : name;

    /// <summary>The whole text sent for one run.</summary>
    public static string Build(ScheduleConfig s, string ownerName) =>
        $"Scheduled wake “{s.Name}”, set up by {MakerLabel(s, ownerName)}"
        + (EditorLabel(s, ownerName) is { } editor ? $", changed by {editor}" : "") + $". {s.Prompt}";
}

/// <summary>Works out when a schedule runs next. Pure: every function takes the time it works from.</summary>
public static class ScheduleClock
{
    public static readonly string[] Kinds = ["once", "every", "daily", "weekdays"];

    /// <summary>
    /// The first run strictly after <paramref name="after"/>, or null when there is none (a past one-time run).
    /// See <see cref="RunsAfter"/> for how runs are kept at least <paramref name="minGapMinutes"/> apart.
    /// </summary>
    public static double? NextAfter(ScheduleTiming t, double after, int minGapMinutes = 0)
    {
        foreach (var run in RunsAfter(t, after, minGapMinutes)) return run;
        return null;
    }

    /// <summary>
    /// The runs strictly after <paramref name="after"/>, earliest first, worked out in one pass. Runs are kept at least
    /// <paramref name="minGapMinutes"/> apart in real time: on the night the clocks go forward, two times far enough
    /// apart on the clock can be closer in fact (01:59 and 03:01 are 2 minutes apart that night), and the later one is
    /// skipped that night. Only retained runs constrain later times, including those before the query boundary.
    /// A time that doesn't exist that night runs an hour later, unless a run is already at that time.
    /// </summary>
    public static IEnumerable<double> RunsAfter(ScheduleTiming t, double after, int minGapMinutes = 0)
    {
        if (t.Kind == "once")
        {
            if (t.At > after) yield return t.At;
            yield break;
        }
        double gap = Math.Max(0, minGapMinutes) * 60.0;
        // From the day before, so the run before the first one of the day is known.
        var startDay = TimeHelper.FromUnixSecondsEastern(after).Date.AddDays(-1);
        double? previous = null;
        int daysWithoutRun = 0;
        for (int d = 0; ; d++)
        {
            var day = startDay.AddDays(d);
            bool found = false;
            foreach (var unix in TimesOn(t, day).Select(clock => TimeHelper.EasternToUnix(day + clock)).Distinct().Order())
            {
                if (previous is { } p && unix - p < gap) continue;
                previous = unix;
                if (unix <= after) continue;
                found = true;
                yield return unix;
            }
            // Nine days in a row without a run: the timing has none (an empty list of times).
            if (found) daysWithoutRun = 0;
            else if (d > 0 && ++daysWithoutRun >= 9) yield break;
        }
    }

    /// <summary>
    /// The schedule's next run strictly after <paramref name="after"/> that it may still make: none once its run limit
    /// is reached, and none after its end time. The one rule for when a schedule runs next.
    /// </summary>
    public static double? NextEligible(ScheduleConfig s, double after, int minGapMinutes)
    {
        if (s.MaxRuns > 0 && s.RunCount >= s.MaxRuns) return null;
        var next = NextAfter(s.Timing, after, minGapMinutes);
        return next is { } n && (s.EndAt <= 0 || n <= s.EndAt) ? n : null;
    }

    /// <summary>Up to <paramref name="count"/> of the schedule's next runs, within its run limit and end time.</summary>
    public static List<double> UpcomingRuns(ScheduleConfig s, double after, int count, int minGapMinutes)
    {
        if (count <= 0 || ConflictsWithGap(s.Timing, minGapMinutes)) return [];
        int left = s.MaxRuns > 0 ? Math.Max(0, s.MaxRuns - s.RunCount) : int.MaxValue;
        return NextRuns(s.Timing, after, Math.Min(count, left), minGapMinutes).Where(t => s.EndAt <= 0 || t <= s.EndAt).ToList();
    }

    /// <summary>
    /// The shortest time, in minutes, between two runs in a row, across midnight as well (worked out over a Monday
    /// and the Tuesday after it); null when it runs at most once in those two days.
    /// </summary>
    public static double? SmallestGapMinutes(ScheduleTiming t)
    {
        var monday = new DateTime(2026, 1, 5);
        var times = TimesOn(t, monday).Concat(TimesOn(t, monday.AddDays(1)).Select(x => x + TimeSpan.FromDays(1))).ToList();
        double? smallest = null;
        for (int i = 1; i < times.Count; i++)
        {
            var gap = (times[i] - times[i - 1]).TotalMinutes;
            if (smallest is null || gap < smallest) smallest = gap;
        }
        return smallest;
    }

    // Check the ordinary weekly pattern. A shorter interval due only to DST is handled in RunsAfter.
    internal static bool ConflictsWithGap(ScheduleTiming timing, int minimum) =>
        minimum > 1 && timing.Kind != "once" && SmallestGapMinutes(timing) is { } gap && gap < minimum;

    /// <summary>The next <paramref name="count"/> runs after <paramref name="after"/>, for previews.</summary>
    public static List<double> NextRuns(ScheduleTiming t, double after, int count, int minGapMinutes = 0) =>
        count <= 0 ? [] : RunsAfter(t, after, minGapMinutes).Take(count).ToList();

    private static IEnumerable<TimeSpan> TimesOn(ScheduleTiming t, DateTime day)
    {
        switch (t.Kind)
        {
            case "daily":
            case "weekdays":
                if (t.Kind == "weekdays" && day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) yield break;
                foreach (var ts in t.Times.Select(x => TimeHelper.TryParseClockTime(x, out var v) ? v : (TimeSpan?)null)
                             .Where(v => v.HasValue).Select(v => v!.Value).Distinct().OrderBy(v => v))
                    yield return ts;
                break;
            case "every":
                if (t.EveryMinutes < 1) yield break;
                var step = TimeSpan.FromMinutes(t.EveryMinutes);
                var wholeDay = TimeSpan.FromDays(1);
                if (!(TimeHelper.TryParseClockTime(t.WindowStart, out var ws) && TimeHelper.TryParseClockTime(t.WindowEnd, out var we) && ws != we))
                {
                    for (var at = TimeSpan.Zero; at < wholeDay; at += step) yield return at;
                }
                else if (we > ws)
                {
                    for (var at = ws; at <= we; at += step) yield return at;
                }
                else
                {
                    // A window past midnight, such as 22:00 to 02:00: first the early runs that carry on from the
                    // evening before, then this evening's.
                    for (var at = ws; at <= wholeDay + we; at += step)
                        if (at >= wholeDay) yield return at - wholeDay;
                    for (var at = ws; at < wholeDay; at += step) yield return at;
                }
                break;
        }
    }

    /// <summary>"Every 60 min, 08:00–22:00", "Daily at 08:00, 21:00", "Weekdays at 08:30", "Once, Dec 14 8:00 AM".</summary>
    public static string Describe(ScheduleTiming t) => t.Kind switch
    {
        "once" => "Once, " + TimeHelper.FromUnixSecondsEastern(t.At).ToString("MMM d h:mm tt", CultureInfo.InvariantCulture),
        "every" => $"Every {t.EveryMinutes} min" + (t.WindowStart.Length > 0 && t.WindowEnd.Length > 0 ? $", {t.WindowStart}–{t.WindowEnd}" : ""),
        "daily" => "Daily at " + string.Join(", ", t.Times),
        "weekdays" => "Weekdays at " + string.Join(", ", t.Times),
        _ => t.Kind
    };
}

/// <summary>A detached, ordered schedule list for one reader. Treat its entries as read-only.</summary>
public sealed class ScheduleSnapshot
{
    internal ScheduleStore Source { get; }
    public long Revision { get; }
    public IReadOnlyList<ScheduleConfig> Items { get; }
    public IReadOnlyList<ScheduleConfig> Waiting { get; }

    internal ScheduleSnapshot(ScheduleStore source, long revision, List<ScheduleConfig> items)
    {
        Source = source;
        Revision = revision;
        Items = items.AsReadOnly();
        Waiting = items.Where(s => s.State == "waiting").ToList().AsReadOnly();
    }
}

/// <summary>
/// Owns schedules.json. Every change goes through this store, which checks it (<see cref="Problem"/>), saves the file
/// and only then keeps it. Thread safe.
/// </summary>
public sealed class ScheduleStore
{
    public const string FileName = "schedules.json";
    public const string NoSuchSchedule = "There is no schedule with that id.";
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly object _sync = new();
    private readonly string _path;
    private List<ScheduleConfig> _items;
    private long _revision;

    /// <summary>Reuse the reader's copy until this store changes. Capture the data and revision together.</summary>
    public ScheduleSnapshot ReadSnapshot(ScheduleSnapshot? previous = null)
    {
        lock (_sync)
        {
            if (previous?.Source == this && previous.Revision == _revision) return previous;
            return new ScheduleSnapshot(this, _revision, All());
        }
    }

    /// <summary>Set when schedules.json could not be read; the damaged file is kept aside and the list starts empty.</summary>
    public string? LoadError { get; }

    public ScheduleStore(string dataDir)
    {
        _path = Path.Combine(dataDir, FileName);
        _items = [];
        if (!File.Exists(_path)) return;
        try
        {
            _items = JsonSerializer.Deserialize<List<ScheduleConfig>>(StateFiles.ReadAllText(_path), JsonOpts) ?? [];
            foreach (var s in _items) Normalize(s);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            LoadError = $"schedules.json could not be read ({ex.GetType().Name}); it was set aside and the schedule list starts empty.";
            StateFiles.SetAside(_path);
            _items = [];
        }
    }

    private static void Normalize(ScheduleConfig s)
    {
        s.Timing ??= new ScheduleTiming();
        s.Timing.Times ??= [];
        s.Timing.WindowStart ??= "";
        s.Timing.WindowEnd ??= "";
        s.History ??= [];
        s.Name ??= "";
        s.Target ??= "";
        s.TargetId ??= "";
        s.MadeBy ??= "";
        s.MadeVia ??= "window";
        s.Prompt ??= "";
        s.IfMissed = s.IfMissed == "once" ? "once" : "skip";
        if (s.State is not ("active" or "paused" or "waiting" or "ended")) s.State = "paused";
    }

    private static ScheduleConfig Clone(ScheduleConfig s) =>
        JsonSerializer.Deserialize<ScheduleConfig>(JsonSerializer.Serialize(s, JsonOpts), JsonOpts)!;

    /// <summary>A copy of every schedule, soonest first (waiting and paused ones after the active ones).</summary>
    public List<ScheduleConfig> All()
    {
        lock (_sync)
        {
            return _items.Select(Clone)
                .OrderBy(s => s.State switch { "waiting" => 0, "active" => 1, "paused" => 2, _ => 3 })
                .ThenBy(s => s.NextRun <= 0 ? double.MaxValue : s.NextRun).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public ScheduleConfig? Get(string id)
    {
        lock (_sync)
        {
            var s = _items.FirstOrDefault(x => x.Id == id);
            return s is null ? null : Clone(s);
        }
    }

    /// <summary>
    /// Applies a change to a copy of one schedule (or a new one when <paramref name="id"/> is null), checks it and saves.
    /// <paramref name="change"/> may throw <see cref="InvalidOperationException"/> to refuse; its message is returned.
    /// </summary>
    public (bool Ok, string Error, ScheduleConfig? Saved) Change(string? id, Func<ScheduleConfig, List<ScheduleConfig>, string?> change) =>
        ChangeCore(id, candidate => change(candidate, _items.Where(x => x.Id != candidate.Id).Select(Clone).ToList()));

    // Only the validator sees other stored items, under the lock. Callers receive a detached candidate.
    internal (bool Ok, string Error, ScheduleConfig? Saved) ChangeChecked(string? id, HubConfig cfg, double now,
        Func<ScheduleConfig, string?> edit, Func<ScheduleConfig, string?> finish) =>
        ChangeCore(id, candidate => edit(candidate)
            ?? Problem(candidate, _items.Where(x => x.Id != candidate.Id), cfg, now)
            ?? finish(candidate));

    internal (bool Ok, string Error, ScheduleConfig? Saved) ChangeOne(string id, Func<ScheduleConfig, string?> change) =>
        ChangeCore(id, change);

    private (bool Ok, string Error, ScheduleConfig? Saved) ChangeCore(string? id, Func<ScheduleConfig, string?> change)
    {
        lock (_sync)
        {
            ScheduleConfig candidate;
            ScheduleConfig? existing = null;
            if (id is null) candidate = new ScheduleConfig { Id = ConfigStore.NewId() };
            else
            {
                existing = _items.FirstOrDefault(x => x.Id == id);
                if (existing is null) return (false, NoSuchSchedule, null);
                candidate = Clone(existing);
            }
            var refusal = change(candidate);
            if (refusal is not null) return (false, refusal, null);
            Normalize(candidate);
            candidate.Revision = (existing?.Revision ?? 0) + 1;
            var next = _items.Where(x => x.Id != candidate.Id).ToList();
            next.Add(Clone(candidate)); // Requests and callbacks can retain references to the candidate.
            try { StateFiles.WriteAtomic(_path, JsonSerializer.Serialize(next, JsonOpts)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (false, $"Could not save schedules.json: {ex.Message}", null);
            }
            _items = next;
            _revision++;
            return (true, "", Clone(candidate));
        }
    }

    public (bool Ok, string Error) Delete(string id)
    {
        lock (_sync)
        {
            var next = _items.Where(x => x.Id != id).ToList();
            if (next.Count == _items.Count) return (false, NoSuchSchedule);
            try { StateFiles.WriteAtomic(_path, JsonSerializer.Serialize(next, JsonOpts)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (false, $"Could not save schedules.json: {ex.Message}");
            }
            _items = next;
            _revision++;
            return (true, "");
        }
    }

    /// <summary>Keeps schedules pointing at the right agents and groups after renames; drops nothing (a schedule for a
    /// removed target is paused by the engine when it would run).</summary>
    public void RenameTarget(string oldName, string newName, bool isGroup)
    {
        lock (_sync)
        {
            bool any = false;
            foreach (var s in _items)
            {
                bool changed = false;
                if (s.TargetIsGroup == isGroup && s.Target.Equals(oldName, StringComparison.OrdinalIgnoreCase)) { s.Target = newName; changed = true; }
                if (!isGroup && s.MadeBy.Equals(oldName, StringComparison.OrdinalIgnoreCase)) { s.MadeBy = newName; changed = true; }
                if (!isGroup && s.ChangedBy is { } c && c.Equals(oldName, StringComparison.OrdinalIgnoreCase)) { s.ChangedBy = newName; changed = true; }
                if (!changed) continue;
                s.Revision++; // its text changed: an OK given before the rename no longer matches it
                any = true;
            }
            if (!any) return;
            _revision++; // Renames change the live list even when persistence must be retried.
            try { StateFiles.WriteAtomic(_path, JsonSerializer.Serialize(_items, JsonOpts)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* saved again with the next change */ }
        }
    }

    // ----- The rules ---------------------------------------------------------------------------------------------

    /// <summary>
    /// What is wrong with a schedule, or null. The one place the schedule rules live: the window, the local API and the
    /// MCP connector all save through it. <paramref name="others"/> are the other schedules, for the per-target limit.
    /// </summary>
    /// <summary>The shortest real time between two runs of one schedule, from the settings.</summary>
    public static int MinGapMinutes(HubConfig cfg) => Math.Max(1, cfg.Settings.ScheduleMinMinutes);

    /// <summary>
    /// How many schedules in <paramref name="all"/> that haven't ended wake the same agent or group as
    /// <paramref name="s"/> (itself included when it is in the list): the count the per-target limit is about.
    /// </summary>
    public static int CountFor(HubConfig cfg, IEnumerable<ScheduleConfig> all, ScheduleConfig s) =>
        all.Count(o => o.State != "ended" && ScheduleTargets.Same(cfg, o, s));

    public static string? Problem(ScheduleConfig s, IEnumerable<ScheduleConfig> others, HubConfig cfg, double now)
    {
        if (string.IsNullOrWhiteSpace(s.Target) && string.IsNullOrWhiteSpace(s.TargetId)) return "Choose an agent or group to wake.";
        var st = cfg.Settings;
        if (string.IsNullOrWhiteSpace(s.Name)) return "Give the schedule a name.";
        if (s.Name.Length > ScheduleConfig.MaxNameLength) return $"A schedule name can be at most {ScheduleConfig.MaxNameLength} characters.";
        if (string.IsNullOrWhiteSpace(s.Prompt)) return "Write the prompt the agent will get.";
        if (s.Prompt.Length > ScheduleConfig.MaxPromptLength) return $"The prompt can be at most {ScheduleConfig.MaxPromptLength} characters.";
        if (SafetyChecks.HasSecret(s.Prompt) || SafetyChecks.HasSecret(s.Name)) return "The prompt looks like it contains a key, token or password, so it was not saved.";
        var targetName = SafetyChecks.ForWakeMessage(s.Target, 60);
        var kindWord = s.TargetIsGroup ? "group" : "agent";
        if ((s.TargetIsGroup ? ScheduleTargets.Group(cfg, s) is null : ScheduleTargets.Agent(cfg, s) is null))
            return s.TargetId.Length > 0
                ? $"The {kindWord} this schedule wakes ('{targetName}') was removed. Choose who to wake again."
                : $"There is no {kindWord} named '{targetName}'.";

        var t = s.Timing;
        if (!ScheduleClock.Kinds.Contains(t.Kind)) return "When must be once, every, daily or weekdays.";
        switch (t.Kind)
        {
            case "once":
                if (t.At <= 0) return "Pick the date and time for the one-time wake.";
                if (s.State != "ended" && t.At <= now - 60) return "The one-time wake is in the past. Pick a later time.";
                break;
            case "every":
                int min = Math.Max(1, st.ScheduleMinMinutes);
                if (t.EveryMinutes < min) return $"Wakes can be at most every {min} minutes (Settings, Safety & Schedules).";
                if (t.EveryMinutes > 1440) return "Every N minutes can be at most 1440 (once a day).";
                bool hasStart = t.WindowStart.Length > 0, hasEnd = t.WindowEnd.Length > 0;
                if (hasStart != hasEnd) return "Give both ends of the time window, or neither.";
                if (hasStart && (!TimeHelper.TryParseClockTime(t.WindowStart, out _) || !TimeHelper.TryParseClockTime(t.WindowEnd, out _)))
                    return "Window times must be 24-hour times like 08:00 and 22:00.";
                break;
            default:
                if (t.Times.Count == 0) return "Add at least one time of day, like 08:00.";
                if (t.Times.Count > 24) return "A schedule can have at most 24 times a day.";
                foreach (var x in t.Times)
                    if (!TimeHelper.TryParseClockTime(x, out _)) return $"'{SafetyChecks.ForWakeMessage(x, 20)}' isn't a 24-hour time like 08:00.";
                var parsed = t.Times.Select(x => { TimeHelper.TryParseClockTime(x, out var v); return v; }).OrderBy(v => v).ToList();
                int gap = Math.Max(1, st.ScheduleMinMinutes);
                for (int i = 1; i < parsed.Count; i++)
                    if ((parsed[i] - parsed[i - 1]).TotalMinutes < gap) return $"Times of day must be at least {gap} minutes apart.";
                break;
        }
        if (t.Kind != "once" && ScheduleClock.SmallestGapMinutes(t) is { } smallest && smallest < Math.Max(1, st.ScheduleMinMinutes))
            return t.Kind == "every"
                ? $"With these settings two wakes come only {smallest:0} minutes apart around midnight; they must be at least {Math.Max(1, st.ScheduleMinMinutes)} minutes apart."
                : $"Times of day must be at least {Math.Max(1, st.ScheduleMinMinutes)} minutes apart across midnight as well (the last time of one day and the first of the next).";
        if (s.MaxRuns < 0) return "Ends after N runs must be 0 (never) or more.";
        if (st.ScheduleMaxPerTarget > 0 && s.State != "ended")
        {
            int count = CountFor(cfg, others, s) + 1;
            if (count > st.ScheduleMaxPerTarget)
                return $"{s.Target} already has {count - 1} schedules; the limit is {st.ScheduleMaxPerTarget} (Settings, Safety & Schedules).";
        }
        return null;
    }

    /// <summary>How many schedules (not ended) wake this agent or group directly.</summary>
    public int CountFor(string target, bool isGroup)
    {
        lock (_sync)
            return _items.Count(o => o.State != "ended" && o.TargetIsGroup == isGroup && o.Target.Equals(target, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>A request to make or change a schedule, as it arrives from the window, the local API or the MCP connector.</summary>
public sealed class ScheduleRequest
{
    public string? Name { get; set; }
    public string? Target { get; set; }
    public bool? TargetIsGroup { get; set; }
    /// <summary>The agent's or group's id: names exactly which one to wake (the window always sends it).</summary>
    public string? TargetId { get; set; }
    public ScheduleTiming? Timing { get; set; }
    public string? Prompt { get; set; }
    public string? IfMissed { get; set; }
    public int? MaxRuns { get; set; }
    public double? EndAt { get; set; }

    /// <summary>Reads a JSON body: name, target, target_id, target_is_group, when {kind, at, every_minutes, window_start,
    /// window_end, times}, prompt, if_missed, max_runs, end_at. Unknown fields are refused.</summary>
    public static ScheduleRequest FromJson(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("Send a JSON object.");
        var known = new[] { "name", "target", "target_id", "target_is_group", "when", "prompt", "if_missed", "max_runs", "end_at" };
        foreach (var p in root.EnumerateObject())
            if (!known.Contains(p.Name)) throw new FormatException($"Unknown field '{p.Name}'. Fields: {string.Join(", ", known)}.");
        var r = new ScheduleRequest
        {
            Name = Str(root, "name"),
            Target = Str(root, "target"),
            TargetId = Str(root, "target_id"),
            Prompt = Str(root, "prompt"),
            IfMissed = Str(root, "if_missed")
        };
        if (root.TryGetProperty("target_is_group", out var g) && g.ValueKind is JsonValueKind.True or JsonValueKind.False) r.TargetIsGroup = g.GetBoolean();
        if (root.TryGetProperty("max_runs", out var m) && m.ValueKind == JsonValueKind.Number) r.MaxRuns = m.GetInt32();
        if (root.TryGetProperty("end_at", out var e)) r.EndAt = ParseTime(e, "end_at");
        if (root.TryGetProperty("when", out var w))
        {
            if (w.ValueKind != JsonValueKind.Object) throw new FormatException("'when' must be an object, like {\"kind\":\"daily\",\"times\":[\"08:00\"]}.");
            var t = new ScheduleTiming { Kind = (Str(w, "kind") ?? "").ToLowerInvariant() };
            foreach (var p in w.EnumerateObject())
                if (p.Name is not ("kind" or "at" or "every_minutes" or "window_start" or "window_end" or "times"))
                    throw new FormatException($"Unknown field 'when.{p.Name}'.");
            if (w.TryGetProperty("at", out var at)) t.At = ParseTime(at, "when.at");
            if (w.TryGetProperty("every_minutes", out var em) && em.ValueKind == JsonValueKind.Number) t.EveryMinutes = em.GetInt32();
            t.WindowStart = Str(w, "window_start") ?? "";
            t.WindowEnd = Str(w, "window_end") ?? "";
            if (w.TryGetProperty("times", out var ts) && ts.ValueKind == JsonValueKind.Array)
                t.Times = ts.EnumerateArray().Select(x => x.GetString() ?? "").Select(x => x.Trim()).ToList();
            r.Timing = t;
        }
        return r;
    }

    private static string? Str(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Unix seconds, or an Eastern "yyyy-MM-dd HH:mm" string.</summary>
    private static double ParseTime(JsonElement v, string field)
    {
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && DateTime.TryParseExact(v.GetString(), ["yyyy-MM-dd HH:mm", "yyyy-MM-ddTHH:mm"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return TimeHelper.EasternToUnix(dt);
        if (v.ValueKind == JsonValueKind.Null) return 0;
        throw new FormatException($"'{field}' must be Unix seconds or an Eastern time like \"2026-12-14 08:00\".");
    }

    /// <summary>Copies the fields that were sent onto <paramref name="s"/>, cleaning name and prompt.</summary>
    public void ApplyTo(ScheduleConfig s)
    {
        if (Name is not null) s.Name = ScheduleText.CleanName(Name);
        if (Target is not null) s.Target = Target.Trim();
        if (TargetIsGroup is { } g) s.TargetIsGroup = g;
        if (TargetId is not null) s.TargetId = TargetId.Trim();
        if (Timing is not null)
        {
            // Fields a newer version added to the timing are kept: this version can't know what they mean, so it
            // never drops them (the window always sends the whole timing it shows).
            if (Timing.Unknown is null && s.Timing.Unknown is { Count: > 0 } kept) Timing.Unknown = new(kept);
            s.Timing = Timing;
        }
        if (Prompt is not null) s.Prompt = ScheduleText.CleanPrompt(Prompt);
        if (IfMissed is not null) s.IfMissed = IfMissed.Trim().ToLowerInvariant() == "once" ? "once" : "skip";
        if (MaxRuns is { } m) s.MaxRuns = m;
        if (EndAt is { } e) s.EndAt = e;
    }
}

/// <summary>
/// Finds a schedule's agent or group by its id, so renames are followed and a new agent or group that takes a removed
/// one's name never gets its schedules. Only a schedule saved before ids were kept is found by name.
/// </summary>
public static class ScheduleTargets
{
    public static RecipientConfig? Agent(HubConfig cfg, ScheduleConfig s) => s.TargetIsGroup ? null :
        s.TargetId.Length > 0
            ? cfg.Recipients.FirstOrDefault(r => r.Id == s.TargetId)
            : cfg.Recipients.FirstOrDefault(r => r.Name.Equals(s.Target.Trim(), StringComparison.OrdinalIgnoreCase));

    public static GroupConfig? Group(HubConfig cfg, ScheduleConfig s) => !s.TargetIsGroup ? null :
        s.TargetId.Length > 0 ? cfg.Groups.FirstOrDefault(g => g.Id == s.TargetId) : GroupRouting.Find(cfg, s.Target);

    /// <summary>
    /// Whether two schedules wake the same agent or group: compared by the one each finds (so a rename doesn't split
    /// them, and a removed one's schedules don't count for a new one with its name); by name only when neither is found.
    /// </summary>
    public static bool Same(HubConfig cfg, ScheduleConfig a, ScheduleConfig b)
    {
        if (a.TargetIsGroup != b.TargetIsGroup) return false;
        var idA = Id(cfg, a);
        var idB = Id(cfg, b);
        if (idA is not null || idB is not null) return idA == idB;
        return a.TargetId.Length == 0 && b.TargetId.Length == 0 && a.Target.Equals(b.Target, StringComparison.OrdinalIgnoreCase)
               || a.TargetId.Length > 0 && a.TargetId == b.TargetId;
    }

    private static string? Id(HubConfig cfg, ScheduleConfig s) => s.TargetIsGroup ? Group(cfg, s)?.Id : Agent(cfg, s)?.Id;

    /// <summary>The target's current name (it may have been renamed since the schedule was saved).</summary>
    public static string Name(HubConfig cfg, ScheduleConfig s) =>
        (s.TargetIsGroup ? Group(cfg, s)?.Name : Agent(cfg, s)?.Name) ?? s.Target;

    /// <summary>The agents a run reaches: the agent, or the group's active members (turned-off agents included, so they are reported).</summary>
    public static List<RecipientConfig> Members(HubConfig cfg, ScheduleConfig s)
    {
        if (!s.TargetIsGroup) return Agent(cfg, s) is { } a ? [a] : [];
        var g = Group(cfg, s);
        return g is null ? [] : cfg.Recipients.Where(r => g.IsActiveMember(r.Name)).ToList();
    }
}
