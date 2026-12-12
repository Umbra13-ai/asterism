using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Asterism.Core;

/// <summary>A newer Asterism release found on GitHub.</summary>
public sealed record UpdateInfo(string Version, string PageUrl, string AssetUrl, string Sha256, long Size);

/// <summary>What the update check remembers between runs (updates.json in the data folder).</summary>
public sealed class UpdateState
{
    [JsonPropertyName("last_check")] public double LastCheck { get; set; }
    [JsonPropertyName("last_result")] public string LastResult { get; set; } = "";
    [JsonPropertyName("skipped_version")] public string SkippedVersion { get; set; } = "";
    [JsonPropertyName("notified_version")] public string NotifiedVersion { get; set; } = "";

    public static UpdateState Load(string dataDir)
    {
        try
        {
            var path = PathFor(dataDir);
            if (File.Exists(path)) return JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(path)) ?? new UpdateState();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new UpdateState();
    }

    public void Save(string dataDir)
    {
        try
        {
            var path = PathFor(dataDir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string PathFor(string dataDir) => Path.Combine(dataDir, "updates.json");
}

/// <summary>
/// Checks GitHub for a newer Asterism release and downloads its installer. Only Asterism's own repository is
/// trusted: the release page, the installer link and its SHA-256 must all come from it, and a download whose
/// SHA-256 doesn't match is deleted. Nothing about the user or their agents is sent; the request carries only
/// "Asterism/&lt;version&gt;" as its user agent.
/// </summary>
public static class Updates
{
    public const string Repo = "Umbra13-ai/asterism";
    public const string LatestUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";
    public const string AssetName = "AsterismSetup.exe";
    public const double CheckEverySeconds = 24 * 3600;
    private const string PagePrefix = "https://github.com/" + Repo + "/releases/";
    private const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";
    private static readonly Regex ShaInNotes = new(@"SHA-256 of AsterismSetup\.exe:\s*`?([0-9A-Fa-f]{64})`?", RegexOptions.Compiled);

    /// <summary>True when candidate (such as "v1.0.6" or "1.0.6") is a later version than current.</summary>
    public static bool IsNewer(string candidate, string current) =>
        TryVersion(candidate, out var c) && TryVersion(current, out var cur) && c > cur;

    private static bool TryVersion(string s, out Version v)
    {
        s = (s ?? "").Trim().TrimStart('v', 'V');
        int cut = s.IndexOfAny(['-', '+']);
        if (cut >= 0) s = s[..cut];
        return Version.TryParse(s, out v!);
    }

    /// <summary>Reads GitHub's "latest release" answer. Null when it isn't a usable Asterism release.</summary>
    public static UpdateInfo? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
        if (!TryVersion(tag, out var version) || !page.StartsWith(PagePrefix, StringComparison.Ordinal)) return null;
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

        foreach (var a in assets.EnumerateArray())
        {
            if ((a.TryGetProperty("name", out var n) ? n.GetString() : null) != AssetName) continue;
            var url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
            if (!url.StartsWith(DownloadPrefix, StringComparison.Ordinal)) return null;
            long size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var sz) ? sz : 0;
            // GitHub's own checksum of the uploaded file; else the one in the release notes.
            var sha = a.TryGetProperty("digest", out var dg) && dg.GetString() is { } digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? digest[7..]
                : "";
            if (sha.Length != 64 && root.TryGetProperty("body", out var b) && ShaInNotes.Match(b.GetString() ?? "") is { Success: true } m)
                sha = m.Groups[1].Value;
            if (sha.Length != 64 || !sha.All(Uri.IsHexDigit)) return null;
            return new UpdateInfo(version.ToString(3), page, url, sha.ToUpperInvariant(), size);
        }
        return null;
    }

    public static HttpClient CreateClient(string currentVersion, HttpMessageHandler? handler = null)
    {
        var http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromMinutes(10);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Asterism", currentVersion));
        return http;
    }

    /// <summary>The latest release, or null when GitHub has none that Asterism can use.</summary>
    public static async Task<UpdateInfo?> FetchLatestAsync(HttpClient http, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var res = await http.SendAsync(req, ct).ConfigureAwait(false);
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        return Parse(await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Downloads the installer into dir and checks its SHA-256. Returns its path; throws if it doesn't match.</summary>
    public static async Task<string> DownloadAsync(HttpClient http, UpdateInfo info, string dir, CancellationToken ct, IProgress<double>? progress = null)
    {
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.EnumerateFiles(dir, "AsterismSetup-*.exe"))
            try { File.Delete(old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var path = Path.Combine(dir, $"AsterismSetup-{info.Version}.exe");
        var tmp = path + ".part";
        using (var res = await http.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            res.EnsureSuccessStatusCode();
            await using var src = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = File.Create(tmp);
            long total = res.Content.Headers.ContentLength ?? info.Size;
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                done += read;
                if (total > 0) progress?.Report(Math.Min(1.0, (double)done / total));
            }
        }
        string actual;
        await using (var f = File.OpenRead(tmp))
            actual = Convert.ToHexString(await SHA256.HashDataAsync(f, ct).ConfigureAwait(false));
        if (!actual.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(tmp);
            throw new InvalidDataException("The downloaded installer doesn't match the release's SHA-256, so it was deleted.");
        }
        File.Move(tmp, path, overwrite: true);
        return path;
    }
}
