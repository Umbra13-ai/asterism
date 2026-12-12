using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Asterism.Core;
using Xunit;

namespace Asterism.Tests;

public class UpdateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "asterism-update-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static string Release(string tag = "v1.0.6", string? digest = null, string body = "", string? page = null,
        string? asset = null, bool draft = false, bool prerelease = false) => new JsonObject
    {
        ["tag_name"] = tag,
        ["html_url"] = page ?? $"https://github.com/Umbra13-ai/asterism/releases/tag/{tag}",
        ["draft"] = draft,
        ["prerelease"] = prerelease,
        ["body"] = body,
        ["assets"] = new JsonArray(new JsonObject
        {
            ["name"] = "AsterismSetup.exe",
            ["size"] = 3,
            ["browser_download_url"] = asset ?? $"https://github.com/Umbra13-ai/asterism/releases/download/{tag}/AsterismSetup.exe",
            ["digest"] = digest
        })
    }.ToJsonString();

    private static readonly string Sha = new('a', 64);

    [Theory]
    [InlineData("v1.0.6", "1.0.5", true)]
    [InlineData("1.0.5", "1.0.5", false)]
    [InlineData("v1.0.4", "1.0.5", false)]
    [InlineData("v1.1.0", "1.0.9", true)]
    [InlineData("v2.0.0-beta", "1.9.0", true)]
    [InlineData("nonsense", "1.0.5", false)]
    public void IsNewer_ComparesVersions(string candidate, string current, bool expected) =>
        Assert.Equal(expected, Updates.IsNewer(candidate, current));

    [Fact]
    public void Parse_UsesGitHubsDigest_OrTheChecksumInTheNotes()
    {
        var a = Updates.Parse(Release(digest: "sha256:" + Sha));
        Assert.NotNull(a);
        Assert.Equal("1.0.6", a!.Version);
        Assert.Equal(Sha.ToUpperInvariant(), a.Sha256);

        var b = Updates.Parse(Release(body: $"Notes\n\nSHA-256 of AsterismSetup.exe: `{new string('B', 64)}`\n"));
        Assert.Equal(new string('B', 64), b!.Sha256);
    }

    [Fact]
    public void Parse_RefusesReleasesItCantTrust()
    {
        Assert.Null(Updates.Parse(Release())); // no checksum anywhere
        Assert.Null(Updates.Parse(Release(digest: "sha256:" + Sha, asset: "https://example.com/AsterismSetup.exe")));
        Assert.Null(Updates.Parse(Release(digest: "sha256:" + Sha, page: "https://github.com/someone-else/asterism/releases/tag/v1.0.6")));
        Assert.Null(Updates.Parse(Release(digest: "sha256:" + Sha, draft: true)));
        Assert.Null(Updates.Parse(Release(digest: "sha256:" + Sha, prerelease: true)));
    }

    private sealed class FixedHandler(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
    }

    [Fact]
    public async Task Download_KeepsAMatchingFile_AndDeletesAMismatch()
    {
        var bytes = "abc"u8.ToArray();
        var good = Convert.ToHexString(SHA256.HashData(bytes));
        using var http = Updates.CreateClient("1.0.5", new FixedHandler(bytes));

        var ok = new UpdateInfo("1.0.6", "https://github.com/Umbra13-ai/asterism/releases/tag/v1.0.6",
            "https://github.com/Umbra13-ai/asterism/releases/download/v1.0.6/AsterismSetup.exe", good, 3);
        var path = await Updates.DownloadAsync(http, ok, _dir, CancellationToken.None);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));

        var bad = ok with { Version = "1.0.7", Sha256 = new string('0', 64) };
        await Assert.ThrowsAsync<InvalidDataException>(() => Updates.DownloadAsync(http, bad, _dir, CancellationToken.None));
        Assert.Empty(Directory.EnumerateFiles(_dir, "AsterismSetup-1.0.7*"));
    }

    [Fact]
    public void State_SurvivesARestart()
    {
        Directory.CreateDirectory(_dir);
        new UpdateState { LastCheck = 42, SkippedVersion = "1.0.6", LastResult = "up to date" }.Save(_dir);
        var back = UpdateState.Load(_dir);
        Assert.Equal(42, back.LastCheck);
        Assert.Equal("1.0.6", back.SkippedVersion);
    }
}
