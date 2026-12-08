namespace Asterism.Core;

/// <summary>
/// The one rule for manual sends (command line and local API): write a box file to one recipient.
/// It never touches the folder watcher's state.
/// </summary>
public static class OneOffSender
{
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
