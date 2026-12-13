using System.ComponentModel;
using System.Runtime.CompilerServices;
using Asterism.Core;

namespace Asterism;

/// <summary>A small coloured label. Kind: session, email, fail or none.</summary>
public sealed record PillVm(string Text, string Kind, string Tooltip = "");

/// <summary>One row of the dashboard recipient list.</summary>
public sealed class AgentRowVm
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Provider { get; init; } = "";
    public bool Enabled { get; init; }
    public List<PillVm> Methods { get; init; } = [];
    public string LastTime { get; init; } = "";
    public string LastAgo { get; init; } = "";
    public string PrimaryFolder { get; init; } = "—";
    public bool NeedsAttention { get; init; }
    public string AttentionReason { get; init; } = "";
    public int PendingCount { get; init; }
    public bool HasPending => PendingCount > 0;
    public string PendingText => $"{PendingCount} QUEUED";
    public string SwitchTooltip => Enabled ? "Disable monitoring & alerts" : "Enable monitoring & alerts";
    public string RowTooltip => NeedsAttention ? $"Needs attention: {AttentionReason}" : "";

    /// <summary>Everything shown, so the list is rebuilt only when something visible changed.</summary>
    public string Signature => string.Join("|", Id, Name, Provider, Enabled, string.Join(",", Methods.Select(m => m.Text + m.Kind)),
        LastTime, LastAgo, PrimaryFolder, NeedsAttention, AttentionReason, PendingCount);
}

/// <summary>One recipient's result inside an activity record.</summary>
public sealed record ActivityRecipientVm(string Name, string Outcome, string StatusKind, string Detail)
{
    /// <summary>The alert this outcome belongs to, for Resend.</summary>
    public string AlertId { get; init; } = "";
    /// <summary>False for an alert the secret check blocked: it can never be resent.</summary>
    public bool CanResend { get; init; } = true;
}

/// <summary>One alert in the activity list (and the dashboard's recent feed).</summary>
public sealed class ActivityRowVm : INotifyPropertyChanged
{
    public string Id { get; init; } = "";
    public string Time { get; init; } = "";
    public string Ago { get; init; } = "";
    public string File { get; init; } = "";
    public string FolderPath { get; init; } = "";
    public string DriveUrl { get; init; } = "";
    public string Detail { get; init; } = "";
    public string RecipientsText { get; init; } = "";
    public string StatusText { get; init; } = "";
    /// <summary>ok, danger, muted (simulated, tests only) or paused (skipped).</summary>
    public string StatusKind { get; init; } = "ok";
    public string ShortStatus { get; init; } = "";
    public bool Failed { get; init; }
    public bool UsedSession { get; init; }
    public bool UsedEmail { get; init; }
    public bool UsedMcp { get; init; }
    /// <summary>Held by a limit or skipped (shown under the Held filter).</summary>
    public bool Held { get; init; }
    /// <summary>A scheduled wake, not a note in a folder.</summary>
    public bool Scheduled { get; init; }
    /// <summary>The note's own title, when it has one.</summary>
    public string Title { get; init; } = "";
    /// <summary>Line one of a row: the note's title, else its file name.</summary>
    public string Heading => Title.Length > 0 ? Title : File;
    /// <summary>Line two: what went wrong for a row that needs a look, else where the note is.</summary>
    public string SubLine
    {
        get
        {
            if (StatusText is not ("DELIVERED" or "SIMULATED")) return Detail;
            var folder = System.IO.Path.GetFileName(FolderPath.TrimEnd('\\', '/'));
            var file = Title.Length > 0 ? File : "";
            return string.Join(" · ", new[] { folder, file }.Where(x => x.Length > 0));
        }
    }
    public string Note { get; init; } = "";
    public List<ActivityRecipientVm> Recipients { get; init; } = [];
    public bool HasFolder => FolderPath.Length > 0;
    public bool HasDriveUrl => DriveUrl.Length > 0;
    public bool HasNote => Note.Length > 0;
    public string TimeAndAgo => $"{Time} · {Ago}";

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set { if (_isExpanded != value) { _isExpanded = value; OnChanged(); } }
    }

    public string Signature => $"{Id}|{Ago}";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One folder line in the recipient editor or the settings page.</summary>
public sealed class FolderVm
{
    public string Path { get; init; } = "";
    /// <summary>The folder's own name (its last part), shown in bold above the full path.</summary>
    public string Name
    {
        get
        {
            var trimmed = Path.TrimEnd('\\', '/');
            var name = System.IO.Path.GetFileName(trimmed);
            return name.Length > 0 ? name : Path;
        }
    }
    public string DriveUrl { get; init; } = "";
    public bool IsChecked { get; set; }
    public bool IsPrimary { get; init; }
    public bool IsFirst { get; init; }
    public bool IsLast { get; init; }
    public int Index { get; init; }
    public bool HasDriveUrl => DriveUrl.Length > 0;
    public bool NoDriveUrl => DriveUrl.Length == 0;
    /// <summary>"via Group" when a group sends this folder's alerts to the recipient, "" otherwise.</summary>
    public string Via { get; init; } = "";
    public bool HasVia => Via.Length > 0;
    /// <summary>The recipient follows the folder itself, so its tick can be changed here (a group-only folder changes on the Groups page).</summary>
    public bool CanToggle { get; init; } = true;
    public string Tooltip { get; init; } = "";
    /// <summary>The folder's role label ("Discussion"…), shown on the Settings folder list.</summary>
    public string RoleLabel { get; init; } = "";
    public string RoleTooltip { get; init; } = "";
}

/// <summary>One session in the session picker drawer.</summary>
public sealed class SessionVm
{
    public required DiscoveredSession Session { get; init; }
    public string Name => Session.Name;
    public string Id => Session.Id;
    public bool IsRunning => Session.IsRunning;
    public string Status => Session.IsRunning ? Session.Status : $"{Session.Status} · {Session.LastActiveDisplay}";
    public string Folder => Session.Folder;
    public bool HasFolder => !string.IsNullOrWhiteSpace(Session.Folder);
}

/// <summary>Turns engine snapshots into rows for the views.</summary>
public static class Rows
{
    public static string Ago(double now, double t)
    {
        var age = Math.Max(0, now - t);
        return age < 60 ? "just now" : $"{TimeHelper.FormatDuration(age)} ago";
    }

    public static AgentRowVm Agent(AgentStatusRow a, RecipientConfig? cfg, double now)
    {
        var pills = a.Methods.Select(m => m.Failed
                ? new PillVm($"{m.Label} (FAIL)", "fail", $"Last {m.Label.ToLowerInvariant()} delivery: {m.Outcome}. {m.Detail}")
                : new PillVm(m.Label, m.Key == "session_wake" ? "session" : "email"))
            .ToList();
        if (pills.Count == 0) pills.Add(new PillVm("None", "none", "No delivery method is turned on."));
        return new AgentRowVm
        {
            Id = cfg?.Id ?? a.Name,
            Name = a.Name,
            Provider = a.Provider,
            Enabled = a.Enabled,
            Methods = pills,
            LastTime = a.LastAlertTime.HasValue ? TimeHelper.FormatShortTime(a.LastAlertTime.Value) : "No alerts yet",
            LastAgo = a.LastAlertTime.HasValue ? Ago(now, a.LastAlertTime.Value) : "—",
            PrimaryFolder = string.IsNullOrWhiteSpace(a.PrimaryAlertPath) || a.PrimaryAlertPath == "-" ? "—" : a.PrimaryAlertPath,
            NeedsAttention = a.NeedsAttention,
            AttentionReason = a.AttentionReason,
            PendingCount = a.PendingCount
        };
    }

    public static string OutcomeWord(RecipientAlertOutcome o) =>
        string.IsNullOrEmpty(o.Outcome) ? (o.Ok ? "delivered" : "failed") : o.Outcome.Replace('_', ' ');

    private static string OutcomeKind(RecipientAlertOutcome o) => !o.Ok ? "danger" : o.Outcome switch
    {
        "simulated" => "muted",
        "skipped" or "held" => "paused",
        _ => "ok"
    };

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public static ActivityRowVm Activity(RecentAlertRecord r, double now)
    {
        var outcomes = r.Recipients.ToList();
        string status, kind, shortStatus;
        if (r.Blocked) { status = "BLOCKED"; kind = "danger"; shortStatus = "BLOCKED"; }
        else if (r.AnyFailed) { status = "FAILED"; kind = "danger"; shortStatus = "FAILED"; }
        else if (outcomes.Count > 0 && outcomes.All(o => o.Value.Outcome == "simulated")) { status = "SIMULATED"; kind = "muted"; shortStatus = "SIMULATED"; }
        else if (outcomes.Count > 0 && outcomes.All(o => o.Value.Outcome == "skipped")) { status = "SKIPPED"; kind = "paused"; shortStatus = "SKIPPED"; }
        else if (outcomes.Any(o => o.Value.Outcome == "held")) { status = "HELD"; kind = "paused"; shortStatus = "HELD"; }
        else { status = "DELIVERED"; kind = "ok"; shortStatus = "DELIVERED"; }

        string detail;
        if (r.Blocked)
            detail = $"Not sent: {(r.Note.Length > 0 ? r.Note : "stopped by the secret check")}";
        else if (outcomes.Count == 0)
            detail = r.Note.Length > 0 ? r.Note : "No agents.";
        else
            detail = string.Join(" · ", outcomes.Select(o => $"{o.Key}: {OutcomeWord(o.Value)}"))
                     + (r.Note.Length > 0 ? $"  ({r.Note})" : "");

        var methods = outcomes.SelectMany(o => o.Value.Methods).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new ActivityRowVm
        {
            Id = r.Id,
            Time = TimeHelper.FormatShortTime(r.Time),
            Ago = Ago(now, r.Time),
            File = r.File,
            FolderPath = r.FolderPath.Length > 0 ? r.FolderPath : r.Folder,
            DriveUrl = r.DriveUrl,
            Detail = detail,
            RecipientsText = outcomes.Count == 0 ? "—" : string.Join(", ", outcomes.Select(o => o.Key)),
            StatusText = status,
            StatusKind = kind,
            ShortStatus = shortStatus,
            Failed = r.Blocked || r.AnyFailed,
            UsedSession = methods.Contains("session_wake"),
            UsedEmail = methods.Contains("email") || methods.Contains("backup_email"),
            UsedMcp = methods.Contains("mcp_task"),
            Held = status is "HELD" or "SKIPPED",
            Scheduled = r.NoticeType == "scheduled",
            Title = r.Title,
            Note = r.NoticeType == "scheduled" && r.Body.Length > 0 ? $"{Capitalize(r.Note)}. Exact text sent: {r.Body}" : r.Note,
            Recipients = outcomes.Select(o => new ActivityRecipientVm(o.Key, OutcomeWord(o.Value).ToUpperInvariant(), OutcomeKind(o.Value), o.Value.Detail) { AlertId = r.Id, CanResend = !r.Blocked }).ToList()
        };
    }
}
