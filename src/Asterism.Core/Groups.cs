using System.Text.Json.Serialization;

namespace Asterism.Core;

/// <summary>
/// A named team of recipients with its own watched folders. Every member is alerted for the group's folders as if they
/// were its own; a member can be paused in one group without leaving it. Groups never contain other groups.
/// </summary>
public sealed class GroupConfig
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    /// <summary>Recipient names. Renames and deletes of recipients are carried here when the configuration is saved.</summary>
    [JsonPropertyName("members")] public List<string> Members { get; set; } = [];
    /// <summary>Members who get nothing from this group's folders for now. Always a subset of <see cref="Members"/>.</summary>
    [JsonPropertyName("paused_members")] public List<string> PausedMembers { get; set; } = [];
    [JsonPropertyName("folders")] public List<string> Folders { get; set; } = [];
    /// <summary>Unix seconds.</summary>
    [JsonPropertyName("created")] public double Created { get; set; }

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
