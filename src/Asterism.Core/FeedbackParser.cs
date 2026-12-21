using System.Text;
using System.Text.RegularExpressions;

namespace Asterism.Core;

public sealed class FeedbackNotice
{
    public string FilePath { get; init; } = "";
    public string FolderKey { get; init; } = "root";
    public string FolderLabel { get; init; } = "";
    public string FileName { get; init; } = "";
    public string Title { get; init; } = "";
    public string Author { get; init; } = "";
    public string NoticeType { get; init; } = "report";
    public string Status { get; init; } = "";
    public string Summary { get; init; } = "";
    public bool NeedsReply { get; init; }
    public string TopicSlug { get; init; } = "";
    public string OriginalAuthorHint { get; init; } = "";
    /// <summary>The folder's role (see <see cref="FolderRoles"/>).</summary>
    public string Role { get; init; } = FolderRoles.General;

    public string BuildSubject()
    {
        var prefix = char.ToUpperInvariant(NoticeType[0]) + NoticeType[1..];
        return string.IsNullOrWhiteSpace(Title) ? FileName : $"{prefix}: {Title}";
    }

    /// <param name="approvalNote">Line added to brainstorm and proposal alerts (Settings: approval note); empty for none.</param>
    public string BuildAlertBody(string? approvalNote = null)
    {
        var lines = new List<string>
        {
            $"New {NoticeType} in {FolderLabel}:",
            $"File: {FileName}"
        };
        if (!string.IsNullOrWhiteSpace(Author)) lines.Add($"Author: {Author}");
        if (!string.IsNullOrWhiteSpace(Status)) lines.Add($"Status: {Status}");
        if (!string.IsNullOrWhiteSpace(Summary)) lines.Add($"Summary: {Summary}");
        if (NoticeType is "brainstorm" or "proposal" && !string.IsNullOrWhiteSpace(approvalNote))
        {
            lines.Add("");
            lines.Add(approvalNote.Trim());
        }
        return string.Join("\n", lines).Trim();
    }
}

public static class FeedbackParser
{
    private static readonly Regex DatePrefix = new(@"^(\d{4}-\d{2}-\d{2})\s+(.*)$", RegexOptions.Compiled);
    /// <summary>Asterism's own alert file names, which agents copy: from-&lt;sender&gt;_&lt;yyyy-MM-dd&gt;[_&lt;HHmm&gt;]_&lt;topic&gt;.</summary>
    private static readonly Regex FromPrefix = new(@"^from-([^_]+?)_(?:\d{4}-\d{2}-\d{2}(?:_\d{3,4})?_?)?(.*)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex StatusLine = new(@"^status\s*:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FromLine = new(@"^(?:\*\*)?from(?:\*\*)?\s*:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ReLine = new(@"^re\s*:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex NeedsReplyLine = new(@"^(?:\*\*)?needs[ _-]?reply(?:\*\*)?\s*:\s*(yes|no|true|false)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DateHeader = new(@"^(?:\*\*)?date(?:\*\*)?\s*:", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TagPrefix = new(@"^(?:(?:BRAINSTORM|PROPOSAL|NOTICE|RE:?)\s+|RE-)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex QuotedMdFile = new(@"(\d{4}-\d{2}-\d{2}\s+[^""'\r\n]+\.md)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WordTokens = new(@"[a-z0-9]{4,}", RegexOptions.Compiled);
    /// <summary>A quoted Asterism-style file name, e.g. "from-ada_2026-12-10_0930_build-fails.md".</summary>
    private static readonly Regex QuotedFromFile = new(@"(from-[^\s""'`/\\]+?\.(?:md|txt))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ReplyPrefix = new(@"^re(?:\s*:\s*|[-_\s]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex NonSlug = new(@"[^a-z0-9]+", RegexOptions.Compiled);

    /// <summary>A topic in a form two file names can be compared by: lower case, words joined by single hyphens.</summary>
    private static string TopicKey(string topic) => NonSlug.Replace(topic.ToLowerInvariant(), "-").Trim('-');

    private static readonly HashSet<string> StopWords =
    [
        "brainstorm", "proposal", "comment", "reply", "view", "player", "table", "from", "with", "that", "this"
    ];

    /// <param name="role">The folder's role; null takes it from the folder's name.</param>
    public static FeedbackNotice Parse(string filePath, string folderName, string folderPath, string? role = null)
    {
        string folderKey = string.IsNullOrWhiteSpace(folderName) ? "Feedback" : folderName.Trim();
        role = FolderRoles.IsKnown(role) ? role!.Trim().ToLowerInvariant() : FolderRoles.FromName(folderKey, folderPath);
        // The label is shown in alerts, history and email, so it never contains the local path.
        string folderLabel = folderKey;

        var lines = new List<string>();
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            for (int i = 0; i < 60 && !sr.EndOfStream; i++)
                lines.Add(sr.ReadLine() ?? "");
        }

        var fileName = Path.GetFileName(filePath);
        var stem = Path.GetFileNameWithoutExtension(filePath);
        var (author, title) = SplitAuthorAndTitle(stem);

        string status = "", reLine = "", bodyFrom = "";
        bool? statedNeedsReply = null;
        foreach (var raw in lines.Take(15))
        {
            var s = raw.Trim();
            if (string.IsNullOrEmpty(s)) continue;
            var ms = StatusLine.Match(s);
            if (ms.Success && string.IsNullOrEmpty(status)) { status = ms.Groups[1].Value.Trim(); continue; }
            var mf = FromLine.Match(s);
            if (mf.Success && string.IsNullOrEmpty(bodyFrom)) { bodyFrom = mf.Groups[1].Value.Trim().Trim('*'); continue; }
            var mn = NeedsReplyLine.Match(s);
            if (mn.Success && statedNeedsReply is null) { statedNeedsReply = mn.Groups[1].Value.ToLowerInvariant() is "yes" or "true"; continue; }
            var mr = ReLine.Match(s);
            if (mr.Success && string.IsNullOrEmpty(reLine)) { reLine = mr.Groups[1].Value.Trim(); continue; }
        }

        if (string.IsNullOrEmpty(author) && !string.IsNullOrEmpty(bodyFrom))
            author = bodyFrom;

        var noticeType = ClassifyType(role, stem, title, status, reLine);
        // A "Needs reply:" line in the note decides; without one, the kind of note does.
        var needsReply = statedNeedsReply ?? noticeType is "brainstorm" or "proposal";
        var summary = ExtractSummary(lines);
        var cleanTitle = TagPrefix.Replace(title, "").Trim();
        if (string.IsNullOrEmpty(cleanTitle)) cleanTitle = title;
        var topicSlug = SafetyChecks.MakeTopicSlug(string.IsNullOrEmpty(cleanTitle) ? stem : cleanTitle);

        string origAuthor = "";
        if (noticeType == "reply" && role == FolderRoles.Discussion)
        {
            origAuthor = FindOriginalAuthor(Path.GetDirectoryName(filePath) ?? "", fileName, cleanTitle, reLine, status);
        }

        return new FeedbackNotice
        {
            FilePath = filePath,
            FolderKey = folderKey,
            Role = role,
            FolderLabel = folderLabel,
            FileName = fileName,
            Title = cleanTitle,
            Author = author,
            NoticeType = noticeType,
            Status = status,
            Summary = summary,
            NeedsReply = needsReply,
            TopicSlug = topicSlug,
            OriginalAuthorHint = origAuthor
        };
    }

    /// <summary>The author a note's file name gives (from-ada_..., or "2026-12-10 Ada - topic"), or "".</summary>
    public static string AuthorFromFileName(string fileName) => SplitAuthorAndTitle(Path.GetFileNameWithoutExtension(fileName ?? "")).Author;

    private static (string Author, string Title) SplitAuthorAndTitle(string stem)
    {
        var rest = stem.Trim();
        var from = FromPrefix.Match(rest);
        if (from.Success)
        {
            var topic = from.Groups[2].Value.Trim();
            return (from.Groups[1].Value.Trim(), topic.Length > 0 ? topic : rest);
        }
        var m = DatePrefix.Match(rest);
        if (m.Success) rest = m.Groups[2].Value.Trim();
        var idx = rest.IndexOf(" - ", StringComparison.Ordinal);
        if (idx > 0)
        {
            var left = rest[..idx].Trim();
            var right = rest[(idx + 3)..].Trim();
            var up = left.ToUpperInvariant();
            if (up is "NOTICE" or "BRAINSTORM" or "PROPOSAL" or "RESULT" or "BUILT" or "README")
                return ("", $"{left} - {right}");
            return (left, right);
        }
        return ("", rest);
    }

    private static string ClassifyType(string role, string stem, string title, string status, string reLine)
    {
        var upStem = stem.ToUpperInvariant();
        var upTitle = title.ToUpperInvariant();
        var upStatus = status.ToUpperInvariant();

        // A reply ("RE topic", "RE: topic", or Asterism's own "re-topic" file names) is checked first, so a reply to a
        // brainstorm or proposal is not taken for a new one.
        bool isReply = upTitle.StartsWith("RE ") || upTitle.StartsWith("RE:") || upTitle.StartsWith("RE-") || !string.IsNullOrEmpty(reLine);
        if (!isReply)
        {
            if (upStem.Contains("NOTICE") || upTitle.StartsWith("NOTICE")) return "notice";
            if (upStem.Contains("PROPOSAL") || upStem.Contains("RECOMMENDATION") || upStatus.Contains("(PROPOSAL")) return "proposal";
            if (upStem.Contains("BRAINSTORM") || upStatus.Contains("(BRAINSTORM")) return "brainstorm";
            if (upStem.Contains("BUILT") || upStem.Contains("RESULT")) return "notice";
        }

        if (role == FolderRoles.Discussion)
        {
            if (isReply
                || upStatus.Contains("COMMENT ON") || title.Contains(" - "))
                return "reply";
            return "brainstorm";
        }
        if (role == FolderRoles.Requests)
            return "report";
        return "notice";
    }

    private static string ExtractSummary(List<string> lines)
    {
        string heading = "", paragraph = "";
        foreach (var raw in lines.Take(40))
        {
            var s = raw.Trim();
            if (string.IsNullOrEmpty(s)) continue;
            if (StatusLine.IsMatch(s) || FromLine.IsMatch(s) || ReLine.IsMatch(s) || DateHeader.IsMatch(s)) continue;
            if (s.StartsWith('#'))
            {
                if (string.IsNullOrEmpty(heading)) heading = s.TrimStart('#').Trim();
                continue;
            }
            if (s.StartsWith("---") || s.StartsWith("===") || s.StartsWith('|') || s.StartsWith("```")) continue;
            paragraph = Regex.Replace(s, @"^[-*]\s+", "");
            break;
        }
        var best = !string.IsNullOrEmpty(paragraph) ? paragraph : heading;
        if (!string.IsNullOrEmpty(heading) && !string.IsNullOrEmpty(paragraph)
            && !paragraph.Contains(heading, StringComparison.OrdinalIgnoreCase))
            best = $"{heading} — {paragraph}";
        best = Regex.Replace(best, @"\s+", " ").Trim();
        return best.Length > 220 ? best[..217].TrimEnd() + "..." : best;
    }

    private static string FindOriginalAuthor(string folder, string fileName, string title, string replyHint, string status)
    {
        foreach (var text in new[] { replyHint, status })
        {
            foreach (var rx in new[] { QuotedFromFile, QuotedMdFile })
            {
                var m = rx.Match(text ?? "");
                if (!m.Success) continue;
                var (a, _) = SplitAuthorAndTitle(Path.GetFileNameWithoutExtension(m.Groups[1].Value));
                if (!string.IsNullOrEmpty(a)) return a;
            }
        }

        // The usual case: a reply named "..._re-<topic>.md" next to the note "..._<topic>.md" it answers. The topic
        // must match exactly, whatever the original was called (no "brainstorm" or "proposal" needed).
        var replyTopic = TopicKey(ReplyPrefix.Replace(title ?? "", ""));
        if (replyTopic.Length > 0 && Directory.Exists(folder))
        {
            var authors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var path in Directory.EnumerateFiles(folder))
                {
                    var name = Path.GetFileName(path);
                    if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase)) continue;
                    var ext = Path.GetExtension(name);
                    if (!ext.Equals(".md", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".txt", StringComparison.OrdinalIgnoreCase)) continue;
                    var (a, t) = SplitAuthorAndTitle(Path.GetFileNameWithoutExtension(name));
                    if (string.IsNullOrEmpty(a) || ReplyPrefix.IsMatch(t)) continue; // other replies don't count
                    if (TopicKey(t) == replyTopic) authors.Add(a);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { authors.Clear(); }
            if (authors.Count == 1) return authors.First();
        }

        var needleWords = WordTokens.Matches($"{title} {replyHint} {status}".ToLowerInvariant())
            .Select(x => x.Value)
            .Where(w => !StopWords.Contains(w))
            .ToHashSet();
        if (needleWords.Count == 0 || !Directory.Exists(folder)) return "";

        int bestScore = 0;
        string bestAuthor = "";
        bool tie = false;
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.md").OrderBy(p => p))
            {
                var name = Path.GetFileName(path);
                if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase)) continue;
                var candStem = Path.GetFileNameWithoutExtension(path);
                if (ReplyPrefix.IsMatch(SplitAuthorAndTitle(candStem).Title)) continue; // a reply isn't the original
                var candWords = WordTokens.Matches(candStem.ToLowerInvariant()).Select(x => x.Value).ToHashSet();
                int score = needleWords.Intersect(candWords).Count();
                var (a, _) = SplitAuthorAndTitle(candStem);
                if (string.IsNullOrEmpty(a)) continue;
                if (score > bestScore) { bestScore = score; bestAuthor = a; tie = false; }
                else if (score == bestScore && score > 0 && !a.Equals(bestAuthor, StringComparison.OrdinalIgnoreCase)) tie = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }

        // Only a clear, unique match narrows the audience; anything else is treated as "author unknown".
        return bestScore >= 2 && !tie ? bestAuthor : "";
    }
}
