using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Asterism.Core;

public sealed class DiscoveredSession
{
    public string Platform { get; init; } = "";   // "codex_thread" | "claude_code" | "antigravity"
    public string Name { get; init; } = "";
    public string Id { get; init; } = "";
    public bool IsRunning { get; init; }
    public string Status { get; init; } = "Not running"; // "Running – busy" | "Running – idle" | "Not running"
    public string GroupName => IsRunning ? "Running sessions" : "Past sessions";
    public string Folder { get; init; } = "";
    public DateTime LastActiveUtc { get; init; }
    public string Source { get; init; } = "";

    public bool IsOlderThanDays(int days) =>
        !IsRunning && LastActiveUtc != DateTime.MinValue && (DateTime.UtcNow - LastActiveUtc).TotalDays > days;

    public string LastActiveDisplay
    {
        get
        {
            if (LastActiveUtc == DateTime.MinValue) return "unknown";
            var age = Math.Max(0, (DateTime.UtcNow - LastActiveUtc).TotalSeconds);
            var eastern = TimeHelper.FromUnixSecondsEastern(new DateTimeOffset(LastActiveUtc).ToUnixTimeSeconds());
            return $"{TimeHelper.FormatDuration(age)} ago ({eastern:MMM d, h:mm tt})";
        }
    }
}

public static class SessionDiscovery
{
    /// <param name="pinnedCodexTargets">Recipient name and wake target for recipients whose Codex target is a JSON file holding thread_id;
    /// those threads are shown as "Current (name)".</param>
    public static List<DiscoveredSession> Discover(string sessionKind, int maxResults = 120, IEnumerable<(string Label, string Path)>? pinnedCodexTargets = null)
    {
        return (sessionKind ?? "").Trim().ToLowerInvariant() switch
        {
            "codex_thread" => DiscoverCodex(maxResults, pinnedCodexTargets ?? []),
            "claude_code" => DiscoverClaudeCode(maxResults),
            "antigravity" => DiscoverAntigravity(maxResults),
            _ => []
        };
    }

    /// <summary>The folder Asterism's background Claude wake helper runs in (claude-wake-cwd in its data folder).</summary>
    public const string WakeHelperFolderName = "claude-wake-cwd";

    /// <summary>
    /// True for the wake helper's own sessions: a working folder ending in claude-wake-cwd, or Claude Code's
    /// project folder for it (path separators become dashes, so it ends in -claude-wake-cwd).
    /// </summary>
    public static bool IsWakeHelperFolder(string folder)
    {
        var f = (folder ?? "").TrimEnd('\\', '/');
        return f.EndsWith(WakeHelperFolderName, StringComparison.OrdinalIgnoreCase)
            || f.EndsWith(@"claude\wake\cwd", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPidRunning(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Failures that mean one session file could not be read; anything else is a bug and should surface.</summary>
    private static bool IsSkippable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
            or FormatException or KeyNotFoundException or ArgumentException;

    private static readonly ConcurrentDictionary<string, (long Size, DateTime WriteUtc, string Title)> TitleCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Reads ONLY custom-title and ai-title entries from a Claude Code transcript .jsonl.
    /// Custom title ALWAYS wins over ai-title, even if an ai-title appears later in the file.
    /// Never reads or inspects any other transcript content.
    /// </summary>
    public static string ReadClaudeTranscriptTitle(string jsonlPath)
    {
        FileInfo fi;
        try { fi = new FileInfo(jsonlPath); if (!fi.Exists) return ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
        if (TitleCache.TryGetValue(fi.FullName, out var cached) && cached.Size == fi.Length && cached.WriteUtc == fi.LastWriteTimeUtc)
            return cached.Title;
        var title = ScanTranscriptTitle(jsonlPath);
        TitleCache[fi.FullName] = (fi.Length, fi.LastWriteTimeUtc, title);
        return title;
    }

    private static string ScanTranscriptTitle(string jsonlPath)
    {
        string customTitle = "";
        string aiTitle = "";
        try
        {
            using var fs = new FileStream(jsonlPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            while (!sr.EndOfStream)
            {
                var line = sr.ReadLine();
                if (string.IsNullOrWhiteSpace(line)) continue;

                // Fast filter: only parse title metadata entries, never any other transcript lines
                bool maybeCustom = line.Contains("\"custom-title\"", StringComparison.Ordinal);
                bool maybeAi = !maybeCustom && line.Contains("\"ai-title\"", StringComparison.Ordinal);
                if (!maybeCustom && !maybeAi) continue;

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    var type = root.TryGetProperty("type", out var tProp) ? tProp.GetString() : null;
                    if (type == "custom-title" && root.TryGetProperty("customTitle", out var ct))
                    {
                        var val = ct.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(val)) customTitle = val;
                    }
                    else if (type == "ai-title" && root.TryGetProperty("aiTitle", out var at))
                    {
                        var val = at.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(val)) aiTitle = val;
                    }
                }
                catch (JsonException) { /* a partly written line */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* transcript locked or removed */ }

        return !string.IsNullOrEmpty(customTitle) ? customTitle : aiTitle;
    }

    private static string DecodeClaudeProjectFolder(string encodedDirName)
    {
        // e.g. "C--Users-someone" -> "C:\Users\someone"
        if (string.IsNullOrWhiteSpace(encodedDirName)) return "";
        if (encodedDirName.Length >= 3 && char.IsLetter(encodedDirName[0]) && encodedDirName[1] == '-' && encodedDirName[2] == '-')
            return $"{encodedDirName[0]}:\\{encodedDirName[3..].Replace('-', '\\')}";
        return encodedDirName;
    }

    private static List<DiscoveredSession> DiscoverClaudeCode(int maxResults)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var claudeRoot = Path.Combine(userProfile, ".claude");
        return DiscoverClaudeCodeFromDir(claudeRoot, maxResults, IsPidRunning);
    }

    public static List<DiscoveredSession> DiscoverClaudeCodeFromDir(
        string claudeRootDir,
        int maxResults = 120,
        Func<int, bool>? pidChecker = null)
    {
        pidChecker ??= IsPidRunning;
        var sessionsDir = Path.Combine(claudeRootDir, "sessions");
        var projectsDir = Path.Combine(claudeRootDir, "projects");

        // Index transcript files by sessionId (filename stem) so live sessions can also reflect transcript LastWriteTime
        var transcriptsById = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(projectsDir))
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(projectsDir, "*.jsonl", SearchOption.AllDirectories))
                {
                    if (path.Contains($"{Path.DirectorySeparatorChar}subagents{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        var fi = new FileInfo(path);
                        var id = Path.GetFileNameWithoutExtension(fi.Name);
                        if (!transcriptsById.TryGetValue(id, out var existing) || fi.LastWriteTimeUtc > existing.LastWriteTimeUtc)
                            transcriptsById[id] = fi;
                    }
                    catch (Exception ex) when (IsSkippable(ex)) { /* unreadable or partly written entry: skip it */ }
                }
            }
            catch (Exception ex) when (IsSkippable(ex)) { /* unreadable or partly written entry: skip it */ }
        }

        // 1. Live sessions from .claude\sessions\*.json (reading only sessionId, name, pid, status, cwd, startedAt)
        var liveSessions = new Dictionary<string, DiscoveredSession>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(sessionsDir))
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(sessionsDir, "*.json"))
                {
                    try
                    {
                        var raw = File.ReadAllText(file, Encoding.UTF8);
                        using var doc = JsonDocument.Parse(raw);
                        var root = doc.RootElement;

                        int pid = root.TryGetProperty("pid", out var pidProp) && pidProp.TryGetInt32(out var pVal) ? pVal : 0;
                        if (!pidChecker(pid)) continue;

                        var sessionId = root.TryGetProperty("sessionId", out var sidProp) ? sidProp.GetString()?.Trim() : null;
                        if (string.IsNullOrEmpty(sessionId)) continue;

                        var name = root.TryGetProperty("name", out var nameProp) ? nameProp.GetString()?.Trim() : null;
                        var statusRaw = root.TryGetProperty("status", out var stProp) ? stProp.GetString()?.Trim().ToLowerInvariant() : "idle";
                        var cwd = root.TryGetProperty("cwd", out var cwdProp) ? cwdProp.GetString()?.Trim() ?? "" : "";
                        if (IsWakeHelperFolder(cwd)) continue; // Asterism's own wake helper, not an agent

                        DateTime lastActive = DateTime.MinValue;
                        if (root.TryGetProperty("startedAt", out var saProp) && saProp.TryGetInt64(out var saMs) && saMs > 0)
                            lastActive = DateTimeOffset.FromUnixTimeMilliseconds(saMs).UtcDateTime;

                        if (transcriptsById.TryGetValue(sessionId, out var tInfo))
                        {
                            if (tInfo.LastWriteTimeUtc > lastActive) lastActive = tInfo.LastWriteTimeUtc;
                            if (string.IsNullOrEmpty(name)) name = ReadClaudeTranscriptTitle(tInfo.FullName);
                        }

                        var statusDisplay = statusRaw == "busy" ? "Running – busy" : "Running – idle";
                        liveSessions[sessionId] = new DiscoveredSession
                        {
                            Platform = "claude_code",
                            Id = sessionId,
                            Name = string.IsNullOrWhiteSpace(name) ? "(Claude Code session)" : name,
                            IsRunning = true,
                            Status = statusDisplay,
                            Folder = cwd,
                            LastActiveUtc = lastActive,
                            Source = "Claude Code (live)"
                        };
                    }
                    catch (Exception ex) when (IsSkippable(ex)) { /* unreadable or partly written entry: skip it */ }
                }
            }
            catch (Exception ex) when (IsSkippable(ex)) { /* unreadable or partly written entry: skip it */ }
        }

        // 2. Past sessions from transcripts not in liveSessions
        var pastSessions = new List<DiscoveredSession>();
        foreach (var (id, fi) in transcriptsById
            .Where(kv => !liveSessions.ContainsKey(kv.Key) && !IsWakeHelperFolder(kv.Value.DirectoryName ?? ""))
            .OrderByDescending(kv => kv.Value.LastWriteTimeUtc)
            .Take(maxResults))
        {
            var title = ReadClaudeTranscriptTitle(fi.FullName);
            var projFolder = DecodeClaudeProjectFolder(Path.GetFileName(fi.DirectoryName ?? ""));
            if (string.IsNullOrWhiteSpace(title))
                title = string.IsNullOrWhiteSpace(projFolder) ? "(Claude Code session)" : $"Claude Code ({projFolder})";

            pastSessions.Add(new DiscoveredSession
            {
                Platform = "claude_code",
                Id = id,
                Name = title,
                IsRunning = false,
                Status = "Not running",
                Folder = projFolder,
                LastActiveUtc = fi.LastWriteTimeUtc,
                Source = "Claude Code (transcript)"
            });
        }

        return liveSessions.Values
            .OrderByDescending(s => s.LastActiveUtc)
            .Concat(pastSessions.OrderByDescending(s => s.LastActiveUtc))
            .ToList();
    }

    private static Dictionary<string, string> ReadCodexPinnedTargets(IEnumerable<(string Label, string Path)> targets)
    {
        var pinned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (label, path) in targets)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("thread_id", out var prop))
                {
                    var tid = prop.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(tid)) pinned[tid] = label;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        }
        return pinned;
    }

    private static List<DiscoveredSession> DiscoverCodex(int maxResults, IEnumerable<(string Label, string Path)> pinnedTargets)
    {
        var pinned = ReadCodexPinnedTargets(pinnedTargets);
        var results = new List<DiscoveredSession>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var codexDir = Path.Combine(userProfile, ".codex");
        var stateDb = Path.Combine(codexDir, "state_5.sqlite");

        if (File.Exists(stateDb))
        {
            try
            {
                WithCodexDbCopy(stateDb, db =>
                {
                    using var cmd = db.CreateCommand();
                    cmd.CommandText = @"
                        SELECT id, COALESCE(NULLIF(name,''), title) AS label, updated_at, cwd
                        FROM threads
                        WHERE archived = 0
                        ORDER BY updated_at DESC
                        LIMIT $lim";
                    cmd.Parameters.AddWithValue("$lim", maxResults);
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var id = r.IsDBNull(0) ? "" : r.GetString(0).Trim();
                        if (string.IsNullOrEmpty(id) || !seenIds.Add(id)) continue;

                        var rawLabel = r.IsDBNull(1) ? "" : r.GetString(1);
                        var firstLine = rawLabel.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
                        if (firstLine.Length > 90) firstLine = firstLine[..87].TrimEnd() + "...";
                        var label = string.IsNullOrEmpty(firstLine) ? "(untitled)" : firstLine;

                        var updatedUtc = r.IsDBNull(2) ? DateTime.MinValue : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(2)).UtcDateTime;
                        var cwd = r.IsDBNull(3) ? "" : r.GetString(3).Trim();

                        bool isPinned = pinned.TryGetValue(id, out var pinOwner);
                        results.Add(new DiscoveredSession
                        {
                            Platform = "codex_thread",
                            Id = id,
                            Name = label,
                            IsRunning = isPinned,
                            Status = isPinned ? $"Current ({pinOwner})" : "Codex thread",
                            Folder = cwd,
                            LastActiveUtc = updatedUtc,
                            Source = "Codex state_5.sqlite"
                        });
                    }
                    return 0;
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidCastException)
            {
                // Database busy or in a newer format: fall back to the session index below.
            }
        }

        // Fallback to session_index.jsonl only if state_5.sqlite wasn't found/readable
        if (results.Count == 0)
        {
            var indexPath = Path.Combine(codexDir, "session_index.jsonl");
            if (File.Exists(indexPath))
            {
                var byId = new Dictionary<string, DiscoveredSession>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    using var fs = new FileStream(indexPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var sr = new StreamReader(fs, Encoding.UTF8);
                    while (!sr.EndOfStream)
                    {
                        var line = sr.ReadLine();
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try
                        {
                            using var doc = JsonDocument.Parse(line);
                            var root = doc.RootElement;
                            var id = root.TryGetProperty("id", out var idP) ? idP.GetString()?.Trim() : null;
                            if (string.IsNullOrEmpty(id)) continue;
                            var name = root.TryGetProperty("thread_name", out var nP) ? nP.GetString()?.Trim() : null;
                            DateTime updated = DateTime.MinValue;
                            if (root.TryGetProperty("updated_at", out var uP) &&
                                DateTime.TryParse(uP.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed))
                            {
                                updated = parsed;
                            }
                            if (!byId.TryGetValue(id, out var existing) || updated >= existing.LastActiveUtc)
                            {
                                bool isPinned = pinned.TryGetValue(id, out var pinOwner);
                                byId[id] = new DiscoveredSession
                                {
                                    Platform = "codex_thread",
                                    Id = id,
                                    Name = string.IsNullOrWhiteSpace(name) ? "(unnamed Codex thread)" : name,
                                    IsRunning = isPinned,
                                    Status = isPinned ? $"Current ({pinOwner})" : "Codex thread",
                                    Folder = "",
                                    LastActiveUtc = updated,
                                    Source = "Codex session index"
                                };
                            }
                        }
                        catch (Exception ex) when (IsSkippable(ex)) { /* unreadable or partly written entry: skip it */ }
                    }
                }
                catch (Exception ex) when (IsSkippable(ex)) { /* unreadable or partly written entry: skip it */ }
                results = byId.Values.ToList();
            }
        }

        return results
            .OrderByDescending(s => s.IsRunning)
            .ThenByDescending(s => s.LastActiveUtc)
            .Take(maxResults)
            .ToList();
    }

    /// <summary>Runs a query on a private copy of Codex's database (Codex keeps it open); the copy is always deleted afterwards.</summary>
    private static T WithCodexDbCopy<T>(string stateDb, Func<SqliteConnection, T> query)
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "asterism-codex-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tmpDir);
            var tmpDb = Path.Combine(tmpDir, "state.db");
            File.Copy(stateDb, tmpDb, overwrite: true);
            if (File.Exists(stateDb + "-wal")) File.Copy(stateDb + "-wal", tmpDb + "-wal", overwrite: true);
            if (File.Exists(stateDb + "-shm")) File.Copy(stateDb + "-shm", tmpDb + "-shm", overwrite: true);

            var csb = new SqliteConnectionStringBuilder { DataSource = tmpDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
            using var db = new SqliteConnection(csb.ToString());
            db.Open();
            return query(db);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tmpDir, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine($"Could not remove {tmpDir}: {ex.GetType().Name}"); }
        }
    }

    /// <summary>Tests only: the folder CheckTarget treats as the user's home.</summary>
    internal static string? HomeOverride { get; set; }

    private static readonly System.Text.RegularExpressions.Regex UuidLike =
        new(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Looks up a session-wake target. Name is the session's current name when it was found; Warning says what looks
    /// wrong (not found, archived, unreadable target file), or is empty. When a platform's records cannot be read the
    /// target is not judged: both are empty. Never throws for missing or busy files.
    /// </summary>
    public static (string Name, string Warning) CheckTarget(string kind, string target)
    {
        var home = HomeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var t = (target ?? "").Trim();
        if (t.Length == 0) return ("", "");
        try
        {
            switch ((kind ?? "").Trim().ToLowerInvariant())
            {
                case "codex_thread":
                    return CheckCodexTarget(t, Path.Combine(home, ".codex"));
                case "claude_code":
                {
                    if (!UuidLike.IsMatch(t)) return ("", ""); // a session name: nothing to look up
                    var root = Path.Combine(home, ".claude");
                    if (!Directory.Exists(root)) return ("", "");
                    var projects = Path.Combine(root, "projects");
                    var transcript = Directory.Exists(projects)
                        ? Directory.EnumerateFiles(projects, t + ".jsonl", SearchOption.AllDirectories)
                            .FirstOrDefault(p => !p.Contains($"{Path.DirectorySeparatorChar}subagents{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                        : null;
                    return transcript is null
                        ? ("", $"No Claude Code session with id {t} was found.")
                        : (ReadClaudeTranscriptTitle(transcript), "");
                }
                case "antigravity":
                {
                    var hit = DiscoverAntigravity(int.MaxValue, home).FirstOrDefault(s => s.Id.Equals(t, StringComparison.OrdinalIgnoreCase));
                    return hit is null ? ("", $"No open Antigravity conversation with id {t} was found (it may be archived).") : (hit.Name, "");
                }
                default:
                    return ("", "");
            }
        }
        catch (Exception ex) when (IsSkippable(ex) || ex is SqliteException or InvalidCastException)
        {
            return ("", "");
        }
    }

    private static (string Name, string Warning) CheckCodexTarget(string target, string codexDir)
    {
        var id = target;
        if (target.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(target)) return ("", $"The target file {Path.GetFileName(target)} was not found.");
            using var doc = JsonDocument.Parse(File.ReadAllText(target, Encoding.UTF8));
            id = doc.RootElement.TryGetProperty("thread_id", out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "").Trim() : "";
            if (!UuidLike.IsMatch(id)) return ("", $"The target file {Path.GetFileName(target)} has no valid thread_id.");
        }
        else if (!UuidLike.IsMatch(id))
        {
            return ("", "A Codex target must be a thread id or a .json file that holds thread_id.");
        }

        var stateDb = Path.Combine(codexDir, "state_5.sqlite");
        if (!File.Exists(stateDb)) return ("", "");
        return WithCodexDbCopy(stateDb, db =>
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(NULLIF(name,''), title), archived FROM threads WHERE lower(id) = lower($id) LIMIT 1";
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return ("", $"No Codex session with id {id} was found.");
            var raw = r.IsDBNull(0) ? "" : r.GetString(0);
            var name = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
            if (name.Length > 90) name = name[..87].TrimEnd() + "...";
            bool archived = !r.IsDBNull(1) && r.GetInt64(1) != 0;
            return archived
                ? (name, $"Codex session {id}{(name.Length > 0 ? $" (\"{name}\")" : "")} is archived; wakes may not reach it.")
                : (name, "");
        });
    }

    private static readonly System.Text.RegularExpressions.Regex PbtxtTitleRegex =
        new(@"title\s*:\s*""((?:[^""\\]|\\.)*)""", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex PbtxtViewSecRegex =
        new(@"last_user_view_time\s*:\s*\{[^}]*seconds\s*:\s*(\d+)", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex PbtxtArchivedRegex =
        new(@"archived\s*:\s*true", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static List<DiscoveredSession> DiscoverAntigravity(int maxResults, string? home = null)
    {
        var results = new Dictionary<string, DiscoveredSession>(StringComparer.OrdinalIgnoreCase);
        var userProfile = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var agyRoot = Path.Combine(userProfile, ".gemini", "antigravity");
        var annotationsDir = Path.Combine(agyRoot, "annotations");
        var convsDir = Path.Combine(agyRoot, "conversations");

        if (Directory.Exists(annotationsDir))
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(annotationsDir, "*.pbtxt"))
                {
                    try
                    {
                        var id = Path.GetFileNameWithoutExtension(file);
                        if (string.IsNullOrWhiteSpace(id)) continue;
                        var text = File.ReadAllText(file, Encoding.UTF8);
                        if (PbtxtArchivedRegex.IsMatch(text)) continue;

                        var titleMatch = PbtxtTitleRegex.Match(text);
                        var title = titleMatch.Success
                            ? System.Text.RegularExpressions.Regex.Unescape(titleMatch.Groups[1].Value).Trim()
                            : "";

                        DateTime lastActive = File.GetLastWriteTimeUtc(file);
                        var secMatch = PbtxtViewSecRegex.Match(text);
                        if (secMatch.Success && long.TryParse(secMatch.Groups[1].Value, out var unixSec) && unixSec > 0)
                        {
                            var vt = DateTimeOffset.FromUnixTimeSeconds(unixSec).UtcDateTime;
                            if (vt > lastActive) lastActive = vt;
                        }

                        var dbPath = Path.Combine(convsDir, id + ".db");
                        if (File.Exists(dbPath))
                        {
                            var dbMtime = File.GetLastWriteTimeUtc(dbPath);
                            if (dbMtime > lastActive) lastActive = dbMtime;
                        }

                        results[id] = new DiscoveredSession
                        {
                            Platform = "antigravity",
                            Id = id,
                            Name = string.IsNullOrWhiteSpace(title) ? $"Antigravity ({id[..Math.Min(8, id.Length)]})" : title,
                            IsRunning = false,
                            Status = "Antigravity",
                            Folder = "",
                            LastActiveUtc = lastActive,
                            Source = "Antigravity annotations"
                        };
                    }
                    catch (Exception ex) when (IsSkippable(ex)) { /* unreadable or partly written entry: skip it */ }
                }
            }
            catch (Exception ex) when (IsSkippable(ex)) { /* unreadable or partly written entry: skip it */ }
        }

        return results.Values
            .OrderByDescending(s => s.LastActiveUtc)
            .Take(maxResults)
            .ToList();
    }
}
