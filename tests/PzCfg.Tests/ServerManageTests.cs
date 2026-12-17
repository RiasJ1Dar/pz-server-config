using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>New server, copy, rename and delete in a throw-away profile.</summary>
public class ServerManageTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pzcfg-manage-" + Guid.NewGuid().ToString("N"));
    private readonly string game;

    public ServerManageTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "Server"));
        // A stand-in game folder: two maps with spawn points and one without.
        game = Path.Combine(root, "_game");
        foreach (var m in new[] { "Muldraugh, KY", "Riverside, KY", "challengemaps" })
            Directory.CreateDirectory(Path.Combine(game, "media", "maps", m));
        File.WriteAllText(Path.Combine(game, @"media\maps\Muldraugh, KY\spawnpoints.lua"), "function SpawnPoints() return {} end");
        File.WriteAllText(Path.Combine(game, @"media\maps\Riverside, KY\spawnpoints.lua"), "function SpawnPoints() return {} end");
    }

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    private string S(string f) => Path.Combine(root, "Server", f);

    [Fact]
    public void NamesFollowTheGame()
    {
        Assert.Null(ServerManage.NameError("My server 2"));
        Assert.Equal("server.nameBad", ServerManage.NameError(""));
        Assert.Equal("server.nameBad", ServerManage.NameError("a:b"));
        Assert.Equal("server.nameBad", ServerManage.NameError("dots."));
        Assert.Equal("server.nameBad", ServerManage.NameError(" lead"));
        Assert.Equal("server.nameReserved", ServerManage.NameError("con"));
        Assert.Equal("server.nameReserved", ServerManage.NameError("COM1.x"));
        // The game's Host screen would not list these.
        Assert.Equal("server.nameHidden", ServerManage.NameError("a.b"));
        Assert.Equal("server.nameHidden", ServerManage.NameError("x;y"));
        Assert.Equal("server.nameHidden", ServerManage.NameError("my_zombies"));
        Assert.Equal("server.nameLong", ServerManage.NameError(new string('a', 60), @"C:\" + new string('p', 190)));
        File.WriteAllText(S("main.ini"), "");
        File.WriteAllText(S("main_zombies.ini"), "");
        File.WriteAllText(S("odd.name.ini"), "");
        Assert.Equal(["main"], ServerConfig.ListServers(root));
    }

    [Fact]
    public void ANewServerHasEveryDefaultAndReadsBack()
    {
        var schema = Schema.LoadBundled();
        ServerManage.Create(root, "fresh", schema, game);
        var cfg = ServerConfig.Open(root, "fresh");
        Assert.True(cfg.IniExists);
        Assert.Null(cfg.SandboxError);
        foreach (var o in schema.All)
        {
            var v = cfg.GetFileValue(o);
            Assert.True(v is not null, o.Id);
            Assert.True(Values.Validate(o, v, out _) is null, o.Id + "=" + v);
            Assert.Equal(ValueStatus.Ok, Values.Status(o, v));
        }
        Assert.Equal("Muldraugh, KY", cfg.Ini.Get("Map"));
        Assert.Matches("^[A-Za-z]{16}$", cfg.Ini.Get("Seed"));
        // A second new server gets its own ids, as in the game.
        ServerManage.Create(root, "fresh2", schema, game);
        Assert.NotEqual(cfg.Ini.Get("ServerPlayerID"), ServerConfig.Open(root, "fresh2").Ini.Get("ServerPlayerID"));
        Assert.Contains("VERSION = 6,", File.ReadAllText(S("fresh_SandboxVars.lua")));
        var regions = Spawns.ReadRegions(File.ReadAllText(S("fresh_spawnregions.lua")));
        Assert.Equal(["Muldraugh, KY", "Riverside, KY"], regions.Select(r => r.Name));
        Assert.Equal("media/maps/Riverside, KY/spawnpoints.lua", regions[1].File);
        var ex = Assert.Throws<InvalidOperationException>(() => ServerManage.Create(root, "fresh", schema, game));
        Assert.Equal("server.exists", ex.Message);
    }

    private void MakeServer(string name)
    {
        File.WriteAllText(S(name + ".ini"), "PVP=false\r\nPublicName=Mine\r\n");
        File.WriteAllText(S(name + "_SandboxVars.lua"), "SandboxVars = {\r\n    VERSION = 6,\r\n    Zombies = 2,\r\n}\r\n");
        File.WriteAllText(S(name + "_spawnregions.lua"),
            "function SpawnRegions()\r\n\treturn {\r\n\t\t{ name = \"Muldraugh, KY\", file = \"media/maps/Muldraugh, KY/spawnpoints.lua\" },\r\n" +
            $"\t\t{{ name = \"Mine\", serverfile = \"{name}_spawnpoints.lua\" }},\r\n\t}}\r\nend\r\n");
        File.WriteAllText(S(name + "_spawnpoints.lua"), "function SpawnPoints()\r\n\treturn {\r\n\t\tunemployed = {\r\n\t\t\t{ worldX = 1, worldY = 2, posX = 3, posY = 4, posZ = 0 },\r\n\t\t},\r\n\t}\r\nend\r\n");
        var world = ServerManage.WorldDir(root, name);
        Directory.CreateDirectory(Path.Combine(world, "map"));
        File.WriteAllText(Path.Combine(world, "map_t.bin"), "t");
        File.WriteAllText(Path.Combine(world, "map", "0_0.bin"), "c");
        Directory.CreateDirectory(Path.Combine(root, "db"));
        File.WriteAllText(Path.Combine(root, "db", name + ".db"), "db");
    }

    [Fact]
    public void ACopyPointsAtItsOwnSpawnFileAndCanTakeTheWorld()
    {
        MakeServer("one");
        ServerManage.Copy(root, "one", "two", world: false);
        Assert.Contains("serverfile = \"two_spawnpoints.lua\"", File.ReadAllText(S("two_spawnregions.lua")));
        Assert.Equal(File.ReadAllText(S("one_spawnpoints.lua")), File.ReadAllText(S("two_spawnpoints.lua")));
        Assert.Equal("Mine", ServerConfig.Open(root, "two").Ini.Get("PublicName"));
        Assert.False(Directory.Exists(ServerManage.WorldDir(root, "two")));
        Assert.Contains("serverfile = \"one_spawnpoints.lua\"", File.ReadAllText(S("one_spawnregions.lua")));

        ServerManage.Copy(root, "one", "three", world: true);
        Assert.True(File.Exists(Path.Combine(ServerManage.WorldDir(root, "three"), "map", "0_0.bin")));
        Assert.True(File.Exists(Path.Combine(root, "db", "three.db")));
        Assert.Equal("server.exists", Assert.Throws<InvalidOperationException>(() => ServerManage.Copy(root, "one", "three", false)).Message);
        Assert.Equal("server.missing", Assert.Throws<InvalidOperationException>(() => ServerManage.Copy(root, "none", "four", false)).Message);
    }

    [Fact]
    public void ARenameTakesTheWorldPlayersAndBackups()
    {
        MakeServer("old");
        Directory.CreateDirectory(Path.Combine(root, "pzcfg-launch"));
        File.WriteAllText(Path.Combine(root, "pzcfg-launch", "old.bat"), "start");
        var backup = ServerManage.Rename(root, "old", "New");
        Assert.False(File.Exists(S("old.ini")));
        Assert.True(File.Exists(S("New.ini")));
        Assert.Contains("serverfile = \"New_spawnpoints.lua\"", File.ReadAllText(S("New_spawnregions.lua")));
        Assert.True(File.Exists(Path.Combine(ServerManage.WorldDir(root, "New"), "map_t.bin")));
        Assert.False(Directory.Exists(ServerManage.WorldDir(root, "old")));
        Assert.True(File.Exists(Path.Combine(root, "db", "New.db")));
        Assert.StartsWith(Path.Combine(root, "pzcfg-backups", "New"), backup);
        Assert.True(File.Exists(Path.Combine(backup, "old.ini")));
        Assert.True(File.Exists(Path.Combine(backup, "old.bat")));
        // Only the letter case changes.
        ServerManage.Rename(root, "New", "new");
        Assert.Contains("new", ServerConfig.ListServers(root));
        Assert.True(Directory.Exists(ServerManage.WorldDir(root, "new")));
        Assert.Equal("new", Path.GetFileName(Directory.GetDirectories(Path.Combine(root, "Saves", "Multiplayer")).Single()));
    }

    [Fact]
    public void ADeleteMovesEverythingAside()
    {
        MakeServer("gone");
        MakeServer("kept");
        var settingsOnly = ServerManage.Delete(root, "kept", world: false);
        Assert.False(File.Exists(S("kept.ini")));
        Assert.True(File.Exists(Path.Combine(settingsOnly, "Server", "kept.ini")));
        Assert.True(Directory.Exists(ServerManage.WorldDir(root, "kept")));

        var dir = ServerManage.Delete(root, "gone", world: true);
        Assert.StartsWith(Path.Combine(root, "pzcfg-backups", "_deleted", "gone-"), dir);
        Assert.Equal(4, Directory.GetFiles(Path.Combine(dir, "Server")).Length);
        Assert.True(File.Exists(Path.Combine(dir, "Saves", "Multiplayer", "gone", "map", "0_0.bin")));
        Assert.True(File.Exists(Path.Combine(dir, "db", "gone.db")));
        Assert.False(ServerManage.Exists(root, "gone"));
        Assert.DoesNotContain("gone", ServerConfig.ListServers(root));
    }
}
