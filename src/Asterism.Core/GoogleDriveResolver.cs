using Microsoft.Data.Sqlite;

namespace Asterism.Core;

/// <summary>
/// Resolves a local folder path inside a Google Drive for Desktop mirrored sync root
/// into its https://drive.google.com/drive/folders/&lt;id&gt; URL by reading DriveFS's
/// local SQLite metadata databases in read-only mode.
/// </summary>
public static class GoogleDriveResolver
{
    private sealed record SyncRoot(long RootId, string AccountToken, string LocalPath);

    public static string? ResolveFolderUrl(string? localFolderPath)
    {
        if (string.IsNullOrWhiteSpace(localFolderPath)) return null;
        string fullTarget;
        try { fullTarget = Path.GetFullPath(localFolderPath.Trim()).TrimEnd('\\', '/'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }

        var driveFsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Google", "DriveFS");
        var prefDb = Path.Combine(driveFsDir, "root_preference_sqlite.db");
        if (!File.Exists(prefDb)) return null;

        try
        {
            var roots = LoadSyncRoots(prefDb);
            // Pick the deepest matching sync root
            SyncRoot? bestRoot = null;
            foreach (var root in roots)
            {
                var normRoot = root.LocalPath.TrimEnd('\\', '/');
                if (fullTarget.Equals(normRoot, StringComparison.OrdinalIgnoreCase) ||
                    fullTarget.StartsWith(normRoot + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    if (bestRoot is null || normRoot.Length > bestRoot.LocalPath.Length)
                        bestRoot = root;
                }
            }
            if (bestRoot is null) return null;

            var accountDir = Path.Combine(driveFsDir, bestRoot.AccountToken);
            var mirrorDb = Path.Combine(accountDir, "mirror_sqlite.db");
            var metaDb = Path.Combine(accountDir, "mirror_metadata_sqlite.db");
            if (!File.Exists(mirrorDb) || !File.Exists(metaDb)) return null;

            var rel = Path.GetRelativePath(bestRoot.LocalPath, fullTarget);
            var segments = rel == "."
                ? Array.Empty<string>()
                : rel.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

            long? stableId = WalkMirrorPath(mirrorDb, bestRoot.RootId, segments);
            if (!stableId.HasValue) return null;

            var cloudId = LookupCloudId(metaDb, stableId.Value);
            return string.IsNullOrWhiteSpace(cloudId)
                ? null
                : $"https://drive.google.com/drive/folders/{cloudId}";
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidCastException or FormatException)
        {
            // Drive for Desktop is busy, not signed in, or changed its database layout: no link, and the alert still goes out.
            System.Diagnostics.Debug.WriteLine($"Google Drive link lookup failed: {ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>
    /// The folder's path as seen in Google Drive ("Asterism/Groups/Team"), starting at the synced folder's own name,
    /// or null when the folder is not inside a Google Drive for Desktop sync root. Never a local drive letter.
    /// </summary>
    public static string? ResolveDrivePath(string? localFolderPath)
    {
        if (string.IsNullOrWhiteSpace(localFolderPath)) return null;
        try
        {
            var fullTarget = Path.GetFullPath(localFolderPath.Trim()).TrimEnd('\\', '/');
            var prefDb = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "DriveFS", "root_preference_sqlite.db");
            if (!File.Exists(prefDb)) return null;
            // Drive for desktop streams My Drive as its own drive letter (G:\My Drive), which isn't one of the mirrored roots.
            if (StreamedMyDrivePath(fullTarget) is { } streamed) return streamed;
            var root = LoadSyncRoots(prefDb)
                .Select(r => r.LocalPath.TrimEnd('\\', '/'))
                .Where(r => fullTarget.Equals(r, StringComparison.OrdinalIgnoreCase) || fullTarget.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.Length)
                .FirstOrDefault();
            if (root is null) return null;
            var rootName = Path.GetFileName(root);
            if (string.IsNullOrEmpty(rootName)) rootName = "My Drive"; // a whole drive letter is the user's My Drive
            var rel = Path.GetRelativePath(root, fullTarget);
            return rel == "." ? rootName : rootName + "/" + rel.Replace('\\', '/');
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidCastException or FormatException)
        {
            return null;
        }
    }

    /// <summary>"My Drive/..." for a folder inside the streamed My Drive (for example G:\My Drive\Hub), or null.</summary>
    private static string? StreamedMyDrivePath(string fullTarget)
    {
        var root = Path.GetPathRoot(fullTarget);
        if (string.IsNullOrEmpty(root)) return null;
        var myDrive = Path.Combine(root, "My Drive");
        if (!(fullTarget.Equals(myDrive, StringComparison.OrdinalIgnoreCase) || fullTarget.StartsWith(myDrive + "\\", StringComparison.OrdinalIgnoreCase))) return null;
        if (!Directory.Exists(myDrive)) return null;
        var rel = Path.GetRelativePath(myDrive, fullTarget);
        return rel == "." ? "My Drive" : "My Drive/" + rel.Replace('\\', '/');
    }

    private static SqliteConnection OpenReadOnly(string dbPath)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        return conn;
    }

    private static List<SyncRoot> LoadSyncRoots(string prefDb)
    {
        var list = new List<SyncRoot>();
        using var conn = OpenReadOnly(prefDb);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT root_id, account_token, last_seen_absolute_path FROM roots WHERE last_seen_absolute_path IS NOT NULL AND account_token IS NOT NULL";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long id = reader.GetInt64(0);
            string token = reader.GetString(1).Trim();
            string path = reader.GetString(2).Trim();
            if (!string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(path))
                list.Add(new SyncRoot(id, token, path));
        }
        return list;
    }

    private static long? WalkMirrorPath(string mirrorDb, long rootId, string[] segments)
    {
        using var conn = OpenReadOnly(mirrorDb);

        // 1. Find root's local_stable_id
        long currentLocalStableId;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT local_stable_id FROM root_config WHERE root_id = $rid LIMIT 1";
            cmd.Parameters.AddWithValue("$rid", rootId);
            var obj = cmd.ExecuteScalar();
            if (obj is null || obj is DBNull) return null;
            currentLocalStableId = Convert.ToInt64(obj);
        }

        // 2. Walk each subfolder segment
        foreach (var seg in segments)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT local_stable_id FROM mirror_item " +
                "WHERE parent_local_stable_id = $parent AND lower(local_filename) = lower($name) " +
                "ORDER BY local_mtime_ms DESC LIMIT 1";
            cmd.Parameters.AddWithValue("$parent", currentLocalStableId);
            cmd.Parameters.AddWithValue("$name", seg);
            var obj = cmd.ExecuteScalar();
            if (obj is null || obj is DBNull) return null;
            currentLocalStableId = Convert.ToInt64(obj);
        }

        // 3. Read stable_id for the final item
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT stable_id FROM mirror_item WHERE local_stable_id = $lid LIMIT 1";
            cmd.Parameters.AddWithValue("$lid", currentLocalStableId);
            var obj = cmd.ExecuteScalar();
            if (obj is null || obj is DBNull) return null;
            return Convert.ToInt64(obj);
        }
    }

    private static string? LookupCloudId(string metaDb, long stableId)
    {
        using var conn = OpenReadOnly(metaDb);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM items WHERE stable_id = $sid AND COALESCE(trashed, 0) = 0 LIMIT 1";
        cmd.Parameters.AddWithValue("$sid", stableId);
        var obj = cmd.ExecuteScalar();
        return obj is string s && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
    }
}
