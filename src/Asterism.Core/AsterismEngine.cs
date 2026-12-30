using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Asterism.Core;

public sealed class RecentAlertRecord
{
    public string Id { get; set; } = "";
    public double Time { get; set; }
    public string TimeEt { get; set; } = "";
    public string File { get; set; } = "";
    public string Folder { get; set; } = "";
    public string FolderPath { get; set; } = "";
    public string DriveUrl { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subject { get; set; } = "";
    public string TopicSlug { get; set; } = "";
    public string Body { get; set; } = "";
    public bool NeedsReply { get; set; }
    public string Summary { get; set; } = "";
    public string NoticeType { get; set; } = "notice";
    public List<BatchItemInfo>? BatchItems { get; set; }
    /// <summary>Recorded by the automated tests' simulated engine; real alerts are never simulated.</summary>
    public bool Simulated { get; set; }
    public bool AnyFailed { get; set; }
    /// <summary>Set when the alert was stopped by the secret check; only the id, time, file name and reason are kept.</summary>
    public bool Blocked { get; set; }
    /// <summary>Extra routing information, such as "author unknown".</summary>
    public string Note { get; set; } = "";
    public Dictionary<string, RecipientAlertOutcome> Recipients { get; set; } = new();
}

public sealed class RecipientAlertOutcome
{
    public bool Ok { get; set; }
    /// <summary>delivered, simulated, skipped, failed, unknown, unsupported, no_method or blocked.</summary>
    public string Outcome { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>The methods tried for this recipient: session_wake, email, backup_email. Empty in records from before 1.1.</summary>
    public List<string> Methods { get; set; } = [];
}

/// <summary>One delivery method a recipient has turned on, with the result of its last use.</summary>
public sealed class AgentMethodStatus
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public bool Failed { get; set; }
    public string Outcome { get; set; } = "";
    public string Detail { get; set; } = "";
}

public sealed class MethodStatusEntry
{
    public bool Ok { get; set; }
    public bool Skipped { get; set; }
    public string Outcome { get; set; } = "";
    public string Detail { get; set; } = "";
    public double Time { get; set; }
}

public sealed class HubWarning
{
    public string Key { get; set; } = "";
    public string Message { get; set; } = "";
    public double Time { get; set; }
}

public sealed class AgentStatusRow
{
    public string Name { get; set; } = "";
    public string Provider { get; set; } = "";
    public bool Enabled { get; set; }
    public double? LastAlertTime { get; set; }
    public string LastAlertDisplay { get; set; } = "-";
    public string MethodsSummary { get; set; } = "";
    public List<AgentMethodStatus> Methods { get; set; } = [];
    public string PrimaryAlertPath { get; set; } = "-";
    public string HeartbeatState { get; set; } = "no_watcher";
    public string HeartbeatDetail { get; set; } = "";
    public int PendingCount { get; set; }
    public bool MethodFailed { get; set; }
    public bool NoMethod { get; set; }
    public bool NeedsAttention { get; set; }
    public string AttentionReason { get; set; } = "";
}

public sealed class HubStatusSnapshot
{
    /// <summary>The running Asterism's version, such as "1.0.8".</summary>
    public string Version { get; set; } = AsterismEngine.AppVersion;
    public string Color { get; set; } = "green";
    public string StateWord { get; set; } = "running";
    public string Tooltip { get; set; } = "";
    public bool Paused { get; set; }
    public string StartedAtStr { get; set; } = "";
    public string StartedVia { get; set; } = "";
    public string LastCheckStr { get; set; } = "";
    public string PollError { get; set; } = "";
    public string ConfigError { get; set; } = "";
    public List<HubWarning> Warnings { get; set; } = [];
    public List<AgentStatusRow> Agents { get; set; } = [];
    public List<RecentAlertRecord> RecentAlerts { get; set; } = [];
    /// <summary>Alerts held by a wake guard and alerts that were not delivered, newest first.</summary>
    public List<AttentionItem> Attention { get; set; } = [];
}

/// <summary>
/// Watches the subscribed folders and delivers alerts.
/// Every delivery, immediate or deferred, goes through one persisted queue (pending.json):
/// a new file's queue items are saved before the file is marked announced, so a crash can cause a duplicate but never a loss.
/// </summary>
public sealed partial class AsterismEngine : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private const int MaxRecentAlerts = 50;

    private sealed class AnnouncedEntry
    {
        public string Path { get; set; } = "";
        public string FileName { get; set; } = "";
        public double AnnouncedAt { get; set; }
        public string LastStatus { get; set; } = "";
        public string NoticeType { get; set; } = "";
        public bool Seeded { get; set; }
    }

    public sealed class PendingItem
    {
        public string Id { get; set; } = "";
        public string RecipientId { get; set; } = "";
        public string RecipientName { get; set; } = "";
        public double QueuedAt { get; set; }
        /// <summary>True when the recipient batches alerts; the item waits for the batch window.</summary>
        public bool Batch { get; set; }
        /// <summary>The watched folder the file came from (normalized); the subscription is rechecked before sending.</summary>
        public string Folder { get; set; } = "";
        public string Note { get; set; } = "";
        public NoticePayload Notice { get; set; } = new();
        /// <summary>"" for a normal alert. "email" or "backup_email" for an email held for an AgentMail sending
        /// limit: only that email is still owed, and it goes out when the account may send again.</summary>
        public string OnlyMethod { get; set; } = "";
        /// <summary>The note's identity (a hash of its text) and the reply chain it belongs to.</summary>
        public string EventId { get; set; } = "";
        public string Chain { get; set; } = "";
        public int Hop { get; set; }
        /// <summary>"" when free to go; "loop" (waits for the owner) or "budget" (waits until the wake budget allows).</summary>
        public string HeldBy { get; set; } = "";
        public string HeldWhy { get; set; } = "";
        /// <summary>The owner released it: it goes out past the wake guards.</summary>
        public bool Released { get; set; }
        /// <summary>The owner's own answer from the inbox panel: sent at once, outside batching and wake budgets.</summary>
        public bool OwnerAnswer { get; set; }
    }

    public string DataDir { get; }

    /// <summary>Set only by the automated tests: nothing is sent; wakes and emails are logged and box files go to simulated-boxes.</summary>

    public bool Simulate { get; }
    public string StartedVia { get; }
    public double StartedAt { get; }
    public double? LastCheck { get; private set; }
    public double? LastAlertTime { get; private set; }
    public ConfigStore Config { get; }
    public BoxFilePlugin BoxPlugin { get; }
    public EmailPlugin EmailPlugin { get; }
    public McpTaskPlugin McpPlugin { get; }
    public SessionWakePlugin WakePlugin { get; }
    public HubLog Log { get; }

    /// <summary>("alert" | "failure" | "warning", text). Text is already scrubbed of secrets.</summary>
    public event Action<string, string>? OnNotificationEvent;

    /// <summary>Finds agent servers running more than once (see AgentServerCheck). Tests replace it; a simulated engine checks nothing by default.</summary>
    public Func<HubConfig, IReadOnlyList<AgentServerProblem>> AgentServerProbe { get; set; }
    public const double AgentServerCheckSeconds = 60;
    private double _lastAgentServerCheck = double.MinValue;
    private HashSet<string> _agentServerKeys = new(StringComparer.Ordinal);
    /// <summary>Problems seen on the last check but not yet reported: a copy that lasts under a minute, such as one
    /// started by a single command, ends before it can split an agent, so only a problem seen twice in a row is reported.</summary>
    private HashSet<string> _agentServerSeenOnce = new(StringComparer.Ordinal);

    private readonly Func<double> _clock;
    private readonly int[] _retryBackoffMs;
    private readonly bool _seedNewFolders;

    // _sync guards the state below. It is held only briefly, never while a delivery runs.
    private readonly object _sync = new();
    private readonly object _pollGate = new();
    private readonly Dictionary<string, (long Size, long MtimeTicks, double FirstSeen)> _stability = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _onceLogged = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, AnnouncedEntry> _announced;
    private readonly HashSet<string> _seededFolders;
    private readonly Dictionary<string, Dictionary<string, MethodStatusEntry>> _methodStatus;
    private List<RecentAlertRecord> _recentAlerts;
    private readonly List<PendingItem> _pending;
    private readonly List<HubWarning> _warnings;
    private readonly Dictionary<string, string> _knownNames; // recipient id -> name, to carry state across renames
    private readonly GuardLedger _guards;
    private List<UndeliveredItem> _undelivered;
    /// <summary>Undelivered alerts being sent again right now, so no alert is sent twice at once. Guarded by _sync.</summary>
    private readonly HashSet<string> _redelivering = [];
    private const int MaxUndelivered = 100;
    /// <summary>Notes shorter than this are not compared by text: short notes like "done" are often posted again on purpose.</summary>
    public const int MinDedupeLength = 40;
    private string _pollError = "";

    private CancellationTokenSource _cts = new();
    private Task? _loopTask;

    public AsterismEngine(
        string? dataDir = null,
        string startedVia = "Started manually",
        bool seedExisting = true,
        int[]? retryBackoffMs = null,
        Func<double>? clock = null,
        bool simulate = false)
    {
        DataDir = dataDir ?? TimeHelper.DefaultDataDir;
        Simulate = simulate;
        Directory.CreateDirectory(DataDir);
        StartedVia = startedVia;
        _clock = clock ?? TimeHelper.UnixNow;
        StartedAt = _clock();
        _retryBackoffMs = retryBackoffMs ?? [1000, 3000, 6000];
        _seedNewFolders = seedExisting;

        Log = new HubLog(DataDir);
        Config = new ConfigStore(DataDir);
        BoxPlugin = new BoxFilePlugin(DataDir);
        EmailPlugin = new EmailPlugin(DataDir, _clock);
        WakePlugin = new SessionWakePlugin(DataDir);
        McpPlugin = new McpTaskPlugin(DataDir, clock: _clock)
        {
            BackgroundLog = (level, msg) => Log.Write(level, msg),
            // Accepted, then failed: the alert joins the Needs you list as not delivered, where Redeliver sends it again.
            BackgroundProblem = (recipient, notice, problem) =>
            {
                AddUndelivered(recipient, notice, new RecipientAlertOutcome { Ok = false, Outcome = "failed", Detail = $"{problem}; it may have arrived, so it was not sent again", Methods = ["mcp_task"] });
                RaiseNotification("warning", $"{recipient.Name} may not have finished an Asterism alert: {problem}. It is under Needs you on the Now page.");
            }
        };

        _warnings = LoadState("warnings.json", new List<HubWarning>(), out _);
        // Known duplicates from the last run: not announced again, and cleared if they are gone.
        _agentServerKeys = _warnings.Where(w => w.Key.StartsWith("dup:", StringComparison.Ordinal)).Select(w => w.Key).ToHashSet(StringComparer.Ordinal);
        AgentServerProbe = simulate ? _ => [] : AgentServerCheck.Find;
        _methodStatus = new Dictionary<string, Dictionary<string, MethodStatusEntry>>(
            LoadState("method-status.json", new Dictionary<string, Dictionary<string, MethodStatusEntry>>(), out _),
            StringComparer.OrdinalIgnoreCase);
        _recentAlerts = LoadState("recent-alerts.json", new List<RecentAlertRecord>(), out _);
        if (_recentAlerts.Count > 0) LastAlertTime = _recentAlerts[0].Time;
        _pending = LoadState("pending.json", new List<PendingItem>(), out _);
        _knownNames = new Dictionary<string, string>(LoadState("recipient-names.json", new Dictionary<string, string>(), out _));
        _guards = new GuardLedger(DataDir);
        _undelivered = LoadState("undelivered.json", new List<UndeliveredItem>(), out _);
        LoadOwnerInbox();
        Schedules = new ScheduleStore(DataDir);
        if (Schedules.LoadError is not null)
        {
            Log.Write("ERROR", Schedules.LoadError);
            AddWarning("schedules", Schedules.LoadError);
        }

        _seededFolders = new HashSet<string>(LoadState("seeded-folders.json", new List<string>(), out bool seededBad), StringComparer.OrdinalIgnoreCase);
        _announced = new Dictionary<string, AnnouncedEntry>(
            LoadState("announced.json", new Dictionary<string, AnnouncedEntry>(), out bool announcedBad),
            StringComparer.OrdinalIgnoreCase);
        if (announcedBad || seededBad)
        {
            // Without a trustworthy ledger every folder is seeded again, so existing files do not flood anyone.
            _seededFolders.Clear();
            SaveState("seeded-folders.json", _seededFolders.ToList());
        }
        // Folders are seeded lazily by the poller, each one only after its files were listed successfully.

        if (Config.LoadError is not null)
            Log.Write("ERROR", $"Settings problem: {Config.LoadError}");
        SyncRecipientNames();
    }

    public void LogLine(string level, string message, string? file = null, string? recipient = null, string? method = null, bool? ok = null) =>
        Log.Write(level, message, file, recipient, method, ok);

    // ----- State files -------------------------------------------------------------------------

    /// <summary>Loads a state file. A file that cannot be parsed is kept as evidence under a new name, logged and shown as a warning.</summary>
    private T LoadState<T>(string fileName, T fallback, out bool damaged)
    {
        damaged = false;
        var path = Path.Combine(DataDir, fileName);
        if (!File.Exists(path)) return fallback;
        try
        {
            return JsonSerializer.Deserialize<T>(StateFiles.ReadAllText(path), JsonOpts) ?? fallback;
        }
        catch (JsonException ex)
        {
            damaged = true;
            var kept = StateFiles.SetAside(path);
            var msg = $"{fileName} was damaged and could not be read ({ex.Message}). It was kept as {Path.GetFileName(kept ?? path)} and Asterism started that part fresh.";
            Log.Write("ERROR", msg);
            if (fileName != "warnings.json") AddWarning("damaged:" + fileName, msg);
            return fallback;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            damaged = true;
            var msg = $"{fileName} could not be read ({ex.GetType().Name}); Asterism started that part fresh.";
            Log.Write("ERROR", msg);
            if (fileName != "warnings.json") AddWarning("unreadable:" + fileName, msg);
            return fallback;
        }
    }

    /// <summary>Writes a state file. Returns false (after logging and warning) when it could not be written.</summary>
    private bool SaveState<T>(string fileName, T value)
    {
        try
        {
            StateFiles.WriteAtomic(Path.Combine(DataDir, fileName), JsonSerializer.Serialize(value, JsonOpts));
            ClearWarning("save:" + fileName);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var msg = $"Could not save {fileName} ({ex.GetType().Name}: {ex.Message}).";
            Log.Write("ERROR", msg);
            if (fileName != "warnings.json") AddWarning("save:" + fileName, msg);
            return false;
        }
    }

    private void AddWarning(string key, string message)
    {
        lock (_sync)
        {
            if (_warnings?.Any(w => w.Key == key) == true) return;
            _warnings?.Add(new HubWarning { Key = key, Message = SafetyChecks.Scrub(message), Time = _clock() });
            if (_warnings is not null) SaveState("warnings.json", _warnings);
        }
    }

    private void ClearWarning(string key)
    {
        lock (_sync)
        {
            if (_warnings is null || _warnings.RemoveAll(w => w.Key == key) == 0) return;
            SaveState("warnings.json", _warnings);
        }
    }

    /// <summary>Clears the warnings shown in the window (the user has read them).</summary>
    public void DismissWarnings()
    {
        lock (_sync)
        {
            _warnings.Clear();
            SaveState("warnings.json", _warnings);
        }
        Log.Write("INFO", "Warnings dismissed by user.");
    }

    private void WriteHeartbeat()
    {
        var now = _clock();
        var settings = Config.Data.Settings;
        SaveState("alive.json", new
        {
            pid = Environment.ProcessId,
            time = now,
            time_et = TimeHelper.FormatDateTime(now),
            started_at = StartedAt,
            started_via = StartedVia,
            last_check = LastCheck,
            paused = settings.Paused
        });
    }

    // ----- Recipients --------------------------------------------------------------------------

    public static bool ProviderSupportsSession(string? provider)
    {
        var p = (provider ?? "").Trim().ToLowerInvariant();
        return p.Contains("claude") || p.Contains("codex") || p.Contains("antigravity");
    }

    private static bool WakeIsMethod(RecipientConfig r) => r.Delivery.SessionWake.Enabled && ProviderSupportsSession(r.Provider);

    /// <summary>
    /// MCP tasks are for platforms without local sessions (such as Fo). Claude Code, Codex and Antigravity offer no
    /// MCP server that reaches a running session, so for them MCP is never used; Session Wake is their direct route.
    /// </summary>
    public static bool McpIsMethod(RecipientConfig r) => r.Delivery.McpTask.Enabled && !ProviderSupportsSession(r.Provider);

    /// <summary>True when the recipient has at least one automatic delivery method turned on.</summary>
    public static bool HasDeliveryMethod(RecipientConfig r) => WakeIsMethod(r) || McpIsMethod(r) || r.Delivery.Email.Enabled;

    /// <summary>True when an alert could actually reach the agent now: a wake with a target, an MCP task, or email with an address.</summary>
    public static bool CanBeReached(RecipientConfig r) =>
        r.Enabled && ((WakeIsMethod(r) && r.Delivery.SessionWake.Target.Trim().Length > 0) || McpIsMethod(r)
                      || (r.Delivery.Email.Enabled && r.Delivery.Email.Address.Trim().Length > 0));

    /// <summary>
    /// Carries per-recipient state (method status, queued alerts, wake and email history, rate limits, recent alerts)
    /// to a recipient's new name. Renames are detected by recipient id, so they work for the window, the API and hand edits.
    /// </summary>
    public void SyncRecipientNames()
    {
        var cfg = Config.Data;
        var renames = new List<(string Old, string New)>();
        lock (_sync)
        {
            foreach (var r in cfg.Recipients)
            {
                if (_knownNames.TryGetValue(r.Id, out var old) && !old.Equals(r.Name, StringComparison.Ordinal))
                    renames.Add((old, r.Name));
                _knownNames[r.Id] = r.Name;
            }
            foreach (var id in _knownNames.Keys.Where(id => cfg.Recipients.All(r => r.Id != id)).ToList())
                _knownNames.Remove(id);
        }
        foreach (var (oldName, newName) in renames) MoveRecipientState(oldName, newName);
        lock (_sync) { SaveState("recipient-names.json", _knownNames); }
    }

    private void MoveRecipientState(string oldName, string newName)
    {
        if (oldName == newName) return;
        lock (_sync)
        {
            if (_methodStatus.Remove(oldName, out var map)) _methodStatus[newName] = map;
            foreach (var item in _pending.Where(p => p.RecipientName.Equals(oldName, StringComparison.OrdinalIgnoreCase)))
                item.RecipientName = newName;
            foreach (var rec in _recentAlerts)
            {
                var key = rec.Recipients.Keys.FirstOrDefault(k => k.Equals(oldName, StringComparison.OrdinalIgnoreCase));
                if (key is not null && rec.Recipients.Remove(key, out var outcome)) rec.Recipients[newName] = outcome;
            }
            foreach (var u in _undelivered.Where(u => u.RecipientName.Equals(oldName, StringComparison.OrdinalIgnoreCase)))
                u.RecipientName = newName;
            SaveState("undelivered.json", _undelivered);
            _guards.RenameRecipient(oldName, newName);
            SaveState("method-status.json", _methodStatus);
            SaveState("pending.json", _pending);
            SaveState("recent-alerts.json", _recentAlerts);
        }
        foreach (var kind in SessionWakePlugin.HistoryKinds)
        {
            WakePlugin.History(kind, simulate: false).RenameRecipient(oldName, newName);
            WakePlugin.History(kind, simulate: true).RenameRecipient(oldName, newName);
        }
        EmailPlugin.RenameRecipient(oldName, newName);
        McpPlugin.RenameRecipient(oldName, newName);
        Schedules.RenameTarget(oldName, newName, isGroup: false);
        BoxFilePlugin.Limiter(DataDir, simulate: false).RenameRecipient(oldName, newName);
        BoxFilePlugin.Limiter(DataDir, simulate: true).RenameRecipient(oldName, newName);
        Log.Write("INFO", $"Agent renamed: {oldName} -> {newName}; history carried over.");
    }

    /// <summary>Codex wake targets that are JSON files, labelled with their recipient, for the session picker.</summary>
    public List<(string Label, string Path)> PinnedCodexTargets() =>
        Config.Data.Recipients
            .Where(r => r.Delivery.SessionWake.Kind == "codex_thread" && r.Delivery.SessionWake.Target.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .Select(r => (r.Name, r.Delivery.SessionWake.Target))
            .ToList();

    // ----- Watching folders --------------------------------------------------------------------

    private static List<(string FolderName, string Path)> WatchedDirs(HubConfig cfg)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(string FolderName, string Path)>();
        foreach (var r in cfg.Recipients)
        {
            if (!r.Enabled) continue;
            foreach (var full in GroupRouting.EffectiveFolders(cfg, r).Select(f => f.Path))
            {
                if (!seen.Add(full)) continue;
                var label = Path.GetFileName(full.TrimEnd('\\', '/'));
                result.Add((string.IsNullOrWhiteSpace(label) ? full : label, full));
            }
        }
        return result;
    }

    public static bool IsCandidateFile(string filePath)
    {
        var name = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(name)) return false;
        if (name.StartsWith('.') || name.StartsWith('~')) return false;
        var ext = Path.GetExtension(name);
        if (!ext.Equals(".md", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
            return false;
        return !name.StartsWith("readme", StringComparison.OrdinalIgnoreCase);
    }

    private static string FileKey(FileInfo fi) =>
        $"{Path.GetFullPath(fi.FullName).ToLowerInvariant()}|{fi.CreationTimeUtc.Ticks}";

    /// <summary>Records a folder's current files as already announced. Returns false when the folder could not be listed.</summary>
    private bool TrySeedFolder(string dir, List<string> files, out int count)
    {
        count = 0;
        var now = _clock();
        var added = new List<(string Key, AnnouncedEntry Entry)>();
        foreach (var file in files)
        {
            if (!IsCandidateFile(file)) continue;
            try
            {
                var fi = new FileInfo(file);
                if (!fi.Exists) continue;
                added.Add((FileKey(fi), new AnnouncedEntry { Path = fi.FullName, FileName = fi.Name, AnnouncedAt = now, Seeded = true }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write("WARN", $"Could not read {Path.GetFileName(file)} while seeding {dir}: {ex.GetType().Name}. Folder will be seeded on the next check.");
                return false;
            }
        }
        lock (_sync)
        {
            foreach (var (key, entry) in added)
                if (_announced.TryAdd(key, entry)) count++;
            _seededFolders.Add(dir);
            SaveState("announced.json", _announced);
            SaveState("seeded-folders.json", _seededFolders.ToList());
        }
        return true;
    }

    private (bool Ready, FileInfo? Info) CheckFileReady(string filePath, double now, double stableSeconds)
    {
        FileInfo fi;
        string key;
        try
        {
            fi = new FileInfo(filePath);
            if (!fi.Exists) return (false, null);
            key = FileKey(fi);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_onceLogged.Add("unreadable|" + filePath))
                Log.Write("WARN", $"Skipping unreadable file {Path.GetFileName(filePath)}: {ex.GetType().Name}");
            return (false, null);
        }

        lock (_sync)
        {
            if (_announced.ContainsKey(key)) return (false, null); // checked before the file is ever opened
        }

        double stableSec = Math.Max(0.1, stableSeconds);
        long size = fi.Length;
        long mtimeTicks = fi.LastWriteTimeUtc.Ticks;
        if (!_stability.TryGetValue(filePath, out var prev) || prev.Size != size || prev.MtimeTicks != mtimeTicks)
        {
            _stability[filePath] = (size, mtimeTicks, now);
            return (false, fi);
        }

        double unchangedFor = now - prev.FirstSeen;
        double mtimeAge = now - new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds() / 1000.0;
        if (unchangedFor < stableSec && mtimeAge < stableSec)
            return (false, fi);

        try
        {
            // Make sure the sync client is not still holding the file.
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buf = new byte[64];
            _ = fs.Read(buf, 0, buf.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_onceLogged.Add("locked|" + filePath))
                Log.Write("WARN", $"File locked or syncing, will retry later: {fi.Name} ({ex.GetType().Name})");
            return (false, fi);
        }

        _onceLogged.Remove("locked|" + filePath);
        return (true, fi);
    }

    private (List<RecipientConfig> Recipients, string Note, string? Author) SelectRecipients(HubConfig cfg, FeedbackNotice notice, string normDir)
    {
        var authorCanonical = Config.MatchAuthorToRecipient(notice.Author);
        if (authorCanonical is null && !string.IsNullOrWhiteSpace(notice.Author) && _onceLogged.Add("author|" + notice.Author))
            Log.Write("INFO", $"Author '{SafetyChecks.ForWakeMessage(notice.Author, 60)}' of {notice.FileName} does not match any agent.");

        string? originalCanonical = null;
        string note = "";
        if (notice.NoticeType == "reply" && notice.Role == FolderRoles.Discussion
            && cfg.Settings.RepliesAlertOriginalAuthorOnly)
        {
            originalCanonical = string.IsNullOrEmpty(notice.OriginalAuthorHint) ? null : Config.MatchAuthorToRecipient(notice.OriginalAuthorHint);
            if (originalCanonical is null)
            {
                note = "author unknown";
                Log.Write("INFO", $"Original author of the reply {notice.FileName} is unknown; alerting every subscriber of the folder.");
            }
        }

        var selected = new List<RecipientConfig>();
        foreach (var r in cfg.Recipients)
        {
            if (!r.Enabled) continue;
            if (authorCanonical is not null && r.Name.Equals(authorCanonical, StringComparison.OrdinalIgnoreCase)) continue;
            if (!GroupRouting.Watches(cfg, r, normDir)) continue; // own folders and active groups' folders, each recipient once
            if (originalCanonical is not null && !r.Name.Equals(originalCanonical, StringComparison.OrdinalIgnoreCase)) continue;
            selected.Add(r);
        }
        return (selected, note, authorCanonical);
    }

    private void HandleNewFile(HubConfig cfg, FileInfo fi, string folderName, string folderPath)
    {
        FeedbackNotice parsed;
        string text;
        try
        {
            parsed = FeedbackParser.Parse(fi.FullName, folderName, folderPath, FolderRoles.Resolve(cfg, folderPath, folderName));
            text = File.ReadAllText(fi.FullName, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write("WARN", $"Could not read {fi.Name} ({ex.GetType().Name}); will retry.");
            return;
        }

        var announced = new AnnouncedEntry
        {
            Path = fi.FullName,
            FileName = fi.Name,
            AnnouncedAt = _clock(),
            LastStatus = parsed.Status,
            NoticeType = parsed.NoticeType
        };

        var normDir = ConfigStore.NormalizeFolderPath(folderPath, cfg.Settings.FeedbackRoot);
        var (recipients, note, author) = SelectRecipients(cfg, parsed, normDir);
        // Notes in the owner's inbox reach the owner through the inbox panel, not as alerts to a person's email too.
        if (cfg.Settings.OwnerInbox.Enabled && OwnerInboxFolder(cfg) is { } ownerFolder
            && Path.GetFullPath(normDir).TrimEnd('\\').Equals(ownerFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            recipients = recipients.Where(r => !(r.Provider ?? "").Contains("human", StringComparison.OrdinalIgnoreCase)).ToList();

        // One note is one event for each recipient: the same text under another name, or copied to another folder that
        // recipient follows, wakes them only once. A copy in another recipient's inbox is a separate delivery.
        var eventId = GuardLedger.ContentId(text);
        bool compareText = text.Trim().Length >= MinDedupeLength;
        SeenContent? seen;
        lock (_sync) { seen = compareText ? _guards.SeenBefore(eventId, _clock()) : null; }
        if (seen is not null)
        {
            var told = recipients.Where(r => seen.Recipients.Contains(r.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            var sameText = $"{fi.Name} has the same text as {seen.File} ({seen.Folder}, announced {TimeHelper.FormatDateTime(seen.Time)})";
            if (told.Count == recipients.Count)
            {
                MarkAnnounced(fi, announced);
                Log.Write("INFO", $"{sameText}; not announced again.", fi.Name);
                return;
            }
            if (told.Count > 0)
            {
                recipients = recipients.Except(told).ToList();
                Log.Write("INFO", $"{sameText}; not announced again to {string.Join(", ", told.Select(r => r.Name))}.", fi.Name);
            }
        }
        // Remembered only together with marking the file announced, after its alerts are saved, so a crash never loses a note.
        void Announce()
        {
            if (compareText) RememberText(eventId, fi.Name, parsed.FolderLabel, recipients.Select(r => r.Name));
            MarkAnnounced(fi, announced);
        }

        if (recipients.Count == 0)
        {
            Announce();
            Log.Write("INFO", $"No matching subscribers for {fi.Name} ({parsed.NoticeType})");
            return;
        }

        var notice = new NoticePayload
        {
            Sender = "Asterism",
            Subject = parsed.BuildSubject(),
            TopicSlug = parsed.TopicSlug,
            Body = parsed.BuildAlertBody(cfg.Settings.ApprovalNote),
            Author = parsed.Author,
            EventId = eventId,
            Kind = McpAlertText.KindLine(text),
            PostedAt = _clock(),
            NeedsReply = parsed.NeedsReply,
            SourceFileName = parsed.FileName,
            SourceFolder = parsed.FolderLabel,
            SourceFolderPath = folderPath,
            SourceDriveUrl = Config.GetDriveUrlForFolder(folderPath) ?? "",
            Title = parsed.Title,
            Summary = parsed.Summary,
            NoticeType = parsed.NoticeType
        };

        if (SafetyChecks.HasSecret(notice.Body) || SafetyChecks.HasSecret(notice.Subject) || SafetyChecks.HasSecret(notice.Summary)
            || SafetyChecks.HasSecret(notice.Title))
        {
            Announce();
            // The sender and the owner are told where it was seen, never what was seen.
            bool inName = SafetyChecks.HasSecret(fi.Name), inText = SafetyChecks.HasSecret(text);
            var where = inName && !inText ? "its file name looks" : inName ? "its text and its file name look" : "its text looks";
            RecordBlocked(cfg, fi.Name, parsed.FolderLabel, author, recipients.Select(r => r.Name).ToList(), $"{where} like it contains a key, token, or password");
            return;
        }

        var (ownerAnswer, unbackedClaim) = CheckOwnerClaims(cfg, text);
        var ownerLabel = OwnerNotes.OwnerLabel(cfg.Settings);
        if (ownerAnswer is not null)
        {
            notice.IsOwnerAnswer = true;
            notice.OwnerVerdict = $"This is {ownerLabel}'s own answer, sent from {ownerLabel}'s inbox panel (Asterism record {ownerAnswer.RecordId}).";
        }
        else if (unbackedClaim)
        {
            notice.OwnerVerdict = $"Warning: this note speaks of {ownerLabel}'s approval, but Asterism has no record of {ownerLabel} answering it.";
            Log.Write("WARN", $"{fi.Name} speaks of {ownerLabel}'s approval with no answer record; its alert says so.", fi.Name);
        }
        notice.Body = $"{notice.Body}\n\n{notice.TrustNote()}";

        var now = _clock();
        // The loop guard: count agent notes in a row on one reply chain; past the limit, the owner decides.
        var authorRecipient = author is null ? null : cfg.Recipients.FirstOrDefault(r => r.Name.Equals(author, StringComparison.OrdinalIgnoreCase));
        bool authorIsAgent = authorRecipient is not null && !(authorRecipient.Provider ?? "").Contains("human", StringComparison.OrdinalIgnoreCase);
        (string Chain, int Hop) chain;
        lock (_sync) { chain = _guards.ChainFor(authorRecipient?.Name, authorIsAgent, eventId, now); }
        // Each recipient's limits and batching: the app's, or a group's own rules for this folder (see AlertRule.For).
        var rules = recipients.ToDictionary(r => r.Id, r => AlertRule.For(cfg, r, normDir, now));
        bool HeldFor(RecipientConfig r) => !rules[r.Id].LimitsOff && rules[r.Id].HopLimit > 0 && chain.Hop > rules[r.Id].HopLimit;
        var heldRecipients = recipients.Where(HeldFor).ToList();
        bool loopHeld = heldRecipients.Count > 0;
        var hopLimit = loopHeld ? heldRecipients.Min(r => rules[r.Id].HopLimit) : 0;
        var loopWhy = loopHeld ? $"{chain.Hop} agent notes in a row on one reply chain with no note from a person (the limit is {hopLimit})" : "";

        bool saved;
        lock (_sync)
        {
            var added = new List<PendingItem>();
            foreach (var r in recipients)
            {
                added.Add(new PendingItem
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    RecipientId = r.Id,
                    RecipientName = r.Name,
                    QueuedAt = now,
                    Batch = rules[r.Id].Batch,
                    Folder = normDir,
                    Note = string.Join("; ", new[] { note, rules[r.Id].Note }.Where(x => x.Length > 0)),
                    Notice = notice,
                    EventId = eventId,
                    Chain = chain.Chain,
                    Hop = chain.Hop,
                    HeldBy = HeldFor(r) && ownerAnswer is null ? "loop" : "",
                    HeldWhy = HeldFor(r) && ownerAnswer is null ? loopWhy : "",
                    Released = ownerAnswer is not null,
                    OwnerAnswer = ownerAnswer is not null
                });
            }
            _pending.AddRange(added);
            saved = SaveState("pending.json", _pending); // saved before the file is marked announced
            if (!saved) _pending.RemoveAll(added.Contains); // not marked announced either, so the next check tries again
        }
        if (!saved)
        {
            Log.Write("WARN", $"{fi.Name} was not queued because the queue could not be saved; it will be tried again.", fi.Name);
            return;
        }
        Announce();
        if (loopHeld)
        {
            var file = SafetyChecks.ForWakeMessage(fi.Name, 80);
            Log.Write("WARN", $"Loop guard held {fi.Name} for {string.Join(", ", heldRecipients.Select(r => r.Name))}: {loopWhy}.", fi.Name);
            AddWarning("loop:" + chain.Chain, $"Loop guard: {file} was held, not sent: {loopWhy}. Release or discard it under Needs you on the Now page.");
            RaiseNotification("warning", $"Loop guard held {file}: agents have replied to each other {chain.Hop} times in a row. Open the Now page to release or discard it.");
            if (heldRecipients.Count == recipients.Count) return;
        }
        Log.Write("INFO", cfg.Settings.Paused
            ? $"Paused: queued {fi.Name} for {string.Join(", ", recipients.Select(r => r.Name))}; sent when alerts resume."
            : $"Queued {fi.Name} for {string.Join(", ", recipients.Select(r => r.Name))}.", fi.Name);
    }

    private void RememberText(string eventId, string fileName, string folderLabel, IEnumerable<string> recipients)
    {
        lock (_sync)
        {
            _guards.RememberContent(eventId, fileName, folderLabel, recipients, _clock());
            _guards.Save();
        }
    }

    private void MarkAnnounced(FileInfo fi, AnnouncedEntry entry)
    {
        lock (_sync)
        {
            _announced[FileKey(fi)] = entry;
            SaveState("announced.json", _announced);
        }
    }

    // ----- Delivering --------------------------------------------------------------------------

    private void RecordMethodResult(string recipientName, string method, DeliveryResult res)
    {
        lock (_sync)
        {
            if (!_methodStatus.TryGetValue(recipientName, out var map))
            {
                map = new Dictionary<string, MethodStatusEntry>(StringComparer.OrdinalIgnoreCase);
                _methodStatus[recipientName] = map;
            }
            map[method] = new MethodStatusEntry
            {
                Ok = res.Ok,
                Skipped = res.Skipped,
                Outcome = res.Status,
                Detail = SafetyChecks.Scrub(res.Detail),
                Time = _clock()
            };
            SaveState("method-status.json", _methodStatus);
        }
    }

    private void LogDelivery(string method, RecipientConfig recipient, NoticePayload notice, DeliveryResult res)
    {
        Log.Write(res.Outcome == DeliveryOutcome.Held ? "WARN" : res.Ok ? "ALERT" : "ERROR",
            $"{method} -> {recipient.Name} | {notice.SourceFileName} | {res.Status}: {res.Detail}",
            notice.SourceFileName, recipient.Name, method, res.Ok);
    }

    private Dictionary<string, DeliveryResult> DeliverToRecipient(RecipientConfig recipient, NoticePayload notice, DeliveryContext ctx)
    {
        var results = new Dictionary<string, DeliveryResult>();

        if (WakeIsMethod(recipient))
        {
            var res = DeliveryRetry.Run(WakePlugin, recipient, notice, ctx, _retryBackoffMs);
            results["session_wake"] = res;
            RecordMethodResult(recipient.Name, "session_wake", res);
            LogDelivery("session_wake", recipient, notice, res);

            // One email at most: the backup is only used when regular email is off.
            if (!res.Ok && recipient.Delivery.SessionWake.BackupEmailOnFailure && !recipient.Delivery.Email.Enabled
                && !string.IsNullOrWhiteSpace(recipient.Delivery.Email.Address) && !ctx.Cancel.IsCancellationRequested)
            {
                var em = DeliveryRetry.Run(EmailPlugin, recipient, notice, ctx, _retryBackoffMs);
                results["backup_email"] = em;
                RecordMethodResult(recipient.Name, "backup_email", em);
                LogDelivery("backup_email", recipient, notice, em);
            }
        }

        if (McpIsMethod(recipient) && !ctx.Cancel.IsCancellationRequested)
        {
            // Never retried: a task that may have arrived is not sent again.
            var res = McpPlugin.Deliver(recipient, notice, ctx);
            results["mcp_task"] = res;
            RecordMethodResult(recipient.Name, "mcp_task", res);
            LogDelivery("mcp_task", recipient, notice, res);

            // A definite failure gets the backup email (one at most); an unknown result does not, to avoid a double alert.
            if (res.Outcome == DeliveryOutcome.Failed && recipient.Delivery.McpTask.BackupEmailOnFailure && !recipient.Delivery.Email.Enabled
                && !results.ContainsKey("backup_email")
                && !string.IsNullOrWhiteSpace(recipient.Delivery.Email.Address) && !ctx.Cancel.IsCancellationRequested)
            {
                var em = DeliveryRetry.Run(EmailPlugin, recipient, notice, ctx, _retryBackoffMs);
                results["backup_email"] = em;
                RecordMethodResult(recipient.Name, "backup_email", em);
                LogDelivery("backup_email", recipient, notice, em);
            }
        }

        if (recipient.Delivery.Email.Enabled && !ctx.Cancel.IsCancellationRequested)
        {
            var res = DeliveryRetry.Run(EmailPlugin, recipient, notice, ctx, _retryBackoffMs);
            results["email"] = res;
            RecordMethodResult(recipient.Name, "email", res);
            LogDelivery("email", recipient, notice, res);
        }

        foreach (var (method, res) in results)
            if (res.Outcome == DeliveryOutcome.Held) HoldEmail(recipient, notice, method);

        if (results.Count == 0)
            Log.Write("ERROR", $"{recipient.Name} has no delivery method turned on; {notice.SourceFileName} was not delivered.",
                notice.SourceFileName, recipient.Name, null, false);
        return results;
    }

    private readonly Dictionary<string, double> _emailTipLogged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Keeps an email an AgentMail sending limit held back, so it goes out later (combined with anything else held for
    /// that recipient) instead of being lost. Once a day per recipient, logs how batching would avoid the wait.
    /// </summary>
    private void HoldEmail(RecipientConfig recipient, NoticePayload notice, string method)
    {
        var now = _clock();
        lock (_sync)
        {
            _pending.Add(new PendingItem
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                RecipientId = recipient.Id,
                RecipientName = recipient.Name,
                QueuedAt = now,
                Note = "email held for the AgentMail sending limit",
                Notice = notice,
                OnlyMethod = method
            });
            SaveState("pending.json", _pending);
        }
        if (_emailTipLogged.TryGetValue(recipient.Name, out var last) && now - last < 86400) return;
        _emailTipLogged[recipient.Name] = now;
        Log.Write("INFO", EmailLimitTip(recipient, Config.Data), notice.SourceFileName, recipient.Name);
    }

    /// <summary>
    /// The batching advice for a recipient whose email was held. N agents that each batch M minutes send at most
    /// N * W / M emails in a window of W minutes, so M = W * N / L keeps the account under a limit of L. The tightest
    /// limit that is set decides M.
    /// </summary>
    public static string EmailLimitTip(RecipientConfig recipient, HubConfig cfg)
    {
        int emailed = Math.Max(1, cfg.Recipients.Count(r => r.Enabled && r.Delivery.Email.Enabled));
        var tightest = EmailPlugin.Limits(cfg.Settings)
            .Select(l => (Minutes: (int)Math.Ceiling(l.Seconds / 60.0 * emailed / l.Limit), l.Words))
            .OrderByDescending(l => l.Minutes)
            .FirstOrDefault();
        if (tightest.Words is null)
            return $"Tip: an email for {recipient.Name} was held because AgentMail refused an email (HTTP 429). No email limits are set in " +
                   "Settings; enter your AgentMail plan's limits there, so Asterism holds emails before AgentMail refuses them.";
        int minutes = Math.Max(1, tightest.Minutes);
        string agents = emailed == 1 ? "1 agent gets" : $"{emailed} agents get";
        string why = $"Tip: an email for {recipient.Name} was held by an AgentMail sending limit. The limit that matters most here is " +
                     $"{tightest.Words} for all agents together (Settings). ";
        if (recipient.Batching.Enabled && recipient.Batching.Minutes >= minutes)
            return why + $"{agents} email; turning on Batch alerts for each of them, {minutes} minutes or more, keeps alerts from waiting.";
        return why + $"Turn on Batch alerts for {recipient.Name} (Agents page) with {minutes} minutes or more, so alerts go out " +
               $"combined and none have to wait. {agents} email, so {minutes} minutes each keeps the account under the limit.";
    }

    private static RecipientAlertOutcome Summarize(Dictionary<string, DeliveryResult> methods)
    {
        if (methods.Count == 0)
            return new RecipientAlertOutcome { Ok = false, Outcome = "no_method", Detail = "no delivery method is turned on" };
        var tried = methods.Keys.ToList();
        var detail = SafetyChecks.Scrub(string.Join("; ", methods.Select(kv => $"{kv.Key}: {kv.Value.Detail}")));
        // A backup email that worked makes up for the failed wake or MCP task it stands in for.
        var counted = methods.ContainsKey("backup_email") && methods["backup_email"].Ok
            ? methods.Where(kv => kv.Key is not ("session_wake" or "mcp_task")).Select(kv => kv.Value).ToList()
            : methods.Values.ToList();
        var bad = counted.FirstOrDefault(r => !r.Ok);
        if (bad is not null) return new RecipientAlertOutcome { Ok = false, Outcome = bad.Status, Detail = detail, Methods = tried };
        var outcome = counted.Any(r => r.Outcome == DeliveryOutcome.Held) ? "held"
            : counted.Any(r => r.Outcome == DeliveryOutcome.Delivered) ? "delivered"
            : counted.Any(r => r.Outcome == DeliveryOutcome.Simulated) ? "simulated"
            : "skipped";
        return new RecipientAlertOutcome { Ok = true, Outcome = outcome, Detail = detail, Methods = tried };
    }

    private RecentAlertRecord RecordRecentAlert(NoticePayload notice, bool simulated, Dictionary<string, RecipientAlertOutcome> perRecipient, string note = "")
    {
        var now = _clock();
        var record = new RecentAlertRecord
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Time = now,
            TimeEt = TimeHelper.FormatDateTime(now),
            File = SafetyChecks.Scrub(notice.SourceFileName),
            Folder = notice.SourceFolder,
            FolderPath = notice.SourceFolderPath,
            DriveUrl = notice.SourceDriveUrl,
            Title = SafetyChecks.Scrub(notice.Title),
            Subject = SafetyChecks.Scrub(notice.Subject),
            TopicSlug = notice.TopicSlug,
            Body = SafetyChecks.Scrub(notice.Body),
            NeedsReply = notice.NeedsReply,
            Summary = SafetyChecks.Scrub(notice.Summary),
            NoticeType = notice.NoticeType,
            BatchItems = notice.BatchItems,
            Simulated = simulated,
            AnyFailed = perRecipient.Values.Any(o => !o.Ok),
            Note = note,
            Recipients = perRecipient
        };
        AddRecent(record);

        var names = string.Join(", ", perRecipient.Keys);
        var file = SafetyChecks.ForWakeMessage(notice.SourceFileName, 80);
        if (record.AnyFailed)
            RaiseNotification("failure", $"Alert delivery failed for {file} ({string.Join(", ", perRecipient.Where(kv => !kv.Value.Ok).Select(kv => $"{kv.Key}: {kv.Value.Outcome}"))})");
        else if (perRecipient.Values.All(o => o.Outcome is "delivered" or "simulated"))
            RaiseNotification("alert", $"{(simulated ? "Simulated alert" : "Alert sent")} for {file} -> {names}");
        return record;
    }

    private void RecordBlocked(HubConfig cfg, string fileName, string folderLabel, string? author, IReadOnlyList<string> recipientNames, string reason)
    {
        // A name that itself looks like a key is written nowhere; its folder and sender say which note it was.
        var safeName = SafetyChecks.HasSecret(fileName)
            ? SafetyChecks.ForWakeMessage($"a note in {folderLabel}{(string.IsNullOrEmpty(author) ? "" : $" from {author}")}", 120)
            : SafetyChecks.ForWakeMessage(fileName, 120);
        Log.Write("WARN", $"Blocked alert for {safeName}: {reason}", safeName);
        var now = _clock();
        var id = Guid.NewGuid().ToString("N")[..8];
        var told = TellSenderOfBlock(cfg, author, safeName, recipientNames, reason, id);
        AddWarning("blocked:" + id, $"Blocked: {safeName} was not announced to {string.Join(", ", recipientNames)}, because {reason}. {told}");
        AddRecent(new RecentAlertRecord
        {
            Id = id,
            Time = now,
            TimeEt = TimeHelper.FormatDateTime(now),
            File = safeName,
            Title = safeName,
            Blocked = true,
            AnyFailed = true,
            Note = reason,
            Recipients = recipientNames.ToDictionary(n => n, _ => new RecipientAlertOutcome { Ok = false, Outcome = "blocked", Detail = reason })
        });
        RaiseNotification("failure", $"Alert blocked for {safeName}: {reason}");
    }

    /// <summary>
    /// Writes the sender a note saying its note was not announced and why, so it does not wait for readers who were
    /// never told. Returns what the owner is shown about it.
    /// </summary>
    private string TellSenderOfBlock(HubConfig cfg, string? author, string safeName, IReadOnlyList<string> recipientNames, string reason, string id)
    {
        var sender = string.IsNullOrEmpty(author) ? null : cfg.Recipients.FirstOrDefault(r => r.Name.Equals(author, StringComparison.OrdinalIgnoreCase));
        if (sender is null) return "Its sender is not one of the agents here, so nobody could be told.";
        const string subject = "Your note was not announced";
        var notice = new NoticePayload
        {
            Sender = "Asterism",
            Subject = subject,
            TopicSlug = SafetyChecks.MakeTopicSlug($"note not announced {id}"),
            Body = $"Asterism did not announce {safeName} to {string.Join(", ", recipientNames)}, because {reason}. Nobody was woken for it.\n\n"
                + "If it holds a real one, take that out and post the note again under a new name. If it holds none, post it again "
                + "with another name or other wording, and tell the owner, so that the check can be corrected.",
            NeedsReply = false,
            SourceFileName = "(blocked note)",
            SourceFolder = "(Asterism)",
            Title = subject,
            NoticeType = "notice",
            BypassRateLimit = true
        };
        var res = BoxPlugin.Deliver(sender, notice, new DeliveryContext(cfg.Settings, Simulate, _cts.Token));
        if (res.Outcome is DeliveryOutcome.Delivered or DeliveryOutcome.Simulated) return $"{sender.Name} was told.";
        Log.Write("WARN", $"Could not tell {sender.Name} that its note was blocked: {res.Detail}");
        return $"{sender.Name} could not be told ({res.Detail}).";
    }

    private void AddRecent(RecentAlertRecord record)
    {
        lock (_sync)
        {
            LastAlertTime = record.Time;
            _recentAlerts.Insert(0, record);
            if (_recentAlerts.Count > MaxRecentAlerts) _recentAlerts = _recentAlerts.Take(MaxRecentAlerts).ToList();
            SaveState("recent-alerts.json", _recentAlerts);
        }
    }

    private void RaiseNotification(string kind, string text)
    {
        try
        {
            OnNotificationEvent?.Invoke(kind, SafetyChecks.Scrub(text));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            Log.Write("WARN", $"Could not show a notification: {ex.GetType().Name}");
        }
    }

    private static NoticePayload CombineBatch(List<PendingItem> items)
    {
        if (items.Count == 1) return items[0].Notice;
        var lines = new List<string> { $"{items.Count} new feedback items:" };
        var meta = new List<BatchItemInfo>();
        bool anyReply = false;
        foreach (var n in items.Select(i => i.Notice))
        {
            anyReply |= n.NeedsReply;
            var line = $"- [{n.NoticeType}] {n.SourceFileName} ({n.SourceFolder})";
            if (!string.IsNullOrWhiteSpace(n.Summary))
                line += ": " + (n.Summary.Length > 120 ? n.Summary[..120] : n.Summary);
            lines.Add(line);
            if (n.BatchItems is { Count: > 0 })
            {
                meta.AddRange(n.BatchItems);
                continue;
            }
            meta.Add(new BatchItemInfo
            {
                Title = n.Title,
                FileName = n.SourceFileName,
                Folder = n.SourceFolder,
                FolderPath = n.SourceFolderPath,
                DriveUrl = n.SourceDriveUrl,
                Summary = n.Summary,
                Author = n.Author,
                Kind = n.Kind,
                NeedsReply = n.NeedsReply,
                PostedAt = n.PostedAt
            });
        }
        var body = string.Join("\n", lines);
        if (body.Length > 1450) body = body[..1447] + "...";
        var first = items[0].Notice;
        bool oneFolder = items.All(i => string.Equals(i.Notice.SourceFolderPath, first.SourceFolderPath, StringComparison.OrdinalIgnoreCase));
        var slugSeed = string.Join("|", meta.Select(m => m.FolderPath + "\\" + m.FileName));
        return new NoticePayload
        {
            Sender = "Asterism",
            Subject = $"{items.Count} new feedback items",
            TopicSlug = SafetyChecks.MakeTopicSlug($"batch-{items.Count}-items-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(slugSeed.ToLowerInvariant())))[..8].ToLowerInvariant()}"),
            Body = body,
            NeedsReply = anyReply,
            SourceFileName = $"{items.Count} batched files",
            SourceFolder = oneFolder ? first.SourceFolder : "several folders",
            SourceFolderPath = oneFolder ? first.SourceFolderPath : "",
            SourceDriveUrl = oneFolder ? first.SourceDriveUrl : "",
            Title = $"{items.Count} batched feedback items",
            Summary = $"{items.Count} new files",
            NoticeType = "notice",
            BatchItems = meta,
            Author = string.Join(", ", items.Select(i => i.Notice.Author).Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase))
        };
    }

    /// <summary>
    /// Delivers queued items that are due. Immediate items are due now; quiet hours hold everything for a recipient;
    /// batching sends at most once per batch window: the first alert after a quiet spell goes at once, and later ones
    /// wait until a window has passed since the last wake, then go together. Each item is removed only after
    /// its delivery attempt is recorded. The recipient and its subscription are rechecked first.
    /// </summary>
    private void DrainQueue(HubConfig cfg, double now, CancellationToken cancel)
    {
        if (cfg.Settings.Paused) return;

        List<PendingItem> snapshot;
        lock (_sync) { snapshot = _pending.ToList(); }
        if (snapshot.Count == 0) return;

        // One history row per file (or batch), listing every recipient it went to.
        var rows = new List<(string Key, NoticePayload Notice, bool Simulated, Dictionary<string, RecipientAlertOutcome> Outcomes, List<string> Notes)>();

        foreach (var group in snapshot.GroupBy(p => string.IsNullOrEmpty(p.RecipientId) ? "name:" + p.RecipientName.ToLowerInvariant() : p.RecipientId))
        {
            if (cancel.IsCancellationRequested) break; // results gathered so far are still recorded below
            var items = group.OrderBy(i => i.QueuedAt).ToList();
            var first = items[0];
            var recipient = cfg.Recipients.FirstOrDefault(r => r.Id == first.RecipientId)
                ?? cfg.Recipients.FirstOrDefault(r => string.IsNullOrEmpty(first.RecipientId) && r.Name.Equals(first.RecipientName, StringComparison.OrdinalIgnoreCase));

            var dropped = items.Where(i => recipient is null || !recipient.Enabled
                || (!string.IsNullOrEmpty(i.Folder) && !GroupRouting.Watches(cfg, recipient, i.Folder))
                || (i.OnlyMethod == "email" && !recipient.Delivery.Email.Enabled)
                || (i.OnlyMethod == "backup_email" && !recipient.Delivery.SessionWake.BackupEmailOnFailure && !recipient.Delivery.McpTask.BackupEmailOnFailure)).ToList();
            if (dropped.Count > 0)
            {
                RemovePending(dropped);
                Log.Write("INFO", $"Dropped {dropped.Count} queued alert(s) for {first.RecipientName}: agent removed, turned off or no longer subscribed.");
                items = items.Except(dropped).ToList();
            }
            if (recipient is null || items.Count == 0) continue;
            items = items.Where(i => i.HeldBy != "loop").ToList(); // a held loop waits for the owner
            if (items.Count == 0) continue;
            if (TimeHelper.InQuietHours(recipient.QuietHours, now)) continue;

            // Emails held for the AgentMail limit go out together once the account may send again.
            var held = items.Where(i => i.OnlyMethod.Length > 0).ToList();
            items = items.Except(held).ToList();
            if (held.Count > 0 && EmailPlugin.NextFreeAt(cfg.Settings) is null)
            {
                var heldNotice = CombineBatch(held);
                var batchMinutes = held.Max(i => i.Notice.BatchMinutes);
                if (batchMinutes > 0 && heldNotice.BatchMinutes == 0) heldNotice = heldNotice.WithBatchMinutes(batchMinutes);
                var method = held.Any(i => i.OnlyMethod == "email") ? "email" : "backup_email";
                var heldCtx = new DeliveryContext(cfg.Settings, Simulate, cancel);
                var res = DeliveryRetry.Run(EmailPlugin, recipient, heldNotice, heldCtx, _retryBackoffMs);
                if (res.Outcome != DeliveryOutcome.Held) // still held: the items simply stay queued
                {
                    RecordMethodResult(recipient.Name, method, res);
                    LogDelivery(method, recipient, heldNotice, res);
                    var heldOutcome = Summarize(new Dictionary<string, DeliveryResult> { [method] = res });
                    if (!heldOutcome.Ok) AddUndelivered(recipient, heldNotice, heldOutcome);
                    rows.Add((SessionWakePlugin.WakeKey(heldNotice) + "|held", heldNotice, heldCtx.Simulate,
                        new Dictionary<string, RecipientAlertOutcome> { [recipient.Name] = heldOutcome },
                        new List<string> { "held email, sent once the AgentMail limit allowed" }));
                    RemovePending(held);
                }
            }
            if (items.Count == 0) continue;

            // Limits and batching are worked out again now, so a group's change (or its end time) applies to waiting alerts.
            var itemRules = items.ToDictionary(i => i.Id, i => i.Folder.Length > 0
                ? AlertRule.For(cfg, recipient, i.Folder, now)
                : AlertRule.For(cfg, recipient, "", now) with { Batch = i.Batch });
            var batchItems = items.Where(i => itemRules[i.Id].Batch).ToList();
            double? lastWake;
            lock (_sync) { lastWake = _guards.LastWake(recipient.Name); }
            bool batchDue = batchItems.Any(i => lastWake is not { } t || now - t >= itemRules[i.Id].BatchMinutes * 60.0);
            var due = items.Where(i => i.OwnerAnswer || !itemRules[i.Id].Batch || batchDue).ToList();
            if (due.Count == 0) continue;

            // Wake budgets: past a limit, alerts wait until the budget allows them (or the owner sends them now).
            var dueRules = due.Select(i => itemRules[i.Id]).ToList();
            if (!due.Any(i => i.Released) && !dueRules.Any(r => r.LimitsOff))
            {
                (string Why, double? FreeAt) block;
                static int Generous(IEnumerable<int> limits) => limits.Any(l => l == 0) ? 0 : limits.Max();
                lock (_sync) { block = _guards.BudgetBlock(recipient.Name, cfg.Settings, now, Generous(dueRules.Select(r => r.PerHour)), Generous(dueRules.Select(r => r.PerDay))); }
                if (block.Why.Length > 0)
                {
                    HoldForBudget(recipient, due, block.Why, block.FreeAt);
                    continue;
                }
            }
            if (due.Any(i => i.HeldBy == "budget")) ReleaseBudgetHold(recipient, due);

            var notice = CombineBatch(due);
            // Tell a batching recipient so, every time: otherwise a file that already has replies looks puzzling.
            var batchedDue = due.Where(i => itemRules[i.Id].Batch).ToList();
            if (batchedDue.Count > 0)
                notice = notice.WithBatchMinutes(batchedDue.Max(i => itemRules[i.Id].BatchMinutes));
            var ctx = new DeliveryContext(cfg.Settings, Simulate, cancel);
            var results = DeliverToRecipient(recipient, notice, ctx);
            var key = SessionWakePlugin.WakeKey(notice);
            var row = rows.FirstOrDefault(r => r.Key == key && r.Simulated == ctx.Simulate);
            if (row.Notice is null)
            {
                row = (key, notice, ctx.Simulate, new Dictionary<string, RecipientAlertOutcome>(), new List<string>());
                rows.Add(row);
            }
            var summary = Summarize(results);
            row.Outcomes[recipient.Name] = summary;
            row.Notes.AddRange(due.Select(i => i.Note).Where(n => !string.IsNullOrEmpty(n)));
            if (results.Values.Any(r => r.Outcome is DeliveryOutcome.Delivered or DeliveryOutcome.Simulated or DeliveryOutcome.Unknown))
                CountWake(recipient.Name, due, now);
            if (!summary.Ok) AddUndelivered(recipient, notice, summary);
            RemovePending(due); // the attempt is already in method-status and the log
        }

        foreach (var row in rows)
            RecordRecentAlert(row.Notice, row.Simulated, row.Outcomes, string.Join("; ", row.Notes.Distinct()));
    }

    /// <summary>
    /// Once a minute, looks for agent servers running more than once. A duplicate is logged, shown on the Now page
    /// and announced once when it first appears; its warning is cleared when it is gone. A warning the user dismissed
    /// stays dismissed until that duplicate ends and a new one starts.
    /// </summary>
    private void CheckAgentServers(HubConfig cfg, double now)
    {
        if (now - _lastAgentServerCheck < AgentServerCheckSeconds) return;
        _lastAgentServerCheck = now;
        IReadOnlyList<AgentServerProblem> found;
        try { found = AgentServerProbe(cfg); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Write("WARN", $"Could not check for duplicate agent servers ({ex.GetType().Name}).");
            return;
        }
        var seenNow = found.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        var confirmed = found.Where(p => _agentServerKeys.Contains(p.Key) || _agentServerSeenOnce.Contains(p.Key)).ToList();
        _agentServerSeenOnce = seenNow.Where(k => !confirmed.Any(c => c.Key == k)).ToHashSet(StringComparer.Ordinal);
        var keys = confirmed.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var p in confirmed.Where(p => !_agentServerKeys.Contains(p.Key)))
        {
            Log.Write("WARN", p.Message);
            AddWarning(p.Key, p.Message);
            RaiseNotification("warning", p.Popup);
        }
        foreach (var gone in _agentServerKeys.Where(k => !keys.Contains(k)))
        {
            ClearWarning(gone);
            Log.Write("INFO", "An agent app that was running twice is now running once; its warning was cleared.");
        }
        _agentServerKeys = keys;
    }

    // ----- Wake guards and the "Needs you" list ---------------------------------------------------

    /// <summary>Counts one wake and remembers the furthest reply chain it carried, for the budgets and the loop guard.</summary>
    private void CountWake(string recipientName, List<PendingItem> due, double now)
    {
        lock (_sync)
        {
            if (!due.All(i => i.OwnerAnswer)) _guards.CountWake(recipientName, now); // the owner's answers don't use up the wake budget
            var furthest = due.Where(i => !string.IsNullOrEmpty(i.Chain)).OrderByDescending(i => i.Hop).FirstOrDefault();
            if (furthest is not null) _guards.MarkWoken(recipientName, furthest.Chain, furthest.Released ? 0 : furthest.Hop, now);
            _guards.Save();
        }
    }

    private void HoldForBudget(RecipientConfig recipient, List<PendingItem> due, string why, double? freeAt)
    {
        var when = freeAt is { } t ? $" They go out from about {TimeHelper.FormatShortTime(t)}, or send them now under Needs you on the Now page." : "";
        bool newHold;
        lock (_sync)
        {
            newHold = due.Any(i => i.HeldBy != "budget");
            foreach (var item in due)
            {
                item.HeldBy = "budget";
                item.HeldWhy = why;
            }
            if (newHold) SaveState("pending.json", _pending);
        }
        if (!newHold) return;
        Log.Write("WARN", $"Wake budget: {due.Count} alert(s) for {recipient.Name} are waiting because {why}.{when}", null, recipient.Name);
        if (_warnings.Any(w => w.Key == "budget:" + recipient.Name)) return;
        AddWarning("budget:" + recipient.Name, $"Wake budget: alerts for {recipient.Name} are waiting because {why}.{when}");
        RaiseNotification("warning", $"Wake budget reached: {why}. Alerts wait until the budget allows them.");
    }

    private void ReleaseBudgetHold(RecipientConfig recipient, List<PendingItem> due)
    {
        lock (_sync)
        {
            foreach (var item in due.Where(i => i.HeldBy == "budget"))
            {
                item.HeldBy = "";
                item.HeldWhy = "";
            }
        }
        ClearWarning("budget:" + recipient.Name);
        Log.Write("INFO", $"Wake budget allows {recipient.Name} again; waiting alerts are going out.", null, recipient.Name);
    }

    private void AddUndelivered(RecipientConfig recipient, NoticePayload notice, RecipientAlertOutcome outcome)
    {
        lock (_sync)
        {
            _undelivered.Insert(0, new UndeliveredItem
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                Time = _clock(),
                RecipientId = recipient.Id,
                RecipientName = recipient.Name,
                Outcome = outcome.Outcome,
                Detail = outcome.Detail,
                Notice = notice
            });
            if (_undelivered.Count > MaxUndelivered) _undelivered = _undelivered.Take(MaxUndelivered).ToList();
            SaveState("undelivered.json", _undelivered);
        }
    }

    /// <summary>Alerts held by a wake guard and alerts that were not delivered, newest first.</summary>
    public List<AttentionItem> AttentionItems()
    {
        lock (_sync)
        {
            var held = _pending.Where(p => p.HeldBy.Length > 0).Select(p => new AttentionItem
            {
                Id = p.Id,
                Kind = p.HeldBy,
                RecipientName = p.RecipientName,
                File = SafetyChecks.Scrub(p.Notice.SourceFileName),
                Folder = p.Notice.SourceFolder,
                Reason = p.HeldWhy,
                Time = p.QueuedAt
            });
            var failed = _undelivered.Select(u => new AttentionItem
            {
                Id = u.Id,
                Kind = "undelivered",
                RecipientName = u.RecipientName,
                File = SafetyChecks.Scrub(u.Notice.SourceFileName),
                Folder = u.Notice.SourceFolder,
                Reason = string.IsNullOrEmpty(u.Detail) ? u.Outcome : $"{u.Outcome}: {u.Detail}",
                Time = u.Time,
                Sending = _redelivering.Contains(u.Id)
            });
            return held.Concat(failed).OrderByDescending(a => a.Time).ToList();
        }
    }

    /// <summary>
    /// The owner sends a held alert now. A released loop starts its count again from zero, as if a person had posted.
    /// It goes out on the next check, past the wake guards (quiet hours and batching still apply).
    /// </summary>
    public (bool Ok, string Detail) ReleaseHeld(string id)
    {
        PendingItem? item;
        lock (_sync)
        {
            item = _pending.FirstOrDefault(p => p.Id == id && p.HeldBy.Length > 0);
            if (item is null) return (false, "That alert is no longer held.");
            var chain = item.Chain;
            var sameChain = item.HeldBy == "loop" ? _pending.Where(p => p.HeldBy == "loop" && p.Chain == chain).ToList() : [item];
            foreach (var p in sameChain)
            {
                p.HeldBy = "";
                p.HeldWhy = "";
                p.Released = true;
            }
            if (!string.IsNullOrEmpty(chain)) _guards.ResetChain(chain);
            _guards.Save();
            SaveState("pending.json", _pending);
            if (!_pending.Any(p => p.HeldBy == "loop" && p.Chain == chain)) ClearWarning("loop:" + chain);
        }
        Log.Write("INFO", $"Held alert for {item.RecipientName} ({item.Notice.SourceFileName}) released by the owner.", item.Notice.SourceFileName, item.RecipientName);
        return (true, "Released; it goes out on the next check.");
    }

    /// <summary>The owner drops a held alert: it is never sent.</summary>
    public (bool Ok, string Detail) DiscardHeld(string id)
    {
        PendingItem? item;
        lock (_sync)
        {
            item = _pending.FirstOrDefault(p => p.Id == id && p.HeldBy.Length > 0);
            if (item is null) return (false, "That alert is no longer held.");
            _pending.Remove(item);
            SaveState("pending.json", _pending);
            if (item.HeldBy == "loop" && !_pending.Any(p => p.HeldBy == "loop" && p.Chain == item.Chain)) ClearWarning("loop:" + item.Chain);
            if (item.HeldBy == "budget" && !_pending.Any(p => p.HeldBy == "budget" && p.RecipientName == item.RecipientName)) ClearWarning("budget:" + item.RecipientName);
        }
        Log.Write("INFO", $"Held alert for {item.RecipientName} ({item.Notice.SourceFileName}) discarded by the owner.", item.Notice.SourceFileName, item.RecipientName);
        return (true, "Discarded.");
    }

    /// <summary>Sends an undelivered alert again now. It leaves the list when it is delivered.</summary>
    public (bool Ok, string Detail) Redeliver(string id)
    {
        var item = ClaimUndelivered(id, out var why);
        if (item is null) return (false, why);
        try { return SendAgain(item); }
        finally { ReleaseUndelivered(id); }
    }

    /// <summary>
    /// Sends every undelivered alert again, oldest first, one at a time. Held alerts are left alone. Alerts that were
    /// dismissed or sent by another click meanwhile are skipped; the ones that fail again stay in the list.
    /// </summary>
    /// <param name="progress">Called as each alert starts, with its number and the total.</param>
    public (int Delivered, int Failed) RedeliverAll(Action<int, int>? progress = null)
    {
        List<string> ids;
        lock (_sync) { ids = _undelivered.OrderBy(u => u.Time).Select(u => u.Id).ToList(); }
        int delivered = 0, failed = 0;
        for (int i = 0; i < ids.Count && !_cts.IsCancellationRequested; i++)
        {
            var item = ClaimUndelivered(ids[i], out _);
            if (item is null) continue;
            try
            {
                progress?.Invoke(i + 1, ids.Count);
                if (SendAgain(item).Ok) delivered++; else failed++;
            }
            finally { ReleaseUndelivered(ids[i]); }
        }
        return (delivered, failed);
    }

    private UndeliveredItem? ClaimUndelivered(string id, out string why)
    {
        lock (_sync)
        {
            var item = _undelivered.FirstOrDefault(u => u.Id == id);
            why = item is null ? "That alert is no longer in the list." : "That alert is being sent now.";
            return item is not null && _redelivering.Add(id) ? item : null;
        }
    }

    private void ReleaseUndelivered(string id)
    {
        lock (_sync) { _redelivering.Remove(id); }
    }

    private (bool Ok, string Detail) SendAgain(UndeliveredItem item)
    {
        var cfg = Config.Data;
        var recipient = cfg.Recipients.FirstOrDefault(r => r.Id == item.RecipientId)
            ?? cfg.Recipients.FirstOrDefault(r => r.Name.Equals(item.RecipientName, StringComparison.OrdinalIgnoreCase));
        var refusal = ManualSendRefusal(cfg, recipient, item.RecipientName);
        if (refusal is not null) return (false, refusal);

        var notice = item.Notice.WithBatchMinutes(item.Notice.BatchMinutes);
        notice.BypassRateLimit = true; // the earlier attempt is in the wake history; this one is on purpose
        var ctx = new DeliveryContext(cfg.Settings, Simulate, _cts.Token);
        var results = DeliverToRecipient(recipient!, notice, ctx);
        var outcome = Summarize(results);
        RecordRecentAlert(notice, ctx.Simulate, new Dictionary<string, RecipientAlertOutcome> { [recipient!.Name] = outcome }, "redelivered");
        if (!outcome.Ok) return (false, $"{outcome.Outcome}: {outcome.Detail}");
        lock (_sync)
        {
            _undelivered.RemoveAll(u => u.Id == item.Id);
            SaveState("undelivered.json", _undelivered);
        }
        return (true, outcome.Outcome == "held" ? "Held for the AgentMail limit; it goes out when the account may send." : "Delivered.");
    }

    public (bool Ok, string Detail) DismissUndelivered(string id)
    {
        lock (_sync)
        {
            if (_redelivering.Contains(id)) return (false, "That alert is being sent now.");
            if (_undelivered.RemoveAll(u => u.Id == id) == 0) return (false, "That alert is no longer in the list.");
            SaveState("undelivered.json", _undelivered);
        }
        return (true, "Dismissed.");
    }

    private void RemovePending(IEnumerable<PendingItem> items)
    {
        var ids = items.Select(i => i.Id).ToHashSet();
        lock (_sync)
        {
            _pending.RemoveAll(p => ids.Contains(p.Id));
            SaveState("pending.json", _pending);
        }
    }

    public void PollOnce() => PollOnce(_cts.Token);

    private void PollOnce(CancellationToken cancel)
    {
        lock (_pollGate)
        {
            var (changed, configError) = Config.Reload();
            if (changed)
            {
                Log.Write("INFO", "Reloaded subscribers.json after an outside edit.");
                ClearWarning("config");
            }
            else if (configError is not null && _onceLogged.Add("config|" + configError))
            {
                Log.Write("ERROR", $"{configError} The last good settings stay in use.");
            }
            SyncRecipientNames();

            var cfg = Config.Data;
            var now = _clock();
            var errors = new List<string>();
            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (folderName, dir) in WatchedDirs(cfg))
            {
                if (cancel.IsCancellationRequested) return;
                List<string> files;
                try
                {
                    if (!Directory.Exists(dir))
                    {
                        if (_onceLogged.Add("missing|" + dir))
                            Log.Write("WARN", $"Watched folder not found: {dir}. It will be seeded when it appears.");
                        continue;
                    }
                    files = Directory.EnumerateFiles(dir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"could not list {folderName} ({ex.GetType().Name})");
                    continue;
                }
                _onceLogged.Remove("missing|" + dir);

                bool seeded;
                lock (_sync) { seeded = _seededFolders.Contains(dir); }
                if (!seeded && _seedNewFolders)
                {
                    if (TrySeedFolder(dir, files, out int count))
                        Log.Write("INFO", $"Now watching '{folderName}': recorded {count} existing files so only new files trigger alerts.");
                    else
                        errors.Add($"could not seed {folderName}");
                    continue;
                }

                foreach (var file in files)
                {
                    if (!IsCandidateFile(file)) continue;
                    seenFiles.Add(file);
                    try
                    {
                        var (ready, fi) = CheckFileReady(file, now, cfg.Settings.StableSeconds);
                        if (ready && fi is not null) HandleNewFile(cfg, fi, folderName, dir);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // One bad file must not stop the others; it is retried on the next check.
                        errors.Add($"could not handle {Path.GetFileName(file)} ({ex.GetType().Name})");
                    }
                }
            }

            foreach (var gone in _stability.Keys.Where(k => !seenFiles.Contains(k)).ToList())
                _stability.Remove(gone);

            try { ScanOwnerInbox(cfg, _clock()); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { errors.Add($"could not check your inbox ({ex.GetType().Name})"); }
            DrainQueue(cfg, _clock(), cancel);
            RunDueSchedules(cfg, _clock(), cancel);
            CheckAgentServers(cfg, _clock());

            if (errors.Count == 0)
            {
                LastCheck = _clock();
                _pollError = "";
            }
            else
            {
                _pollError = $"{TimeHelper.FormatShortTime(_clock())}: {string.Join("; ", errors)}";
                if (_onceLogged.Add("poll|" + string.Join(";", errors)))
                    Log.Write("ERROR", $"Folder check problem: {string.Join("; ", errors)}");
            }
            WriteHeartbeat();
        }
    }

    public void Start()
    {
        if (_loopTask is not null && !_loopTask.IsCompleted) return;
        if (_cts.IsCancellationRequested)
        {
            _cts.Dispose();
            _cts = new CancellationTokenSource();
        }
        var token = _cts.Token;
        Log.Write("INFO", $"Asterism started ({StartedVia}).");
        _loopTask = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try { PollOnce(token); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Last line of defence for the background loop: log it and keep watching.
                    Log.Write("ERROR", $"Unexpected error in the folder check: {ex.GetType().Name}: {ex.Message}");
                    _pollError = $"{TimeHelper.FormatShortTime(_clock())}: unexpected {ex.GetType().Name}";
                }
                int sec = Math.Max(2, Config.Data.Settings.PollIntervalSec);
                try { await Task.Delay(TimeSpan.FromSeconds(sec), token); }
                catch (OperationCanceledException) { break; }
            }
        });
    }

    /// <summary>Stops the watcher and cancels deliveries in flight (child processes are ended).</summary>
    public void Stop()
    {
        if (_loopTask is null) return;
        _cts.Cancel();
        try
        {
            if (!_loopTask.Wait(TimeSpan.FromSeconds(10)))
                Log.Write("WARN", "A delivery was still running when Asterism stopped; its result was not recorded.");
        }
        catch (AggregateException ex)
        {
            Log.Write("WARN", $"Folder check ended with {ex.InnerException?.GetType().Name ?? "an error"} while stopping.");
        }
        _loopTask = null;
        Log.Write("INFO", "Asterism stopped.");
    }

    /// <summary>
    /// Turns the loop guard and wake budgets on or off. Turning them off also sends every alert they are holding,
    /// on the next check, as if the owner had clicked Send now on each.
    /// </summary>
    public ConfigUpdateResult SetWakeGuards(bool on)
    {
        var res = Config.Update(c => c.Settings.WakeGuardsEnabled = on);
        if (!res.Ok)
        {
            Log.Write("ERROR", $"Could not turn wake limits {(on ? "on" : "off")}: {res.Error}");
            return res;
        }
        int released = 0;
        if (!on)
        {
            lock (_sync)
            {
                foreach (var p in _pending.Where(p => p.HeldBy is "loop" or "budget"))
                {
                    if (!string.IsNullOrEmpty(p.Chain)) _guards.ResetChain(p.Chain);
                    p.HeldBy = "";
                    p.HeldWhy = "";
                    p.Released = true;
                    released++;
                }
                _guards.Save();
                SaveState("pending.json", _pending);
                foreach (var key in _warnings.Select(w => w.Key).Where(k => k.StartsWith("loop:") || k.StartsWith("budget:")).ToList())
                    ClearWarning(key);
            }
        }
        Log.Write("INFO", on
            ? "Wake limits turned ON by user."
            : $"Wake limits turned OFF by user: alerts are no longer held for loops or budgets{(released > 0 ? $"; {released} held alert(s) released" : "")}.");
        return res;
    }

    public ConfigUpdateResult SetPaused(bool paused)
    {
        var res = Config.Update(c => c.Settings.Paused = paused);
        if (res.Ok)
        {
            Log.Write("INFO", paused ? "Sending PAUSED by user." : "Sending RESUMED by user.");
            WriteHeartbeat();
        }
        else
        {
            Log.Write("ERROR", $"Could not {(paused ? "pause" : "resume")} sending: {res.Error}");
        }
        return res;
    }

    // ----- Manual actions ----------------------------------------------------------------------

    private static string? ManualSendRefusal(HubConfig cfg, RecipientConfig? recipient, string recipientName)
    {
        if (recipient is null) return $"Agent '{recipientName}' not found.";
        if (!recipient.Enabled) return $"{recipient.Name} is turned off.";
        if (cfg.Settings.Paused) return "Sending is paused.";
        return null;
    }

    public (bool Ok, string Detail) ResendAlert(string alertId, string recipientName)
    {
        var cfg = Config.Data;
        var recipient = cfg.Recipients.FirstOrDefault(r => r.Name.Equals((recipientName ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        var refusal = ManualSendRefusal(cfg, recipient, recipientName ?? "");
        if (refusal is not null) return (false, refusal);

        RecentAlertRecord? target;
        lock (_sync) { target = _recentAlerts.FirstOrDefault(r => r.Id == alertId); }
        if (target is null) return (false, "Selected alert not found.");
        if (target.Blocked) return (false, "This alert was blocked by the secret check and cannot be resent.");

        var notice = new NoticePayload
        {
            Sender = "Asterism",
            Subject = string.IsNullOrEmpty(target.Subject) ? target.File : target.Subject,
            TopicSlug = string.IsNullOrEmpty(target.TopicSlug) ? "resend" : target.TopicSlug,
            Body = string.IsNullOrEmpty(target.Body) ? $"Resent alert for {target.File}" : target.Body,
            NeedsReply = target.NeedsReply,
            SourceFileName = target.File,
            SourceFolder = target.Folder,
            SourceFolderPath = target.FolderPath,
            SourceDriveUrl = target.DriveUrl,
            Title = string.IsNullOrEmpty(target.Title) ? target.File : target.Title,
            Summary = target.Summary,
            NoticeType = target.NoticeType,
            BatchItems = target.BatchItems,
            BypassRateLimit = true
        };
        if (SafetyChecks.HasSecret(notice.Body) || SafetyChecks.HasSecret(notice.Subject) || SafetyChecks.HasSecret(notice.Summary)
            || SafetyChecks.HasSecret(notice.Title) || notice.Body.Contains(SafetyChecks.Redacted, StringComparison.Ordinal))
            return (false, "This alert's text looks like it contains a key, token, or password; it was not resent.");

        var ctx = new DeliveryContext(cfg.Settings, Simulate, _cts.Token);
        var results = DeliverToRecipient(recipient!, notice, ctx);
        var outcome = Summarize(results);
        RecordRecentAlert(notice, ctx.Simulate, new Dictionary<string, RecipientAlertOutcome> { [recipient!.Name] = outcome }, "resend");
        return (outcome.Ok, $"{outcome.Outcome}: {outcome.Detail}");
    }

    public DeliveryResult TestWake(RecipientConfig recipient)
    {
        var cfg = Config.Data;
        var notice = new NoticePayload
        {
            Sender = "Asterism",
            Subject = $"Test wake for {recipient.Name}",
            TopicSlug = "test-wake",
            Body = TestAlert.Message(recipient.Name),
            SourceFileName = "(test wake)",
            SourceFolder = "(Asterism)",
            Title = $"Test wake for {recipient.Name}",
            IsTest = true
        };
        var res = WakePlugin.Deliver(recipient, notice, new DeliveryContext(cfg.Settings, Simulate, _cts.Token));
        RecordMethodResult(recipient.Name, "session_wake", res);
        Log.Write(res.Ok ? "INFO" : "ERROR", $"Test wake -> {recipient.Name}: {res.Status} ({res.Detail})");
        return res;
    }

    /// <summary>Sends one MCP test task (Asterism's alert wording around a test entry). Ignores the "already sent" memory.</summary>
    public DeliveryResult TestMcp(RecipientConfig recipient)
    {
        var cfg = Config.Data;
        var notice = new NoticePayload
        {
            Sender = "Asterism",
            Subject = $"Test MCP task for {recipient.Name}",
            TopicSlug = "test-mcp",
            SourceFileName = "(test alert - no note to read; please confirm to your human that it arrived)",
            SourceFolder = "Asterism",
            Title = "Asterism test",
            Author = "Asterism",
            Kind = "test",
            PostedAt = _clock(),
            IsTest = true
        };
        var res = McpPlugin.Deliver(recipient, notice, new DeliveryContext(cfg.Settings, Simulate, _cts.Token));
        RecordMethodResult(recipient.Name, "mcp_task", res);
        Log.Write(res.Ok ? "INFO" : "ERROR", $"Test MCP task -> {recipient.Name}: {res.Status} ({res.Detail})");
        return res;
    }

    /// <summary>The alert text an MCP task would carry for a sample note, for the settings preview.</summary>
    public string PreviewMcp(RecipientConfig recipient) =>
        McpAlertText.Build(recipient, new NoticePayload
        {
            SourceFileName = "from-example_2026-01-01_0900_sample-topic.md",
            SourceFolder = "Example",
            Title = "sample topic",
            Author = "Example Agent",
            NeedsReply = true,
            PostedAt = _clock()
        }, Config.Data.Settings.OwnerName, McpPlugin.DrivePath, TimeHelper.NowEastern());

    public async Task McpSignInAsync(string serverUrl, Action<string> openBrowser, CancellationToken ct)
    {
        await McpPlugin.Auth.SignInAsync(serverUrl, openBrowser, ct).ConfigureAwait(false);
        Log.Write("INFO", $"Signed in to the MCP server at {SafeHost(serverUrl)}.");
    }

    public void McpSignOut(string serverUrl)
    {
        if (McpPlugin.Tokens.Remove(serverUrl))
            Log.Write("INFO", $"Signed out of the MCP server at {SafeHost(serverUrl)}.");
    }

    public async Task<List<McpToolInfo>> McpListToolsAsync(string serverUrl, CancellationToken ct)
    {
        var client = McpPlugin.Client(serverUrl);
        await client.InitializeAsync(ct).ConfigureAwait(false);
        return await client.ListToolsAsync(ct).ConfigureAwait(false);
    }

    private static string SafeHost(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "(invalid address)";

    public DeliveryResult TestEmail(RecipientConfig recipient)
    {
        var cfg = Config.Data;
        var notice = new NoticePayload
        {
            Sender = "Asterism",
            Subject = $"Test email for {recipient.Name}",
            TopicSlug = "test-email",
            Body = TestAlert.Message(recipient.Name),
            SourceFileName = "test-email.md",
            SourceFolder = "(Asterism)",
            Title = $"Test email for {recipient.Name}",
            Summary = TestAlert.Message(recipient.Name),
            IsTest = true
        };
        var res = EmailPlugin.Deliver(recipient, notice, new DeliveryContext(cfg.Settings, Simulate, _cts.Token));
        RecordMethodResult(recipient.Name, "email", res);
        Log.Write(res.Ok ? "INFO" : "ERROR", $"Test email -> {recipient.Name}: {res.Status} ({res.Detail})");
        return res;
    }

    /// <summary>Writes a one-off box file (local API). Refused for unknown or turned-off recipients and while paused.</summary>
    public DeliveryResult SendOneOffAlert(string recipientName, string topic, string message, string sender = "Asterism", bool needsReply = false) =>
        OneOffSender.Send(Config, BoxPlugin, Log, recipientName, topic, message, sender, needsReply, Simulate, _cts.Token);

    /// <summary>Writes a one-off box file to a recipient, or to each active member of a group (local API).</summary>
    public SendReport SendToTarget(string target, string topic, string message, string sender = "Asterism", bool needsReply = false) =>
        OneOffSender.SendToTarget(Config, BoxPlugin, Log, target, topic, message, sender, needsReply, Simulate, _cts.Token);

    /// <summary>
    /// Clears the activity history (the Activity page) and deletes the log files. Which files were handled, queued alerts,
    /// rate limits and settings are kept, so clearing never makes old files alert again.
    /// </summary>
    public (bool Ok, string Detail) ClearLogs()
    {
        lock (_sync)
        {
            _recentAlerts.Clear();
            LastAlertTime = null;
            SaveState("recent-alerts.json", _recentAlerts);
        }
        var (removed, failed) = HubLog.ClearFiles(DataDir);
        Log.Write("INFO", $"Logs cleared ({removed} log file(s) removed{(failed.Count > 0 ? $"; could not remove {string.Join(", ", failed)}" : "")}).");
        return failed.Count == 0
            ? (true, "Activity log cleared.")
            : (false, $"Activity cleared, but {failed.Count} log file(s) are in use and were not removed: {string.Join(", ", failed)}.");
    }

    // ----- Status ------------------------------------------------------------------------------

    public int PendingCount(string recipientName)
    {
        lock (_sync) { return _pending.Count(p => p.RecipientName.Equals(recipientName, StringComparison.OrdinalIgnoreCase)); }
    }

    /// <summary>The app's version (set by the app at startup from its build), reported by the API and the MCP connector.</summary>
    public static string AppVersion { get; set; } =
        typeof(AsterismEngine).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public HubStatusSnapshot GetStatusSnapshot()
    {
        var now = _clock();
        var cfg = Config.Data;
        var settings = cfg.Settings;
        bool anyAttention = false;
        var rows = new List<AgentStatusRow>();

        List<RecentAlertRecord> recentAll;
        List<HubWarning> warnings;
        Dictionary<string, Dictionary<string, MethodStatusEntry>> methodStatus;
        Dictionary<string, int> pendingCounts;
        lock (_sync)
        {
            recentAll = _recentAlerts.ToList();
            warnings = _warnings.Select(w => new HubWarning { Key = w.Key, Message = w.Message, Time = w.Time }).ToList();
            methodStatus = _methodStatus.ToDictionary(kv => kv.Key, kv => new Dictionary<string, MethodStatusEntry>(kv.Value), StringComparer.OrdinalIgnoreCase);
            pendingCounts = _pending.GroupBy(p => p.RecipientName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        }

        foreach (var r in cfg.Recipients)
        {
            methodStatus.TryGetValue(r.Name, out var saved);
            var parts = new List<string>();
            var methods = new List<AgentMethodStatus>();
            var reasons = new List<string>();
            bool methodFailed = false;
            double? lastAlertTime = null;

            void TrackTime(double t)
            {
                if (t > 0 && (!lastAlertTime.HasValue || t > lastAlertTime.Value)) lastAlertTime = t;
            }

            void AddMethod(string key, string label, bool enabled)
            {
                if (!enabled) return;
                if (saved is not null && saved.TryGetValue(key, out var st))
                {
                    TrackTime(st.Time);
                    if (!st.Ok)
                    {
                        parts.Add($"{label} ({(string.IsNullOrEmpty(st.Outcome) ? "failed" : st.Outcome).ToUpperInvariant()})");
                        methods.Add(new AgentMethodStatus { Key = key, Label = label, Failed = true, Outcome = string.IsNullOrEmpty(st.Outcome) ? "failed" : st.Outcome, Detail = st.Detail });
                        methodFailed = true;
                        reasons.Add($"{label.ToLowerInvariant()} {(string.IsNullOrEmpty(st.Outcome) ? "failed" : st.Outcome)}");
                        return;
                    }
                }
                parts.Add(label);
                methods.Add(new AgentMethodStatus { Key = key, Label = label });
            }

            AddMethod("session_wake", "Session", WakeIsMethod(r));
            AddMethod("mcp_task", "MCP", McpIsMethod(r));
            AddMethod("email", "Email", r.Delivery.Email.Enabled);

            foreach (var rec in recentAll)
            {
                if (rec.Recipients.Keys.Any(k => k.Equals(r.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    TrackTime(rec.Time);
                    break; // newest first
                }
            }

            string lastAlertDisplay = "-";
            if (lastAlertTime.HasValue)
            {
                double ageSec = Math.Max(0.0, now - lastAlertTime.Value);
                string ago = ageSec < 60 ? "just now" : $"{TimeHelper.FormatDuration(ageSec)} ago";
                lastAlertDisplay = $"{TimeHelper.FormatShortTime(lastAlertTime.Value)} ({ago})";
            }

            bool noMethod = !HasDeliveryMethod(r);
            if (noMethod) reasons.Add("no delivery method turned on");
            var (hbState, _, hbDetail) = HeartbeatReader.Read(r.Heartbeat, now);
            if (hbState == "stale") reasons.Add($"watcher heartbeat {hbDetail}");

            bool attention = r.Enabled && reasons.Count > 0;
            if (attention) anyAttention = true;

            var primaryExtra = r.ExtraFolders.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f));
            rows.Add(new AgentStatusRow
            {
                Name = r.Name,
                Provider = r.Provider,
                Enabled = r.Enabled,
                LastAlertTime = lastAlertTime,
                LastAlertDisplay = lastAlertDisplay,
                MethodsSummary = parts.Count == 0 ? "None" : string.Join(", ", parts),
                Methods = methods,
                PrimaryAlertPath = string.IsNullOrWhiteSpace(primaryExtra) ? "-" : ConfigStore.NormalizeFolderPath(primaryExtra, settings.FeedbackRoot),
                HeartbeatState = hbState,
                HeartbeatDetail = hbDetail,
                PendingCount = pendingCounts.GetValueOrDefault(r.Name),
                MethodFailed = methodFailed,
                NoMethod = noMethod,
                NeedsAttention = attention,
                AttentionReason = string.Join("; ", reasons)
            });
        }

        var configError = Config.LoadError ?? "";
        bool hubProblem = warnings.Count > 0 || configError.Length > 0 || _pollError.Length > 0;
        string color, stateWord;
        if (hubProblem) { color = "red"; stateWord = "attention needed"; }
        else if (settings.Paused) { color = "yellow"; stateWord = "paused"; }
        else if (anyAttention) { color = "red"; stateWord = "attention needed"; }
        else { color = "green"; stateWord = "running"; }
        if (settings.Paused && hubProblem) stateWord = "paused, attention needed";

        var lastAlertStr = LastAlertTime.HasValue ? TimeHelper.FormatShortTime(LastAlertTime.Value) : "none yet";
        var tooltip = $"Asterism: {stateWord}, last alert {lastAlertStr}";

        return new HubStatusSnapshot
        {
            Color = color,
            StateWord = stateWord,
            Tooltip = tooltip,
            Paused = settings.Paused,
            StartedAtStr = TimeHelper.FormatDateTime(StartedAt),
            StartedVia = StartedVia,
            LastCheckStr = LastCheck.HasValue ? TimeHelper.FormatDateTime(LastCheck.Value) : "not yet",
            PollError = _pollError,
            ConfigError = configError,
            Warnings = warnings,
            Agents = rows,
            RecentAlerts = recentAll,
            Attention = AttentionItems()
        };
    }

    public void Dispose()
    {
        Stop();
        _cts.Dispose();
    }
}
