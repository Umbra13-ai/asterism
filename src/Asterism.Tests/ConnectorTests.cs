using System.Text;
using System.Text.Json.Nodes;
using Asterism.Core;
using Xunit;

namespace Asterism.Tests;

/// <summary>The MCP connector: keys, what a limited agent may do, and what full control adds.</summary>
public sealed class ConnectorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AsterismConn_" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _hub;
    private readonly string _brainstorming;
    private readonly string _private;
    private readonly string _adaInbox;
    private readonly AsterismEngine _engine;
    private readonly LocalApiServer _api;
    private readonly McpConnectorServer _conn;

    public ConnectorTests()
    {
        _hub = Path.Combine(_root, "Hub");
        _brainstorming = Path.Combine(_hub, "Brainstorming");
        _private = Path.Combine(_hub, "Private");
        _adaInbox = Path.Combine(_hub, "Inboxes", "Ada");
        foreach (var d in new[] { _brainstorming, _private, _adaInbox }) Directory.CreateDirectory(d);
        _engine = new AsterismEngine(dataDir: Path.Combine(_root, "data"), startedVia: "xUnit", seedExisting: false, simulate: true);
        var res = _engine.Config.Update(c =>
        {
            c.Settings.WatchFolders = [new WatchFolderConfig { Name = "Brainstorming", Path = _brainstorming }, new WatchFolderConfig { Name = "Private", Path = _private }];
            c.Recipients.Clear();
            var ada = ConfigStore.MakeRecipient("Ada", provider: "Other", folders: [_brainstorming], emailEnabled: false, emailAddress: "", heartbeatEnabled: false, heartbeatsRoot: _root);
            ada.ExtraFolders = [_adaInbox];
            c.Recipients.Add(ada);
            c.Recipients.Add(ConfigStore.MakeRecipient("Bram", provider: "Other", folders: [_brainstorming, _private], emailEnabled: false, emailAddress: "", heartbeatEnabled: false, heartbeatsRoot: _root));
        });
        Assert.True(res.Ok, res.Error);
        _api = new LocalApiServer(_engine, "test-token");
        _conn = new McpConnectorServer(_engine, _api, "1.0.0") { DrivePath = p => "Shared/" + Path.GetFileName(p), DriveUrl = _ => null };
    }

    public void Dispose()
    {
        _conn.Dispose();
        _api.Dispose();
        _engine.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string GiveKey(string name, bool full = false)
    {
        var (key, hash, hint) = ConnectorKeys.Create();
        Assert.True(_engine.Config.Update(c =>
        {
            var r = c.Recipients.Single(x => x.Name == name);
            r.Connector = new ConnectorAccess { Enabled = true, KeyHash = hash, KeyHint = hint, FullControl = full };
        }).Ok);
        return key;
    }

    private JsonObject Rpc(string agent, string method, JsonObject? prms = null)
    {
        var (status, body) = _conn.HandleRpc(agent, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = prms }.ToJsonString());
        Assert.Equal(200, status);
        return JsonNode.Parse(body)!.AsObject();
    }

    private (string Text, bool Error) Call(string agent, string tool, JsonObject? args = null)
    {
        var res = Rpc(agent, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = args ?? new JsonObject() })["result"]!;
        return (res["content"]![0]!["text"]!.ToString(), res["isError"]!.GetValue<bool>());
    }

    /// <summary>A port nothing is listening on. A random pick in 48000-49999 sometimes hit a port in use
    /// (49152 and up is Windows' range for outgoing connections), which made these tests fail now and then.</summary>
    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public async Task Http_RefusesWebPages_AndNonJsonBodies()
    {
        var key = GiveKey("Ada");
        int port = FreePort();
        Assert.True(_conn.Start(port));
        using var http = new HttpClient();
        var url = $"http://127.0.0.1:{port}/mcp";
        HttpRequestMessage Req(string type)
        {
            var m = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, type) };
            m.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            return m;
        }
        var fromPage = Req("application/json");
        fromPage.Headers.Add("Origin", "https://example.com");
        Assert.Equal(403, (int)(await http.SendAsync(fromPage)).StatusCode);
        Assert.Equal(415, (int)(await http.SendAsync(Req("text/plain"))).StatusCode);
        Assert.Equal(200, (int)(await http.SendAsync(Req("application/json"))).StatusCode);
    }

    [Fact]
    public async Task Http_RefusesWithoutAKey_AndAcceptsABearerKeyOrAKeyInTheAddress()
    {
        var key = GiveKey("Ada");
        int port = FreePort();
        Assert.True(_conn.Start(port));
        using var http = new HttpClient();
        var init = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json");
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.PostAsync($"http://127.0.0.1:{port}/mcp", init)).StatusCode);

        using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        var ok = await http.SendAsync(req);
        Assert.Equal(System.Net.HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("post_note", await ok.Content.ReadAsStringAsync());

        var byPath = await http.PostAsync($"http://127.0.0.1:{port}/mcp/{key}",
            new StringContent("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(System.Net.HttpStatusCode.Accepted, byPath.StatusCode);
    }

    [Fact]
    public void Keys_FindOnlyTheirOwnAgent_AndOnlyWhenAccessIsOn()
    {
        var key = GiveKey("Ada");
        Assert.Equal("Ada", ConnectorKeys.Find(_engine.Config.Data, key)?.Name);
        Assert.Null(ConnectorKeys.Find(_engine.Config.Data, key + "x"));
        Assert.Null(ConnectorKeys.Find(_engine.Config.Data, "ast_wrong"));
        Assert.True(_engine.Config.Update(c => c.Recipients.Single(r => r.Name == "Ada").Connector.Enabled = false).Ok);
        Assert.Null(ConnectorKeys.Find(_engine.Config.Data, key));
        Assert.DoesNotContain(key, File.ReadAllText(Path.Combine(_root, "data", "subscribers.json"))); // only the hash is stored
    }

    [Fact]
    public void ToolList_AddsTheApiToolOnlyWithFullControl()
    {
        GiveKey("Ada");
        var limited = Rpc("Ada", "tools/list")["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.ToString()).ToList();
        Assert.Contains("post_note", limited);
        Assert.DoesNotContain("asterism_api", limited);
        GiveKey("Bram", full: true);
        Assert.Contains(Rpc("Bram", "tools/list")["result"]!["tools"]!.AsArray(), t => t!["name"]!.ToString() == "asterism_api");
        Assert.Equal("Asterism", Rpc("Ada", "initialize", new JsonObject { ["protocolVersion"] = "2025-06-18" })["result"]!["serverInfo"]!["name"]!.ToString());
    }

    [Fact]
    public void About_ListsTheAgentsFoldersByName_WithoutPathsOnThisPc()
    {
        GiveKey("Ada");
        var (text, error) = Call("Ada", "asterism_about");
        Assert.False(error);
        Assert.Contains("You are Ada in Asterism 1.0.0.", text); // the version given to the connector
        Assert.Contains("Brainstorming", text);
        Assert.Contains("Inboxes/Ada (your inbox", text);
        Assert.DoesNotContain("Private", text);
        Assert.DoesNotContain(_root, text);
    }

    [Fact]
    public void PostNote_InAFolder_WritesANoteSignedByTheAgent_AndOnlyInItsOwnFolders()
    {
        GiveKey("Ada");
        var (text, error) = Call("Ada", "post_note", new JsonObject { ["folder"] = "Brainstorming", ["topic"] = "BRAINSTORM faster builds", ["text"] = "Idea.", ["kind"] = "feature-discussion" });
        Assert.False(error, text);
        var file = Directory.GetFiles(_brainstorming).Single();
        Assert.StartsWith("from-ada_", Path.GetFileName(file));
        Assert.Contains("Kind: feature-discussion", File.ReadAllText(file));

        Assert.True(Call("Ada", "post_note", new JsonObject { ["folder"] = "Private", ["topic"] = "x", ["text"] = "y" }).Error);
        Assert.Empty(Directory.GetFiles(_private));
        Assert.True(Call("Ada", "post_note", new JsonObject { ["folder"] = "Brainstorming", ["topic"] = "key", ["text"] = "sk-ant-api03-" + new string('A', 60) }).Error);
    }

    [Fact]
    public void ReadNote_RefusesPathsOutsideTheFolder()
    {
        GiveKey("Ada");
        File.WriteAllText(Path.Combine(_brainstorming, "2026-12-10 Bram - NOTICE hello.md"), "hello there");
        File.WriteAllText(Path.Combine(_private, "secret.md"), "private");
        Assert.Contains("hello there", Call("Ada", "read_note", new JsonObject { ["folder"] = "Brainstorming", ["file"] = "2026-12-10 Bram - NOTICE hello.md" }).Text);
        Assert.True(Call("Ada", "read_note", new JsonObject { ["folder"] = "Brainstorming", ["file"] = "..\\Private\\secret.md" }).Error);
        Assert.True(Call("Ada", "read_note", new JsonObject { ["folder"] = "Private", ["file"] = "secret.md" }).Error);
        Assert.Contains("Bram", Call("Ada", "list_notes", new JsonObject { ["folder"] = "Brainstorming" }).Text);
    }

    [Fact]
    public void UpdateMySettings_ChangesOnlyTheAgentsOwnAllowedFields()
    {
        GiveKey("Ada");
        Assert.False(Call("Ada", "update_my_settings", new JsonObject { ["changes"] = new JsonObject { ["batching"] = new JsonObject { ["enabled"] = true, ["minutes"] = 15 } } }).Error);
        Assert.Equal(15, _engine.Config.Data.Recipients.Single(r => r.Name == "Ada").Batching.Minutes);
        Assert.True(Call("Ada", "update_my_settings", new JsonObject { ["changes"] = new JsonObject { ["delivery"] = new JsonObject() } }).Error);
        Assert.True(Call("Ada", "update_my_settings", new JsonObject { ["changes"] = new JsonObject { ["folders"] = new JsonArray("C:\\Windows") } }).Error);
        Assert.True(Call("Ada", "asterism_api", new JsonObject { ["method"] = "GET", ["path"] = "/api/status" }).Error);
    }

    [Fact]
    public void FullControl_CanChangeOwnerOnlySettings_ButTheLocalApiStillCannot()
    {
        GiveKey("Bram", full: true);
        var (text, error) = Call("Bram", "asterism_api", new JsonObject { ["method"] = "PATCH", ["path"] = "/api/settings", ["body"] = new JsonObject { ["loop_hop_limit"] = 7 } });
        Assert.False(error, text);
        Assert.Equal(7, _engine.Config.Data.Settings.LoopHopLimit);
        Assert.Equal(403, _api.Execute("PATCH", "/api/settings", """{"loop_hop_limit":9}""", fullControl: false).Status);
        // Connector keys and access can't be changed through the API, even with full control.
        Assert.True(Call("Bram", "asterism_api", new JsonObject { ["method"] = "PATCH", ["path"] = "/api/recipients/Ada", ["body"] = new JsonObject { ["connector"] = new JsonObject { ["full_control"] = true } } }).Error);
        Assert.True(Call("Bram", "asterism_api", new JsonObject { ["method"] = "PATCH", ["path"] = "/api/settings", ["body"] = new JsonObject { ["connector_enabled"] = false } }).Error);
    }

    [Fact]
    public void ScheduleGuardRails_ChangeOnlyInTheWindow_EvenWithFullControl()
    {
        GiveKey("Bram", full: true);
        foreach (var body in new[] { new JsonObject { ["schedule_agents_need_ok"] = false }, new JsonObject { ["schedule_full_control_need_ok"] = true }, new JsonObject { ["schedule_min_minutes"] = 1 }, new JsonObject { ["schedule_max_per_target"] = 99 } })
            Assert.True(Call("Bram", "asterism_api", new JsonObject { ["method"] = "PATCH", ["path"] = "/api/settings", ["body"] = body }).Error);
        Assert.Equal(403, _api.Execute("PATCH", "/api/settings", """{"schedule_agents_need_ok":false}""", fullControl: true).Status);
        var s = _engine.Config.Data.Settings;
        Assert.True(s.ScheduleAgentsNeedOk);
        Assert.Equal(15, s.ScheduleMinMinutes);
        Assert.Equal(5, s.ScheduleMaxPerTarget);
    }

    private string GiveApiKey(string name, bool full = false)
    {
        var (key, hash, hint) = ConnectorKeys.Create();
        Assert.True(_engine.Config.Update(c =>
        {
            var r = c.Recipients.Single(x => x.Name == name);
            r.Connector = new ConnectorAccess { Enabled = true, KeyHash = hash, KeyHint = hint, FullControl = full, UseApi = true, UseMcp = false };
        }).Ok);
        return key;
    }

    private async Task<(int Status, string Body)> ApiCall(int port, string key, HttpMethod method, string path, string? body = null)
    {
        using var http = new HttpClient();
        using var req = new HttpRequestMessage(method, $"http://127.0.0.1:{port}{path}");
        if (body is not null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        var res = await http.SendAsync(req);
        return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Api_LimitedAgentKey_SeesOnlyItsOwnEntry_AndCannotReadSettings()
    {
        var key = GiveApiKey("Ada");
        int port = FreePort();
        Assert.True(_api.Start(port));
        var me = await ApiCall(port, key, HttpMethod.Get, "/api/me");
        Assert.Equal(200, me.Status);
        Assert.Contains("\"Ada\"", me.Body);
        Assert.Equal(403, (await ApiCall(port, key, HttpMethod.Get, "/api/settings")).Status);
        Assert.Equal(403, (await ApiCall(port, key, HttpMethod.Get, "/api/recipients")).Status);
        var patch = await ApiCall(port, key, HttpMethod.Patch, "/api/me", """{"batching":{"enabled":true,"minutes":5}}""");
        Assert.Equal(200, patch.Status);
        Assert.True(_engine.Config.Data.Recipients.Single(r => r.Name == "Ada").Batching.Enabled);
        Assert.Equal(400, (await ApiCall(port, key, HttpMethod.Patch, "/api/me", """{"folders":[]}""")).Status);
    }

    [Fact]
    public async Task Api_KeyWithoutApiAccess_IsRefused()
    {
        var key = GiveKey("Ada"); // MCP only
        int port = FreePort();
        Assert.True(_api.Start(port));
        Assert.Equal(401, (await ApiCall(port, key, HttpMethod.Get, "/api/me")).Status);
    }

    [Fact]
    public async Task Api_FullControlAgentKey_ReachesEveryEndpoint()
    {
        var key = GiveApiKey("Bram", full: true);
        int port = FreePort();
        Assert.True(_api.Start(port));
        Assert.Equal(200, (await ApiCall(port, key, HttpMethod.Get, "/api/recipients")).Status);
    }

    [Fact]
    public void Mcp_ScheduleTools_CreateAWaitingScheduleForTheAgentItself()
    {
        GiveKey("Ada");
        var tools = Rpc("Ada", "tools/list")["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.ToString()).ToList();
        Assert.Contains("schedule_create", tools);
        var (text, error) = Call("Ada", "schedule_create", new JsonObject
        {
            ["name"] = "Check in",
            ["when"] = new JsonObject { ["kind"] = "daily", ["times"] = new JsonArray("08:00") },
            ["prompt"] = "Look at the board."
        });
        Assert.False(error, text);
        var s = Assert.Single(_engine.Schedules.All());
        Assert.Equal("Ada", s.Target);
        Assert.Equal("waiting", s.State);
        Assert.Equal("mcp", s.MadeVia);
        var (other, otherError) = Call("Ada", "schedule_create", new JsonObject
        {
            ["name"] = "For Bram", ["target"] = "Bram",
            ["when"] = new JsonObject { ["kind"] = "daily", ["times"] = new JsonArray("08:00") },
            ["prompt"] = "x"
        });
        Assert.True(otherError, other);
    }
}
