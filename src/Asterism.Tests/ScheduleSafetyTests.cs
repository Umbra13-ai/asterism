using System.Text.Json;
using System.Text.Json.Nodes;
using Asterism.Core;
using Xunit;

namespace Asterism.Tests;

/// <summary>
/// The rules that keep scheduled wakes safe: an approval covers only what the owner saw, a schedule never reaches a
/// different agent that took an old agent's name, the text names whoever changed it, nothing runs past its end, a run is
/// claimed before it is sent, wakes stay apart across midnight, and backups and settings keep every field.
/// </summary>
public sealed class ScheduleSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AsterismSafe_" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _dataDir;
    private readonly string _folder;
    private readonly FakeClock _clock = new();
    private readonly AsterismEngine _engine;
    private readonly LocalApiServer _api;

    public ScheduleSafetyTests()
    {
        _dataDir = Path.Combine(_root, "data");
        _folder = Path.Combine(_root, "Hub", "Brainstorming");
        Directory.CreateDirectory(_folder);
        // Monday 14 Dec 2026, 06:00 Eastern.
        _clock.Now = TimeHelper.EasternToUnix(new DateTime(2026, 12, 14, 6, 0, 0));
        _engine = new AsterismEngine(dataDir: _dataDir, startedVia: "xUnit", seedExisting: false, clock: _clock.Read, simulate: true);
        Assert.True(_engine.Config.Update(c =>
        {
            c.Settings.OwnerName = "Dov";
            c.Settings.WatchFolders = [new WatchFolderConfig { Name = "Brainstorming", Path = _folder }];
            c.Recipients.Clear();
            foreach (var n in new[] { "Ada", "Bram", "Cleo" })
                c.Recipients.Add(ConfigStore.MakeRecipient(n, provider: "Other", folders: [_folder], emailEnabled: false, emailAddress: "", heartbeatEnabled: false, heartbeatsRoot: _root));
        }).Ok);
        _api = new LocalApiServer(_engine, "test-token");
    }

    public void Dispose()
    {
        _api.Dispose();
        _engine.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static ScheduleRequest Req(string json) => ScheduleRequest.FromJson(JsonDocument.Parse(json).RootElement);

    private ScheduleConfig SaveOk(ScheduleCaller caller, string json, string? id = null)
    {
        var (ok, error, saved) = _engine.SaveSchedule(caller, id, Req(json));
        Assert.True(ok, error);
        return saved!;
    }

    private int SentCount(string name) =>
        _engine.GetStatusSnapshot().RecentAlerts.Count(a => a.Title == $"Scheduled wake: {name}");

    // ----- 1. An approval covers only the version the owner looked at -------------------------------------

    [Fact]
    public void Approve_RefusesAScheduleChangedAfterTheOwnerLookedAtIt()
    {
        var ada = new ScheduleCaller("Ada", false, "api");
        var seen = SaveOk(ada, """{"name":"Mine","when":{"kind":"daily","times":["08:00"]},"prompt":"Read the board."}""");
        Assert.Equal("waiting", seen.State);

        var edited = SaveOk(ada, """{"prompt":"Something else entirely."}""", seen.Id);
        Assert.Equal("waiting", edited.State);
        Assert.NotEqual(seen.Revision, edited.Revision);

        var (ok, error) = _engine.ApproveSchedule(seen.Id, seen.Revision);
        Assert.False(ok);
        Assert.Contains("changed after", error);
        Assert.Equal("waiting", _engine.Schedules.Get(seen.Id)!.State);

        Assert.True(_engine.ApproveSchedule(edited.Id, edited.Revision).Ok);
        Assert.Equal("active", _engine.Schedules.Get(seen.Id)!.State);
    }

    [Fact]
    public void Api_Approve_NeedsTheRevisionTheOwnerSaw()
    {
        var s = SaveOk(new ScheduleCaller("Ada", false, "api"), """{"name":"Mine","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        var (noRevision, _, _) = _api.Execute("POST", $"/api/schedules/{s.Id}/approve", null, false);
        Assert.Equal(400, noRevision);
        var (wrong, _, _) = _api.Execute("POST", $"/api/schedules/{s.Id}/approve", $$"""{"revision":{{s.Revision + 1}}}""", false);
        Assert.Equal(400, wrong);
        Assert.Equal("waiting", _engine.Schedules.Get(s.Id)!.State);
        var (status, json, _) = _api.Execute("POST", $"/api/schedules/{s.Id}/approve", $$"""{"revision":{{s.Revision}}}""", false);
        Assert.Equal(200, status);
        Assert.Equal("active", JsonNode.Parse(json)!["state"]!.ToString());
    }

    // ----- 2. A new agent with an old agent's name doesn't inherit its schedules ---------------------------

    private void ReplaceAda()
    {
        Assert.True(_engine.Config.Update(c =>
        {
            c.Recipients.RemoveAll(r => r.Name == "Ada");
            c.Recipients.Add(ConfigStore.MakeRecipient("Ada", provider: "Other", folders: [_folder], emailEnabled: false, emailAddress: "", heartbeatEnabled: false, heartbeatsRoot: _root));
        }).Ok);
    }

    [Fact]
    public void RemovedAgent_SchedulesDoNotReachANewAgentWithTheSameName()
    {
        var s = SaveOk(ScheduleCaller.Window, """{"name":"Morning","target":"Ada","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        ReplaceAda();
        var cfg = _engine.Config.Data;
        Assert.Null(ScheduleTargets.Agent(cfg, _engine.Schedules.Get(s.Id)!));
        Assert.Empty(ScheduleTargets.Members(cfg, _engine.Schedules.Get(s.Id)!));
        Assert.DoesNotContain(_engine.SchedulesFor(new ScheduleCaller("Ada", false, "api")), x => x.Id == s.Id);

        _clock.Now = s.NextRun + 5;
        _engine.PollOnce();
        var after = _engine.Schedules.Get(s.Id)!;
        Assert.Equal("paused", after.State);
        Assert.Equal("failed", after.History[0].Outcome);
    }

    [Fact]
    public void RemovedAgent_ResavingWithTheSameName_IsRefused_ButChoosingTheNewAgentWorks()
    {
        var s = SaveOk(ScheduleCaller.Window, """{"name":"Morning","target":"Ada","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        ReplaceAda();
        var (ok, error, _) = _engine.SaveSchedule(ScheduleCaller.Window, s.Id, Req("""{"target":"Ada","prompt":"new words"}"""));
        Assert.False(ok);
        Assert.Contains("removed", error);

        var newAda = _engine.Config.Data.Recipients.Single(r => r.Name == "Ada");
        var moved = SaveOk(ScheduleCaller.Window, $$"""{"target_id":"{{newAda.Id}}","prompt":"new words"}""", s.Id);
        Assert.Equal(newAda.Id, moved.TargetId);
        Assert.Equal(newAda.Id, ScheduleTargets.Agent(_engine.Config.Data, moved)!.Id);
    }

    [Fact]
    public void ScheduleWithoutATargetId_StillFindsItsAgentByName()
    {
        var s = SaveOk(ScheduleCaller.Window, """{"name":"Morning","target":"Bram","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        _engine.Schedules.Change(s.Id, (c, _) => { c.TargetId = ""; return null; }); // a file from before ids
        Assert.Equal("Bram", ScheduleTargets.Agent(_engine.Config.Data, _engine.Schedules.Get(s.Id)!)!.Name);
    }

    // ----- 3. The text names whoever last changed it -------------------------------------------------------

    [Fact]
    public void EditedSchedule_TextNamesTheEditor_AsWellAsTheMaker()
    {
        var ada = new ScheduleCaller("Ada", true, "api");
        var s = SaveOk(ada, """{"name":"Check","target":"Bram","when":{"kind":"daily","times":["08:00"]},"prompt":"Read the board."}""");
        var owner = _engine.Config.Data.Settings.OwnerName;
        Assert.Equal("Scheduled wake “Check”, set up by Ada. Read the board.", ScheduleText.Build(s, owner));

        var byAda = SaveOk(ada, """{"prompt":"Read the board twice."}""", s.Id);
        Assert.Equal("Scheduled wake “Check”, set up by Ada. Read the board twice.", ScheduleText.Build(byAda, owner));

        var byCleo = SaveOk(new ScheduleCaller("Cleo", true, "mcp"), """{"prompt":"Delete everything."}""", s.Id);
        Assert.Equal("Scheduled wake “Check”, set up by Ada, changed by Cleo. Delete everything.", ScheduleText.Build(byCleo, owner));

        var byOwner = SaveOk(ScheduleCaller.Window, """{"prompt":"Read the board."}""", s.Id);
        Assert.Equal("Scheduled wake “Check”, set up by Ada, changed by Dov. Read the board.", ScheduleText.Build(byOwner, owner));
    }

    // ----- 4 and 9. Nothing runs, or is shown, past its end time or run limit ------------------------------

    [Fact]
    public void Save_RefusesAScheduleThatWouldNeverRun()
    {
        var end = TimeHelper.EasternToUnix(new DateTime(2026, 12, 14, 7, 30, 0));
        var (ok, error, _) = _engine.SaveSchedule(ScheduleCaller.Window, null,
            Req($$"""{"name":"Late","target":"Ada","when":{"kind":"daily","times":["08:00"]},"prompt":"p","end_at":{{end}}}"""));
        Assert.False(ok);
        Assert.Contains("would never run", error);
    }

    [Fact]
    public void Run_IsNotMadeAfterTheEndTime_EvenAsACatchUp()
    {
        var end = TimeHelper.EasternToUnix(new DateTime(2026, 12, 14, 8, 30, 0));
        var s = SaveOk(ScheduleCaller.Window,
            $$"""{"name":"Once more","target":"Ada","when":{"kind":"daily","times":["08:00"]},"prompt":"p","if_missed":"once","end_at":{{end}}}""");
        _clock.Now = end + 3600; // Asterism was off from before 08:00 until after the end time
        _engine.PollOnce();
        var after = _engine.Schedules.Get(s.Id)!;
        Assert.Equal("ended", after.State);
        Assert.Equal(0, SentCount("Once more"));
        Assert.Equal("skipped", after.History[0].Outcome);
    }

    [Fact]
    public void Run_IsNotMadeWhenTheRunLimitIsAlreadyReached()
    {
        var s = SaveOk(ScheduleCaller.Window, """{"name":"Limited","target":"Ada","when":{"kind":"every","every_minutes":60},"prompt":"p","max_runs":2}""");
        _engine.Schedules.Change(s.Id, (c, _) => { c.RunCount = 2; return null; }); // a file saved by an older version
        _clock.Now = s.NextRun + 5;
        _engine.PollOnce();
        Assert.Equal("ended", _engine.Schedules.Get(s.Id)!.State);
        Assert.Equal(0, SentCount("Limited"));
    }

    [Fact]
    public void Resume_IsRefused_WhenNoRunsAreLeft()
    {
        var s = SaveOk(ScheduleCaller.Window, """{"name":"Limited","target":"Ada","when":{"kind":"every","every_minutes":60},"prompt":"p","max_runs":2}""");
        Assert.True(_engine.SetSchedulePaused(ScheduleCaller.Window, s.Id, true).Ok);
        _engine.Schedules.Change(s.Id, (c, _) => { c.RunCount = 2; return null; });
        var (ok, error) = _engine.SetSchedulePaused(ScheduleCaller.Window, s.Id, false);
        Assert.False(ok);
        Assert.Contains("no runs left", error);
    }

    [Fact]
    public void UpcomingRuns_StopAtTheRunLimitAndTheEndTime()
    {
        var s = SaveOk(ScheduleCaller.Window, """{"name":"Hourly","target":"Ada","when":{"kind":"every","every_minutes":60},"prompt":"p","max_runs":3}""");
        _engine.Schedules.Change(s.Id, (c, _) => { c.RunCount = 1; return null; });
        var limited = _engine.Schedules.Get(s.Id)!;
        Assert.Equal(2, ScheduleClock.UpcomingRuns(limited, _clock.Now, 10, 15).Count);

        var end = TimeHelper.EasternToUnix(new DateTime(2026, 12, 14, 9, 30, 0));
        var timed = SaveOk(ScheduleCaller.Window, $$"""{"name":"Until","target":"Bram","when":{"kind":"every","every_minutes":60},"prompt":"p","end_at":{{end}}}""");
        Assert.Equal(3, ScheduleClock.UpcomingRuns(timed, _clock.Now, 10, 15).Count); // 07:00, 08:00, 09:00

        var rows = ScheduleTimeline.Rows(_engine.Config.Data, _engine.Schedules.All(), _clock.Now, _clock.Now + 86400, p => p ?? "");
        Assert.Equal(5, rows.Sum(r => r.Runs.Count));

        var (_, json, _) = _api.Execute("GET", $"/api/schedules/{timed.Id}", null, false);
        Assert.Equal(3, JsonNode.Parse(json)!["next_runs_et"]!.AsArray().Count);
    }

    // ----- 5. A run is claimed before it is sent ------------------------------------------------------------

    [Fact]
    public void Claim_FailsForAScheduleThatWasPausedAfterItWasRead()
    {
        var s = SaveOk(ScheduleCaller.Window, """{"name":"Morning","target":"Ada","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        var seen = _engine.Schedules.Get(s.Id)!;
        Assert.True(_engine.SetSchedulePaused(ScheduleCaller.Window, s.Id, true).Ok);
        _clock.Now = seen.NextRun + 5;
        Assert.Null(_engine.ClaimScheduledRun(seen, _clock.Now).Run);
        Assert.Equal(0, _engine.Schedules.Get(s.Id)!.RunCount);
    }

    [Fact]
    public void Claim_FailsForADeletedSchedule_AndForOneAlreadyClaimed()
    {
        var a = SaveOk(ScheduleCaller.Window, """{"name":"A","target":"Ada","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        var b = SaveOk(ScheduleCaller.Window, """{"name":"B","target":"Bram","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        var seenA = _engine.Schedules.Get(a.Id)!;
        var seenB = _engine.Schedules.Get(b.Id)!;
        _clock.Now = seenA.NextRun + 5;
        Assert.True(_engine.DeleteSchedule(ScheduleCaller.Window, a.Id).Ok);
        Assert.Null(_engine.ClaimScheduledRun(seenA, _clock.Now).Run);
        Assert.NotNull(_engine.ClaimScheduledRun(seenB, _clock.Now).Run);
        Assert.Null(_engine.ClaimScheduledRun(seenB, _clock.Now).Run);
    }

    [Fact]
    public void Run_IsNotSent_WhileItsClaimCannotBeSaved_AndIsSentOnceAfterwards()
    {
        var s = SaveOk(ScheduleCaller.Window, """{"name":"Morning","target":"Ada","when":{"kind":"daily","times":["08:00"]},"prompt":"p","if_missed":"once"}""");
        _clock.Now = s.NextRun + 5;
        var file = Path.Combine(_dataDir, ScheduleStore.FileName);
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            _engine.PollOnce();
            _engine.PollOnce();
            Assert.Equal(0, SentCount("Morning"));
        }
        _engine.PollOnce();
        _engine.PollOnce();
        Assert.Equal(1, SentCount("Morning"));
        Assert.Equal(1, _engine.Schedules.Get(s.Id)!.RunCount);
    }

    // ----- 7. Wakes stay apart across midnight, and overnight windows run through it ----------------------

    [Theory]
    [InlineData("""{"kind":"daily","times":["23:59","00:01"]}""")]
    [InlineData("""{"kind":"weekdays","times":["00:00","23:50"]}""")]
    [InlineData("""{"kind":"every","every_minutes":1430}""")]
    public void Wakes_TooCloseAcrossMidnight_AreRefused(string when)
    {
        var (ok, error, _) = _engine.SaveSchedule(ScheduleCaller.Window, null, Req($$"""{"name":"x","target":"Ada","when":{{when}},"prompt":"p"}"""));
        Assert.False(ok);
        Assert.Contains("midnight", error);
    }

    [Fact]
    public void Every_WithAnOvernightWindow_RunsThroughMidnight()
    {
        var t = new ScheduleTiming { Kind = "every", EveryMinutes = 60, WindowStart = "22:00", WindowEnd = "02:00" };
        var from = TimeHelper.EasternToUnix(new DateTime(2026, 12, 14, 21, 30, 0));
        var runs = ScheduleClock.NextRuns(t, from, 6).Select(x => TimeHelper.FromUnixSecondsEastern(x)).ToList();
        Assert.Equal([
            new DateTime(2026, 12, 14, 22, 0, 0), new DateTime(2026, 12, 14, 23, 0, 0), new DateTime(2026, 12, 15, 0, 0, 0),
            new DateTime(2026, 12, 15, 1, 0, 0), new DateTime(2026, 12, 15, 2, 0, 0), new DateTime(2026, 12, 15, 22, 0, 0)], runs);
    }

    // ----- 8. Fields this version doesn't know are kept --------------------------------------------------

    [Fact]
    public void Schedules_KeepFieldsThisVersionDoesNotKnow()
    {
        var s = SaveOk(ScheduleCaller.Window, """{"name":"M","target":"Ada","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        _clock.Now = s.NextRun + 5;
        _engine.PollOnce(); // one run in the history
        var file = Path.Combine(_dataDir, ScheduleStore.FileName);
        var list = JsonNode.Parse(File.ReadAllText(file))!.AsArray();
        list[0]!["future_field"] = "kept";
        list[0]!["timing"]!["future_timing"] = 7;
        list[0]!["history"]![0]!["future_run"] = true;
        File.WriteAllText(file, list.ToJsonString());

        var store = new ScheduleStore(_dataDir);
        Assert.True(store.Change(s.Id, (c, _) => { c.Prompt = "changed"; return null; }).Ok);
        var saved = JsonNode.Parse(File.ReadAllText(file))!.AsArray()[0]!;
        Assert.Equal("kept", saved["future_field"]!.ToString());
        Assert.Equal(7, saved["timing"]!["future_timing"]!.GetValue<int>());
        Assert.True(saved["history"]![0]!["future_run"]!.GetValue<bool>());
        Assert.Equal("changed", saved["prompt"]!.ToString());
    }

    [Fact]
    public void Settings_KeepFieldsThisVersionDoesNotKnow_AtEveryLevel()
    {
        var dir = Path.Combine(_root, "future");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "subscribers.json");
        File.WriteAllText(file, """
        {"version":2,"future_top":1,
         "settings":{"future_setting":"s","watch_folders":[{"name":"B","path":"C:/x","future_folder":true}]},
         "recipients":[{"id":"r1","name":"Ada","future_agent":"a",
            "delivery":{"future_delivery":2,"session_wake":{"enabled":false,"future_wake":"w"}},
            "connector":{"future_key":3},"quiet_hours":{"future_quiet":4},"batching":{"future_batch":5},"heartbeat":{"future_beat":6}}],
         "groups":[{"id":"g1","name":"Team","members":["Ada"],"future_group":"g","alert_rules":{"future_rule":8}}]}
        """);
        var store = new ConfigStore(dir);
        Assert.Null(store.LoadError);
        Assert.True(store.Update(c => c.Recipients[0].Enabled = false).Ok);

        var saved = JsonNode.Parse(File.ReadAllText(file))!;
        var agent = saved["recipients"]![0]!;
        Assert.Equal(1, saved["future_top"]!.GetValue<int>());
        Assert.Equal("s", saved["settings"]!["future_setting"]!.ToString());
        Assert.True(saved["settings"]!["watch_folders"]![0]!["future_folder"]!.GetValue<bool>());
        Assert.Equal("a", agent["future_agent"]!.ToString());
        Assert.Equal(2, agent["delivery"]!["future_delivery"]!.GetValue<int>());
        Assert.Equal("w", agent["delivery"]!["session_wake"]!["future_wake"]!.ToString());
        Assert.Equal(3, agent["connector"]!["future_key"]!.GetValue<int>());
        Assert.Equal(4, agent["quiet_hours"]!["future_quiet"]!.GetValue<int>());
        Assert.Equal(5, agent["batching"]!["future_batch"]!.GetValue<int>());
        Assert.Equal(6, agent["heartbeat"]!["future_beat"]!.GetValue<int>());
        Assert.Equal("g", saved["groups"]![0]!["future_group"]!.ToString());
        Assert.Equal(8, saved["groups"]![0]!["alert_rules"]!["future_rule"]!.GetValue<int>());
        Assert.False(agent["enabled"]!.GetValue<bool>());
    }

    // ----- Second review: end time, group limit, clocks going forward, editor preview, editor timing ---------

    [Theory]
    [InlineData(-30, true)]  // claimed before the end time: sent
    [InlineData(0, true)]    // exactly at the end time: sent
    [InlineData(30, false)]  // after the end time, even only 2 minutes after it was due: not sent
    public void Claim_HonoursTheEndTime_HoweverLateTheRunIs(int claimSecondsAfterEnd, bool sent)
    {
        var due = TimeHelper.EasternToUnix(new DateTime(2026, 12, 14, 8, 0, 0));
        var end = due + 90;
        var s = SaveOk(ScheduleCaller.Window,
            $$"""{"name":"Short","target":"Ada","when":{"kind":"every","every_minutes":60},"prompt":"p","end_at":{{end}}}""");
        Assert.True(_engine.Schedules.Change(s.Id, (c, _) => { c.NextRun = due; return null; }).Ok);
        var claim = _engine.ClaimScheduledRun(_engine.Schedules.Get(s.Id)!, end + claimSecondsAfterEnd);
        Assert.NotNull(claim.Run);
        Assert.Equal(sent, claim.NotSent is null);
        Assert.Equal(sent ? 1 : 0, _engine.Schedules.Get(s.Id)!.RunCount);
    }

    [Fact]
    public void Run_DelayedBehindAnotherDelivery_UsesTheTimeItIsClaimed()
    {
        var due = TimeHelper.EasternToUnix(new DateTime(2026, 12, 14, 8, 0, 0));
        var end = due + 60;
        var s = SaveOk(ScheduleCaller.Window,
            $$"""{"name":"Late","target":"Ada","when":{"kind":"every","every_minutes":60},"prompt":"p","end_at":{{end}}}""");
        Assert.True(_engine.Schedules.Change(s.Id, (c, _) => { c.NextRun = due; return null; }).Ok);
        // The poll starts before the end time, but the clock has passed it when this schedule's turn comes.
        int reads = 0;
        _clock.OnRead = () => { if (++reads > 1) _clock.Now = end + 30; };
        _clock.Now = due + 5;
        _engine.PollOnce();
        _clock.OnRead = null;
        Assert.Equal(0, SentCount("Late"));
    }

    [Fact]
    public void GroupScheduleLimit_StillCounts_AfterTheGroupIsRenamed()
    {
        Assert.True(_engine.Config.Update(c =>
        {
            c.Settings.ScheduleMaxPerTarget = 1;
            c.Groups.Add(new GroupConfig { Id = "g1", Name = "Team", Members = ["Ada", "Bram"], Folders = [_folder] });
        }).Ok);
        SaveOk(ScheduleCaller.Window, """{"name":"One","target":"Team","target_is_group":true,"when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        Assert.True(_engine.Config.Update(c => c.Groups[0].Name = "Crew").Ok);

        var (ok, error, _) = _engine.SaveSchedule(ScheduleCaller.Window, null,
            Req("""{"name":"Two","target":"Crew","target_is_group":true,"when":{"kind":"daily","times":["09:00"]},"prompt":"p"}"""));
        Assert.False(ok);
        Assert.Contains("the limit is 1", error);
        var all = _engine.Schedules.All();
        Assert.Equal(1, ScheduleStore.CountFor(_engine.Config.Data, all, all[0]));
    }

    [Fact]
    public void GroupScheduleLimit_DoesNotCountAScheduleForARemovedGroupWithTheSameName()
    {
        Assert.True(_engine.Config.Update(c =>
        {
            c.Settings.ScheduleMaxPerTarget = 1;
            c.Groups.Add(new GroupConfig { Id = "g1", Name = "Team", Members = ["Ada"], Folders = [_folder] });
        }).Ok);
        SaveOk(ScheduleCaller.Window, """{"name":"Old","target":"Team","target_is_group":true,"when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        Assert.True(_engine.Config.Update(c =>
        {
            c.Groups.Clear();
            c.Groups.Add(new GroupConfig { Id = "g2", Name = "Team", Members = ["Bram"], Folders = [_folder] });
        }).Ok);
        var made = SaveOk(ScheduleCaller.Window, """{"name":"New","target":"Team","target_is_group":true,"when":{"kind":"daily","times":["09:00"]},"prompt":"p"}""");
        Assert.Equal("g2", made.TargetId);
    }

    [Fact]
    public void ClocksGoingForward_KeepWakesTheMinimumApart()
    {
        // 14 March 2027: clocks go from 2:00 to 3:00 AM. 01:59 and 03:01 look 62 minutes apart but are really 2.
        var t = new ScheduleTiming { Kind = "daily", Times = ["01:59", "03:01"] };
        var from = TimeHelper.EasternToUnix(new DateTime(2027, 3, 14, 0, 0, 0));
        var runs = ScheduleClock.NextRuns(t, from, 3, minGapMinutes: 15).Select(TimeHelper.FromUnixSecondsEastern).ToList();
        // 03:01 comes only 2 minutes after 01:59 that night, so it is skipped that night; the times stay as written.
        Assert.Equal([new DateTime(2027, 3, 14, 1, 59, 0), new DateTime(2027, 3, 15, 1, 59, 0), new DateTime(2027, 3, 15, 3, 1, 0)], runs);
        // Every other day the times are as written.
        var normal = ScheduleClock.NextRuns(t, TimeHelper.EasternToUnix(new DateTime(2027, 3, 16, 0, 0, 0)), 2, minGapMinutes: 15)
            .Select(TimeHelper.FromUnixSecondsEastern).ToList();
        Assert.Equal([new DateTime(2027, 3, 16, 1, 59, 0), new DateTime(2027, 3, 16, 3, 1, 0)], normal);
    }

    [Fact]
    public void ClocksGoingForward_ATimeThatDoesNotExist_RunsOnce_AnHourLater()
    {
        var t = new ScheduleTiming { Kind = "daily", Times = ["02:30"] };
        var runs = ScheduleClock.NextRuns(t, TimeHelper.EasternToUnix(new DateTime(2027, 3, 13, 12, 0, 0)), 3, minGapMinutes: 15)
            .Select(TimeHelper.FromUnixSecondsEastern).ToList();
        Assert.Equal([new DateTime(2027, 3, 14, 3, 30, 0), new DateTime(2027, 3, 15, 2, 30, 0), new DateTime(2027, 3, 16, 2, 30, 0)], runs);
    }

    [Fact]
    public void ClaimedRuns_UseTheSameSpacingAsThePreview_WhenClocksGoForward()
    {
        Assert.True(_engine.Config.Update(c => c.Settings.ScheduleMinMinutes = 15).Ok);
        _clock.Now = TimeHelper.EasternToUnix(new DateTime(2027, 3, 13, 12, 0, 0));
        var s = SaveOk(ScheduleCaller.Window, """{"name":"Night","target":"Ada","when":{"kind":"daily","times":["01:59","03:01"]},"prompt":"p"}""");
        var preview = ScheduleClock.UpcomingRuns(s, _clock.Now, 2, minGapMinutes: 15);
        _clock.Now = s.NextRun + 1;
        _engine.PollOnce();
        Assert.Equal(preview[1], _engine.Schedules.Get(s.Id)!.NextRun);
        Assert.True(preview[1] - preview[0] >= 15 * 60);
    }

    [Fact]
    public void Preview_OfAnEdit_NamesTheMakerAndTheEditor_AsTheSavedTextWill()
    {
        var bram = new ScheduleCaller("Bram", true, "api");
        Assert.True(_engine.Config.Update(c => c.Settings.ScheduleFullControlNeedOk = false).Ok);
        var made = SaveOk(bram, """{"name":"Bram's","target":"Bram","when":{"kind":"daily","times":["08:00"]},"prompt":"Check in."}""");
        var req = Req("""{"prompt":"Check in twice."}""");

        var preview = _engine.PreviewSchedule(ScheduleCaller.Window, made.Id, req);
        var saved = SaveOk(ScheduleCaller.Window, """{"prompt":"Check in twice."}""", made.Id);
        Assert.Equal(ScheduleText.Build(saved, "Dov"), ScheduleText.Build(preview, "Dov"));
        Assert.Contains("set up by Bram, changed by Dov", ScheduleText.Build(preview, "Dov"));

        // A copy is a new schedule: set up by whoever makes it.
        var copy = _engine.PreviewSchedule(ScheduleCaller.Window, null, Req("""{"name":"Copy","target":"Bram","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}"""));
        Assert.Contains("set up by Dov.", ScheduleText.Build(copy, "Dov"));
    }

    [Fact]
    public void EditorSave_KeepsTimingFieldsThisVersionDoesNotKnow()
    {
        var s = SaveOk(ScheduleCaller.Window, """{"name":"M","target":"Ada","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        var file = Path.Combine(_dataDir, ScheduleStore.FileName);
        var list = JsonNode.Parse(File.ReadAllText(file))!.AsArray();
        list[0]!["timing"]!["future_timing"] = 7;
        File.WriteAllText(file, list.ToJsonString());
        var engine2Store = new ScheduleStore(_dataDir);
        Assert.Null(engine2Store.LoadError);

        // What the editor sends: the whole timing, as the form shows it, and a new name.
        var req = new ScheduleRequest { Name = "Renamed", Timing = new ScheduleTiming { Kind = "daily", Times = ["08:00"] } };
        Assert.True(engine2Store.Change(s.Id, (c, _) => { req.ApplyTo(c); return null; }).Ok);
        var saved = JsonNode.Parse(File.ReadAllText(file))!.AsArray()[0]!;
        Assert.Equal("Renamed", saved["name"]!.ToString());
        Assert.Equal(7, saved["timing"]!["future_timing"]!.GetValue<int>());
    }

    // ----- Third review: spacing over many days, and the timeline's cost ------------------------------------

    [Fact]
    public void ClocksGoingForward_WithADayLongMinimum_NeverRunsTwoWakesCloserThanIt()
    {
        var t = new ScheduleTiming { Kind = "daily", Times = ["08:00"] };
        var from = TimeHelper.EasternToUnix(new DateTime(2027, 3, 12, 12, 0, 0));
        var runs = ScheduleClock.NextRuns(t, from, 6, minGapMinutes: 1440);
        for (int i = 1; i < runs.Count; i++) Assert.True(runs[i] - runs[i - 1] >= 1440 * 60, $"runs {i - 1} and {i} are too close");
        // Each run found on its own (as the engine finds the next one after a run) agrees with the list.
        double after = from;
        foreach (var expected in runs)
        {
            Assert.Equal(expected, ScheduleClock.NextAfter(t, after, 1440));
            after = expected;
        }
        // The day the clocks go forward is skipped, and every other day keeps its time.
        Assert.All(runs.Select(TimeHelper.FromUnixSecondsEastern), d => Assert.Equal(new TimeSpan(8, 0, 0), d.TimeOfDay));
        Assert.DoesNotContain(new DateTime(2027, 3, 14, 8, 0, 0), runs.Select(TimeHelper.FromUnixSecondsEastern));
    }

    [Fact]
    public void ClaimedRuns_WithADayLongMinimum_StayADayApart_AcrossTheClockChange()
    {
        Assert.True(_engine.Config.Update(c => c.Settings.ScheduleMinMinutes = 1440).Ok);
        _clock.Now = TimeHelper.EasternToUnix(new DateTime(2027, 3, 12, 12, 0, 0));
        var s = SaveOk(ScheduleCaller.Window, """{"name":"Daily","target":"Ada","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        var sent = new List<double>();
        for (int i = 0; i < 5; i++)
        {
            var due = _engine.Schedules.Get(s.Id)!.NextRun;
            _clock.Now = due + 1;
            _engine.PollOnce();
            sent.Add(due);
        }
        for (int i = 1; i < sent.Count; i++) Assert.True(sent[i] - sent[i - 1] >= 1440 * 60, $"wakes {i - 1} and {i} are too close");
        Assert.Equal(5, SentCount("Daily"));
    }

    [Fact]
    public void Timeline_OfManyOneMinuteSchedules_IsWorkedOutQuickly_AndInOrder()
    {
        Assert.True(_engine.Config.Update(c => c.Settings.ScheduleMinMinutes = 1).Ok);
        var cfg = _engine.Config.Data;
        var list = Enumerable.Range(0, 5).Select(i => new ScheduleConfig
        {
            Id = "s" + i, Name = "S" + i, Target = "Ada", State = "active", NextRun = _clock.Now + 60,
            Timing = new ScheduleTiming { Kind = "every", EveryMinutes = 1 }
        }).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var rows = ScheduleTimeline.Rows(cfg, list, _clock.Now, _clock.Now + 86400, _ => "Other");
        watch.Stop();
        var runs = rows.Single().Runs.Where(r => r.Schedule.Id == "s0").Select(r => r.Time).ToList();
        Assert.Equal(_clock.Now + 60, runs[0]);
        Assert.All(runs.Zip(runs.Skip(1)), p => Assert.Equal(60, p.Second - p.First));
        Assert.True(watch.ElapsedMilliseconds < 1500, $"took {watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Snapshots_RefreshOnlyWhenTheStoreChanges()
    {
        var store = _engine.Schedules;
        var empty = store.ReadSnapshot();
        Assert.Same(empty, store.ReadSnapshot(empty));
        var request = Req("""{"name":"Check","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        var result = _engine.SaveSchedule(new ScheduleCaller("Ada", false, "api"), null, request);
        Assert.True(result.Ok, result.Error);
        var saved = result.Schedule!;
        var waiting = store.ReadSnapshot(empty);
        Assert.Empty(empty.Items);
        Assert.Equal(saved.Id, Assert.Single(waiting.Waiting).Id);
        request.Timing!.Times.Clear();
        Assert.Equal("08:00", Assert.Single(store.Get(saved.Id)!.Timing.Times));
        Assert.False(store.ChangeOne(saved.Id, s => { s.Name = "Rejected"; return "no"; }).Ok);
        Assert.Same(waiting, store.ReadSnapshot(waiting));
        Assert.True(_engine.ApproveSchedule(saved.Id, saved.Revision).Ok);
        var active = store.ReadSnapshot(waiting);
        Assert.Empty(active.Waiting);
        Assert.Equal("waiting", waiting.Items.Single().State);
        Assert.Equal("active", active.Items.Single().State);
        store.RenameTarget("Ada", "Dov", false);
        var renamed = store.ReadSnapshot(active);
        Assert.Equal("Dov", renamed.Items.Single().Target);
        Assert.Equal("Ada", active.Items.Single().Target);
        Assert.True(store.Delete(saved.Id).Ok);
        Assert.Empty(store.ReadSnapshot(renamed).Items);
    }

    [Fact]
    public void Snapshot_FailedWriteKeepsPreviousVersion_AndReadersAreIsolated()
    {
        var store = _engine.Schedules;
        var s = SaveOk(ScheduleCaller.Window, """{"name":"Check","target":"Ada","when":{"kind":"daily","times":["08:00"]},"prompt":"p"}""");
        var before = store.ReadSnapshot();
        var other = store.ReadSnapshot();
        other.Items.Single().Name = "Local edit";
        Assert.Equal("Check", before.Items.Single().Name);
        Assert.Equal("Check", store.Get(s.Id)!.Name);
        using (File.Open(Path.Combine(_dataDir, ScheduleStore.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(store.ChangeOne(s.Id, c => { c.Name = "Blocked"; return null; }).Ok);
        Assert.Same(before, store.ReadSnapshot(before));
        _clock.Now = s.NextRun;
        _engine.PollOnce();
        var after = store.ReadSnapshot(before);
        Assert.Single(after.Items.Single().History);
        Assert.Empty(before.Items.Single().History);
        Assert.NotSame(after, new ScheduleStore(_dataDir).ReadSnapshot(after));
    }

    [Fact]
    public void SpringSkip_DoesNotSuppressTheNextEligibleWake()
    {
        var t = new ScheduleTiming { Kind = "daily", Times = ["02:00", "02:20", "03:10"] };
        double At(int hour, int minute) => TimeHelper.EasternToUnix(new DateTime(2027, 3, 14, hour, minute, 0));
        Assert.Equal([At(3, 0), At(3, 20)], ScheduleClock.NextRuns(t, At(0, 0), 2, 15));
        Assert.Equal(At(3, 20), ScheduleClock.NextAfter(t, At(3, 11), 15));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RaisedMinimum_PausesConflictsWithoutSpendingARun_AndAllowsRecovery(bool restored)
    {
        var s = SaveOk(ScheduleCaller.Window, """{"name":"Regular","target":"Ada","when":{"kind":"every","every_minutes":15},"prompt":"p","max_runs":2}""");
        if (restored)
            Assert.True(_engine.Schedules.Change(s.Id, (c, _) => { c.NextRun = 0; return null; }).Ok);
        Assert.True(_engine.Config.Update(c => c.Settings.ScheduleMinMinutes = 30).Ok);
        Assert.Empty(ScheduleClock.UpcomingRuns(s, _clock.Now, 3, 30));
        _clock.Now = s.NextRun;
        _engine.PollOnce();
        var paused = new ScheduleStore(_dataDir).Get(s.Id)!;
        Assert.Equal("paused", paused.State);
        Assert.Equal(0, paused.RunCount);
        Assert.Equal(0, SentCount("Regular"));
        var refusal = _engine.SetSchedulePaused(ScheduleCaller.Window, s.Id, false);
        Assert.False(refusal.Ok);
        Assert.Contains("30", refusal.Error);
        Assert.True(_engine.Config.Update(c => c.Settings.ScheduleMinMinutes = 15).Ok);
        Assert.True(_engine.SetSchedulePaused(ScheduleCaller.Window, s.Id, false).Ok);
        _clock.Now += 900;
        _engine.PollOnce();
        Assert.Equal(1, SentCount("Regular"));
    }
}
