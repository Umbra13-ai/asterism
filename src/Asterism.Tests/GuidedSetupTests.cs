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
        Groups = [new SetupGroup { Name = "Builders", Members = ["Ada"] }]
    };

    [Fact]
    public void Apply_GivesLimitedKeys_AndSetsTheEmailRightAwayPreset()
    {
        var plan = Plan();
        plan.Agents[0].MakeKey = true;
        plan.Agents[0].KeyHash = "hash-1";
        plan.Agents[0].KeyHint = "abcd";
        plan.Groups[0].EmailRightAway = true;
        var cfg = ConfigStore.CreateDefault(Path.Combine(_root, "data"));
        GuidedSetup.Apply(cfg, plan, 1000);
        Assert.Null(ConfigStore.Validate(cfg));
        var ada = cfg.Recipients.Single(r => r.Name == "Ada").Connector;
        Assert.True(ada.Enabled && ada.UseMcp && ada.UseApi);
        Assert.False(ada.FullControl);
        Assert.Equal("hash-1", ada.KeyHash);
        Assert.Equal("", cfg.Recipients.Single(r => r.Name == "Bram").Connector.KeyHash);
        Assert.True(cfg.Settings.ConnectorEnabled);
        Assert.Equal("now", cfg.Groups.Single(g => g.Name == "Builders").AlertRules.BatchMode);
        Assert.Equal("agent", cfg.Groups.Single(g => g.Name == "All").AlertRules.BatchMode);
    }

    [Fact]
    public void WhatsNext_ListsOnlyWhatIsStillToDo()
    {
        var plan = Plan();
        var cfg = ConfigStore.CreateDefault(Path.Combine(_root, "data"));
        GuidedSetup.Apply(cfg, plan, 1000);
        Assert.Equal(["email", "keys", "schedule"], GuidedSetup.WhatsNext(cfg, 0, agentMailKeySaved: false).Select(s => s.Action));
        Assert.Contains("Bram", GuidedSetup.WhatsNext(cfg, 0, false)[0].Detail);

        cfg.Recipients.Single(r => r.Name == "Ada").Connector = new ConnectorAccess { Enabled = true, KeyHash = "h", KeyHint = "x" };
        Assert.Empty(GuidedSetup.WhatsNext(cfg, 1, agentMailKeySaved: true));
    }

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
        Assert.Contains("**Ask Sam now how you should handle alerts:**", note);
        Assert.Contains("Don't wait silently.", note);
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

    [Theory]
    [InlineData("Ada", "Ada")]
    [InlineData("  Fix the build: step 2/3  ", "Fix the build step 2 3")]
    [InlineData("Notes...", "Notes")]
    [InlineData("<>|", "")]
    [InlineData("", "")]
    public void NameFromSession_MakesAUsableAgentName(string session, string expected)
    {
        Assert.Equal(expected, GuidedSetup.NameFromSession(session));
    }

    [Fact]
    public void NameFromSession_CutsLongNamesTo64Characters()
    {
        var name = GuidedSetup.NameFromSession(new string('a', 100));
        Assert.Equal(64, name.Length);
        Assert.True(ConfigStore.IsValidRecipientName(name, out _));
    }

    [Fact]
    public void SuggestedHomeFolder_IsInTheHubsMailboxes_OrTheFolderSetInSettings()
    {
        var cfg = new HubConfig();
        cfg.Recipients.Add(new RecipientConfig { Name = "Ada", ExtraFolders = [@"D:\Elsewhere\Ada"] });
        Assert.Null(GuidedSetup.SuggestedHomeFolder(cfg, "Bram")); // no hub folder: nothing is guessed from other agents

        cfg.Settings.FeedbackRoot = @"C:\Hub";
        Assert.Equal(Path.Combine(@"C:\Hub", GuidedSetup.MailboxesFolder, "Bram"), GuidedSetup.SuggestedHomeFolder(cfg, "Bram"));

        cfg.Settings.MailboxesRoot = @"C:\Hub\Inboxes";
        Assert.Equal(@"C:\Hub\Inboxes\Bram", GuidedSetup.SuggestedHomeFolder(cfg, "Bram"));
        Assert.Null(GuidedSetup.SuggestedHomeFolder(cfg, "bad/name"));
    }

    [Fact]
    public void SettingsToFinish_AsksForTheHubFolder_UntilItIsSet()
    {
        var cfg = new HubConfig();
        Assert.Equal("hub", Assert.Single(GuidedSetup.SettingsToFinish(cfg)).Action);
        cfg.Settings.FeedbackRoot = @"C:\Hub";
        Assert.Empty(GuidedSetup.SettingsToFinish(cfg));
    }
    [Fact]
    public void WelcomeNoteFor_DescribesTheAgentsRealFolders_GroupsAndTeam_WithoutKeys()
    {
        var cfg = new HubConfig();
        cfg.Settings.FeedbackRoot = @"C:\Hub";
        cfg.Settings.OwnerName = "Dov";
        cfg.Settings.WatchFolders.Add(new WatchFolderConfig { Name = "Bulletin", Path = @"C:\Hub\Bulletin", Role = FolderRoles.Announcements });
        var ada = new RecipientConfig { Name = "Ada", Provider = "ChatGPT Codex", ExtraFolders = [@"C:\Hub\Inboxes\Ada"] };
        ada.Connector.Enabled = true; ada.Connector.KeyHash = "hash"; ada.Connector.KeyHint = "Xy12";
        var bram = new RecipientConfig { Name = "Bram", Provider = "Claude Code", ExtraFolders = [@"C:\Hub\Inboxes\Bram"] };
        cfg.Recipients.AddRange([ada, bram]);
        cfg.Groups.Add(new GroupConfig { Name = "Reviewers", Members = ["Ada", "Bram"], Folders = [@"C:\Hub\Groups\Reviewers"] });

        var note = GuidedSetup.WelcomeNoteFor(cfg, ada, "Asterism connections on this PC: MCP at http://127.0.0.1:47822/mcp");

        Assert.Contains("# Welcome to Asterism, Ada", note);
        Assert.Contains(@"**Your home folder:** C:\Hub\Inboxes\Ada", note);
        Assert.Contains(@"C:\Hub\Groups\Reviewers (through the Reviewers group)", note);
        Assert.Contains(@"**Bulletin:** C:\Hub\Bulletin. Announcements", note);      // shared folder it can post in
        Assert.Contains(@"**Bram** (Claude Code): home folder C:\Hub\Inboxes\Bram", note);
        Assert.Contains("from-ada_", note);
        Assert.Contains("ask Dov for it", note);
        Assert.Contains("ending Xy12", note);
        Assert.DoesNotContain("hash", note);
        Assert.Contains("http://127.0.0.1:47822/mcp", note);
        Assert.Contains("**Ask Dov now how you should handle alerts:**", note);
        Assert.Contains("Don't wait silently.", note);
    }

    [Fact]
    public void WelcomeNotes_WithoutAnOwnerName_StartTheirSentencesWithACapital()
    {
        var cfg = new HubConfig();
        cfg.Settings.FeedbackRoot = @"C:\Hub";
        var ada = new RecipientConfig { Name = "Ada", Provider = "Other", ExtraFolders = [@"C:\Hub\Inboxes\Ada"] };
        cfg.Recipients.Add(ada);
        var note = GuidedSetup.WelcomeNoteFor(cfg, ada, null);
        Assert.Contains("The owner uses Asterism", note);
        Assert.DoesNotContain("\nthe owner", note);
        Assert.Contains("instructions from the owner", note); // mid-sentence stays lower case

        var plan = new SetupPlan { HubPath = @"C:\Hub", Agents = [new SetupAgent { Name = "Ada", Provider = "Other" }] };
        Assert.Contains("The owner has set up Asterism", GuidedSetup.WelcomeNote(plan, plan.Agents[0]));
    }

    [Fact]
    public void WriteWelcomeNoteFor_WritesInTheHomeFolder_AndRefusesWithoutOne()
    {
        var dir = Path.Combine(Path.GetTempPath(), "asterism-welcome-" + Guid.NewGuid().ToString("N"));
        try
        {
            var cfg = new HubConfig();
            var ada = new RecipientConfig { Name = "Ada", ExtraFolders = [dir] };
            cfg.Recipients.Add(ada);
            var path = GuidedSetup.WriteWelcomeNoteFor(cfg, ada, new DateTime(2026, 12, 13, 9, 30, 0));
            Assert.Equal(dir, Path.GetDirectoryName(path), ignoreCase: true);
            Assert.StartsWith("From: Asterism", File.ReadAllText(path));
            Assert.Throws<InvalidOperationException>(() => GuidedSetup.WriteWelcomeNoteFor(cfg, new RecipientConfig { Name = "Bram" }, DateTime.Now));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
    [Fact]
    public void CanBeReached_NeedsAWakeTarget_AnEmailAddress_OrMcp()
    {
        var r = ConfigStore.MakeRecipient("Ada", provider: "Claude Code", folders: [], wakeEnabled: true, wakeKind: "claude_code",
            emailEnabled: false, heartbeatEnabled: false, heartbeatsRoot: "");
        Assert.False(AsterismEngine.CanBeReached(r));             // a new agent: wake on, but no session chosen
        r.Delivery.SessionWake.Target = "session-1";
        Assert.True(AsterismEngine.CanBeReached(r));
        r.Enabled = false;
        Assert.False(AsterismEngine.CanBeReached(r));
        var mail = new RecipientConfig { Name = "Bram" };
        mail.Delivery.Email.Enabled = true;
        Assert.False(AsterismEngine.CanBeReached(mail));
        mail.Delivery.Email.Address = "bram@example.com";
        Assert.True(AsterismEngine.CanBeReached(mail));
    }

    [Fact]
    public void Setup_WithInbox_TurnsItOn_MakesItsFolder_AndExplainsItInTheWelcomeNotes()
    {
        var plan = Plan();
        plan.OwnerHoldMinutes = 45;
        plan.OwnerNotify = "urgent";
        GuidedSetup.CreateFolders(plan);
        Assert.True(Directory.Exists(GuidedSetup.MailboxPath(plan.HubPath, "Sam")));

        var cfg = ConfigStore.CreateDefault(Path.Combine(_root, "data"));
        GuidedSetup.Apply(cfg, plan, 1000);
        Assert.Null(ConfigStore.Validate(cfg));
        Assert.True(cfg.Settings.OwnerInbox.Enabled);
        Assert.Equal(45, cfg.Settings.OwnerInbox.HoldMinutes);
        Assert.Equal("urgent", cfg.Settings.OwnerInbox.Notify);
        // The folder setup makes is the one Asterism watches.
        Assert.Equal(Path.GetFullPath(plan.OwnerInboxPath), AsterismEngine.OwnerInboxFolder(cfg));

        var note = GuidedSetup.WelcomeNote(plan, plan.Agents[0]);
        Assert.Contains("## Questions for Sam", note);
        Assert.Contains("within 45 minutes", note);
        Assert.Contains(plan.OwnerInboxPath, note);
    }

    [Fact]
    public void Setup_WithoutInbox_LeavesItOff_AndTheWelcomeNotesDontMentionIt()
    {
        var plan = Plan();
        plan.OwnerInbox = false;
        GuidedSetup.CreateFolders(plan);
        Assert.False(Directory.Exists(GuidedSetup.MailboxPath(plan.HubPath, "Sam")));

        var cfg = ConfigStore.CreateDefault(Path.Combine(_root, "data"));
        GuidedSetup.Apply(cfg, plan, 1000);
        Assert.False(cfg.Settings.OwnerInbox.Enabled);
        Assert.DoesNotContain("Questions for", GuidedSetup.WelcomeNote(plan, plan.Agents[0]));
    }
}
