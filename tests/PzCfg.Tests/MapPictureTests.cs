using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PzCfg.Core;

namespace PzCfg.Tests;

/// <summary>Compiled map cells, texture packs and the pictures drawn from them, on small files written the game's way.</summary>
public sealed class MapPictureTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pzcfg-maps-" + Guid.NewGuid().ToString("N"));

    public MapPictureTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }

    private sealed class Bin
    {
        private readonly MemoryStream _s = new();
        public Bin I(params int[] v) { foreach (var x in v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, x); _s.Write(b); } return this; }
        public Bin Line(string s) { _s.Write(Encoding.UTF8.GetBytes(s + "\n")); return this; }
        public Bin Raw(byte[] b) { _s.Write(b); return this; }
        public Bin Str(string s) { var b = Encoding.UTF8.GetBytes(s); I(b.Length); _s.Write(b); return this; }
        public int Length => (int)_s.Length;
        public byte[] Bytes => _s.ToArray();
    }

    private static readonly string[] Tiles = ["blends_natural_01_16", "floors_interior_tilesandwood_01_51", "blends_natural_02_0", "walls_exterior_house_01_0"];

    /// <summary>A version-1 header: 4 tiles, levels 0..1, a two-room house (kitchen, bedroom upstairs) and a shed.</summary>
    private static byte[] Header() => new Bin().Raw("LOTH"u8.ToArray()).I(1, Tiles.Length)
        .Line(Tiles[0]).Line(Tiles[1]).Line(Tiles[2]).Line(Tiles[3] + "\r")
        .I(8, 8, 0, 1)
        .I(3)
        .Line("kitchen").I(0, 1, 10, 10, 4, 3, 1, 7, 10, 11)   // level 0, one rect, one object (type 7 at 10,11)
        .Line("bedroom").I(1, 1, 10, 10, 4, 3, 0)
        .Line("shed").I(0, 1, 30, 30, 2, 2, 0)
        .I(2, 2, 0, 1, 1, 2)                                  // building 0 = rooms 0, 1; building 1 = room 2
        .Raw(new byte[1024]).Bytes;

    /// <summary>
    /// A version-1 pack. Chunk 0 (squares 0..7): level 0 has grass everywhere, a floor with a wall on (1,0), water on (2,0);
    /// level 1 is skipped with a run. Every other chunk is empty (one run per level).
    /// </summary>
    private static byte[] Pack()
    {
        const int chunks = 32 * 32;
        var table = new int[chunks];
        var body = new Bin();
        var start = 8 + 4 + chunks * 8;
        for (var c = 0; c < chunks; c++)
        {
            table[c] = start + body.Length;
            if (c != 0) { body.I(-1, 128); continue; }
            for (var x = 0; x < 8; x++)
                for (var y = 0; y < 8; y++)
                {
                    if (x == 1 && y == 0) body.I(3, -1, 1, 3);       // floor + wall
                    else if (x == 2 && y == 0) body.I(2, -1, 2);     // water
                    else body.I(2, -1, 0);                           // grass
                }
            body.I(-1, 64);
        }
        var head = new Bin().Raw("LOTP"u8.ToArray()).I(1, chunks);
        foreach (var t in table) head.I(t, 0);
        return head.Raw(body.Bytes).Bytes;
    }

    private string MapDir()
    {
        var d = Path.Combine(_dir, "media", "maps", "Test Map");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "map.info"), "title=Test\n");
        File.WriteAllBytes(Path.Combine(d, "3_4.lotheader"), Header());
        File.WriteAllBytes(Path.Combine(d, "world_3_4.lotpack"), Pack());
        return d;
    }

    [Fact]
    public void HeaderAndSquaresAreReadLikeTheGame()
    {
        var h = LotHeader.Parse(Header());
        Assert.Equal(1, h.Version);
        Assert.Equal(Tiles, h.Tiles);
        Assert.Equal((0, 1), (h.MinLevel, h.MaxLevel));
        Assert.Equal(["kitchen", "bedroom", "shed"], h.Rooms.Select(r => r.Name));
        Assert.Equal((10, 10, 4, 3), h.Rooms[0].Rects[0]);
        Assert.Equal([[0, 1], [2]], h.Buildings);

        var cell = LotCell.Parse(Pack(), h, 0, 1);
        Assert.Equal([1, 3], cell.Square(1, 0, 0));
        Assert.Equal([2], cell.Square(2, 0, 0));
        Assert.Equal([0], cell.Square(7, 7, 0));
        Assert.Null(cell.Square(8, 0, 0));      // the next chunk is empty
        Assert.Null(cell.Square(1, 0, 1));      // level 1 was one run
    }

    [Fact]
    public void TopDownCellColoursGroundWaterAndBuildings()
    {
        MapDir();
        var lots = new MapLots(null, [new ModInfo("m", "M", _dir, [_dir], null)], "Test Map");
        Assert.Single(lots.Folders);
        Assert.Null(LotMap.Cell(lots, 0, 0, LotMap.Plain));
        var px = LotMap.Cell(lots, 3, 4, LotMap.Plain)!;
        Assert.Equal(0x587A3Eu, px[0]);                // grass
        Assert.Equal(0x463C34u, px[1]);                // wall, the top tile that has a colour
        Assert.Equal(0x345C96u, px[2]);                // water
        Assert.Equal(0x181A1Eu, px[8]);                // an empty square
        var house = px[11 + 11 * 256];                 // inside the kitchen, not its edge
        Assert.Equal(0xCDA06Eu, house);
        Assert.NotEqual(house, px[10 + 10 * 256]);     // the edge is darker

        var typed = LotMap.Cell(lots, 3, 4, LotMap.ByType)!;
        Assert.Equal(0xDEBA80u, typed[11 + 11 * 256]); // a home
        Assert.Equal("outbuilding", LotMap.BuildingType(["shed"]));
        Assert.Equal("services", LotMap.BuildingType(["kitchen", "bedroom", "policestorage"]));
        Assert.Equal("food", LotMap.BuildingType(["bar"]));
        Assert.Equal("farm", LotMap.BuildingType(["barn_loft"]));
        Assert.Equal("other", LotMap.BuildingType(["emptyoutside"]));

        var area = LotMap.Area(lots, 3 * 256 - 2, 4 * 256, 4, 1, LotMap.Plain);
        Assert.Equal([0x181A1Eu, 0x181A1Eu, 0x587A3Eu, 0x463C34u], area);
    }

    [Fact]
    public void PngHasValidChunks()
    {
        var png = Png.Encode([0xFF0000, 0x00FF00, 0x0000FF, 0xFFFFFF], 2, 2);
        Assert.Equal([137, 80, 78, 71, 13, 10, 26, 10], png[..8]);
        Assert.Equal("IHDR", Encoding.ASCII.GetString(png, 12, 4));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        // IDAT inflates to two rows of filter byte + 3 RGB pixels.
        var len = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
        Assert.Equal("IDAT", Encoding.ASCII.GetString(png, 37, 4));
        using var z = new ZLibStream(new MemoryStream(png, 41, len), CompressionMode.Decompress);
        var raw = new MemoryStream();
        z.CopyTo(raw);
        Assert.Equal(new byte[] { 0, 255, 0, 0, 0, 255, 0, 0, 0, 0, 255, 255, 255, 255 }, raw.ToArray());
        // CRC of IEND is fixed.
        Assert.Equal(0xAE426082u, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(png.Length - 4)));
    }

    private string WritePack(string name, params (string Sprite, int[] M)[] sprites)
    {
        var b = new Bin().Raw("PZPK"u8.ToArray()).I(1, 1).Str("Page0").I(sprites.Length, 0);
        foreach (var (s, m) in sprites) b.Str(s).I(m);
        var png = Png.Encode([0xFF00FF00], 1, 1, alpha: true);
        b.I(png.Length).Raw(png);
        var f = Path.Combine(_dir, name + ".pack");
        File.WriteAllBytes(f, b.Bytes);
        return f;
    }

    [Fact]
    public void PacksIndexSpritesAndLaterPacksWin()
    {
        var a = WritePack("a", ("floor_1", [0, 0, 1, 1, 0, 192, 128, 256]), ("wall_1", [0, 0, 1, 1, 10, 20, 128, 256]));
        var b = WritePack("b", ("wall_1", [0, 0, 1, 1, 30, 40, 128, 256]));
        var packs = new TexturePacks([a, b, Path.Combine(_dir, "missing.pack")]);
        Assert.Equal(2, packs.SpriteCount);
        Assert.Equal(30, packs.Sprite("wall_1")!.OffX);
        var floor = packs.Sprite("floor_1")!;
        Assert.Equal(192, floor.OffY);
        var png = TexturePacks.PageBytes(floor.Page);
        Assert.Equal([137, 80, 78, 71], png[..4]);
        Assert.Equal(2, packs.Files.Count);
    }

    [Fact]
    public void IsoSceneDrawsSquaresBackToFrontAndPlacesMarks()
    {
        MapDir();
        var lots = new MapLots(null, [new ModInfo("m", "M", _dir, [_dir], null)], "Test Map");
        var pack = WritePack("tiles", Tiles.Select((t, i) => (t, new[] { i, 0, 1, 1, 0, 0, 128, 256 })).ToArray());
        var packs = new TexturePacks([pack]);
        int x0 = 3 * 256, y0 = 4 * 256;
        var scene = IsoScene.Build(lots, packs, x0, y0, 3, 2, 0, 0, 0.5, [new MapMark(x0 + 1, y0, "here")]);
        Assert.Equal(6, scene.Squares);
        Assert.Equal(7, scene.Draws.Count);                    // 6 squares, one with two tiles
        Assert.Empty(scene.Missing);
        // (0,0) first; (1,0) before (0,1) on the same diagonal is not required, but the floor comes before its wall.
        var floor = scene.Draws.FindIndex(d => d.Sprite == packs.Sprite(Tiles[1]));
        var wall = scene.Draws.FindIndex(d => d.Sprite == packs.Sprite(Tiles[3]));
        Assert.True(floor >= 0 && wall == floor + 1);
        var (px, _) = scene.ToPicture(x0 + 1, y0, 0);
        Assert.Equal(px, scene.Draws[floor].X + 128 * 0.5 / 2, 3);  // a frame stands centred on its square's corner
        var mark = Assert.Single(scene.Shapes);
        Assert.True(mark.Point);
        Assert.Equal("here", mark.Label);
        Assert.Throws<ArgumentOutOfRangeException>(() => IsoScene.Build(lots, packs, 0, 0, 500, 10));
    }

    [Fact]
    public void ModMapComesBeforeTheGameMap()
    {
        var game = Path.Combine(_dir, "game");
        var gameMap = Path.Combine(game, "media", "maps", "Muldraugh, KY");
        Directory.CreateDirectory(gameMap);
        File.WriteAllBytes(Path.Combine(gameMap, "3_4.lotheader"), Header());
        File.WriteAllBytes(Path.Combine(gameMap, "5_5.lotheader"), Header());
        var mod = MapDir();
        var lots = new MapLots(game, [new ModInfo("m", "M", _dir, [_dir], null)], "Test Map;Muldraugh, KY");
        Assert.Equal(mod, lots.FolderOf(3, 4));
        Assert.Equal(gameMap, lots.FolderOf(5, 5));
        Assert.Null(lots.FolderOf(9, 9));
    }

    [Fact]
    public void ModPacksComeFromModInfo()
    {
        var content = Path.Combine(_dir, "mod", "42");
        Directory.CreateDirectory(Path.Combine(content, "media", "texturepacks"));
        File.WriteAllText(Path.Combine(content, "mod.info"), "name=X\npack=my_tiles\ntiledef=my_tiles 200\npack=absent\n");
        File.WriteAllBytes(Path.Combine(content, "media", "texturepacks", "my_tiles.pack"), []);
        var mod = new ModInfo("x", "X", Path.Combine(_dir, "mod"), [content], null);
        Assert.Equal(["my_tiles", "absent"], TexturePacks.ModPacks(mod));
        var files = TexturePacks.FilesFor(null, [mod]);
        Assert.Equal([Path.Combine(content, "media", "texturepacks", "my_tiles.pack")], files);
    }

    [Fact]
    public void SpawnPointOptionIsParsedLikeTheServer()
    {
        Assert.Equal(new SpawnPoint(10, 20, 0), MapView.ParseSpawnPoint("10, 20, 0"));
        Assert.Null(MapView.ParseSpawnPoint("0,0,0"));
        Assert.Null(MapView.ParseSpawnPoint("1,2"));
        Assert.Null(MapView.ParseSpawnPoint(null));
    }

    [Fact]
    public void RealGameCellHasBuildings()
    {
        var game = GameLocator.FindGameDir();
        if (game is null || !File.Exists(Path.Combine(game, "media", "maps", "Muldraugh, KY", "23_20.lotheader"))) Assert.Skip("the game is not installed");
        var lots = new MapLots(game, [], null);
        var h = lots.Header(23, 20)!;
        Assert.True(h.Buildings.Count > 10);
        Assert.NotNull(LotMap.Cell(lots, 23, 20, LotMap.ByType));
    }
}
