using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Asterism.Core;

/// <summary>Where a reply chain stood when a recipient was last woken: the chain's id and how many agent notes in a row it had.</summary>
public sealed class ChainMark
{
    public string Chain { get; set; } = "";
    public int Hop { get; set; }
    public double Time { get; set; }
}

/// <summary>A note's text seen before: its file, when, and who was told, so the same text under another name or in
/// another folder is not announced again to those recipients.</summary>
public sealed class SeenContent
{
    public string File { get; set; } = "";
    public string Folder { get; set; } = "";
    public double Time { get; set; }
    /// <summary>The recipients already told about this text. Empty in ledgers from before 1.1.3.</summary>
    public List<string> Recipients { get; set; } = [];
}

/// <summary>An alert that failed for one recipient, kept until it is redelivered or dismissed.</summary>
public sealed class UndeliveredItem
{
    public string Id { get; set; } = "";
    public double Time { get; set; }
    public string RecipientId { get; set; } = "";
    public string RecipientName { get; set; } = "";
    public string Outcome { get; set; } = "";
    public string Detail { get; set; } = "";
    public NoticePayload Notice { get; set; } = new();
}

/// <summary>One row of the Dashboard's "Needs you" list: an alert held by a wake guard, or one that was not delivered.</summary>
public sealed class AttentionItem
{
    public string Id { get; set; } = "";
    /// <summary>loop, budget or undelivered.</summary>
    public string Kind { get; set; } = "";
    public string RecipientName { get; set; } = "";
    public string File { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Reason { get; set; } = "";
    public double Time { get; set; }
    /// <summary>True while a redelivery of this alert is running.</summary>
    public bool Sending { get; set; }
}

/// <summary>
/// The wake guards' memory: wake times per recipient (for the budgets), the reply chain each recipient was last woken
/// in (for the loop guard) and the note texts already announced (so one note never wakes anyone twice).
/// Not thread safe: the engine calls it under its own lock.
/// </summary>
public sealed class GuardLedger
{
    /// <summary>A note counts as a reply in a chain when its author was woken in that chain this recently.</summary>
    public const double ChainWindowSeconds = 3600;
    /// <summary>How long a note's text is remembered.</summary>
    public const double ContentKeepSeconds = 7 * 86400;
    private const double WakeKeepSeconds = 86400;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private sealed class State
    {
        public Dictionary<string, List<double>> Wakes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ChainMark> Chains { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, SeenContent> Content { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly string _path;
    private State _state;

    public GuardLedger(string dataDir)
    {
        _path = Path.Combine(dataDir, "guards.json");
        _state = Load();
    }

    private State Load()
    {
        if (!File.Exists(_path)) return new State();
        try
        {
            var s = JsonSerializer.Deserialize<State>(StateFiles.ReadAllText(_path), JsonOpts) ?? new State();
            s.Wakes = new(s.Wakes ?? new(), StringComparer.OrdinalIgnoreCase);
            s.Chains = new(s.Chains ?? new(), StringComparer.OrdinalIgnoreCase);
            s.Content = new(s.Content ?? new(), StringComparer.OrdinalIgnoreCase);
            return s;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            StateFiles.SetAside(_path);
            return new State();
        }
    }

    public void Save()
    {
        try { StateFiles.WriteAtomic(_path, JsonSerializer.Serialize(_state, JsonOpts)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* rebuilt from new wakes */ }
    }

    /// <summary>The event id of a note: a hash of its text with line endings and outer space evened out.</summary>
    public static string ContentId(string text)
    {
        var norm = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(norm)))[..16].ToLowerInvariant();
    }

    /// <summary>The earlier file with the same text, if one was announced in the last 7 days.</summary>
    public SeenContent? SeenBefore(string contentId, double now) =>
        _state.Content.TryGetValue(contentId, out var seen) && now - seen.Time < ContentKeepSeconds ? seen : null;

    /// <summary>Records that these recipients were told about the text. A copy for more recipients adds to the
    /// earlier record and keeps its first file and time.</summary>
    public void RememberContent(string contentId, string file, string folder, IEnumerable<string> recipients, double now)
    {
        if (SeenBefore(contentId, now) is { } seen)
        {
            foreach (var name in recipients)
                if (!seen.Recipients.Contains(name, StringComparer.OrdinalIgnoreCase)) seen.Recipients.Add(name);
        }
        else
            _state.Content[contentId] = new SeenContent { File = file, Folder = folder, Time = now, Recipients = recipients.ToList() };
        foreach (var old in _state.Content.Where(kv => now - kv.Value.Time >= ContentKeepSeconds).Select(kv => kv.Key).ToList())
            _state.Content.Remove(old);
    }

    /// <summary>
    /// The chain a new note belongs to. A note by an agent that was woken in a chain within the last hour continues that
    /// chain, one hop further; any other note (a person's, an unknown author's, or an agent's own idea) starts a new chain.
    /// </summary>
    public (string Chain, int Hop) ChainFor(string? authorRecipient, bool authorIsAgent, string eventId, double now)
    {
        if (authorRecipient is null || !authorIsAgent) return (eventId, 0);
        if (_state.Chains.TryGetValue(authorRecipient, out var mark) && now - mark.Time < ChainWindowSeconds)
            return (mark.Chain, mark.Hop + 1);
        return (eventId, 1);
    }

    /// <summary>Records that a recipient was woken in a chain (the furthest chain, when a batch held several).</summary>
    public void MarkWoken(string recipient, string chain, int hop, double now)
    {
        _state.Chains[recipient] = new ChainMark { Chain = chain, Hop = hop, Time = now };
    }

    /// <summary>The owner released a held chain: it starts again from zero for everyone in it.</summary>
    public void ResetChain(string chain)
    {
        foreach (var mark in _state.Chains.Values.Where(m => m.Chain == chain)) mark.Hop = 0;
    }

    public void CountWake(string recipient, double now)
    {
        if (!_state.Wakes.TryGetValue(recipient, out var list)) _state.Wakes[recipient] = list = [];
        list.Add(now);
        list.RemoveAll(t => now - t >= WakeKeepSeconds);
    }

    /// <summary>When the recipient was last woken, or null when it hasn't been in the time kept.</summary>
    public double? LastWake(string recipient) =>
        _state.Wakes.TryGetValue(recipient, out var list) && list.Count > 0 ? list.Max() : null;

    public int WakesSince(string recipient, double since) =>
        _state.Wakes.TryGetValue(recipient, out var list) ? list.Count(t => t > since) : 0;

    public int TeamWakesSince(double since) => _state.Wakes.Values.Sum(list => list.Count(t => t > since));

    /// <summary>
    /// Why a recipient may not be woken now ("" when it may), and when the budget allows a wake again.
    /// </summary>
    public (string Why, double? FreeAt) BudgetBlock(string recipient, HubSettings s, double now) =>
        BudgetBlock(recipient, s, now, s.WakeLimitPerHour, s.WakeLimitPerDay);

    /// <summary>As above, with this alert's own per-agent limits (a group's custom limits); the team limit stays the app's.</summary>
    public (string Why, double? FreeAt) BudgetBlock(string recipient, HubSettings s, double now, int perHour, int perDay)
    {
        (string Why, double? FreeAt) Check(int limit, double seconds, IEnumerable<double> times, string words)
        {
            if (limit <= 0) return ("", null);
            var inWindow = times.Where(t => t > now - seconds).OrderBy(t => t).ToList();
            if (inWindow.Count < limit) return ("", null);
            return (words, inWindow[inWindow.Count - limit] + seconds);
        }

        var own = _state.Wakes.TryGetValue(recipient, out var l) ? l : [];
        foreach (var (why, freeAt) in new[]
                 {
                     Check(perHour, 3600, own, $"{recipient} reached {perHour} wakes in an hour"),
                     Check(perDay, 86400, own, $"{recipient} reached {perDay} wakes in a day"),
                     Check(s.TeamWakeLimitPerHour, 3600, _state.Wakes.Values.SelectMany(x => x), $"all agents together reached {s.TeamWakeLimitPerHour} wakes in an hour")
                 })
            if (why.Length > 0) return (why, freeAt);
        return ("", null);
    }

    public void RenameRecipient(string oldName, string newName)
    {
        if (_state.Wakes.Remove(oldName, out var w)) _state.Wakes[newName] = w;
        if (_state.Chains.Remove(oldName, out var c)) _state.Chains[newName] = c;
        Save();
    }
}
