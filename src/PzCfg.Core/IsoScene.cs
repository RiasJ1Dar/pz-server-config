namespace PzCfg.Core;

/// <summary>A mark on a picture: a square (W = H = 1) or a rectangle of squares, with a label.</summary>
public sealed record MapMark(int X, int Y, string? Label = null, string Color = "#ffd84a", int W = 1, int H = 1, int Z = 0);

/// <summary>A sprite to draw: the part of its page, and where it goes on the picture (pixels).</summary>
public sealed record IsoDraw(PackSprite Sprite, double X, double Y, double W, double H);

/// <summary>A mark on the isometric picture: its outline (picture pixels) and where its label goes.</summary>
public sealed record IsoShape((double X, double Y)[] Outline, double LabelX, double LabelY, string? Label, string Color, bool Point);

/// <summary>
/// An area of the world as the game draws it: squares from the compiled cells, sprites from the texture packs,
/// level by level, back to front (x + y, then x), each square's tiles bottom to top.
/// Geometry in 2x units: a square is a 128x64 diamond, a level 192 high, a sprite frame stands on the diamond's bottom.
/// </summary>
public sealed class IsoScene
{
    public const int MaxSide = 200, MaxPictureWidth = 2400;
    private const double DW = 128, DH = 64, LH = 192;

    public int X { get; private init; }
    public int Y { get; private init; }
    public int W { get; private init; }
    public int H { get; private init; }
    public int ZMin { get; private init; }
    public int ZMax { get; private init; }
    public double Scale { get; private init; }
    public int Width { get; private init; }
    public int Height { get; private init; }
    public List<IsoDraw> Draws { get; } = [];
    public List<IsoShape> Shapes { get; } = [];
    /// <summary>Tile names on the squares that no pack has, with counts.</summary>
    public Dictionary<string, int> Missing { get; } = new(StringComparer.Ordinal);
    public int Squares { get; private set; }
    public List<int[]> Cells { get; } = [];

    private double _top;

    public (double X, double Y) ToPicture(double wx, double wy, int z)
    {
        double rx = wx - X, ry = wy - Y;
        var cx = (rx - ry) * DW / 2 + H * DW / 2;
        var ty = (rx + ry) * DH / 2 + _top - (z - ZMin) * LH;
        return (cx * Scale, ty * Scale);
    }

    /// <summary>The trees erosion puts in place of old tree tiles (NatureTrees), summer sprites.</summary>
    private static readonly string[] TreeSheets =
    [
        "e_americanholly_1", "e_canadianhemlock_1", "e_virginiapine_1", "e_riverbirch_1", "e_cockspurhawthorn_1", "e_dogwood_1",
        "e_carolinasilverbell_1", "e_yellowwood_1", "e_easternredbud_1", "e_redmaple_1", "e_americanlinden_1",
    ];

    /// <summary>
    /// Old maps place vegetation_trees_* and jumbo_tree_01_* tiles that the game's erosion replaces on the first load.
    /// Without the game's erosion tables (see <see cref="Erosion"/>) the picture still puts some grown tree there.
    /// </summary>
    private static PackSprite? Tree(TexturePacks packs, string name, int x, int y)
    {
        var big = name.StartsWith("jumbo_tree_01", StringComparison.Ordinal);
        if (!big && !name.StartsWith("vegetation_trees", StringComparison.Ordinal)) return null;
        var h = (uint)(x * 73856093 ^ y * 19349663);
        var sheet = TreeSheets[h % (uint)TreeSheets.Length];
        string[] tries = big
            ? [sheet.Replace("_1", "JUMBOXL_1") + "_0", sheet.Replace("_1", "JUMBO_1") + "_1", sheet.Replace("_1", "JUMBO_1") + "_0"]
            : [sheet.Replace("_1", "JUMBO_1") + "_" + ((h >> 8) & 1), sheet + "_3"];
        foreach (var t in tries)
            if (packs.Sprite(t) is { } sp) return sp;
        return null;
    }

    public static IsoScene Build(MapLots lots, TexturePacks packs, int x, int y, int w, int h, int zMin = 0, int zMax = 0,
        double? scale = null, IEnumerable<MapMark>? marks = null, Erosion? erosion = null)
    {
        var scene = New(x, y, w, h, ref zMin, ref zMax, scale);

        // Squares: (z, x, y) -> tile names, from every cell the area touches.
        var squares = new List<(int Z, int X, int Y, IReadOnlyList<string> Tiles)>();
        const int C = LotHeader.CellSize;
        for (var cx = Math.DivRem(x, C, out _) - (x < 0 ? 1 : 0); cx * C < x + w; cx++)
            for (var cy = Math.DivRem(y, C, out _) - (y < 0 ? 1 : 0); cy * C < y + h; cy++)
            {
                var cell = lots.Cell(cx, cy, zMin, zMax);
                if (cell is null) continue;
                scene.Cells.Add([cx, cy]);
                var names = cell.Header.Tiles;
                for (var z = cell.ZMin; z <= cell.ZMax; z++)
                    for (var wx = Math.Max(x, cx * C); wx < Math.Min(x + w, (cx + 1) * C); wx++)
                        for (var wy = Math.Max(y, cy * C); wy < Math.Min(y + h, (cy + 1) * C); wy++)
                            if (cell.Square(wx - cx * C, wy - cy * C, z) is { } t)
                            {
                                IReadOnlyList<string> tiles = t.Select(i => (uint)i < (uint)names.Count ? names[i] : "").ToArray();
                                if (erosion is not null) tiles = erosion.Apply(tiles, wx, wy, !cell.InRoom(wx - cx * C, wy - cy * C, z));
                                squares.Add((z, wx, wy, tiles));
                            }
            }
        scene.Paint(packs, squares, marks, erosion is null);
        return scene;
    }

    private static IsoScene New(int x, int y, int w, int h, ref int zMin, ref int zMax, double? scale)
    {
        if (w < 1 || h < 1 || w > MaxSide || h > MaxSide) throw new ArgumentOutOfRangeException(nameof(w), $"area must be 1..{MaxSide} squares a side");
        if (zMax < zMin) (zMin, zMax) = (zMax, zMin);
        zMin = Math.Clamp(zMin, -32, 31);
        zMax = Math.Clamp(zMax, zMin, 31);
        var s = Math.Clamp(scale ?? Math.Min(0.5, MaxPictureWidth / ((w + h) * DW / 2)), 0.05, 1.0);
        var top = 448 + (zMax - zMin) * LH;
        return new IsoScene
        {
            X = x, Y = y, W = w, H = h, ZMin = zMin, ZMax = zMax, Scale = s, _top = top,
            Width = (int)((w + h) * DW / 2 * s) + 4,
            Height = (int)((top + (w + h) * DH / 2 + DH) * s) + 4,
        };
    }

    /// <summary>A picture of squares that do not come from the map, such as one level of a basement building (.pzby).</summary>
    public static IsoScene FromSquares(TexturePacks packs, List<(int Z, int X, int Y, IReadOnlyList<string> Tiles)> squares,
        int x, int y, int w, int h, int zMin = 0, int zMax = 0, double? scale = null)
    {
        var scene = New(x, y, w, h, ref zMin, ref zMax, scale);
        scene.Paint(packs, squares.Where(q => q.Z >= zMin && q.Z <= zMax).ToList(), null, false);
        return scene;
    }

    private void Paint(TexturePacks packs, List<(int Z, int X, int Y, IReadOnlyList<string> Tiles)> squares, IEnumerable<MapMark>? marks, bool treeFallback)
    {
        var scene = this;
        var s = Scale;
        int zMin = ZMin, zMax = ZMax;
        squares.Sort((a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : (a.X + a.Y) != (b.X + b.Y) ? (a.X + a.Y).CompareTo(b.X + b.Y) : a.X.CompareTo(b.X));
        scene.Squares = squares.Count;

        foreach (var (z, wx, wy, tiles) in squares)
        {
            var (cxp, typ) = scene.ToPicture(wx, wy, z);
            foreach (var name in tiles)
            {
                if (name.Length == 0) continue;
                var sp = packs.Sprite(name) ?? (treeFallback ? Tree(packs, name, wx, wy) : null);
                if (sp is null) { scene.Missing[name] = scene.Missing.GetValueOrDefault(name) + 1; continue; }
                // 1x sprites in a mod's pack (64x128 frames) are drawn at twice their size.
                var k = sp.FrameW == 64 && sp.FrameH == 128 ? 2 * s : s;
                var left = cxp - sp.FrameW * k / 2;
                var topY = typ + DH * s - sp.FrameH * k;
                var dx = left + sp.OffX * k;
                var dy = topY + sp.OffY * k;
                var dw = sp.W * k;
                var dh = sp.H * k;
                if (dx >= scene.Width || dy >= scene.Height || dx + dw <= 0 || dy + dh <= 0) continue;
                scene.Draws.Add(new IsoDraw(sp, dx, dy, dw, dh));
            }
        }

        foreach (var m in marks ?? [])
        {
            var z = Math.Clamp(m.Z, zMin, zMax);
            var pts = new[]
            {
                scene.ToPicture(m.X, m.Y, z), scene.ToPicture(m.X + m.W, m.Y, z),
                scene.ToPicture(m.X + m.W, m.Y + m.H, z), scene.ToPicture(m.X, m.Y + m.H, z),
            };
            var point = m.W == 1 && m.H == 1;
            var lx = pts.Average(p => p.X);
            var ly = point ? pts.Min(p => p.Y) - 6 : pts.Average(p => p.Y);
            scene.Shapes.Add(new IsoShape(pts, lx, ly, m.Label, m.Color, point));
        }
    }
}
