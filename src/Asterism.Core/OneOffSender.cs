namespace Asterism.Core;

/// <summary>The result of a manual send to a recipient or a group: one entry per recipient tried.</summary>
public sealed record SendReport(string Target, bool IsGroup, IReadOnlyList<(string Recipient, DeliveryResult Result)> Results)
{
    public bool AllOk => Results.Count > 0 && Results.All(r => r.Result.Ok);
    public bool AnyOk => Results.Any(r => r.Result.Ok);
}

/// <summary>
/// The one rule for manual sends (command line and local API): write a box file to one recipient, or to each active
/// member of a group. It never touches the folder watcher's state.
/// </summary>
public static class OneOffSender
{
    /// <summary>
    /// Sends to a recipient, or, when no recipient has that name, to a group: once to each member that is turned on and
    /// not paused in the group, skipping the sender itself.
    /// </summary>
    public static SendReport SendToTarget(
        ConfigStore config, BoxFilePlugin box, HubLog log, string target, string topic, string message,
        string sender = "Asterism", bool needsReply = false, bool simulate = false, CancellationToken cancel = default)
    {
        var cfg = config.Data;
        var name = (target ?? "").Trim();
        var group = cfg.Recipients.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? null : GroupRouting.Find(cfg, name);
        if (group is null)
            return new SendReport(name, false, [(name, Send(config, box, log, name, topic, message, sender, needsReply, simulate, cancel))]);

        var senderName = config.MatchAuthorToRecipient(sender);
        var members = cfg.Recipients
            .Where(r => r.Enabled && group.IsActiveMember(r.Name))
            .Where(r => senderName is null || !r.Name.Equals(senderName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (members.Count == 0)
        {
            var none = DeliveryResult.Fail($"group {group.Name} has no member to send to (members that are turned off, paused or the sender are skipped)");
            log.Write("ERROR", $"MANUAL box_file -> group {group.Name} | {none.Status}: {none.Detail}", method: "box_file", ok: false);
            return new SendReport(group.Name, true, [(group.Name, none)]);
        }
        var results = members
            .Select(r => (r.Name, Send(config, box, log, r.Name, topic, message, sender, needsReply, simulate, cancel)))
            .ToList();
        return new SendReport(group.Name, true, results);
    }

    /// <param name="simulate">Set only by the automated tests: the box file goes to the simulated-boxes folder.</param>
    public static DeliveryResult Send(
        ConfigStore config,
        BoxFilePlugin box,
        HubLog log,
        string recipientName,
        string topic,
        string message,
        string sender = "Asterism",
        bool needsReply = false,
        bool simulate = false,
        CancellationToken cancel = default)
    {
        var cfg = config.Data; // one snapshot for the whole send
        var settings = cfg.Settings;
        var name = (recipientName ?? "").Trim();
        var recipient = cfg.Recipients.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));

        DeliveryResult result;
        if (config.LoadError is not null && cfg.Recipients.Count == 0)
            result = DeliveryResult.Fail($"settings could not be loaded: {config.LoadError}");
        else if (recipient is null)
            result = DeliveryResult.Fail($"unknown recipient: {SafetyChecks.ForWakeMessage(name, 80)}");
        else if (!recipient.Enabled)
            result = DeliveryResult.Fail($"recipient {recipient.Name} is turned off");
        else if (settings.Paused)
            result = DeliveryResult.Fail("sending is paused");
        else
        {
            var notice = new NoticePayload
            {
                Sender = string.IsNullOrWhiteSpace(sender) ? "Asterism" : sender.Trim(),
                Subject = (topic ?? "").Trim(),
                TopicSlug = SafetyChecks.MakeTopicSlug(topic),
                Body = (message ?? "").Trim(),
                NeedsReply = needsReply,
                SourceFileName = "(manual send)",
                SourceFolder = "(manual)",
                Title = (topic ?? "").Trim(),
                NoticeType = "notice"
            };
            result = box.Deliver(recipient, notice, new DeliveryContext(settings, simulate, cancel));
        }

        log.Write(result.Ok ? "ALERT" : "ERROR",
            $"MANUAL box_file -> {name} | {result.Status}: {result.Detail}",
            recipient: name, method: "box_file", ok: result.Ok);
        return result;
    }
}
