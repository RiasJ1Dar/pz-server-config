using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using MoonSharp.Interpreter;

namespace PzCfg.Core;

public sealed record SpawnPoint(int X, int Y, int Z);

public sealed class SpawnProfession
{
    public string Name { get; set; } = "";
    public List<SpawnPoint> Points { get; set; } = [];
}

/// <summary>
/// One entry of &lt;server&gt;_spawnregions.lua. The game knows three forms:
/// file = "media/maps/…/spawnpoints.lua" (a map's own points, read-only here),
/// serverfile = "&lt;name&gt;.lua" (a points file in the profile's Server folder),
/// and points = { … } written inside the regions file.
/// </summary>
public sealed class SpawnRegion
{
    public string Name { get; set; } = "";
    public string? File { get; set; }
    public string? ServerFile { get; set; }
    /// <summary>True when the points are written inside the regions file.</summary>
    public bool Inline { get; set; }
    public List<SpawnProfession> Professions { get; set; } = [];
    /// <summary>Where the points were read from (null for inline points).</summary>
    public string? Source { get; set; }
    /// <summary>Why the points could not be read, or null.</summary>
    public string? Error { get; set; }
    public bool Editable => ServerFile is not null || Inline;
    public int Count => Professions.Sum(p => p.Points.Count);
}

public sealed record SpawnRegionRef(string Name, string File, string Source);

public sealed record SpawnProfessionInfo(string Id, string Name);

public sealed record SpawnError(string Region, string Code, params object[] Args);

public sealed class SpawnSet
{
    public string RegionsPath { get; init; } = "";
    public bool Exists { get; init; }
    public string? Error { get; init; }
    public List<SpawnRegion> Regions { get; init; } = [];
}

/// <summary>Reads and writes the spawn regions and spawn points of a server.</summary>
public static class Spawns
{
    public const int MinZ = -32, MaxZ = 31, MaxXY = 1_000_000;
    public const string Unemployed = "unemployed";

    private static readonly Regex LuaIdentifier = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

    public static string RegionsPath(ServerConfig cfg) => Path.Combine(cfg.ServerDir, cfg.Name + "_spawnregions.lua");

    /// <summary>The file name the game itself suggests for a server's own points.</summary>
    public static string DefaultServerFile(ServerConfig cfg) => cfg.Name + "_spawnpoints.lua";

    public static SpawnSet Load(ServerConfig cfg, string? gameDir, IReadOnlyList<ModInfo> mods)
    {
        var path = RegionsPath(cfg);
        if (!System.IO.File.Exists(path))
            return new SpawnSet { RegionsPath = path, Exists = false, Regions = [] };
        List<SpawnRegion> regions;
        try
        {
            regions = ReadRegions(System.IO.File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is InterpreterException or FormatException)
        {
            return new SpawnSet { RegionsPath = path, Exists = true, Error = Message(ex) };
        }
        foreach (var r in regions) LoadPoints(r, cfg, gameDir, mods);
        return new SpawnSet { RegionsPath = path, Exists = true, Regions = regions };
    }

    private static void LoadPoints(SpawnRegion r, ServerConfig cfg, string? gameDir, IReadOnlyList<ModInfo> mods)
    {
        if (r.Inline) return;
        string? file = r.File is not null ? ResolveGameFile(r.File, gameDir, mods) : ServerFilePath(cfg, r.ServerFile!);
        r.Source = file ?? (r.File ?? r.ServerFile);
        if (file is null || !System.IO.File.Exists(file))
        {
            r.Error = "notFound";
            return;
        }
        try
        {
            r.Professions = ReadPoints(System.IO.File.ReadAllText(file));
        }
        catch (Exception ex) when (ex is InterpreterException or FormatException)
        {
            r.Error = Message(ex);
        }
    }

    private static string Message(Exception ex) => ex is InterpreterException ie ? (ie.DecoratedMessage ?? ie.Message) : ex.Message;

    /// <summary>A path like "media/maps/X/spawnpoints.lua" as the game resolves it: enabled mods first (last wins), then the game.</summary>
    public static string? ResolveGameFile(string rel, string? gameDir, IReadOnlyList<ModInfo> mods)
    {
        rel = rel.Replace('\\', '/').TrimStart('/');
        if (rel.Contains("../")) return null;
        for (var i = mods.Count - 1; i >= 0; i--)
            for (var j = mods[i].ContentDirs.Count - 1; j >= 0; j--)
            {
                var p = Path.Combine(mods[i].ContentDirs[j], rel);
                if (System.IO.File.Exists(p)) return p;
            }
        if (gameDir is null) return null;
        return Path.Combine(gameDir, rel);
    }

    /// <summary>A serverfile name resolved inside the Server folder; null if it points outside.</summary>
    public static string? ServerFilePath(ServerConfig cfg, string name)
    {
        var full = Path.GetFullPath(Path.Combine(cfg.ServerDir, name));
        var root = Path.GetFullPath(cfg.ServerDir) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    // ---------- reading (a sandboxed Lua interpreter, like the game runs these files) ----------

    private static Script NewScript()
    {
        var s = new Script(CoreModules.Preset_HardSandbox);
        s.Globals["mergeTable"] = (Func<ScriptExecutionContext, CallbackArguments, DynValue>)((ctx, args) =>
        {
            var res = new Table(s);
            for (var i = 0; i < args.Count; i++)
            {
                var t = args[i].Table;
                if (t is null) continue;
                foreach (var v in t.Values) res.Append(v);
            }
            return DynValue.NewTable(res);
        });
        return s;
    }

    private static DynValue CallGlobal(string code, string function)
    {
        var s = NewScript();
        s.DoString(code);
        var fn = s.Globals.Get(function);
        if (fn.Type != DataType.Function) throw new FormatException($"function {function}() not found");
        return s.Call(fn);
    }

    public static List<SpawnRegion> ReadRegions(string code)
    {
        var res = CallGlobal(code, "SpawnRegions");
        if (res.Table is null) throw new FormatException("SpawnRegions() must return a table");
        var list = new List<SpawnRegion>();
        foreach (var v in res.Table.Values)
        {
            var t = v.Table;
            if (t is null) continue;
            var name = t.Get("name").CastToString();
            if (name is null) continue;
            var r = new SpawnRegion { Name = name };
            if (t.Get("file").Type == DataType.String) r.File = t.Get("file").String;
            else if (t.Get("serverfile").Type == DataType.String) r.ServerFile = t.Get("serverfile").String;
            else if (t.Get("points").Table is { } pts) { r.Inline = true; r.Professions = ReadProfessions(pts); }
            else continue;
            list.Add(r);
        }
        return list;
    }

    public static List<SpawnProfession> ReadPoints(string code)
    {
        var res = CallGlobal(code, "SpawnPoints");
        if (res.Table is null) throw new FormatException("SpawnPoints() must return a table");
        return ReadProfessions(res.Table);
    }

    private static List<SpawnProfession> ReadProfessions(Table t)
    {
        var list = new List<SpawnProfession>();
        foreach (var pair in t.Pairs)
        {
            if (pair.Key.Type != DataType.String || pair.Value.Table is null) continue;
            var prof = new SpawnProfession { Name = pair.Key.String };
            foreach (var pv in pair.Value.Table.Values)
                if (pv.Table is { } pt && ReadPoint(pt) is { } p) prof.Points.Add(p);
            list.Add(prof);
        }
        return list;
    }

    private static SpawnPoint? ReadPoint(Table t)
    {
        double? N(string k) => t.Get(k).Type == DataType.Number ? t.Get(k).Number : null;
        var z = (int)(N("posZ") ?? 0);
        // Old format: cell (300×300) plus a position inside it — the game converts it the same way.
        if (N("worldX") is { } wx && N("worldY") is { } wy && N("posX") is { } px && N("posY") is { } py)
            return new SpawnPoint((int)wx * 300 + (int)px, (int)wy * 300 + (int)py, z);
        if (N("posX") is { } x && N("posY") is { } y) return new SpawnPoint((int)x, (int)y, z);
        return null;
    }

    // ---------- available regions ----------

    /// <summary>Map folders with a spawnpoints.lua: the game's and those of the given mods.</summary>
    public static IReadOnlyList<SpawnRegionRef> Available(string? gameDir, IReadOnlyList<ModInfo> mods)
    {
        var res = new List<SpawnRegionRef>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Scan(string root, string source)
        {
            var maps = Path.Combine(root, "media", "maps");
            if (!Directory.Exists(maps)) return;
            foreach (var d in Directory.EnumerateDirectories(maps).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (!System.IO.File.Exists(Path.Combine(d, "spawnpoints.lua"))) continue;
                var name = Path.GetFileName(d);
                if (seen.Add(name)) res.Add(new SpawnRegionRef(name, $"media/maps/{name}/spawnpoints.lua", source));
            }
        }
        foreach (var m in mods) foreach (var c in m.ContentDirs) Scan(c, m.Id);
        if (gameDir is not null) Scan(gameDir, "game");
        return res;
    }

    /// <summary>Professions from the game's scripts, with their names in the given texts.</summary>
    public static IReadOnlyList<SpawnProfessionInfo> Professions(string? gameDir, Translations tr, string lang)
    {
        var res = new List<SpawnProfessionInfo>();
        var file = gameDir is null ? null : Path.Combine(gameDir, "media", "scripts", "generated", "characters", "character_professions.txt");
        if (file is not null && System.IO.File.Exists(file))
        {
            string? id = null;
            foreach (var raw in System.IO.File.ReadLines(file))
            {
                var line = raw.Trim().TrimEnd(',');
                var i = line.IndexOf('=');
                if (i <= 0) continue;
                var k = line[..i].Trim();
                var v = line[(i + 1)..].Trim();
                if (k == "CharacterProfession") id = v.Contains(':') ? v[(v.IndexOf(':') + 1)..] : v;
                else if (k == "UIName" && id is not null)
                {
                    res.Add(new SpawnProfessionInfo(id, tr.Get(v, lang) ?? id));
                    id = null;
                }
            }
        }
        if (res.Count == 0)
            foreach (var id in "unemployed burglar burgerflipper carpenter chef constructionworker doctor electrician engineer farmer fireofficer fisherman fitnessInstructor lumberjack mechanics metalworker nurse parkranger policeofficer rancher repairman securityguard smither tailor veteran".Split(' '))
                res.Add(new SpawnProfessionInfo(id, id));
        return res.OrderBy(p => p.Id == Unemployed ? 0 : 1).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ---------- checking and writing ----------

    public static List<SpawnError> Validate(IReadOnlyList<SpawnRegion> regions)
    {
        var errors = new List<SpawnError>();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in regions)
        {
            var label = r.Name;
            if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Contains('\n')) errors.Add(new SpawnError(label, "spawn.name"));
            if (r.ServerFile is not null)
            {
                if (!IsValidServerFile(r.ServerFile)) errors.Add(new SpawnError(label, "spawn.file", r.ServerFile));
                else if (!files.Add(r.ServerFile)) errors.Add(new SpawnError(label, "spawn.fileTwice", r.ServerFile));
            }
            if (r.File is not null && (r.File.Contains("..") || r.File.Contains('"') || r.File.Contains('\n')))
                errors.Add(new SpawnError(label, "spawn.file", r.File));
            if (!r.Editable) continue;
            if (!r.Professions.Any(p => p.Name == Unemployed && p.Points.Count > 0))
                errors.Add(new SpawnError(label, "spawn.unemployed"));
            foreach (var p in r.Professions)
            {
                if (!LuaIdentifier.IsMatch(p.Name) && (p.Name.Length == 0 || p.Name.Contains('\n')))
                    errors.Add(new SpawnError(label, "spawn.profName", p.Name));
                if (p.Points.Count == 0) errors.Add(new SpawnError(label, "spawn.profEmpty", p.Name));
                foreach (var pt in p.Points)
                    if (pt.X is < 0 or > MaxXY || pt.Y is < 0 or > MaxXY || pt.Z is < MinZ or > MaxZ)
                    {
                        errors.Add(new SpawnError(label, "spawn.point", p.Name, pt.X, pt.Y, pt.Z));
                        break;
                    }
            }
        }
        return errors;
    }

    public static bool IsValidServerFile(string name) =>
        name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) && name.Length is > 4 and <= 120 &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.Trim() == name && !name.Contains("..");

    public sealed record SaveResult(bool Ok, IReadOnlyList<SpawnError> Errors, string? BackupDir, IReadOnlyList<string> Written);

    /// <summary>Checks the regions; if all is well, backs up and writes the regions file and the server points files.</summary>
    public static SaveResult Save(ServerConfig cfg, IReadOnlyList<SpawnRegion> regions)
    {
        var errors = Validate(regions);
        if (errors.Count > 0) return new SaveResult(false, errors, null, []);
        var outputs = new List<(string Path, byte[] Bytes)>
        {
            (RegionsPath(cfg), Encode(WriteRegions(regions))),
        };
        foreach (var r in regions.Where(r => r.ServerFile is not null))
            outputs.Add((ServerFilePath(cfg, r.ServerFile!)!, Encode(WritePoints(r.Professions))));
        var changed = outputs.Where(o => !System.IO.File.Exists(o.Path) || !System.IO.File.ReadAllBytes(o.Path).AsSpan().SequenceEqual(o.Bytes)).ToList();
        if (changed.Count == 0) return new SaveResult(true, [], null, []);
        var backup = Backups.Create(cfg, "spawns", changed.Select(c => c.Path));
        foreach (var (p, b) in changed) ServerConfig.WriteAtomic(p, b);
        return new SaveResult(true, [], backup, changed.Select(c => Path.GetFileName(c.Path)).ToList());
    }

    private static byte[] Encode(string s) => new UTF8Encoding(false).GetBytes(s);

    private const string NL = "\r\n";

    /// <summary>The regions file in the layout the game writes itself (SpawnRegions.saveRegionsFile).</summary>
    public static string WriteRegions(IEnumerable<SpawnRegion> regions)
    {
        var sb = new StringBuilder();
        sb.Append("function SpawnRegions()").Append(NL).Append("\treturn {").Append(NL);
        foreach (var r in regions)
        {
            if (r.File is not null)
                sb.Append("\t\t{ name = ").Append(Str(r.Name)).Append(", file = ").Append(Str(r.File)).Append(" },").Append(NL);
            else if (r.ServerFile is not null)
                sb.Append("\t\t{ name = ").Append(Str(r.Name)).Append(", serverfile = ").Append(Str(r.ServerFile)).Append(" },").Append(NL);
            else
            {
                sb.Append("\t\t{ name = ").Append(Str(r.Name)).Append(',').Append(NL).Append("\t\t\tpoints = {").Append(NL);
                foreach (var p in r.Professions)
                {
                    sb.Append("\t\t\t\t").Append(Key(p.Name)).Append(" = {").Append(NL);
                    foreach (var pt in p.Points) sb.Append("\t\t\t\t\t").Append(Point(pt)).Append(',').Append(NL);
                    sb.Append("\t\t\t\t},").Append(NL);
                }
                sb.Append("\t\t\t}").Append(NL).Append("\t\t},").Append(NL);
            }
        }
        sb.Append("\t}").Append(NL).Append("end").Append(NL);
        return sb.ToString();
    }

    /// <summary>A points file in the layout the game writes itself (SpawnRegions.savePointsFile).</summary>
    public static string WritePoints(IEnumerable<SpawnProfession> professions)
    {
        var sb = new StringBuilder();
        sb.Append("function SpawnPoints()").Append(NL).Append("\treturn {").Append(NL);
        foreach (var p in professions)
        {
            sb.Append("\t\t").Append(Key(p.Name)).Append(" = {").Append(NL);
            foreach (var pt in p.Points) sb.Append("\t\t\t").Append(Point(pt)).Append(',').Append(NL);
            sb.Append("\t\t},").Append(NL);
        }
        sb.Append("\t}").Append(NL).Append("end").Append(NL);
        return sb.ToString();
    }

    private static string Point(SpawnPoint p) => string.Create(CultureInfo.InvariantCulture, $"{{ posX = {p.X}, posY = {p.Y}, posZ = {p.Z} }}");

    private static string Key(string k) => LuaIdentifier.IsMatch(k) ? k : "[" + Str(k) + "]";

    private static string Str(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r") + "\"";
}

/// <summary>
/// The picture of the world the game shows on its spawn selection screen: media/maps/&lt;map&gt;/spawnSelectImagePyramid.zip,
/// 256-pixel PNG tiles, level 0 full size, every next level half as big.
/// </summary>
public sealed class MapPyramid : IDisposable
{
    public string ZipPath { get; }
    public string MapName { get; }
    /// <summary>World square coordinates the picture covers: x0, y0, x1, y1.</summary>
    public int[] Bounds { get; } = [0, 0, 0, 0];
    public int Width { get; }
    public int Height { get; }
    public int Levels { get; }
    public const int TileSize = 256;
    private readonly ZipArchive _zip;
    private readonly object _gate = new();

    private MapPyramid(string zipPath, string mapName)
    {
        ZipPath = zipPath;
        MapName = mapName;
        _zip = ZipFile.OpenRead(zipPath);
        var info = _zip.GetEntry("pyramid.txt") ?? throw new FormatException("pyramid.txt missing");
        using (var r = new StreamReader(info.Open()))
        {
            string? line;
            while ((line = r.ReadLine()) is not null)
            {
                var i = line.IndexOf('=');
                if (i <= 0) continue;
                var nums = line[(i + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => int.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0).ToArray();
                switch (line[..i].Trim())
                {
                    case "bounds" when nums.Length == 4: Bounds = nums; break;
                    case "imageSize" when nums.Length == 2: Width = nums[0]; Height = nums[1]; break;
                }
            }
        }
        Levels = _zip.Entries.Select(e => e.FullName.Split('/')[0]).Where(d => int.TryParse(d, out _)).Distinct().Count();
        if (Width <= 0 || Height <= 0 || Bounds[2] <= Bounds[0] || Bounds[3] <= Bounds[1] || Levels == 0)
            throw new FormatException("bad pyramid.txt");
    }

    /// <summary>Pictures to try, in order: maps of Map= (mods first), then the game's Muldraugh.</summary>
    public static IEnumerable<(string Path, string Map)> Candidates(string? gameDir, IReadOnlyList<ModInfo> mods, string? mapList)
    {
        var names = (mapList ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        names.Add("Muldraugh, KY");
        foreach (var n in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (n.Contains("..")) continue;
            var path = Spawns.ResolveGameFile($"media/maps/{n}/spawnSelectImagePyramid.zip", gameDir, mods);
            if (path is not null && File.Exists(path)) yield return (path, n);
        }
    }

    public static MapPyramid? TryOpen(string path, string map)
    {
        try { return new MapPyramid(path, map); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or UnauthorizedAccessException) { return null; }
    }

    public byte[]? Tile(int level, int x, int y)
    {
        lock (_gate)
        {
            var e = _zip.GetEntry($"{level}/tile{x}x{y}.png");
            if (e is null) return null;
            using var s = e.Open();
            using var ms = new MemoryStream((int)e.Length);
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }

    public void Dispose() => _zip.Dispose();
}
