using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>
/// Making, copying, renaming and deleting servers of a profile, the way the game's own server settings screen does
/// (ServerSettings: resetToDefault, duplicateFiles, rename, deleteFiles), plus what the game leaves behind: the world
/// (Saves\Multiplayer\&lt;name&gt;) and the players' database (db\&lt;name&gt;.db) go with a copy, a rename or a delete when asked.
/// Nothing is deleted for good: a delete moves everything to &lt;profile&gt;\pzcfg-backups\_deleted.
/// Errors are InvalidOperationException with a code: server.nameBad, server.nameReserved, server.exists, server.missing, server.busy.
/// </summary>
public static class ServerManage
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    // The game's FileName.sanitize: these characters become "_", trailing dots and spaces are cut.
    private static readonly Regex Invalid = new(@"[\\/:*?""<>|\x00-\x1F]", RegexOptions.CultureInvariant);

    // The game's own server list (ServerSettingsManager.readAllSettings) skips names with these.
    private static readonly char[] HiddenByGame = ['.', ';', ':', '"'];
    private const int LongestSuffix = 17; // "_spawnregions.lua"

    /// <summary>
    /// Why a name cannot be a server name (an error code), or null when it can. Besides what Windows forbids, the
    /// game lists only names without . ; : " and "_zombies" (ServerSettingsManager.isValidName), whose files fit in 260 characters.
    /// </summary>
    public static string? NameError(string? name, string? profile = null)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || Invalid.IsMatch(name) || name.Trim() != name || name.EndsWith('.'))
            return "server.nameBad";
        if (Reserved.Contains(name.Split('.', 2)[0])) return "server.nameReserved";
        if (!ShownByGame(name)) return "server.nameHidden";
        if (profile is not null && Path.GetFullPath(ServerDir(profile)).Length + 1 + name.Length + LongestSuffix >= 260) return "server.nameLong";
        return null;
    }

    /// <summary>Whether the game's Host screen lists a server of this name (ServerSettingsManager.isValidName).</summary>
    public static bool ShownByGame(string name) =>
        name.IndexOfAny(HiddenByGame) < 0 && !name.Contains("_zombies", StringComparison.Ordinal) && !name.Contains('/') && !name.Contains('\\');

    public static string ServerDir(string profile) => Path.Combine(profile, "Server");

    /// <summary>The settings files of a server (ServerSettings.deleteFiles), whether they exist or not.</summary>
    public static string[] SettingsFiles(string profile, string name) =>
    [
        Path.Combine(ServerDir(profile), name + ".ini"),
        Path.Combine(ServerDir(profile), name + "_SandboxVars.lua"),
        Path.Combine(ServerDir(profile), name + "_spawnregions.lua"),
        Path.Combine(ServerDir(profile), name + "_spawnpoints.lua"),
        Path.Combine(ServerDir(profile), name + "_zombies.ini"),
    ];

    public static string WorldDir(string profile, string name) => Path.Combine(profile, "Saves", "Multiplayer", name);

    /// <summary>The players' database and the files SQLite keeps next to it.</summary>
    public static IEnumerable<string> DbFiles(string profile, string name)
    {
        var dir = Path.Combine(profile, "db");
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, name + ".db*")
            .Where(f => Path.GetFileName(f) is var n && (n.Equals(name + ".db", StringComparison.OrdinalIgnoreCase) || n.StartsWith(name + ".db-", StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>Whether anything of a server with this name is in the profile (settings, world or players).</summary>
    public static bool Exists(string profile, string name) =>
        SettingsFiles(profile, name).Any(File.Exists) || Directory.Exists(WorldDir(profile, name)) || DbFiles(profile, name).Any();

    private static void CheckNew(string profile, string name)
    {
        if (NameError(name, profile) is { } e) throw new InvalidOperationException(e);
        if (Exists(profile, name)) throw new InvalidOperationException("server.exists");
    }

    private static void CheckOld(string profile, string name)
    {
        if (!File.Exists(SettingsFiles(profile, name)[0])) throw new InvalidOperationException("server.missing");
    }

    private static void CheckStopped(string profile, string name)
    {
        if (ServerProcess.Find(profile, name).Count > 0) throw new InvalidOperationException("server.busy");
    }

    private static readonly UTF8Encoding Utf8 = new(false);
    private const string NL = "\r\n";

    /// <summary>
    /// A new server with the game's defaults (ServerSettings.resetToDefault): every option of the schema at its default,
    /// and the spawn regions of the game's maps that have spawn points. Options the game makes up itself get values made
    /// the same way (<see cref="Generated"/>).
    /// </summary>
    public static void Create(string profile, string name, Schema schema, string? gameDir)
    {
        CheckNew(profile, name);
        var files = SettingsFiles(profile, name);
        Directory.CreateDirectory(ServerDir(profile));
        var written = new List<string>();
        try
        {
            Write(files[0], IniText(schema), written);
            Write(files[1], SandboxText(schema), written);
            Write(files[2], Spawns.WriteRegions(DefaultRegions(gameDir)), written);
        }
        catch
        {
            foreach (var f in written) File.Delete(f);
            throw;
        }
    }

    private static void Write(string path, string text, List<string> written)
    {
        File.WriteAllText(path, text, Utf8);
        written.Add(path);
    }

    /// <summary>The .ini of a new server: Key=Value with an empty line between, the way the game writes it (without the comments it adds itself).</summary>
    public static string IniText(Schema schema)
    {
        var sb = new StringBuilder();
        foreach (var o in schema.Server)
        {
            var v = o.Generated ? Generated(o.Key) : o.Default;
            if (v is null) continue;
            sb.Append(o.Key).Append('=').Append(v).Append(NL).Append(NL);
        }
        return sb.ToString();
    }

    /// <summary>
    /// A value the game makes up for a new server (ServerOptions): ResetID Rand.Next(1000000000), ServerPlayerID
    /// Rand.Next(Integer.MAX_VALUE), Seed 16 letters A-Z a-z (WorldGenUtils.generateSeed). Null for anything else.
    /// </summary>
    public static string? Generated(string key) => key switch
    {
        "ResetID" => Random.Shared.Next(1_000_000_000).ToString(CultureInfo.InvariantCulture),
        "ServerPlayerID" => Random.Shared.Next(int.MaxValue).ToString(CultureInfo.InvariantCulture),
        "Seed" => new string(Enumerable.Range(0, 16).Select(_ => Random.Shared.Next(52) is var r && r < 26 ? (char)('A' + r) : (char)('a' + r - 26)).ToArray()),
        _ => null,
    };

    /// <summary>The SandboxVars.lua of a new server: VERSION, then every option; "A.B" options go into table A.</summary>
    public static string SandboxText(Schema schema)
    {
        var top = new List<OptionDef>();
        var tables = new List<(string Name, List<OptionDef> Options)>();
        foreach (var o in schema.Sandbox)
        {
            if (o.Generated || o.Default is null) continue;
            var dot = o.Key.IndexOf('.');
            if (dot < 0) { top.Add(o); continue; }
            var t = o.Key[..dot];
            var i = tables.FindIndex(x => x.Name == t);
            if (i < 0) tables.Add((t, [o]));
            else tables[i].Options.Add(o);
        }
        var sb = new StringBuilder("SandboxVars = {").Append(NL);
        sb.Append("    VERSION = ").Append(schema.SandboxFileVersion.ToString(CultureInfo.InvariantCulture)).Append(',').Append(NL);
        foreach (var o in top) sb.Append("    ").Append(o.Key).Append(" = ").Append(LuaValue(o)).Append(',').Append(NL);
        foreach (var (t, opts) in tables)
        {
            sb.Append("    ").Append(t).Append(" = {").Append(NL);
            foreach (var o in opts) sb.Append("        ").Append(o.Key[(t.Length + 1)..]).Append(" = ").Append(LuaValue(o)).Append(',').Append(NL);
            sb.Append("    },").Append(NL);
        }
        sb.Append('}').Append(NL);
        return sb.ToString();
    }

    private static string LuaValue(OptionDef o) => o.Type switch
    {
        OptionType.Boolean or OptionType.Integer or OptionType.Enum => o.Default!,
        OptionType.Double => ServerConfig.BinValue(o, o.Default!),
        _ => LuaString(o.Default!),
    };

    public static string LuaString(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.Append('"').ToString();
    }

    /// <summary>The game's maps that have spawn points (SpawnRegions.getDefaultServerRegions): media\maps\*\spawnpoints.lua.</summary>
    public static List<SpawnRegion> DefaultRegions(string? gameDir)
    {
        var list = new List<SpawnRegion>();
        var maps = gameDir is null ? null : Path.Combine(gameDir, "media", "maps");
        if (maps is null || !Directory.Exists(maps)) return list;
        foreach (var dir in Directory.EnumerateDirectories(maps).OrderBy(d => d, StringComparer.Ordinal))
        {
            if (!File.Exists(Path.Combine(dir, "spawnpoints.lua"))) continue;
            var n = Path.GetFileName(dir);
            list.Add(new SpawnRegion { Name = n, File = "media/maps/" + n + "/spawnpoints.lua" });
        }
        return list;
    }

    /// <summary>
    /// A copy under another name (ServerSettings.duplicateFiles): the settings files, with the spawn regions pointing at
    /// the copy's own points file. With world, the world and the players' database are copied too (the server must be stopped).
    /// </summary>
    public static void Copy(string profile, string from, string to, bool world)
    {
        CheckOld(profile, from);
        CheckNew(profile, to);
        if (world) CheckStopped(profile, from);
        var src = SettingsFiles(profile, from);
        var dst = SettingsFiles(profile, to);
        var made = new List<string>();
        try
        {
            for (var i = 0; i < src.Length; i++)
            {
                if (!File.Exists(src[i])) continue;
                if (i == 2) Write(dst[i], PointRegionsTo(File.ReadAllText(src[i]), from, to), made);
                else { File.Copy(src[i], dst[i]); made.Add(dst[i]); }
            }
            if (world)
            {
                if (Directory.Exists(WorldDir(profile, from)))
                {
                    CopyDir(WorldDir(profile, from), WorldDir(profile, to));
                    made.Add(WorldDir(profile, to));
                }
                foreach (var f in DbFiles(profile, from))
                {
                    var t = Path.Combine(Path.GetDirectoryName(f)!, to + Path.GetFileName(f)[from.Length..]);
                    File.Copy(f, t);
                    made.Add(t);
                }
            }
        }
        catch
        {
            foreach (var m in made)
            {
                if (Directory.Exists(m)) Directory.Delete(m, true);
                else if (File.Exists(m)) File.Delete(m);
            }
            throw;
        }
    }

    /// <summary>serverfile = "&lt;from&gt;_spawnpoints.lua" becomes the new name's file, as the game does on a copy or rename.</summary>
    public static string PointRegionsTo(string regions, string from, string to) =>
        regions.Replace(LuaString(from + "_spawnpoints.lua"), LuaString(to + "_spawnpoints.lua"), StringComparison.Ordinal);

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var d in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, d)));
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            File.Copy(f, Path.Combine(dst, Path.GetRelativePath(src, f)));
    }

    /// <summary>
    /// A new name for a server with everything that belongs to it: settings, world, players, this program's backups.
    /// The game's own rename moves only the settings, so the server would start a new world; here the world goes along.
    /// The settings are backed up first; the old start script (pzcfg-launch\&lt;from&gt;.bat) goes into that backup.
    /// </summary>
    public static string Rename(string profile, string from, string to)
    {
        CheckOld(profile, from);
        if (string.Equals(from, to, StringComparison.Ordinal)) throw new InvalidOperationException("server.exists");
        var caseOnly = string.Equals(from, to, StringComparison.OrdinalIgnoreCase);
        if (NameError(to, profile) is { } e) throw new InvalidOperationException(e);
        if (!caseOnly && Exists(profile, to)) throw new InvalidOperationException("server.exists");
        CheckStopped(profile, from);

        var backup = Backups.Create(ServerConfig.Open(profile, from), "rename");
        var script = Path.Combine(profile, "pzcfg-launch", from + ".bat");
        if (File.Exists(script)) File.Move(script, Path.Combine(backup, Path.GetFileName(script)));

        var moves = new List<(string From, string To)>();
        var src = SettingsFiles(profile, from);
        var dst = SettingsFiles(profile, to);
        for (var i = 0; i < src.Length; i++) if (File.Exists(src[i])) moves.Add((src[i], dst[i]));
        if (Directory.Exists(WorldDir(profile, from))) moves.Add((WorldDir(profile, from), WorldDir(profile, to)));
        foreach (var f in DbFiles(profile, from)) moves.Add((f, Path.Combine(Path.GetDirectoryName(f)!, to + Path.GetFileName(f)[from.Length..])));
        var backups = Path.Combine(profile, "pzcfg-backups", from);
        if (Directory.Exists(backups) && (caseOnly || !Directory.Exists(Path.Combine(profile, "pzcfg-backups", to))))
            moves.Add((backups, Path.Combine(profile, "pzcfg-backups", to)));

        var done = new List<(string From, string To)>();
        try
        {
            foreach (var m in moves) { Move(m.From, m.To); done.Add(m); }
            if (done.Any(m => m.From == backups)) backup = Path.Combine(profile, "pzcfg-backups", to, Path.GetFileName(backup));
            var regions = dst[2];
            if (File.Exists(regions)) File.WriteAllText(regions, PointRegionsTo(File.ReadAllText(regions), from, to), Utf8);
        }
        catch
        {
            foreach (var m in Enumerable.Reverse(done)) Move(m.To, m.From);
            throw;
        }
        return backup;
    }

    // A case-only rename on Windows needs a step through another name.
    private static void Move(string from, string to)
    {
        var dir = Directory.Exists(from);
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            var tmp = from + ".pzcfg-rename";
            if (dir) { Directory.Move(from, tmp); Directory.Move(tmp, to); }
            else { File.Move(from, tmp); File.Move(tmp, to); }
            return;
        }
        if (dir) Directory.Move(from, to);
        else File.Move(from, to);
    }

    /// <summary>
    /// Takes a server off the list: its settings files (and, with world, its world and players' database) move to
    /// &lt;profile&gt;\pzcfg-backups\_deleted\&lt;name&gt;-&lt;time&gt;. Returns that folder; putting the files back restores the server.
    /// </summary>
    public static string Delete(string profile, string name, bool world)
    {
        CheckOld(profile, name);
        CheckStopped(profile, name);
        var dst = Path.Combine(profile, "pzcfg-backups", "_deleted", name + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(Path.Combine(dst, "Server"));
        var moves = new List<(string From, string To)>();
        foreach (var f in SettingsFiles(profile, name)) if (File.Exists(f)) moves.Add((f, Path.Combine(dst, "Server", Path.GetFileName(f))));
        if (world)
        {
            if (Directory.Exists(WorldDir(profile, name))) moves.Add((WorldDir(profile, name), Path.Combine(dst, "Saves", "Multiplayer", name)));
            foreach (var f in DbFiles(profile, name)) moves.Add((f, Path.Combine(dst, "db", Path.GetFileName(f))));
        }
        var done = new List<(string From, string To)>();
        try
        {
            foreach (var m in moves)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(m.To)!);
                Move(m.From, m.To);
                done.Add(m);
            }
        }
        catch
        {
            foreach (var m in Enumerable.Reverse(done)) Move(m.To, m.From);
            throw;
        }
        return dst;
    }
}
