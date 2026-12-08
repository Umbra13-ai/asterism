using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Asterism.Core;

/// <summary>
/// The one writer for Asterism's logs (asterism.log, events.jsonl and the per-recipient wake logs).
/// Every line is checked for secrets, files roll over at <see cref="MaxBytes"/>, and appends tolerate the
/// desktop app and the command-line sender writing at the same time.
/// </summary>
public sealed class HubLog
{
    public const long MaxBytes = 5 * 1024 * 1024;
    public const int KeepFiles = 3;
    public const string LogFileName = "asterism.log";

    private static readonly object FileGate = new();
    private readonly string _dataDir;

    public HubLog(string dataDir)
    {
        _dataDir = dataDir;
    }

    public void Write(string level, string message, string? file = null, string? recipient = null, string? method = null, bool? ok = null)
    {
        var now = TimeHelper.UnixNow();
        var ts = TimeHelper.FormatDateTime(now);
        var safeMsg = SafetyChecks.Scrub(message);
        var safeFile = file is null ? null : SafetyChecks.Scrub(file);
        var ev = new { time = now, time_et = ts, level, message = safeMsg, file = safeFile, recipient, method, ok };
        AppendRotating(Path.Combine(_dataDir, "events.jsonl"), JsonSerializer.Serialize(ev) + "\n");
        AppendRotating(Path.Combine(_dataDir, LogFileName), $"[{ts}] {level}: {safeMsg}\n");
    }

    /// <summary>Appends text (already scrubbed by the caller) to a log file, rolling it over when it is too large.</summary>
    public static void AppendRotating(string path, string text)
    {
        lock (FileGate)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    var dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    RotateIfLarge(path);
                    using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    var bytes = Encoding.UTF8.GetBytes(text);
                    fs.Write(bytes, 0, bytes.Length);
                    return;
                }
                catch (IOException) when (attempt < 3)
                {
                    Thread.Sleep(25 * (attempt + 1));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Logging must never stop alert delivery; report the failure where a developer can see it.
                    Debug.WriteLine($"Asterism could not write {Path.GetFileName(path)}: {ex.GetType().Name}");
                    return;
                }
            }
        }
    }

    /// <summary>
    /// Deletes the log files: asterism.log, events.jsonl and the per-session wake logs, with their rolled-over copies.
    /// State that decides what gets sent (handled files, queue, rate limits) is not a log and is never touched here.
    /// Returns how many files were removed and any that could not be.
    /// </summary>
    public static (int Removed, List<string> Failed) ClearFiles(string dataDir)
    {
        lock (FileGate)
        {
            var files = new List<string>();
            foreach (var name in new[] { LogFileName, "events.jsonl" })
                for (int i = 0; i <= KeepFiles; i++) files.Add(Path.Combine(dataDir, i == 0 ? name : $"{name}.{i}"));
            var wakeDir = Path.Combine(dataDir, "claude-wakes");
            if (Directory.Exists(wakeDir)) files.AddRange(Directory.GetFiles(wakeDir, "*.log*"));

            int removed = 0;
            var failed = new List<string>();
            foreach (var f in files)
            {
                if (!File.Exists(f)) continue;
                try { File.Delete(f); removed++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(Path.GetFileName(f)); }
            }
            return (removed, failed);
        }
    }

    private static void RotateIfLarge(string path)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists || fi.Length < MaxBytes) return;
        for (int i = KeepFiles; i >= 1; i--)
        {
            var src = i == 1 ? path : $"{path}.{i - 1}";
            var dst = $"{path}.{i}";
            if (File.Exists(src)) File.Move(src, dst, overwrite: true);
        }
    }
}
