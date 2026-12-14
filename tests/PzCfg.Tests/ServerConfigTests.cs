using PzCfg.Core;

namespace PzCfg.Tests;

public sealed class ServerConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pzcfg-tests-" + Guid.NewGuid().ToString("N"));
    private readonly Schema _s = Schema.LoadBundled();

    public ServerConfigTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Server"));
        File.WriteAllText(Path.Combine(_dir, "Server", "test.ini"), "# c\nPVP=true\nMaxPlayers=32\n");
        File.WriteAllText(Path.Combine(_dir, "Server", "test_SandboxVars.lua"),
            "SandboxVars = {\n    VERSION = 6,\n    Zombies = 4,\n    ZombieLore = {\n        Speed = 2,\n    },\n}\n");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void SaveWritesBacksUpAndReloads()
    {
        var cfg = ServerConfig.Open(_dir, "test");
        var r = cfg.Apply(_s, [
            new OptionChange(OptionKind.Server, "PVP", "false"),
            new OptionChange(OptionKind.Sandbox, "ZombieLore.Speed", "1"),
        ]);
        Assert.True(r.Ok);
        Assert.Equal(2, r.Written);
        Assert.NotNull(r.BackupDir);
        Assert.Equal("# c\nPVP=false\nMaxPlayers=32\n", File.ReadAllText(cfg.IniPath));
        Assert.Equal("1", cfg.Sandbox!.Get("ZombieLore.Speed"));
        Assert.Equal("PVP=true", File.ReadAllLines(Path.Combine(r.BackupDir!, "test.ini"))[1]);
        Assert.Single(Backups.List(cfg));
    }

    [Fact]
    public void InvalidValueWritesNothing()
    {
        var cfg = ServerConfig.Open(_dir, "test");
        var before = File.ReadAllText(cfg.IniPath);
        var r = cfg.Apply(_s, [
            new OptionChange(OptionKind.Server, "PVP", "false"),
            new OptionChange(OptionKind.Server, "MaxPlayers", "100000"),
        ]);
        Assert.False(r.Ok);
        Assert.Single(r.Errors);
        Assert.Equal(before, File.ReadAllText(cfg.IniPath));
        Assert.Empty(Backups.List(cfg));
    }

    [Fact]
    public void RestorePutsFilesBack()
    {
        var cfg = ServerConfig.Open(_dir, "test");
        var r = cfg.Apply(_s, [new OptionChange(OptionKind.Server, "MaxPlayers", "8")]);
        var id = Path.GetFileName(r.BackupDir!);
        Backups.Restore(cfg, id);
        Assert.Equal("32", cfg.Ini.Get("MaxPlayers"));
        Assert.Equal(2, Backups.List(cfg).Count);
    }

    [Fact]
    public void ListsServers()
    {
        Assert.Equal(["test"], ServerConfig.ListServers(_dir));
    }
}
