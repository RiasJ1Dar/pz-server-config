using System.Text;

namespace PzCfg.Core;

/// <summary>A page of a texture pack: its PNG lies at Offset..Offset+Length of the pack file.</summary>
public sealed record PackPage(string File, long Offset, int Length, string Name);

/// <summary>A sprite: where it is on its page, and where that trimmed part sits in the full frame.</summary>
public sealed record PackSprite(PackPage Page, int X, int Y, int W, int H, int OffX, int OffY, int FrameW, int FrameH);

/// <summary>
/// Sprites of the game's 2x tile packs and of the server mods' packs (mod.info pack=), indexed without decoding:
/// PZPK v1 = "PZPK", 1, page count; per page: name, sprite count, mask, sprites (name, x, y, w, h, offX, offY, frameW, frameH), PNG.
/// A later pack replaces a sprite of the same name, as GameWindow's texture lookup does.
/// </summary>
public sealed class TexturePacks
{
    /// <summary>The game's tile packs in its load order (GameWindow.initShared).</summary>
    public static readonly string[] GamePacks =
        ["Tiles2x", "Overlays2x", "JumboTrees2x", "JumboTreesBigs2x", "Tiles2x.floor", "B42ChunkCaching2x", "B42ChunkCaching2x.floor"];

    private static readonly Dictionary<string, (DateTime Time, List<(string Name, PackSprite Sprite)> Sprites)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PackSprite> _sprites = new(StringComparer.Ordinal);
    public IReadOnlyList<string> Files { get; }

    public TexturePacks(IEnumerable<string> files)
    {
        var used = new List<string>();
        foreach (var f in files)
        {
            if (!File.Exists(f)) continue;
            List<(string, PackSprite)> list;
            try { list = Index(f); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { continue; }
            foreach (var (name, s) in list) _sprites[name] = s;
            used.Add(f);
        }
        Files = used;
    }

    public int SpriteCount => _sprites.Count;
    public PackSprite? Sprite(string name) => _sprites.GetValueOrDefault(name);

    /// <summary>Pack files for a server: the game's, then each enabled mod's pack= in mod order.</summary>
    public static List<string> FilesFor(string? gameDir, IReadOnlyList<ModInfo> mods)
    {
        var files = new List<string>();
        if (gameDir is not null)
            files.AddRange(GamePacks.Select(p => Path.Combine(gameDir, "media", "texturepacks", p + ".pack")));
        foreach (var mod in mods)
            foreach (var pack in ModPacks(mod))
            {
                if (pack.Contains("..") || pack.IndexOfAny(['/', '\\', ':']) >= 0) continue;
                for (var j = mod.ContentDirs.Count - 1; j >= 0; j--)
                {
                    var f = Path.Combine(mod.ContentDirs[j], "media", "texturepacks", pack + ".pack");
                    if (File.Exists(f)) { files.Add(f); break; }
                }
            }
        return files;
    }

    /// <summary>The pack= lines of a mod's mod.info (the version folder's first).</summary>
    public static List<string> ModPacks(ModInfo mod)
    {
        for (var j = mod.ContentDirs.Count - 1; j >= 0; j--)
        {
            var info = Path.Combine(mod.ContentDirs[j], "mod.info");
            if (!File.Exists(info)) continue;
            try
            {
                return File.ReadAllLines(info)
                    .Where(l => l.Contains("pack=", StringComparison.Ordinal) && !l.TrimStart().StartsWith("tiledef", StringComparison.Ordinal))
                    .Select(l => l.Replace("pack=", "").Trim().Split(',')[0].Trim())
                    .Where(p => p.Length > 0).ToList();
            }
            catch (IOException) { return []; }
        }
        return [];
    }

    private static List<(string, PackSprite)> Index(string file)
    {
        var time = File.GetLastWriteTimeUtc(file);
        lock (Cache)
            if (Cache.TryGetValue(file, out var c) && c.Time == time) return c.Sprites;
        var list = new List<(string, PackSprite)>();
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
        using (var r = new BinaryReader(fs, Encoding.UTF8))
        {
            if (!r.ReadBytes(4).AsSpan().SequenceEqual("PZPK"u8)) throw new InvalidDataException("not a PZPK pack");
            if (r.ReadInt32() != 1) throw new InvalidDataException("PZPK version");
            var pages = Count(r.ReadInt32());
            for (var p = 0; p < pages; p++)
            {
                var pageName = Str(r);
                var n = Count(r.ReadInt32());
                r.ReadInt32(); // mask
                var entries = new (string Name, int[] M)[n];
                for (var i = 0; i < n; i++)
                {
                    var name = Str(r);
                    var m = new int[8];
                    for (var k = 0; k < 8; k++) m[k] = r.ReadInt32();
                    entries[i] = (name, m);
                }
                var len = Count(r.ReadInt32());
                var page = new PackPage(file, fs.Position, len, pageName);
                fs.Seek(len, SeekOrigin.Current);
                foreach (var (name, m) in entries)
                    list.Add((name, new PackSprite(page, m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7])));
            }
        }
        lock (Cache) Cache[file] = (time, list);
        return list;
    }

    private static int Count(int n) => n < 0 || n > 1 << 28 ? throw new InvalidDataException($"bad count {n}") : n;

    private static string Str(BinaryReader r)
    {
        var n = r.ReadInt32();
        if (n < 0 || n > 4096) throw new InvalidDataException("bad string");
        return Encoding.UTF8.GetString(r.ReadBytes(n));
    }

    /// <summary>The PNG bytes of a page.</summary>
    public static byte[] PageBytes(PackPage page)
    {
        using var fs = new FileStream(page.File, FileMode.Open, FileAccess.Read, FileShare.Read);
        fs.Seek(page.Offset, SeekOrigin.Begin);
        var buf = new byte[page.Length];
        fs.ReadExactly(buf);
        return buf;
    }
}
