using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Asterism.Core;

/// <summary>
/// One note an agent left in the owner's inbox: a question, a request for approval, or information. It waits out the
/// hold time (so the owner can answer it in the agent's chat first), then shows in the inbox panel until answered.
/// </summary>
public sealed class OwnerItem
{
    public string Id { get; set; } = "";
    /// <summary>The note's full path in the owner's inbox.</summary>
    public string Path { get; set; } = "";
    public string FileName { get; set; } = "";
    /// <summary>The From line as written.</summary>
    public string From { get; set; } = "";
    /// <summary>The agent the From line names, or "" when it names none.</summary>
    public string Sender { get; set; } = "";
    /// <summary>Posted through the MCP connector or local API with the sender's own key, so the sender is known for sure.</summary>
    public bool Verified { get; set; }
    public string Subject { get; set; } = "";
    /// <summary>question, approval or information.</summary>
    public string Kind { get; set; } = OwnerNotes.Question;
    public List<string> Choices { get; set; } = [];
    public bool Urgent { get; set; }
    /// <summary>The agent who gets the answer, when not the sender.</summary>
    public string ReplyTo { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>When Asterism first saw the note.</summary>
    public double SeenAt { get; set; }
    /// <summary>When the agent asked in its chat (never later than SeenAt); the hold time counts from here.</summary>
    public double AskedAt { get; set; }
    /// <summary>waiting, open, answered, dismissed or withdrawn.</summary>
    public string State { get; set; } = OwnerNotes.Waiting;
    public string Answer { get; set; } = "";
    public double AnsweredAt { get; set; }
    /// <summary>The id an agent checks the answer by (check_owner_answer).</summary>
    public string RecordId { get; set; } = "";
    /// <summary>The content id of the answer note Asterism wrote, so a copy with changed words doesn't pass as the owner's.</summary>
    public string ReplyHash { get; set; } = "";
    public string ReplyFile { get; set; } = "";
    /// <summary>The agent the answer went to.</summary>
    public string AnsweredTo { get; set; } = "";
    public bool Delivered { get; set; }
    public string DeliveryDetail { get; set; } = "";
    public string WithdrawnWhy { get; set; } = "";
    /// <summary>The notification for this item was considered (it is shown at most once).</summary>
    public bool Notified { get; set; }

    /// <summary>Who gets the answer: the Reply to agent, else the sender.</summary>
    public string AnswerTarget => ReplyTo.Length > 0 ? ReplyTo : Sender;
    public bool IsOpen => State == OwnerNotes.Open;
    public bool IsDone => State is OwnerNotes.Answered or OwnerNotes.Dismissed or OwnerNotes.Withdrawn;

    public OwnerItem Copy()
    {
        var c = (OwnerItem)MemberwiseClone();
        c.Choices = [.. Choices];
        return c;
    }
}

/// <summary>What Asterism keeps about the owner's inbox between runs.</summary>
public sealed class OwnerInboxState
{
    /// <summary>The folder whose existing notes were recorded as old, so turning the inbox on doesn't flood the panel.</summary>
    public string SeededFolder { get; set; } = "";
    public List<string> Ignored { get; set; } = [];
    public List<OwnerItem> Items { get; set; } = [];
}

/// <summary>A question an agent asks through the connector or the local API.</summary>
public sealed record OwnerAsk(string Subject, string Text, string Kind, IReadOnlyList<string> Choices, bool Urgent, string ReplyTo, double? AskedAt);

/// <summary>Reading owner-inbox notes, and the checks on notes that mention the owner's approval.</summary>
public static class OwnerNotes
{
    public const string Question = "question", Approval = "approval", Information = "information";
    public const string Waiting = "waiting", Open = "open", Answered = "answered", Dismissed = "dismissed", Withdrawn = "withdrawn";
    public const int MaxTextChars = 20_000;

    private static readonly Regex HeaderLine = new(@"^(?:\*\*)?([A-Za-z][A-Za-z _-]{0,20}?)(?:\*\*)?\s*:\s*(.*)$", RegexOptions.Compiled);
    private static readonly Regex ListLine = new(@"^\s*(?:[-*+]|\d{1,2}[.)])\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex Heading = new(@"^#{1,6}\s+(.+)$", RegexOptions.Compiled);
    /// <summary>The line Asterism puts in every answer it sends for the owner.</summary>
    public static readonly Regex RecordMarker = new(@"Owner answer record:\s*([a-f0-9]{12})\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ApprovalWords = new(
        @"\b(approv\w*|agreed|agrees|okayed|okay'd|ok'd|signed off|sign-off|go-ahead|go ahead|green[- ]?li(?:t|ght)|authori[sz]ed|said yes|says yes|decided)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Dictionary<string, string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["from"] = "from", ["to"] = "to", ["subject"] = "subject", ["kind"] = "kind", ["type"] = "kind",
        ["choices"] = "choices", ["options"] = "choices", ["urgent"] = "urgent",
        ["reply to"] = "reply_to", ["reply_to"] = "reply_to", ["reply-to"] = "reply_to",
        ["asked"] = "asked", ["asked at"] = "asked", ["asked_at"] = "asked", ["asked in chat"] = "asked",
        ["needs reply"] = "other", ["needs_reply"] = "other", ["date"] = "other", ["status"] = "other",
        ["re"] = "other", ["asterism id"] = "other"
    };

    /// <summary>The note's header and text. Every header line is optional: a note without one is a question with a free answer.</summary>
    public sealed record Parsed(string From, string Subject, string Kind, List<string> Choices, bool Urgent, string ReplyTo, double? AskedAt, string Text);

    public static Parsed Parse(string text, string fileName)
    {
        var lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        string from = "", subject = "", kind = "", replyTo = "", asked = "";
        bool urgent = false;
        var choices = new List<string>();
        int i = 0;
        bool inChoices = false;
        for (; i < lines.Length; i++)
        {
            var s = lines[i].Trim();
            if (s.Length == 0) { inChoices = false; continue; }
            if (inChoices && ListLine.Match(s) is { Success: true } li) { AddChoice(choices, li.Groups[1].Value); continue; }
            inChoices = false;
            var m = HeaderLine.Match(s);
            if (!m.Success || !Keys.TryGetValue(m.Groups[1].Value.Trim(), out var key)) break;
            var value = m.Groups[2].Value.Trim().Trim('*').Trim();
            switch (key)
            {
                case "from": from = value; break;
                case "subject": subject = value; break;
                case "kind": kind = value; break;
                case "reply_to": replyTo = value; break;
                case "asked": asked = value; break;
                case "urgent": urgent = value.ToLowerInvariant() is "yes" or "true" or "high" or "urgent" or "1"; break;
                case "choices":
                    if (value.Length == 0) inChoices = true;
                    else foreach (var c in value.Split(['|', ';', '/'], StringSplitOptions.RemoveEmptyEntries)) AddChoice(choices, c);
                    break;
            }
        }
        var body = string.Join("\n", lines.Skip(i)).Trim();
        if (subject.Length == 0)
        {
            var first = body.Split('\n', 2)[0].Trim();
            if (Heading.Match(first) is { Success: true } h)
            {
                subject = h.Groups[1].Value.Trim();
                body = body.Length > first.Length ? body[first.Length..].Trim() : "";
            }
        }
        if (subject.Length == 0) subject = System.IO.Path.GetFileNameWithoutExtension(fileName);
        if (from.Length == 0) from = FeedbackParser.AuthorFromFileName(fileName);
        if (body.Length > MaxTextChars) body = body[..MaxTextChars] + "\n\n(cut short; open the note to read the rest)";
        return new Parsed(from, subject, CleanKind(kind, choices.Count > 0), choices, urgent, replyTo, ParseTime(asked), body);
    }

    private static void AddChoice(List<string> choices, string choice)
    {
        var c = choice.Trim();
        if (c.Length > 0 && choices.Count < 12 && !choices.Contains(c, StringComparer.OrdinalIgnoreCase)) choices.Add(c.Length > 200 ? c[..200] : c);
    }

    public static string CleanKind(string? kind, bool hasChoices = false)
    {
        var k = (kind ?? "").Trim().ToLowerInvariant();
        if (k.StartsWith("approv")) return Approval;
        if (k.StartsWith("info") || k is "fyi" or "notice" or "update") return Information;
        return Question;
    }

    /// <summary>"yyyy-MM-dd HH:mm" (Eastern), an ISO time with an offset, or Unix seconds.</summary>
    public static double? ParseTime(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var unix) && unix > 1_000_000_000) return unix;
        string[] formats = ["yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm", "yyyy-MM-dd h:mm tt", "yyyy-MM-dd h:mmtt", "yyyy-MM-dd HH:mm:ss"];
        if (DateTime.TryParseExact(t.Replace(" ET", "").Replace(" EST", "").Replace(" EDT", ""), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return TimeHelper.EasternToUnix(local);
        if (t.Contains('T') && DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            return dto.ToUnixTimeMilliseconds() / 1000.0;
        return null;
    }

    /// <summary>
    /// Whether a note says the owner approved or agreed to something: a line naming the owner (or "the owner") together
    /// with a word such as approved, agreed or signed off.
    /// </summary>
    public static bool ClaimsApproval(string text, string ownerName)
    {
        var names = new List<string> { "owner" };
        if (!string.IsNullOrWhiteSpace(ownerName)) names.Add(ownerName.Trim());
        var namePattern = new Regex(@"\b(" + string.Join("|", names.Select(Regex.Escape)) + @")('s)?\b", RegexOptions.IgnoreCase);
        foreach (var line in (text ?? "").Split('\n'))
            if (namePattern.IsMatch(line) && ApprovalWords.IsMatch(line)) return true;
        return false;
    }

    public static string KindWord(string kind) => kind switch { Approval => "Approval needed", Information => "For your information", _ => "Question" };

    /// <summary>The name answers are sent under: the owner's name from Settings, or Owner.</summary>
    public static string OwnerLabel(HubSettings s) => string.IsNullOrWhiteSpace(s.OwnerName) ? "Owner" : s.OwnerName.Trim();

    /// <summary>The note Asterism writes into the agent's inbox with the owner's answer.</summary>
    public static string AnswerMessage(OwnerItem item, string ownerLabel)
    {
        var sb = new StringBuilder();
        var what = item.Kind == Approval ? "request for approval" : item.Kind == Information ? "note" : "question";
        sb.Append($"{ownerLabel} answered your {what} \"{item.Subject}\":\n\n");
        sb.Append(item.Answer.Trim()).Append("\n\n");
        sb.Append($"Your note: {item.FileName} (in {ownerLabel}'s inbox)\n");
        sb.Append($"Owner answer record: {item.RecordId}\n");
        sb.Append($"Asterism sent this from {ownerLabel}'s inbox panel. To confirm it, call the MCP tool check_owner_answer or GET /api/owner/answers/{item.RecordId}.");
        return sb.ToString();
    }

    /// <summary>The note file an agent's question is saved as in the owner's inbox.</summary>
    public static string AskContent(string agent, string itemId, OwnerAsk ask)
    {
        var sb = new StringBuilder();
        sb.Append($"From: {agent}\n");
        sb.Append($"Subject: {Line(ask.Subject)}\n");
        sb.Append($"Kind: {CleanKind(ask.Kind)}\n");
        if (ask.Urgent) sb.Append("Urgent: yes\n");
        if (ask.ReplyTo.Length > 0) sb.Append($"Reply to: {Line(ask.ReplyTo)}\n");
        if (ask.AskedAt is { } at) sb.Append($"Asked in chat: {TimeHelper.FromUnixSecondsEastern(at).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}\n");
        sb.Append($"Asterism id: {itemId}\n");
        if (ask.Choices.Count > 0)
        {
            sb.Append("Choices:\n");
            foreach (var c in ask.Choices) sb.Append($"- {Line(c)}\n");
        }
        sb.Append('\n').Append(ask.Text.Trim()).Append('\n');
        return sb.ToString();
    }

    private static string Line(string s) => Regex.Replace(s ?? "", @"\s+", " ").Trim();
}
