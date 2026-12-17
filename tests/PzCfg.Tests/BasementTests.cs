using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using PzCfg.Core;

namespace PzCfg.Tests;

/// <summary>
/// Basements: the game's list, the .pzby reader, the placement check and the mod, compared with the world editor's
/// results on the real game (golden\basement-*.json, made by world-editor-mcp\merge\make_golden.py).
/// </summary>
public sealed class BasementTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pzcfg-bsm-" + Guid.NewGuid().ToString("N"));

    public BasementTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }

    private static JsonNode Golden(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "golden", name)))!;

    private static string? Game()
    {
        var game = GameLocator.FindGameDir();
        return game is not null && File.Exists(BasementCatalog.LuaPath(game)) && File.Exists(Path.Combine(game, "media", "maps", "Muldraugh, KY", "23_21.lotheader"))
            ? game : null;
    }

    private const string Lua = """
        procedural_basement_definitions = {
            ["Muldraugh, KY"] = {
                lot_basement_house_07_B = { width=5, height=5, stairx=0, stairy=0, stairDir="N" },
        --        lot_basement_coldwar_bunker_01 = { width=61, height=52, stairx=0, stairy=24, stairDir="N" },
        --    lot_basement_government_06_secret = { width=179, height=109, stairx=22, stairy=57, stairDir="W" },
            },
        }
        procedural_basement_spawn_locations = {
            ["Muldraugh, KY"] = {
                not_a_def = { width=1, height=1, stairx=0, stairy=0, stairDir="N" },
            },
        }
        procedural_basement_access = {
            ["Muldraugh, KY"] = {
                ba_stairs_01 = { width=3, height=4, stairx=1, stairy=1, stairDir="N" },
            },
        }
        """;

    [Fact]
    public void ParsesTheGameListWithCommentedLinesAndTheStairFix()
    {
        var defs = BasementCatalog.Parse(Lua, null);
        Assert.Equal(["lot_basement_coldwar_bunker_01", "lot_basement_government_06_secret", "lot_basement_house_07_B"], defs.Keys.Order(StringComparer.Ordinal));
        Assert.True(defs["lot_basement_house_07_B"].RegisteredByGame);
        var bunker = defs["lot_basement_coldwar_bunker_01"];
        Assert.False(bunker.RegisteredByGame);
        Assert.Equal((61, 52, 0, 24, "N"), (bunker.Width, bunker.Height, bunker.StairX, bunker.StairY, bunker.StairDir));
        var secret = defs["lot_basement_government_06_secret"];
        Assert.Equal(59, secret.StairY);
        Assert.True(secret.StairFixed);
    }

    private sealed class Bin
    {
        private readonly MemoryStream _s = new();
        public Bin I(params int[] v) { foreach (var x in v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, x); _s.Write(b); } return this; }
        public Bin Line(string s) { _s.Write(Encoding.UTF8.GetBytes(s + "\n")); return this; }
        public Bin Raw(byte[] b) { _s.Write(b); return this; }
        public int Length => (int)_s.Length;
        public byte[] Bytes => _s.ToArray();
    }

    /// <summary>A 1x1-chunk, 2-level .pzby: a floor and a crate on (1,2) of the bottom level, the top level empty.</summary>
    private static byte[] Pzby()
    {
        var head = new Bin().Raw("PZBY"u8.ToArray()).I(0, 2).Line("floors_interior_tilesandwood_01_51").Line("crate_01_0")
            .I(1, 1, 2)
            .I(2).Line("storage").I(0, 1, 0, 0, 8, 8, 0).Line("emptyoutside").I(1, 1, 0, 0, 8, 8, 0)
            .I(1, 2, 0, 1);
        var tableAt = head.Length;
        var body = new Bin();
        // attributes: 128 squares skipped in one run
        body.I(-1, 128);
        // squares, level 0: 10 empty, (1,2) = x*8+y = 10 -> floor + crate, then the rest of both levels skipped
        body.I(-1, 10).I(3, 0, 1).I(-1, 128 - 11); // .pzby squares have no room index
        return new Bin().Raw(head.Bytes).I(tableAt + 8, 0).Raw(body.Bytes).Bytes;
    }

    [Fact]
    public void ReadsAPzbyBuildingAndItsSquares()
    {
        var f = PzbyFile.Parse(Pzby());
        Assert.Equal((1, 1, 2), (f.WidthChunks, f.HeightChunks, f.Levels));
        Assert.Equal(["storage", "emptyoutside"], f.Rooms.Select(r => r.Name));
        Assert.Equal(1, f.Rooms[1].Level);
        var sq = Assert.Single(f.Squares(0));
        Assert.Equal((1, 2), (sq.X, sq.Y));
        Assert.Equal(["floors_interior_tilesandwood_01_51", "crate_01_0"], sq.Tiles);
        Assert.Empty(f.Squares(1));
        var path = Path.Combine(_dir, "b.pzby");
        File.WriteAllBytes(path, Pzby());
        Assert.Equal(2, BasementCatalog.PzbyLevels(path));
    }

    [Fact]
    public void ProjectSurvivesTheProjectFileAndCanBeReadBackFromLua()
    {
        var mods = Path.Combine(_dir, "mods");
        var dir = Path.Combine(mods, "MyBunker");
        var lua = Path.Combine(dir, "42", "media", "lua", "shared", "MyBunker", "Basements.lua");
        Directory.CreateDirectory(Path.GetDirectoryName(lua)!);
        File.WriteAllText(lua, """
            local spawnLocations = {
                { x=5997, y=5414, stairDir="N", choices={"lot_basement_coldwar_bunker_01"} },
                { x=10, y=20, z=1, stairDir="W", choices={"lot_basement_house_42"}, access="ba_stairs_01" },
            }
            local function addBasements() local api = Basements.getAPIv1() end
            """);
        File.WriteAllText(Path.Combine(dir, "42", "mod.info"), "name=My bunker\nid=MyBunker\n");
        Directory.CreateDirectory(Path.Combine(mods, "OtherMod"));
        var p = Assert.Single(BasementProject.List(mods));
        Assert.Equal(("MyBunker", "My bunker"), (p.ModId, p.Name));
        Assert.Equal(new BasementPlacement("lot_basement_coldwar_bunker_01", 5997, 5414, 0, "N"), p.Placements[0]);
        Assert.Equal(new BasementPlacement("lot_basement_house_42", 10, 20, 1, "W", "ba_stairs_01"), p.Placements[1]);

        File.WriteAllText(Path.Combine(dir, BasementProject.FileName), p.ToJson().ToJsonString());
        var again = BasementProject.Open(dir);
        Assert.Equal(p.Placements, again.Placements);
        Assert.Equal(p.Name, again.Name);
    }

    [Fact]
    public void WritingRefusesAForeignFolderAndBacksUpOwnFiles()
    {
        var defs = BasementCatalog.Parse(Lua, null);
        var cat = BasementCatalog.Create(_dir, defs);
        var mods = Path.Combine(_dir, "mods");
        var backups = Path.Combine(_dir, "backups");
        Directory.CreateDirectory(Path.Combine(mods, "Taken"));
        File.WriteAllText(Path.Combine(mods, "Taken", "x.txt"), "keep");
        var p = new BasementProject { ModId = "Taken", Name = "T", Placements = [new("lot_basement_house_07_B", 100, 100, 0, "N")] };
        Assert.Throws<InvalidOperationException>(() => BasementMod.Write(cat, null, p, mods, backups));
        Assert.Throws<ArgumentException>(() => BasementMod.Write(cat, null, new BasementProject { ModId = "bad id", Placements = p.Placements }, mods, backups));

        p.ModId = "Mine";
        var w1 = BasementMod.Write(cat, null, p, mods, backups);
        Assert.Null(w1.BackupDir);
        Assert.True(Directory.Exists(Path.Combine(mods, "Mine", "common")));
        Assert.True(File.Exists(Path.Combine(mods, "Mine", "42", "mod.info")));
        var w2 = BasementMod.Write(cat, null, p, mods, backups);
        Assert.NotNull(w2.BackupDir);
        Assert.True(File.Exists(Path.Combine(w2.BackupDir!, "42", "media", "lua", "shared", "Mine", "Basements.lua")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(mods, "Taken", "x.txt")));
    }

    [Theory]
    [InlineData("moved", false)]
    [InlineData("demolished", false)]
    [InlineData("cleared", false)]
    [InlineData(null, true)]
    public void AModWithItsOwnMapIsLeftToTheWorldEditor(string? key, bool mapsDir)
    {
        // Houses moved or demolished there give the mod its own map; rewriting Basements.lua without it loses the basements.
        var cat = BasementCatalog.Create(_dir, BasementCatalog.Parse(Lua, null));
        var mods = Path.Combine(_dir, "mods");
        var dir = Path.Combine(mods, "Own");
        Directory.CreateDirectory(Path.Combine(dir, "42"));
        if (mapsDir) Directory.CreateDirectory(Path.Combine(dir, "42", "media", "maps", "Own"));
        var extra = key is null ? "" : $", \"{key}\": [ {{ \"bbox\": [1, 2, 3, 4] }} ]";
        var json = $$"""{ "mod_id": "Own", "name": "Own", "map": "Muldraugh, KY", "placements": []{{extra}} }""";
        File.WriteAllText(Path.Combine(dir, BasementProject.FileName), json);
        Assert.True(BasementMod.HasOwnMap(dir));
        var p = new BasementProject { ModId = "Own", Name = "Own", Placements = [new("lot_basement_house_07_B", 200, 200, 0, "N")] };
        var ex = Assert.Throws<InvalidOperationException>(() => BasementMod.Write(cat, null, p, mods, Path.Combine(_dir, "backups")));
        Assert.Equal("bsmOwnMap", ex.Message);
        Assert.Equal(json, File.ReadAllText(Path.Combine(dir, BasementProject.FileName)));
        Assert.False(BasementMod.HasOwnMap(Path.Combine(mods, "None")));
    }

    [Fact]
    public void SavingKeepsTheWorldEditorsOwnProjectKeysAndFiles()
    {
        var cat = BasementCatalog.Create(_dir, BasementCatalog.Parse(Lua, null));
        var mods = Path.Combine(_dir, "mods");
        var dir = Path.Combine(mods, "Moved");
        Directory.CreateDirectory(Path.Combine(dir, "42", "media", "lua", "client", "Moved"));
        File.WriteAllText(Path.Combine(dir, "42", "media", "lua", "client", "Moved", "BunkerLift.lua"), "-- lift");
        File.WriteAllText(Path.Combine(dir, BasementProject.FileName), """
            { "mod_id": "Moved", "name": "Moved", "map": "Muldraugh, KY",
              "placements": [ { "basement": "lot_basement_house_07_B", "x": 100, "y": 100, "z": 0, "stairDir": "N", "access": null } ],
              "moved": [], "view": { "zoom": 3, "to": [30, 40] } }
            """);
        // The window sends only the fields it shows: a new project with another placement.
        var p = new BasementProject { ModId = "Moved", Name = "Moved", Placements = [new("lot_basement_house_07_B", 200, 200, 0, "N")] };
        var w = BasementMod.Write(cat, null, p, mods, Path.Combine(_dir, "backups"));
        var saved = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, BasementProject.FileName)))!;
        Assert.Equal(30, saved["view"]!["to"]![0]!.GetValue<int>());
        Assert.Empty(saved["moved"]!.AsArray());
        Assert.Equal(200, saved["placements"]![0]!["x"]!.GetValue<int>());
        // The world editor's single-player lift goes (no placement here has a lift); it stays in the backup.
        Assert.False(File.Exists(Path.Combine(dir, "42", "media", "lua", "client", "Moved", "BunkerLift.lua")));
        Assert.Equal("-- lift", File.ReadAllText(Path.Combine(w.BackupDir!, "42", "media", "lua", "client", "Moved", "BunkerLift.lua")));
        Assert.Equal(saved.ToJsonString(), BasementProject.Open(dir).ToJson().ToJsonString());
    }

    [Fact]
    public void CatalogMatchesTheWorldEditorOnTheGame()
    {
        var game = Game();
        if (game is null) Assert.Skip("the game is not installed");
        var cat = BasementCatalog.Load(game)!;
        var g = Golden("basement-catalog.json");
        Assert.Equal(g["total_with_pzby"]!.GetValue<int>(), cat.Items().Count());
        foreach (var it in g["items"]!.AsArray())
        {
            var d = cat.Def(it!["name"]!.GetValue<string>())!;
            Assert.Equal((it["width"]!.GetValue<int>(), it["height"]!.GetValue<int>(), it["stairx"]!.GetValue<int>(), it["stairy"]!.GetValue<int>(),
                it["stairDir"]!.GetValue<string>(), it["levels"]!.GetValue<int>(), it["registered_by_game"]!.GetValue<bool>()),
                (d.Width, d.Height, d.StairX, d.StairY, d.StairDir, d.Levels!.Value, d.RegisteredByGame));
        }
        // Every catalog entry has our name, and its building file reads.
        var texts = BasementCatalog.Texts;
        Assert.All(cat.Items(), d => Assert.True(texts.ContainsKey(d.Name), d.Name));
        var bunker = cat.Pzby("lot_basement_coldwar_bunker_01")!;
        Assert.Equal(4, bunker.Levels);
        Assert.Contains(bunker.Rooms, r => r.Name == "emptyoutside");
        Assert.True(bunker.Squares(0).Count > 1000);
    }

    [Fact]
    public void PlacementCheckMatchesTheWorldEditorOnTheGame()
    {
        var game = Game();
        if (game is null) Assert.Skip("the game is not installed");
        var cat = BasementCatalog.Load(game)!;
        var lots = new MapLots(game, [], null);
        var uk = AppTexts.Load("uk");
        foreach (var c in Golden("basement-checks.json")["cases"]!.AsArray())
        {
            var input = c!["input"]!;
            var want = c["output"]!;
            var project = input["project"] is JsonObject po
                ? po["placements"]!.AsArray().Select(q => new BasementPlacement(q!["basement"]!.GetValue<string>(), q["x"]!.GetValue<int>(), q["y"]!.GetValue<int>())).ToList()
                : null;
            var r = BasementCheck.Check(cat, lots, input["basement"]!.GetValue<string>(), input["x"]!.GetValue<int>(), input["y"]!.GetValue<int>(), project);
            var name = c["case"]!.GetValue<string>();
            Assert.True(want["status"]!.GetValue<string>() == r.Status, $"{name}: {r.Status}");
            Assert.Equal(want["problems"]!.AsArray().Select(x => x!.GetValue<string>()), r.Problems.Select(m => BasementTexts.Format(uk, m)));
            Assert.Equal(want["warnings"]!.AsArray().Select(x => x!.GetValue<string>()), r.Warnings.Select(m => BasementTexts.Format(uk, m)));
            var f = want["footprint"]!;
            Assert.Equal((f["x"]!.GetValue<int>(), f["y"]!.GetValue<int>(), f["w"]!.GetValue<int>(), f["h"]!.GetValue<int>(), f["levels"]!.GetValue<int>()),
                (r.Footprint.X, r.Footprint.Y, r.Footprint.W, r.Footprint.H, r.Footprint.Levels!.Value));
            Assert.Equal(want["entry"]!.AsArray().Select(x => x!.GetValue<int>()), r.Entry);
        }
    }

    [Theory]
    [InlineData("basement-mod-one.json")]
    [InlineData("basement-mod-two.json")]
    public void ModFilesMatchTheWorldEditor(string golden)
    {
        var game = Game();
        if (game is null) Assert.Skip("the game is not installed");
        var cat = BasementCatalog.Load(game)!;
        var g = Golden(golden);
        var input = g["input"]!;
        var p = new BasementProject
        {
            ModId = input["mod_id"]!.GetValue<string>(),
            Name = input["name"]!.GetValue<string>(),
            Placements = input["placements"]!.AsArray().Select(q => new BasementPlacement(q!["basement"]!.GetValue<string>(),
                q["x"]!.GetValue<int>(), q["y"]!.GetValue<int>(), 0, q["stairDir"]!.GetValue<string>())).ToList(),
        };
        var built = BasementMod.Build(cat, new MapLots(game, [], null), p);
        Assert.Empty(built.Warnings);
        Assert.Equal(g["definitions_added"]!.AsArray().Select(x => x!.GetValue<string>()), built.DefinitionsAdded);
        foreach (var (path, text) in g["files"]!.AsObject())
        {
            var want = text!.GetValue<string>().Replace("-- Generated by the worlded MCP bridge.", "-- Generated by PZ Server Config.");
            Assert.Equal(want, built.Files[path]);
        }
        Assert.Contains(BasementProject.FileName, built.Files.Keys);
    }

    [Fact]
    public void LiftStopsMatchTheWorldEditorOnTheGame()
    {
        var game = Game();
        if (game is null) Assert.Skip("the game is not installed");
        var cat = BasementCatalog.Load(game)!;
        var cases = Golden("basement-lifts.json").AsArray();
        Assert.True(cases.Count >= 9);
        foreach (var c in cases)
        {
            var name = c!["basement"]!.GetValue<string>();
            var lift = BasementLifts.For(cat, new BasementPlacement(name, c["x"]!.GetValue<int>(), c["y"]!.GetValue<int>(), c["z"]!.GetValue<int>()));
            if (c["lift"] is not JsonObject w)
            {
                Assert.True(lift is null, name);
                continue;
            }
            Assert.NotNull(lift);
            int G(JsonNode n, string k) => n[k]!.GetValue<int>();
            Assert.Equal((G(w, "x1"), G(w, "y1"), G(w, "x2"), G(w, "y2"), G(w, "zmin"), G(w, "zmax")), (lift.X1, lift.Y1, lift.X2, lift.Y2, lift.ZMin, lift.ZMax));
            var s = w["surface"]!;
            Assert.Equal(new BasementLiftStop(G(s, "x"), G(s, "y"), G(s, "z")), lift.Surface);
            Assert.Equal(w["floors"]!.AsArray().Select(f => new BasementLiftStop(G(f!, "x"), G(f!, "y"), G(f!, "z"))), lift.Floors);
        }
    }

    [Fact]
    public void ABunkerGetsItsLiftStopsAndLosesThemWhenRemoved()
    {
        var game = Game();
        if (game is null) Assert.Skip("the game is not installed");
        var cat = BasementCatalog.Load(game)!;
        var mods = Path.Combine(_dir, "mods");
        var p = new BasementProject { ModId = "Lifted", Name = "Lifted", Placements = [new("lot_basement_coldwar_bunker_01", 5997, 5414)] };
        var built = BasementMod.Build(cat, null, p);
        var lift = Assert.Single(built.Lifts);
        Assert.Equal([new BasementLiftStop(5997, 5414, -4)], lift.Floors);
        var data = built.Files["42/media/lua/shared/Lifted/BunkerLiftData.lua"];
        Assert.Contains("key = \"Lifted:0\"", data);
        Assert.Contains("surface = { x = 5997, y = 5413, z = 0 }, floors = { { x = 5997, y = 5414, z = -4 } }", data);
        Assert.Contains("table.insert(BunkerLift.lifts, ", data); // read by the separate Bunker Lift mod
        // Only the stops: the lift code is the Bunker Lift mod, and the basement mod does not require it.
        Assert.DoesNotContain(built.Files.Keys, k => k.Contains("/client/") || k.Contains("/server/") || k.EndsWith("Core.lua"));
        Assert.DoesNotContain("require", built.Files["42/mod.info"]);

        var data0 = Path.Combine(mods, "Lifted", "42", "media", "lua", "shared", "Lifted", "BunkerLiftData.lua");
        BasementMod.Write(cat, null, p, mods, Path.Combine(_dir, "backups"));
        Assert.True(File.Exists(data0));
        // A one-level house basement has no lift: saving the project without the bunker removes the lift.
        p.Placements = [new("lot_basement_house_07_B", 6082, 5345)];
        Assert.Empty(BasementMod.Build(cat, null, p).Lifts);
        var w = BasementMod.Write(cat, null, p, mods, Path.Combine(_dir, "backups"));
        Assert.All(BasementLifts.AllPaths("Lifted"), rel => Assert.False(File.Exists(Path.Combine(mods, "Lifted", rel))));
        Assert.True(File.Exists(Path.Combine(w.BackupDir!, "42", "media", "lua", "shared", "Lifted", "BunkerLiftData.lua")));
    }
}
