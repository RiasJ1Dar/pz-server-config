using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>
/// A set of world (sandbox) options: one of the game's own, one of its challenges (with the challenge's spawn point),
/// or one the player saved in the game or here.
/// </summary>
public sealed record SandboxPreset(string Id, string Name, bool Game, string Path, string? TextKey, bool Challenge = false, SpawnPoint? Spawn = null);

/// <summary>What a preset changes: every sandbox option at the preset's value, or at its default when the preset has none.</summary>
public sealed record PresetPlan(IReadOnlyList<OptionChange> Values, IReadOnlyList<string> Unknown, IReadOnlyList<string> Invalid);

/// <summary>
/// Sandbox presets the way the game keeps them: its own in media\lua\shared\Sandbox\&lt;name&gt;.lua (a Lua table),
/// the player's in &lt;profile&gt;\Sandbox Presets\&lt;name&gt;.cfg (ConfigFile: Version=6, then Key=Value).
/// Applying one does what the game's "Apply preset" does: every option back to its default, then the preset's values.
/// Errors are InvalidOperationException with a code: preset.nameBad, preset.exists, preset.missing.
/// </summary>
public static class SandboxPresets
{
    /// <summary>The game's own presets, in the order its menus list them, with their title in the game's texts.</summary>
    public static readonly (string File, string TextKey)[] GamePresets =
    [
        ("Apocalypse", "UI_NewGame_Apocalypse"),
        ("Outbreak", "UI_NewGame_Outbreak"),
        ("Extinction", "UI_NewGame_Extinction"),
        ("Rising", "UI_NewGame_Rising"),
        ("SixMonthsLater", "UI_NewGame_SixMonths"),
    ];

    private const string GamePrefix = "game:";
    private const string UserPrefix = "user:";
    private const string ChallengePrefix = "challenge:";

    public static string UserDir(string profile) => Path.Combine(profile, "Sandbox Presets");

    public static List<SandboxPreset> List(string profile, string? gameDir)
    {
        var list = new List<SandboxPreset>();
        if (gameDir is not null)
        {
            foreach (var (file, text) in GamePresets)
            {
                var p = Path.Combine(gameDir, "media", "lua", "shared", "Sandbox", file + ".lua");
                if (File.Exists(p)) list.Add(new SandboxPreset(GamePrefix + file, file, true, p, text));
            }
            foreach (var c in GameChallenges.List(gameDir))
                list.Add(new SandboxPreset(ChallengePrefix + c.Id, c.Id, true, c.Path, "Challenge_" + c.Id + "_name", true, c.Spawn));
        }
        var dir = UserDir(profile);
        if (Directory.Exists(dir))
        {
            foreach (var p in Directory.EnumerateFiles(dir, "*.cfg").OrderBy(p => p, StringComparer.Ordinal))
            {
                var n = Path.GetFileNameWithoutExtension(p);
                list.Add(new SandboxPreset(UserPrefix + n, n, false, p, null));
            }
        }
        return list;
    }

    public static SandboxPreset Find(string profile, string? gameDir, string id) =>
        List(profile, gameDir).FirstOrDefault(p => p.Id == id || (!p.Game && p.Name == id)) ?? throw new InvalidOperationException("preset.missing");

    /// <summary>The values a preset file holds, by option key ("ZombieLore.Speed"), as written there.</summary>
    public static Dictionary<string, string> Read(SandboxPreset preset, Schema schema)
    {
        if (preset.Challenge)
            return new Dictionary<string, string>(GameChallenges.Load(preset.Path)?.Values ?? throw new InvalidOperationException("preset.missing"), StringComparer.Ordinal);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (preset.Game)
        {
            var doc = LuaDocument.Parse(ResolveDefines(File.ReadAllText(preset.Path), preset.Path));
            foreach (var o in schema.Sandbox)
                if (doc.Get(o.Key) is { } v) values[o.Key] = v;
            foreach (var path in doc.Entries.Select(e => e.Path))
                if (!values.ContainsKey(path) && path != "Version" && path != "VERSION") values[path] = doc.Get(path) ?? "";
            return values;
        }
        var lore = new HashSet<string>(schema.Sandbox.Where(o => o.Key.StartsWith("ZombieLore.", StringComparison.Ordinal)).Select(o => o.Key[11..]), StringComparer.Ordinal);
        var version = 0;
        foreach (var raw in File.ReadAllLines(preset.Path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || !line.Contains('=')) continue;
            var parts = line.Split('=', 2);
            if (parts[0] == "Version") { int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out version); continue; }
            var key = parts[0];
            // Version 1 presets kept the zombie lore without its table name (SandboxOptions.readTextFile).
            if (version == 1 && lore.Contains(key)) key = "ZombieLore." + key;
            if (version == 1 && key == "WaterShutModifier") key = "WaterShut";
            if (version == 1 && key == "ElecShutModifier") key = "ElecShut";
            values[key] = parts[1];
        }
        return values;
    }

    private static readonly Regex ToNumber = new(@"tonumber\(\s*([A-Za-z_]\w*)\.([A-Za-z_]\w*)\s*\)", RegexOptions.CultureInvariant);

    /// <summary>
    /// Some of the game's presets write a value as tonumber(ZombiePopulationMultiplier.VeryHigh): a constant of the game's
    /// media\lua\shared\defines.lua (ZombiePopulationMultiplier.VeryHigh = "1.6"). Such values become the number itself.
    /// </summary>
    public static string ResolveDefines(string text, string presetPath)
    {
        if (!text.Contains("tonumber(", StringComparison.Ordinal)) return text;
        var defines = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(presetPath)!)!, "defines.lua");
        var src = File.Exists(defines) ? File.ReadAllText(defines) : "";
        return ToNumber.Replace(text, m =>
        {
            var d = Regex.Match(src, "^\\s*" + Regex.Escape(m.Groups[1].Value + "." + m.Groups[2].Value) + "\\s*=\\s*\"?([-0-9.]+)\"?", RegexOptions.Multiline | RegexOptions.CultureInvariant);
            return d.Success ? d.Groups[1].Value : m.Value;
        });
    }

    /// <summary>
    /// Every sandbox option of the schema at the preset's value, or at its default (the game resets to defaults first).
    /// Unknown: keys a player's preset has that no option of the schema has (a mod that is not on this server, an old option).
    /// Invalid: options whose preset value the game would not take; they get their default.
    /// </summary>
    public static PresetPlan Plan(SandboxPreset preset, Schema schema)
    {
        var values = Read(preset, schema);
        var changes = new List<OptionChange>();
        var invalid = new List<string>();
        foreach (var o in schema.Sandbox)
        {
            if (o.Generated || o.Default is null) continue;
            var v = o.Default;
            if (values.TryGetValue(o.Key, out var pv))
            {
                if (Values.Validate(o, pv, out var norm) is null) v = norm;
                else invalid.Add(o.Key);
            }
            changes.Add(new OptionChange(OptionKind.Sandbox, o.Key, v));
        }
        var known = new HashSet<string>(schema.Sandbox.Select(o => o.Key), StringComparer.Ordinal);
        // The game's own presets may keep options of older versions (SixMonthsLater: LootRespawn, XpMultiplier); the game skips them silently.
        var unknown = preset.Game ? [] : values.Keys.Where(k => !known.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        // A value of the wrong type in the game's own files (Top of the World: FirearmUseDamageChance=true) the game drops silently too.
        return new PresetPlan(changes, unknown, preset.Game ? [] : invalid);
    }

    /// <summary>The changes of a plan that differ from what the server's (or save's) files hold now.</summary>
    public static List<OptionChange> Diff(ServerConfig cfg, Schema schema, PresetPlan plan)
    {
        var list = new List<OptionChange>();
        foreach (var c in plan.Values)
        {
            var def = schema.Find(OptionKind.Sandbox, c.Key)!;
            var cur = cfg.GetFileValue(def) ?? def.Default;
            if (cur is not null && Values.Validate(def, cur, out var norm) is null) cur = norm;
            if (cur != c.Value) list.Add(c);
        }
        return list;
    }

    /// <summary>
    /// A challenge's spawn point as the server's only spawn region: what the game gives a challenge's player
    /// (ChallengeData.getSpawnRegion: one region named after it, the point for "unemployed", which every profession falls back to).
    /// The current regions file goes to a backup first.
    /// </summary>
    public static Spawns.SaveResult SetSpawn(ServerConfig cfg, SandboxPreset preset, string title)
    {
        if (preset.Spawn is not { } p) throw new InvalidOperationException("preset.missing");
        var region = new SpawnRegion { Name = title, Inline = true, Professions = [new SpawnProfession { Name = "unemployed", Points = [p] }] };
        return Spawns.Save(cfg, [region]);
    }

    /// <summary>Why a name cannot be a preset name (SandboxOptions.isValidPresetName), or null.</summary>
    public static string? NameError(string? name) =>
        ServerManage.NameError(name) is null && name!.IndexOfAny(['.', ';', ':', '"']) < 0 ? null : "preset.nameBad";

    /// <summary>
    /// Saves options as a preset the game lists in its menus (New game > Sandbox, Host > settings): &lt;profile&gt;\Sandbox Presets\&lt;name&gt;.cfg.
    /// value gives each sandbox option's value (null: the default). An existing preset is replaced only with overwrite;
    /// the old file then goes to &lt;profile&gt;\pzcfg-backups\_presets.
    /// </summary>
    public static string Save(string profile, string name, Schema schema, Func<OptionDef, string?> value, bool overwrite)
    {
        if (NameError(name) is { } e) throw new InvalidOperationException(e);
        var path = Path.Combine(UserDir(profile), name + ".cfg");
        if (File.Exists(path))
        {
            if (!overwrite) throw new InvalidOperationException("preset.exists");
            Aside(profile, path);
        }
        var sb = new StringBuilder("Version=6\r\n");
        foreach (var o in schema.Sandbox)
        {
            if (o.Generated) continue;
            var v = value(o) ?? o.Default;
            if (v is null) continue;
            if (Values.Validate(o, v, out var norm) is null) v = norm;
            if (o.Type == OptionType.Double) v = ServerConfig.BinValue(o, v);
            sb.Append("\r\n").Append(o.Key).Append('=').Append(v).Append("\r\n");
        }
        Directory.CreateDirectory(UserDir(profile));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    /// <summary>Takes a player's preset off the game's lists: the file moves to &lt;profile&gt;\pzcfg-backups\_presets. Returns where.</summary>
    public static string Delete(string profile, string? gameDir, string id)
    {
        var p = Find(profile, gameDir, id);
        if (p.Game) throw new InvalidOperationException("preset.missing");
        return Aside(profile, p.Path);
    }

    private static string Aside(string profile, string path)
    {
        var dir = Path.Combine(profile, "pzcfg-backups", "_presets");
        Directory.CreateDirectory(dir);
        var dst = Path.Combine(dir, Path.GetFileNameWithoutExtension(path) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".cfg");
        File.Move(path, dst);
        return dst;
    }
}
