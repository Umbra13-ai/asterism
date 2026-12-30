using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Asterism.Core;

public static class SafetyChecks
{
    public const int MaxChars = 1500;
    public const double RateLimitWindowSeconds = 3600.0;
    public const string Redacted = "[REDACTED]";

    // Where a key may begin: not inside a word, so "task-1-some-topic-words" is not read as an "sk-" key.
    // A key right after an escaped line break (\n) or a URL escape (%3D) in raw text still counts.
    private const string KeyStart = @"(?:(?<![A-Za-z0-9])|(?<=\\[nrt])|(?<=%[0-9A-Fa-f]{2}))";

    private static readonly Regex SecretRegex = new(
        "(" + KeyStart + "(?:" +
        @"arpg_[A-Za-z0-9]{8,}" +
        @"|ghp_[A-Za-z0-9]{10,}" +
        @"|github_pat_[A-Za-z0-9_]{10,}" +
        @"|rnd_[A-Za-z0-9]{10,}" +
        // A real "sk-" key has a digit or a capital somewhere in it; lower-case words joined by hyphens are a name.
        @"|sk-(?=[A-Za-z0-9_\-]*(?-i:[A-Z0-9]))[A-Za-z0-9_\-]{16,})" +
        @"|AKIA[0-9A-Z]{16}" +
        @"|AIza[0-9A-Za-z_\-]{35}" +
        @"|xox[abprs]-[A-Za-z0-9\-]{10,}" +
        @"|-----BEGIN [A-Z ]*PRIVATE KEY-----" +
        @"|eyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}" +
        @"|Bearer\s+[A-Za-z0-9._\-]{16,}" +
        @"|(?:password|passwd|pwd)\s*[:=]\s*\S{6,}" +
        @"|api[_ -]?key\s*[:=]\s*\S{8,}" +
        @"|token\s*[:=]\s*\S{8,})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SlugCleanup = new(@"[^a-z0-9]+", RegexOptions.Compiled);
    private static readonly Regex UnsafeWakeChars = new(@"[^A-Za-z0-9 ._()\-,&+#@\\:]", RegexOptions.Compiled);

    public static string MakeTopicSlug(string? topic)
    {
        var slug = SlugCleanup.Replace((topic ?? "").ToLowerInvariant(), "-").Trim('-');
        if (slug.Length > 40) slug = slug[..40].TrimEnd('-');
        return string.IsNullOrEmpty(slug) ? "alert" : slug;
    }

    public static bool HasSecret(string? text) =>
        !string.IsNullOrEmpty(text) && SecretRegex.IsMatch(text);

    /// <summary>Returns the text unchanged, or "[REDACTED]" when it looks like it holds a secret.</summary>
    public static string Scrub(string? text) =>
        HasSecret(text) ? Redacted : (text ?? "");

    /// <summary>
    /// Reduces untrusted text (file names, paths) to a short, plain form that is safe to place inside
    /// an instruction handed to another program or model: no quotes, brackets, newlines or control characters.
    /// </summary>
    public static string ForWakeMessage(string? text, int maxLength = 160)
    {
        var s = UnsafeWakeChars.Replace((text ?? "").Replace('/', '\\'), "_");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        if (s.Length > maxLength) s = s[..(maxLength - 3)] + "...";
        return s;
    }

    /// <summary>
    /// Like <see cref="ForWakeMessage"/> for a file path, but when the path is too long the middle of the folder part
    /// is shortened, so the file name itself always survives whole.
    /// </summary>
    public static string ForWakePath(string? path, int maxLength = 260)
    {
        var s = ForWakeMessage(path, int.MaxValue);
        if (s.Length <= maxLength) return s;
        var cut = s.LastIndexOf('\\');
        var name = cut >= 0 ? s[(cut + 1)..] : s;
        if (name.Length + 8 >= maxLength) return "..." + name[^(maxLength - 3)..];
        var keep = maxLength - name.Length - 4; // room for the folder start plus "...\"
        return s[..keep] + "...\\" + name;
    }

    public static (bool Ok, string Reason) ValidateAlert(string? message, string? topic)
    {
        var msg = (message ?? "").Trim();
        if (string.IsNullOrEmpty(msg))
            return (false, "empty message");
        if (msg.Length > MaxChars)
            return (false, $"message is {msg.Length} characters; keep alerts under {MaxChars} and put anything longer in a file you name");
        if (HasSecret(msg) || HasSecret(topic))
            return (false, "the text looks like it contains a key, token or password; alerts must never carry secrets");
        return (true, "ok");
    }

    /// <summary>Checks every field that ends up in an outgoing alert file.</summary>
    public static (bool Ok, string Reason) ValidateEnvelope(string? sender, string? subject, string? message, string? topic)
    {
        var (ok, reason) = ValidateAlert(message, topic);
        if (!ok) return (ok, reason);
        if (HasSecret(sender) || HasSecret(subject))
            return (false, "the sender or subject looks like it contains a key, token or password; alerts must never carry secrets");
        if ((subject ?? "").Length > 200)
            return (false, "subject is longer than 200 characters");
        if ((sender ?? "").Length > 80)
            return (false, "sender is longer than 80 characters");
        return (true, "ok");
    }

    /// <summary>A name as it appears in alert file names: lower case, runs of other characters turned into one dash.</summary>
    public static string MakeNameSlug(string? name) => SlugCleanup.Replace((name ?? "").ToLowerInvariant(), "-").Trim('-');

    public static string FormatAlertFilename(string sender, string topic, DateTime? easternTime = null)
    {
        var dt = easternTime ?? TimeHelper.NowEastern();
        var senderSlug = MakeNameSlug(sender ?? "asterism");
        if (string.IsNullOrEmpty(senderSlug)) senderSlug = "asterism";
        var slug = MakeTopicSlug(topic);
        return $"from-{senderSlug}_{dt.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture)}_{slug}.md";
    }

    public static string FormatAlertContent(string sender, string recipient, bool needsReply, string subject, string message)
    {
        var cleanSender = Regex.Replace(sender ?? "Asterism", @"\s+", " ").Trim();
        var cleanSubject = Regex.Replace(subject ?? "Alert", @"\s+", " ").Trim();
        var sb = new StringBuilder();
        sb.Append("From: ").Append(cleanSender).Append('\n');
        sb.Append("To: ").Append(recipient).Append('\n');
        sb.Append("Needs reply: ").Append(needsReply ? "yes" : "no").Append('\n');
        sb.Append("Subject: ").Append(cleanSubject).Append("\n\n");
        sb.Append((message ?? "").Trim()).Append('\n');
        return sb.ToString();
    }
}

public sealed class TopicRateLimiter
{
    private readonly string _logPath;
    private static readonly object FileGate = new();

    private sealed class SentEntry
    {
        public string Key { get; set; } = "";
        public double T { get; set; }
        public string File { get; set; } = "";
    }

    public TopicRateLimiter(string logPath)
    {
        _logPath = logPath;
    }

    private List<SentEntry> Load()
    {
        if (!File.Exists(_logPath)) return [];
        try
        {
            var json = StateFiles.ReadAllText(_logPath);
            return JsonSerializer.Deserialize<List<SentEntry>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // A damaged rate-limit log only weakens the 1-per-hour limit; keep the damaged copy and start over.
            StateFiles.SetAside(_logPath);
            return [];
        }
    }

    private void Save(List<SentEntry> entries)
    {
        var trimmed = entries.Count > 500 ? entries[^500..] : entries;
        StateFiles.WriteAtomic(_logPath, JsonSerializer.Serialize(trimmed, new JsonSerializerOptions { WriteIndented = true }));
    }

    public bool IsLimited(string recipient, string topic, double? nowUnix = null)
    {
        lock (FileGate)
        {
            var now = nowUnix ?? TimeHelper.UnixNow();
            var key = $"{recipient}|{SafetyChecks.MakeTopicSlug(topic)}";
            return Load().Any(e => e.Key == key && (now - e.T) < SafetyChecks.RateLimitWindowSeconds);
        }
    }

    public void Record(string recipient, string topic, string filename, double? nowUnix = null)
    {
        lock (FileGate)
        {
            var now = nowUnix ?? TimeHelper.UnixNow();
            var key = $"{recipient}|{SafetyChecks.MakeTopicSlug(topic)}";
            var entries = Load();
            entries.Add(new SentEntry { Key = key, T = now, File = filename });
            Save(entries);
        }
    }

    public void RenameRecipient(string oldName, string newName)
    {
        lock (FileGate)
        {
            var entries = Load();
            bool changed = false;
            foreach (var e in entries)
            {
                if (e.Key.StartsWith(oldName + "|", StringComparison.Ordinal))
                {
                    e.Key = newName + e.Key[oldName.Length..];
                    changed = true;
                }
            }
            if (changed) Save(entries);
        }
    }
}

/// <summary>Shared helpers for Asterism's small JSON state files.</summary>
public static class StateFiles
{
    private const int ReplaceAttempts = 5;

    /// <summary>
    /// Writes through a uniquely named temporary file, then replaces the target. Windows refuses the replace while
    /// another program (a reader, antivirus, the search indexer, Drive sync) has the target open, so a refused
    /// replace is tried again a few times over about 150 ms before the error is passed on.
    /// </summary>
    public static void WriteAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tmp, path, overwrite: true);
                    break;
                }
                catch (Exception ex) when (attempt < ReplaceAttempts && ex is UnauthorizedAccessException or IOException)
                {
                    Thread.Sleep(15 * attempt);
                }
            }
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    /// <summary>Reads a state file without blocking WriteAtomic from replacing it at the same moment.</summary>
    public static string ReadAllText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>Renames a damaged state file to "name.corrupt-YYYYMMDD-HHMMSS" so it is kept for inspection.</summary>
    public static string? SetAside(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var dest = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Move(path, dest, overwrite: true);
            return dest;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
