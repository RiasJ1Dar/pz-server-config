using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>Sandbox presets: the game's Lua presets, the player's .cfg ones, applying and saving, in a throw-away profile.</summary>
public class SandboxPresetsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pzcfg-preset-" + Guid.NewGuid().ToString("N"));
    private readonly string game;
    private readonly Schema schema = Schema.LoadBundled();

    public SandboxPresetsTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "Server"));
        game = Path.Combine(root, "_game");
        var dir = Path.Combine(game, "media", "lua", "shared", "Sandbox");
        Directory.CreateDirectory(dir);
        // The game's own preset form: return { Version = 6, Key = value, Table = { Key = value } }
        File.WriteAllText(Path.Combine(dir, "..", "defines.lua"), "ZombiePopulationStartMultiplier = {}\nZombiePopulationStartMultiplier.VeryHigh = \"2.0\"\n");
        File.WriteAllText(Path.Combine(dir, "Apocalypse.lua"),
            "return {\n    Version = 6,\n    Zombies = 2,\n    DayLength = 3,\n    ZombieLore = {\n        Speed = 1,\n    },\n    ZombieConfig = {\n        PopulationMultiplier = 2.5,\n        PopulationStartMultiplier = tonumber(ZombiePopulationStartMultiplier.VeryHigh),\n    },\n    NoSuchOption = 7,\n}\n");
    }

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    private string Find(string key) => schema.Find(OptionKind.Sandbox, key)!.Default!;

    [Fact]
    public void AGamePresetSetsItsValuesAndEverythingElseToTheDefault()
    {
        var list = SandboxPresets.List(root, game);
        var apo = Assert.Single(list);
        Assert.Equal("game:Apocalypse", apo.Id);
        Assert.Equal("UI_NewGame_Apocalypse", apo.TextKey);
        var plan = SandboxPresets.Plan(apo, schema);
        var v = plan.Values.ToDictionary(c => c.Key, c => c.Value);
        Assert.Equal("2", v["Zombies"]);
        Assert.Equal("1", v["ZombieLore.Speed"]);
        Assert.Equal("2.5", v["ZombieConfig.PopulationMultiplier"]);
        Assert.Equal("2.0", v["ZombieConfig.PopulationStartMultiplier"]);   // tonumber(ZombiePopulationStartMultiplier.VeryHigh) from defines.lua
        Assert.Equal(Find("StartMonth"), v["StartMonth"]);     // not in the preset: the default, as in the game
        Assert.Empty(plan.Unknown);                                // the game skips old options of its own presets silently
        Assert.Equal(["NoSuchOption"], SandboxPresets.Read(apo, schema).Keys.Where(k => schema.Find(OptionKind.Sandbox, k) is null));
    }

    [Fact]
    public void OnlyWhatDiffersFromTheFilesChanges()
    {
        ServerManage.Create(root, "srv", schema, null);
        var cfg = ServerConfig.Open(root, "srv");
        var diff = SandboxPresets.Diff(cfg, schema, SandboxPresets.Plan(SandboxPresets.Find(root, game, "game:Apocalypse"), schema));
        var keys = diff.Select(c => c.Key).ToHashSet();
        Assert.Contains("ZombieLore.Speed", keys);
        Assert.DoesNotContain("StartMonth", keys);               // a new server has the defaults already
        Assert.True(cfg.Apply(schema, diff).Ok);
        cfg = ServerConfig.Open(root, "srv");
        Assert.Empty(SandboxPresets.Diff(cfg, schema, SandboxPresets.Plan(SandboxPresets.Find(root, game, "game:Apocalypse"), schema)));
    }

    [Fact]
    public void ASavedPresetIsWhatTheGameWritesAndReadsBack()
    {
        var values = new Dictionary<string, string> { ["Zombies"] = "3", ["ZombieConfig.PopulationMultiplier"] = "1.5" };
        var path = SandboxPresets.Save(root, "My world", schema, o => values.GetValueOrDefault(o.Key), overwrite: false);
        Assert.Equal(Path.Combine(root, "Sandbox Presets", "My world.cfg"), path);
        var text = File.ReadAllText(path);
        Assert.StartsWith("Version=6\r\n", text);
        Assert.Contains("\r\nZombies=3\r\n", text);
        Assert.Contains("\r\nZombieConfig.PopulationMultiplier=1.5\r\n", text);
        Assert.Contains("\r\nZombieLore.Speed=" + Find("ZombieLore.Speed") + "\r\n", text);

        var own = SandboxPresets.Find(root, game, "user:My world");
        Assert.False(own.Game);
        var v = SandboxPresets.Plan(own, schema).Values.ToDictionary(c => c.Key, c => c.Value);
        Assert.Equal("3", v["Zombies"]);
        Assert.Equal("1.5", v["ZombieConfig.PopulationMultiplier"]);
        Assert.Empty(SandboxPresets.Plan(own, schema).Unknown);

        Assert.Equal("preset.exists", Assert.Throws<InvalidOperationException>(() => SandboxPresets.Save(root, "My world", schema, _ => null, false)).Message);
        SandboxPresets.Save(root, "My world", schema, _ => null, overwrite: true);
        Assert.Single(Directory.GetFiles(Path.Combine(root, "pzcfg-backups", "_presets")));
        Assert.Equal("preset.nameBad", Assert.Throws<InvalidOperationException>(() => SandboxPresets.Save(root, "a.b", schema, _ => null, false)).Message);

        var moved = SandboxPresets.Delete(root, game, "user:My world");
        Assert.True(File.Exists(moved));
        Assert.Single(SandboxPresets.List(root, game));
        Assert.Equal("preset.missing", Assert.Throws<InvalidOperationException>(() => SandboxPresets.Delete(root, game, "game:Apocalypse")).Message);
    }

    [Fact]
    public void TheGamesDefaultsAreApocalypse()
    {
        var s = schema.WithGameDefaults(game);
        Assert.Equal("2", s.Find(OptionKind.Sandbox, "Zombies")!.Default);
        Assert.Equal("1", s.Find(OptionKind.Sandbox, "ZombieLore.Speed")!.Default);
        Assert.Equal("2.0", s.Find(OptionKind.Sandbox, "ZombieConfig.PopulationStartMultiplier")!.Default);
        Assert.Equal(Find("StartMonth"), s.Find(OptionKind.Sandbox, "StartMonth")!.Default);   // not in the preset: the code's default
        Assert.Same(schema, schema.WithGameDefaults(Path.Combine(root, "nowhere")));
        // a preset applied on top of these defaults matches the game: what the preset lacks comes from Apocalypse
        File.WriteAllText(Path.Combine(game, "media", "lua", "shared", "Sandbox", "Rising.lua"), "return {\n    VERSION = 5,\n    DayLength = 4,\n}\n");
        var v = SandboxPresets.Plan(SandboxPresets.Find(root, game, "game:Rising"), s).Values.ToDictionary(c => c.Key, c => c.Value);
        Assert.Equal("4", v["DayLength"]);
        Assert.Equal("2", v["Zombies"]);
        // a workspace with the game uses the game's defaults
        var real = GameLocator.FindGameDir();
        if (real is not null) Assert.Equal("4", new Workspace(root, real).Schema.Find(OptionKind.Sandbox, "ZombieRespawn")!.Default);
    }

    [Fact]
    public void AnOldPresetKeepsItsZombieLore()
    {
        Directory.CreateDirectory(SandboxPresets.UserDir(root));
        File.WriteAllText(Path.Combine(SandboxPresets.UserDir(root), "old.cfg"), "Version=1\r\nSpeed=2\r\nWaterShutModifier=30\r\nSomeMod.Option=1\r\n");
        var v = SandboxPresets.Read(SandboxPresets.Find(root, game, "old"), schema);
        Assert.Equal("2", v["ZombieLore.Speed"]);
        Assert.Equal("30", v["WaterShut"]);
        Assert.Equal(["SomeMod.Option"], SandboxPresets.Plan(SandboxPresets.Find(root, game, "old"), schema).Unknown);   // a mod not on this server
    }

    [Fact]
    public void AChallengeGivesWhatItsOnInitWorldSetsAndItsSpawn()
    {
        var dir = Path.Combine(game, "media", "lua", "client", "Challenge");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(game, "media", "lua", "shared", "defines.lua"), "ZombiePopulationMultiplier = {}\nZombiePopulationMultiplier.Insane = \"2.5\"\n");
        File.WriteAllText(Path.Combine(dir, "ChallengeData.lua"), "Events.OnInitWorld.Add(preChallengeInit)\n");
        File.WriteAllText(Path.Combine(dir, "Cold.lua"), """
            Cold = {}
            Cold.Add = function() addChallenge(Cold); end
            Cold.OnGameStart = function() getPlayer():Say("hi") ; getSandboxOptions():getOptionByName("MaximumLooted"):setValue(80) end
            Cold.OnInitWorld = function()
                SandboxVars.Zombies = 1;
                SandboxVars.StarterKit = false
                SandboxVars.MultiplierConfig = { Global = 2, GlobalToggle = false, }
                SandboxVars.ZombieConfig.PopulationMultiplier = ZombiePopulationMultiplier.Insane
                SandboxVars.ZombieLore.Speed=3;
                Events.OnGameStart.Add(Cold.OnGameStart);
            end
            Cold.id = "Cold"; Cold.world = "Muldraugh, KY"; Cold.x = 7971; Cold.y = 12337; Cold.z = -1;
            Events.OnChallengeQuery.Add(Cold.Add)
            """);
        var ch = SandboxPresets.List(root, game).Single(p => p.Challenge);
        Assert.Equal("challenge:Cold", ch.Id);
        Assert.Equal("Challenge_Cold_name", ch.TextKey);
        Assert.Equal(new SpawnPoint(7971, 12337, -1), ch.Spawn);
        var s = schema.WithGameDefaults(game);
        var v = SandboxPresets.Plan(ch, s).Values.ToDictionary(c => c.Key, c => c.Value);
        Assert.Equal("1", v["Zombies"]);
        Assert.Equal("false", v["StarterKit"]);
        Assert.Equal("2.5", v["ZombieConfig.PopulationMultiplier"]);
        Assert.Equal("3", v["ZombieLore.Speed"]);
        Assert.Equal("80", v["MaximumLooted"]);
        Assert.Equal("false", v["MultiplierConfig.GlobalToggle"]);
        Assert.Equal(s.Find(OptionKind.Sandbox, "DayLength")!.Default, v["DayLength"]);   // not set: the default
    }

    [Fact]
    public void TheRealGameChallengesRead()
    {
        var dir = GameLocator.FindGameDir();
        if (dir is null) return;
        var s = schema.WithGameDefaults(dir);
        var list = SandboxPresets.List(root, dir).Where(p => p.Challenge).ToList();
        Assert.True(list.Count >= 6, string.Join(", ", list.Select(p => p.Id)));
        var bunker = list.Single(p => p.Id == "challenge:TheBunker");
        Assert.Equal(new SpawnPoint(7971, 12337, -1), bunker.Spawn);
        var plan = SandboxPresets.Plan(bunker, s);
        var v = plan.Values.ToDictionary(c => c.Key, c => c.Value);
        Assert.Equal("80", v["MaximumLooted"]);
        Assert.Equal("10", v["StartMonth"]);
        foreach (var p in list)
        {
            var pl = SandboxPresets.Plan(p, s);
            Assert.True(pl.Invalid.Count == 0, p.Id + ": " + string.Join(", ", pl.Invalid));
            Assert.NotNull(p.Spawn);
        }
    }

    [Fact]
    public void TheRealGamePresetsReadWithoutUnknownOptions()
    {
        var dir = GameLocator.FindGameDir();
        if (dir is null) return;
        var list = SandboxPresets.List(root, dir);
        list = list.Where(p => !p.Challenge).ToList();
        Assert.Equal(5, list.Count);
        foreach (var p in list)
        {
            var plan = SandboxPresets.Plan(p, schema);
            Assert.True(plan.Unknown.Count == 0, p.Name + ": " + string.Join(", ", plan.Unknown));
            Assert.True(plan.Invalid.Count == 0, p.Name + ": " + string.Join(", ", plan.Invalid));
        }
    }
}
