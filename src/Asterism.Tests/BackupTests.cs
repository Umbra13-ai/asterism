using System.IO.Compression;
using Asterism.Core;
using Xunit;

namespace Asterism.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AsterismBackup_" + Guid.NewGuid().ToString("N")[..8]);
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 21, 30, 0, TimeSpan.Zero);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    /// <summary>A data folder with the given agents, history and keys.</summary>
    private string DataDir(string name, string[] agents, string announced, string key)
    {
        var dir = Path.Combine(_root, name);
        var store = new ConfigStore(dir);
        var plan = new SetupPlan
        {
            HubPath = Path.Combine(_root, name + "-hub"),
            Agents = agents.Select(a => new SetupAgent { Name = a, Provider = "Other", Email = a.ToLowerInvariant() + "@example.test" }).ToList(),
        };
        Assert.True(store.Update(c => GuidedSetup.Apply(c, plan, 1000)).Ok);
        File.WriteAllText(Path.Combine(dir, "announced.json"), announced);
        File.WriteAllText(Path.Combine(dir, "mcp-auth.dat"), key);
        Directory.CreateDirectory(Path.Combine(dir, ".secrets"));
        File.WriteAllText(Path.Combine(dir, ".secrets", "agentmail.json"), key);
        File.WriteAllText(Path.Combine(dir, ApiToken.FileName), "plain-token-" + name);
        File.WriteAllText(Path.Combine(dir, "asterism.log"), "log");
        return dir;
    }

    [Fact]
    public void Create_SavesSettingsHistoryAndKeys_ButNotLogsOrTheApiToken()
    {
        var dir = DataDir("pc", ["Ada", "Bram"], "{\"old\":1}", "key-1");
        var zip = Path.Combine(_root, "out", Backup.SuggestedFileName(Now));
        var info = Backup.Create(dir, zip, includeKeys: true, "1.0.6", Now);

        Assert.Null(info.Error);
        Assert.Equal(2, info.Recipients);
        Assert.Equal(1, info.Groups); // All
        Assert.True(info.IncludesKeys);
        using var z = ZipFile.OpenRead(zip);
        var names = z.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("subscribers.json", names);
        Assert.Contains("announced.json", names);
        Assert.Contains("mcp-auth.dat", names);
        Assert.Contains(".secrets/agentmail.json", names);
        Assert.DoesNotContain(ApiToken.FileName, names);
        Assert.DoesNotContain("asterism.log", names);
    }

    [Fact]
    public void Restore_ReplacesSettings_KeepsThisPcsHistory_AndSavesAnUndoBackup()
    {
        var source = DataDir("old", ["Ada", "Bram"], "{\"old\":1}", "key-old");
        var zip = Path.Combine(_root, "b.zip");
        Backup.Create(source, zip, includeKeys: true, "1.0.6", Now);

        var target = DataDir("pc", ["Cleo"], "{\"newer\":1}", "key-new");
        File.Delete(Path.Combine(target, "pending.json")); // history this PC lacks is filled in
        File.WriteAllText(Path.Combine(source, "pending.json"), "[]");
        Backup.Create(source, zip, includeKeys: true, "1.0.6", Now);

        Backup.StageRestore(zip, target);
        var line = Backup.ApplyPendingRestore(target, "1.0.6", Now);

        Assert.NotNull(line);
        var names = ConfigStore.OpenReadOnly(target).Data.Recipients.Select(r => r.Name).ToList();
        Assert.Equal(["Ada", "Bram"], names.Order());
        Assert.Equal("{\"newer\":1}", File.ReadAllText(Path.Combine(target, "announced.json"))); // not alerted again
        Assert.True(File.Exists(Path.Combine(target, "pending.json")));
        Assert.Equal("key-old", File.ReadAllText(Path.Combine(target, "mcp-auth.dat")));
        Assert.Equal("plain-token-pc", File.ReadAllText(Path.Combine(target, ApiToken.FileName)));
        Assert.False(Directory.Exists(Path.Combine(target, Backup.StagingFolder)));

        var undo = Directory.GetFiles(Path.Combine(target, Backup.BackupsFolder), "before-restore-*.zip").Single();
        Assert.Equal(1, Backup.Inspect(undo).Recipients); // Cleo, as before the restore
        Assert.Null(Backup.ApplyPendingRestore(target, "1.0.6", Now)); // nothing staged any more
    }

    [Fact]
    public void Restore_ThatFailsPartWay_PutsEverythingBack_AndIsNotRetried()
    {
        var source = DataDir("old", ["Ada", "Bram"], "{}", "key-old");
        var zip = Path.Combine(_root, "b.zip");
        Backup.Create(source, zip, includeKeys: true, "1.0.6", Now);

        var target = DataDir("pc", ["Cleo"], "{}", "key-new");
        var before = File.ReadAllText(Path.Combine(target, "subscribers.json"));
        var locked = Path.Combine(target, "mcp-auth.dat"); // copied after the settings, so the settings are already in
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        try
        {
            Backup.StageRestore(zip, target);
            Assert.ThrowsAny<IOException>(() => Backup.ApplyPendingRestore(target, "1.0.6", Now));
        }
        finally { File.SetAttributes(locked, FileAttributes.Normal); }

        Assert.Equal(before, File.ReadAllText(Path.Combine(target, "subscribers.json")));
        Assert.Equal(["Cleo"], ConfigStore.OpenReadOnly(target).Data.Recipients.Select(r => r.Name));
        Assert.Equal("key-new", File.ReadAllText(locked));
        Assert.Empty(Directory.GetFiles(target, "*.pre-restore"));
        Assert.Empty(Directory.GetFiles(target, "*.restoring"));
        Assert.False(Directory.Exists(Path.Combine(target, Backup.StagingFolder)));
        Assert.Null(Backup.ApplyPendingRestore(target, "1.0.6", Now));
    }

    [Fact]
    public void Restore_WithoutKeys_KeepsTheKeysOnThisPc()
    {
        var source = DataDir("old", ["Ada"], "{}", "key-old");
        var zip = Path.Combine(_root, "b.zip");
        Assert.False(Backup.Create(source, zip, includeKeys: false, "1.0.6", Now).IncludesKeys);

        var target = DataDir("pc", ["Cleo"], "{}", "key-new");
        Backup.StageRestore(zip, target);
        Backup.ApplyPendingRestore(target, "1.0.6", Now);

        Assert.Equal("key-new", File.ReadAllText(Path.Combine(target, "mcp-auth.dat")));
        Assert.Equal("key-new", File.ReadAllText(Path.Combine(target, ".secrets", "agentmail.json")));
        Assert.Equal("Ada", ConfigStore.OpenReadOnly(target).Data.Recipients.Single().Name);
    }

    [Fact]
    public void Inspect_RefusesFilesThatAreNotBackups_OrHoldOtherFiles()
    {
        Directory.CreateDirectory(_root);
        var plain = Path.Combine(_root, "plain.zip");
        using (var z = ZipFile.Open(plain, ZipArchiveMode.Create)) z.CreateEntry("notes.md");
        Assert.Contains("isn't an Asterism backup", Backup.Inspect(plain).Error);

        var source = DataDir("old", ["Ada"], "{}", "k");
        var sneaky = Path.Combine(_root, "sneaky.zip");
        Backup.Create(source, sneaky, includeKeys: false, "1.0.6", Now);
        using (var z = ZipFile.Open(sneaky, ZipArchiveMode.Update)) z.CreateEntry(".secrets/../../evil.txt");
        Assert.Contains("unexpected file", Backup.Inspect(sneaky).Error);
        Assert.Throws<InvalidDataException>(() => Backup.StageRestore(sneaky, Path.Combine(_root, "pc2")));

        var broken = Path.Combine(_root, "broken.zip");
        Backup.Create(source, broken, includeKeys: false, "1.0.6", Now);
        using (var z = ZipFile.Open(broken, ZipArchiveMode.Update))
        {
            z.GetEntry("subscribers.json")!.Delete();
            using var w = new StreamWriter(z.CreateEntry("subscribers.json").Open());
            w.Write("{ not json");
        }
        Assert.Contains("don't load", Backup.Inspect(broken).Error);
    }
}
