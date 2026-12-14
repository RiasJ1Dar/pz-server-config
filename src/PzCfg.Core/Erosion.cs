namespace PzCfg.Core;

/// <summary>
/// What the game's erosion does to vegetation when a map chunk is first loaded on a server: old tree tiles become grown
/// trees of a species chosen by the soil, bush tiles become bushes, groundcover becomes wild plants. On a server the choice
/// is not random but follows fixed tables indexed by the square's coordinates and noise from the erosion seeds, so the
/// picture can show the same trees and plants the players will see. The tables are read from the installed game's jar.
/// Shown in summer foliage, without blossom.
/// </summary>
public sealed class Erosion
{
    private readonly int[] _rands;
    private readonly int[][] _soilTable, _treeSoil, _bushSoil;
    private readonly Noise _main, _moisture, _minerals;

    /// <summary>Tree species in NatureTrees order: tile sheet and whether it keeps its leaves.</summary>
    private static readonly (string Sheet, bool Evergreen)[] Trees =
    [
        ("e_americanholly_1", true), ("e_canadianhemlock_1", true), ("e_virginiapine_1", true), ("e_riverbirch_1", false),
        ("e_cockspurhawthorn_1", false), ("e_dogwood_1", false), ("e_carolinasilverbell_1", false), ("e_yellowwood_1", false),
        ("e_easternredbud_1", false), ("e_redmaple_1", false), ("e_americanlinden_1", false),
    ];

    private const int Bushes = 16, Plants = 24;
    /// <summary>The summer index in the tree sprite sheets (the order the game lists seasons in).</summary>
    private const int Summer = 3;

    /// <summary>The erosion seeds: main noise (tree size), moisture and minerals (soil), each three layers.</summary>
    public sealed record Seeds(int[] Main, int[] Moisture, int[] Minerals)
    {
        public static readonly Seeds Default = new([16, 32, 64], [96, 128, 144], [196, 255, 0]);

        /// <summary>Seeds from a save's erosion.ini (seeds.seedMain_0 = 16 ...), defaults for the ones it lacks.</summary>
        public static Seeds Read(string? iniFile)
        {
            var s = new Seeds([.. Default.Main], [.. Default.Moisture], [.. Default.Minerals]);
            if (iniFile is null || !File.Exists(iniFile)) return s;
            foreach (var line in File.ReadLines(iniFile))
            {
                var eq = line.IndexOf('=');
                if (eq < 0 || !int.TryParse(line[(eq + 1)..].Trim(), out var v)) continue;
                var key = line[..eq].Trim();
                foreach (var (name, arr) in new[] { ("seeds.seedMain_", s.Main), ("seeds.seedMoisture_", s.Moisture), ("seeds.seedMinerals_", s.Minerals) })
                    if (key.StartsWith(name, StringComparison.Ordinal) && int.TryParse(key[name.Length..], out var i) && (uint)i < 3)
                        arr[i] = v;
            }
            return s;
        }
    }

    private Erosion(Dictionary<string, object> square, Dictionary<string, object> main, Dictionary<string, object> noise,
        Dictionary<string, object> trees, Dictionary<string, object> bushes, Seeds seeds)
    {
        _rands = (int[])square["rands"];
        _soilTable = Rows(main["soilTable"]);
        _treeSoil = Rows(trees["soilRef"]);
        _bushSoil = Rows(bushes["soilRef"]);
        var perm = (int[])noise["perm"];
        if (_rands.Length != 8100 || perm.Length != 256 || _soilTable.Length != 10) throw new InvalidDataException("unexpected erosion tables");
        _main = new Noise(perm, (seeds.Main[0], 0.5f, 3f), (seeds.Main[1], 2f, 5f), (seeds.Main[2], 5f, 8f));
        _moisture = new Noise(perm, (seeds.Moisture[0], 2f, 3f), (seeds.Moisture[1], 1.6f, 5f), (seeds.Moisture[2], 0.6f, 8f));
        _minerals = new Noise(perm, (seeds.Minerals[0], 2f, 3f), (seeds.Minerals[1], 1.6f, 5f), (seeds.Minerals[2], 0.6f, 8f));
    }

    private static int[][] Rows(object o) => ((object[])o).Select(r => (int[])r).ToArray();

    private static readonly Dictionary<string, Erosion?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The erosion of the installed game, or null when its jar or tables cannot be read.</summary>
    public static Erosion? ForGame(string? gameDir, string? erosionIni = null)
    {
        if (gameDir is null) return null;
        var jar = Path.Combine(gameDir, "projectzomboid.jar");
        if (!File.Exists(jar)) jar = Path.Combine(gameDir, "java", "projectzomboid.jar");
        if (!File.Exists(jar)) return null;
        var key = jar + "|" + File.GetLastWriteTimeUtc(jar).Ticks + "|" + erosionIni + "|" + (erosionIni is not null && File.Exists(erosionIni) ? File.GetLastWriteTimeUtc(erosionIni).Ticks : 0);
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var e)) return e;
            try
            {
                Dictionary<string, object> Cls(string name) => JavaClass.IntArrays(JavaClass.FromJar(jar, name) ?? throw new InvalidDataException(name));
                e = new Erosion(Cls("zombie.erosion.ErosionData$Square"), Cls("zombie.erosion.ErosionMain"), Cls("zombie.erosion.utils.Noise2D"),
                    Cls("zombie.erosion.categories.NatureTrees"), Cls("zombie.erosion.categories.NatureBush"), Seeds.Read(erosionIni));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or KeyNotFoundException or InvalidCastException or IndexOutOfRangeException)
            {
                e = null;
            }
            Cache[key] = e;
            return e;
        }
    }

    /// <summary>ErosionData.Square.rand on a server: a fixed 90x90 table by coordinates.</summary>
    public int Rand(int x, int y, int max)
    {
        x = Math.Abs(x);
        y = Math.Abs(y);
        var r = _rands[x % 90 + y % 90 * 90] / 100f;
        return Math.Min((int)(r * max), max - 1);
    }

    /// <summary>The soil of the chunk a square is in (ErosionMain.initChunk).</summary>
    public int Soil(int x, int y)
    {
        int wx = (int)Math.Floor(x / 8.0), wy = (int)Math.Floor(y / 8.0);
        float nx = wx / 5f, ny = wy / 5f;
        var moisture = _moisture.Layered(nx, ny);
        var minerals = _minerals.Layered(nx, ny);
        var moi = moisture < 1f ? (int)Math.Floor(moisture * 10f) : 9;
        var min = minerals < 1f ? (int)Math.Floor(minerals * 10f) : 9;
        return _soilTable[moi][min] - 1;
    }

    /// <summary>The square's main noise as a percentage (noiseMainInt).</summary>
    public int Size(int x, int y) => (int)Math.Floor(_main.Layered(x / 10f, y / 10f) * 100f);

    private int Pick(int[][] soilRef, int x, int y)
    {
        var soil = Soil(x, y);
        if (soil < 0 || soil >= soilRef.Length) soil = Rand(x, y, soilRef.Length);
        var row = soilRef[soil];
        return row[Rand(x, y, row.Length)] - 1;
    }

    /// <summary>
    /// The sprites a square shows after erosion has looked at it, bottom to top. tiles are the map's tile names, bottom
    /// (the floor) to top; exterior is false for squares inside a room.
    /// </summary>
    public IReadOnlyList<string> Apply(IReadOnlyList<string> tiles, int x, int y, bool exterior)
    {
        if (tiles.Count == 0) return tiles;
        var floor = tiles[0];
        List<string>? list = null;
        List<string> Edit() => list ??= [.. tiles];

        // CellLoader drops old tree tiles that do not stand on natural ground.
        if (!floor.StartsWith("blends_natural", StringComparison.Ordinal))
        {
            for (var i = tiles.Count - 1; i >= 1; i--)
                if (tiles[i].StartsWith("vegetation_trees", StringComparison.Ordinal)) Edit().RemoveAt(i);
            return list ?? tiles;
        }
        if (!exterior || !floor.StartsWith("blends_natural_01", StringComparison.Ordinal)) return tiles;

        // The categories of the natural region in order; the first that takes the square wins.
        return Trees_(tiles, x, y) ?? Bushes_(tiles, x, y) ?? Plants_(tiles, x, y) ?? tiles;
    }

    private static string Sheet(string sheet, string kind) => sheet.Replace("_1", kind + "_1");

    /// <summary>A tree as the game draws it: the trunk, and for trees that shed their leaves the summer crown on top.</summary>
    public static string[] TreeSprites(int species, int stage)
    {
        var (sheet, evergreen) = Trees[species];
        (string Base, string Crown) s = stage switch
        {
            4 => (Sheet(sheet, "JUMBO") + "_0", Sheet(sheet, "JUMBO") + "_" + Summer * 2),
            5 => (Sheet(sheet, "JUMBO") + "_1", Sheet(sheet, "JUMBO") + "_" + (Summer * 2 + 1)),
            6 => (Sheet(sheet, "JUMBOXL") + "_0", Sheet(sheet, "JUMBOXL") + "_" + Summer),
            7 => (Sheet(sheet, "JUMBOXXL") + "_0", Sheet(sheet, "JUMBOXXL") + "_" + Summer),
            _ => (sheet + "_" + stage, sheet + "_" + (Summer * 4 + stage)),
        };
        return evergreen ? [s.Base] : [s.Base, s.Crown];
    }

    private List<string>? Trees_(IReadOnlyList<string> tiles, int x, int y)
    {
        for (var i = tiles.Count - 1; i >= 1; i--)
        {
            var name = tiles[i];
            int species, stage;
            if (name.StartsWith("jumbo_tree_01", StringComparison.Ordinal) || name.StartsWith("vegetation_trees", StringComparison.Ordinal))
            {
                species = Pick(_treeSoil, x, y);
                stage = (name[0] == 'j' ? 5 : 3) + Size(x, y) / 51 - 1;
            }
            else if (!TreeTile(name, out species, out stage)) continue;
            if ((uint)species >= (uint)Trees.Length) return null;
            var list = tiles.ToList();
            list.RemoveAt(i);
            list.InsertRange(i, TreeSprites(species, Math.Clamp(stage, 0, 7)));
            return list;
        }
        return null;
    }

    /// <summary>A tree tile the map already names by species (e_redmaple_1_3, e_redmapleJUMBO_1_1 ...).</summary>
    private static bool TreeTile(string name, out int species, out int stage)
    {
        species = stage = 0;
        if (!name.StartsWith("e_", StringComparison.Ordinal)) return false;
        for (var t = 0; t < Trees.Length; t++)
        {
            var sheet = Trees[t].Sheet;
            if (name.StartsWith(sheet, StringComparison.Ordinal)) { species = t; stage = 3; return true; }
            if (name.StartsWith(Sheet(sheet, "JUMBO"), StringComparison.Ordinal))
            {
                species = t;
                stage = int.TryParse(name[(name.LastIndexOf('_') + 1)..], out var idx) && idx % 2 == 1 ? 5 : 4;
                return true;
            }
            if (name.StartsWith(Sheet(sheet, "JUMBOXL"), StringComparison.Ordinal)) { species = t; stage = 6; return true; }
            if (name.StartsWith(Sheet(sheet, "JUMBOXXL"), StringComparison.Ordinal)) { species = t; stage = 7; return true; }
        }
        return false;
    }

    /// <summary>A bush in summer: the trunk and the leaves.</summary>
    public static string[] BushSprites(int bush, int stage)
    {
        var trunk = bush % 8 + stage * 8;
        var leaves = 64 + bush + stage * 32;
        return ["f_bushes_1_" + trunk, "f_bushes_1_" + leaves];
    }

    private List<string>? Bushes_(IReadOnlyList<string> tiles, int x, int y)
    {
        List<string>? list = null;
        for (var i = tiles.Count - 1; i >= 1; i--)
        {
            var name = tiles[i];
            int bush, stage;
            if (name.StartsWith("vegetation_foliage", StringComparison.Ordinal))
            {
                bush = Pick(_bushSoil, x, y);
                stage = Size(x, y) / 60;
            }
            else if (name.StartsWith("f_bushes_1_", StringComparison.Ordinal) && int.TryParse(name["f_bushes_1_".Length..], out var id))
            {
                bush = id % 16;
                stage = 1;
            }
            else continue;
            list ??= tiles.ToList();
            list.RemoveAt(i);
            if ((uint)bush < Bushes) list.AddRange(BushSprites(bush, Math.Clamp(stage, 0, 1)));
        }
        return list;
    }

    /// <summary>A wild plant's summer sprite.</summary>
    public static string PlantSprite(int plant) => "d_plants_1_" + ((plant < 8 ? 16 : plant < 16 ? 24 : 32) + plant);

    private List<string>? Plants_(IReadOnlyList<string> tiles, int x, int y)
    {
        for (var i = tiles.Count - 1; i >= 1; i--)
        {
            var name = tiles[i];
            int plant;
            if (name.StartsWith("d_plants_1_", StringComparison.Ordinal) && int.TryParse(name["d_plants_1_".Length..], out var id))
            {
                var list0 = tiles.ToList();
                list0.RemoveAt(i);
                list0.Add(PlantSprite(id < 32 ? id % 8 : id < 48 ? id % 8 + 8 : id % 8 + 16));
                return list0;
            }
            const string g = "vegetation_groundcover_01_";
            if (!name.StartsWith(g, StringComparison.Ordinal) || !int.TryParse(name[g.Length..], out var n) || n is < 16 or > 23) continue;
            plant = n <= 17 ? 21 : Rand(x, y, Plants);
            var list = tiles.ToList();
            list.RemoveAt(i);
            for (var j = i - 1; j >= 1; j--)
                if (list[j].StartsWith(g, StringComparison.Ordinal)) list.RemoveAt(j);
            list.Add(PlantSprite(plant));
            return list;
        }
        return null;
    }

    /// <summary>Noise2D: layered value noise over the permutation table.</summary>
    private sealed class Noise
    {
        private readonly int[] _perm;
        private readonly (float Freq, float Amp, int[] P)[] _layers;

        public Noise(int[] perm, params (int Seed, float Freq, float Amp)[] layers)
        {
            _perm = perm;
            _layers = layers.Select(l =>
            {
                var seed = (int)Math.Floor(l.Seed - Math.Floor(l.Seed / 256f) * 256.0);
                var p = new int[512];
                for (var i = 0; i < 256; i++)
                {
                    var ii = (int)Math.Floor(seed + i - Math.Floor((seed + i) / 256f) * 256.0);
                    p[ii] = perm[i];
                    p[256 + ii] = p[ii];
                }
                return (l.Freq, l.Amp, p);
            }).ToArray();
        }

        private static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);
        private static float Lerp(float t, float a, float b) => a + t * (b - a);

        private float Value(float ox, float oy, int[] p)
        {
            var x = (int)Math.Floor(ox - Math.Floor(ox / 255f) * 255.0);
            var y = (int)Math.Floor(oy - Math.Floor(oy / 255f) * 255.0);
            var fx = Fade(ox - (float)Math.Floor(ox));
            var fy = Fade(oy - (float)Math.Floor(oy));
            int aa = p[x] + y, ab = p[x] + y + 1, ba = p[x + 1] + y, bb = p[x + 1] + y + 1;
            return Lerp(fy, Lerp(fx, _perm[p[aa]], _perm[p[ba]]), Lerp(fx, _perm[p[ab]], _perm[p[bb]]));
        }

        public float Layered(float x, float y)
        {
            float sum = 0f, max = 0f;
            foreach (var (freq, amp, p) in _layers)
            {
                max += amp;
                sum += Value(x * freq, y * freq, p) * amp;
            }
            return sum / max / 255f;
        }
    }
}
