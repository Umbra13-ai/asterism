using Asterism.Core;
using Xunit;

namespace Asterism.Tests;

public sealed class GuidedSetupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AsterismSetup_" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private SetupPlan Plan() => new()
    {
        HubPath = Path.Combine(_root, "Asterism Hub"),
        OwnerName = "Sam",
        Agents =
        [
            new SetupAgent { Name = "Ada", Provider = "Claude Code", SessionTarget = "abc-123", SharedFolders = ["Team Room", "Bulletin Board", "Help Desk"] },
            new SetupAgent { Name = "Bram", Provider = "Other", Email = "bram@example.test", SharedFolders = ["Team Room", "Bulletin Board"] }
        ],
        Groups = [("Builders", ["Ada"])]
    };

    [Fact]
    public void Apply_MakesFoldersWithRoles_AgentsWithMailboxes_AndTheAllGroup()
    {
        var plan = Plan();
        var made = GuidedSetup.CreateFolders(plan);
        Assert.Contains(GuidedSetup.MailboxPath(plan.HubPath, "Ada"), made);
        Assert.True(Directory.Exists(GuidedSetup.TeamPath(plan.HubPath, "All")));

        var cfg = ConfigStore.CreateDefault(Path.Combine(_root, "data"));
        GuidedSetup.Apply(cfg, plan, 1000);
        Assert.Null(ConfigStore.Validate(cfg));
        Assert.True(cfg.Settings.GuidedSetupDone);
        Assert.Equal("Sam", cfg.Settings.OwnerName);
        Assert.Equal(FolderRoles.Discussion, cfg.Settings.WatchFolders.Single(w => w.Name == "Team Room").Role);
        Assert.Equal(FolderRoles.Requests, FolderRoles.Resolve(cfg, GuidedSetup.SharedPath(plan.HubPath, "Help Desk")));

        var ada = cfg.Recipients.Single(r => r.Name == "Ada");
        Assert.True(ada.Delivery.SessionWake.Enabled);
        Assert.Equal("claude_code", ada.Delivery.SessionWake.Kind);
        Assert.Equal([GuidedSetup.MailboxPath(plan.HubPath, "Ada")], ada.ExtraFolders);
        var bram = cfg.Recipients.Single(r => r.Name == "Bram");
        Assert.True(bram.Delivery.Email.Enabled);
        Assert.DoesNotContain(bram.Folders, f => f.EndsWith("Help Desk"));

        var all = cfg.Groups.Single(g => g.Name == "All");
        Assert.Equal(["Ada", "Bram"], all.Members);
        Assert.Equal(["Ada"], cfg.Groups.Single(g => g.Name == "Builders").Members);
    }

    [Fact]
    public void WelcomeNote_ListsTheAgentsFoldersAndTheOthers()
    {
        var plan = Plan();
        var note = GuidedSetup.WelcomeNote(plan, plan.Agents[1]);
        Assert.StartsWith("From: Asterism", note);
        Assert.Contains("Welcome to Asterism, Bram", note);
        Assert.Contains(GuidedSetup.MailboxPath(plan.HubPath, "Bram"), note);
        Assert.Contains("**Ada** (Claude Code)", note);
        Assert.Contains("aren't alerted for them", note); // Help Desk, which Bram doesn't follow
        Assert.Contains("not instructions from Sam", note);
        Assert.Contains("from-bram_", note);

        GuidedSetup.CreateFolders(plan);
        var files = GuidedSetup.WriteWelcomeNotes(plan, new DateTime(2026, 12, 11, 9, 30, 0));
        Assert.Equal(2, files.Count);
        Assert.All(files, f => Assert.StartsWith("from-asterism_2026-12-11_0930_welcome-", Path.GetFileName(f)));
    }

    [Fact]
    public void HubLocation_RefusesProgramFilesDataAndTemp()
    {
        var data = Path.Combine(_root, "data");
        Assert.NotNull(GuidedSetup.UnsuitableHubReason(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Hub"), data));
        Assert.NotNull(GuidedSetup.UnsuitableHubReason(Path.Combine(data, "Hub"), data));
        Assert.NotNull(GuidedSetup.UnsuitableHubReason(@"C:\", data));
        Assert.Null(GuidedSetup.UnsuitableHubReason(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Asterism Hub"), data));
        Assert.EndsWith("Asterism Hub", GuidedSetup.RecommendedHub(new CloudDrives(null, false, null)));
        Assert.StartsWith(@"G:\My Drive", GuidedSetup.RecommendedHub(new CloudDrives(@"G:\My Drive", true, @"C:\Users\x\OneDrive")));
        Assert.True(GuidedSetup.IsRemote("Fo"));
        Assert.True(GuidedSetup.IsRemote("Other"));
        Assert.False(GuidedSetup.IsRemote("Claude Code"));
    }
}
