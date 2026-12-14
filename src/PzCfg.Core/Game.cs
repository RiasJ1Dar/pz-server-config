using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PzCfg.Core;

/// <summary>Finds the game, its Steam libraries and the player's profile folder.</summary>
public static class GameLocator
{
    public const string ClientFolder = "ProjectZomboid";
    public const string DedicatedFolder = "Project Zomboid Dedicated Server";

    /// <summary>%USERPROFILE%\Zomboid, where the game keeps Server\, db\, mods\ and saves.</summary>
    public static string DefaultProfileDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Zomboid");

    public static IReadOnlyList<string> SteamLibraries()
    {
        var libs = new List<string>();
        string? steam = null;
        try
        {
            steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        }
        catch (Exception)
        {
            // No registry access: fall back to the usual folder.
        }
        steam ??= @"C:\Program Files (x86)\Steam";
        steam = Path.GetFullPath(steam.Replace('/', '\\'));
        libs.Add(steam);
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
        {
            foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
            {
                var p = Path.GetFullPath(m.Groups[1].Value.Replace(@"\\", @"\"));
                if (!libs.Contains(p, StringComparer.OrdinalIgnoreCase)) libs.Add(p);
            }
        }
        return libs.Where(Directory.Exists).ToList();
    }

    /// <summary>The game client folder (with projectzomboid.jar), or null.</summary>
    public static string? FindGameDir()
    {
        foreach (var lib in SteamLibraries())
        {
            var dir = Path.Combine(lib, "steamapps", "common", ClientFolder);
            if (File.Exists(Path.Combine(dir, "projectzomboid.jar"))) return dir;
        }
        foreach (var lib in SteamLibraries())
        {
            var dir = Path.Combine(lib, "steamapps", "common", DedicatedFolder);
            if (File.Exists(Path.Combine(dir, "java", "projectzomboid.jar")) || Directory.Exists(Path.Combine(dir, "media"))) return dir;
        }
        return null;
    }

    /// <summary>Workshop download folders for the game (app 108600).</summary>
    public static IEnumerable<string> WorkshopContentDirs() => SteamLibraries()
        .Select(l => Path.Combine(l, "steamapps", "workshop", "content", "108600"))
        .Where(Directory.Exists);
}

/// <summary>A mod as the game sees it: its id and the folders it loads (common + one version folder).</summary>
public sealed record ModInfo(string Id, string Name, string Root, IReadOnlyList<string> ContentDirs, string? WorkshopId);

public static class ModLocator
{
    /// <summary>Lists mods from Workshop downloads and from the profile's mods\ and Workshop\ folders.</summary>
    public static IReadOnlyList<ModInfo> FindAll(string profileDir, Version gameVersion)
    {
        var res = new List<ModInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Scan(string modsDir, string? workshopId)
        {
            if (!Directory.Exists(modsDir)) return;
            foreach (var dir in Directory.EnumerateDirectories(modsDir))
            {
                var m = Read(dir, gameVersion, workshopId);
                if (m is not null && seen.Add(m.Id + "|" + m.Root)) res.Add(m);
            }
        }
        Scan(Path.Combine(profileDir, "mods"), null);
        var ws = Path.Combine(profileDir, "Workshop");
        if (Directory.Exists(ws))
            foreach (var item in Directory.EnumerateDirectories(ws))
                Scan(Path.Combine(item, "Contents", "mods"), null);
        foreach (var content in GameLocator.WorkshopContentDirs())
            foreach (var item in Directory.EnumerateDirectories(content))
                Scan(Path.Combine(item, "mods"), Path.GetFileName(item));
        return res;
    }

    /// <summary>Reads one mod folder the way B42 does: common\ plus the newest version folder not newer than the game.</summary>
    public static ModInfo? Read(string dir, Version gameVersion, string? workshopId)
    {
        var versionDirs = Directory.EnumerateDirectories(dir)
            .Select(d => (d, v: Version.TryParse(Normalize(Path.GetFileName(d)), out var v) ? v : null))
            .Where(x => x.v is not null && x.v <= gameVersion)
            .OrderByDescending(x => x.v)
            .Select(x => x.d)
            .ToList();
        var common = Path.Combine(dir, "common");
        var content = new List<string>();
        string? infoFile = null;
        if (versionDirs.Count > 0 || Directory.Exists(common))
        {
            if (Directory.Exists(common)) content.Add(common);
            if (versionDirs.Count > 0) content.Add(versionDirs[0]);
            infoFile = content.Select(c => Path.Combine(c, "mod.info")).LastOrDefault(File.Exists);
        }
        else if (File.Exists(Path.Combine(dir, "mod.info")))
        {
            // Old (B41) layout: everything in the mod folder itself. B42 does not load it, but its texts still help.
            content.Add(dir);
            infoFile = Path.Combine(dir, "mod.info");
        }
        if (infoFile is null) return null;
        string? id = null, name = null;
        foreach (var line in File.ReadLines(infoFile))
        {
            var i = line.IndexOf('=');
            if (i <= 0) continue;
            var k = line[..i].Trim().ToLowerInvariant();
            var v = line[(i + 1)..].Trim();
            if (k == "id" && id is null) id = v;
            else if (k == "name" && name is null) name = v;
        }
        if (string.IsNullOrEmpty(id)) return null;
        return new ModInfo(id, name ?? id, dir, content, workshopId);
    }

    private static string Normalize(string s) => s.Contains('.') ? s : s + ".0";
}

/// <summary>The game's texts (Translate\&lt;LANG&gt;\*.json), plus those of enabled mods.</summary>
public sealed class Translations
{
    private readonly Dictionary<string, Dictionary<string, string>> _byLang = new(StringComparer.OrdinalIgnoreCase);

    public static readonly Translations Empty = new();

    public bool HasGame { get; private set; }

    /// <summary>Loads EN and <paramref name="langs"/> from the game folder and then from <paramref name="mods"/>, in load order.</summary>
    public static Translations Load(string? gameDir, IEnumerable<ModInfo> mods, params string[] langs)
    {
        var t = new Translations();
        var all = langs.Append("EN").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (gameDir is not null)
        {
            var media = Path.Combine(gameDir, "media");
            foreach (var l in all) t.AddDir(Path.Combine(media, "lua", "shared", "Translate", l), l);
            t.HasGame = t._byLang.Count > 0;
        }
        foreach (var mod in mods)
            foreach (var dir in mod.ContentDirs)
                foreach (var l in all)
                    t.AddDir(Path.Combine(dir, "media", "lua", "shared", "Translate", l), l);
        return t;
    }

    private void AddDir(string dir, string lang)
    {
        if (!Directory.Exists(dir)) return;
        if (!_byLang.TryGetValue(lang, out var d)) _byLang[lang] = d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateFiles(dir))
        {
            try
            {
                if (f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(f), new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true,
                    });
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                    foreach (var p in doc.RootElement.EnumerateObject())
                        if (p.Value.ValueKind == JsonValueKind.String) d[p.Name] = p.Value.GetString()!;
                }
                else if (f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    // Old format: UI_EN = { Key = "text", ... }
                    foreach (Match m in OldLine.Matches(File.ReadAllText(f)))
                        d[m.Groups[1].Value] = m.Groups[2].Value.Replace("\\\"", "\"");
                }
            }
            catch (Exception)
            {
                // A broken file in a mod must not stop the program; the game would skip it too.
            }
        }
    }

    private static readonly Regex OldLine = new("^\\s*([A-Za-z0-9_.\\-]+)\\s*=\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Multiline);

    /// <summary>Text for <paramref name="key"/> in <paramref name="lang"/>, falling back to EN; cleaned of the game's markup.</summary>
    public string? Get(string key, string lang)
    {
        if (_byLang.TryGetValue(lang, out var d) && d.TryGetValue(key, out var v) && v.Length > 0) return Clean(v);
        if (_byLang.TryGetValue("EN", out var en) && en.TryGetValue(key, out var e) && e.Length > 0) return Clean(e);
        return null;
    }

    /// <summary>Like <see cref="Get"/> but without the EN fallback.</summary>
    public string? GetExact(string key, string lang) =>
        _byLang.TryGetValue(lang, out var d) && d.TryGetValue(key, out var v) && v.Length > 0 ? Clean(v) : null;

    private static readonly Regex Tags = new("<(RGB|SIZE|H1|H2|TEXT|CENTRE|CENTER|LEFT|RIGHT|PUSHRGB|POPRGB|IMAGE|IMAGECENTRE|INDENT|SPACE)(:[^>]*)?>", RegexOptions.IgnoreCase);

    public static string Clean(string s)
    {
        s = s.Replace("\\n", "\n").Replace("\\\"", "\"");
        s = Regex.Replace(s, @"\s*<(LINE|BR)>\s*", "\n", RegexOptions.IgnoreCase);
        s = Tags.Replace(s, "");
        return s.Trim();
    }
}
