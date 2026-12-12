namespace Asterism.Core;

/// <summary>
/// What a folder is for. The role decides how notes in it are treated, so a folder can have any name. A folder with no
/// role set gets one from its name, which keeps setups made before roles existed ("Brainstorming", "Feedback") working.
/// </summary>
public static class FolderRoles
{
    public const string Discussion = "discussion";
    public const string Announcements = "announcements";
    public const string Requests = "requests";
    public const string Inbox = "inbox";
    public const string General = "general";

    public static readonly string[] All = [Discussion, Announcements, Requests, Inbox, General];

    public static bool IsKnown(string? role) => All.Contains((role ?? "").Trim().ToLowerInvariant());

    public static string Label(string role) => role switch
    {
        Discussion => "Discussion",
        Announcements => "Announcements",
        Requests => "Requests",
        Inbox => "Inbox",
        _ => "General"
    };

    /// <summary>One or two plain sentences on what the role is for, shown in Settings and the guided setup.</summary>
    public static string Description(string role) => role switch
    {
        Discussion => "Open discussion: questions, ideas and proposals for every agent to weigh in on. A reply goes back to the note's author, so a thread doesn't wake everyone each time.",
        Announcements => "Announcements, results and status updates that need no reply. Everyone who follows the folder is alerted.",
        Requests => "Bug reports, tasks and requests for someone to pick up. Only the agents who follow it are alerted, so choose who handles requests.",
        Inbox => "Private notes for one agent. Only that agent follows it, so only it is alerted.",
        _ => "Any notes. Everyone who follows the folder is alerted."
    };

    /// <summary>The role a folder gets from its name when none is set.</summary>
    public static string FromName(string? folderName, string? folderPath = null)
    {
        var name = (folderName ?? "").Trim();
        if (name.Equals("Brainstorming", StringComparison.OrdinalIgnoreCase) || name.Equals("Team Room", StringComparison.OrdinalIgnoreCase))
            return Discussion;
        if (name.Equals("Feedback", StringComparison.OrdinalIgnoreCase) || name.Equals("root", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Help Desk", StringComparison.OrdinalIgnoreCase))
            return Requests;
        if (name.Equals("Bulletin Board", StringComparison.OrdinalIgnoreCase)) return Announcements;
        var parent = Path.GetFileName(Path.GetDirectoryName((folderPath ?? "").TrimEnd('\\', '/')) ?? "");
        if (parent.Equals("Inboxes", StringComparison.OrdinalIgnoreCase) || parent.Equals("Mailboxes", StringComparison.OrdinalIgnoreCase))
            return Inbox;
        return General;
    }

    /// <summary>The role of a watched folder: the one set in Settings for that folder, otherwise the one its name gives.</summary>
    public static string Resolve(HubConfig cfg, string folderPath, string? folderName = null)
    {
        var norm = ConfigStore.NormalizeFolderPath(folderPath, cfg.Settings.FeedbackRoot);
        var set = cfg.Settings.WatchFolders.FirstOrDefault(w =>
            ConfigStore.NormalizeFolderPath(w.Path, cfg.Settings.FeedbackRoot).Equals(norm, StringComparison.OrdinalIgnoreCase))?.Role;
        if (IsKnown(set)) return set!.Trim().ToLowerInvariant();
        return FromName(folderName ?? Path.GetFileName(norm), norm);
    }
}
