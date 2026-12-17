using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>World mods made by the world editor: finding the editor, telling built mods from drafts, putting one on the server.</summary>
public class WorldModsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pzcfg-world-" + Guid.NewGuid().ToString("N"));

    public WorldModsTests() => Directory.CreateDirectory(root);

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    private string Write(string rel, string text = "x")
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    private string BuiltMod(string modsDir, string id, bool lift = false, string? map = null)
    {
        Write($@"{modsDir}\{id}\worlded-project.json", $$"""{"mod_id":"{{id}}","name":"Нора {{id}}","placements":[{"basement":"a"},{"basement":"b"}]}""");
        Write($@"{modsDir}\{id}\42\mod.info", $"name=Нора {id}\nid={id}\n");
        Write($@"{modsDir}\{id}\42\media\lua\shared\{id}\Basements.lua", "{x=1, y=2, stairDir=\"N\", choices={\"a\"}}");
        if (lift) Write($@"{modsDir}\{id}\42\media\lua\shared\{id}\BunkerLiftData.lua", "return {}");
        if (map is not null) Write($@"{modsDir}\{id}\42\media\maps\{map}\map.info", "title=x");
        var t = DateTime.UtcNow.AddMinutes(-5);
        File.SetLastWriteTimeUtc(Path.Combine(root, modsDir, id, "worlded-project.json"), t);
        File.SetLastWriteTimeUtc(Path.Combine(root, modsDir, id, "42", "mod.info"), t.AddMinutes(1));
        return Path.Combine(root, modsDir, id);
    }

    [Fact]
    public void TheEditorIsFoundNextToTheAppsFolder()
    {
        Write(@"work\apps\pz-world-editor\worldeditor.py");
        Write(@"work\apps\pz-world-editor\WorldEditor.cmd");
        var exe = Path.Combine(root, @"work\apps\server-config\src\PzCfg.App\bin\Release");
        Directory.CreateDirectory(exe);
        var found = WorldEditorApp.Find(null, exe);
        Assert.Equal(Path.Combine(root, @"work\apps\pz-world-editor"), found);
        Assert.Equal(Path.Combine(root, "work"), WorldEditorApp.WorkDir(found!));
        Assert.Equal(Path.Combine(root, @"work\mods"), WorldEditorApp.ModsDir(found!));
        Assert.EndsWith("WorldEditor.cmd", WorldEditorApp.Entry(found!));
        // A folder chosen in the settings wins; a folder without the editor is not one.
        Write(@"elsewhere\ed\worldeditor.py");
        Assert.Equal(Path.Combine(root, @"elsewhere\ed"), WorldEditorApp.Find(Path.Combine(root, @"elsewhere\ed"), exe));
        Assert.Equal(found, WorldEditorApp.Find(Path.Combine(root, "elsewhere"), exe));
        Assert.Null(WorldEditorApp.Find(null, Path.Combine(root, "elsewhere")));
        Assert.Equal("mod=My%20Mod&x=10&y=20", WorldEditorApp.Query("My Mod", 10, 20));
        Assert.Equal("", WorldEditorApp.Query(null));
    }

    [Fact]
    public void AnInstalledEditorIsItsOwnWorkFolder()
    {
        Write(@"inst\PzWorldEditor.exe");
        Write(@"inst\PzWorldEditor.json");
        var dir = Path.Combine(root, "inst");
        Assert.True(WorldEditorApp.IsEditor(dir));
        Assert.Equal(dir, WorldEditorApp.Find(dir, null));
        Assert.Equal(dir, WorldEditorApp.WorkDir(dir));
        Assert.EndsWith("PzWorldEditor.exe", WorldEditorApp.Entry(dir));
        Write(@"half\PzWorldEditor.exe");  // an exe without the installer's marker is not an installation
        Assert.False(WorldEditorApp.IsEditor(Path.Combine(root, "half")));
    }

    [Fact]
    public void SpawnsInsideBunkersWithALiftElseAtTheEntrance()
    {
        Write(@"m\42\media\lua\shared\M\BunkerLiftData.lua",
            """if not BunkerLift.added["M:0"] then table.insert(BunkerLift.lifts, { key = "M:0", name = "b", x1 = 8153, y1 = 12340, x2 = 8332, y2 = 12449, zmin = -17, zmax = 0, surface = { x = 8174, y = 12399, z = 0 }, floors = { { z = -13, x = 8175, y = 12399 }, { z = -14, x = 8179, y = 12399 } } }) end""");
        Write(@"m\42\media\lua\shared\M\Basements.lua", """
            local spawnLocations = {
                { x=8175, y=12399, stairDir="W", choices={"b"} },
                { x=10600, y=9309, stairDir="N", choices={"h"} },
            }
            """);
        Assert.Equal([new WorldSpawn(8175, 12399, -13, true, true), new WorldSpawn(10600, 9309, 0, false, true)], WorldMods.Spawns(Path.Combine(root, "m")));
        Assert.Empty(WorldMods.Spawns(Path.Combine(root, "none")));
        // The editor's own points win: a free square in the biggest room
        Write(@"m\42\worlded-spawns.json", """{"api": 1, "spawns": [{"index": 0, "basement": "b", "entry": {"x": 8175, "y": 12399, "z": 0}, "x": 8190, "y": 12380, "z": -13, "room": "hall", "free": true}, {"index": 1, "basement": "h", "x": 10601, "y": 9312, "z": -1, "free": false}]}""");
        Assert.Equal([new WorldSpawn(8190, 12380, -13, true), new WorldSpawn(10601, 9312, -1, true)], WorldMods.Spawns(Path.Combine(root, "m")));
        Write(@"m\42\worlded-spawns.json", """{"api": 1, "spawns": [{"kind": "start", "x": 8000, "y": 12000, "z": 0}, {"kind": "basement", "index": 0, "x": 8190, "y": 12380, "z": -13}]}""");
        Assert.Equal([new WorldSpawn(8000, 12000, 0, false)], WorldMods.Spawns(Path.Combine(root, "m")));
        // The editor's api/mod_spawns answer for an old mod: a point it could not check for free floor is a guess
        var answer = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""{"api": 1, "source": "lua", "spawns": [{"kind": "basement", "x": 8179, "y": 12426, "z": -13, "room": "hall", "free": true}, {"kind": "basement", "x": 6034, "y": 5415, "z": -4, "free": false}], "missing": []}""")!;
        Assert.Equal([new WorldSpawn(8179, 12426, -13, true), new WorldSpawn(6034, 5415, -4, true, true)], WorldMods.SpawnRows(answer, uncheckedIsGuess: true));
        Write(@"m\42\worlded-spawns.json", """{"api": 2, "spawns": []}""");  // a format this app does not know: as before
        Assert.Equal(2, WorldMods.Spawns(Path.Combine(root, "m")).Count);
    }

    [Fact]
    public void OldModCopiesAreKeptToThreePerMod()
    {
        foreach (var t in new[] { "20261201-100000", "20261202-100000", "20261203-100000", "20261204-100000", "20261205-100000" })
            Write($@"bk\Bunker-{t}\42\mod.info");
        Write(@"bk\Other-20261201-100000\42\mod.info");
        Write(@"bk\not a copy\x.txt");
        var removed = BackupSpace.PruneMods(Path.Combine(root, "bk"));
        Assert.Equal(["Bunker-20261201-100000", "Bunker-20261202-100000"], removed.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(["Bunker-20261203-100000", "Bunker-20261204-100000", "Bunker-20261205-100000", "Other-20261201-100000", "not a copy"],
            Directory.GetDirectories(Path.Combine(root, "bk")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AChosenWorkFolder()
    {
        // "mods" itself means the folder above it; a project in mods\ or PZ Mapping Tools makes it known
        Write(@"w1\mods\Bunker\worlded-project.json");
        Assert.Equal((Path.Combine(root, "w1"), true), WorldEditorApp.NormalizeWork(Path.Combine(root, @"w1\mods")));
        Assert.Equal((Path.Combine(root, "w1"), true), WorldEditorApp.NormalizeWork(Path.Combine(root, @"w1\")));
        Write(@"w2\tools\PZ_Mapping_Tools\bin\PZWorldEd.exe");
        Assert.True(WorldEditorApp.NormalizeWork(Path.Combine(root, "w2")).Known);
        Directory.CreateDirectory(Path.Combine(root, @"w3\mods\NotAProject"));
        Assert.Equal((Path.Combine(root, "w3"), false), WorldEditorApp.NormalizeWork(Path.Combine(root, "w3")));
    }

    [Fact]
    public void BuiltModsDraftsAndOtherMods()
    {
        BuiltMod("mods", "Built", lift: true, map: "Muldraugh Moved");
        Write(@"mods\Draft\worlded-project.json", """{"mod_id":"Draft","name":"Чернетка","placements":[]}""");
        var stale = BuiltMod("mods", "Stale");
        File.SetLastWriteTimeUtc(Path.Combine(stale, "worlded-project.json"), DateTime.UtcNow);
        Write(@"mods\Other\42\mod.info", "name=Other\nid=Other\n");
        var list = WorldMods.List(Path.Combine(root, "mods"));
        Assert.Equal(["Built", "Stale", "Draft"], list.Select(m => m.Id).OrderBy(x => x == "Draft").ThenBy(x => x));
        var b = list.Single(m => m.Id == "Built");
        Assert.True(b.Built);
        Assert.False(b.Stale);
        Assert.True(b.Lift);
        Assert.Equal(["Muldraugh Moved"], b.Maps);
        Assert.Equal(2, b.Basements);
        Assert.Equal("Нора Built", b.Name);
        Assert.False(list.Single(m => m.Id == "Draft").Built);
        Assert.True(list.Single(m => m.Id == "Stale").Stale);
        Assert.Empty(WorldMods.List(Path.Combine(root, "missing")));
    }

    [Fact]
    public void InstallCopiesWithoutTheProjectAndKeepsTheOldCopy()
    {
        var src = BuiltMod(@"work\mods", "Nora", lift: true);
        var profileMods = Path.Combine(root, @"profile\mods");
        var backups = Path.Combine(root, @"profile\pzcfg-backups\_mods");
        var first = WorldMods.Install(src, profileMods, backups);
        Assert.Null(first.Backup);
        Assert.True(File.Exists(Path.Combine(first.Dir, @"42\media\lua\shared\Nora\Basements.lua")));
        Assert.False(File.Exists(Path.Combine(first.Dir, "worlded-project.json")));
        Assert.Equal(WorldMods.Fingerprint(src), WorldMods.Fingerprint(first.Dir));

        // A new build in the editor: the server's copy is older until it is installed again.
        File.WriteAllText(Path.Combine(src, @"42\media\lua\shared\Nora\Basements.lua"), "changed");
        Assert.NotEqual(WorldMods.Fingerprint(src), WorldMods.Fingerprint(first.Dir));
        var second = WorldMods.Install(src, profileMods, backups);
        Assert.NotNull(second.Backup);
        Assert.Equal("{x=1, y=2, stairDir=\"N\", choices={\"a\"}}", File.ReadAllText(Path.Combine(second.Backup!, @"42\media\lua\shared\Nora\Basements.lua")));
        Assert.Equal("changed", File.ReadAllText(Path.Combine(second.Dir, @"42\media\lua\shared\Nora\Basements.lua")));
        Assert.Equal(WorldMods.Fingerprint(src), WorldMods.Fingerprint(second.Dir));

        // A draft is not put on a server.
        Write(@"work\mods\Draft\worlded-project.json", """{"mod_id":"Draft","placements":[]}""");
        var ex = Assert.Throws<InvalidOperationException>(() => WorldMods.Install(Path.Combine(root, @"work\mods\Draft"), profileMods, backups));
        Assert.Equal("world.notBuilt", ex.Message);
    }
}
