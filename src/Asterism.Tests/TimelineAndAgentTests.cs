using Asterism.Core;
using Xunit;

namespace Asterism.Tests;

/// <summary>The Schedules timeline rows and bars, the agent's other names, and when a waiting welcome note goes out.</summary>
public class TimelineAndAgentTests
{
    private static ScheduleConfig Every(string name, string target, int minutes, bool group = false) => new()
    {
        Id = name, Name = name, Target = target, TargetIsGroup = group,
        Timing = new ScheduleTiming { Kind = "every", EveryMinutes = minutes }
    };

    private static HubConfig Team()
    {
        var cfg = new HubConfig();
        cfg.Settings.ScheduleMinMinutes = 1;
        cfg.Recipients.Add(new RecipientConfig { Name = "Ada", Provider = "Claude Code" });
        cfg.Recipients.Add(new RecipientConfig { Name = "Bram", Provider = "Claude Code" });
        cfg.Recipients.Add(new RecipientConfig { Name = "Cleo", Provider = "ChatGPT Codex" });
        cfg.Groups.Add(new GroupConfig { Name = "Reviewers", Members = ["Ada", "Cleo"] });
        return cfg;
    }

    [Fact]
    public void Timeline_HasOneRowPerPlatform_AndOneForGroups_OnlyForActiveSchedules()
    {
        var cfg = Team();
        var now = 1_800_000_000d;
        var schedules = new List<ScheduleConfig>
        {
            Every("a", "Ada", 60), Every("b", "Bram", 120), Every("c", "Cleo", 180), Every("g", "Reviewers", 240, group: true),
            Every("paused", "Cleo", 60)
        };
        schedules[^1].State = "paused";

        var rows = ScheduleTimeline.Rows(cfg, schedules, now, now + 86400, p => p ?? "Other");

        Assert.Equal(["ChatGPT Codex", "Claude Code", "Groups"], rows.Select(r => r.Name).OrderBy(n => n).ToArray());
        var claude = rows.Single(r => r.Name == "Claude Code");
        Assert.Equal(["a", "b"], claude.Runs.Select(r => r.Schedule.Id).Distinct().OrderBy(x => x).ToArray()); // two agents share a row
        Assert.True(rows.Single(r => r.Name == "Groups").Group);
        Assert.DoesNotContain(rows.SelectMany(r => r.Runs), r => r.Schedule.Id == "paused");
        Assert.All(rows.SelectMany(r => r.Runs), r => Assert.InRange(r.Time, now, now + 86400));
    }

    [Fact]
    public void Timeline_CountsEveryWakeInTheDay_ForFrequentSchedules()
    {
        var cfg = Team();
        var now = 1_800_000_000d;
        var rows = ScheduleTimeline.Rows(cfg, [Every("fast", "Ada", 10)], now, now + 86400, p => p ?? "Other");
        Assert.InRange(Assert.Single(rows).Runs.Count, 143, 145); // about 144 runs in 24 hours, not capped at 48
    }

    [Fact]
    public void Timeline_LeavesOutAgentsWithNoWakeInTheWindow()
    {
        var cfg = Team();
        var now = 1_800_000_000d;
        var later = new ScheduleConfig { Id = "x", Name = "x", Target = "Cleo", Timing = new ScheduleTiming { Kind = "once", At = now + 3 * 86400 } };
        Assert.Empty(ScheduleTimeline.Rows(cfg, [later], now, now + 86400, p => p ?? "Other"));
    }

    [Fact]
    public void Timeline_ShowsTheWholeWindow_AndSkipsWakesBeforeTheScheduleWasMade()
    {
        var start = TimeHelper.EasternToUnix(new DateTime(2026, 12, 13));
        var end = start + 86400;

        var cfg = Team();
        var hourly = Every("h", "Ada", 60);
        hourly.Timing.WindowStart = "00:00";
        hourly.Timing.WindowEnd = "23:59";
        var all = ScheduleTimeline.Rows(cfg, [hourly], start, end, p => p ?? "Other").Single().Runs;
        Assert.Equal(24, all.Count);                                  // includes the ones already past
        Assert.Equal(start, all[0].Time);

        hourly.Created = TimeHelper.EasternToUnix(new DateTime(2026, 12, 13, 9, 30, 0));
        var made = ScheduleTimeline.Rows(cfg, [hourly], start, end, p => p ?? "Other").Single().Runs;
        Assert.Equal(14, made.Count);                                 // 10 AM to 11 PM
    }

    [Fact]
    public void Segments_JoinWakes30MinutesApartOrLess_IntoBars()
    {
        var t0 = 1_800_000_000d;
        var segs = ScheduleTimeline.Segments([t0, t0 + 600, t0 + 1200, t0 + 1200 + 3600, t0 + 1200 + 3600 + 1800]);
        Assert.Equal(2, segs.Count);
        Assert.Equal(new TimelineSegment(t0, t0 + 1200, 3), segs[0]);
        Assert.Equal(new TimelineSegment(t0 + 4800, t0 + 6600, 2), segs[1]); // exactly 30 minutes still joins
        Assert.Equal(2, ScheduleTimeline.Segments([t0, t0 + 1801]).Count);                // 30 min 1 s apart: two single wakes
        Assert.All(ScheduleTimeline.Segments([t0 + 1801, t0]), s => Assert.Equal(1, s.Count)); // unsorted input, 30 min 1 s apart
    }

    [Fact]
    public void OtherNames_HideTheAgentsOwnName_AndKeepItWhenSaved()
    {
        var r = new RecipientConfig { Name = "Ada", DisplayNames = ["Ada"] };
        Assert.Empty(r.OtherNames());
        r.SetOtherNames("");
        Assert.Equal(["Ada"], r.DisplayNames);              // unchanged: own name kept

        r.SetOtherNames("Ada (designer), ada, Ada-2");
        Assert.Equal(["Ada", "Ada (designer)", "Ada-2"], r.DisplayNames);
        Assert.Equal(["Ada (designer)", "Ada-2"], r.OtherNames());

        r.Name = "Adeline";                                  // renamed: the old name still matches old notes
        r.SetOtherNames("Ada-2", previousName: "Ada");
        Assert.Equal(["Ada", "Ada-2"], r.DisplayNames);
        Assert.Equal(["Ada", "Ada-2"], r.OtherNames());
    }

    [Fact]
    public void WelcomeIsDue_OnlyWhenWaiting_Reachable_AndWithAHomeFolder()
    {
        var r = ConfigStore.MakeRecipient("Ada", provider: "Claude Code", folders: [], wakeKind: "claude_code",
            emailEnabled: false, heartbeatEnabled: false, heartbeatsRoot: "");
        r.ExtraFolders = [@"C:\Hub\Inboxes\Ada"];
        r.WelcomePending = true;
        Assert.False(GuidedSetup.WelcomeIsDue(r));          // just added: no way to reach it yet
        r.Delivery.SessionWake.Enabled = true;
        r.Delivery.SessionWake.Target = "session-1";
        Assert.True(GuidedSetup.WelcomeIsDue(r));           // the first save with a session sends it
        r.ExtraFolders = [];
        Assert.False(GuidedSetup.WelcomeIsDue(r));
        r.ExtraFolders = [@"C:\Hub\Inboxes\Ada"];
        r.WelcomePending = false;
        Assert.False(GuidedSetup.WelcomeIsDue(r));          // already sent
    }

    [Fact]
    public void OldSettingsFile_HasNoWelcomeWaiting()
    {
        var dir = Path.Combine(Path.GetTempPath(), "asterism-old-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "subscribers.json"), """{"settings":{},"recipients":[{"name":"Dov","display_names":["Dov"]}]}""");
            var r = ConfigStore.OpenReadOnly(dir).Data.Recipients[0];
            Assert.False(r.WelcomePending);
            Assert.Empty(r.OtherNames());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void DenseTimeline_KeepsEveryScheduledTime()
    {
        var start = TimeHelper.EasternToUnix(new DateTime(2026, 12, 14, 6, 0, 0));
        var schedules = Enumerable.Range(0, 5).Select(i => Every($"Task {i}", "Ada", 1)).ToList();
        foreach (var schedule in schedules)
        {
            schedule.State = "active";
            schedule.NextRun = start + 60;
        }
        var row = Assert.Single(ScheduleTimeline.Rows(Team(), schedules, start, start + 86400, _ => "Other"));
        Assert.Equal(5 * 1439, row.Runs.Count);
        foreach (var schedule in schedules)
            Assert.Equal(Enumerable.Range(1, 1439).Select(i => start + i * 60),
                row.Runs.Where(r => r.Schedule.Id == schedule.Id).Select(r => r.Time));
    }

    [Theory]
    [InlineData(3, 13)] // clocks go forward on the 14th
    [InlineData(11, 6)] // clocks go back on the 7th
    public void RunsWorkedOutTogether_AgreeWithRunsWorkedOutOneAtATime_AcrossClockChanges(int month, int day)
    {
        var timing = new ScheduleTiming { Kind = "daily", Times = ["01:59", "02:30", "03:01", "23:55"] };
        double from = TimeHelper.EasternToUnix(new DateTime(2027, month, day, 12, 0, 0));
        var runs = ScheduleClock.NextRuns(timing, from, 16, 15);
        Assert.Equal(16, runs.Count);
        foreach (double run in runs)
        {
            Assert.Equal(ScheduleClock.NextAfter(timing, from, 15), run);
            from = run;
        }
    }
}
