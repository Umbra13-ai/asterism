using System.Text;

namespace Asterism.Core;

/// <summary>
/// The owner's inbox: agents leave questions for the owner in one folder. Each waits out a hold time (so the owner can
/// answer it in the agent's chat first, and the agent can take it back), then shows in the inbox panel. The owner's
/// answer goes back to the agent's inbox as a note Asterism records, so the agent can check that it is the owner's.
/// </summary>
public sealed partial class AsterismEngine
{
    /// <summary>The longest answer the panel sends; an alert note holds at most SafetyChecks.MaxChars.</summary>
    public const int MaxOwnerAnswerChars = 1000;
    private const string OwnerStateFile = "owner-inbox.json";
    private OwnerInboxState _owner = null!;

    /// <summary>Raised (on the poll thread) when items appear, open, or change.</summary>
    public event Action? OwnerInboxChanged;

    private void LoadOwnerInbox()
    {
        _owner = LoadState(OwnerStateFile, new OwnerInboxState(), out bool damaged);
        _owner.Items ??= [];
        _owner.Ignored ??= [];
        _owner.SeededFolder ??= "";
        if (damaged) AddWarning("owner-inbox", "Your inbox's saved list could not be read, so it starts empty. Notes already in the folder are not shown again.");
    }

    private bool SaveOwner() => SaveState(OwnerStateFile, _owner);

    /// <summary>The owner's inbox folder: the one set in Settings, else a folder named for the owner in the agents' home folders.</summary>
    public static string? OwnerInboxFolder(HubConfig cfg)
    {
        var oi = cfg.Settings.OwnerInbox;
        if (oi.Folder.Length > 0) return ConfigStore.NormalizeFolderPath(oi.Folder, cfg.Settings.FeedbackRoot);
        return GuidedSetup.MailboxesParent(cfg) is { } parent ? Path.GetFullPath(Path.Combine(parent, OwnerNotes.OwnerLabel(cfg.Settings))) : null;
    }

    /// <summary>Minutes an agent's questions wait before the panel shows them: its own setting, else the global one.</summary>
    public static int OwnerHoldMinutes(HubConfig cfg, string sender)
    {
        var r = cfg.Recipients.FirstOrDefault(x => x.Name.Equals(sender, StringComparison.OrdinalIgnoreCase));
        return r?.OwnerHoldMinutes ?? cfg.Settings.OwnerInbox.HoldMinutes;
    }

    /// <summary>When the panel shows the item.</summary>
    public static double OwnerShowAt(HubConfig cfg, OwnerItem item) => item.AskedAt + OwnerHoldMinutes(cfg, item.Sender) * 60.0;

    /// <summary>Copies of every item, oldest first.</summary>
    public List<OwnerItem> OwnerItems()
    {
        lock (_sync) return _owner.Items.OrderBy(i => i.AskedAt).Select(i => i.Copy()).ToList();
    }

    /// <summary>Items waiting for the owner: open ones, and answers that didn't arrive.</summary>
    public int OwnerOpenCount()
    {
        lock (_sync) return _owner.Items.Count(i => i.IsOpen || (i.State == OwnerNotes.Answered && !i.Delivered));
    }

    /// <summary>
    /// Looks for new notes in the owner's inbox, takes back items whose note was removed, and opens items whose hold
    /// time is over. Runs on every check, also while alerts are paused.
    /// </summary>
    private void ScanOwnerInbox(HubConfig cfg, double now)
    {
        var oi = cfg.Settings.OwnerInbox;
        if (!oi.Enabled) return;
        var folder = OwnerInboxFolder(cfg);
        if (folder is null)
        {
            if (_onceLogged.Add("owner|nofolder")) Log.Write("WARN", "Your inbox is on, but it has no folder: set the Hub folder or the inbox folder in Settings.");
            return;
        }
        List<FileInfo> files;
        try
        {
            Directory.CreateDirectory(folder);
            files = new DirectoryInfo(folder).EnumerateFiles().Where(f => IsCandidateFile(f.FullName)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if (_onceLogged.Add("owner|list")) Log.Write("WARN", $"Could not open your inbox folder ({ex.GetType().Name}).");
            return;
        }
        _onceLogged.Remove("owner|list");

        bool changed = false;
        var notify = new List<OwnerItem>();
        var present = new HashSet<string>(files.Select(f => f.FullName), StringComparer.OrdinalIgnoreCase);
        lock (_sync)
        {
            if (!_owner.SeededFolder.Equals(folder, StringComparison.OrdinalIgnoreCase))
            {
                // Notes already there when the inbox is turned on (or moved) are old: only new ones become items.
                _owner.SeededFolder = folder;
                _owner.Ignored = files.Select(f => f.FullName).ToList();
                SaveOwner();
                Log.Write("INFO", $"Your inbox is on: {files.Count} note(s) already in its folder are not shown; new ones will be.");
                return;
            }
            var known = new HashSet<string>(_owner.Items.Select(i => i.Path).Concat(_owner.Ignored), StringComparer.OrdinalIgnoreCase);
            foreach (var fi in files.Where(f => !known.Contains(f.FullName)).OrderBy(f => f.LastWriteTimeUtc))
            {
                double age = now - new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds() / 1000.0;
                if (age < Math.Max(0.1, cfg.Settings.StableSeconds)) continue; // still being written; next check
                string text;
                try
                {
                    using var fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                    var buf = new char[OwnerNotes.MaxTextChars + 4000];
                    text = new string(buf, 0, sr.ReadBlock(buf, 0, buf.Length));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue; // locked by the sync client; next check
                }
                var p = OwnerNotes.Parse(text, fi.Name);
                var sender = Config.MatchAuthorToRecipient(p.From) ?? "";
                var item = new OwnerItem
                {
                    Id = NewOwnerId(),
                    Path = fi.FullName,
                    FileName = fi.Name,
                    From = p.From,
                    Sender = sender,
                    Subject = p.Subject,
                    Kind = p.Kind,
                    Choices = p.Choices,
                    Urgent = p.Urgent,
                    ReplyTo = Config.MatchAuthorToRecipient(p.ReplyTo) ?? "",
                    Text = p.Text,
                    SeenAt = now,
                    AskedAt = Math.Min(now, p.AskedAt ?? now)
                };
                _owner.Items.Add(item);
                changed = true;
                Log.Write("INFO", $"Your inbox: {fi.Name} from {(sender.Length > 0 ? sender : "an unknown author")} ({item.Kind}); shown after {OwnerHoldMinutes(cfg, sender)} min.", fi.Name);
            }
            // Checked again on disk: a question posted while this check listed the folder is already there.
            foreach (var item in _owner.Items.Where(i => !i.IsDone && i.Path.Length > 0 && !present.Contains(i.Path) && !File.Exists(i.Path)).ToList())
            {
                item.State = OwnerNotes.Withdrawn;
                item.WithdrawnWhy = "the note was removed from your inbox";
                changed = true;
                Log.Write("INFO", $"Your inbox: {item.FileName} was removed, so it was taken back.", item.FileName);
            }
            foreach (var item in _owner.Items.Where(i => i.State == OwnerNotes.Waiting && now >= OwnerShowAt(cfg, i)))
            {
                item.State = OwnerNotes.Open;
                changed = true;
                if (!item.Notified)
                {
                    item.Notified = true;
                    bool wanted = oi.Notify == "new" || (oi.Notify == "urgent" && item.Urgent);
                    if (wanted && !TimeHelper.InQuietHours(oi.QuietHours, now)) notify.Add(item.Copy());
                }
            }
            // Keep the list from growing for ever: finished items older than 60 days go.
            changed |= _owner.Items.RemoveAll(i => i.IsDone && now - Math.Max(i.AnsweredAt, i.SeenAt) > 60 * 86400) > 0;
            _owner.Ignored.RemoveAll(p => !present.Contains(p));
            if (changed) SaveOwner();
        }
        foreach (var item in notify)
            RaiseNotification("owner", $"{(item.Urgent ? "Urgent question" : OwnerNotes.KindWord(item.Kind))} from {(item.Sender.Length > 0 ? item.Sender : item.From)}: {SafetyChecks.ForWakeMessage(item.Subject, 120)}");
        if (changed) FireOwnerChanged();
    }

    private static string NewOwnerId() => Guid.NewGuid().ToString("N")[..12];

    private void FireOwnerChanged()
    {
        try { OwnerInboxChanged?.Invoke(); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
    }

    /// <summary>
    /// The owner's answer. The item is marked answered and saved before the note is written, so a second press or a
    /// crash never sends it twice or loses it; a note that couldn't be written can be sent again with Redeliver.
    /// </summary>
    public (bool Ok, string Detail) AnswerOwnerItem(string id, string answer)
    {
        answer = (answer ?? "").Trim();
        if (answer.Length == 0) return (false, "Write an answer first.");
        if (answer.Length > MaxOwnerAnswerChars) return (false, $"Keep the answer under {MaxOwnerAnswerChars} characters; put anything longer in a note.");
        if (SafetyChecks.HasSecret(answer)) return (false, "The answer looks like it contains a key, token or password, so it was not sent.");
        var cfg = Config.Data;
        OwnerItem item;
        lock (_sync)
        {
            var found = _owner.Items.FirstOrDefault(i => i.Id == id);
            if (found is null) return (false, "That item is no longer in your inbox.");
            if (!found.IsOpen) return (false, found.State == OwnerNotes.Answered ? "That item is already answered." : $"That item was {found.State}.");
            var target = found.AnswerTarget;
            if (target.Length == 0 || !cfg.Recipients.Any(r => r.Name.Equals(target, StringComparison.OrdinalIgnoreCase)))
                return (false, $"There is no agent named {(found.ReplyTo.Length > 0 ? found.ReplyTo : found.From)} to send the answer to. Dismiss it instead.");
            found.State = OwnerNotes.Answered;
            found.Answer = answer;
            found.AnsweredAt = _clock();
            found.RecordId = NewOwnerId();
            found.AnsweredTo = target;
            found.Delivered = false;
            found.DeliveryDetail = "sending";
            if (!SaveOwner())
            {
                found.State = OwnerNotes.Open;
                found.Answer = "";
                found.RecordId = "";
                return (false, "Your inbox could not be saved, so the answer was not sent. Try again.");
            }
            item = found.Copy();
        }
        Log.Write("INFO", $"Your inbox: answered {item.FileName} for {item.AnsweredTo} (record {item.RecordId}).", item.FileName);
        var result = DeliverOwnerAnswer(cfg, item);
        FireOwnerChanged();
        return result;
    }

    /// <summary>Sends an answer again after its note couldn't be written.</summary>
    public (bool Ok, string Detail) RedeliverOwnerAnswer(string id)
    {
        OwnerItem item;
        lock (_sync)
        {
            var found = _owner.Items.FirstOrDefault(i => i.Id == id);
            if (found is null || found.State != OwnerNotes.Answered) return (false, "That answer is no longer waiting to be sent.");
            if (found.Delivered) return (false, "That answer already arrived.");
            item = found.Copy();
        }
        var result = DeliverOwnerAnswer(Config.Data, item);
        FireOwnerChanged();
        return result;
    }

    private (bool Ok, string Detail) DeliverOwnerAnswer(HubConfig cfg, OwnerItem item)
    {
        var recipient = cfg.Recipients.FirstOrDefault(r => r.Name.Equals(item.AnsweredTo, StringComparison.OrdinalIgnoreCase));
        DeliveryResult res;
        string hash = "";
        if (recipient is null) res = DeliveryResult.Fail($"there is no agent named {item.AnsweredTo} any more");
        else
        {
            var owner = OwnerNotes.OwnerLabel(cfg.Settings);
            var subjectText = "Re: " + item.Subject;
            if (subjectText.Length > 190) subjectText = subjectText[..190];
            var notice = new NoticePayload
            {
                Sender = owner,
                Subject = subjectText,
                TopicSlug = SafetyChecks.MakeTopicSlug(subjectText),
                Body = OwnerNotes.AnswerMessage(item, owner),
                NeedsReply = false,
                SourceFileName = "(owner answer)",
                SourceFolder = "(owner inbox)",
                Title = subjectText,
                NoticeType = "notice",
                BypassRateLimit = true
            };
            // The answer's content id is saved before the note is written, so the folder check that picks it up can confirm it.
            hash = GuardLedger.ContentId(SafetyChecks.FormatAlertContent(notice.Sender, recipient.Name, notice.NeedsReply, notice.Subject, notice.Body));
            lock (_sync)
            {
                if (_owner.Items.FirstOrDefault(i => i.Id == item.Id) is { } live) live.ReplyHash = hash;
                SaveOwner();
            }
            res = BoxPlugin.Deliver(recipient, notice, new DeliveryContext(cfg.Settings, Simulate, _cts.Token));
        }
        bool ok = res.Outcome is DeliveryOutcome.Delivered or DeliveryOutcome.Simulated;
        lock (_sync)
        {
            if (_owner.Items.FirstOrDefault(i => i.Id == item.Id) is { } live)
            {
                live.Delivered = ok;
                live.DeliveryDetail = ok ? $"sent to {item.AnsweredTo}" : res.Detail;
                if (ok) live.ReplyFile = Path.GetFileName(res.WrittenFile);
                SaveOwner();
            }
        }
        Log.Write(ok ? "ALERT" : "ERROR", $"Owner answer -> {item.AnsweredTo} | {res.Status}: {res.Detail}", item.FileName, item.AnsweredTo, "box_file", ok);
        if (!ok) RaiseNotification("warning", $"Your answer to {item.AnsweredTo} was not delivered: {res.Detail}. Open your inbox to send it again.");
        return ok ? (true, $"Sent to {item.AnsweredTo}.") : (false, $"Not delivered: {res.Detail}. It stays in your inbox with Redeliver.");
    }

    /// <summary>Closes an item without an answer (for information, or a question that no longer matters).</summary>
    public (bool Ok, string Detail) DismissOwnerItem(string id)
    {
        lock (_sync)
        {
            var found = _owner.Items.FirstOrDefault(i => i.Id == id);
            if (found is null) return (false, "That item is no longer in your inbox.");
            if (found.State == OwnerNotes.Answered && !found.Delivered)
            {
                // An answer that couldn't be delivered, which the owner chose not to send after all: no longer waiting.
                found.Delivered = true;
                found.DeliveryDetail = "not sent: you dismissed it";
            }
            else if (found.IsDone) return (false, $"That item was already {found.State}.");
            else
            {
                found.State = OwnerNotes.Dismissed;
                found.AnsweredAt = _clock();
            }
            SaveOwner();
        }
        FireOwnerChanged();
        return (true, "Dismissed.");
    }

    // ----- For agents (MCP connector and local API) ------------------------------------------------------------

    /// <summary>
    /// An agent's question, posted with its own key: saved as a note in the owner's inbox and recorded as surely from
    /// that agent. It shows in the panel after the hold time unless the agent takes it back.
    /// </summary>
    public (bool Ok, string Detail, OwnerItem? Item) AskOwner(string agentName, OwnerAsk ask)
    {
        var cfg = Config.Data;
        if (!cfg.Settings.OwnerInbox.Enabled) return (false, "The owner's inbox is turned off in Asterism. Ask in your chat instead.", null);
        var folder = OwnerInboxFolder(cfg);
        if (folder is null) return (false, "The owner's inbox has no folder yet.", null);
        var subject = (ask.Subject ?? "").Trim();
        var text = (ask.Text ?? "").Trim();
        if (subject.Length == 0 || text.Length == 0) return (false, "Give a subject and the text of the question.", null);
        if (subject.Length > 150) return (false, "Keep the subject under 150 characters.", null);
        if (text.Length > OwnerNotes.MaxTextChars) return (false, $"Keep the text under {OwnerNotes.MaxTextChars} characters.", null);
        if (SafetyChecks.HasSecret(subject) || SafetyChecks.HasSecret(text)) return (false, "The question looks like it contains a key, token or password, so it was not posted.", null);
        var replyTo = "";
        if (!string.IsNullOrWhiteSpace(ask.ReplyTo))
        {
            replyTo = Config.MatchAuthorToRecipient(ask.ReplyTo) ?? "";
            if (replyTo.Length == 0) return (false, $"There is no agent named {SafetyChecks.ForWakeMessage(ask.ReplyTo, 60)} to send the answer to.", null);
        }
        var choices = ask.Choices.Select(c => (c ?? "").Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
        var now = _clock();
        var item = new OwnerItem
        {
            Id = NewOwnerId(),
            From = agentName,
            Sender = agentName,
            Verified = true,
            Subject = subject,
            Kind = OwnerNotes.CleanKind(ask.Kind),
            Choices = choices,
            Urgent = ask.Urgent,
            ReplyTo = replyTo,
            Text = text,
            SeenAt = now,
            AskedAt = Math.Min(now, ask.AskedAt ?? now)
        };
        var content = OwnerNotes.AskContent(agentName, item.Id, ask with { Subject = subject, Text = text, Choices = choices, ReplyTo = replyTo });
        string path;
        try
        {
            Directory.CreateDirectory(folder);
            var name = SafetyChecks.FormatAlertFilename(agentName, subject);
            path = Path.Combine(folder, name);
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, Path.GetFileNameWithoutExtension(name) + $"-{i}.md");
            item.Path = path;
            item.FileName = Path.GetFileName(path);
            // Written under a name Asterism ignores, then recorded and renamed together, so the folder check never
            // sees the note without knowing it is this agent's, nor reads it half-written.
            var temp = Path.Combine(folder, "~" + item.FileName + ".tmp");
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            lock (_sync)
            {
                _owner.Items.Add(item);
                if (!SaveOwner()) { _owner.Items.Remove(item); File.Delete(temp); return (false, "The owner's inbox could not be saved; try again.", null); }
                File.Move(temp, path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            lock (_sync) { _owner.Items.Remove(item); SaveOwner(); }
            return (false, $"The note could not be written ({ex.GetType().Name}).", null);
        }
        Log.Write("INFO", $"Your inbox: {agentName} asked \"{SafetyChecks.ForWakeMessage(subject, 80)}\" ({item.Kind}); shown after {OwnerHoldMinutes(cfg, agentName)} min.", item.FileName);
        FireOwnerChanged();
        return (true, "Posted.", item.Copy());
    }

    /// <summary>The agent takes back its own question (it was answered in chat, or no longer matters).</summary>
    public (bool Ok, string Detail) WithdrawOwnerItem(string agentName, string id)
    {
        lock (_sync)
        {
            var found = _owner.Items.FirstOrDefault(i => i.Id == id && i.Sender.Equals(agentName, StringComparison.OrdinalIgnoreCase));
            if (found is null) return (false, "You have no question with that id.");
            if (found.IsDone) return (false, $"That question was already {found.State}.");
            found.State = OwnerNotes.Withdrawn;
            found.WithdrawnWhy = $"{agentName} took it back";
            SaveOwner();
        }
        Log.Write("INFO", $"Your inbox: {agentName} took back question {id}.");
        FireOwnerChanged();
        return (true, "Taken back. The owner won't see it.");
    }

    /// <summary>An agent's own questions, or all of them for the owner and agents with full control.</summary>
    public List<OwnerItem> OwnerItemsFor(ScheduleCaller caller)
    {
        lock (_sync)
            return _owner.Items.Where(i => caller.IsOwner || caller.FullControl || i.Sender.Equals(caller.Agent, StringComparison.OrdinalIgnoreCase))
                .OrderBy(i => i.AskedAt).Select(i => i.Copy()).ToList();
    }

    /// <summary>The answer with this record id, for the agent it went to (or the owner and agents with full control).</summary>
    public OwnerItem? OwnerAnswer(ScheduleCaller caller, string recordId)
    {
        lock (_sync)
        {
            var found = _owner.Items.FirstOrDefault(i => i.RecordId.Length > 0 && i.RecordId.Equals((recordId ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
            if (found is null) return null;
            bool mayRead = caller.IsOwner || caller.FullControl
                || found.AnsweredTo.Equals(caller.Agent, StringComparison.OrdinalIgnoreCase) || found.Sender.Equals(caller.Agent, StringComparison.OrdinalIgnoreCase);
            return mayRead ? found.Copy() : null;
        }
    }

    /// <summary>
    /// What a note says about the owner: the owner's own answer (it carries a record id and matches the note Asterism
    /// wrote, word for word), or a claim of the owner's approval with no record behind it.
    /// </summary>
    private (OwnerItem? Answer, bool UnbackedClaim) CheckOwnerClaims(HubConfig cfg, string text)
    {
        var marker = OwnerNotes.RecordMarker.Match(text ?? "");
        if (marker.Success)
        {
            var id = marker.Groups[1].Value;
            var hash = GuardLedger.ContentId(text ?? "");
            lock (_sync)
            {
                var item = _owner.Items.FirstOrDefault(i => i.RecordId.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (item is not null && item.ReplyHash == hash) return (item.Copy(), false);
            }
            return (null, true); // a record line that doesn't match one Asterism wrote
        }
        return (null, OwnerNotes.ClaimsApproval(text ?? "", cfg.Settings.OwnerName));
    }
}
