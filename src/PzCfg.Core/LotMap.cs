using System.Buffers.Binary;
using System.IO.Compression;

namespace PzCfg.Core;

/// <summary>A building of a cell for the top-down map: its type and its ground-floor rectangles in world squares.</summary>
public sealed record MapBuilding(string Type, int Floors, IReadOnlyList<(int X, int Y, int W, int H)> Rects, IReadOnlyList<string> Rooms);

/// <summary>
/// The top-down map drawn from compiled cells, one pixel per square: ground by the tiles on level 0,
/// buildings filled from their ground-floor rooms, by type or in one colour, with a darker outline.
/// </summary>
public static class LotMap
{
    public const string Plain = "plain", ByType = "types";

    private static readonly (string Prefix, uint Rgb)[] Terrain =
    [
        ("blends_natural_02", 0x345C96),     // water
        ("vegetation_trees", 0x264A24),
        ("walls_", 0x463C34),
        ("floors_exterior_street", 0x707070),
        ("blends_street", 0x707070),
        ("floors_interior", 0xC4AA80),
        ("carpentry_02", 0xC4AA80),
        ("blends_natural_01", 0x587A3E),
        ("floors_exterior", 0x96928A),
    ];
    private const uint Ground = 0x78825F, Empty = 0x181A1E, Building = 0xCDA06E;

    /// <summary>Building types in legend order, with their colours.</summary>
    public static readonly IReadOnlyList<(string Id, uint Rgb)> Types =
    [
        ("home", 0xDEBA80), ("shop", 0xF6D23C), ("food", 0xF4802C), ("office", 0x50C8C8), ("medical", 0xEC4058),
        ("services", 0x4270F0), ("education", 0xB064E2), ("industry", 0x96887C), ("farm", 0x7CC84C),
        ("outbuilding", 0xA89C8C), ("motel", 0xF08CC4), ("other", 0xCDCDCD),
    ];

    private static readonly (string Type, string[] Words)[] Keywords =
    [
        ("services", ["police", "fire", "prison", "security", "interrogation", "evidence", "detective", "captain",
                      "army", "military", "guard", "armory", "radio"]),
        ("medical", ["medical", "hospital", "pharmac", "clinic", "dentist", "laboratory", "morgue", "surgery"]),
        ("education", ["classroom", "school", "elementary", "secondary", "library", "church", "daycare", "theatre",
                       "gallery", "chapel", "mainhall", "music", "backstage", "dressingroom"]),
        ("motel", ["motel", "hotel"]),
        ("food", ["restaurant", "dining", "cafe", "bakery", "burger", "donut", "icecream", "pizza", "spiffo",
                  "seafood", "fishchips", "crepe", "hotdog", "butcher", "cafeteria", "western", "italian", "chinese",
                  "diner", "kitchen_", "barkitchen", "barstorage", "bar"]),
        ("farm", ["barn", "farm", "pigsty", "hay", "greenhouse", "chicken", "stable", "cowshed"]),
        ("industry", ["factory", "warehouse", "mechanic", "metal", "construction", "fabrication", "logging",
                      "workshop", "industrial", "plant", "loading"]),
        ("shop", ["store", "grocery", "gigamart", "mall", "gas2go", "fossoil", "liquor", "jewel", "post", "bank",
                  "vault", "depositboxes", "movierental", "zippee", "spa", "salon", "barber", "arcade", "gym",
                  "carsupply", "paintershop", "pawn", "laundromat", "giftstore", "aesthetic", "fishing"]),
        ("office", ["office", "meetingroom", "lobby", "conference"]),
        ("home", ["bedroom", "livingroom", "diningroom", "kitchen"]),
        ("outbuilding", ["garage", "shed", "gardeningstorage", "toolstorage"]),
    ];

    public static string? RoomType(string name)
    {
        var n = name.ToLowerInvariant();
        foreach (var (type, words) in Keywords)
            foreach (var w in words)
            {
                if (w == "bar" && !(n == "bar" || n.StartsWith("bar_", StringComparison.Ordinal))) continue;
                if (w == "kitchen" && n != "kitchen") continue;
                if (n.Contains(w, StringComparison.Ordinal)) return type;
            }
        return null;
    }

    /// <summary>The type of a building from its room names: police, medical, schools and motels win outright, else the heaviest.</summary>
    public static string BuildingType(IEnumerable<string> rooms)
    {
        var score = new Dictionary<string, double>();
        foreach (var name in rooms)
            if (RoomType(name) is { } t)
                score[t] = score.GetValueOrDefault(t) + t switch { "home" => 1.0, "office" => 0.5, "outbuilding" => 0.3, _ => 2.0 };
        foreach (var t in new[] { "services", "medical", "education", "motel" })
            if (score.ContainsKey(t)) return t;
        return score.Count == 0 ? "other" : score.MaxBy(kv => kv.Value).Key;
    }

    /// <summary>Buildings of a cell that have a ground floor, in world coordinates.</summary>
    public static List<MapBuilding> Buildings(LotHeader h, int cx, int cy)
    {
        var list = new List<MapBuilding>();
        foreach (var ids in h.Buildings)
        {
            var rooms = ids.Where(i => i >= 0 && i < h.Rooms.Count).Select(i => h.Rooms[i]).ToList();
            var ground = rooms.Where(r => r.Level == 0 && r.Name != "emptyoutside").ToList();
            if (ground.Count == 0) continue;
            var rects = ground.SelectMany(r => r.Rects).Select(q => (q.X + cx * LotHeader.CellSize, q.Y + cy * LotHeader.CellSize, q.W, q.H)).ToList();
            var names = rooms.Select(r => r.Name).ToList();
            list.Add(new MapBuilding(BuildingType(names), Math.Max(1, rooms.Max(r => r.Level) + 1), rects,
                names.Distinct().Order(StringComparer.Ordinal).ToList()));
        }
        return list;
    }

    /// <summary>One cell as 256x256 RGB pixels (0xRRGGBB); null when the map has no such cell.</summary>
    public static uint[]? Cell(MapLots lots, int cx, int cy, string style)
    {
        var cell = lots.Cell(cx, cy, 0, 0);
        if (cell is null) return null;
        const int n = LotHeader.CellSize;
        var colors = cell.Header.Tiles.Select(TileColor).ToArray();
        var px = new uint[n * n];
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                var tiles = cell.Square(x, y, 0);
                var c = Empty;
                if (tiles is not null)
                {
                    c = Ground;
                    for (var i = tiles.Length - 1; i >= 0; i--)
                        if ((uint)tiles[i] < (uint)colors.Length && colors[tiles[i]] is { } col) { c = col; break; }
                }
                px[x + y * n] = c;
            }
        var mask = new bool[n * n];
        foreach (var b in Buildings(cell.Header, cx, cy))
        {
            var col = style == ByType ? Types.First(t => t.Id == b.Type).Rgb : Building;
            foreach (var (bx, by, bw, bh) in b.Rects)
                for (var y = Math.Max(0, by - cy * n); y < Math.Min(n, by - cy * n + bh); y++)
                    for (var x = Math.Max(0, bx - cx * n); x < Math.Min(n, bx - cx * n + bw); x++)
                    {
                        px[x + y * n] = col;
                        mask[x + y * n] = true;
                    }
        }
        var edge = new List<int>();
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
                if (mask[x + y * n] && (x == 0 || y == 0 || x == n - 1 || y == n - 1
                    || !mask[x - 1 + y * n] || !mask[x + 1 + y * n] || !mask[x + (y - 1) * n] || !mask[x + (y + 1) * n]))
                    edge.Add(x + y * n);
        foreach (var i in edge) px[i] = Shade(px[i], 0.55);
        return px;
    }

    /// <summary>An area of the world, one pixel per square (0xRRGGBB); squares outside the map's cells stay dark.</summary>
    public static uint[] Area(MapLots lots, int x, int y, int width, int height, string style)
    {
        var px = new uint[width * height];
        Array.Fill(px, Empty);
        const int C = LotHeader.CellSize;
        for (var cx = FloorDiv(x, C); cx * C < x + width; cx++)
            for (var cy = FloorDiv(y, C); cy * C < y + height; cy++)
            {
                var cell = Cell(lots, cx, cy, style);
                if (cell is null) continue;
                for (var wy = Math.Max(y, cy * C); wy < Math.Min(y + height, (cy + 1) * C); wy++)
                {
                    var src = (wy - cy * C) * C + Math.Max(x, cx * C) - cx * C;
                    var len = Math.Min(x + width, (cx + 1) * C) - Math.Max(x, cx * C);
                    Array.Copy(cell, src, px, (wy - y) * width + Math.Max(x, cx * C) - x, len);
                }
            }
        return px;
    }

    public static int FloorDiv(int a, int b) => (int)Math.Floor(a / (double)b);

    private static uint? TileColor(string name)
    {
        foreach (var (prefix, rgb) in Terrain)
            if (name.StartsWith(prefix, StringComparison.Ordinal)) return rgb;
        return null;
    }

    private static uint Shade(uint rgb, double k) =>
        ((uint)Math.Min(255, ((rgb >> 16) & 255) * k) << 16) | ((uint)Math.Min(255, ((rgb >> 8) & 255) * k) << 8) | (uint)Math.Min(255, (rgb & 255) * k);
}

/// <summary>A small PNG writer for RGB / RGBA pixel buffers.</summary>
public static class Png
{
    /// <summary>Pixels as 0xRRGGBB (alpha false) or 0xAARRGGBB (alpha true), row by row.</summary>
    public static byte[] Encode(uint[] px, int width, int height, bool alpha = false)
    {
        var bpp = alpha ? 4 : 3;
        var raw = new byte[(width * bpp + 1) * height];
        var o = 0;
        for (var y = 0; y < height; y++)
        {
            raw[o++] = 0;
            for (var x = 0; x < width; x++)
            {
                var p = px[x + y * width];
                raw[o++] = (byte)(p >> 16);
                raw[o++] = (byte)(p >> 8);
                raw[o++] = (byte)p;
                if (alpha) raw[o++] = (byte)(p >> 24);
            }
        }
        using var ms = new MemoryStream();
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8;
        ihdr[9] = (byte)(alpha ? 6 : 2);
        Chunk(ms, "IHDR", ihdr);
        using (var z = new MemoryStream())
        {
            using (var zs = new ZLibStream(z, CompressionLevel.Fastest, leaveOpen: true)) zs.Write(raw);
            Chunk(ms, "IDAT", z.ToArray());
        }
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(b, data.Length);
        s.Write(b);
        var t = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(t);
        s.Write(data);
        var crc = Crc(t, data);
        BinaryPrimitives.WriteUInt32BigEndian(b, crc);
        s.Write(b);
    }

    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc(byte[] a, byte[] b)
    {
        var c = 0xFFFFFFFFu;
        foreach (var x in a) c = Table[(c ^ x) & 0xFF] ^ (c >> 8);
        foreach (var x in b) c = Table[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
