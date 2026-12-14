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
    public string? Default { get; init; }
    /// <summary>The game fills this option itself (random seed, ids).</summary>
    public bool Generated { get; init; }
    /// <summary>Group (server) or page (sandbox) in the game's menu; null when the menu does not show it.</summary>
    public string? Group { get; init; }
    /// <summary>Sandbox translation id: Sandbox_&lt;Tr&gt;.</summary>
    public string? Tr { get; init; }

    public string Id => (Kind == OptionKind.Server ? "server:" : "sandbox:") + Key;
}

public sealed record GroupDef(string Id, bool Custom, bool SteamOnly);

public sealed class Schema
{
    public required string GameVersion { get; init; }
    public required IReadOnlyList<GroupDef> ServerGroups { get; init; }
    public required IReadOnlyList<GroupDef> SandboxPages { get; init; }
    public required IReadOnlyList<OptionDef> Server { get; init; }
    public required IReadOnlyList<OptionDef> Sandbox { get; init; }

    private Dictionary<string, OptionDef>? _byId;

    public IEnumerable<OptionDef> All => Server.Concat(Sandbox);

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
