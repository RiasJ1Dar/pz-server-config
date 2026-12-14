using System.Buffers.Binary;
using System.Text;

namespace PzCfg.Core;

/// <summary>A room of a compiled map cell: name, level and rectangles in cell coordinates (0..255).</summary>
public sealed record LotRoom(string Name, int Level, IReadOnlyList<(int X, int Y, int W, int H)> Rects);

/// <summary>
/// The header of a compiled map cell (&lt;cx&gt;_&lt;cy&gt;.lotheader), read like IsoMetaGrid does:
/// optional "LOTH" magic, version 0 or 1, the tile names the cell uses, chunk size 8, levels, rooms and buildings.
/// </summary>
public sealed class LotHeader
{
    public const int CellSize = 256, ChunkSize = 8, ChunksPerSide = CellSize / ChunkSize;
    public int Version { get; private init; }
    public IReadOnlyList<string> Tiles { get; private init; } = [];
    public int MinLevel { get; private init; }
    public int MaxLevel { get; private init; }
    public IReadOnlyList<LotRoom> Rooms { get; private init; } = [];
    /// <summary>Each building as the indexes of its rooms.</summary>
    public IReadOnlyList<int[]> Buildings { get; private init; } = [];

    public static LotHeader Read(string path) => Parse(File.ReadAllBytes(path));

    public static LotHeader Parse(byte[] data)
    {
        var r = new LotReader(data);
        if (!r.Magic("LOTH"u8)) r.Pos = 0;
        var version = r.Int();
        if (version is < 0 or > 1) throw new InvalidDataException($"lotheader version {version}");
        var tiles = new string[r.Count()];
        for (var i = 0; i < tiles.Length; i++) tiles[i] = r.Line().Trim();
        if (version == 0) r.Pos++;
        int w = r.Int(), h = r.Int();
        if (w != ChunkSize || h != ChunkSize) throw new InvalidDataException($"lotheader chunk size {w}x{h}");
        int min, max;
        if (version == 0) { min = 0; max = r.Int() - 1; }
        else { min = r.Int(); max = r.Int(); }
        var rooms = new LotRoom[r.Count()];
        for (var i = 0; i < rooms.Length; i++)
        {
            var name = r.Line().TrimEnd('\r');
            var level = r.Int();
            var rects = new (int, int, int, int)[r.Count()];
            for (var k = 0; k < rects.Length; k++) rects[k] = (r.Int(), r.Int(), r.Int(), r.Int());
            var objects = r.Count();
            r.Pos += objects * 12; // room objects: type, x, y
            rooms[i] = new LotRoom(name, level, rects);
        }
        var buildings = new int[r.Count()][];
        for (var i = 0; i < buildings.Length; i++)
        {
            var b = buildings[i] = new int[r.Count()];
            for (var k = 0; k < b.Length; k++) b[k] = r.Int();
        }
        return new LotHeader { Version = version, Tiles = tiles, MinLevel = min, MaxLevel = max, Rooms = rooms, Buildings = buildings };
    }
}

/// <summary>
/// The squares of a compiled map cell (world_&lt;cx&gt;_&lt;cy&gt;.lotpack), read like IsoLot.load:
/// a table of 32x32 chunk offsets, then per chunk and level 8x8 squares, run-length coded (-1, n skips n squares);
/// a square is its count, a room index and count-1 tile indexes into the header's tile names.
/// </summary>
public sealed class LotCell
{
    private readonly int[]?[][] _levels; // [z - ZMin][x + y * 256] -> tile indexes, bottom to top
    private readonly bool[][] _inRoom;   // [z - ZMin][x + y * 256]
    public LotHeader Header { get; }
    public int ZMin { get; }
    public int ZMax { get; }

    private LotCell(LotHeader header, int zMin, int zMax)
    {
        Header = header;
        ZMin = zMin;
        ZMax = zMax;
        _levels = new int[]?[zMax - zMin + 1][];
        _inRoom = new bool[_levels.Length][];
        for (var i = 0; i < _levels.Length; i++)
        {
            _levels[i] = new int[]?[LotHeader.CellSize * LotHeader.CellSize];
            _inRoom[i] = new bool[LotHeader.CellSize * LotHeader.CellSize];
        }
    }

    /// <summary>Tile indexes of a square (cell coordinates), bottom to top; null when it is empty or the level was not read.</summary>
    public int[]? Square(int x, int y, int z) =>
        z < ZMin || z > ZMax || (uint)x >= LotHeader.CellSize || (uint)y >= LotHeader.CellSize ? null : _levels[z - ZMin][x + y * LotHeader.CellSize];

    /// <summary>Whether a square (cell coordinates) belongs to a room; squares outside rooms are exterior.</summary>
    public bool InRoom(int x, int y, int z) =>
        z >= ZMin && z <= ZMax && (uint)x < LotHeader.CellSize && (uint)y < LotHeader.CellSize && _inRoom[z - ZMin][x + y * LotHeader.CellSize];

    /// <summary>Reads the levels zMin..zMax (clipped to the header's) of every chunk.</summary>
    public static LotCell Read(string path, LotHeader header, int zMin, int zMax) => Parse(File.ReadAllBytes(path), header, zMin, zMax);

    public static LotCell Parse(byte[] data, LotHeader header, int zMin, int zMax)
    {
        int lo = Math.Max(header.MinLevel, -32), hi = Math.Min(header.MaxLevel, 31);
        var cell = new LotCell(header, Math.Max(zMin, lo), Math.Max(Math.Max(zMin, lo), Math.Min(zMax, hi)));
        var r = new LotReader(data);
        var version = r.Magic("LOTP"u8) ? r.Int() : 0;
        if (version is < 0 or > 1) throw new InvalidDataException($"lotpack version {version}");
        var table = (version >= 1 ? 8 : 0) + 4;
        const int n = LotHeader.ChunksPerSide, k = LotHeader.ChunkSize;
        for (var cx = 0; cx < n; cx++)
            for (var cy = 0; cy < n; cy++)
            {
                r.Pos = table + (cx * n + cy) * 8;
                r.Pos = r.Int();
                var skip = 0;
                for (var z = lo; z <= hi && z <= cell.ZMax; z++)
                    for (var x = 0; x < k; x++)
                        for (var y = 0; y < k; y++)
                        {
                            if (skip > 0) { skip--; continue; }
                            var count = r.Int();
                            if (count == -1)
                            {
                                skip = r.Int();
                                if (skip > 0) { skip--; continue; }
                            }
                            if (count <= 1) continue;
                            var room = r.Int();
                            var tiles = new int[count - 1];
                            for (var t = 0; t < tiles.Length; t++) tiles[t] = r.Int();
                            if (z < cell.ZMin) continue;
                            var at = cx * k + x + (cy * k + y) * LotHeader.CellSize;
                            cell._levels[z - cell.ZMin][at] = tiles;
                            cell._inRoom[z - cell.ZMin][at] = room >= 0;
                        }
            }
        return cell;
    }
}

internal ref struct LotReader(byte[] data)
{
    private readonly byte[] _data = data;
    public int Pos;

    public bool Magic(ReadOnlySpan<byte> magic)
    {
        if (_data.Length >= 4 && _data.AsSpan(0, 4).SequenceEqual(magic)) { Pos = 4; return true; }
        return false;
    }

    public int Int()
    {
        if (Pos + 4 > _data.Length) throw new EndOfStreamException();
        var v = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(Pos));
        Pos += 4;
        return v;
    }

    public int Count()
    {
        var n = Int();
        if (n < 0 || n > 10_000_000) throw new InvalidDataException($"bad count {n}");
        return n;
    }

    /// <summary>A line up to '\n' (BufferedRandomAccessFile.getNextLine), as UTF-8.</summary>
    public string Line()
    {
        var end = Array.IndexOf(_data, (byte)'\n', Pos);
        if (end < 0) throw new EndOfStreamException();
        var s = Encoding.UTF8.GetString(_data, Pos, end - Pos);
        Pos = end + 1;
        return s;
    }
}

/// <summary>
/// Where a server's map cells come from: the folders of Map= in order (a mod's map before the game's Muldraugh),
/// the first folder that has a cell's lotheader wins.
/// </summary>
public sealed class MapLots
{
    private readonly List<(string Dir, HashSet<string> Headers)> _folders = [];
    private readonly Dictionary<(int, int), LotHeader?> _headers = [];
    private readonly object _gate = new();

    public IReadOnlyList<string> Folders => _folders.Select(f => f.Dir).ToList();

    public MapLots(string? gameDir, IReadOnlyList<ModInfo> mods, string? mapList)
    {
        var names = (mapList ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        names.Add("Muldraugh, KY");
        foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (name.Contains("..") || name.IndexOfAny(['/', '\\']) >= 0) continue;
            var dir = MapFolder(name, gameDir, mods);
            if (dir is null) continue;
            var headers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.lotheader")) headers.Add(Path.GetFileName(f));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (headers.Count > 0) _folders.Add((dir, headers));
        }
    }

    /// <summary>media/maps/&lt;name&gt; with a map.info: enabled mods first (the last one wins), then the game.</summary>
    public static string? MapFolder(string name, string? gameDir, IReadOnlyList<ModInfo> mods)
    {
        for (var i = mods.Count - 1; i >= 0; i--)
            for (var j = mods[i].ContentDirs.Count - 1; j >= 0; j--)
            {
                var d = Path.Combine(mods[i].ContentDirs[j], "media", "maps", name);
                if (File.Exists(Path.Combine(d, "map.info"))) return d;
            }
        if (gameDir is null) return null;
        var g = Path.Combine(gameDir, "media", "maps", name);
        return Directory.Exists(g) ? g : null;
    }

    /// <summary>The folder that provides a cell, or null.</summary>
    public string? FolderOf(int cx, int cy)
    {
        var name = $"{cx}_{cy}.lotheader";
        foreach (var (dir, headers) in _folders)
            if (headers.Contains(name)) return dir;
        return null;
    }

    public LotHeader? Header(int cx, int cy)
    {
        lock (_gate)
            if (_headers.TryGetValue((cx, cy), out var h)) return h;
        LotHeader? header = null;
        var dir = FolderOf(cx, cy);
        if (dir is not null)
        {
            try { header = LotHeader.Read(Path.Combine(dir, $"{cx}_{cy}.lotheader")); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { header = null; }
        }
        lock (_gate)
        {
            if (_headers.Count > 400) _headers.Clear();
            _headers[(cx, cy)] = header;
        }
        return header;
    }

    /// <summary>Squares of levels zMin..zMax of a cell, or null if the map has no such cell.</summary>
    public LotCell? Cell(int cx, int cy, int zMin, int zMax)
    {
        var header = Header(cx, cy);
        var dir = header is null ? null : FolderOf(cx, cy);
        if (header is null || dir is null) return null;
        try { return LotCell.Read(Path.Combine(dir, $"world_{cx}_{cy}.lotpack"), header, zMin, zMax); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }
}
