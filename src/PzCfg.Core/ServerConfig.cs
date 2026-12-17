using System.Globalization;

namespace PzCfg.Core;

/// <summary>One option change: which option and the new value as typed (it is checked before writing).</summary>
public sealed record OptionChange(OptionKind Kind, string Key, string Value);

public sealed record ChangeError(OptionKind Kind, string Key, ValueError Error);

public sealed record SaveResult(bool Ok, IReadOnlyList<ChangeError> Errors, string? BackupDir, int Written);

/// <summary>
/// One server's files in a profile folder: Server\&lt;name&gt;.ini and Server\&lt;name&gt;_SandboxVars.lua.
/// Every save first copies the current files to a backup folder.
/// </summary>
public sealed class ServerConfig
{
    public string ProfileDir { get; }
    public string Name { get; }
    public IniDocument Ini { get; private set; }
    public LuaDocument? Sandbox { get; private set; }
    /// <summary>Why SandboxVars.lua could not be read (the game would stop on it too), or null.</summary>
    public string? SandboxError { get; private set; }

    /// <summary>A single-player save instead of a server: only its sandbox options (map_sand.bin) are edited.</summary>
    public SaveGame? Save { get; }
    /// <summary>The save's map_sand.bin, read (null for a server, or when it cannot be read: see <see cref="SandboxError"/>).</summary>
    public SandboxBin? SandBin { get; private set; }

    public string ServerDir => Save?.Dir ?? Path.Combine(ProfileDir, "Server");
    public string IniPath => Path.Combine(ServerDir, Save is null ? Name + ".ini" : "(no server.ini)");
    public string SandboxPath => Save?.SandPath ?? Path.Combine(ServerDir, Name + "_SandboxVars.lua");
    public string BackupRoot => Save is null
        ? Path.Combine(ProfileDir, "pzcfg-backups", Name)
        : Path.Combine(ProfileDir, "pzcfg-backups", "_saves", Save.Mode, Save.Name);

    /// <summary>Files of a server (or a save) that a backup keeps.</summary>
    public IEnumerable<string> ServerFiles => Save is not null
        ? [Save.SandPath]
        : new[]
        {
            IniPath, SandboxPath,
            Path.Combine(ServerDir, Name + "_spawnregions.lua"),
            Path.Combine(ServerDir, Name + "_spawnpoints.lua"),
        };

    private ServerConfig(string profileDir, string name, SaveGame? save = null)
    {
        ProfileDir = profileDir;
        Name = name;
        Save = save;
        Ini = IniDocument.Parse("");
        Reload();
    }

    /// <summary>Server names in a profile: every Server\*.ini.</summary>
    public static IReadOnlyList<string> ListServers(string profileDir)
    {
        var dir = Path.Combine(profileDir, "Server");
        if (!Directory.Exists(dir)) return [];
        // The same servers the game's Host screen lists (ServerSettingsManager.readAllSettings): not <name>_zombies.ini.
        return Directory.EnumerateFiles(dir, "*.ini")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => !string.IsNullOrEmpty(n) && ServerManage.ShownByGame(n!))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsValidServerName(string name) =>
        name.Length is > 0 and <= 64 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.Trim() == name;

    public static ServerConfig Open(string profileDir, string name)
    {
        if (SaveGames.IsId(name))
            return new ServerConfig(profileDir, name, SaveGames.Open(profileDir, name) ?? throw new ArgumentException($"No such save: {name}"));
        if (!IsValidServerName(name)) throw new ArgumentException($"Bad server name: {name}");
        return new ServerConfig(profileDir, name);
    }

    public void Reload()
    {
        Sandbox = null;
        SandboxError = null;
        if (Save is not null)
        {
            // A save has no .ini; its mods.txt stands in for Mods= and Map= so the mods' own options show up.
            var (mods, maps) = SaveGames.ReadMods(Save.ModsPath);
            Ini = IniDocument.Parse("Mods=" + string.Join(';', mods) + "\nMap=" + string.Join(';', maps) + "\n");
            SandBin = null;
            try { SandBin = SandboxBin.Load(SandboxPath); }
            catch (Exception ex) when (ex is FormatException or IOException) { SandboxError = ex.Message; }
            return;
        }
        Ini = File.Exists(IniPath) ? IniDocument.Load(IniPath) : IniDocument.Parse("");
        if (File.Exists(SandboxPath))
        {
            try
            {
                Sandbox = LuaDocument.Load(SandboxPath);
            }
            catch (FormatException ex)
            {
                SandboxError = ex.Message;
            }
        }
    }

    public bool IniExists => Save is null && File.Exists(IniPath);
    public bool SandboxExists => File.Exists(SandboxPath);

    /// <summary>The value in the file (file form), or null when the key is not there.</summary>
    public string? GetFileValue(OptionDef def) => def.Kind == OptionKind.Server
        ? (Save is null ? Ini.Get(def.Key) : null)
        : Save is null ? Sandbox?.Get(def.Key) : SandBin?.Get(def.Key);

    /// <summary>Checks all changes; when every one is valid, backs up and writes the files.</summary>
    public SaveResult Apply(Schema schema, IEnumerable<OptionChange> changes, IEnumerable<KeyValuePair<string, string>>? rawIni = null)
    {
        if (Save is not null) return ApplySave(schema, changes);
        var list = changes.ToList();
        var errors = new List<ChangeError>();
        var ini = IniDocument.FromBytes(Ini.ToBytes());
        LuaDocument? lua = Sandbox is null ? null : LuaDocument.FromBytes(Sandbox.ToBytes());
        bool iniChanged = false, luaChanged = false;
        foreach (var c in list)
        {
            var def = schema.Find(c.Kind, c.Key);
            if (def is null)
            {
                errors.Add(new ChangeError(c.Kind, c.Key, new ValueError("err.unknown")));
                continue;
            }
            if (Values.Validate(def, c.Value, out var norm) is { } err)
            {
                errors.Add(new ChangeError(c.Kind, c.Key, err));
                continue;
            }
            if (def.Kind == OptionKind.Server)
            {
                if (ini.Get(def.Key) == norm) continue;
                ini.Set(def.Key, norm);
                iniChanged = true;
            }
            else
            {
                if (lua is null)
                {
                    errors.Add(new ChangeError(c.Kind, c.Key, new ValueError(SandboxError is null ? "err.noSandbox" : "err.sandboxBroken")));
                    continue;
                }
                if (lua.Get(def.Key) == norm && lua.GetEntry(def.Key)?.ValueKind != LuaValueKind.Nil) continue;
                try
                {
                    lua.SetLiteral(def.Key, LuaDocument.Literal(def.Type, norm));
                    luaChanged = true;
                }
                catch (Exception ex) when (ex is FormatException or InvalidOperationException)
                {
                    errors.Add(new ChangeError(c.Kind, c.Key, new ValueError("err.write", ex.Message)));
                }
            }
        }
        if (rawIni is not null)
        {
            foreach (var kv in rawIni)
            {
                if (ini.Get(kv.Key) == kv.Value) continue;
                ini.Set(kv.Key, kv.Value);
                iniChanged = true;
            }
        }
        if (errors.Count > 0) return new SaveResult(false, errors, null, 0);
        if (!iniChanged && !luaChanged) return new SaveResult(true, [], null, 0);

        var backup = Backups.Create(this, "save");
        if (iniChanged) WriteAtomic(IniPath, ini.ToBytes());
        if (luaChanged && lua is not null) WriteAtomic(SandboxPath, lua.ToBytes());
        Reload();
        return new SaveResult(true, [], backup, (iniChanged ? 1 : 0) + (luaChanged ? 1 : 0));
    }

    /// <summary>
    /// A save: the changes go into map_sand.bin, which the game reads when the save is loaded. Refused while the game
    /// has this profile open (it rewrites the file on every save).
    /// </summary>
    private SaveResult ApplySave(Schema schema, IEnumerable<OptionChange> changes)
    {
        var errors = new List<ChangeError>();
        if (SandBin is null)
            return new SaveResult(false, [new ChangeError(OptionKind.Sandbox, "", new ValueError("err.sandboxBroken", SandboxError ?? ""))], null, 0);
        var bin = SandboxBin.Parse(SandBin.ToBytes());
        var changed = false;
        foreach (var c in changes)
        {
            var def = schema.Find(c.Kind, c.Key);
            if (def is null || def.Kind != OptionKind.Sandbox)
            {
                errors.Add(new ChangeError(c.Kind, c.Key, new ValueError(def is null ? "err.unknown" : "save.serverOption")));
                continue;
            }
            if (Values.Validate(def, c.Value, out var norm) is { } err)
            {
                errors.Add(new ChangeError(c.Kind, c.Key, err));
                continue;
            }
            var value = BinValue(def, norm);
            if (bin.Get(def.Key) == value) continue;
            bin.Set(def.Key, value);
            changed = true;
        }
        if (errors.Count > 0) return new SaveResult(false, errors, null, 0);
        if (!changed) return new SaveResult(true, [], null, 0);
        if (SaveGames.GameRunning(ProfileDir).Count > 0)
            return new SaveResult(false, [new ChangeError(OptionKind.Sandbox, "", new ValueError("save.gameRunning"))], null, 0);
        var backup = Backups.Create(this, "save");
        WriteAtomic(SandboxPath, bin.ToBytes());
        Reload();
        return new SaveResult(true, [], backup, 1);
    }

    /// <summary>An option's value the way the game writes it in map_sand.bin (Java's String.valueOf): doubles keep a decimal point.</summary>
    public static string BinValue(OptionDef def, string norm)
    {
        if (def.Type == OptionType.Double && double.TryParse(norm, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
        {
            var s = d.ToString("R", CultureInfo.InvariantCulture);
            return s.Contains('.') || s.Contains('E') ? s : s + ".0";
        }
        return norm;
    }

    /// <summary>Writes through a temporary file so a crash never leaves half a file.</summary>
    public static void WriteAtomic(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".pzcfg-tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }
}

public sealed record BackupInfo(string Id, string Dir, DateTime Time, string Reason, IReadOnlyList<string> Files);

/// <summary>Backups in &lt;profile&gt;\pzcfg-backups\&lt;server&gt;\&lt;yyyyMMdd-HHmmss&gt;-&lt;reason&gt;\.</summary>
public static class Backups
{
    public const int Keep = 100;

    /// <summary>Copies the server's files (and any extra files of its Server folder about to change) to a new backup folder.</summary>
    public static string Create(ServerConfig cfg, string reason, IEnumerable<string>? extra = null)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var dir = Path.Combine(cfg.BackupRoot, stamp + "-" + reason);
        Directory.CreateDirectory(dir);
        var root = Path.GetFullPath(cfg.ServerDir) + Path.DirectorySeparatorChar;
        var files = cfg.ServerFiles.Concat((extra ?? []).Where(f => Path.GetFullPath(f).StartsWith(root, StringComparison.OrdinalIgnoreCase)
                                                                     && Path.GetDirectoryName(Path.GetFullPath(f)) + Path.DirectorySeparatorChar == root))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files.Where(File.Exists))
            File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), overwrite: false);
        Prune(cfg);
        return dir;
    }

    public static IReadOnlyList<BackupInfo> List(ServerConfig cfg)
    {
        if (!Directory.Exists(cfg.BackupRoot)) return [];
        return Directory.EnumerateDirectories(cfg.BackupRoot)
            .Select(d =>
            {
                var id = Path.GetFileName(d);
                var parts = id.Split('-', 4);
                var time = parts.Length >= 3 && DateTime.TryParseExact(parts[0] + parts[1] + parts[2], "yyyyMMddHHmmssfff",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : Directory.GetCreationTime(d);
                return new BackupInfo(id, d, time, parts.Length >= 4 ? parts[3] : "", Directory.GetFiles(d).Select(Path.GetFileName).ToList()!);
            })
            .OrderByDescending(b => b.Time)
            .ToList();
    }

    /// <summary>Puts a backup's files back, after backing up the current ones.</summary>
    public static string Restore(ServerConfig cfg, string id)
    {
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains("..")) throw new ArgumentException("Bad backup id");
        var dir = Path.Combine(cfg.BackupRoot, id);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException(id);
        // Every file of a backup came from the server's Server folder and goes back there.
        var known = cfg.ServerFiles.ToDictionary(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
        var files = Directory.GetFiles(dir)
            .Where(f => cfg.Save is null ? Path.GetExtension(f) is ".ini" or ".lua" : known.ContainsKey(Path.GetFileName(f)))
            .Select(f => (From: f, To: known.GetValueOrDefault(Path.GetFileName(f)) ?? Path.Combine(cfg.ServerDir, Path.GetFileName(f))))
            .ToList();
        if (cfg.Save is not null && SaveGames.GameRunning(cfg.ProfileDir).Count > 0) throw new InvalidOperationException("save.gameRunning");
        var before = Create(cfg, "before-restore", files.Select(f => f.To));
        foreach (var (from, to) in files)
            ServerConfig.WriteAtomic(to, File.ReadAllBytes(from));
        cfg.Reload();
        return before;
    }

    private static void Prune(ServerConfig cfg)
    {
        foreach (var old in List(cfg).Skip(Keep))
        {
            try { Directory.Delete(old.Dir, recursive: true); }
            catch (IOException) { }
        }
    }
}
