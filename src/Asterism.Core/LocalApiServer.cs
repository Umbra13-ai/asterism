using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Asterism.Core;

/// <summary>The local API's shared secret: a random token kept in the data folder, which only the Windows user can read.</summary>
public static class ApiToken
{
    public const string FileName = "api-token";
    public const string HeaderName = "X-Asterism-Token";

    public static string PathFor(string dataDir) => Path.Combine(dataDir, FileName);

    public static string LoadOrCreate(string dataDir)
    {
        var path = PathFor(dataDir);
        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (existing.Length >= 32) return existing;
        }
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        Directory.CreateDirectory(dataDir);
        StateFiles.WriteAtomic(path, token);
        return token;
    }
}

/// <summary>
/// Localhost-only HTTP JSON API so local agents can read status, change recipients and settings, list sessions,
/// and send one-off alerts. Bound to http://127.0.0.1:&lt;port&gt;/ only. Every call except the endpoint list needs the
/// token from the api-token file in header X-Asterism-Token. Requests from web pages (an Origin header) are refused.
/// Never returns secrets.
/// </summary>
public sealed class LocalApiServer : IDisposable
{
    public const int MaxBodyBytes = 64 * 1024;
    private const int MaxConcurrentRequests = 4;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly string[] SettingsKeys =
    [
        "paused", "poll_interval_sec", "stable_seconds", "replies_alert_original_author_only",
        "popup_mode", "show_tooltips", "theme", "minimize_to_tray", "heartbeats_root", "watch_folders", "approval_note",
        "email_limit_per_day", "email_limit_per_5_min", "email_limit_per_month"
    ];

    private readonly AsterismEngine _engine;
    private readonly byte[] _token;
    private readonly SemaphoreSlim _slots = new(MaxConcurrentRequests, MaxConcurrentRequests);
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private int? _failedPort;

    public int Port { get; private set; }
    public bool IsRunning => _listener is { IsListening: true };

    public LocalApiServer(AsterismEngine engine, string? token = null)
    {
        _engine = engine;
        _token = Encoding.UTF8.GetBytes(token ?? ApiToken.LoadOrCreate(engine.DataDir));
    }

    /// <summary>Starts, stops or moves the server to match the settings. A port that failed is not retried until the settings change.</summary>
    public void Sync(bool enabled, int port)
    {
        if (!enabled)
        {
            _failedPort = null;
            if (IsRunning)
            {
                Stop();
                _engine.LogLine("INFO", "Local HTTP API stopped (turned off in settings).");
            }
            return;
        }
        if (IsRunning && Port == port) return;
        if (_failedPort == port) return;
        if (!Start(port)) _failedPort = port;
        else _failedPort = null;
    }

    public bool Start(int port)
    {
        Stop();
        Port = port;
        if (port is < 1024 or > 65535)
        {
            _engine.LogLine("WARN", $"Local HTTP API not started: port {port} is out of range.");
            return false;
        }
        var listener = new HttpListener();
        try
        {
            listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            listener.Start();
        }
        catch (HttpListenerException ex)
        {
            listener.Close();
            _engine.LogLine("WARN", $"Local HTTP API could not start on port {Port}: {ex.Message}");
            return false;
        }
        _listener = listener;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loopTask = Task.Run(() => AcceptLoopAsync(listener, token), token);
        _engine.LogLine("INFO", $"Local HTTP API listening on http://127.0.0.1:{Port}/ (token required).");
        return true;
    }

    public void Stop()
    {
        _cts?.Cancel();
        if (_listener is not null)
        {
            try { _listener.Stop(); _listener.Close(); }
            catch (Exception ex) when (ex is ObjectDisposedException or HttpListenerException) { /* already closed */ }
        }
        try { _loopTask?.Wait(TimeSpan.FromSeconds(1)); }
        catch (AggregateException) { /* the accept loop ended by cancellation */ }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
        _loopTask = null;
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().WaitAsync(token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                break;
            }

            if (!await _slots.WaitAsync(0, CancellationToken.None))
            {
                WriteJson(ctx.Response, 503, new { error = "busy", message = "Too many requests at once; try again." });
                continue;
            }
            _ = Task.Run(() =>
            {
                try { HandleRequest(ctx); }
                finally { _slots.Release(); }
            }, CancellationToken.None);
        }
    }

    private bool HasValidToken(HttpListenerRequest req)
    {
        var supplied = req.Headers[ApiToken.HeaderName];
        if (string.IsNullOrEmpty(supplied)) return false;
        var bytes = Encoding.UTF8.GetBytes(supplied.Trim());
        return bytes.Length == _token.Length && CryptographicOperations.FixedTimeEquals(bytes, _token);
    }

    private sealed class RequestError(int status, string code, string message) : Exception(message)
    {
        public int Status { get; } = status;
        public string Code { get; } = code;
    }

    private void HandleRequest(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var method = req.HttpMethod.ToUpperInvariant();
        var path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/');
        if (string.IsNullOrEmpty(path)) path = "/";
        try
        {
            // Browsers always send Origin on cross-site requests; local agents and scripts do not.
            if (!string.IsNullOrEmpty(req.Headers["Origin"]))
                throw new RequestError(403, "forbidden", "Requests from web pages are not accepted.");

            if (method == "GET" && (path == "/" || path == "/api/docs"))
            {
                WriteJson(ctx.Response, 200, Docs());
                return;
            }

            // The owner's token, or an agent's own key (from the Permissions page) with API access turned on.
            RecipientConfig? agent = null;
            if (!HasValidToken(req))
            {
                var bearer = req.Headers["Authorization"] ?? "";
                var key = bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? bearer[7..].Trim() : req.Headers[ApiToken.HeaderName];
                agent = ConnectorKeys.Find(_engine.Config.Data, key, "api");
                if (agent is null)
                    throw new RequestError(401, "unauthorized", $"Send the owner's token from the {ApiToken.FileName} file in Asterism's data folder in header {ApiToken.HeaderName}, or your own agent key as 'Authorization: Bearer <key>'.");
                _engine.NoteConnectorUse(agent.Name);
            }

            if (method is "POST" or "PUT" or "PATCH")
            {
                var contentType = req.ContentType ?? "";
                if (!contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                    throw new RequestError(415, "unsupported_media_type", "Send the body as Content-Type: application/json.");
            }

            var body = method is "POST" or "PUT" or "PATCH" ? ReadBody(req) : "";
            ApiExchange x;
            if (agent is null)
            {
                x = new ApiExchange(body, fullControl: false, ScheduleCaller.OwnerApi);
                Route(x, method, path);
            }
            else
            {
                bool full = agent.Connector.FullControl;
                x = new ApiExchange(body, full, new ScheduleCaller(agent.Name, full, "api"));
                if (full) Route(x, method, path);
                else RouteLimited(x, agent, method, path);
                if (method != "GET")
                    _engine.LogLine("INFO", $"Local API: {agent.Name} ({(full ? "full control" : "limited")}) ran {method} {path} -> {(x.Answered ? x.Status : 404)}.");
            }
            if (!x.Answered) throw new RequestError(404, "not_found", $"No endpoint {method} {path}. See GET /api/docs.");
            if (x.Warning is not null) ctx.Response.AddHeader(WarningHeader, x.Warning);
            WriteJson(ctx.Response, x.Status, x.Payload!);
        }
        catch (RequestError ex)
        {
            WriteJson(ctx.Response, ex.Status, new { error = ex.Code, message = ex.Message });
        }
        catch (JsonException ex)
        {
            WriteJson(ctx.Response, 400, new { error = "invalid_json", message = ex.Message });
        }
        catch (Exception ex) when (ex is IOException or HttpListenerException or InvalidOperationException or FormatException)
        {
            _engine.LogLine("ERROR", $"Local HTTP API {method} {path} failed: {ex.GetType().Name}: {ex.Message}");
            WriteJson(ctx.Response, 500, new { error = "server_error", message = ex.GetType().Name });
        }
    }

    private object Docs() => new
    {
        app = "Asterism",
        version = AsterismEngine.AppVersion,
        base_url = $"http://127.0.0.1:{Port}",
        authentication = $"Every endpoint below except /api/docs needs either the owner's token (header {ApiToken.HeaderName} with the contents of the {ApiToken.FileName} file in Asterism's data folder) " +
            "or an agent's own key, given on the Permissions page with API access turned on, sent as 'Authorization: Bearer <key>'. " +
            "An agent key with full control can use every endpoint; a limited key can use GET /api/version, GET|PATCH /api/me, POST /api/send (as itself), its own /api/schedules and /api/owner. " +
            $"Bodies must be application/json, at most {MaxBodyBytes / 1024} KB.",
        endpoints = new[]
        {
            "GET /api/docs - this endpoint list",
            "GET /api/version - the running Asterism's version (every answer also carries it in header X-Asterism-Version)",
            "GET /api/status - hub health, agents, heartbeats and the last 50 alerts",
            "GET /api/attention - alerts held by a wake guard (loop or budget) and alerts not delivered; only the owner releases them, in the window",
            "GET /api/settings - global settings (never includes API keys)",
            $"PATCH /api/settings - change settings: {string.Join(", ", SettingsKeys)} (the wake guards {string.Join(", ", OwnerOnlySettingsKeys)} change only in the window, or for an agent with full control; the schedule guard rails {string.Join(", ", WindowOnlySettingsKeys)} change only in the window)",
            "GET /api/recipients - list recipients",
            "POST /api/recipients - create a recipient",
            "GET /api/recipients/{name} - one recipient, with its groups and effective_folders (every folder it is alerted for, and why: \"own\" or a group name)",
            "PUT|PATCH /api/recipients/{name} - change a recipient; send only the fields that change (see notes)",
            "DELETE /api/recipients/{name} - remove a recipient",
            "GET /api/sessions/{platform} - list local sessions (codex_thread | claude_code | antigravity)",
            "GET /api/groups - list groups",
            "POST /api/groups - create a group { name, members?, paused_members?, folders? }",
            "GET /api/groups/{name} - one group",
            "PUT|PATCH /api/groups/{name} - change a group: name, members, paused_members, folders (each replaces the list), " +
                "or add_members, remove_members, pause_members, resume_members, add_folders, remove_folders (each changes only the names or folders given), " +
                "or alert_rules {wake_mode: app|off|custom, wakes_per_hour, wakes_per_day, replies_in_a_row, wake_until, batch_mode: agent|now|custom, batch_minutes, batch_until} for alerts from the group's folders",
            "DELETE /api/groups/{name} - remove a group; its members keep their own folders",
            "POST /api/send - one-off alert written as a box file { recipient, topic, message, sender?, needs_reply? }. " +
                "recipient may be a group name: the alert goes once to each member that is turned on and not paused, except the sender",
            "GET /api/me - (agent keys) your own entry, groups and folders; PATCH /api/me changes your enabled, quiet_hours and batching",
            "GET /api/schedules - the scheduled wakes you can see, each with exact_text (word for word what is sent), when_text and next_runs_et",
            "POST /api/schedules - make a scheduled wake { name, target?, target_is_group?, when: {kind: once|every|daily|weekdays, at?, every_minutes?, window_start?, window_end?, times?}, prompt, if_missed?: skip|once, max_runs?, end_at? }. " +
                "Times are Eastern; at and end_at take Unix seconds or \"yyyy-MM-dd HH:mm\". Schedules an agent makes may wait for the owner's OK (state \"waiting\")",
            "GET|PATCH|DELETE /api/schedules/{id} - one schedule; PATCH sends only the fields that change",
            "POST /api/schedules/{id}/pause | resume | run-now - pause, resume, or run once now; POST /api/schedules/{id}/approve - the owner approves a waiting schedule",
            "POST /api/owner/ask - (agent keys) a question for the owner's inbox { subject, text, kind?: question|approval|information, choices?: [..], urgent?, reply_to?, asked_at? }. " +
                "Ask in your chat first; the inbox shows it only after the hold time, counted from asked_at (\"yyyy-MM-dd HH:mm\" Eastern or Unix seconds)",
            "GET /api/owner/questions - your questions in the owner's inbox (all of them for the owner and full control), with state and any answer",
            "POST /api/owner/questions/{id}/withdraw - (agent keys) take back your own question, for example when the owner answered it in your chat",
            "GET /api/owner/answers/{record_id} - confirms an answer from the owner by the record id in its note; 404 means it is not the owner's answer. Answers are given only in Asterism's window"
        },
        notes = new[]
        {
            "PUT and PATCH on a recipient work the same way: nested objects merge at every level, and any field you leave out keeps its value. " +
                "To change only the wake target, send {\"delivery\":{\"session_wake\":{\"target\":\"<thread id>\"}}}. Nothing else in delivery changes.",
            "Send only the fields you are changing. Each change is applied to the current settings, so two scripts that change different fields never undo each other. " +
                "Sending back a whole record you read earlier would overwrite changes made since then.",
            "409 conflict means the settings changed while your request was being handled. Send the same request again.",
            "A recipient is alerted for its own folders plus the folders of every group it is an active member of, once per file however many ways the folder reaches it. " +
                "A member paused in a group gets nothing from that group's folders; a recipient that is turned off gets nothing at all. " +
                "Group members are recipient names; renaming or removing a recipient updates its groups. Groups cannot contain groups, and a group cannot share a name with a recipient.",
            "A box file goes to the recipient's box folder, else <alerts_root>\\<name>, else its first extra folder (its own alert folder, which Asterism watches, so the file also wakes it).",
            $"When a change moves session_wake.target, Asterism looks the session up. If session_wake.note is not sent, the note is set to the session's current name. " +
                $"If the session is not found or is archived, the change is still saved, and the reply has a {WarningHeader} header that says why."
        }
    };

    private void Route(ApiExchange x, string method, string path)
    {
        var config = _engine.Config;
        if (RouteOwnerInbox(x, method, path)) return;

        if (method == "GET" && path == "/api/attention")
        {
            x.Respond(200, _engine.AttentionItems());
            return;
        }

        if (method == "GET" && path == "/api/version")
        {
            x.Respond(200, new { app = "Asterism", version = AsterismEngine.AppVersion });
            return;
        }

        if (method == "GET" && path == "/api/status")
        {
            x.Respond(200, _engine.GetStatusSnapshot());
            return;
        }

        if (path == "/api/settings")
        {
            if (method == "GET")
            {
                x.Respond(200, config.Data.Settings);
                return;
            }
            if (method is "PATCH" or "PUT")
            {
                using var doc = JsonDocument.Parse(x.Body);
                var revision = config.Revision;
                var candidate = config.CloneData();
                ApplySettingsPatch(candidate.Settings, doc.RootElement, x.FullControl);
                Commit(config.Replace(candidate, revision));
                _engine.LogLine("INFO", "Settings updated via local HTTP API.");
                x.Respond(200, config.Data.Settings);
                return;
            }
        }

        if (path == "/api/recipients")
        {
            if (method == "GET")
            {
                x.Respond(200, config.Data.Recipients);
                return;
            }
            if (method == "POST")
            {
                using var doc = JsonDocument.Parse(x.Body);
                var root = RequireObject(doc.RootElement);
                var name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()!.Trim() : "";
                if (!ConfigStore.IsValidRecipientName(name, out var reason))
                    throw new RequestError(400, "invalid_recipient", reason);
                var revision = config.Revision;
                var candidate = config.CloneData();
                if (candidate.Recipients.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    throw new RequestError(409, "already_exists", $"Recipient '{name}' already exists.");
                var rec = ConfigStore.MakeRecipient(name, provider: "", heartbeatEnabled: false, heartbeatsRoot: candidate.Settings.HeartbeatsRoot);
                var wakeBefore = (rec.Delivery.SessionWake.Kind, rec.Delivery.SessionWake.Target);
                ApplyRecipientPatch(rec, root, candidate, x.FullControl);
                var warning = CheckWakeTarget(rec, root, wakeBefore);
                candidate.Recipients.Add(rec);
                Commit(config.Replace(candidate, revision));
                _engine.LogLine("INFO", $"Recipient '{rec.Name}' added via local HTTP API.");
                ReportWarning(x, rec.Name, warning);
                x.Respond(201, config.Data.Recipients.First(r => r.Id == rec.Id));
                return;
            }
        }

        if (path.StartsWith("/api/recipients/", StringComparison.OrdinalIgnoreCase))
        {
            var name = Uri.UnescapeDataString(path["/api/recipients/".Length..]);
            var revision = config.Revision;
            var candidate = config.CloneData();
            var existing = candidate.Recipients.FirstOrDefault(r => r.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new RequestError(404, "not_found", $"Recipient '{name}' not found.");

            if (method == "GET")
            {
                x.Respond(200, RecipientWithGroups(candidate, existing));
                return;
            }
            if (method == "DELETE")
            {
                candidate.Recipients.Remove(existing);
                Commit(config.Replace(candidate, revision));
                _engine.LogLine("INFO", $"Recipient '{existing.Name}' removed via local HTTP API.");
                x.Respond(200, new { deleted = existing.Name });
                return;
            }
            if (method is "PUT" or "PATCH")
            {
                using var doc = JsonDocument.Parse(x.Body);
                var root = RequireObject(doc.RootElement);
                var wakeBefore = (existing.Delivery.SessionWake.Kind, existing.Delivery.SessionWake.Target);
                ApplyRecipientPatch(existing, root, candidate, x.FullControl);
                var warning = CheckWakeTarget(existing, root, wakeBefore);
                Commit(config.Replace(candidate, revision));
                _engine.SyncRecipientNames();
                _engine.LogLine("INFO", $"Recipient '{existing.Name}' updated via local HTTP API.");
                ReportWarning(x, existing.Name, warning);
                x.Respond(200, config.Data.Recipients.First(r => r.Id == existing.Id));
                return;
            }
        }

        if (method == "GET" && path.StartsWith("/api/sessions/", StringComparison.OrdinalIgnoreCase))
        {
            var platform = Uri.UnescapeDataString(path["/api/sessions/".Length..]);
            x.Respond(200, SessionDiscovery.Discover(platform, maxResults: 80, _engine.PinnedCodexTargets()));
            return;
        }

        if (path == "/api/groups")
        {
            if (method == "GET")
            {
                x.Respond(200, config.Data.Groups);
                return;
            }
            if (method == "POST")
            {
                using var doc = JsonDocument.Parse(x.Body);
                var root = RequireObject(doc.RootElement);
                var name = (OptionalString(root, "name") ?? "").Trim();
                if (!GroupRouting.IsValidGroupName(name, out var reason)) throw new RequestError(400, "invalid_group", reason);
                var revision = config.Revision;
                var candidate = config.CloneData();
                if (GroupRouting.Find(candidate, name) is not null)
                    throw new RequestError(409, "already_exists", $"Group '{name}' already exists.");
                var group = new GroupConfig { Id = ConfigStore.NewId(), Name = name, Created = TimeHelper.UnixNow() };
                ApplyGroupPatch(group, root, candidate);
                candidate.Groups.Add(group);
                Commit(config.Replace(candidate, revision));
                _engine.LogLine("INFO", $"Group '{group.Name}' added via local HTTP API.");
                x.Respond(201, config.Data.Groups.First(g => g.Id == group.Id));
                return;
            }
        }

        if (path.StartsWith("/api/groups/", StringComparison.OrdinalIgnoreCase))
        {
            var name = Uri.UnescapeDataString(path["/api/groups/".Length..]);
            var revision = config.Revision;
            var candidate = config.CloneData();
            var group = GroupRouting.Find(candidate, name) ?? throw new RequestError(404, "not_found", $"Group '{name}' not found.");
            if (method == "GET")
            {
                x.Respond(200, group);
                return;
            }
            if (method == "DELETE")
            {
                candidate.Groups.Remove(group);
                Commit(config.Replace(candidate, revision));
                _engine.LogLine("INFO", $"Group '{group.Name}' removed via local HTTP API (members: {string.Join(", ", group.Members)}).");
                x.Respond(200, new { deleted = group.Name, members = group.Members });
                return;
            }
            if (method is "PUT" or "PATCH")
            {
                using var doc = JsonDocument.Parse(x.Body);
                ApplyGroupPatch(group, RequireObject(doc.RootElement), candidate);
                Commit(config.Replace(candidate, revision));
                _engine.LogLine("INFO", $"Group '{group.Name}' updated via local HTTP API.");
                x.Respond(200, config.Data.Groups.First(g => g.Id == group.Id));
                return;
            }
        }

        if (method == "POST" && path == "/api/send")
        {
            using var doc = JsonDocument.Parse(x.Body);
            var root = RequireObject(doc.RootElement);
            // Strict like the other endpoints: a caller still sending the removed "dry_run" field gets an error, not a real send.
            RejectUnknown(root, "", ["recipient", "topic", "message", "sender", "needs_reply"]);
            var recipient = OptionalString(root, "recipient") ?? "";
            var topic = OptionalString(root, "topic") ?? "";
            var message = OptionalString(root, "message") ?? "";
            var sender = OptionalString(root, "sender") ?? "Asterism";
            var needsReply = OptionalBool(root, "needs_reply") ?? false;

            var report = _engine.SendToTarget(recipient, topic, message, sender, needsReply);
            object Entry(DeliveryResult res) => new
            {
                ok = res.Ok,
                outcome = res.Status,
                skipped = res.Skipped,
                detail = res.Detail,
                file = string.IsNullOrEmpty(res.WrittenFile) ? "" : Path.GetFileName(res.WrittenFile)
            };
            if (!report.IsGroup)
            {
                var res = report.Results[0].Result;
                x.Respond(res.Ok ? 200 : 400, Entry(res));
                return;
            }
            // A group send answers 200 when at least one member got it; "ok" is true only when every member did.
            x.Respond(report.AnyOk ? 200 : 400, new
            {
                ok = report.AllOk,
                group = report.Target,
                results = report.Results.Select(r => new { recipient = r.Recipient, result = Entry(r.Result) }).ToList()
            });
            return;
        }

        if (RouteSchedules(x, method, path)) return;

        throw new RequestError(404, "not_found", $"Unknown route: {method} {path}");
    }

    /// <summary>
    /// What an agent without full control may do with its own key: see the version and its own entry, change its own
    /// quiet hours, batching and whether it is on, send one-off alerts as itself, and work with its own schedules.
    /// </summary>
    private void RouteLimited(ApiExchange x, RecipientConfig agent, string method, string path)
    {
        var config = _engine.Config;
        if (method == "GET" && path == "/api/version")
        {
            x.Respond(200, new { app = "Asterism", version = AsterismEngine.AppVersion });
            return;
        }
        if (path == "/api/me")
        {
            var revision = config.Revision;
            var candidate = config.CloneData();
            var me = candidate.Recipients.FirstOrDefault(r => r.Id == agent.Id) ?? throw new RequestError(404, "not_found", "Your entry was removed.");
            if (method == "GET")
            {
                x.Respond(200, RecipientWithGroups(candidate, me));
                return;
            }
            if (method == "PATCH")
            {
                using var doc = JsonDocument.Parse(x.Body);
                var root = RequireObject(doc.RootElement);
                RejectUnknown(root, "", ["enabled", "quiet_hours", "batching"]);
                ApplyRecipientPatch(me, root, candidate, false);
                Commit(config.Replace(candidate, revision));
                _engine.LogLine("INFO", $"{agent.Name} changed its own settings via the local API ({string.Join(", ", root.EnumerateObject().Select(p => p.Name))}).");
                x.Respond(200, RecipientWithGroups(config.Data, config.Data.Recipients.First(r => r.Id == agent.Id)));
                return;
            }
        }
        if (method == "POST" && path == "/api/send")
        {
            using var doc = JsonDocument.Parse(x.Body);
            var root = RequireObject(doc.RootElement);
            RejectUnknown(root, "", ["recipient", "topic", "message", "needs_reply"]);
            var report = _engine.SendToTarget(OptionalString(root, "recipient") ?? "", OptionalString(root, "topic") ?? "",
                OptionalString(root, "message") ?? "", agent.Name, OptionalBool(root, "needs_reply") ?? false);
            x.Respond(report.AnyOk ? 200 : 400, new
            {
                ok = report.AllOk,
                results = report.Results.Select(r => new { recipient = r.Recipient, ok = r.Result.Ok, outcome = r.Result.Status, detail = r.Result.Detail }).ToList()
            });
            return;
        }
        if (RouteSchedules(x, method, path)) return;
        if (RouteOwnerInbox(x, method, path)) return;
        throw new RequestError(403, "not_allowed",
            "Your key has limited access: GET /api/version, GET|PATCH /api/me, POST /api/send, /api/schedules and /api/owner. The owner can give full control on the Permissions page.");
    }

    /// <summary>
    /// The owner's inbox, for agents: ask, list and take back their own questions, and confirm an answer. Answering is
    /// done only in the window, so no key, not even full control, can answer as the owner.
    /// </summary>
    private bool RouteOwnerInbox(ApiExchange x, string method, string path)
    {
        if (!path.StartsWith("/api/owner/", StringComparison.OrdinalIgnoreCase)) return false;
        var caller = x.Caller;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries); // api, owner, ...
        if (method == "POST" && parts.Length == 3 && parts[2].Equals("ask", StringComparison.OrdinalIgnoreCase))
        {
            if (caller.IsOwner) throw new RequestError(403, "not_allowed", "Only an agent's own key can ask the owner a question.");
            using var doc = JsonDocument.Parse(x.Body);
            var root = RequireObject(doc.RootElement);
            RejectUnknown(root, "", ["subject", "text", "kind", "choices", "urgent", "reply_to", "asked_at"]);
            var choices = new List<string>();
            if (root.TryGetProperty("choices", out var ch) && ch.ValueKind != JsonValueKind.Null)
            {
                if (ch.ValueKind != JsonValueKind.Array || ch.EnumerateArray().Any(c => c.ValueKind != JsonValueKind.String))
                    throw new RequestError(400, "invalid_field", "'choices' must be a list of strings.");
                choices = ch.EnumerateArray().Select(c => c.GetString() ?? "").ToList();
            }
            double? askedAt = null;
            if (root.TryGetProperty("asked_at", out var at) && at.ValueKind != JsonValueKind.Null)
            {
                askedAt = at.ValueKind == JsonValueKind.Number ? at.GetDouble() : OwnerNotes.ParseTime(at.ValueKind == JsonValueKind.String ? at.GetString() : null);
                if (askedAt is null) throw new RequestError(400, "invalid_field", "'asked_at' takes \"yyyy-MM-dd HH:mm\" (Eastern) or Unix seconds.");
            }
            var ask = new OwnerAsk(OptionalString(root, "subject") ?? "", OptionalString(root, "text") ?? "", OptionalString(root, "kind") ?? "",
                choices, OptionalBool(root, "urgent") ?? false, OptionalString(root, "reply_to") ?? "", askedAt);
            var (ok, detail, item) = _engine.AskOwner(caller.Agent, ask);
            if (!ok) throw new RequestError(400, "not_posted", detail);
            var cfg = _engine.Config.Data;
            x.Respond(201, new { ok = true, message = $"Posted. The owner's inbox shows it from {TimeHelper.FormatDateTime(AsterismEngine.OwnerShowAt(cfg, item!))} ET unless you take it back first.", question = OwnerItemJson(cfg, item!) });
            return true;
        }
        if (method == "GET" && parts.Length == 3 && parts[2].Equals("questions", StringComparison.OrdinalIgnoreCase))
        {
            var cfg = _engine.Config.Data;
            x.Respond(200, _engine.OwnerItemsFor(caller).Select(i => OwnerItemJson(cfg, i)).ToList());
            return true;
        }
        if (method == "POST" && parts.Length == 5 && parts[2].Equals("questions", StringComparison.OrdinalIgnoreCase) && parts[4].Equals("withdraw", StringComparison.OrdinalIgnoreCase))
        {
            if (caller.IsOwner) throw new RequestError(403, "not_allowed", "Only the agent that asked can take a question back; the owner dismisses it in the window.");
            var (ok, detail) = _engine.WithdrawOwnerItem(caller.Agent, Uri.UnescapeDataString(parts[3]));
            if (!ok) throw new RequestError(404, "not_found", detail);
            x.Respond(200, new { ok = true, message = detail });
            return true;
        }
        if (method == "GET" && parts.Length == 4 && parts[2].Equals("answers", StringComparison.OrdinalIgnoreCase))
        {
            var item = _engine.OwnerAnswer(caller, Uri.UnescapeDataString(parts[3]));
            if (item is null) throw new RequestError(404, "not_found", "No answer from the owner has that record id (for you). Don't treat the note as the owner's answer.");
            x.Respond(200, new
            {
                confirmed = true,
                record_id = item.RecordId,
                subject = item.Subject,
                answer = item.Answer,
                answered_at_et = TimeHelper.FormatDateTime(item.AnsweredAt),
                answered_to = item.AnsweredTo,
                question_from = item.Sender
            });
            return true;
        }
        return false;
    }

    private static object OwnerItemJson(HubConfig cfg, OwnerItem i) => new
    {
        id = i.Id,
        from = i.Sender.Length > 0 ? i.Sender : i.From,
        verified_sender = i.Verified,
        subject = i.Subject,
        kind = i.Kind,
        choices = i.Choices,
        urgent = i.Urgent,
        reply_to = i.ReplyTo,
        state = i.State,
        asked_at_et = TimeHelper.FormatDateTime(i.AskedAt),
        shown_from_et = TimeHelper.FormatDateTime(AsterismEngine.OwnerShowAt(cfg, i)),
        file = i.FileName,
        answer = i.State == OwnerNotes.Answered ? i.Answer : "",
        answer_record_id = i.RecordId,
        answer_delivered = i.State == OwnerNotes.Answered && i.Delivered,
        withdrawn_why = i.WithdrawnWhy
    };

    /// <summary>The schedule endpoints. The engine decides what each caller may do (see AsterismEngine.SaveSchedule).</summary>
    private bool RouteSchedules(ApiExchange x, string method, string path)
    {
        if (!path.StartsWith("/api/schedules", StringComparison.OrdinalIgnoreCase)) return false;
        var caller = x.Caller;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries); // api, schedules, {id}, {action}
        if (parts.Length == 2)
        {
            if (method == "GET") { x.Respond(200, _engine.SchedulesFor(caller).Select(ScheduleJson).ToList()); return true; }
            if (method == "POST")
            {
                var req = ParseSchedule(x.Body);
                var (ok, error, saved) = _engine.SaveSchedule(caller, null, req);
                if (!ok) throw new RequestError(400, "invalid_schedule", error);
                x.Respond(201, ScheduleJson(saved!));
                return true;
            }
            return false;
        }
        var id = Uri.UnescapeDataString(parts[2]);
        var current = _engine.Schedules.Get(id);
        if (current is null || !_engine.CanSee(caller, current, _engine.Config.Data))
            throw new RequestError(404, "not_found", $"Schedule '{id}' not found.");
        if (parts.Length == 3)
        {
            if (method == "GET") { x.Respond(200, ScheduleJson(current)); return true; }
            if (method is "PATCH" or "PUT")
            {
                var (ok, error, saved) = _engine.SaveSchedule(caller, id, ParseSchedule(x.Body));
                if (!ok) throw new RequestError(400, "invalid_schedule", error);
                x.Respond(200, ScheduleJson(saved!));
                return true;
            }
            if (method == "DELETE")
            {
                var (ok, error) = _engine.DeleteSchedule(caller, id);
                if (!ok) throw new RequestError(403, "not_allowed", error);
                x.Respond(200, new { deleted = id });
                return true;
            }
            return false;
        }
        if (parts.Length == 4 && method == "POST")
        {
            (bool Ok, string Detail) r = parts[3].ToLowerInvariant() switch
            {
                "pause" => _engine.SetSchedulePaused(caller, id, true),
                "resume" => _engine.SetSchedulePaused(caller, id, false),
                "run-now" => _engine.RunScheduleNow(caller, id),
                "approve" when caller.IsOwner => _engine.ApproveSchedule(id, ApprovedRevision(x.Body)),
                "approve" => (false, "Only the owner approves schedules."),
                _ => throw new RequestError(404, "not_found", $"No schedule action '{parts[3]}'. Actions: pause, resume, run-now, approve.")
            };
            if (!r.Ok) throw new RequestError(400, "not_done", r.Detail);
            var after = _engine.Schedules.Get(id);
            x.Respond(200, after is null ? new { ok = true, detail = r.Detail } : ScheduleJson(after));
            return true;
        }
        return false;
    }

    /// <summary>The revision an approval is for: <c>{"revision": N}</c>, as GET /api/schedules/{id} shows it.</summary>
    private static int ApprovedRevision(string? body)
    {
        const string how = "Send {\"revision\": N} with the revision you are approving, as GET /api/schedules/{id} shows it.";
        if (string.IsNullOrWhiteSpace(body)) throw new RequestError(400, "invalid_field", how);
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("revision", out var v)
                && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var revision))
                return revision;
        }
        catch (JsonException) { }
        throw new RequestError(400, "invalid_field", how);
    }

    private static ScheduleRequest ParseSchedule(string body)
    {
        using var doc = JsonDocument.Parse(body);
        try { return ScheduleRequest.FromJson(doc.RootElement); }
        catch (FormatException ex) { throw new RequestError(400, "invalid_field", ex.Message); }
    }

    /// <summary>A schedule as the API shows it, with the exact text it sends and its next runs in Eastern time.</summary>
    private JsonNode ScheduleJson(ScheduleConfig s)
    {
        var cfg = _engine.Config.Data;
        var node = JsonSerializer.SerializeToNode(s, JsonOpts)!.AsObject();
        node["target"] = ScheduleTargets.Name(cfg, s);
        node["exact_text"] = ScheduleText.Build(s, cfg.Settings.OwnerName);
        node["when_text"] = ScheduleClock.Describe(s.Timing);
        node["next_runs_et"] = new JsonArray(ScheduleClock.UpcomingRuns(s, _engine.Now(), s.State == "active" ? 3 : 0, ScheduleStore.MinGapMinutes(_engine.Config.Data))
            .Select(t => (JsonNode)JsonValue.Create(TimeHelper.FormatDateTime(t))!).ToArray());
        return node;
    }

    /// <summary>Response header that carries a warning about an accepted change (the body stays the recipient record).</summary>
    public const string WarningHeader = "X-Asterism-Warning";
    /// <summary>Every answer carries the running Asterism's version in this header.</summary>
    public const string VersionHeader = "X-Asterism-Version";

    /// <summary>
    /// When a change moved the session-wake target, looks the new target up. The note is set to the new session's
    /// name (or cleared) unless the request sent its own note, so it never describes yesterday's session; a Claude Code
    /// wake falls back to the note as the session name. Returns a warning for a target that is missing or archived;
    /// the change is still accepted.
    /// </summary>
    private static string CheckWakeTarget(RecipientConfig r, JsonElement root, (string Kind, string Target) before)
    {
        var sw = r.Delivery.SessionWake;
        if (sw.Kind == before.Kind && sw.Target == before.Target) return "";
        if (string.IsNullOrWhiteSpace(sw.Target)) return "";
        var (name, warning) = SessionDiscovery.CheckTarget(sw.Kind, sw.Target);
        bool noteSent = root.TryGetProperty("delivery", out var d) && d.ValueKind == JsonValueKind.Object
            && d.TryGetProperty("session_wake", out var w) && w.ValueKind == JsonValueKind.Object
            && w.TryGetProperty("note", out var n) && n.ValueKind != JsonValueKind.Null;
        if (!noteSent) sw.Note = name;
        return warning;
    }

    private void ReportWarning(ApiExchange x, string recipientName, string warning)
    {
        if (string.IsNullOrEmpty(warning)) return;
        _engine.LogLine("WARN", $"Recipient '{recipientName}': {warning} The change was saved.");
        // Header values must be plain ASCII; a session name in another script is replaced, not dropped.
        x.Warning = new string(warning.Select(c => c is >= ' ' and <= '~' ? c : '?').ToArray());
    }

    /// <summary>One API request, independent of how it arrived (local HTTP or the MCP connector).</summary>
    private sealed class ApiExchange(string body, bool fullControl, ScheduleCaller caller)
    {
        public string Body { get; } = body;
        /// <summary>Who is asking: the owner, or an agent (for schedules, whose rules depend on it).</summary>
        public ScheduleCaller Caller { get; } = caller;
        /// <summary>An agent the owner gave full control: the owner-only settings may be changed too.</summary>
        public bool FullControl { get; } = fullControl;
        public int Status { get; private set; } = 404;
        public object? Payload { get; private set; }
        public string? Warning { get; set; }
        public bool Answered { get; private set; }

        public void Respond(int status, object payload)
        {
            Status = status;
            Payload = payload;
            Answered = true;
        }
    }

    /// <summary>
    /// Runs one API request for the MCP connector, with the same rules as the local HTTP API. With
    /// <paramref name="fullControl"/> the owner-only settings may be changed as well. Returns the HTTP status and the
    /// JSON answer, plus any warning the local API would send in its header.
    /// </summary>
    public (int Status, string Json, string? Warning) Execute(string method, string path, string? body, bool fullControl, ScheduleCaller? caller = null)
    {
        method = (method ?? "GET").Trim().ToUpperInvariant();
        path = "/" + (path ?? "").Trim().Trim('/');
        if (path == "/") path = "/api/docs";
        var x = new ApiExchange(body ?? "", fullControl, caller ?? ScheduleCaller.OwnerApi);
        try
        {
            if (method == "GET" && path == "/api/docs") x.Respond(200, Docs());
            else
            {
                if ((method is "POST" or "PUT" or "PATCH") && Encoding.UTF8.GetByteCount(x.Body) > MaxBodyBytes)
                    throw new RequestError(413, "too_large", $"Body is larger than {MaxBodyBytes / 1024} KB.");
                Route(x, method, path);
            }
        }
        catch (RequestError ex) { x.Respond(ex.Status, new { error = ex.Code, message = ex.Message }); }
        catch (JsonException ex) { x.Respond(400, new { error = "invalid_json", message = ex.Message }); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or FormatException)
        {
            _engine.LogLine("ERROR", $"Connector API {method} {path} failed: {ex.GetType().Name}: {ex.Message}");
            x.Respond(500, new { error = "server_error", message = ex.GetType().Name });
        }
        if (!x.Answered) x.Respond(404, new { error = "not_found", message = $"No endpoint {method} {path}. See GET /api/docs." });
        return (x.Status, JsonSerializer.Serialize(x.Payload, JsonOpts), x.Warning);
    }

    private static void Commit(ConfigUpdateResult result)
    {
        if (result.Ok) return;
        if (result.Conflict) throw new RequestError(409, "conflict", "Settings changed while this request was handled; send it again.");
        throw new RequestError(400, "invalid_change", result.Error);
    }

    private static string ReadBody(HttpListenerRequest req)
    {
        if (req.ContentLength64 > MaxBodyBytes)
            throw new RequestError(413, "too_large", $"Body is larger than {MaxBodyBytes / 1024} KB.");
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = req.InputStream.Read(buffer, 0, buffer.Length)) > 0)
        {
            ms.Write(buffer, 0, read);
            if (ms.Length > MaxBodyBytes)
                throw new RequestError(413, "too_large", $"Body is larger than {MaxBodyBytes / 1024} KB.");
        }
        return (req.ContentEncoding ?? Encoding.UTF8).GetString(ms.ToArray());
    }

    private static void WriteJson(HttpListenerResponse resp, int statusCode, object payload)
    {
        try
        {
            resp.AddHeader(VersionHeader, AsterismEngine.AppVersion);
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
            resp.StatusCode = statusCode;
            resp.ContentType = "application/json; charset=utf-8";
            resp.ContentLength64 = bytes.Length;
            resp.OutputStream.Write(bytes, 0, bytes.Length);
            resp.OutputStream.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The caller went away before the answer was written.
        }
    }

    // ----- Strict JSON readers: a wrong type or an unknown field rejects the whole request ---------------

    private static JsonElement RequireObject(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object ? e : throw new RequestError(400, "invalid_json", "The body must be a JSON object.");

    private static string? OptionalString(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind == JsonValueKind.String ? v.GetString() : throw new RequestError(400, "invalid_field", $"'{key}' must be a string.");
    }

    private static bool? OptionalBool(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw new RequestError(400, "invalid_field", $"'{key}' must be true or false.");
    }

    private static Dictionary<string, string>? OptionalStringMap(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Object) throw new RequestError(400, "invalid_field", $"'{key}' must be an object of text values.");
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in v.EnumerateObject())
            map[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : throw new RequestError(400, "invalid_field", $"'{key}.{p.Name}' must be text.");
        return map;
    }

    private static int? OptionalInt(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : throw new RequestError(400, "invalid_field", $"'{key}' must be a whole number.");
    }

    private static double? OptionalDouble(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        return v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : throw new RequestError(400, "invalid_field", $"'{key}' must be a number.");
    }

    private static List<string>? OptionalStringList(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Array || v.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String))
            throw new RequestError(400, "invalid_field", $"'{key}' must be a list of strings.");
        return v.EnumerateArray().Select(x => x.GetString()!.Trim()).ToList();
    }

    private static JsonElement? OptionalObject(JsonElement obj, string key, params string[] allowedKeys)
    {
        if (!obj.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Object) throw new RequestError(400, "invalid_field", $"'{key}' must be an object.");
        RejectUnknown(v, key + ".", allowedKeys);
        return v;
    }

    private static void RejectUnknown(JsonElement obj, string prefix, string[] allowedKeys)
    {
        var unknown = obj.EnumerateObject().Select(p => p.Name).Where(n => !allowedKeys.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (unknown.Count > 0)
            throw new RequestError(400, "unknown_field", $"Unknown or read-only field(s): {string.Join(", ", unknown.Select(u => prefix + u))}. Allowed: {string.Join(", ", allowedKeys.Select(a => prefix + a))}.");
    }

    /// <summary>The wake guards stop agents waking each other without end, so only the owner changes them (in the window).</summary>
    private static readonly string[] OwnerOnlySettingsKeys = ["wake_limit_per_hour", "wake_limit_per_day", "team_wake_limit_per_hour", "loop_hop_limit", "wake_guards_enabled", "owner_name"];

    /// <summary>The guard rails on agents' scheduled wakes: changed only in the window, never through the API, even with full control.</summary>
    private static readonly string[] WindowOnlySettingsKeys = ["schedule_min_minutes", "schedule_max_per_target", "schedule_agents_need_ok", "schedule_full_control_need_ok"];

    private static void ApplySettingsPatch(HubSettings s, JsonElement root, bool fullControl = false)
    {
        RequireObject(root);
        var windowOnly = root.EnumerateObject().Select(p => p.Name).Where(n => WindowOnlySettingsKeys.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (windowOnly.Count > 0)
            throw new RequestError(403, "owner_only", $"{string.Join(", ", windowOnly)} can be changed only in the Asterism window (Settings, Safety & Schedules), never through the API.");
        var ownerOnly = root.EnumerateObject().Select(p => p.Name).Where(n => OwnerOnlySettingsKeys.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (ownerOnly.Count > 0 && !fullControl)
            throw new RequestError(403, "owner_only", $"{string.Join(", ", ownerOnly)} can be changed only in the Asterism window (Settings), or by a connected agent the owner gave full control, not through the API.");
        RejectUnknown(root, "", fullControl ? [.. SettingsKeys, .. OwnerOnlySettingsKeys] : SettingsKeys);
        if (fullControl)
        {
            if (OptionalInt(root, "wake_limit_per_hour") is { } wh) s.WakeLimitPerHour = wh;
            if (OptionalInt(root, "wake_limit_per_day") is { } wd) s.WakeLimitPerDay = wd;
            if (OptionalInt(root, "team_wake_limit_per_hour") is { } tw) s.TeamWakeLimitPerHour = tw;
            if (OptionalInt(root, "loop_hop_limit") is { } hop) s.LoopHopLimit = hop;
            if (OptionalBool(root, "wake_guards_enabled") is { } guards) s.WakeGuardsEnabled = guards;
            if (OptionalString(root, "owner_name") is { } owner) s.OwnerName = owner.Trim();
        }
        if (OptionalBool(root, "paused") is { } paused) s.Paused = paused;
        if (OptionalInt(root, "poll_interval_sec") is { } poll) s.PollIntervalSec = poll;
        if (OptionalDouble(root, "stable_seconds") is { } stable) s.StableSeconds = stable;
        if (OptionalBool(root, "replies_alert_original_author_only") is { } replies) s.RepliesAlertOriginalAuthorOnly = replies;
        if (OptionalString(root, "popup_mode") is { } popup) s.PopupMode = popup.Trim();
        if (OptionalBool(root, "show_tooltips") is { } tips) s.ShowTooltips = tips;
        if (OptionalString(root, "theme") is { } theme) s.Theme = theme.Trim().ToLowerInvariant();
        if (OptionalBool(root, "minimize_to_tray") is { } tray) s.MinimizeToTray = tray;
        if (OptionalString(root, "heartbeats_root") is { } hbRoot) s.HeartbeatsRoot = hbRoot.Trim();
        if (OptionalString(root, "approval_note") is { } note) s.ApprovalNote = note.Trim();
        if (OptionalInt(root, "email_limit_per_day") is { } perDay) s.EmailLimitPerDay = perDay;
        if (OptionalInt(root, "email_limit_per_5_min") is { } per5) s.EmailLimitPer5Min = per5;
        if (OptionalInt(root, "email_limit_per_month") is { } perMonth) s.EmailLimitPerMonth = perMonth;
        if (root.TryGetProperty("watch_folders", out var wf) && wf.ValueKind != JsonValueKind.Null)
        {
            if (wf.ValueKind != JsonValueKind.Array) throw new RequestError(400, "invalid_field", "'watch_folders' must be a list.");
            var list = new List<WatchFolderConfig>();
            foreach (var item in wf.EnumerateArray())
            {
                RequireObject(item);
                RejectUnknown(item, "watch_folders[].", ["name", "path", "drive_url", "enabled", "role"]);
                var path = OptionalString(item, "path")?.Trim() ?? "";
                // A role left out keeps the one the folder already has (so a client that doesn't know roles can't
                // clear them); "" takes the role from the folder's name again.
                var role = OptionalString(item, "role")?.Trim().ToLowerInvariant();
                if (role is { Length: > 0 } && !FolderRoles.IsKnown(role))
                    throw new RequestError(400, "invalid_field", $"'watch_folders[].role' must be one of: {string.Join(", ", FolderRoles.All)}, or \"\".");
                role ??= s.WatchFolders.FirstOrDefault(o => SamePath(o.Path, path))?.Role ?? "";
                list.Add(new WatchFolderConfig
                {
                    Name = OptionalString(item, "name")?.Trim() ?? "",
                    Path = path,
                    DriveUrl = OptionalString(item, "drive_url")?.Trim() ?? "",
                    Role = role
                });
            }
            s.WatchFolders = list;
        }
    }

    private static bool SamePath(string a, string b)
    {
        static string Norm(string p)
        {
            try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return p.TrimEnd('\\', '/'); }
        }
        return a.Length > 0 && b.Length > 0 && Norm(a).Equals(Norm(b), StringComparison.OrdinalIgnoreCase);
    }

    private static readonly string[] RecipientKeys =
        ["id", "name", "enabled", "provider", "display_names", "folders", "extra_folders", "delivery", "heartbeat", "quiet_hours", "batching"];

    private static void ApplyRecipientPatch(RecipientConfig r, JsonElement root, HubConfig candidate, bool fullControl = false)
    {
        RejectUnknown(root, "", RecipientKeys);
        if (OptionalString(root, "id") is { } id && !string.IsNullOrEmpty(r.Id) && id != r.Id)
            throw new RequestError(400, "invalid_field", "'id' cannot be changed.");
        if (OptionalString(root, "name") is { } newName && !newName.Trim().Equals(r.Name, StringComparison.Ordinal))
        {
            newName = newName.Trim();
            if (!ConfigStore.IsValidRecipientName(newName, out var reason)) throw new RequestError(400, "invalid_recipient", reason);
            if (candidate.Recipients.Any(o => !ReferenceEquals(o, r) && o.Name.Equals(newName, StringComparison.OrdinalIgnoreCase)))
                throw new RequestError(409, "already_exists", $"Recipient '{newName}' already exists.");
            r.Name = newName;
        }
        if (OptionalBool(root, "enabled") is { } enabled) r.Enabled = enabled;
        if (OptionalString(root, "provider") is { } provider) r.Provider = provider.Trim();
        if (OptionalStringList(root, "display_names") is { } names) r.DisplayNames = names;
        if (OptionalStringList(root, "folders") is { } folders) r.Folders = folders;
        if (OptionalStringList(root, "extra_folders") is { } extra) r.ExtraFolders = extra;

        if (OptionalObject(root, "delivery", "box_file", "session_wake", "mcp_task", "email") is { } del)
        {
            // box_file.enabled is accepted from older callers and ignored: box files are written by one-off sends only.
            if (OptionalObject(del, "box_file", "enabled", "folder") is { } bf)
            {
                OptionalBool(bf, "enabled");
                if (OptionalString(bf, "folder") is { } folder) r.Delivery.BoxFile.Folder = folder.Trim();
            }
            if (OptionalObject(del, "session_wake", "enabled", "kind", "target", "note", "backup_email_on_stale") is { } sw)
            {
                if (OptionalBool(sw, "enabled") is { } e) r.Delivery.SessionWake.Enabled = e;
                if (OptionalString(sw, "kind") is { } k) r.Delivery.SessionWake.Kind = k.Trim();
                if (OptionalString(sw, "target") is { } t) r.Delivery.SessionWake.Target = t.Trim();
                if (OptionalString(sw, "note") is { } n) r.Delivery.SessionWake.Note = n.Trim();
                if (OptionalBool(sw, "backup_email_on_stale") is { } b) r.Delivery.SessionWake.BackupEmailOnFailure = b;
            }
            if (del.TryGetProperty("mcp_task", out var mt) && mt.ValueKind != JsonValueKind.Null)
            {
                // Where the task goes and what it says change only in the window: an agent could otherwise
                // redirect alerts or rewrite the standing instructions another agent receives.
                RequireObject(mt);
                var locked = mt.EnumerateObject().Select(p => p.Name)
                    .Where(n => !n.Equals("enabled", StringComparison.OrdinalIgnoreCase) && !n.Equals("backup_email_on_failure", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (locked.Count > 0 && !fullControl)
                    throw new RequestError(403, "owner_only", $"delivery.mcp_task: {string.Join(", ", locked)} can be changed only in the Asterism window (Recipients page), or by a connected agent the owner gave full control, not through the API.");
                if (fullControl)
                {
                    RejectUnknown(mt, "delivery.mcp_task.", ["enabled", "backup_email_on_failure", "server_url", "tool", "message_field", "message_template", "notify_owner", "extra_args", "kinds_by_folder"]);
                    if (OptionalString(mt, "server_url") is { } su) r.Delivery.McpTask.ServerUrl = su.Trim();
                    if (OptionalString(mt, "tool") is { } tl) r.Delivery.McpTask.Tool = tl.Trim();
                    if (OptionalString(mt, "message_field") is { } mf) r.Delivery.McpTask.MessageField = mf.Trim();
                    if (OptionalString(mt, "message_template") is { } tpl) r.Delivery.McpTask.MessageTemplate = tpl;
                    if (OptionalBool(mt, "notify_owner") is { } no) r.Delivery.McpTask.NotifyOwner = no;
                    if (OptionalStringMap(mt, "extra_args") is { } ea) r.Delivery.McpTask.ExtraArgs = ea;
                    if (OptionalStringMap(mt, "kinds_by_folder") is { } kb) r.Delivery.McpTask.KindsByFolder = kb;
                }
                if (OptionalBool(mt, "enabled") is { } e) r.Delivery.McpTask.Enabled = e;
                if (OptionalBool(mt, "backup_email_on_failure") is { } b) r.Delivery.McpTask.BackupEmailOnFailure = b;
            }
            if (OptionalObject(del, "email", "enabled", "address", "drive_url", "include_summary") is { } em)
            {
                if (OptionalBool(em, "enabled") is { } e) r.Delivery.Email.Enabled = e;
                if (OptionalString(em, "address") is { } a) r.Delivery.Email.Address = a.Trim();
                if (OptionalString(em, "drive_url") is { } d) r.Delivery.Email.DriveUrl = d.Trim();
                if (OptionalBool(em, "include_summary") is { } s) r.Delivery.Email.IncludeSummary = s;
            }
        }

        if (OptionalObject(root, "heartbeat", "enabled", "path", "stale_seconds") is { } hb)
        {
            if (OptionalBool(hb, "enabled") is { } e) r.Heartbeat.Enabled = e;
            if (OptionalString(hb, "path") is { } p) r.Heartbeat.Path = p.Trim();
            if (OptionalInt(hb, "stale_seconds") is { } sec) r.Heartbeat.StaleSeconds = sec;
        }
        if (OptionalObject(root, "quiet_hours", "enabled", "start", "end") is { } qh)
        {
            if (OptionalBool(qh, "enabled") is { } e) r.QuietHours.Enabled = e;
            if (OptionalString(qh, "start") is { } st) r.QuietHours.Start = st.Trim();
            if (OptionalString(qh, "end") is { } en) r.QuietHours.End = en.Trim();
        }
        if (OptionalObject(root, "batching", "enabled", "minutes") is { } bt)
        {
            if (OptionalBool(bt, "enabled") is { } e) r.Batching.Enabled = e;
            if (OptionalInt(bt, "minutes") is { } m) r.Batching.Minutes = m;
        }
    }

    private static readonly string[] GroupKeys =
    [
        "name", "members", "paused_members", "folders",
        "add_members", "remove_members", "pause_members", "resume_members", "add_folders", "remove_folders", "alert_rules"
    ];

    private static readonly string[] AlertRuleKeys =
        ["wake_mode", "wakes_per_hour", "wakes_per_day", "replies_in_a_row", "wake_until", "batch_mode", "batch_minutes", "batch_until"];

    /// <summary>Applies a group change. Whole lists replace; add_/remove_/pause_/resume_ lists change only the names given.</summary>
    private static void ApplyGroupPatch(GroupConfig g, JsonElement root, HubConfig candidate)
    {
        RejectUnknown(root, "", GroupKeys);
        var cmp = StringComparer.OrdinalIgnoreCase;
        string Canonical(string member) =>
            candidate.Recipients.FirstOrDefault(r => r.Name.Equals(member.Trim(), StringComparison.OrdinalIgnoreCase))?.Name
            ?? throw new RequestError(400, "invalid_field", $"There is no recipient named '{member}'.");

        if (OptionalString(root, "name") is { } newName)
        {
            newName = newName.Trim();
            if (!GroupRouting.IsValidGroupName(newName, out var reason)) throw new RequestError(400, "invalid_group", reason);
            if (candidate.Groups.Any(o => o != g && o.Name.Equals(newName, StringComparison.OrdinalIgnoreCase)))
                throw new RequestError(409, "already_exists", $"Group '{newName}' already exists.");
            g.Name = newName;
        }
        if (OptionalStringList(root, "members") is { } members) g.Members = members.Select(Canonical).Distinct(cmp).ToList();
        if (OptionalStringList(root, "add_members") is { } add) g.Members = g.Members.Concat(add.Select(Canonical)).Distinct(cmp).ToList();
        if (OptionalStringList(root, "remove_members") is { } remove)
            g.Members = g.Members.Where(m => !remove.Contains(m, cmp)).ToList();

        if (OptionalStringList(root, "paused_members") is { } paused) g.PausedMembers = paused.Select(Canonical).Distinct(cmp).ToList();
        if (OptionalStringList(root, "pause_members") is { } pause) g.PausedMembers = g.PausedMembers.Concat(pause.Select(Canonical)).Distinct(cmp).ToList();
        if (OptionalStringList(root, "resume_members") is { } resume)
            g.PausedMembers = g.PausedMembers.Where(m => !resume.Contains(m, cmp)).ToList();
        foreach (var p in g.PausedMembers.Where(p => !g.HasMember(p)).ToList())
        {
            if (root.TryGetProperty("remove_members", out _) || root.TryGetProperty("members", out _)) g.PausedMembers.Remove(p); // left the group
            else throw new RequestError(400, "invalid_field", $"'{p}' is not a member of group '{g.Name}', so it cannot be paused there.");
        }

        var root2 = candidate.Settings.FeedbackRoot;
        string Norm(string f) => ConfigStore.NormalizeFolderPath(f, root2);
        if (OptionalStringList(root, "folders") is { } folders) g.Folders = folders.Where(f => f.Length > 0).Select(Norm).Distinct(cmp).ToList();
        if (OptionalStringList(root, "add_folders") is { } addF) g.Folders = g.Folders.Concat(addF.Where(f => f.Length > 0).Select(Norm)).Distinct(cmp).ToList();
        if (OptionalStringList(root, "remove_folders") is { } removeF)
        {
            var gone = removeF.Select(Norm).ToHashSet(cmp);
            g.Folders = g.Folders.Where(f => !gone.Contains(Norm(f))).ToList();
        }
        if (OptionalObject(root, "alert_rules", AlertRuleKeys) is { } ar)
        {
            var r = g.AlertRules;
            if (OptionalString(ar, "wake_mode") is { } wm) r.WakeMode = wm.Trim().ToLowerInvariant();
            if (OptionalInt(ar, "wakes_per_hour") is { } wph) r.WakesPerHour = wph;
            if (OptionalInt(ar, "wakes_per_day") is { } wpd) r.WakesPerDay = wpd;
            if (OptionalInt(ar, "replies_in_a_row") is { } ria) r.RepliesInARow = ria;
            if (OptionalDouble(ar, "wake_until") is { } wu) r.WakeUntil = wu;
            if (OptionalString(ar, "batch_mode") is { } bm) r.BatchMode = bm.Trim().ToLowerInvariant();
            if (OptionalInt(ar, "batch_minutes") is { } bmin) r.BatchMinutes = bmin;
            if (OptionalDouble(ar, "batch_until") is { } bu) r.BatchUntil = bu;
            if (GroupAlertRules.Problem(r) is { } why) throw new RequestError(400, "invalid_field", $"alert_rules: {why}");
        }
    }

    /// <summary>A recipient record plus its groups and the folders it is alerted for, each with where it comes from.</summary>
    private static JsonNode RecipientWithGroups(HubConfig cfg, RecipientConfig r)
    {
        var node = JsonSerializer.SerializeToNode(r, JsonOpts)!.AsObject();
        node["groups"] = new JsonArray(GroupRouting.GroupsOf(cfg, r.Name).Select(g => (JsonNode)new JsonObject
        {
            ["name"] = g.Name,
            ["paused"] = g.IsPaused(r.Name)
        }).ToArray());
        node["effective_folders"] = new JsonArray(GroupRouting.EffectiveFolders(cfg, r).Select(f => (JsonNode)new JsonObject
        {
            ["path"] = f.Path,
            ["via"] = new JsonArray(f.Via.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray())
        }).ToArray());
        return node;
    }

    public void Dispose()
    {
        Stop();
        _slots.Dispose();
    }
}
