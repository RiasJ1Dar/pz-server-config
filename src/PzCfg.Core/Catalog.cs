using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PzCfg.Core;

/// <summary>This program's own texts (i18n/&lt;lang&gt;.json): interface strings, server option names, missing descriptions.</summary>
public sealed class AppTexts
{
    public string Lang { get; }
    public string GameLang { get; }
    public JsonObject Root { get; }

    private AppTexts(string lang, JsonObject root)
    {
        Lang = lang;
        Root = root;
        GameLang = root["gameLang"]?.GetValue<string>() ?? "EN";
    }

    public static IReadOnlyList<string> Languages { get; } = ["uk", "en"];

    public static AppTexts Load(string lang)
    {
        if (!Languages.Contains(lang)) lang = "en";
        using var s = typeof(AppTexts).Assembly.GetManifestResourceStream($"i18n.{lang}.json")
            ?? throw new InvalidOperationException($"i18n {lang} missing");
        var en = lang == "en" ? null : Load("en");
        var root = JsonNode.Parse(s)!.AsObject();
        if (en is not null) Merge(root, en.Root);
        return new AppTexts(lang, root);
    }

    /// <summary>Fills keys missing in <paramref name="target"/> from <paramref name="fallback"/>.</summary>
    private static void Merge(JsonObject target, JsonObject fallback)
    {
        foreach (var (k, v) in fallback)
        {
            if (v is null) continue;
            if (!target.ContainsKey(k)) target[k] = v.DeepClone();
            else if (target[k] is JsonObject to && v is JsonObject fo) Merge(to, fo);
        }
    }

    public string? Get(string section, string key) => Root[section]?[key]?.GetValue<string>();

    public string App(string key, params object[] args)
    {
        var s = Get("app", key) ?? key;
        return args.Length == 0 ? s : string.Format(CultureInfo.InvariantCulture, s, args);
    }

    public string Error(ValueError e) =>
        string.Format(CultureInfo.InvariantCulture, Get("err", e.Code.StartsWith("err.", StringComparison.Ordinal) ? e.Code[4..] : e.Code) ?? e.Code, e.Args);

    public string[]? Enum(string id) => Root["enums"]?[id]?.AsArray().Select(n => n!.GetValue<string>()).ToArray();
}

/// <summary>One option, ready for display: definition, texts in one language, and the value in the file.</summary>
public sealed record OptionView(
    string Id,
    string Kind,
    string Key,
    string Type,
    string Name,
    string? Description,
    string? DescriptionSource,
    string Section,
    bool InGameMenu,
    double? Min,
    double? Max,
    int Count,
    int? MaxLength,
    string? Default,
    bool Generated,
    IReadOnlyList<string>? EnumLabels,
    string? Value,
    string Status,
    string? Lock = null,
    string? Mod = null);

/// <summary>A page of the sidebar; Kind is server, sandbox or mods (a page a mod adds to SandboxVars.lua).</summary>
public sealed record SectionView(string Id, string Kind, string Name, int Count, bool SteamOnly, string? Mod = null);

/// <summary>Builds the option list for the window and the MCP tools.</summary>
public sealed class Catalog
{
    public Schema Schema { get; }
    public Translations Game { get; }
    public AppTexts Texts { get; }

    public Catalog(Schema schema, Translations game, AppTexts texts)
    {
        Schema = schema;
        Game = game;
        Texts = texts;
    }

    /// <summary>
    /// Server options locked in the simple mode, with the reason: a wrong value can keep the server from starting,
    /// players from joining (net), reset or break the world (world) or hurt performance and protection (tech).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Locks = new Dictionary<string, string>
    {
        ["DefaultPort"] = "net", ["UDPPort"] = "net", ["UPnP"] = "net", ["RCONPort"] = "net", ["server_browser_announced_ip"] = "net",
        ["ServerPlayerID"] = "net", ["PingLimit"] = "net", ["LoginQueueEnabled"] = "net", ["LoginQueueConnectTimeout"] = "net",
        ["DenyLoginOnOverloadedServer"] = "net", ["SteamVAC"] = "net", ["DoLuaChecksum"] = "net",
        ["ResetID"] = "world", ["Seed"] = "world", ["Map"] = "world", ["Mods"] = "world", ["WorkshopItems"] = "world", ["SpawnPoint"] = "world",
        ["MaxPacketsPerSecond"] = "tech", ["SwitchZombiesOwnershipEachUpdate"] = "tech", ["MultiplayerStatisticsPeriod"] = "tech",
        ["ChatStreams"] = "tech", ["ClientCommandFilter"] = "tech", ["BadWordListFile"] = "tech", ["GoodWordListFile"] = "tech",
    };

    private static readonly HashSet<string> ModKeys = ["Mods", "Map", "WorkshopItems"];

    public static string SectionOf(OptionDef d)
    {
        if (d.Group is not null) return (d.Kind == OptionKind.Server ? "server." : "sandbox.") + d.Group;
        if (d.Kind == OptionKind.Server && ModKeys.Contains(d.Key)) return "server._mods";
        if (d.Kind == OptionKind.Server && d.Key.StartsWith("AntiCheat", StringComparison.Ordinal)) return "server._anticheat";
        return (d.Kind == OptionKind.Server ? "server." : "sandbox.") + "_hidden";
    }

    public IReadOnlyList<SectionView> Sections(IReadOnlyList<OptionView> options)
    {
        var counts = options.GroupBy(o => o.Section).ToDictionary(g => g.Key, g => g.Count());
        var res = new List<SectionView>();
        void Add(string id, string kind, string name, bool steam, string? mod = null)
        {
            if (counts.TryGetValue(id, out var n) && n > 0) res.Add(new SectionView(id, kind, name, n, steam, mod));
        }
        foreach (var g in Schema.ServerGroups)
            Add("server." + g.Id, "server", GroupName(g.Id), g.SteamOnly);
        Add("server._mods", "server", Texts.Get("sections", "_mods")!, false);
        Add("server._anticheat", "server", Texts.Get("sections", "_anticheat")!, false);
        Add("server._hidden", "server", Texts.Get("sections", "_hidden")!, false);
        foreach (var p in Schema.SandboxPages.Where(p => p.ModName is null))
            Add("sandbox." + p.Id, "sandbox", Game.Get("Sandbox_" + p.Id, Texts.GameLang) ?? p.Id, false);
        Add("sandbox._hidden", "sandbox", Texts.Get("sections", "_hidden")!, false);
        foreach (var p in Schema.SandboxPages.Where(p => p.ModName is not null))
            Add("sandbox." + p.Id, "mods",
                p.Id.StartsWith(ModSandbox.NoPagePrefix, StringComparison.Ordinal) ? p.ModName! : Game.Get("Sandbox_" + p.Id, Texts.GameLang) ?? p.Id,
                false, p.ModName);
        return res;
    }

    public string GroupName(string id) =>
        Game.GetExact("UI_ServerSettingGroup_" + id, Texts.GameLang)
        ?? Texts.Get("groups", id)
        ?? Game.Get("UI_ServerSettingGroup_" + id, Texts.GameLang)
        ?? id;

    public OptionView View(OptionDef d, ServerConfig? cfg)
    {
        var gl = Texts.GameLang;
        string name;
        string? desc;
        string? src;
        IReadOnlyList<string>? labels = null;
        if (d.Kind == OptionKind.Server)
        {
            name = Texts.Get("names", d.Key) ?? SplitCamel(d.Key);
            var tip = "UI_ServerOption_" + d.Key + "_tooltip";
            (desc, src) = Game.GetExact(tip, gl) is { } g1 ? (g1, "game")
                : Texts.Get("desc", d.Key) is { } ownDesc ? (ownDesc, "app")
                : Game.Get(tip, gl) is { } g2 ? (g2, "game")
                : (null, null);
            if (d.Type == OptionType.Enum)
            {
                var own = Texts.Enum(d.Key == "BadWordPolicy" ? "BadWordPolicy" : "AntiCheat");
                labels = Enumerable.Range(1, d.Count)
                    .Select(i => (d.Key != "BadWordPolicy" ? Game.GetExact("UI_ServerOption_AntiCheat_option" + i, gl) : null)
                        ?? (own is not null && i <= own.Length ? own[i - 1] : i.ToString(CultureInfo.InvariantCulture)))
                    .ToList();
            }
        }
        else
        {
            var tr = d.Tr ?? d.Key.Split('.')[^1];
            name = (Game.Get("Sandbox_" + tr, gl) ?? SplitCamel(d.Key.Split('.')[^1])).TrimEnd(':', ' ');
            desc = Game.Get("Sandbox_" + tr + "_tooltip", gl) ?? Game.Get("Sandbox_" + tr + "_help", gl);
            src = desc is null ? null : "game";
            if (d.Type == OptionType.Enum)
                labels = Enumerable.Range(1, d.Count)
                    .Select(i => Game.Get("Sandbox_" + (d.ValueTr ?? tr) + "_option" + i, gl) ?? i.ToString(CultureInfo.InvariantCulture))
                    .ToList();
        }
        var value = cfg?.GetFileValue(d);
        var status = cfg is null ? "unknown" : Values.Status(d, value).ToString().ToLowerInvariant();
        var section = SectionOf(d);
        return new OptionView(d.Id, d.Kind == OptionKind.Server ? "server" : "sandbox", d.Key,
            d.Type.ToString().ToLowerInvariant(), name, desc, src, section,
            (d.Group is not null && !d.Group.StartsWith(ModSandbox.NoPagePrefix, StringComparison.Ordinal)) || ModKeys.Contains(d.Key),
            d.Min, d.Max, d.Count, d.MaxLength, d.Default, d.Generated, labels, value, status,
            d.Kind == OptionKind.Server ? Locks.GetValueOrDefault(d.Key) ?? (d.Key.StartsWith("AntiCheat", StringComparison.Ordinal) ? "tech" : null) : null,
            d.ModName);
    }

    public IReadOnlyList<OptionView> Views(ServerConfig? cfg) => Schema.All.Select(d => View(d, cfg)).ToList();

    public static string SplitCamel(string s)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '_') { sb.Append(' '); continue; }
            if (i > 0 && char.IsUpper(c) && (char.IsLower(s[i - 1]) || (i + 1 < s.Length && char.IsLower(s[i + 1]) && char.IsUpper(s[i - 1]))))
                sb.Append(' ');
            sb.Append(c);
        }
        return sb.ToString();
    }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>Everything about the game and the profile, loaded once and shared by the window and MCP.</summary>
public sealed class Workspace
{
    public string ProfileDir { get; private set; }
    /// <summary>The player's own profile (mods enabled in the game's main menu live there); only read.</summary>
    public string PlayerProfileDir { get; set; } = GameLocator.DefaultProfileDir;
    /// <summary>The dedicated server used for starting; its own Workshop downloads count as installed mods.</summary>
    public string? ServerInstallDir { get; set { field = value; _allMods = null; _mods.Clear(); _schemas.Clear(); ClearMaps(); } }
    public string? GameDir { get; }
    public Schema Schema { get; }
    public Version GameVersion { get; }
    private readonly Dictionary<string, Translations> _translations = new();

    public Workspace(string? profileDir = null, string? gameDir = null)
    {
        ProfileDir = profileDir ?? GameLocator.DefaultProfileDir;
        GameDir = gameDir ?? GameLocator.FindGameDir();
        Schema = Schema.LoadBundled().WithGameDefaults(GameDir);
        GameVersion = Version.TryParse(Schema.GameVersion, out var v) ? v : new Version(42, 0);
    }

    public void SetProfile(string dir)
    {
        ProfileDir = dir;
        _translations.Clear();
        _mods.Clear();
        _schemas.Clear();
        ClearMaps();
        _allMods = null;
    }

    /// <summary>Game texts plus those of the server's enabled mods (Mods= in the .ini), in load order.</summary>
    public Translations TranslationsFor(ServerConfig? cfg, string gameLang)
    {
        var modList = cfg?.Ini.Get("Mods") ?? "";
        var cacheKey = gameLang + "|" + modList;
        if (_translations.TryGetValue(cacheKey, out var t)) return t;
        var mods = ModsFor(cfg);
        t = Translations.Load(GameDir, mods, gameLang);
        _translations[cacheKey] = t;
        return t;
    }

    private readonly Dictionary<string, IReadOnlyList<ModInfo>> _mods = new();
    private IReadOnlyList<ModInfo>? _allMods;

    /// <summary>Every installed mod this PC has (Workshop downloads, the profile's mods\ and Workshop\); kept until refresh.</summary>
    public IReadOnlyList<ModInfo> AllMods(bool refresh = false)
    {
        if (_allMods is not null && !refresh) return _allMods;
        try
        {
            _allMods = ModLocator.FindAll(ProfileDir, GameVersion, [PlayerProfileDir],
                ServerInstallDir is null ? null : [DedicatedServer.WorkshopContentDir(ServerInstallDir)]);
        }
        catch (IOException) { _allMods = []; }
        if (refresh) { _mods.Clear(); _schemas.Clear(); ClearMaps(); }
        return _allMods;
    }

    /// <summary>The server's enabled mods (Mods= in the .ini) that are installed, in load order.</summary>
    public IReadOnlyList<ModInfo> ModsFor(ServerConfig? cfg)
    {
        var modList = cfg?.Ini.Get("Mods") ?? "";
        if (_mods.TryGetValue(modList, out var cached)) return cached;
        var ids = modList.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.TrimStart('\\'))
            .ToList();
        IReadOnlyList<ModInfo> mods = [];
        if (ids.Count > 0)
        {
            var all = AllMods();
            mods = ids.Select(id => ServerMods.Find(all, id))
                .Where(m => m is not null)
                .Select(m => m!)
                .ToList();
        }
        _mods[modList] = mods;
        return mods;
    }

    private readonly Dictionary<string, MapLots> _lots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TexturePacks> _packs = new(StringComparer.OrdinalIgnoreCase);

    private void ClearMaps()
    {
        lock (_lots) _lots.Clear();
        lock (_packs) _packs.Clear();
    }

    /// <summary>The compiled map cells of a server's maps (Map= and its mods), kept per Map= and Mods=.</summary>
    public MapLots LotsFor(ServerConfig cfg)
    {
        var key = (cfg.Ini.Get("Map") ?? "") + "|" + (cfg.Ini.Get("Mods") ?? "");
        lock (_lots)
        {
            if (_lots.TryGetValue(key, out var l)) return l;
            return _lots[key] = new MapLots(GameDir, ModsFor(cfg), cfg.Ini.Get("Map"));
        }
    }

    /// <summary>The game's tile packs plus the packs of the server's mods, kept per Mods=.</summary>
    public TexturePacks PacksFor(ServerConfig cfg)
    {
        var key = cfg.Ini.Get("Mods") ?? "";
        lock (_packs)
        {
            if (_packs.TryGetValue(key, out var p)) return p;
            return _packs[key] = new TexturePacks(TexturePacks.FilesFor(GameDir, ModsFor(cfg)));
        }
    }

    /// <summary>
    /// The game's erosion for a server's world: the tables from the game's jar and the seeds of the server's save
    /// (Saves\Multiplayer\&lt;name&gt;\erosion.ini) or, before its first start, the defaults a new save gets.
    /// </summary>
    public Erosion? ErosionFor(ServerConfig cfg) =>
        Erosion.ForGame(GameDir, Path.Combine(cfg.ProfileDir, "Saves", "Multiplayer", cfg.Name, "erosion.ini"));

    private readonly Dictionary<string, MapPyramid?> _pyramids = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The world picture for a server's maps; opened once and kept.</summary>
    public MapPyramid? PyramidFor(ServerConfig cfg)
    {
        foreach (var (path, map) in MapPyramid.Candidates(GameDir, ModsFor(cfg), cfg.Ini.Get("Map")))
        {
            if (!_pyramids.TryGetValue(path, out var p)) _pyramids[path] = p = MapPyramid.TryOpen(path, map);
            if (p is not null) return p;
        }
        return null;
    }

    private readonly Dictionary<string, Schema> _schemas = new();

    /// <summary>The game's options plus those the server's enabled mods add (media\sandbox-options.txt).</summary>
    public Schema SchemaFor(ServerConfig? cfg)
    {
        var key = cfg?.Ini.Get("Mods") ?? "";
        if (_schemas.TryGetValue(key, out var s)) return s;
        s = Schema.WithMods(ModsFor(cfg));
        _schemas[key] = s;
        return s;
    }

    public Catalog CatalogFor(ServerConfig? cfg, string lang)
    {
        var texts = AppTexts.Load(lang);
        return new Catalog(SchemaFor(cfg), TranslationsFor(cfg, texts.GameLang), texts);
    }

    public IReadOnlyList<string> Servers() => ServerConfig.ListServers(ProfileDir);

    public ServerConfig Open(string name) => ServerConfig.Open(ProfileDir, name);
}
