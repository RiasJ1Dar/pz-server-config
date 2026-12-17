using System.Reflection;
using System.Text.Json;

namespace PzCfg.Core;

/// <summary>Which file an option lives in.</summary>
public enum OptionKind
{
    /// <summary><c>&lt;name&gt;.ini</c></summary>
    Server,
    /// <summary><c>&lt;name&gt;_SandboxVars.lua</c></summary>
    Sandbox,
}

public enum OptionType { Boolean, Integer, Double, Enum, String, Text }

/// <summary>One option as the game defines it (from schema/&lt;version&gt;.json).</summary>
public sealed class OptionDef
{
    public required OptionKind Kind { get; init; }
    public required string Key { get; init; }
    public required OptionType Type { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    /// <summary>Number of values of an enum (values are 1..Count).</summary>
    public int Count { get; init; }
    /// <summary>Maximum string length; null or &lt;= 0 means no limit.</summary>
    public int? MaxLength { get; init; }
    /// <summary>Default in file form ("true", "5", "1.0", raw string); null when the game computes it.</summary>
    public string? Default { get; internal set; }

    internal OptionDef WithDefault(string value)
    {
        var copy = (OptionDef)MemberwiseClone();
        copy.Default = value;
        return copy;
    }
    /// <summary>The game fills this option itself (random seed, ids).</summary>
    public bool Generated { get; init; }
    /// <summary>Group (server) or page (sandbox) in the game's menu; null when the menu does not show it.</summary>
    public string? Group { get; init; }
    /// <summary>Sandbox translation id: Sandbox_&lt;Tr&gt;.</summary>
    public string? Tr { get; init; }
    /// <summary>Enum labels id: Sandbox_&lt;ValueTr&gt;_option&lt;n&gt; (a mod's valueTranslation); null means <see cref="Tr"/>.</summary>
    public string? ValueTr { get; init; }
    /// <summary>The mod that adds this option (media\sandbox-options.txt); null for the game's own.</summary>
    public string? ModId { get; init; }
    public string? ModName { get; init; }

    public string Id => (Kind == OptionKind.Server ? "server:" : "sandbox:") + Key;
}

public sealed record GroupDef(string Id, bool Custom, bool SteamOnly, string? ModName = null);

public sealed class Schema
{
    public required string GameVersion { get; init; }
    /// <summary>SandboxVars.lua VERSION the game writes (SandboxOptions.SANDBOX_VERSION).</summary>
    public int SandboxFileVersion { get; init; } = 6;
    public required IReadOnlyList<GroupDef> ServerGroups { get; init; }
    public required IReadOnlyList<GroupDef> SandboxPages { get; init; }
    public required IReadOnlyList<OptionDef> Server { get; init; }
    public required IReadOnlyList<OptionDef> Sandbox { get; init; }

    private Dictionary<string, OptionDef>? _byId;

    public IEnumerable<OptionDef> All => Server.Concat(Sandbox);

    /// <summary>This schema plus the sandbox options of <paramref name="mods"/> (in load order) and their new pages.</summary>
    public Schema WithMods(IEnumerable<ModInfo> mods)
    {
        var taken = new HashSet<string>(Sandbox.Select(o => o.Key), StringComparer.Ordinal);
        var extra = ModSandbox.Read(mods, taken);
        if (extra.Count == 0) return this;
        var pages = SandboxPages.ToList();
        var known = new HashSet<string>(pages.Select(p => p.Id), StringComparer.Ordinal);
        foreach (var o in extra)
            if (o.Group is { } g && known.Add(g)) pages.Add(new GroupDef(g, true, false, o.ModName));
        return new Schema
        {
            GameVersion = GameVersion,
            SandboxFileVersion = SandboxFileVersion,
            ServerGroups = ServerGroups,
            SandboxPages = pages,
            Server = Server,
            Sandbox = Sandbox.Concat(extra).ToList(),
        };
    }

    /// <summary>
    /// The game's sandbox defaults are not the numbers in its code: new SandboxOptions() loads the Apocalypse preset
    /// (media\lua\shared\Sandbox\Apocalypse.lua) and makes its values the defaults. So a server the game creates, an option
    /// missing from a SandboxVars file and "reset to default" all mean Apocalypse's value. Options it lacks keep the code's default.
    /// </summary>
    public Schema WithGameDefaults(string? gameDir)
    {
        var path = gameDir is null ? null : System.IO.Path.Combine(gameDir, "media", "lua", "shared", "Sandbox", "Apocalypse.lua");
        if (path is null || !File.Exists(path)) return this;
        Dictionary<string, string> values;
        try { values = SandboxPresets.Read(new SandboxPreset("game:Apocalypse", "Apocalypse", true, path, null), this); }
        catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException) { return this; }
        var sandbox = Sandbox.Select(o =>
            !o.Generated && values.TryGetValue(o.Key, out var v) && Values.Validate(o, v, out var norm) is null && norm != o.Default
                ? o.WithDefault(norm) : o).ToList();
        return new Schema
        {
            GameVersion = GameVersion,
            SandboxFileVersion = SandboxFileVersion,
            ServerGroups = ServerGroups,
            SandboxPages = SandboxPages,
            Server = Server,
            Sandbox = sandbox,
        };
    }

    public OptionDef? Find(OptionKind kind, string key)
    {
        _byId ??= All.ToDictionary(o => o.Id, StringComparer.OrdinalIgnoreCase);
        return _byId.GetValueOrDefault((kind == OptionKind.Server ? "server:" : "sandbox:") + key);
    }

    /// <summary>Versions bundled into the program, newest first.</summary>
    public static IReadOnlyList<string> BundledVersions()
    {
        var asm = typeof(Schema).Assembly;
        return asm.GetManifestResourceNames()
            .Where(n => n.StartsWith("schema.", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))
            .Select(n => n["schema.".Length..^".json".Length])
            .OrderByDescending(v => Version.TryParse(v, out var x) ? x : new Version(0, 0))
            .ToList();
    }

    /// <summary>Loads the bundled schema for <paramref name="version"/>, or the newest one.</summary>
    public static Schema LoadBundled(string? version = null)
    {
        version ??= BundledVersions().FirstOrDefault() ?? throw new InvalidOperationException("No schema bundled");
        using var s = typeof(Schema).Assembly.GetManifestResourceStream($"schema.{version}.json")
            ?? throw new InvalidOperationException($"Schema {version} is not bundled");
        return Parse(s);
    }

    public static Schema Parse(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        return new Schema
        {
            GameVersion = root.GetProperty("gameVersion").GetString()!,
            SandboxFileVersion = root.TryGetProperty("sandboxFileVersion", out var sv) && sv.TryGetInt32(out var v) ? v : 6,
            ServerGroups = Groups(root.GetProperty("serverGroups")),
            SandboxPages = Groups(root.GetProperty("sandboxPages")),
            Server = root.GetProperty("server").EnumerateArray().Select(e => Option(e, OptionKind.Server)).ToList(),
            Sandbox = root.GetProperty("sandbox").EnumerateArray().Select(e => Option(e, OptionKind.Sandbox)).ToList(),
        };
    }

    private static List<GroupDef> Groups(JsonElement arr) => arr.EnumerateArray()
        .Select(g => new GroupDef(
            g.GetProperty("id").GetString()!,
            g.TryGetProperty("custom", out var c) && c.GetBoolean(),
            g.TryGetProperty("steamOnly", out var s) && s.GetBoolean()))
        .ToList();

    private static OptionDef Option(JsonElement e, OptionKind kind)
    {
        var type = Enum.Parse<OptionType>(e.GetProperty("type").GetString()!, ignoreCase: true);
        string? def = null;
        if (e.TryGetProperty("default", out var d))
        {
            def = d.ValueKind switch
            {
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Number => type == OptionType.Double
                    ? Values.FormatDouble(d.GetDouble())
                    : d.GetRawText(),
                JsonValueKind.String => d.GetString(),
                _ => null,
            };
        }
        return new OptionDef
        {
            Kind = kind,
            Key = e.GetProperty("key").GetString()!,
            Type = type,
            Min = e.TryGetProperty("min", out var mi) && mi.ValueKind == JsonValueKind.Number ? mi.GetDouble() : null,
            Max = e.TryGetProperty("max", out var ma) && ma.ValueKind == JsonValueKind.Number ? ma.GetDouble() : null,
            Count = e.TryGetProperty("count", out var c) ? c.GetInt32() : 0,
            MaxLength = e.TryGetProperty("maxLength", out var ml) ? ml.GetInt32() : null,
            Default = def,
            Generated = e.TryGetProperty("generated", out var g) && g.GetBoolean(),
            Group = kind == OptionKind.Server
                ? (e.TryGetProperty("group", out var gr) ? gr.GetString() : null)
                : (e.TryGetProperty("page", out var pg) ? pg.GetString() : null),
            Tr = e.TryGetProperty("tr", out var tr) ? tr.GetString() : null,
        };
    }
}
