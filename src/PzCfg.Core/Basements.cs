using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>
/// A ready-made basement or bunker of the game (media/maps/Muldraugh, KY/basements.lua): size in squares, the top stair
/// square inside it and the stair direction. The basement goes at (x - StairX, y - StairY) when its stairs start at x,y.
/// <see cref="RegisteredByGame"/> is false for the commented-out lines: the game ships the building but places it only
/// through the map, so a mod must add its definition. <see cref="Levels"/> is the depth (z from -Levels to -1).
/// </summary>
public sealed record BasementDef(string Name, int Width, int Height, int StairX, int StairY, string StairDir,
    bool RegisteredByGame, int? Levels, bool StairFixed = false);

/// <summary>
/// A basement building (media/binmap/&lt;name&gt;.pzby), read like NewMapBinaryFile: "PZBY", version, tile names, width and
/// height in 8x8 chunks, levels, rooms and buildings in the .lotheader layout (room levels count from the bottom,
/// z = level - Levels), then per chunk an attribute pass and a square pass, both run-length coded.
/// </summary>
public sealed class PzbyFile
{
    public const int Chunk = 8;
    private byte[] _data = [];
    private int _table;
    public IReadOnlyList<string> Tiles { get; private init; } = [];
    public int WidthChunks { get; private init; }
    public int HeightChunks { get; private init; }
    public int Levels { get; private init; }
    public IReadOnlyList<LotRoom> Rooms { get; private init; } = [];
    public IReadOnlyList<int[]> Buildings { get; private init; } = [];

    public static PzbyFile Read(string path) => Parse(File.ReadAllBytes(path));

    public static PzbyFile Parse(byte[] data)
    {
        var r = new LotReader(data);
        if (!r.Magic("PZBY"u8)) throw new InvalidDataException("not a .pzby");
        r.Int(); // version
        var tiles = new string[r.Count()];
        for (var i = 0; i < tiles.Length; i++) tiles[i] = r.Line().Trim();
        int w = r.Int(), h = r.Int(), levels = r.Int();
        if (w is < 1 or > 64 || h is < 1 or > 64 || levels is < 1 or > 32) throw new InvalidDataException($"pzby size {w}x{h}x{levels}");
        var rooms = new LotRoom[r.Count()];
        for (var i = 0; i < rooms.Length; i++)
        {
            var name = r.Line().TrimEnd('\r');
            var level = r.Int();
            var rects = new (int, int, int, int)[r.Count()];
            for (var k = 0; k < rects.Length; k++) rects[k] = (r.Int(), r.Int(), r.Int(), r.Int());
            var objects = r.Count();
            r.Pos += objects * 12;
            rooms[i] = new LotRoom(name, level, rects);
        }
        var buildings = new int[r.Count()][];
        for (var i = 0; i < buildings.Length; i++)
        {
            var b = buildings[i] = new int[r.Count()];
            for (var k = 0; k < b.Length; k++) b[k] = r.Int();
        }
        return new PzbyFile { _data = data, _table = r.Pos, Tiles = tiles, WidthChunks = w, HeightChunks = h, Levels = levels, Rooms = rooms, Buildings = buildings };
    }

    /// <summary>The squares of one level (0 = the bottom), in coordinates inside the building, with their tile names.</summary>
    public List<(int X, int Y, string[] Tiles)> Squares(int level)
    {
        var list = new List<(int, int, string[])>();
        if (level < 0 || level >= Levels) return list;
        for (var cy = 0; cy < HeightChunks; cy++)
            for (var cx = 0; cx < WidthChunks; cx++)
            {
                var r = new LotReader(_data) { Pos = _table + (cy * WidthChunks + cx) * 8 };
                r.Pos = r.Int();
                // First pass: one attribute per square (skipped here).
                var skip = 0;
                for (var z = 0; z < Levels; z++)
                    for (var i = 0; i < Chunk * Chunk; i++)
                    {
                        if (skip > 0) { skip--; continue; }
                        var count = r.Int();
                        if (count == -1)
                        {
                            skip = r.Int();
                            if (skip > 0) { skip--; continue; }
                        }
                        if (count > 1) r.Int();
                    }
                skip = 0;
                for (var z = 0; z < Levels; z++)
                    for (var x = 0; x < Chunk; x++)
                        for (var y = 0; y < Chunk; y++)
                        {
                            if (skip > 0) { skip--; continue; }
                            var count = r.Int();
                            if (count == -1)
                            {
                                skip = r.Int();
                                if (skip > 0) { skip--; continue; }
                            }
                            if (count <= 1) continue;
                            var tiles = new string[count - 1];
                            for (var t = 0; t < tiles.Length; t++)
                            {
                                var ix = r.Int();
                                tiles[t] = (uint)ix < (uint)Tiles.Count ? Tiles[ix] : "";
                            }
                            if (z == level) list.Add((cx * Chunk + x, cy * Chunk + y, tiles));
                        }
            }
        return list;
    }
}

/// <summary>Our own names and descriptions of the catalog (Ukrainian and English), shipped with the program.</summary>
public sealed record BasementText(string Title, string Kind, string Group, IReadOnlyList<string> Info,
    string TitleEn, string KindEn, string GroupEn, IReadOnlyList<string> InfoEn, IReadOnlyList<int[]> InMap);

/// <summary>The game's basements (read from the game folder) with our names for them.</summary>
public sealed class BasementCatalog
{
    public const string MapId = "Muldraugh, KY";
    public string GameDir { get; }
    public IReadOnlyDictionary<string, BasementDef> Defs { get; }
    private readonly Dictionary<string, PzbyFile?> _pzby = new(StringComparer.Ordinal);

    /// <summary>
    /// Commented-out definitions whose stairs are not where the .pzby has them; without the fix the entrance lands beside
    /// the stairs. Checked in the game by the world editor (17.12.2026): the secret bunker's stairs (W) are at y=59..60.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, int> StairYFixes = new Dictionary<string, int>
    {
        ["lot_basement_government_06_secret"] = 59,
    };

    private static readonly Regex DefLine = new(
        @"^\s*(--)?\s*([A-Za-z0-9_]+)\s*=\s*\{\s*width\s*=\s*(\d+),\s*height\s*=\s*(\d+),\s*stairx\s*=\s*(\d+),\s*stairy\s*=\s*(\d+),\s*stairDir\s*=\s*""(\w*)""\s*\}",
        RegexOptions.Multiline);

    private BasementCatalog(string gameDir, Dictionary<string, BasementDef> defs)
    {
        GameDir = gameDir;
        Defs = defs;
    }

    /// <summary>A catalog of given definitions (tests, other maps).</summary>
    public static BasementCatalog Create(string gameDir, Dictionary<string, BasementDef> defs) => new(gameDir, defs);

    private static readonly object Gate = new();
    private static (string Key, BasementCatalog Cat)? _cache;

    public static string LuaPath(string gameDir) => Path.Combine(gameDir, "media", "maps", MapId, "basements.lua");

    /// <summary>The catalog of a game folder (cached until basements.lua changes), or null when the game has none.</summary>
    public static BasementCatalog? Load(string? gameDir)
    {
        if (gameDir is null) return null;
        var lua = LuaPath(gameDir);
        if (!File.Exists(lua)) return null;
        var key = lua + "|" + File.GetLastWriteTimeUtc(lua).Ticks;
        lock (Gate)
        {
            if (_cache is { } c && c.Key == key) return c.Cat;
            var cat = new BasementCatalog(gameDir, Parse(File.ReadAllText(lua), gameDir));
            _cache = (key, cat);
            return cat;
        }
    }

    /// <summary>The basement definitions of basements.lua (not the access pieces or spawn locations), with levels from the .pzby.</summary>
    public static Dictionary<string, BasementDef> Parse(string text, string? gameDir)
    {
        var access = text.IndexOf("procedural_basement_access", StringComparison.Ordinal);
        var spawns = text.IndexOf("procedural_basement_spawn_locations", StringComparison.Ordinal);
        var defs = new Dictionary<string, BasementDef>(StringComparer.Ordinal);
        foreach (Match m in DefLine.Matches(text))
        {
            if (access > 0 && m.Index > access) continue;
            if (spawns > 0 && m.Index > spawns && m.Index < access) continue;
            var name = m.Groups[2].Value;
            int I(int g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
            int? levels = null;
            if (gameDir is not null) levels = PzbyLevels(Path.Combine(gameDir, "media", "binmap", name + ".pzby"));
            var fixedY = StairYFixes.TryGetValue(name, out var fy);
            defs[name] = new BasementDef(name, I(3), I(4), I(5), fixedY ? fy : I(6), m.Groups[7].Value, !m.Groups[1].Success, levels, fixedY);
        }
        return defs;
    }

    /// <summary>The number of levels in a .pzby's header, or null when it is missing or not a .pzby.</summary>
    public static int? PzbyLevels(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var buf = new byte[Math.Min(f.Length, 1 << 20)];
            var n = f.Read(buf, 0, buf.Length);
            if (n < 12 || buf[0] != 'P' || buf[1] != 'Z' || buf[2] != 'B' || buf[3] != 'Y') return null;
            var pos = 8;
            var count = BitConverter.ToInt32(buf, pos);
            pos += 4;
            for (var i = 0; i < count; i++)
            {
                pos = Array.IndexOf(buf, (byte)'\n', pos) + 1;
                if (pos <= 0) return null;
            }
            return pos + 12 <= n ? BitConverter.ToInt32(buf, pos + 8) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public BasementDef? Def(string name) => Defs.TryGetValue(name, out var d) ? d : null;

    /// <summary>The basement's building file (rooms and squares), read once.</summary>
    public PzbyFile? Pzby(string name)
    {
        lock (_pzby)
            if (_pzby.TryGetValue(name, out var p)) return p;
        PzbyFile? file = null;
        try
        {
            var path = Path.Combine(GameDir, "media", "binmap", name + ".pzby");
            if (File.Exists(path)) file = PzbyFile.Read(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException) { file = null; }
        lock (_pzby)
        {
            if (_pzby.Count > 64) _pzby.Clear();
            _pzby[name] = file;
        }
        return file;
    }

    /// <summary>Catalog entries: basements the game ships a .pzby for.</summary>
    public IEnumerable<BasementDef> Items() => Defs.Values.Where(d => d.Levels is not null);

    private static IReadOnlyDictionary<string, BasementText>? _texts;

    /// <summary>Our names (Resources/basement-names.json, made by the world editor from the game's data).</summary>
    public static IReadOnlyDictionary<string, BasementText> Texts
    {
        get
        {
            if (_texts is not null) return _texts;
            var map = new Dictionary<string, BasementText>(StringComparer.Ordinal);
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("basement-names.json");
            if (s is not null && JsonNode.Parse(s)?["items"] is JsonObject items)
                foreach (var (name, v) in items)
                {
                    if (v is not JsonObject o) continue;
                    string S(string k) => o[k]?.GetValue<string>() ?? "";
                    List<string> L(string k) => o[k] is JsonArray a ? a.Select(x => x?.GetValue<string>() ?? "").ToList() : [];
                    var inMap = o["in_map"] is JsonArray im
                        ? im.OfType<JsonObject>().Select(p => new[] { p["x"]!.GetValue<int>(), p["y"]!.GetValue<int>(), p["depth"]?.GetValue<int>() ?? 0 }).ToList()
                        : [];
                    map[name] = new BasementText(S("title"), S("kind"), S("group"), L("info"), S("title_en"), S("kind_en"), S("group_en"), L("info_en"), inMap);
                }
            return _texts = map;
        }
    }
}

/// <summary>One basement placed by a project: the top stair square x,y (floor z) and the basement's name.</summary>
public sealed record BasementPlacement(string Basement, int X, int Y, int Z = 0, string? StairDir = null, string? Access = null);

/// <summary>A message of the check or the mod writer: an i18n key (app section) and its arguments.</summary>
public sealed record BasementMsg(string Key, params object[] Args);

public sealed record BasementFootprint(int X, int Y, int W, int H, string StairDir, int? Levels);

public sealed record BasementCheckResult(string Status, IReadOnlyList<BasementMsg> Problems, IReadOnlyList<BasementMsg> Warnings,
    BasementFootprint Footprint, IReadOnlyList<int[]> Stairs, int[] Entry, int[]? ZRange);

/// <summary>
/// Can a basement go with its stairs at x,y? Reads the map cells around it (rooms of the .lotheader, squares of the
/// .lotpack) like the world editor's placement check (pzwe/placement.py): blocking problems (status "block") and
/// warnings ("warn"); "ok" when there are none.
/// </summary>
public static class BasementCheck
{
    /// <summary>Tiles that may stay on the stair squares and the square in front of them (ground, grass, plants).</summary>
    private static readonly string[] Free =
        ["blends_", "floors_exterior", "e_newgrass", "d_", "vegetation_groundcover", "floors_burnt", "f_", "overlay_grime",
         "street_trafficlines", "blends_grassoverlays"];

    public static BasementFootprint Footprint(BasementDef d, int x, int y) => new(x - d.StairX, y - d.StairY, d.Width, d.Height, d.StairDir, d.Levels);

    /// <summary>The three stair squares and the square in front of them.</summary>
    public static (List<(int X, int Y)> Stairs, (int X, int Y) Entry) Stairs(int x, int y, string dir) =>
        dir == "W" ? ([(x, y), (x + 1, y), (x + 2, y)], (x - 1, y)) : ([(x, y), (x, y + 1), (x, y + 2)], (x, y - 1));

    private sealed class Cells(MapLots lots)
    {
        private readonly Dictionary<(int, int), LotCell?> _cells = [];
        public LotCell? Get(int cx, int cy)
        {
            if (!_cells.TryGetValue((cx, cy), out var c)) _cells[(cx, cy)] = c = lots.Cell(cx, cy, -8, 0);
            return c;
        }
        public string[] Tiles(int x, int y, int z)
        {
            const int C = LotHeader.CellSize;
            int cx = LotMap.FloorDiv(x, C), cy = LotMap.FloorDiv(y, C);
            if (!_cells.TryGetValue((cx, cy), out var cell) || cell is null) return [];
            var t = cell.Square(x - cx * C, y - cy * C, z);
            if (t is null) return [];
            var names = cell.Header.Tiles;
            return t.Select(i => (uint)i < (uint)names.Count ? names[i] : "").ToArray();
        }
    }

    public static BasementCheckResult Check(BasementCatalog cat, MapLots lots, string name, int x, int y, IReadOnlyList<BasementPlacement>? project = null)
    {
        var d = cat.Def(name) ?? throw new ArgumentException("unknown basement " + name);
        var f = Footprint(d, x, y);
        const int C = LotHeader.CellSize;
        var problems = new List<BasementMsg>();
        var warnings = new List<BasementMsg>();
        var cells = new Cells(lots);
        var present = new List<(int Cx, int Cy)>();
        for (var cx = LotMap.FloorDiv(f.X - 1, C); cx <= LotMap.FloorDiv(f.X + f.W, C); cx++)
            for (var cy = LotMap.FloorDiv(f.Y - 1, C); cy <= LotMap.FloorDiv(f.Y + f.H, C); cy++)
            {
                if (cx < 0 || cy < 0 || lots.FolderOf(cx, cy) is null)
                {
                    problems.Add(new BasementMsg("bsmChkCell", cx, cy));
                    continue;
                }
                cells.Get(cx, cy);
                present.Add((cx, cy));
            }
        var (stairs, entry) = Stairs(x, y, f.StairDir);
        var squares = stairs.Append(entry).ToList();

        // Rooms of existing buildings over and under the footprint, and the rooms the stairs would stand in.
        var under = new List<((int, int, int) Key, SortedSet<string> Names)>();
        var above = new List<((int, int, int) Key, List<string> Names)>();
        var inside = new Dictionary<(int, int), string>();
        foreach (var (cx, cy) in present)
        {
            var cell = cells.Get(cx, cy);
            if (cell is null) continue;
            var h = cell.Header;
            var roomBuilding = new Dictionary<int, int>();
            for (var bi = 0; bi < h.Buildings.Count; bi++)
                foreach (var ri in h.Buildings[bi]) roomBuilding[ri] = bi;
            for (var ri = 0; ri < h.Rooms.Count; ri++)
            {
                var room = h.Rooms[ri];
                foreach (var (a, b, rw, rh) in room.Rects)
                {
                    int ax = cx * C + a, by = cy * C + b;
                    if (ax < f.X + f.W && ax + rw > f.X && by < f.Y + f.H && by + rh > f.Y)
                    {
                        var key = (cx, cy, roomBuilding.TryGetValue(ri, out var bld) ? bld : -ri);
                        if (room.Level < 0)
                        {
                            var i = under.FindIndex(u => u.Key == key);
                            if (i < 0) under.Add((key, new SortedSet<string>(StringComparer.Ordinal) { room.Name }));
                            else under[i].Names.Add(room.Name);
                        }
                        else
                        {
                            var i = above.FindIndex(u => u.Key == key);
                            if (i < 0) above.Add((key, [room.Name]));
                            else if (!above[i].Names.Contains(room.Name)) above[i].Names.Add(room.Name);
                        }
                    }
                    foreach (var (sx, sy) in squares)
                        if (room.Level == 0 && room.Name != "emptyoutside" && ax <= sx && sx < ax + rw && by <= sy && sy < by + rh)
                            inside[(sx, sy)] = room.Name;
                }
            }
        }
        foreach (var (_, names) in under)
            problems.Add(new BasementMsg("bsmChkUnder", string.Join(", ", names)));
        if (above.Count > 0)
        {
            var types = above.Select(a => LotMap.BuildingType(a.Names.Order(StringComparer.Ordinal))).Distinct().ToArray();
            warnings.Add(new BasementMsg("bsmChkAbove", above.Count, new BuildingTypes(types)));
        }
        // Underground tiles without rooms (caves, tunnels).
        if (under.Count == 0)
        {
            var found = false;
            for (var X = f.X; X < f.X + f.W && !found; X++)
                for (var Y = f.Y; Y < f.Y + f.H && !found; Y++)
                    for (var z = -8; z < 0; z++)
                        if (cells.Tiles(X, Y, z).Length > 0)
                        {
                            problems.Add(new BasementMsg("bsmChkTiles", X, Y));
                            found = true;
                            break;
                        }
        }
        // Inside a house is fine (vanilla house basements do this: the game cuts the floor and puts the stairs in),
        // as long as the squares are bare floor: no walls, doors or furniture.
        if (inside.Count > 0)
        {
            if (inside.Count < squares.Count) problems.Add(new BasementMsg("bsmChkSplit"));
            else warnings.Add(new BasementMsg("bsmChkInside", string.Join(", ", inside.Values.Distinct().Order(StringComparer.Ordinal))));
        }
        var road = false;
        foreach (var (sx, sy) in squares)
        {
            var tiles = cells.Tiles(sx, sy, 0);
            var isInside = inside.ContainsKey((sx, sy));
            var bad = tiles.Where(t => !Free.Any(p => t.StartsWith(p, StringComparison.Ordinal))
                                       && !(isInside && t.StartsWith("floors_", StringComparison.Ordinal))).ToList();
            if (isInside && bad.Count > 0)
            {
                problems.Add(new BasementMsg("bsmChkInsideBusy", sx, sy, string.Join(", ", bad.Take(3))));
                continue;
            }
            if (tiles.Any(t => t.StartsWith("blends_natural_02", StringComparison.Ordinal))) problems.Add(new BasementMsg("bsmChkWater", sx, sy));
            else if (bad.Count > 0) problems.Add(new BasementMsg("bsmChkBusy", sx, sy, string.Join(", ", bad.Take(3))));
            else if (!road && tiles.Any(t => t.Contains("street", StringComparison.Ordinal) || t.Contains("road", StringComparison.Ordinal)))
            {
                road = true;
                warnings.Add(new BasementMsg("bsmChkRoad", sx, sy));
            }
        }
        var water = false;
        for (var X = f.X; X < f.X + f.W && !water; X += 2)
            for (var Y = f.Y; Y < f.Y + f.H; Y += 2)
                if (cells.Tiles(X, Y, 0).Any(t => t.StartsWith("blends_natural_02", StringComparison.Ordinal))) { water = true; break; }
        if (water) warnings.Add(new BasementMsg("bsmChkWaterAbove"));
        // Other placements of the project: the game does not let basements overlap; keep a square between them.
        foreach (var p in project ?? [])
        {
            if (p.X == x && p.Y == y && p.Basement == name) continue;
            if (cat.Def(p.Basement) is not { } od) continue;
            var o = Footprint(od, p.X, p.Y);
            if (o.X < f.X + f.W + 1 && o.X + o.W + 1 > f.X && o.Y < f.Y + f.H + 1 && o.Y + o.H + 1 > f.Y)
                problems.Add(new BasementMsg("bsmChkOverlap", p.Basement, p.X, p.Y));
        }
        var status = problems.Count > 0 ? "block" : warnings.Count > 0 ? "warn" : "ok";
        return new BasementCheckResult(status, problems, warnings, f, stairs.Select(s => new[] { s.X, s.Y }).ToList(),
            [entry.X, entry.Y], f.Levels is { } lv ? [-lv, -1] : null);
    }
}

/// <summary>Building type ids in a message: shown as the map legend's names, lower case, sorted.</summary>
public sealed record BuildingTypes(IReadOnlyList<string> Ids);

/// <summary>A basements mod being made: the mod's folder name (id), its display name and the placements.</summary>
public sealed class BasementProject
{
    public const string FileName = "worlded-project.json";
    public static readonly Regex IdRx = new(@"^[A-Za-z0-9_\-]+$");
    private static readonly Regex LuaSpawn = new(
        @"\{\s*x=(\d+),\s*y=(\d+),(?:\s*z=(-?\d+),)?\s*stairDir=""(\w*)"",\s*choices=\{""([^""]+)""[^}]*\}(?:,\s*access=""([^""]+)"")?\s*\}");

    public string ModId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Map { get; set; } = BasementCatalog.MapId;
    public List<BasementPlacement> Placements { get; set; } = [];

    private static readonly string[] Known = ["mod_id", "name", "map", "placements"];
    // Keys this app does not use (the world editor's "moved" houses, say): written back unchanged.
    private readonly List<(string Key, JsonNode? Value)> other = [];

    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["mod_id"] = ModId,
            ["name"] = Name,
            ["map"] = Map,
            ["placements"] = new JsonArray(Placements.Select(p => (JsonNode)new JsonObject
            {
                ["basement"] = p.Basement, ["x"] = p.X, ["y"] = p.Y, ["z"] = p.Z, ["stairDir"] = p.StairDir, ["access"] = p.Access,
            }).ToArray()),
        };
        foreach (var (k, v) in other) o[k] = v?.DeepClone();
        return o;
    }

    /// <summary>The world editor moved or demolished houses or cleared land in this project: the mod then has its own map, which this app
    /// cannot write yet (its basements must go under that map, see the world editor's MERGE.md 10.1).</summary>
    public bool ChangesMap => other.Any(e => e.Key is "moved" or "demolished" or "cleared" && e.Value is JsonArray { Count: > 0 });

    /// <summary>Takes the keys this app does not use from an older copy of the project, unless already set.</summary>
    public void KeepOtherKeys(BasementProject old)
    {
        foreach (var (k, v) in old.other)
            if (!other.Any(e => e.Key == k)) other.Add((k, v?.DeepClone()));
    }

    public static BasementProject FromJson(JsonNode n)
    {
        var p = new BasementProject
        {
            ModId = n["mod_id"]?.GetValue<string>() ?? "",
            Name = n["name"]?.GetValue<string>() ?? "",
            Map = n["map"]?.GetValue<string>() ?? BasementCatalog.MapId,
        };
        if (n is JsonObject all)
            foreach (var (k, v) in all)
                if (!Known.Contains(k)) p.other.Add((k, v?.DeepClone()));
        if (n["placements"] is JsonArray a)
            foreach (var q in a.OfType<JsonObject>())
                p.Placements.Add(new BasementPlacement(q["basement"]!.GetValue<string>(), q["x"]!.GetValue<int>(), q["y"]!.GetValue<int>(),
                    q["z"]?.GetValue<int>() ?? 0, q["stairDir"]?.GetValue<string>(), q["access"]?.GetValue<string>()));
        if (p.Name.Length == 0) p.Name = p.ModId;
        return p;
    }

    /// <summary>The Basements.lua of a mod folder, if it has one.</summary>
    public static string? LuaFile(string modDir)
    {
        var shared = Path.Combine(modDir, "42", "media", "lua", "shared");
        if (!Directory.Exists(shared)) return null;
        try
        {
            return Directory.EnumerateDirectories(shared).Select(d => Path.Combine(d, "Basements.lua")).FirstOrDefault(File.Exists);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Whether a mod folder is a basements project (ours or the world editor's): the project file or a Basements API Lua file.</summary>
    public static bool IsProject(string modDir)
    {
        if (File.Exists(Path.Combine(modDir, FileName))) return true;
        var lua = LuaFile(modDir);
        try { return lua is not null && File.ReadAllText(lua).Contains("Basements.getAPIv1", StringComparison.Ordinal); }
        catch (IOException) { return false; }
    }

    /// <summary>Opens a project: the project file, or else the placements read back from the mod's Basements.lua.</summary>
    public static BasementProject Open(string modDir)
    {
        var id = Path.GetFileName(modDir.TrimEnd('\\', '/'));
        var file = Path.Combine(modDir, FileName);
        if (File.Exists(file))
        {
            var p = FromJson(JsonNode.Parse(File.ReadAllText(file))!);
            if (p.ModId.Length == 0) p.ModId = id;
            return p;
        }
        var proj = new BasementProject { ModId = id, Name = id };
        var info = Path.Combine(modDir, "42", "mod.info");
        if (File.Exists(info) && Regex.Match(File.ReadAllText(info), @"^name=(.*)$", RegexOptions.Multiline) is { Success: true } m)
            proj.Name = m.Groups[1].Value.Trim();
        if (LuaFile(modDir) is { } lua)
            foreach (Match s in LuaSpawn.Matches(File.ReadAllText(lua)))
                proj.Placements.Add(new BasementPlacement(s.Groups[5].Value, int.Parse(s.Groups[1].Value, CultureInfo.InvariantCulture),
                    int.Parse(s.Groups[2].Value, CultureInfo.InvariantCulture),
                    s.Groups[3].Success ? int.Parse(s.Groups[3].Value, CultureInfo.InvariantCulture) : 0,
                    s.Groups[4].Value, s.Groups[6].Success ? s.Groups[6].Value : null));
        return proj;
    }

    /// <summary>The basements projects among a profile's mods.</summary>
    public static List<BasementProject> List(string modsDir)
    {
        var list = new List<BasementProject>();
        if (!Directory.Exists(modsDir)) return list;
        foreach (var d in Directory.EnumerateDirectories(modsDir).Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (new DirectoryInfo(d).LinkTarget is not null || !IsProject(d)) continue;
                list.Add(Open(d));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { }
        }
        return list;
    }
}

public sealed record BasementModFiles(IReadOnlyDictionary<string, string> Files, IReadOnlyList<string> DefinitionsAdded,
    IReadOnlyList<BasementMsg> Warnings, IReadOnlyList<BasementLift> Lifts);

public sealed record BasementModWrite(string Dir, IReadOnlyList<string> Files, string? BackupDir, IReadOnlyList<BasementMsg> Warnings);

/// <summary>
/// The Build 42 mod that adds a project's basements through the Basements API (no map cells change), in the layout the
/// world editor writes (pzwe/basements.py): common/, 42/mod.info, 42/media/lua/shared/&lt;id&gt;/Basements.lua and the
/// project file, so both programs open the same project.
/// </summary>
public static class BasementMod
{
    private static string LuaString(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string LuaTable(BasementDef d) =>
        $"{{ width={d.Width}, height={d.Height}, stairx={d.StairX}, stairy={d.StairY}, stairDir=\"{d.StairDir}\" }}";

    /// <summary>The files of the mod (paths relative to the mod folder, '/' separated) and notes for the user.</summary>
    public static BasementModFiles Build(BasementCatalog cat, MapLots? lots, BasementProject p)
    {
        if (!BasementProject.IdRx.IsMatch(p.ModId)) throw new ArgumentException("bsmBadId");
        if (p.Placements.Count == 0) throw new ArgumentException("bsmNoPlacementsErr");
        var defs = new SortedDictionary<string, BasementDef>(StringComparer.Ordinal);
        var warnings = new List<BasementMsg>();
        var spawn = new List<string>();
        var map = p.Map.Length > 0 ? p.Map : BasementCatalog.MapId;
        foreach (var q in p.Placements)
        {
            var d = cat.Def(q.Basement) ?? throw new ArgumentException("bsmUnknown:" + q.Basement);
            if (!d.RegisteredByGame) defs[d.Name] = d;
            var dir = q.StairDir ?? d.StairDir;
            if ((d.StairDir == "N") != (dir == "N")) warnings.Add(new BasementMsg("bsmModStairDir", q.X, q.Y));
            if (lots is not null && lots.FolderOf(LotMap.FloorDiv(q.X, LotHeader.CellSize), LotMap.FloorDiv(q.Y, LotHeader.CellSize)) is null)
                warnings.Add(new BasementMsg("bsmModCell", q.X, q.Y));
            var parts = new List<string> { $"x={q.X}", $"y={q.Y}" };
            if (q.Z != 0) parts.Add($"z={q.Z}");
            parts.Add($"stairDir=\"{dir}\"");
            parts.Add("choices={" + LuaString(q.Basement) + "}");
            if (q.Access is { Length: > 0 } acc) parts.Add("access=" + LuaString(acc));
            spawn.Add("    { " + string.Join(", ", parts) + " },");
        }
        var lines = new List<string>
        {
            $"-- {p.ModId}: basements placed with the Basements API (Build 42).",
            "-- Generated by PZ Server Config. Placements are fixed when a world is created:",
            "-- existing saves do not change.", "",
            "local MAP = " + LuaString(map), "",
        };
        if (defs.Count > 0)
        {
            lines.Add("local definitions = {");
            lines.AddRange(defs.Values.Select(d => $"    {d.Name} = {LuaTable(d)},"));
            lines.AddRange(["}", ""]);
        }
        lines.Add("local spawnLocations = {");
        lines.AddRange(spawn);
        lines.AddRange(["}", "", "local function addBasements()", "    local api = Basements.getAPIv1()"]);
        if (defs.Count > 0) lines.Add("    api:addBasementDefinitions(MAP, definitions)");
        lines.AddRange(["    api:addSpawnLocations(MAP, spawnLocations)", "end", "", "Events.OnLoadMapZones.Add(addBasements)", ""]);

        var name = p.Name.Trim().Length > 0 ? p.Name.Trim().ReplaceLineEndings(" ") : p.ModId;
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["42/mod.info"] = $"name={name}\nid={p.ModId}\ndescription=Adds basements with the Basements API (new saves only).\nversionMin=42.0\nmodversion=0.1.0\n",
            [$"42/media/lua/shared/{p.ModId}/Basements.lua"] = string.Join("\n", lines),
            [BasementProject.FileName] = p.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n",
        };
        var lifts = p.Placements.Select(q => BasementLifts.For(cat, q)).OfType<BasementLift>().ToList();
        foreach (var (k, v) in BasementLifts.Files(p.ModId, lifts)) files[k] = v;
        return new BasementModFiles(files, defs.Keys.ToList(), warnings, lifts);
    }

    /// <summary>True when the mod folder has its own map (42/media/maps) or the project moved or demolished houses.</summary>
    public static bool HasOwnMap(string modDir, BasementProject? p = null)
    {
        if (Directory.Exists(Path.Combine(modDir, "42", "media", "maps"))) return true;
        if (p?.ChangesMap == true) return true;
        var file = Path.Combine(modDir, BasementProject.FileName);
        if (p is not null || !File.Exists(file)) return false;
        try { return BasementProject.FromJson(JsonNode.Parse(File.ReadAllText(file))!).ChangesMap; }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { return false; }
    }

    /// <summary>
    /// Writes the mod into &lt;modsDir&gt;\&lt;id&gt;. An existing folder must be a basements project; its files are copied to
    /// &lt;backupRoot&gt;\&lt;id&gt;-&lt;time&gt; first, and only the mod's own files are rewritten.
    /// </summary>
    public static BasementModWrite Write(BasementCatalog cat, MapLots? lots, BasementProject p, string modsDir, string backupRoot)
    {
        var root = Path.GetFullPath(Path.Combine(modsDir, p.ModId));
        if (!root.StartsWith(Path.GetFullPath(modsDir).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("bsmBadId");
        // The world editor keeps more in the project file (moved houses): carry those keys over.
        var oldFile = Path.Combine(root, BasementProject.FileName);
        if (File.Exists(oldFile))
        {
            try { p.KeepOtherKeys(BasementProject.FromJson(JsonNode.Parse(File.ReadAllText(oldFile))!)); }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException) { }
        }
        // A mod with its own map (houses moved or demolished in the world editor) is saved by the world editor only.
        if (HasOwnMap(root, p)) throw new InvalidOperationException("bsmOwnMap");
        var built = Build(cat, lots, p);
        string? backup = null;
        if (Directory.Exists(root))
        {
            if (new DirectoryInfo(root).LinkTarget is not null || !BasementProject.IsProject(root)) throw new InvalidOperationException("bsmNotOurs");
            var existing = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Where(f => !f.Contains(".worlded-mcp-backup", StringComparison.OrdinalIgnoreCase)).ToList();
            if (existing.Count > 0)
            {
                backup = Path.Combine(backupRoot, p.ModId + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
                foreach (var f in existing)
                {
                    var to = Path.Combine(backup, Path.GetRelativePath(root, f));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(f, to, true);
                }
            }
        }
        Directory.CreateDirectory(Path.Combine(root, "common"));
        var written = new List<string>();
        var utf8 = new UTF8Encoding(false);
        foreach (var (rel, text) in built.Files)
        {
            var path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, utf8);
            written.Add(path);
        }
        // A lift the mod no longer has (bunker removed, or the world editor's single-player lift): its files go (backed up above).
        foreach (var rel in BasementLifts.AllPaths(p.ModId).Where(r => !built.Files.ContainsKey(r)))
        {
            var path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path)) File.Delete(path);
        }
        return new BasementModWrite(root, written, backup, built.Warnings);
    }
}

/// <summary>The server's world save: basements are placed when a world is created, so a new mod needs a new world.</summary>
public static class ServerWorld
{
    public static string SaveDir(ServerConfig cfg) => Path.Combine(cfg.ProfileDir, "Saves", "Multiplayer", cfg.Name);

    public static bool Exists(ServerConfig cfg)
    {
        var d = SaveDir(cfg);
        try { return Directory.Exists(d) && Directory.EnumerateFileSystemEntries(d).Any(); }
        catch (IOException) { return false; }
    }

    /// <summary>Moves the world to &lt;profile&gt;\pzcfg-backups\_worlds\&lt;server&gt;-&lt;time&gt;; the next start makes a new one. Players' accounts (db) stay.</summary>
    public static string MoveToBackup(ServerConfig cfg)
    {
        if (ServerProcess.Find(cfg.ProfileDir, cfg.Name).Count > 0) throw new InvalidOperationException("bsmWorldRunning");
        var src = SaveDir(cfg);
        if (!Directory.Exists(src)) throw new DirectoryNotFoundException(src);
        var dst = Path.Combine(cfg.ProfileDir, "pzcfg-backups", "_worlds", cfg.Name + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        Directory.Move(src, dst);
        return dst;
    }
}

/// <summary>Formats basement messages with the program's texts.</summary>
public static class BasementTexts
{
    public static string Format(AppTexts texts, BasementMsg m) =>
        texts.App(m.Key, m.Args.Select(a => a is BuildingTypes bt
            ? (object)string.Join(", ", bt.Ids.Select(id => texts.App("mapType_" + id).ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal))
            : a).ToArray());
}
