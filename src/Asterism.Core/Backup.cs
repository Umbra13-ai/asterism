using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Asterism.Core;

/// <summary>What a backup file holds, read before restoring it.</summary>
public sealed record BackupInfo(
    DateTimeOffset? CreatedUtc,
    string? AppVersion,
    int Recipients,
    int Groups,
    int Folders,
    bool IncludesKeys,
    string? Error,
    int Schedules = 0);

/// <summary>
/// Backs up and restores Asterism's settings. A backup is a zip of the data folder's settings and scheduled wakes,
/// keys (optional) and alert history, with a manifest. A restore is staged into <c>restore-pending</c> and applied by
/// <see cref="ApplyPendingRestore"/> when Asterism next starts, before the engine opens any file, so nothing
/// running can write over the restored files. The setup in place is always saved first, so a restore can be undone.
/// </summary>
public static class Backup
{
    public const string ManifestName = "asterism-backup.json";
    public const string StagingFolder = "restore-pending";
    public const string ReadyMarker = "ready";
    public const string BackupsFolder = "Backups";

    /// <summary>
    /// Settings and scheduled wakes (with their prompts and run history): replaced by a restore when the backup has
    /// them. A backup made before scheduled wakes existed leaves this PC's schedules as they are.
    /// </summary>
    public static readonly string[] SettingsFiles = ["subscribers.json", "recipient-names.json", ScheduleStore.FileName];

    /// <summary>Saved keys and sign-ins. Windows encrypts them for the Windows account that saved them.</summary>
    // Not the local API token: it is plain text, and a missing one is simply made again.
    public static readonly string[] KeyFiles = ["mcp-auth.dat"];
    public const string KeyFolder = ".secrets";

    /// <summary>
    /// History: which notes were already alerted, wake targets and wake records, the queue. A restore only fills
    /// these in when this PC has none (a move to a new PC); otherwise this PC's own history is kept, so notes
    /// alerted since the backup are not alerted again.
    /// </summary>
    public static readonly string[] HistoryFiles =
    [
        "announced.json", "seeded-folders.json", "guards.json", "pending.json", "undelivered.json",
        "recent-alerts.json", "method-status.json", "warnings.json", "alerts-sent.json", "email-sent.json",
        "claude-wakes.v2.json", "codex-wakes.v2.json", "agy-wakes.v2.json", "mcp-wakes.v2.json", "updates.json",
    ];

    private sealed class Manifest
    {
        [JsonPropertyName("format")] public int Format { get; set; } = 1;
        [JsonPropertyName("app_version")] public string? AppVersion { get; set; }
        [JsonPropertyName("created_utc")] public DateTimeOffset CreatedUtc { get; set; }
        [JsonPropertyName("includes_keys")] public bool IncludesKeys { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    /// <summary>A file name for a new backup, such as <c>Asterism backup 2026-12-11 2130.zip</c>.</summary>
    public static string SuggestedFileName(DateTimeOffset now) => $"Asterism backup {now:yyyy-MM-dd HHmm}.zip";

    /// <summary>Writes a backup of <paramref name="dataDir"/> to <paramref name="zipPath"/>.</summary>
    public static BackupInfo Create(string dataDir, string zipPath, bool includeKeys, string appVersion, DateTimeOffset now)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(zipPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var temp = zipPath + ".partial";
        if (File.Exists(temp)) File.Delete(temp);
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            var manifest = new Manifest { AppVersion = appVersion, CreatedUtc = now.ToUniversalTime(), IncludesKeys = includeKeys };
            using (var s = zip.CreateEntry(ManifestName).Open())
                JsonSerializer.Serialize(s, manifest, JsonOpts);
            foreach (var name in SettingsFiles.Concat(HistoryFiles).Concat(includeKeys ? KeyFiles : []))
                AddFile(zip, Path.Combine(dataDir, name), name);
            // No scheduled wakes on this PC is written as an empty list, so restoring this backup (such as undoing a
            // restore) takes away any schedules added since. Only a backup made before schedules existed lacks the file.
            if (!File.Exists(Path.Combine(dataDir, ScheduleStore.FileName)))
                using (var w = new StreamWriter(zip.CreateEntry(ScheduleStore.FileName).Open()))
                    w.Write("[]");
            if (includeKeys && Directory.Exists(Path.Combine(dataDir, KeyFolder)))
                foreach (var f in Directory.GetFiles(Path.Combine(dataDir, KeyFolder)))
                    AddFile(zip, f, KeyFolder + "/" + Path.GetFileName(f));
        }
        File.Move(temp, zipPath, overwrite: true);
        return Inspect(zipPath);
    }

    private static void AddFile(ZipArchive zip, string path, string entryName)
    {
        if (!File.Exists(path)) return;
        // Asterism may be saving the file right now: read it with sharing, as it stands.
        using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        entry.LastWriteTime = File.GetLastWriteTime(path);
        using var dst = entry.Open();
        src.CopyTo(dst);
    }

    /// <summary>Reads what a backup holds and checks its settings would load; <see cref="BackupInfo.Error"/> says why not.</summary>
    public static BackupInfo Inspect(string zipPath)
    {
        string? tempDir = null;
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var manifestEntry = zip.GetEntry(ManifestName);
            if (manifestEntry is null) return Fail("This isn't an Asterism backup (it has no asterism-backup.json).");
            Manifest? manifest;
            using (var s = manifestEntry.Open()) manifest = JsonSerializer.Deserialize<Manifest>(s);
            if (manifest is null) return Fail("The backup's description is empty.");
            if (manifest.Format > 1) return Fail("This backup was made by a newer Asterism. Update Asterism, then restore it.");
            var settings = zip.GetEntry("subscribers.json");
            if (settings is null) return Fail("The backup has no settings (subscribers.json).");
            foreach (var e in zip.Entries)
                if (!IsAllowedEntry(e.FullName)) return Fail($"The backup holds an unexpected file ({e.FullName}).");

            tempDir = Path.Combine(Path.GetTempPath(), "asterism-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            settings.ExtractToFile(Path.Combine(tempDir, "subscribers.json"));
            var store = ConfigStore.OpenReadOnly(tempDir);
            if (store.LoadError is not null) return Fail("The backup's settings don't load: " + store.LoadError);
            int schedules = 0;
            if (zip.GetEntry(ScheduleStore.FileName) is { } scheduleEntry)
            {
                try
                {
                    using var s = scheduleEntry.Open();
                    schedules = JsonSerializer.Deserialize<List<ScheduleConfig>>(s)?.Count ?? 0;
                }
                catch (JsonException ex)
                {
                    return Fail($"The backup's scheduled wakes ({ScheduleStore.FileName}) don't load: {ex.Message}");
                }
            }
            var d = store.Data;
            return new BackupInfo(manifest.CreatedUtc, manifest.AppVersion, d.Recipients.Count, d.Groups.Count,
                d.Settings.WatchFolders.Count, manifest.IncludesKeys, null, schedules);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return Fail($"The backup can't be read ({ex.Message}).");
        }
        finally
        {
            if (tempDir is not null) try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        static BackupInfo Fail(string why) => new(null, null, 0, 0, 0, false, why);
    }

    /// <summary>Only the files a backup is made of; anything else (a path with folders, "..") is refused.</summary>
    private static bool IsAllowedEntry(string name)
    {
        if (name == ManifestName) return true;
        if (SettingsFiles.Contains(name) || HistoryFiles.Contains(name) || KeyFiles.Contains(name)) return true;
        if (name.StartsWith(KeyFolder + "/", StringComparison.Ordinal))
        {
            var rest = name[(KeyFolder.Length + 1)..];
            return rest.Length > 0 && rest.IndexOfAny(['/', '\\']) < 0 && rest != ".." && rest != "." && rest.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        }
        return false;
    }

    /// <summary>
    /// Unpacks a checked backup into the staging folder; <see cref="ApplyPendingRestore"/> applies it at the next start.
    /// </summary>
    public static void StageRestore(string zipPath, string dataDir)
    {
        var info = Inspect(zipPath);
        if (info.Error is not null) throw new InvalidDataException(info.Error);
        var staging = Path.Combine(dataDir, StagingFolder);
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);
        using (var zip = ZipFile.OpenRead(zipPath))
            foreach (var e in zip.Entries)
            {
                if (!IsAllowedEntry(e.FullName)) continue;
                var target = Path.Combine(staging, e.FullName.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                e.ExtractToFile(target, overwrite: true);
            }
        File.WriteAllText(Path.Combine(staging, ReadyMarker), DateTimeOffset.UtcNow.ToString("O"));
    }

    /// <summary>
    /// Applies a staged restore, if there is one. Call it before the engine starts. The setup in place is saved
    /// first to <c>Backups\before-restore-*.zip</c>. Returns a line for the log, or null when nothing was staged.
    /// </summary>
    public static string? ApplyPendingRestore(string dataDir, string appVersion, DateTimeOffset now)
    {
        var staging = Path.Combine(dataDir, StagingFolder);
        if (!File.Exists(Path.Combine(staging, ReadyMarker)))
        {
            if (Directory.Exists(staging)) try { Directory.Delete(staging, recursive: true); } catch (IOException) { }
            return null;
        }

        var undo = Path.Combine(dataDir, BackupsFolder, $"before-restore-{now:yyyy-MM-dd-HHmmss}.zip");
        Create(dataDir, undo, includeKeys: true, appVersion, now);

        bool hasKeys = false;
        using (var s = File.OpenRead(Path.Combine(staging, ManifestName)))
            hasKeys = JsonSerializer.Deserialize<Manifest>(s)?.IncludesKeys == true;
        ClearNextRuns(Path.Combine(staging, ScheduleStore.FileName));

        // Work out every copy first, then make them all or none: a copy that fails part-way puts back what was
        // already replaced, so the settings are never half from the backup and half from before.
        var copies = new List<(string Src, string Dst)>();
        int replaced = 0, filledIn = 0;
        foreach (var name in SettingsFiles)
            if (Planned(name)) replaced++;
        foreach (var name in HistoryFiles)
            if (!File.Exists(Path.Combine(dataDir, name)) && Planned(name)) filledIn++;
        if (hasKeys)
        {
            foreach (var name in KeyFiles)
                if (Planned(name)) replaced++;
            var keyDir = Path.Combine(staging, KeyFolder);
            if (Directory.Exists(keyDir))
                foreach (var f in Directory.GetFiles(keyDir))
                {
                    copies.Add((f, Path.Combine(dataDir, KeyFolder, Path.GetFileName(f))));
                    replaced++;
                }
        }

        var done = new List<(string Dst, string? Saved)>();
        string? current = null, currentSaved = null;
        try
        {
            foreach (var (src, dst) in copies)
            {
                current = dst;
                currentSaved = null;
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                if (File.Exists(dst))
                {
                    currentSaved = dst + ".pre-restore";
                    File.Copy(dst, currentSaved, overwrite: true);
                }
                var tmp = dst + ".restoring";
                File.Copy(src, tmp, overwrite: true);
                File.Move(tmp, dst, overwrite: true); // all or nothing for this file
                done.Add((dst, currentSaved));
                current = null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file being copied when it failed was never replaced: only its spare copies are cleared away.
            if (current is not null)
                foreach (var spare in new[] { currentSaved, current + ".restoring" })
                    if (spare is not null) DeleteSpare(spare);
            foreach (var (dst, saved) in Enumerable.Reverse(done))
            {
                try
                {
                    if (saved is not null) { File.Copy(saved, dst, overwrite: true); DeleteSpare(saved); }
                    else if (File.Exists(dst)) File.Delete(dst);
                    if (File.Exists(dst + ".restoring")) File.Delete(dst + ".restoring");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            // Don't try the same restore again on every start; the backup file itself is untouched.
            try { Directory.Delete(staging, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw new IOException($"{ex.Message} Nothing was changed: every file already copied was put back.", ex);
        }
        foreach (var (_, saved) in done)
            if (saved is not null) DeleteSpare(saved);
        try { Directory.Delete(staging, recursive: true); } catch (IOException) { }
        return $"Restored a backup: {replaced} settings and key file(s) replaced, {filledIn} history file(s) filled in"
             + $" (this PC's own alert history was kept). The setup before the restore is saved in {undo}.";

        // Restored schedules work out their next run from the time Asterism starts, so runs missed while the backup
        // sat in a file are not made as catch-up runs. Every other field is kept as it is.
        static void ClearNextRuns(string path)
        {
            if (!File.Exists(path)) return;
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonArray list) return;
            foreach (var item in list.OfType<JsonObject>()) item["next_run"] = 0;
            File.WriteAllText(path, list.ToJsonString(JsonOpts));
        }

        // A spare copy keeps the original's attributes, so a read-only file's spare is read-only too.
        static void DeleteSpare(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        bool Planned(string name)
        {
            var src = Path.Combine(staging, name);
            if (!File.Exists(src)) return false;
            copies.Add((src, Path.Combine(dataDir, name)));
            return true;
        }
    }
}
