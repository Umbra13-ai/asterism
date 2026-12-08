using System.Text;
using System.Text.RegularExpressions;

namespace Asterism.Core;

/// <summary>
/// The plain-text report that Help's "Copy diagnostics" puts on the clipboard. It is meant to be pasted
/// to whoever is helping, so every line goes through the secret filter, and e-mail addresses and the
/// user's own folders are replaced.
/// </summary>
public static partial class Diagnostics
{
    public const int LogLines = 20;

    public static string Build(AsterismEngine engine, string versionLine)
    {
        var snap = engine.GetStatusSnapshot();
        var sb = new StringBuilder();
        sb.AppendLine(versionLine);
        sb.AppendLine($"State: {snap.StateWord}{(snap.Paused ? " (sending paused)" : "")}");
        sb.AppendLine($"Watched folders: {engine.Config.Data.Settings.WatchFolders.Count}");
        sb.AppendLine();

        sb.AppendLine("Recipients:");
        var recipients = engine.Config.Data.Recipients;
        if (recipients.Count == 0) sb.AppendLine("  (none)");
        foreach (var r in recipients)
        {
            var row = snap.Agents.FirstOrDefault(a => a.Name.Equals(r.Name, StringComparison.OrdinalIgnoreCase));
            var wake = r.Delivery.SessionWake.Enabled ? "on" : "off";
            var email = r.Delivery.Email.Enabled ? "on" : "off";
            var last = row?.LastAlertDisplay ?? "-";
            var failed = row?.Methods.Where(m => m.Failed).Select(m => $"{m.Label.ToLowerInvariant()} {m.Outcome}").ToList() ?? [];
            var outcome = failed.Count > 0 ? string.Join(", ", failed) : last == "-" ? "none yet" : "ok";
            sb.AppendLine($"  {r.Name} | {r.Provider} | {(r.Enabled ? "on" : "off")} | wake {wake}, email {email} | last: {outcome}, {last}");
            if (row is { NeedsAttention: true }) sb.AppendLine($"    needs attention: {row.AttentionReason}");
        }
        sb.AppendLine();

        sb.AppendLine("Warnings:");
        var warnings = new List<string>();
        if (snap.ConfigError.Length > 0) warnings.Add($"settings file: {snap.ConfigError}");
        if (snap.PollError.Length > 0) warnings.Add($"watched folders: {snap.PollError}");
        warnings.AddRange(snap.Warnings.Select(w => w.Message));
        if (warnings.Count == 0) sb.AppendLine("  (none)");
        foreach (var w in warnings) sb.AppendLine($"  {w}");
        sb.AppendLine();

        sb.AppendLine($"Last {LogLines} log lines:");
        var tail = TailLog(Path.Combine(engine.DataDir, HubLog.LogFileName), LogLines);
        if (tail.Count == 0) sb.AppendLine("  (log is empty)");
        foreach (var line in tail) sb.AppendLine($"  {line}");

        return Clean(sb.ToString());
    }

    /// <summary>Runs each line through the secret filter and replaces e-mail addresses and user folders.</summary>
    public static string Clean(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(line =>
        {
            line = SafetyChecks.Scrub(line);
            line = EmailPattern().Replace(line, "[email]");
            line = UserFolderPattern().Replace(line, @"%USERPROFILE%\");
            return line;
        });
        return string.Join(Environment.NewLine, lines);
    }

    private static List<string> TailLog(string path, int count)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            var queue = new Queue<string>();
            while (reader.ReadLine() is { } line)
            {
                queue.Enqueue(line);
                if (queue.Count > count) queue.Dequeue();
            }
            return [.. queue];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [$"(could not read the log: {ex.GetType().Name})"];
        }
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailPattern();

    // C:\Users\<name>\ (or /), any drive and any case.
    [GeneratedRegex(@"[A-Za-z]:[\\/]Users[\\/][^\\/\s""']+[\\/]?", RegexOptions.IgnoreCase)]
    private static partial Regex UserFolderPattern();
}
