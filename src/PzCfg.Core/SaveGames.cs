using System.Buffers.Binary;
using System.Globalization;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>
/// A world's sandbox options in a save: &lt;save&gt;\map_sand.bin, written by the game's SandboxOptions.save(ByteBuffer):
/// "SAND", int world version, int file version, int count, then count × (name, value) and the preset name. Ints are
/// big-endian; a string is a big-endian short byte count and UTF-8. Values are the options' text form ("true", "3",
/// "1.0", text). The game reads them back by name, so names this app does not know are kept as they are.
/// </summary>
public sealed class SandboxBin
{
    private static readonly byte[] Magic = "SAND"u8.ToArray();

    public int WorldVersion { get; private set; }
    public int Version { get; private set; }
    public string Preset { get; set; } = "";
    private readonly List<(string Name, string Value)> _items = [];

    public IReadOnlyList<(string Name, string Value)> Items => _items;

    public string? Get(string name)
    {
        foreach (var (n, v) in _items) if (n == name) return v;
        return null;
    }

    /// <summary>Sets an option; one the file does not have yet goes at the end (the game reads options by name).</summary>
    public void Set(string name, string value)
    {
        var i = _items.FindIndex(x => x.Name == name);
        if (i >= 0) _items[i] = (name, value);
        else _items.Add((name, value));
    }

    public static SandboxBin Parse(byte[] data)
    {
        var r = new Reader(data);
        if (data.Length < 16 || !data.AsSpan(0, 4).SequenceEqual(Magic)) throw new FormatException("save.sandBad");
        r.Pos = 4;
        var bin = new SandboxBin { WorldVersion = r.Int(), Version = r.Int() };
        var count = r.Int();
        if (count is < 0 or > 100000) throw new FormatException("save.sandBad");
        for (var i = 0; i < count; i++) bin._items.Add((r.Str(), r.Str()));
        bin.Preset = r.Pos < data.Length ? r.Str() : "";
        return bin;
    }

    public static SandboxBin Load(string path) => Parse(File.ReadAllBytes(path));

    public byte[] ToBytes()
    {
        using var ms = new MemoryStream();
        Span<byte> four = stackalloc byte[4];
        ms.Write(Magic);
        foreach (var n in new[] { WorldVersion, Version, _items.Count })
        {
            BinaryPrimitives.WriteInt32BigEndian(four, n);
            ms.Write(four);
        }
        foreach (var (n, v) in _items) { WriteStr(ms, n); WriteStr(ms, v); }
        WriteStr(ms, Preset);
        return ms.ToArray();
    }

    private static void WriteStr(Stream s, string str)
    {
        var bytes = Encoding.UTF8.GetBytes(str);
        if (bytes.Length > short.MaxValue) throw new FormatException("save.sandLong");
        Span<byte> two = stackalloc byte[2];
        BinaryPrimitives.WriteInt16BigEndian(two, (short)bytes.Length);
        s.Write(two);
        s.Write(bytes);
    }

    private sealed class Reader(byte[] data)
    {
        public int Pos;

        public int Int()
        {
            if (Pos + 4 > data.Length) throw new FormatException("save.sandBad");
            var v = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(Pos, 4));
            Pos += 4;
            return v;
        }

        public string Str()
        {
            if (Pos + 2 > data.Length) throw new FormatException("save.sandBad");
            int n = BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(Pos, 2));
            Pos += 2;
            if (n <= 0) return "";
            if (Pos + n > data.Length) throw new FormatException("save.sandBad");
            var s = Encoding.UTF8.GetString(data, Pos, n);
            Pos += n;
            return s;
        }
    }
}

/// <summary>A single-player save: &lt;profile&gt;\Saves\&lt;game mode&gt;\&lt;name&gt;\ with map_sand.bin.</summary>
public sealed record SaveGame(string Id, string Mode, string Name, string Dir, DateTime LastPlayed, IReadOnlyList<string> Mods, IReadOnlyList<string> Maps)
{
    public string SandPath => Path.Combine(Dir, SaveGames.SandFile);
    public string ModsPath => Path.Combine(Dir, "mods.txt");
}

/// <summary>Finding single-player saves and telling whether the game has one of them open.</summary>
public static class SaveGames
{
    /// <summary>A save stands where a server name goes: "save:&lt;mode&gt;/&lt;name&gt;".</summary>
    public const string Prefix = "save:";
    public const string SandFile = "map_sand.bin";

    // Saves\Multiplayer holds what a client keeps of servers it joined (and a hosted game's world): their options come from the server.
    private static readonly string[] NotSinglePlayer = ["Multiplayer"];

    public static bool IsId(string? id) => id is not null && id.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Id(string mode, string name) => Prefix + mode + "/" + name;

    private static bool GoodPart(string s) =>
        s.Length is > 0 and <= 200 && s.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && s != "." && s != "..";

    /// <summary>The save behind an id, or null when the id is bad or the save has no map_sand.bin.</summary>
    public static SaveGame? Open(string profileDir, string id)
    {
        if (!IsId(id)) return null;
        var parts = id[Prefix.Length..].Split('/', 2);
        if (parts.Length != 2 || !GoodPart(parts[0]) || !GoodPart(parts[1]) || NotSinglePlayer.Contains(parts[0], StringComparer.OrdinalIgnoreCase)) return null;
        var dir = Path.Combine(profileDir, "Saves", parts[0], parts[1]);
        return File.Exists(Path.Combine(dir, SandFile)) ? Read(parts[0], parts[1], dir) : null;
    }

    private static SaveGame Read(string mode, string name, string dir)
    {
        var (mods, maps) = ReadMods(Path.Combine(dir, "mods.txt"));
        // The game shows a save's last play time from its files; map_t.bin is written on every save.
        var stamp = new[] { "map_t.bin", SandFile, "map_ver.bin" }.Select(f => Path.Combine(dir, f)).Where(File.Exists)
            .Select(File.GetLastWriteTime).DefaultIfEmpty(Directory.GetLastWriteTime(dir)).Max();
        return new SaveGame(Id(mode, name), mode, name, dir, stamp, mods, maps);
    }

    /// <summary>The single-player saves of a profile, the most recently played first.</summary>
    public static List<SaveGame> List(string profileDir)
    {
        var root = Path.Combine(profileDir, "Saves");
        var list = new List<SaveGame>();
        if (!Directory.Exists(root)) return list;
        try
        {
            foreach (var modeDir in Directory.EnumerateDirectories(root))
            {
                var mode = Path.GetFileName(modeDir);
                if (NotSinglePlayer.Contains(mode, StringComparer.OrdinalIgnoreCase)) continue;
                foreach (var dir in Directory.EnumerateDirectories(modeDir))
                    if (File.Exists(Path.Combine(dir, SandFile))) list.Add(Read(mode, Path.GetFileName(dir), dir));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list.OrderByDescending(s => s.LastPlayed).ToList();
    }

    private static readonly Regex ModLine = new(@"^\s*(mod|map)\s*=\s*(.*?)\s*,?\s*$", RegexOptions.IgnoreCase);

    /// <summary>The save's mods.txt (ActiveModsFile): "mods { mod = \id, }" and "maps { map = name, }".</summary>
    public static (List<string> Mods, List<string> Maps) ReadMods(string path)
    {
        List<string> mods = [], maps = [];
        if (!File.Exists(path)) return (mods, maps);
        foreach (var line in File.ReadLines(path))
        {
            var m = ModLine.Match(line);
            if (!m.Success) continue;
            var v = m.Groups[2].Value.Trim();
            if (v.Length == 0) continue;
            if (m.Groups[1].Value.Equals("mod", StringComparison.OrdinalIgnoreCase)) mods.Add(v.Replace("\\", ""));
            else maps.Add(v);
        }
        return (mods, maps);
    }

    /// <summary>
    /// Process ids of the game using this profile folder: ProjectZomboid64/32.exe (Steam), or java started on the game's
    /// main class (zombie.gameStates.MainScreenState, as test tools do). While it runs it rewrites map_sand.bin on every save.
    /// </summary>
    public static IReadOnlyList<int> GameRunning(string profileDir)
    {
        var found = new List<int>();
        try
        {
            using var q = new ManagementObjectSearcher("SELECT ProcessId, Name, CommandLine FROM Win32_Process WHERE Name = 'ProjectZomboid64.exe' OR Name = 'ProjectZomboid32.exe' OR Name = 'java.exe' OR Name = 'javaw.exe'");
            foreach (var o in q.Get().Cast<ManagementObject>())
            {
                using (o)
                {
                    var cmd = o["CommandLine"] as string ?? "";
                    var java = (o["Name"] as string ?? "").StartsWith("java", StringComparison.OrdinalIgnoreCase);
                    if (java && !cmd.Contains("zombie.gameStates.MainScreenState", StringComparison.Ordinal)) continue;
                    if (UsesProfile(cmd, profileDir)) found.Add(Convert.ToInt32(o["ProcessId"], CultureInfo.InvariantCulture));
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        return found;
    }

    /// <summary>Whether a game command line uses this profile (-cachedir=…, or the default profile without it).</summary>
    public static bool UsesProfile(string cmd, string profileDir)
    {
        var cache = ServerProcess.Split(cmd).FirstOrDefault(a => a.StartsWith("-cachedir=", StringComparison.Ordinal))?["-cachedir=".Length..];
        var target = cache ?? GameLocator.DefaultProfileDir;
        static string N(string p) => Path.GetFullPath(p.Trim('"')).TrimEnd('\\', '/');
        try
        {
            return string.Equals(N(target), N(profileDir), StringComparison.OrdinalIgnoreCase)
                || string.Equals(N(DedicatedServer.RealPath(target)), N(DedicatedServer.RealPath(profileDir)), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}
