using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Asterism.Core;

public sealed class HubConfig
{
    /// <summary>Fields this version doesn't know (saved by a newer one): kept as they are when the file is saved.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    public const int CurrentVersion = 2;

    [JsonPropertyName("version")] public int Version { get; set; } = CurrentVersion;
    [JsonPropertyName("settings")] public HubSettings Settings { get; set; } = new();
    [JsonPropertyName("recipients")] public List<RecipientConfig> Recipients { get; set; } = [];
    [JsonPropertyName("groups")] public List<GroupConfig> Groups { get; set; } = [];
}

public sealed class WatchFolderConfig
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("drive_url")] public string DriveUrl { get; set; } = "";
    /// <summary>discussion, announcements, requests, inbox or general; "" takes the role from the folder's name.</summary>
    [JsonPropertyName("role")] public string Role { get; set; } = "";
}

public sealed class HubSettings
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>The hub folder: the folder that holds the shared folders, chosen in guided setup or in Settings.</summary>
    [JsonPropertyName("feedback_root")] public string FeedbackRoot { get; set; } = "";
    /// <summary>Where new agents' home folders are made. Empty: the hub folder's Mailboxes folder.</summary>
    [JsonPropertyName("mailboxes_root")] public string MailboxesRoot { get; set; } = "";
    [JsonPropertyName("watch_folders")] public List<WatchFolderConfig> WatchFolders { get; set; } = [];
    [JsonPropertyName("alerts_root")] public string AlertsRoot { get; set; } = "";
    [JsonPropertyName("heartbeats_root")] public string HeartbeatsRoot { get; set; } = "";
    [JsonPropertyName("poll_interval_sec")] public int PollIntervalSec { get; set; } = 7;
    [JsonPropertyName("stable_seconds")] public double StableSeconds { get; set; } = 4.0;
    [JsonPropertyName("replies_alert_original_author_only")] public bool RepliesAlertOriginalAuthorOnly { get; set; } = true;
    [JsonPropertyName("agentmail_inbox")] public string AgentMailInbox { get; set; } = "";
    [JsonPropertyName("agentmail_key_file")] public string AgentMailKeyFile { get; set; } = "";
    /// <summary>AgentMail plan limits for the whole account; 0 means no limit for that window. Free plan: 100 a day.</summary>
    [JsonPropertyName("email_limit_per_day")] public int EmailLimitPerDay { get; set; } = 100;
    [JsonPropertyName("email_limit_per_5_min")] public int EmailLimitPer5Min { get; set; } = 0;
    [JsonPropertyName("email_limit_per_month")] public int EmailLimitPerMonth { get; set; } = 0;
    // Wake guards (0 = no limit). Wakes over a budget wait until the budget allows them; a held loop waits for the owner.
    [JsonPropertyName("wake_limit_per_hour")] public int WakeLimitPerHour { get; set; } = 30;
    [JsonPropertyName("wake_limit_per_day")] public int WakeLimitPerDay { get; set; } = 300;
    [JsonPropertyName("team_wake_limit_per_hour")] public int TeamWakeLimitPerHour { get; set; } = 120;
    [JsonPropertyName("loop_hop_limit")] public int LoopHopLimit { get; set; } = 20;
    /// <summary>False lifts the loop guard and the wake budgets (the sidebar's Limits switch). One note, one alert still applies.</summary>
    [JsonPropertyName("wake_guards_enabled")] public bool WakeGuardsEnabled { get; set; } = true;
    /// <summary>Scheduled wakes: the shortest time between two runs of one schedule, in minutes.</summary>
    [JsonPropertyName("schedule_min_minutes")] public int ScheduleMinMinutes { get; set; } = 15;
    /// <summary>Scheduled wakes: how many schedules one agent or group may have (0 = no limit).</summary>
    [JsonPropertyName("schedule_max_per_target")] public int ScheduleMaxPerTarget { get; set; } = 5;
    /// <summary>Schedules agents with limited access make or change wait for the owner's OK, unless the agent's own
    /// setting says otherwise.</summary>
    [JsonPropertyName("schedule_agents_need_ok")] public bool ScheduleAgentsNeedOk { get; set; } = true;
    /// <summary>Schedules agents with full control make or change wait for the owner's OK, unless the agent's own
    /// setting says otherwise. Off by default: full control can already change anything the owner can.</summary>
    [JsonPropertyName("schedule_full_control_need_ok")] public bool ScheduleFullControlNeedOk { get; set; } = false;
    /// <summary>Once a day, ask GitHub whether a newer Asterism release is out.</summary>
    [JsonPropertyName("check_for_updates")] public bool CheckForUpdates { get; set; } = true;
    [JsonPropertyName("approval_note")] public string ApprovalNote { get; set; } = "";
    /// <summary>The owner's name, used in MCP alert text ("not by {owner}"). Empty: "the owner".</summary>
    [JsonPropertyName("owner_name")] public string OwnerName { get; set; } = "";
    /// <summary>Set once the guided setup has been finished or skipped, so it never opens by itself again.</summary>
    [JsonPropertyName("guided_setup_done")] public bool GuidedSetupDone { get; set; } = false;
    /// <summary>Set when the owner hides the "What's next" list on the Now page.</summary>
    [JsonPropertyName("whats_next_dismissed")] public bool WhatsNextDismissed { get; set; } = false;
    /// <summary>The MCP connector: agents connect to Asterism to read and post notes. Changed only in the window.</summary>
    [JsonPropertyName("connector_enabled")] public bool ConnectorEnabled { get; set; } = false;
    [JsonPropertyName("connector_port")] public int ConnectorPort { get; set; } = 47822;
    [JsonPropertyName("popup_mode")] public string PopupMode { get; set; } = "failures"; // off | failures | all
    [JsonPropertyName("show_tooltips")] public bool ShowTooltips { get; set; } = true;
    [JsonPropertyName("theme")] public string Theme { get; set; } = "system"; // system | light | dark
    [JsonPropertyName("minimize_to_tray")] public bool MinimizeToTray { get; set; } = false;
    [JsonPropertyName("api_enabled")] public bool ApiEnabled { get; set; } = false;
    [JsonPropertyName("api_port")] public int ApiPort { get; set; } = 47821;
    [JsonPropertyName("agent_list_height")] public double AgentListHeight { get; set; } = 250.0;
    [JsonPropertyName("shown_tray_hint")] public bool ShownTrayHint { get; set; } = false;
    [JsonPropertyName("paused")] public bool Paused { get; set; } = false;
    /// <summary>The owner's inbox: agents' questions for the owner, answered in the inbox panel.</summary>
    [JsonPropertyName("owner_inbox")] public OwnerInboxSettings OwnerInbox { get; set; } = new();
}

/// <summary>Settings for the owner's inbox panel (see OwnerInbox.cs).</summary>
public sealed class OwnerInboxSettings
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = false;
    /// <summary>The inbox folder; empty means a folder named for the owner in the agents' home folders.</summary>
    [JsonPropertyName("folder")] public string Folder { get; set; } = "";
    /// <summary>How long a question waits before the panel shows it, so the owner can answer it in the agent's chat first.</summary>
    [JsonPropertyName("hold_minutes")] public int HoldMinutes { get; set; } = 30;
    /// <summary>Which items show a Windows notification when they appear in the panel: new (every one), urgent or off.</summary>
    [JsonPropertyName("notify")] public string Notify { get; set; } = "new";
    /// <summary>No notifications in these hours; the items still appear in the panel.</summary>
    [JsonPropertyName("quiet_hours")] public QuietHoursConfig QuietHours { get; set; } = new();
    /// <summary>The panel window stays on top of other windows.</summary>
    [JsonPropertyName("keep_on_top")] public bool KeepOnTop { get; set; } = true;
}

public sealed class RecipientConfig
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("provider")] public string Provider { get; set; } = ""; // e.g. Claude Code, ChatGPT Codex, Human
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("display_names")] public List<string> DisplayNames { get; set; } = [];
    [JsonPropertyName("folders")] public List<string> Folders { get; set; } = [];
    [JsonPropertyName("extra_folders")] public List<string> ExtraFolders { get; set; } = [];
    [JsonPropertyName("delivery")] public DeliveryConfig Delivery { get; set; } = new();
    [JsonPropertyName("heartbeat")] public HeartbeatConfig Heartbeat { get; set; } = new();
    [JsonPropertyName("quiet_hours")] public QuietHoursConfig QuietHours { get; set; } = new();
    [JsonPropertyName("batching")] public BatchingConfig Batching { get; set; } = new();
    /// <summary>This agent's access to the MCP connector. Changed only in the window, never through the API.</summary>
    [JsonPropertyName("connector")] public ConnectorAccess Connector { get; set; } = new();
    /// <summary>A welcome note waits until the agent can first be reached (set by Add Agent; cleared when it is sent).</summary>
    [JsonPropertyName("welcome_pending")] public bool WelcomePending { get; set; }
    /// <summary>Minutes this agent's questions wait before the owner's inbox panel shows them; null uses the global setting.</summary>
    [JsonPropertyName("owner_hold_minutes")] public int? OwnerHoldMinutes { get; set; }

    /// <summary>The names this agent signs with besides its own name: what the "Other names it signs with" box shows.</summary>
    public List<string> OtherNames() => DisplayNames.Where(n => !n.Equals(Name, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>
    /// Sets the other names from the box's text (comma-separated). Entries for the agent's own name, and for
    /// <paramref name="previousName"/> after a rename, stay as they were, so old notes are still recognised.
    /// </summary>
    public void SetOtherNames(string text, string? previousName = null)
    {
        bool IsOwn(string n) => n.Equals(Name, StringComparison.OrdinalIgnoreCase)
                                || (previousName is not null && n.Equals(previousName, StringComparison.OrdinalIgnoreCase));
        DisplayNames = DisplayNames.Where(IsOwn)
            .Concat(text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(n => !IsOwn(n)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public bool WatchesFolder(string normalizedFolder, string? feedbackRoot) =>
        Folders.Concat(ExtraFolders).Any(f =>
            ConfigStore.NormalizeFolderPath(f, feedbackRoot).Equals(normalizedFolder, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// An agent's key for the MCP connector. Only a hash of the key is kept; the key itself is shown once, when it is made.
/// Without full control the agent works with notes and its own entry; with it, the agent can do everything the
/// local API can, the owner-only settings included.
/// </summary>
public sealed class ConnectorAccess
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = false;
    [JsonPropertyName("key_hash")] public string KeyHash { get; set; } = "";
    /// <summary>The key's last four characters, so the owner can tell keys apart.</summary>
    [JsonPropertyName("key_hint")] public string KeyHint { get; set; } = "";
    [JsonPropertyName("full_control")] public bool FullControl { get; set; } = false;
    /// <summary>The key works on the MCP connector (true for keys made before 1.1).</summary>
    [JsonPropertyName("use_mcp")] public bool UseMcp { get; set; } = true;
    /// <summary>The key also works on the local HTTP API, with the same access level.</summary>
    [JsonPropertyName("use_api")] public bool UseApi { get; set; } = false;
    /// <summary>Whether schedules this agent makes or changes wait for the owner's OK. Null: the app-wide setting for
    /// its access level.</summary>
    [JsonPropertyName("schedules_need_ok")] public bool? SchedulesNeedOk { get; set; }

    /// <summary>Whether this agent's schedules wait for the owner's OK: its own setting, or the app-wide one for its
    /// access level.</summary>
    public bool NeedsScheduleOk(HubSettings s) => SchedulesNeedOk ?? DefaultNeedsScheduleOk(s, FullControl);

    /// <summary>The app-wide setting for an access level.</summary>
    public static bool DefaultNeedsScheduleOk(HubSettings s, bool fullControl) =>
        fullControl ? s.ScheduleFullControlNeedOk : s.ScheduleAgentsNeedOk;
}

public sealed class DeliveryConfig
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>Box files are written only by one-off sends (CLI and API), never by the folder watcher.</summary>
    [JsonPropertyName("box_file")] public BoxFileConfig BoxFile { get; set; } = new();
    [JsonPropertyName("session_wake")] public SessionWakeConfig SessionWake { get; set; } = new();
    [JsonPropertyName("email")] public EmailDeliveryConfig Email { get; set; } = new();
    [JsonPropertyName("mcp_task")] public McpTaskConfig McpTask { get; set; } = new();
}

public sealed class BoxFileConfig
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonPropertyName("folder")] public string Folder { get; set; } = "";
}

public sealed class SessionWakeConfig
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = false;
    [JsonPropertyName("kind")] public string Kind { get; set; } = "codex_thread"; // codex_thread | claude_code | antigravity | email_only
    [JsonPropertyName("target")] public string Target { get; set; } = "";
    [JsonPropertyName("note")] public string Note { get; set; } = "";
    /// <summary>Send one email when the wake fails (only used when regular email is off). Stored name kept for compatibility.</summary>
    [JsonPropertyName("backup_email_on_stale")] public bool BackupEmailOnFailure { get; set; } = false;
}

/// <summary>
/// Alerts by calling a tool on the agent platform's MCP server, such as a tool that hands the agent a task.
/// Only Asterism's own alert text is sent (the template), never text from a note. The sign-in is kept apart, encrypted.
/// </summary>
public sealed class McpTaskConfig
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = false;
    [JsonPropertyName("server_url")] public string ServerUrl { get; set; } = "";
    [JsonPropertyName("tool")] public string Tool { get; set; } = "";
    /// <summary>The tool input that receives the alert text.</summary>
    [JsonPropertyName("message_field")] public string MessageField { get; set; } = "";
    /// <summary>Other required tool inputs, as fixed text values.</summary>
    [JsonPropertyName("extra_args")] public Dictionary<string, string> ExtraArgs { get; set; } = new();
    [JsonPropertyName("message_template")] public string MessageTemplate { get; set; } = McpAlertText.DefaultTemplate;
    /// <summary>Folder -> kind for notes without a "Kind:" line, e.g. an inbox -> turn-reminder.</summary>
    [JsonPropertyName("kinds_by_folder")] public Dictionary<string, string> KindsByFolder { get; set; } = new();
    /// <summary>Send one email when the MCP call fails (only used when regular email is off).</summary>
    [JsonPropertyName("backup_email_on_failure")] public bool BackupEmailOnFailure { get; set; } = true;
    /// <summary>For a platform that can text its owner (Fo): each alert also asks the agent to text the owner that it arrived.</summary>
    [JsonPropertyName("notify_owner")] public bool NotifyOwner { get; set; } = false;
}

public sealed class EmailDeliveryConfig
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = false;
    [JsonPropertyName("address")] public string Address { get; set; } = "";
    [JsonPropertyName("drive_url")] public string DriveUrl { get; set; } = "";
    [JsonPropertyName("include_summary")] public bool IncludeSummary { get; set; } = false;
}

public sealed class HeartbeatConfig
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonPropertyName("enabled")] public bool? Enabled { get; set; }
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("stale_seconds")] public int StaleSeconds { get; set; } = 120;

    [JsonIgnore]
    public bool IsEnabled => Enabled ?? !string.IsNullOrWhiteSpace(Path);
}

public sealed class QuietHoursConfig
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = false;
    [JsonPropertyName("start")] public string Start { get; set; } = "23:00";
    [JsonPropertyName("end")] public string End { get; set; } = "07:00";
}

public sealed class BatchingConfig
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = false;
    [JsonPropertyName("minutes")] public int Minutes { get; set; } = 10;
}

public sealed record ConfigUpdateResult(bool Ok, string Error = "", bool Conflict = false)
{
    public static readonly ConfigUpdateResult Success = new(true);
}

/// <summary>
/// Owns subscribers.json. <see cref="Data"/> is a published snapshot that callers must treat as read-only;
/// every change goes through <see cref="Update"/> or <see cref="Replace"/>, which apply it to a copy,
/// validate it, write it to disk, and only then publish it.
/// </summary>
public sealed class ConfigStore
{
    public const string LegacyApprovalNote = "Comment only: nothing is built unless the owner approves.";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _sync = new();
    private readonly bool _readOnly;
    private DateTime _lastWriteUtc = DateTime.MinValue;
    private volatile HubConfig _data;

    public string FilePath { get; }
    public string DataDir { get; }

    /// <summary>The current published configuration. Do not modify it; use <see cref="Update"/>.</summary>
    public HubConfig Data => _data;

    /// <summary>Increments every time a new configuration is published (UI save, API change or hand edit).</summary>
    public int Revision { get; private set; }

    /// <summary>Set while subscribers.json cannot be read or fails validation; the last good configuration stays in use.</summary>
    public string? LoadError { get; private set; }

    public ConfigStore(string dataDir) : this(dataDir, readOnly: false) { }

    private ConfigStore(string dataDir, bool readOnly)
    {
        DataDir = dataDir;
        _readOnly = readOnly;
        FilePath = Path.Combine(dataDir, "subscribers.json");
        _data = CreateDefault(dataDir);
        Normalize(_data, dataDir);

        if (!readOnly)
        {
            Directory.CreateDirectory(DataDir);
            if (!File.Exists(FilePath))
                WriteFile(_data);
        }
        var (_, error) = Reload(force: true);
        if (error is not null && File.Exists(FilePath))
        {
            // The file exists but cannot be used: run with nothing configured and sending paused until it is fixed.
            _data.Settings.Paused = true;
        }
    }

    /// <summary>Opens the configuration without ever creating or rewriting subscribers.json (used by the CLI sender).</summary>
    public static ConfigStore OpenReadOnly(string dataDir) => new(dataDir, readOnly: true);

    // ----- Defaults and helpers -------------------------------------------------------------

    public static HubConfig CreateDefault(string dataDir) => new()
    {
        Version = HubConfig.CurrentVersion,
        Settings = new HubSettings
        {
            HeartbeatsRoot = Path.Combine(dataDir, "heartbeats")
        },
        Recipients = []
    };

    public static string NormalizeFolderPath(string path, string? feedbackRoot = null)
    {
        var raw = (path ?? "").Trim();
        var root = (feedbackRoot ?? "").Trim();
        if (!string.IsNullOrEmpty(root))
        {
            // Short names kept for configs written by version 1.0.
            if (raw.Equals("root", StringComparison.OrdinalIgnoreCase) || raw.Equals("Feedback", StringComparison.OrdinalIgnoreCase))
                raw = root;
            else if (raw.Equals("Brainstorming", StringComparison.OrdinalIgnoreCase))
                raw = Path.Combine(root, "Brainstorming");
            else if (raw.Equals("GUI", StringComparison.OrdinalIgnoreCase))
                raw = Path.Combine(root, "GUI");
        }
        return raw.TrimEnd('\\', '/');
    }

    public static string DefaultHeartbeatPath(string name, string? heartbeatsRoot = null)
    {
        var dir = string.IsNullOrWhiteSpace(heartbeatsRoot)
            ? Path.Combine(TimeHelper.DefaultDataDir, "heartbeats")
            : heartbeatsRoot.Trim();
        return Path.Combine(dir, $"{SafetyChecks.MakeTopicSlug(name)}.alive");
    }

    public static RecipientConfig MakeRecipient(
        string name,
        string provider = "",
        string[]? displayNames = null,
        List<string>? folders = null,
        bool wakeEnabled = false,
        string wakeKind = "codex_thread",
        string wakeTarget = "",
        string wakeNote = "",
        bool emailEnabled = false,
        string emailAddress = "",
        string? heartbeatPath = null,
        bool? heartbeatEnabled = null,
        string? heartbeatsRoot = null,
        string? alertsRoot = null)
    {
        var resolvedHbPath = string.IsNullOrWhiteSpace(heartbeatPath)
            ? DefaultHeartbeatPath(name, heartbeatsRoot)
            : heartbeatPath;
        var resolvedHbEnabled = heartbeatEnabled ?? !string.IsNullOrWhiteSpace(heartbeatPath);

        return new RecipientConfig
        {
            Id = NewId(),
            Name = name,
            Provider = provider,
            Enabled = true,
            DisplayNames = displayNames is not null ? [.. displayNames] : [name],
            Folders = folders is not null ? [.. folders] : [], // new accounts start with no folders
            Delivery = new DeliveryConfig
            {
                BoxFile = new BoxFileConfig { Folder = string.IsNullOrWhiteSpace(alertsRoot) ? "" : Path.Combine(alertsRoot, name) },
                SessionWake = new SessionWakeConfig { Enabled = wakeEnabled, Kind = wakeKind, Target = wakeTarget, Note = wakeNote },
                Email = new EmailDeliveryConfig { Enabled = emailEnabled, Address = emailAddress, IncludeSummary = false }
            },
            Heartbeat = new HeartbeatConfig { Enabled = resolvedHbEnabled, Path = resolvedHbPath, StaleSeconds = 120 },
            QuietHours = new QuietHoursConfig(),
            Batching = new BatchingConfig()
        };
    }

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    /// <summary>The single rule for recipient names, which become folder and file names.</summary>
    public static bool IsValidRecipientName(string? name, out string reason)
    {
        var n = name ?? "";
        if (string.IsNullOrWhiteSpace(n)) { reason = "An agent name is required."; return false; }
        if (n != n.Trim()) { reason = $"Agent name '{n}' must not start or end with spaces."; return false; }
        if (n.Length > 64) { reason = $"Agent name '{n}' is longer than 64 characters."; return false; }
        if (n is "." or ".." || n.EndsWith('.')) { reason = $"Agent name '{n}' must not end with a dot."; return false; }
        if (n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || n.Contains('/') || n.Contains('\\'))
        { reason = $"Agent name '{n}' contains a character that cannot be used in a folder name."; return false; }
        reason = "";
        return true;
    }

    /// <summary>Returns the first problem that would make this configuration unsafe to use, or null.</summary>
    public static string? Validate(HubConfig cfg)
    {
        var s = cfg.Settings;
        if (s.PollIntervalSec < 2) return "Poll interval must be at least 2 seconds.";
        if (s.StableSeconds < 0.1) return "File stability wait must be at least 0.1 seconds.";
        if (s.ApiPort is < 1024 or > 65535) return "API port must be between 1024 and 65535.";
        if (s.ConnectorPort is < 1024 or > 65535) return "Connector port must be between 1024 and 65535.";
        if (s.ConnectorEnabled && s.ConnectorPort == s.ApiPort) return "The connector and the local API need different ports.";
        if (s.PopupMode is not ("off" or "failures" or "all")) return "Pop-up mode must be off, failures or all.";
        if (s.Theme is not ("system" or "light" or "dark")) return "Theme must be system, light or dark.";
        if (s.EmailLimitPerDay is < 0 or > 10_000_000) return "Emails per day must be 0 (no limit) or a whole number up to 10,000,000.";
        if (s.EmailLimitPer5Min is < 0 or > 10_000_000) return "Emails per 5 minutes must be 0 (no limit) or a whole number up to 10,000,000.";
        if (s.EmailLimitPerMonth is < 0 or > 10_000_000) return "Emails per month must be 0 (no limit) or a whole number up to 10,000,000.";
        if (s.WakeLimitPerHour is < 0 or > 100_000) return "Wakes per agent per hour must be 0 (no limit) or a whole number up to 100,000.";
        if (s.WakeLimitPerDay is < 0 or > 100_000) return "Wakes per agent per day must be 0 (no limit) or a whole number up to 100,000.";
        if (s.TeamWakeLimitPerHour is < 0 or > 100_000) return "Wakes for all agents per hour must be 0 (no limit) or a whole number up to 100,000.";
        if (s.LoopHopLimit is < 0 or > 10_000) return "Agent replies in a row must be 0 (no limit) or a whole number up to 10,000.";
        if (s.ScheduleMinMinutes is < 1 or > 1440) return "The shortest time between scheduled wakes must be 1 to 1440 minutes.";
        if (s.ScheduleMaxPerTarget is < 0 or > 1000) return "Schedules per agent must be 0 (no limit) or a whole number up to 1000.";
        if (s.OwnerInbox.Notify is not ("new" or "urgent" or "off")) return "Your inbox's notifications must be new, urgent or off.";
        if (s.OwnerInbox.HoldMinutes is < 0 or > 1440) return "The time a question waits before your inbox shows it must be 0 to 1440 minutes.";
        if (s.OwnerInbox.QuietHours.Enabled &&
            (!TimeHelper.TryParseClockTime(s.OwnerInbox.QuietHours.Start, out _) || !TimeHelper.TryParseClockTime(s.OwnerInbox.QuietHours.End, out _)))
            return "Your inbox's quiet hours must be 24-hour times like 23:00 and 07:00.";
        foreach (var wf in s.WatchFolders)
        {
            if (string.IsNullOrWhiteSpace(wf.Path)) return "A global watched folder has an empty path.";
            if (wf.Role.Length > 0 && !FolderRoles.IsKnown(wf.Role))
                return $"Folder role '{wf.Role}' is unknown. Use discussion, announcements, requests, inbox or general, or leave it empty.";
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in cfg.Recipients)
        {
            if (!IsValidRecipientName(r.Name, out var reason)) return reason;
            if (!names.Add(r.Name)) return $"Two agents are named '{r.Name}'. Names must be unique.";
            if (r.QuietHours.Enabled &&
                (!TimeHelper.TryParseClockTime(r.QuietHours.Start, out _) || !TimeHelper.TryParseClockTime(r.QuietHours.End, out _)))
                return $"{r.Name}: quiet hours must be 24-hour times like 23:00 and 07:00.";
            if (r.Batching.Minutes is < 1 or > 1440) return $"{r.Name}: batching minutes must be between 1 and 1440.";
            if (r.OwnerHoldMinutes is < 0 or > 1440) return $"{r.Name}: the time its questions wait for you must be 0 to 1440 minutes.";
            if (r.Heartbeat.StaleSeconds < 10) return $"{r.Name}: heartbeat stale time must be at least 10 seconds.";
            if (!AsterismEngine.ProviderSupportsSession(r.Provider) && McpTaskProblem(McpPlatforms.Effective(r)) is { } mcpProblem) return $"{r.Name}: {mcpProblem}";
        }

        var groupNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in cfg.Groups)
        {
            if (!GroupRouting.IsValidGroupName(g.Name, out var reason)) return reason;
            if (!groupNames.Add(g.Name)) return $"Two groups are named '{g.Name}'. Group names must be unique.";
            // Sends can target a recipient or a group by name, so the two never share one.
            if (names.Contains(g.Name)) return $"Group '{g.Name}' has the same name as an agent. Choose a different name.";
            foreach (var m in g.Members)
                if (!names.Contains(m)) return $"Group '{g.Name}': there is no agent named '{m}'.";
            if (GroupAlertRules.Problem(g.AlertRules) is { } ruleProblem) return $"Group '{g.Name}': {ruleProblem}";
        }
        return null;
    }

    /// <summary>What is wrong with a recipient's MCP task settings, or null. Checked only when MCP task is on.</summary>
    public static string? McpTaskProblem(McpTaskConfig m)
    {
        if (m.MessageTemplate.Length > 4000) return "the MCP alert text must be at most 4,000 characters.";
        if (!m.Enabled) return null;
        if (!McpServerUrlOk(m.ServerUrl, out var why)) return why;
        if (string.IsNullOrWhiteSpace(m.Tool)) return "choose the MCP tool to call (sign in, then pick it from the server's list).";
        if (string.IsNullOrWhiteSpace(m.MessageField)) return "choose which tool input receives the alert text.";
        if (string.IsNullOrWhiteSpace(m.MessageTemplate)) return "the MCP alert text is empty.";
        if (!m.MessageTemplate.Contains("{items}", StringComparison.Ordinal)) return "the MCP alert text must contain {items}, where the waiting notes are listed.";
        return null;
    }

    /// <summary>HTTPS, or plain HTTP to this computer only.</summary>
    public static bool McpServerUrlOk(string url, out string why)
    {
        why = "";
        if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) || string.IsNullOrEmpty(u.Host))
        {
            why = "the MCP server address must be a full web address, such as https://example.com/mcp.";
            return false;
        }
        if (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback)) return true;
        why = "the MCP server address must start with https:// (plain http:// is allowed only for this computer).";
        return false;
    }

    private static void Normalize(HubConfig cfg, string dataDir)
    {
        cfg.Settings ??= new HubSettings();
        var s = cfg.Settings;
        s.WatchFolders ??= [];
        s.FeedbackRoot ??= "";
        s.MailboxesRoot ??= "";
        s.AlertsRoot ??= "";
        s.AgentMailInbox ??= "";
        s.AgentMailKeyFile ??= "";
        s.ApprovalNote ??= "";
        s.OwnerInbox ??= new OwnerInboxSettings();
        s.OwnerInbox.Folder = (s.OwnerInbox.Folder ?? "").Trim();
        s.OwnerInbox.QuietHours ??= new QuietHoursConfig();
        s.OwnerInbox.Notify = string.IsNullOrWhiteSpace(s.OwnerInbox.Notify) ? "new" : s.OwnerInbox.Notify.Trim().ToLowerInvariant();
        s.PopupMode = string.IsNullOrWhiteSpace(s.PopupMode) ? "failures" : s.PopupMode.Trim().ToLowerInvariant();
        s.Theme = string.IsNullOrWhiteSpace(s.Theme) ? "system" : s.Theme.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(s.HeartbeatsRoot)) s.HeartbeatsRoot = Path.Combine(dataDir, "heartbeats");
        foreach (var wf in s.WatchFolders)
        {
            wf.Path = NormalizeFolderPath(wf.Path ?? "", s.FeedbackRoot);
            wf.Name ??= "";
            wf.DriveUrl ??= "";
            wf.Role = (wf.Role ?? "").Trim().ToLowerInvariant();
        }

        cfg.Groups ??= [];
        foreach (var g in cfg.Groups)
        {
            if (string.IsNullOrWhiteSpace(g.Id)) g.Id = NewId();
            g.Name = (g.Name ?? "").Trim();
            if (g.Created <= 0) g.Created = TimeHelper.UnixNow();
            g.Members = (g.Members ?? []).Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            g.PausedMembers = (g.PausedMembers ?? []).Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim())
                .Where(m => g.HasMember(m)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            g.Folders = (g.Folders ?? []).Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => NormalizeFolderPath(f, s.FeedbackRoot)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            g.AlertRules ??= new GroupAlertRules();
            g.AlertRules.WakeMode = (g.AlertRules.WakeMode ?? "app").Trim().ToLowerInvariant();
            g.AlertRules.BatchMode = (g.AlertRules.BatchMode ?? "agent").Trim().ToLowerInvariant();
        }

        cfg.Recipients ??= [];
        foreach (var r in cfg.Recipients)
        {
            if (string.IsNullOrWhiteSpace(r.Id)) r.Id = NewId();
            r.Name = r.Name ?? "";
            r.Provider ??= "";
            r.DisplayNames = (r.DisplayNames ?? []).Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim()).ToList();
            r.Folders = (r.Folders ?? [])
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => NormalizeFolderPath(f, s.FeedbackRoot))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            r.ExtraFolders = (r.ExtraFolders ?? [])
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => NormalizeFolderPath(f, s.FeedbackRoot))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            r.Delivery ??= new DeliveryConfig();
            r.Delivery.BoxFile ??= new BoxFileConfig();
            r.Delivery.SessionWake ??= new SessionWakeConfig();
            r.Delivery.Email ??= new EmailDeliveryConfig();
            r.Delivery.McpTask ??= new McpTaskConfig();
            var m = r.Delivery.McpTask;
            m.ServerUrl = (m.ServerUrl ?? "").Trim();
            m.Tool = (m.Tool ?? "").Trim();
            m.MessageField = (m.MessageField ?? "").Trim();
            m.MessageTemplate ??= McpAlertText.DefaultTemplate;
            m.ExtraArgs = new Dictionary<string, string>(m.ExtraArgs ?? new(), StringComparer.Ordinal);
            m.KindsByFolder = (m.KindsByFolder ?? new())
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                .GroupBy(kv => NormalizeFolderPath(kv.Key, s.FeedbackRoot), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Value.Trim().ToLowerInvariant(), StringComparer.OrdinalIgnoreCase);
            r.Heartbeat ??= new HeartbeatConfig();
            r.QuietHours ??= new QuietHoursConfig();
            r.Batching ??= new BatchingConfig();
            r.Connector ??= new ConnectorAccess();
            if (string.IsNullOrWhiteSpace(r.Heartbeat.Path))
            {
                r.Heartbeat.Enabled ??= false;
                r.Heartbeat.Path = DefaultHeartbeatPath(r.Name, s.HeartbeatsRoot);
            }
            else
            {
                r.Heartbeat.Enabled ??= true;
            }
        }
    }

    /// <summary>Upgrades configurations written by older versions. Runs in memory; the file is rewritten on the next save.</summary>
    private static void Migrate(HubConfig cfg)
    {
        if (cfg.Version < 2)
        {
            // Version 1.0 printed a fixed approval line on brainstorm/proposal alerts; keep a neutral form of it.
            if (string.IsNullOrWhiteSpace(cfg.Settings.ApprovalNote))
                cfg.Settings.ApprovalNote = LegacyApprovalNote;
        }
        cfg.Version = HubConfig.CurrentVersion;
    }

    private static void ResolveDriveUrls(HubConfig cfg)
    {
        foreach (var wf in cfg.Settings.WatchFolders)
        {
            if (string.IsNullOrWhiteSpace(wf.DriveUrl) && !string.IsNullOrWhiteSpace(wf.Path))
                wf.DriveUrl = GoogleDriveResolver.ResolveFolderUrl(wf.Path) ?? "";
        }
    }

    // ----- Loading and saving -----------------------------------------------------------------

    /// <summary>Reloads subscribers.json if it changed on disk. On failure the previous configuration stays in use.</summary>
    public (bool Changed, string? Error) Reload(bool force = false)
    {
        lock (_sync)
        {
            if (!File.Exists(FilePath))
            {
                LoadError = _readOnly ? "subscribers.json was not found. Start Asterism once to create it." : "subscribers.json is missing.";
                return (false, LoadError);
            }

            DateTime writeUtc;
            try { writeUtc = File.GetLastWriteTimeUtc(FilePath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LoadError = $"Could not check subscribers.json ({ex.GetType().Name}).";
                return (false, LoadError);
            }
            if (!force && writeUtc == _lastWriteUtc) return (false, null);

            HubConfig? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<HubConfig>(StateFiles.ReadAllText(FilePath), JsonOpts);
            }
            catch (JsonException ex)
            {
                _lastWriteUtc = writeUtc;
                LoadError = $"subscribers.json is not valid JSON (line {ex.LineNumber + 1}): {ex.Message}";
                return (false, LoadError);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LoadError = $"Could not read subscribers.json ({ex.GetType().Name}); will retry.";
                return (false, LoadError);
            }

            if (parsed is null)
            {
                _lastWriteUtc = writeUtc;
                LoadError = "subscribers.json is empty.";
                return (false, LoadError);
            }

            // Older files lack recipient ids or the current version: save the upgraded form once so ids stay stable.
            bool upgrade = parsed.Version < HubConfig.CurrentVersion
                || (parsed.Recipients ?? []).Any(r => string.IsNullOrWhiteSpace(r?.Id));
            Normalize(parsed, DataDir);
            Migrate(parsed);
            var invalid = Validate(parsed);
            if (invalid is not null)
            {
                _lastWriteUtc = writeUtc;
                LoadError = $"subscribers.json was not loaded: {invalid}";
                return (false, LoadError);
            }

            ResolveDriveUrls(parsed);
            _data = parsed;
            _lastWriteUtc = writeUtc;
            LoadError = null;
            Revision++;
            if (upgrade && !_readOnly)
            {
                try
                {
                    var backup = Path.Combine(DataDir, "subscribers.before-upgrade.json");
                    if (!File.Exists(backup)) File.Copy(FilePath, backup);
                    WriteFile(parsed);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The upgraded settings are in use; they are saved again on the next change.
                    System.Diagnostics.Debug.WriteLine($"Could not save upgraded subscribers.json: {ex.GetType().Name}");
                }
            }
            return (true, null);
        }
    }

    /// <summary>Applies a change to a copy of the configuration, validates it, saves it and publishes it.</summary>
    public ConfigUpdateResult Update(Action<HubConfig> change, int? expectedRevision = null)
    {
        lock (_sync)
        {
            var candidate = CloneData();
            change(candidate);
            return CommitLocked(candidate, expectedRevision);
        }
    }

    /// <summary>Replaces the whole configuration (Settings window save). Fails with Conflict when it changed since <paramref name="expectedRevision"/>.</summary>
    public ConfigUpdateResult Replace(HubConfig replacement, int? expectedRevision = null)
    {
        lock (_sync)
        {
            return CommitLocked(Clone(replacement), expectedRevision);
        }
    }

    private ConfigUpdateResult CommitLocked(HubConfig candidate, int? expectedRevision)
    {
        if (_readOnly) return new(false, "Configuration is open read-only.");
        if (LoadError is not null && File.Exists(FilePath))
            return new(false, $"Fix subscribers.json first. {LoadError}");
        if (expectedRevision.HasValue && expectedRevision.Value != Revision)
            return new(false, "Settings were changed elsewhere since this window opened.", Conflict: true);

        Normalize(candidate, DataDir);
        GroupRouting.CarryRecipientChanges(_data, candidate);
        candidate.Version = HubConfig.CurrentVersion;
        var invalid = Validate(candidate);
        if (invalid is not null) return new(false, invalid);
        ResolveDriveUrls(candidate);

        try
        {
            WriteFile(candidate);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(false, $"Could not save subscribers.json: {ex.Message}");
        }

        _data = candidate;
        Revision++;
        return ConfigUpdateResult.Success;
    }

    private void WriteFile(HubConfig cfg)
    {
        StateFiles.WriteAtomic(FilePath, JsonSerializer.Serialize(cfg, JsonOpts));
        _lastWriteUtc = File.GetLastWriteTimeUtc(FilePath);
    }

    public HubConfig CloneData() => Clone(_data);

    private HubConfig Clone(HubConfig cfg) =>
        JsonSerializer.Deserialize<HubConfig>(JsonSerializer.Serialize(cfg, JsonOpts), JsonOpts) ?? CreateDefault(DataDir);

    public static RecipientConfig CloneRecipient(RecipientConfig r) =>
        JsonSerializer.Deserialize<RecipientConfig>(JsonSerializer.Serialize(r, JsonOpts), JsonOpts)!;

    // ----- Lookups (against the current snapshot) ---------------------------------------------

    public string? GetDriveUrlForFolder(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return null;
        var cfg = _data;
        var norm = NormalizeFolderPath(folderPath, cfg.Settings.FeedbackRoot);
        var live = GoogleDriveResolver.ResolveFolderUrl(norm);
        if (!string.IsNullOrWhiteSpace(live)) return live;
        var match = cfg.Settings.WatchFolders.FirstOrDefault(w =>
            NormalizeFolderPath(w.Path, cfg.Settings.FeedbackRoot).Equals(norm, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(w.DriveUrl));
        return match?.DriveUrl;
    }

    public RecipientConfig? GetRecipient(string name) =>
        _data.Recipients.FirstOrDefault(r => string.Equals(r.Name, (name ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Maps an author string to a recipient by exact (case-insensitive) match on the name or a display name.
    /// Returns null when nothing matches or when two different recipients share the alias.
    /// </summary>
    public string? MatchAuthorToRecipient(string? authorText)
    {
        if (string.IsNullOrWhiteSpace(authorText)) return null;
        var norm = authorText.Trim().Trim('*').Trim();
        var recipients = _data.Recipients;

        string? Exact(string candidate)
        {
            var matches = recipients
                .Where(r => r.DisplayNames.Prepend(r.Name).Any(n => string.Equals(n?.Trim(), candidate, StringComparison.OrdinalIgnoreCase)))
                .Select(r => r.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        // File names carry the sender as a slug ("from-agent-rpg_..."): compare slugs when nothing matches exactly.
        string? BySlug(string candidate)
        {
            var slug = SafetyChecks.MakeNameSlug(candidate);
            if (slug.Length == 0) return null;
            var matches = recipients
                .Where(r => r.DisplayNames.Prepend(r.Name).Any(n => SafetyChecks.MakeNameSlug(n ?? "") == slug))
                .Select(r => r.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        // "Name (role)" falls back to an exact match on "Name" alone.
        var paren = norm.IndexOf(" (", StringComparison.Ordinal);
        return Exact(norm) ?? (paren > 0 && norm.EndsWith(')') ? Exact(norm[..paren].Trim()) : null) ?? BySlug(norm);
    }
}
