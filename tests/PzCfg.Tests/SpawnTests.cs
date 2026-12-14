using PzCfg.Core;

namespace PzCfg.Tests;

public sealed class SpawnTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pzcfg-spawn-" + Guid.NewGuid().ToString("N"));

    public SpawnTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Server"));
        File.WriteAllText(Path.Combine(_dir, "Server", "test.ini"), "Map=Muldraugh, KY\n");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const string Vanillaish = """
        function SpawnPoints()
            local poor = {
                { posX = 10, posY = 20, posZ = 0 },
                { posX = 11, posY = 21, posZ = 0 },
            }
            local rich = {
            {
                posX = 30, posY = 40, posZ = 1 },
            }
            return {
                chef = mergeTable(poor, rich),
                unemployed = poor,
                old = { { worldX = 2, worldY = 3, posX = 5, posY = 6 } },
            }
        end
        """;

    [Fact]
    public void ReadsLocalsMergeTableAndOldFormat()
    {
        var profs = Spawns.ReadPoints(Vanillaish).ToDictionary(p => p.Name, p => p.Points);
        Assert.Equal(3, profs["chef"].Count);
        Assert.Equal(new SpawnPoint(30, 40, 1), profs["chef"][2]);
        Assert.Equal(2, profs["unemployed"].Count);
        Assert.Equal(new SpawnPoint(605, 906, 0), profs["old"][0]);
    }

    [Fact]
    public void SandboxHasNoIo()
    {
        Assert.ThrowsAny<Exception>(() => Spawns.ReadPoints("function SpawnPoints() return { unemployed = { { posX = io.open('x'), posY = 1 } } } end"));
    }

    [Fact]
    public void RegionsRoundTrip()
    {
        var regions = new List<SpawnRegion>
        {
            new() { Name = "Muldraugh, KY", File = "media/maps/Muldraugh, KY/spawnpoints.lua" },
            new() { Name = "Мій \"сервер\"", ServerFile = "test_spawnpoints.lua" },
            new()
            {
                Name = "Inline", Inline = true,
                Professions = [new SpawnProfession { Name = "unemployed", Points = [new SpawnPoint(1, 2, -1)] },
                               new SpawnProfession { Name = "odd-name", Points = [new SpawnPoint(3, 4, 0)] }],
            },
        };
        var text = Spawns.WriteRegions(regions);
        var back = Spawns.ReadRegions(text);
        Assert.Equal(3, back.Count);
        Assert.Equal("media/maps/Muldraugh, KY/spawnpoints.lua", back[0].File);
        Assert.Equal("Мій \"сервер\"", back[1].Name);
        Assert.Equal("test_spawnpoints.lua", back[1].ServerFile);
        Assert.True(back[2].Inline);
        Assert.Equal(new SpawnPoint(1, 2, -1), back[2].Professions.Single(p => p.Name == "unemployed").Points[0]);
        Assert.Contains("[\"odd-name\"]", text);
        Assert.Equal(Spawns.WriteRegions(back), text);
    }

    [Fact]
    public void ValidateNeedsUnemployedAndPoints()
    {
        var r = new SpawnRegion
        {
            Name = "x", ServerFile = "x.lua",
            Professions = [new SpawnProfession { Name = "chef", Points = [] }],
        };
        var codes = Spawns.Validate([r]).Select(e => e.Code).ToList();
        Assert.Contains("spawn.unemployed", codes);
        Assert.Contains("spawn.profEmpty", codes);
        Assert.Contains("spawn.file", Spawns.Validate([new SpawnRegion { Name = "y", ServerFile = "..\\evil.lua" }]).Select(e => e.Code));
        Assert.Contains("spawn.point", Spawns.Validate([new SpawnRegion
        {
            Name = "z", Inline = true,
            Professions = [new SpawnProfession { Name = "unemployed", Points = [new SpawnPoint(1, 1, 99)] }],
        }]).Select(e => e.Code));
    }

    [Fact]
    public void SaveWritesBothFilesWithBackupAndLoadsBack()
    {
        var cfg = ServerConfig.Open(_dir, "test");
        File.WriteAllText(Spawns.RegionsPath(cfg), "function SpawnRegions() return {} end");
        var regions = new List<SpawnRegion>
        {
            new()
            {
                Name = "test", ServerFile = "test_spawnpoints.lua",
                Professions = [new SpawnProfession { Name = "unemployed", Points = [new SpawnPoint(100, 200, 0)] }],
            },
        };
        var r = Spawns.Save(cfg, regions);
        Assert.True(r.Ok);
        Assert.Equal(2, r.Written.Count);
        Assert.True(File.Exists(Path.Combine(r.BackupDir!, "test_spawnregions.lua")));

        var set = Spawns.Load(cfg, null, []);
        Assert.True(set.Exists);
        var reg = Assert.Single(set.Regions);
        Assert.Null(reg.Error);
        Assert.Equal(new SpawnPoint(100, 200, 0), reg.Professions[0].Points[0]);

        var again = Spawns.Save(cfg, set.Regions);
        Assert.True(again.Ok);
        Assert.Empty(again.Written);

        // Restore brings back the regions file and the points file it did not have before.
        Backups.Restore(cfg, Path.GetFileName(r.BackupDir!));
        Assert.Equal("function SpawnRegions() return {} end", File.ReadAllText(Spawns.RegionsPath(cfg)));
    }

    [Fact]
    public void BrokenRegionsFileIsReported()
    {
        var cfg = ServerConfig.Open(_dir, "test");
        File.WriteAllText(Spawns.RegionsPath(cfg), "function SpawnRegions() return { end");
        var set = Spawns.Load(cfg, null, []);
        Assert.NotNull(set.Error);
    }

    [Fact]
    public void GameFilesWhenInstalled()
    {
        var game = GameLocator.FindGameDir();
        if (game is null) return;
        var available = Spawns.Available(game, []);
        Assert.Contains(available, a => a.Name == "Muldraugh, KY");
        foreach (var a in available)
        {
            var profs = Spawns.ReadPoints(File.ReadAllText(Path.Combine(game, a.File)));
            Assert.Contains(profs, p => p.Name == Spawns.Unemployed && p.Points.Count > 0);
        }
        var tr = Translations.Load(game, [], "EN");
        var list = Spawns.Professions(game, tr, "EN");
        Assert.Equal("unemployed", list[0].Id);
        Assert.True(list.Count >= 20);

        using var pyramid = MapPyramid.TryOpen(MapPyramid.Candidates(game, [], null).First().Path, "Muldraugh, KY");
        Assert.NotNull(pyramid);
        Assert.True(pyramid!.Levels >= 3);
        Assert.NotNull(pyramid.Tile(pyramid.Levels - 1, 0, 0));
    }
}
