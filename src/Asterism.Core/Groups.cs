using System.Text.Json;
using System.Text.Json.Serialization;

namespace Asterism.Core;

/// <summary>
/// A named team of recipients with its own watched folders. Every member is alerted for the group's folders as if they
/// were its own; a member can be paused in one group without leaving it. Groups never contain other groups.
/// </summary>
public sealed class GroupConfig
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    /// <summary>Recipient names. Renames and deletes of recipients are carried here when the configuration is saved.</summary>
    [JsonPropertyName("members")] public List<string> Members { get; set; } = [];
    /// <summary>Members who get nothing from this group's folders for now. Always a subset of <see cref="Members"/>.</summary>
    [JsonPropertyName("paused_members")] public List<string> PausedMembers { get; set; } = [];
    [JsonPropertyName("folders")] public List<string> Folders { get; set; } = [];
    /// <summary>Unix seconds.</summary>
    [JsonPropertyName("created")] public double Created { get; set; }
    /// <summary>Wake limits and batching for alerts from this group's folders.</summary>
    [JsonPropertyName("alert_rules")] public GroupAlertRules AlertRules { get; set; } = new();

    public bool HasMember(string name) => Members.Any(m => m.Equals(name, StringComparison.OrdinalIgnoreCase));

    public bool IsPaused(string name) => PausedMembers.Any(m => m.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A member that is not paused here. Whether the recipient itself is turned on is checked separately.</summary>
    public bool IsActiveMember(string name) => HasMember(name) && !IsPaused(name);
}

/// <summary>One folder a recipient is alerted for, and every reason it is: "own" and/or the names of groups.</summary>
public sealed record EffectiveFolder(string Path, IReadOnlyList<string> Via)
{
    public const string Own = "own";
    public bool IsOwn => Via.Contains(Own);
    public IEnumerable<string> Groups => Via.Where(v => v != Own);
}

/// <summary>The one place that decides which folders reach a recipient: its own folders plus its active groups' folders.</summary>
public static class GroupRouting
{
    public static IEnumerable<GroupConfig> GroupsOf(HubConfig cfg, string recipientName) =>
        cfg.Groups.Where(g => g.HasMember(recipientName));

    /// <summary>
    /// Every folder the recipient is alerted for, each once, own folders first. Paused memberships add nothing.
    /// Whether the recipient is turned on is not considered here.
    /// </summary>
    public static List<EffectiveFolder> EffectiveFolders(HubConfig cfg, RecipientConfig r)
    {
        var root = cfg.Settings.FeedbackRoot;
        var order = new List<string>();
        var via = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void Add(string raw, string source)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var path = ConfigStore.NormalizeFolderPath(raw, root);
            if (!via.TryGetValue(path, out var list))
            {
                via[path] = list = [];
                order.Add(path);
            }
            if (!list.Contains(source)) list.Add(source);
        }
        foreach (var f in r.Folders.Concat(r.ExtraFolders)) Add(f, EffectiveFolder.Own);
        foreach (var g in cfg.Groups.Where(g => g.IsActiveMember(r.Name)))
            foreach (var f in g.Folders) Add(f, g.Name);
        return order.Select(p => new EffectiveFolder(p, via[p])).ToList();
    }

    /// <summary>True when a file in <paramref name="normalizedFolder"/> should alert this recipient (own or group folder).</summary>
    public static bool Watches(HubConfig cfg, RecipientConfig r, string normalizedFolder)
    {
        if (r.WatchesFolder(normalizedFolder, cfg.Settings.FeedbackRoot)) return true;
        var root = cfg.Settings.FeedbackRoot;
        return cfg.Groups.Any(g => g.IsActiveMember(r.Name)
            && g.Folders.Any(f => ConfigStore.NormalizeFolderPath(f, root).Equals(normalizedFolder, StringComparison.OrdinalIgnoreCase)));
    }

    public static GroupConfig? Find(HubConfig cfg, string? name) =>
        cfg.Groups.FirstOrDefault(g => g.Name.Equals((name ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Keeps group memberships pointing at the right recipients after a change: a renamed recipient (same id, new name)
    /// is renamed in every group, and a deleted one is removed. <paramref name="before"/> is the configuration being replaced.
    /// </summary>
    public static void CarryRecipientChanges(HubConfig before, HubConfig after)
    {
        if (after.Groups.Count == 0) return;
        var afterById = after.Recipients.Where(r => !string.IsNullOrEmpty(r.Id)).ToDictionary(r => r.Id, r => r.Name);
        var afterNames = new HashSet<string>(after.Recipients.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var deleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var old in before.Recipients)
        {
            if (string.IsNullOrEmpty(old.Id)) continue;
            if (afterById.TryGetValue(old.Id, out var newName))
            {
                if (!newName.Equals(old.Name, StringComparison.Ordinal)) renamed[old.Name] = newName;
            }
            else if (!afterNames.Contains(old.Name))
            {
                deleted.Add(old.Name);
            }
        }
        if (renamed.Count == 0 && deleted.Count == 0) return;

        List<string> Fix(List<string> names) => names
            .Where(n => !deleted.Contains(n))
            .Select(n => renamed.TryGetValue(n, out var nn) ? nn : n)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var g in after.Groups)
        {
            g.Members = Fix(g.Members);
            g.PausedMembers = Fix(g.PausedMembers);
        }
    }

    /// <summary>The rule for group names: shown in lists and used as a send target, so short and plain.</summary>
    public static bool IsValidGroupName(string? name, out string reason)
    {
        var n = (name ?? "").Trim();
        if (n.Length == 0) { reason = "A group needs a name."; return false; }
        if (n.Length > 60) { reason = $"Group name '{n[..20]}…' is longer than 60 characters."; return false; }
        if (n.Any(char.IsControl) || n.IndexOfAny(['/', '\\', '"']) >= 0)
        { reason = $"Group name '{n}' must not contain slashes, quotes or control characters."; return false; }
        reason = "";
        return true;
    }
}

/// <summary>
/// A group's own wake limits and batching, for alerts that come from the group's folders. The defaults change nothing:
/// the app's wake limits and each agent's own batching apply. A change can last until a set time.
/// </summary>
public sealed class GroupAlertRules
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>app (the app's limits), off (no wake limits for this group's folders) or custom.</summary>
    [JsonPropertyName("wake_mode")] public string WakeMode { get; set; } = "app";
    [JsonPropertyName("wakes_per_hour")] public int WakesPerHour { get; set; } = 60;
    [JsonPropertyName("wakes_per_day")] public int WakesPerDay { get; set; } = 600;
    [JsonPropertyName("replies_in_a_row")] public int RepliesInARow { get; set; } = 40;
    /// <summary>0: no end. Otherwise the Unix time when the group goes back to the app's limits.</summary>
    [JsonPropertyName("wake_until")] public double WakeUntil { get; set; }
    /// <summary>agent (each agent's own batching), now (send right away) or custom.</summary>
    [JsonPropertyName("batch_mode")] public string BatchMode { get; set; } = "agent";
    [JsonPropertyName("batch_minutes")] public int BatchMinutes { get; set; } = 10;
    /// <summary>0: no end. Otherwise the Unix time when the group goes back to each agent's own batching.</summary>
    [JsonPropertyName("batch_until")] public double BatchUntil { get; set; }

    public string EffectiveWakeMode(double now) => WakeUntil > 0 && now >= WakeUntil ? "app" : WakeMode;
    public string EffectiveBatchMode(double now) => BatchUntil > 0 && now >= BatchUntil ? "agent" : BatchMode;

    /// <summary>True when, at <paramref name="now"/>, these rules differ from the app's.</summary>
    public bool Differs(double now) => EffectiveWakeMode(now) != "app" || EffectiveBatchMode(now) != "agent";

    /// <summary>Short badges for the window: "Limits off", "Custom wake limits", "Alerts right away", "Batched every 10 min".</summary>
    public List<string> Badges(double now)
    {
        var list = new List<string>();
        switch (EffectiveWakeMode(now))
        {
            case "off": list.Add("Limits off"); break;
            case "custom": list.Add("Custom wake limits"); break;
        }
        switch (EffectiveBatchMode(now))
        {
            case "now": list.Add("Alerts right away"); break;
            case "custom": list.Add($"Batched every {BatchMinutes} min"); break;
        }
        return list;
    }

    public static string? Problem(GroupAlertRules r)
    {
        if (r.WakeMode is not ("app" or "off" or "custom")) return "wake limits must be app, off or custom.";
        if (r.BatchMode is not ("agent" or "now" or "custom")) return "batching must be agent, now or custom.";
        if (r.WakesPerHour is < 0 or > 100_000 || r.WakesPerDay is < 0 or > 100_000) return "wake limits must be 0 (no limit) or a whole number up to 100,000.";
        if (r.RepliesInARow is < 0 or > 10_000) return "replies in a row must be 0 (no limit) or a whole number up to 10,000.";
        if (r.BatchMinutes is < 1 or > 1440) return "batching minutes must be between 1 and 1440.";
        return null;
    }
}

/// <summary>The wake limits and batching that apply to one alert for one agent.</summary>
/// <param name="LimitsOff">No wake budget and no loop guard for this alert.</param>
/// <param name="PerHour">Wakes per agent per hour (0 = no limit).</param>
/// <param name="PerDay">Wakes per agent per day (0 = no limit).</param>
/// <param name="HopLimit">Agent notes in a row on one chain before it is held (0 = no limit).</param>
/// <param name="Batch">Whether the alert waits to be batched.</param>
/// <param name="BatchMinutes">The batch window in minutes.</param>
/// <param name="Note">"" when only the app's rules and the agent's own batching apply; otherwise which group rule did.</param>
public sealed record AlertRule(bool LimitsOff, int PerHour, int PerDay, int HopLimit, bool Batch, int BatchMinutes, string Note)
{
    /// <summary>
    /// The one place that decides the limits and batching for an alert from <paramref name="normalizedFolder"/> to
    /// <paramref name="r"/>. Start from the app's wake limits and the agent's own batching; then every group the agent
    /// is an active member of that has this folder applies its rules, and when several do, the most generous wins
    /// (limits off over custom; custom limits take the highest numbers; right away over batched; the shortest batch).
    /// The sidebar's Wake limits switch still wins over everything: off there is off everywhere.
    /// </summary>
    public static AlertRule For(HubConfig cfg, RecipientConfig r, string normalizedFolder, double now)
    {
        var s = cfg.Settings;
        bool off = !s.WakeGuardsEnabled;
        int perHour = s.WakeLimitPerHour, perDay = s.WakeLimitPerDay, hop = s.LoopHopLimit;
        bool batch = r.Batching.Enabled;
        int minutes = Math.Max(1, r.Batching.Minutes);
        var notes = new List<string>();
        if (string.IsNullOrEmpty(normalizedFolder)) return new(off, perHour, perDay, hop, batch, minutes, "");

        var root = s.FeedbackRoot;
        var groups = cfg.Groups.Where(g => g.IsActiveMember(r.Name)
            && g.Folders.Any(f => ConfigStore.NormalizeFolderPath(f, root).Equals(normalizedFolder, StringComparison.OrdinalIgnoreCase))).ToList();

        bool anyCustomWake = false;
        int cHour = 0, cDay = 0, cHop = 0;
        static int Max(int a, int b) => a == 0 || b == 0 ? 0 : Math.Max(a, b); // 0 means no limit, the most generous
        bool anyNow = false;
        int? customMinutes = null;
        foreach (var g in groups)
        {
            var rules = g.AlertRules;
            var badges = rules.Badges(now);
            if (badges.Count > 0) notes.Add($"{g.Name} ({string.Join(", ", badges).ToLowerInvariant()})");
            switch (rules.EffectiveWakeMode(now))
            {
                case "off": off = true; break;
                case "custom":
                    if (!anyCustomWake) { cHour = rules.WakesPerHour; cDay = rules.WakesPerDay; cHop = rules.RepliesInARow; anyCustomWake = true; }
                    else { cHour = Max(cHour, rules.WakesPerHour); cDay = Max(cDay, rules.WakesPerDay); cHop = Max(cHop, rules.RepliesInARow); }
                    break;
            }
            switch (rules.EffectiveBatchMode(now))
            {
                case "now": anyNow = true; break;
                case "custom": customMinutes = customMinutes is null ? rules.BatchMinutes : Math.Min(customMinutes.Value, rules.BatchMinutes); break;
            }
        }
        if (anyCustomWake && s.WakeGuardsEnabled) { perHour = cHour; perDay = cDay; hop = cHop; }
        if (anyNow) batch = false;
        else if (customMinutes is { } cm) { batch = true; minutes = cm; }
        var note = notes.Count == 0 ? "" : "group rule: " + string.Join("; ", notes);
        return new(off, perHour, perDay, hop, batch, minutes, note);
    }
}
