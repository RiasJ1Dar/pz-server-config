using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>Answers the page's requests: {id, method, params} → {id, result} or {id, error}.</summary>
public sealed partial class Bridge
{
    private readonly Window _owner;
    private readonly Settings _settings;
    private Workspace _ws;
    private string _lang;

    public int DirtyCount { get; private set; }
    public bool ForceClose { get; set; }
    public AppTexts Texts { get; private set; }

    public Bridge(CliOptions options, Window owner)
    {
        _owner = owner;
        _settings = Settings.Load();
        _lang = options.Lang ?? _settings.Lang ?? (System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName is "uk" or "ru" ? "uk" : "en");
        if (!AppTexts.Languages.Contains(_lang)) _lang = "en";
        Texts = AppTexts.Load(_lang);
        var profile = options.Profile ?? _settings.Profile;
        if (profile is not null && !Directory.Exists(profile)) profile = null;
        _ws = new Workspace(profile);
        _ws.ServerInstallDir = Launcher.Options(_settings).InstallDir is { Length: > 0 } inst ? inst : null;
        _startServer = options.Server ?? _settings.Server;
        // A profile given on the command line (tests, copies) is not remembered.
        _persist = options.Profile is null;
        (EditorHost, _editorWork) = EmbeddedEditor.Create(_settings);
    }

    private string? _editorWork;

    /// <summary>The world editor embedded in the "World" page; null when there is none. Replaced when its work folder changes.</summary>
    public WorldEditorHost? EditorHost { get; private set; }

    private readonly string? _startServer;
    private readonly object _gate = new();
    private bool _persist;

    public async Task<string> HandleAsync(string json)
    {
        JsonNode? id = null;
        try
        {
            var msg = JsonNode.Parse(json)!.AsObject();
            id = msg["id"]?.DeepClone();
            var method = msg["method"]!.GetValue<string>();
            var p = msg["params"] as JsonObject ?? new JsonObject();
            var result = method switch
            {
                "launchUpdate" => await LaunchUpdateAsync(p),
                "updateCheck" => await UpdateCheckAsync(p),
                "updateApply" => await UpdateApplyAsync(),
                "worldEditorWorkSet" => await WorldEditorWorkSetAsync(p),
                "launchServerUpdate" => await LaunchServerUpdateAsync(p, null),
                "launchServerInstall" => await LaunchServerInstallAsync(p),
                "worldEditorOpen" => await WorldEditorOpenAsync(p),
                "downloadSteamCmd" => await DownloadSteamCmdAsync(),
                "rcon" => await RconStateAsync(p),
                "rconAction" => await RconActionAsync(p),
                "connectCheck" => await ConnectCheckAsync(p),
                "connectFirewall" => await ConnectFirewallAsync(p),
                "connectRouter" => await ConnectRouterAsync(p),
                _ => await Task.Run(() => { lock (_gate) return Dispatch(method, p); }),
            };
            return new JsonObject { ["id"] = id, ["result"] = result }.ToJsonString(Catalog.Json);
        }
        catch (Exception ex)
        {
            return new JsonObject { ["id"] = id, ["error"] = ex.Message }.ToJsonString(Catalog.Json);
        }
    }

    private JsonNode? Dispatch(string method, JsonObject p) => method switch
    {
        "init" => Init(),
        "setLang" => SetLang(p["lang"]!.GetValue<string>()),
        "updateAuto" => UpdateAuto(p),
        "setProfile" => SetProfile(p["dir"]!.GetValue<string>()),
        "pickProfile" => PickProfile(),
        "openFolder" => OpenFolder(p["server"]?.GetValue<string>()),
        "load" => Load(p["server"]!.GetValue<string>()),
        "saves" => SavesNode(),
        "presets" => PresetsNode(p["server"]!.GetValue<string>()),
        "presetPlan" => PresetPlan(p["server"]!.GetValue<string>(), p["id"]!.GetValue<string>()),
        "presetSave" => PresetSave(p["server"]!.GetValue<string>(), p["name"]!.GetValue<string>(), p["overwrite"]?.GetValue<bool>() ?? false, p["values"] as JsonObject),
        "presetDelete" => PresetDelete(p["server"]!.GetValue<string>(), p["id"]!.GetValue<string>()),
        "presetSpawn" => PresetSpawn(p["server"]!.GetValue<string>(), p["id"]!.GetValue<string>()),
        "serverCreate" => ServerCreate(p["name"]!.GetValue<string>()),
        "serverCopy" => ServerCopy(p["from"]!.GetValue<string>(), p["to"]!.GetValue<string>(), p["world"]?.GetValue<bool>() ?? false),
        "serverRename" => ServerRename(p["from"]!.GetValue<string>(), p["to"]!.GetValue<string>()),
        "serverDelete" => ServerDelete(p["name"]!.GetValue<string>(), p["world"]?.GetValue<bool>() ?? false),
        "validate" => Validate(p),
        "save" => Save(p),
        "backups" => ListBackups(p["server"]!.GetValue<string>()),
        "restore" => Restore(p["server"]!.GetValue<string>(), p["id"]!.GetValue<string>()),
        "dirty" => SetDirty(p["count"]!.GetValue<int>()),
        "copy" => Copy(p["text"]!.GetValue<string>()),
        "spawns" => LoadSpawns(p["server"]!.GetValue<string>()),
        "saveSpawns" => SaveSpawns(p),
        "spawnPoints" => SpawnPoints(p),
        "mods" => LoadMods(p["server"]!.GetValue<string>(), p["refresh"]?.GetValue<bool>() ?? false),
        "modsPlan" => PlanMods(p),
        "saveMods" => SaveMods(p),
        "launch" => LaunchState(p["server"]!.GetValue<string>()),
        "launchSet" => LaunchSet(p),
        "pickInstall" => PickInstall(p["server"]!.GetValue<string>()),
        "launchScript" => LaunchScript(p["server"]!.GetValue<string>(), false),
        "launchStart" => LaunchScript(p["server"]!.GetValue<string>(), true),
        "players" => PlayersApi.State(_ws.Open(p["server"]!.GetValue<string>())),
        "playersAction" => PlayersAction(p),
        "rconEnable" => RconEnable(p["server"]!.GetValue<string>()),
        "serverLog" => ServerLogTail(p),
        "openLog" => OpenLog(),
        "worldState" => WorldState(p["server"]!.GetValue<string>()),
        "worldInstall" => WorldInstall(p),
        "worldInstallFrom" => WorldInstallFrom(p),
        "worldEditorWorkPick" => WorldEditorWorkPick(),
        "worldSpawnSet" => WorldSpawnSet(p),
        "worldEnable" => WorldEnable(p),
        "worldAddLift" => WorldAddLift(p["server"]!.GetValue<string>()),
        "worldNewWorld" => WorldNewWorld(p["server"]!.GetValue<string>()),
        "worldCopy" => WorldCopy(p["server"]!.GetValue<string>()),
        "worldRestore" => WorldRestore(p["server"]!.GetValue<string>(), p["id"]!.GetValue<string>()),
        "worldBackupDelete" => WorldBackupDelete(p["server"]!.GetValue<string>(), p["id"]!.GetValue<string>()),
        "backupSpace" => BackupSpaceNode(p["server"]!.GetValue<string>()),
        "deletedRecycle" => new JsonObject { ["count"] = BackupSpace.RecycleDeleted(_ws.ProfileDir) },
        "worldEditorPick" => WorldEditorPick(p["server"]!.GetValue<string>()),
        _ => throw new InvalidOperationException("Unknown method " + method),
    };

    private static JsonNode? ToNode<T>(T value) => JsonSerializer.SerializeToNode(value, Catalog.Json);

    private JsonObject Init() => new()
    {
        ["lang"] = _lang,
        ["langs"] = ToNode(AppTexts.Languages),
        ["texts"] = TextsNode(),
        ["profile"] = _ws.ProfileDir,
        ["defaultProfile"] = GameLocator.DefaultProfileDir,
        ["servers"] = ToNode(_ws.Servers()),
        ["saves"] = SavesNode(),
        ["server"] = _startServer,
        ["gameDir"] = _ws.GameDir,
        ["schemaVersion"] = _ws.Schema.GameVersion,
        ["exe"] = Program.ExePath,
        ["version"] = Program.AppVersion,
    };

    private JsonObject TextsNode() => new()
    {
        ["app"] = Texts.Root["app"]!.DeepClone(),
        ["err"] = Texts.Root["err"]!.DeepClone(),
        ["caps"] = Texts.Root["caps"]?.DeepClone(),
    };

    private JsonObject SetLang(string lang)
    {
        _lang = AppTexts.Languages.Contains(lang) ? lang : "en";
        Texts = AppTexts.Load(_lang);
        _settings.Lang = _lang;
        _settings.Save();
        return new JsonObject { ["lang"] = _lang, ["texts"] = TextsNode() };
    }

    private JsonObject SetProfile(string dir)
    {
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException(dir);
        _ws.SetProfile(dir);
        _persist = true;
        _settings.Profile = dir;
        _settings.Server = null;
        _settings.Save();
        return new JsonObject { ["profile"] = dir, ["servers"] = ToNode(_ws.Servers()), ["saves"] = SavesNode() };
    }

    // ---------- sandbox presets (SandboxPresets) ----------

    private T Preset<T>(Func<T> f)
    {
        try { return f(); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("preset.", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(Texts.Error(new ValueError(ex.Message)), ex);
        }
    }

    private JsonObject PresetsNode(string server)
    {
        var cfg = _ws.Open(server);
        var tr = _ws.TranslationsFor(cfg, Texts.GameLang);
        return new JsonObject
        {
            ["dir"] = SandboxPresets.UserDir(cfg.ProfileDir),
            ["presets"] = new JsonArray(SandboxPresets.List(cfg.ProfileDir, _ws.GameDir).Select(x => (JsonNode)new JsonObject
            {
                ["id"] = x.Id, ["name"] = x.Name, ["game"] = x.Game, ["path"] = x.Path, ["challenge"] = x.Challenge,
                ["spawn"] = x.Spawn is { } sp ? new JsonObject { ["x"] = sp.X, ["y"] = sp.Y, ["z"] = sp.Z } : null,
                ["title"] = x.TextKey is { } k ? tr.GetExact(k, Texts.GameLang) ?? tr.Get(k, Texts.GameLang) ?? x.Name : x.Name,
            }).ToArray()),
        };
    }

    /// <summary>What applying a preset changes, against the values in the files: only the options that would change.</summary>
    private JsonObject PresetPlan(string server, string id) => Preset(() =>
    {
        var cfg = _ws.Open(server);
        var schema = _ws.SchemaFor(cfg);
        var plan = SandboxPresets.Plan(SandboxPresets.Find(cfg.ProfileDir, _ws.GameDir, id), schema);
        var changes = new JsonArray(SandboxPresets.Diff(cfg, schema, plan)
            .Select(c => (JsonNode)new JsonObject { ["id"] = schema.Find(OptionKind.Sandbox, c.Key)!.Id, ["value"] = c.Value }).ToArray());
        return new JsonObject
        {
            ["changes"] = changes,
            ["unknown"] = new JsonArray(plan.Unknown.Select(k => (JsonNode)k).ToArray()),
            ["invalid"] = new JsonArray(plan.Invalid.Select(k => (JsonNode)k).ToArray()),
        };
    });

    /// <summary>Saves the world options as a preset of the game: values = the unsaved ones from the window, the rest as in the files.</summary>
    private JsonObject PresetSave(string server, string name, bool overwrite, JsonObject? values) => Preset(() =>
    {
        var cfg = _ws.Open(server);
        var schema = _ws.SchemaFor(cfg);
        string? Value(OptionDef o) => values?[o.Key]?.GetValue<string>() ?? cfg.GetFileValue(o);
        var path = SandboxPresets.Save(cfg.ProfileDir, name.Trim(), schema, Value, overwrite);
        var o = PresetsNode(server);
        o["saved"] = path;
        return o;
    });

    /// <summary>A challenge's spawn point becomes the server's only spawn region, the way the game spawns a challenge's player.</summary>
    private JsonObject PresetSpawn(string server, string id) => Preset(() =>
    {
        var cfg = _ws.Open(server);
        var p = SandboxPresets.Find(cfg.ProfileDir, _ws.GameDir, id);
        var title = p.TextKey is { } k ? _ws.TranslationsFor(cfg, Texts.GameLang).Get(k, Texts.GameLang) ?? p.Name : p.Name;
        var r = SandboxPresets.SetSpawn(cfg, p, title);
        return new JsonObject { ["ok"] = r.Ok, ["backup"] = r.BackupDir };
    });

    private JsonObject PresetDelete(string server, string id) => Preset(() =>
    {
        var cfg = _ws.Open(server);
        var moved = SandboxPresets.Delete(cfg.ProfileDir, _ws.GameDir, id);
        var o = PresetsNode(server);
        o["movedTo"] = moved;
        return o;
    });

    // ---------- servers: new, copy, rename, delete (ServerManage) ----------

    private T Manage<T>(Func<T> f)
    {
        try { return f(); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("server.", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(Texts.Error(new ValueError(ex.Message)), ex);
        }
    }

    private JsonObject Servers(string pick, JsonObject? extra = null)
    {
        if (_persist) { _settings.Server = pick; _settings.Save(); }
        var o = extra ?? new JsonObject();
        o["servers"] = ToNode(_ws.Servers());
        o["server"] = pick;
        return o;
    }

    private JsonObject ServerCreate(string name) => Manage(() =>
    {
        ServerManage.Create(_ws.ProfileDir, name, _ws.Schema, _ws.GameDir);
        return Servers(name);
    });

    private JsonObject ServerCopy(string from, string to, bool world) => Manage(() =>
    {
        ServerManage.Copy(_ws.ProfileDir, from, to, world);
        return Servers(to);
    });

    private JsonObject ServerRename(string from, string to) => Manage(() =>
    {
        var backup = ServerManage.Rename(_ws.ProfileDir, from, to);
        return Servers(to, new JsonObject { ["renamed"] = to, ["backup"] = backup });
    });

    private JsonObject ServerDelete(string name, bool world) => Manage(() =>
    {
        var dir = ServerManage.Delete(_ws.ProfileDir, name, world);
        var left = _ws.Servers();
        return Servers(left.FirstOrDefault() ?? "", new JsonObject { ["dir"] = dir });
    });

    /// <summary>The profile's single-player saves for the switch "Server / Single player", the most recently played first.</summary>
    private JsonArray SavesNode() => new(SaveGames.List(_ws.ProfileDir).Select(g => (JsonNode)new JsonObject
    {
        ["id"] = g.Id,
        ["mode"] = g.Mode,
        ["name"] = g.Name,
        ["lastPlayed"] = g.LastPlayed.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
    }).ToArray());

    private string SaveText(string? message) =>
        message is not null && message.StartsWith("save.", StringComparison.Ordinal) ? Texts.Error(new ValueError(message)) : message ?? "";

    private JsonObject PickProfile()
    {
        string? chosen = null;
        _owner.Dispatcher.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = Texts.App("profile"),
                InitialDirectory = Directory.Exists(_ws.ProfileDir) ? _ws.ProfileDir : null,
            };
            if (dlg.ShowDialog(_owner) == true) chosen = dlg.FolderName;
        });
        if (chosen is null) return new JsonObject { ["profile"] = _ws.ProfileDir, ["servers"] = ToNode(_ws.Servers()), ["cancelled"] = true };
        return SetProfile(chosen);
    }

    /// <summary>The end of &lt;profile&gt;\server-console.txt: all entries, errors, or problems that point at a mod.</summary>
    private JsonNode? ServerLogTail(JsonObject p)
    {
        var filter = (p["filter"]?.GetValue<string>()) switch { "errors" => LogFilter.Errors, "mods" => LogFilter.Mods, _ => LogFilter.All };
        return ToNode(ServerLog.Tail(_ws.ProfileDir, Math.Clamp(p["max"]?.GetValue<int>() ?? 300, 10, 2000), filter));
    }

    private JsonNode? OpenLog()
    {
        var path = ServerLog.PathOf(_ws.ProfileDir);
        if (File.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        return null;
    }

    private JsonNode? OpenFolder(string? server)
    {
        if (SaveGames.IsId(server) && SaveGames.Open(_ws.ProfileDir, server!) is { } save)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{save.SandPath}\"") { UseShellExecute = true });
            return null;
        }
        var dir = Path.Combine(_ws.ProfileDir, "Server");
        if (!Directory.Exists(dir)) dir = _ws.ProfileDir;
        if (server is not null && ServerConfig.IsValidServerName(server) && File.Exists(Path.Combine(dir, server + ".ini")))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Path.Combine(dir, server + ".ini")}\"") { UseShellExecute = true });
        else
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        return null;
    }

    private JsonObject Load(string server)
    {
        var cfg = _ws.Open(server);
        if (_persist)
        {
            _settings.Server = server;
            _settings.Profile = _ws.ProfileDir;
            _settings.Save();
        }
        var cat = _ws.CatalogFor(cfg, _lang);
        var views = cat.Views(cfg);
        // A single-player save has only the world's (sandbox) options.
        if (cfg.Save is not null) views = views.Where(v => v.Kind == "sandbox").ToList();
        return new JsonObject
        {
            ["server"] = server,
            ["options"] = ToNode(views),
            ["sections"] = ToNode(cat.Sections(views)),
            ["files"] = new JsonObject
            {
                ["ini"] = cfg.IniPath,
                ["sandbox"] = cfg.SandboxPath,
                ["iniExists"] = cfg.IniExists,
                ["sandboxExists"] = cfg.SandboxExists,
                ["sandboxError"] = cfg.SandboxError is null ? null : SaveText(cfg.SandboxError),
            },
            ["save"] = cfg.Save is not { } g ? null : new JsonObject
            {
                ["mode"] = g.Mode,
                ["name"] = g.Name,
                ["dir"] = g.Dir,
                ["lastPlayed"] = g.LastPlayed.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                ["mods"] = new JsonArray(g.Mods.Select(m => (JsonNode)m).ToArray()),
                ["preset"] = cfg.SandBin?.Preset,
                ["gameRunning"] = SaveGames.GameRunning(_ws.ProfileDir).Count > 0,
            },
            ["gameFound"] = cat.Game.HasGame,
        };
    }

    private JsonObject Validate(JsonObject p)
    {
        var kind = p["kind"]!.GetValue<string>() == "sandbox" ? OptionKind.Sandbox : OptionKind.Server;
        var cfg = p["server"]?.GetValue<string>() is { Length: > 0 } sv ? _ws.Open(sv) : null;
        var def = _ws.SchemaFor(cfg).Find(kind, p["key"]!.GetValue<string>()) ?? throw new InvalidOperationException("Unknown option");
        var err = Values.Validate(def, p["value"]?.GetValue<string>() ?? "", out var norm);
        return new JsonObject { ["ok"] = err is null, ["message"] = err is null ? null : Texts.Error(err), ["normalized"] = norm };
    }

    private JsonObject Save(JsonObject p)
    {
        var server = p["server"]!.GetValue<string>();
        var cfg = _ws.Open(server);
        var changes = p["changes"]!.AsArray().Select(c => new OptionChange(
            c!["kind"]!.GetValue<string>() == "sandbox" ? OptionKind.Sandbox : OptionKind.Server,
            c["key"]!.GetValue<string>(),
            c["value"]?.GetValue<string>() ?? "")).ToList();
        var r = cfg.Apply(_ws.SchemaFor(cfg), changes);
        var res = new JsonObject
        {
            ["ok"] = r.Ok,
            ["written"] = r.Written,
            ["backup"] = r.BackupDir,
            ["errors"] = new JsonArray(r.Errors.Select(e => (JsonNode)new JsonObject
            {
                ["id"] = (e.Kind == OptionKind.Server ? "server:" : "sandbox:") + e.Key,
                ["message"] = Texts.Error(e.Error),
            }).ToArray()),
        };
        // An error about the whole file (the game is open, map_sand.bin unreadable), not one option.
        if (r.Errors.FirstOrDefault(e => e.Key.Length == 0) is { } whole) res["message"] = Texts.Error(whole.Error);
        if (r.Ok) res["state"] = Load(server);
        return res;
    }

    private JsonNode? ListBackups(string server) => ToNode(Backups.List(_ws.Open(server))
        .Select(b => new { b.Id, b.Dir, Time = b.Time.ToString("yyyy-MM-dd HH:mm:ss"), b.Reason, b.Files }));

    private JsonObject Restore(string server, string id)
    {
        var cfg = _ws.Open(server);
        string before;
        try { before = Backups.Restore(cfg, id); }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(SaveText(ex.Message), ex); }
        return new JsonObject { ["before"] = before, ["state"] = Load(server) };
    }

    private MapPyramid? _pyramid;

    /// <summary>A tile of the world picture for the map page (served as https://pzcfg.app/map/…).</summary>
    public byte[]? Tile(int level, int x, int y) => _pyramid?.Tile(level, x, y);

    private JsonNode? LoadSpawns(string server)
    {
        var cfg = _ws.Open(server);
        _pyramid = _ws.PyramidFor(cfg);
        var lots = _ws.LotsFor(cfg);
        lock (_lotTiles)
        {
            if (!ReferenceEquals(lots, _lots)) { _lotTiles.Clear(); _packs = null; }
            _lots = lots;
            _packFiles = TexturePacks.FilesFor(_ws.GameDir, _ws.ModsFor(cfg));
            _erosionIni = Path.Combine(cfg.ProfileDir, "Saves", "Multiplayer", cfg.Name, "erosion.ini");
        }
        var node = ToNode(SpawnApi.State(_ws, cfg, _lang));
        if (node is JsonObject o)
        {
            o["lots"] = lots.Folders.Count > 0;
            o["mapTypes"] = new JsonArray(MapView.Legend(_lang).Select(l => (JsonNode)new JsonObject
            {
                ["label"] = l.Label, ["color"] = "#" + l.Rgb.ToString("x6", System.Globalization.CultureInfo.InvariantCulture),
            }).ToArray());
        }
        return node;
    }

    private MapLots? _lots;
    private List<string>? _packFiles;
    private TexturePacks? _packs;
    private string? _erosionIni;
    private readonly Dictionary<(string, int, int), byte[]?> _lotTiles = [];

    /// <summary>A cell of the detailed top-down map (served as https://pzcfg.app/lots/&lt;style&gt;/&lt;cx&gt;/&lt;cy&gt;.png).</summary>
    public byte[]? LotTile(string style, int cx, int cy)
    {
        MapLots? lots;
        lock (_lotTiles)
        {
            lots = _lots;
            if (lots is null) return null;
            if (_lotTiles.TryGetValue((style, cx, cy), out var hit)) return hit;
        }
        var px = LotMap.Cell(lots, cx, cy, style == LotMap.ByType ? LotMap.ByType : LotMap.Plain);
        var png = px is null ? null : Png.Encode(px, LotHeader.CellSize, LotHeader.CellSize);
        lock (_lotTiles)
        {
            if (!ReferenceEquals(lots, _lots)) return png;
            if (_lotTiles.Count > 1500) _lotTiles.Clear();
            _lotTiles[(style, cx, cy)] = png;
        }
        return png;
    }

    /// <summary>
    /// The isometric picture of an area (served as https://pzcfg.app/iso.png?q=…), q = JSON
    /// {x, y, w, h, z0, z1, title, marks: [{x, y, label, color, w, h, z}]}.
    /// </summary>
    public byte[]? IsoPng(string query)
    {
        MapLots? lots;
        TexturePacks? packs;
        string? erosionIni;
        lock (_lotTiles)
        {
            erosionIni = _erosionIni;
            lots = _lots;
            if (lots is null || _packFiles is null) return null;
            packs = _packs ??= new TexturePacks(_packFiles);
        }
        var q = JsonNode.Parse(query) as JsonObject ?? throw new FormatException("bad query");
        int I(string k, int d) => q[k] is JsonValue v && v.TryGetValue<int>(out var n) ? n : d;
        var marks = (q["marks"] as JsonArray ?? []).OfType<JsonObject>().Select(m => new MapMark(
            m["x"]!.GetValue<int>(), m["y"]!.GetValue<int>(), m["label"]?.GetValue<string>(), m["color"]?.GetValue<string>() ?? "#ffd84a",
            Math.Max(1, m["w"]?.GetValue<int>() ?? 1), Math.Max(1, m["h"]?.GetValue<int>() ?? 1), m["z"]?.GetValue<int>() ?? 0)).ToList();
        var w = Math.Clamp(I("w", 100), 1, IsoScene.MaxSide);
        var h = Math.Clamp(I("h", 100), 1, IsoScene.MaxSide);
        var scene = IsoScene.Build(lots, packs, I("x", 0), I("y", 0), w, h, I("z0", 0), I("z1", 0), null, marks, Erosion.ForGame(_ws.GameDir, erosionIni));
        return IsoPicture.Render(scene, q["title"]?.GetValue<string>());
    }

    /// <summary>Points of map regions (file=) not yet in the regions file, so the map can show them before saving.</summary>
    private JsonObject SpawnPoints(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        var mods = _ws.ModsFor(cfg);
        var res = new JsonObject();
        foreach (var f in p["files"]!.AsArray().Select(n => n!.GetValue<string>()).Distinct().Take(200))
        {
            var r = new SpawnRegion { Name = f, File = f };
            var path = Spawns.ResolveGameFile(f, _ws.GameDir, mods);
            r.Source = path ?? f;
            if (path is null || !File.Exists(path)) r.Error = "notFound";
            else
            {
                try { r.Professions = Spawns.ReadPoints(File.ReadAllText(path)); }
                catch (Exception ex) when (ex is MoonSharp.Interpreter.InterpreterException or FormatException) { r.Error = ex.Message; }
            }
            res[f] = ToNode(SpawnApi.View(r, true));
        }
        return res;
    }

    private JsonObject SaveSpawns(JsonObject p)
    {
        var server = p["server"]!.GetValue<string>();
        var cfg = _ws.Open(server);
        var input = p["regions"].Deserialize<List<SpawnRegionInput>>(Catalog.Json) ?? [];
        var current = Spawns.Load(cfg, _ws.GameDir, _ws.ModsFor(cfg));
        var r = Spawns.Save(cfg, SpawnApi.FromInput(cfg, input, current));
        var res = new JsonObject
        {
            ["ok"] = r.Ok,
            ["backup"] = r.BackupDir,
            ["written"] = ToNode(r.Written),
            ["errors"] = new JsonArray(r.Errors.Select(e => (JsonNode)new JsonObject
            {
                ["region"] = e.Region,
                ["message"] = Texts.Error(new ValueError(e.Code, e.Args.Select(a => Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture) ?? "").ToArray())),
            }).ToArray()),
        };
        if (r.Ok) res["state"] = LoadSpawns(server);
        return res;
    }

    private JsonNode? LoadMods(string server, bool refresh) => ToNode(ModsApi.State(_ws, _ws.Open(server), Texts, refresh));

    private static List<string> Ids(JsonObject p) => p["mods"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();

    private JsonNode? PlanMods(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        return ToNode(ModsApi.View(ModsApi.Plan(_ws, cfg, Ids(p)), Texts));
    }

    private JsonObject SaveMods(JsonObject p)
    {
        var server = p["server"]!.GetValue<string>();
        var cfg = _ws.Open(server);
        var plan = ModsApi.Plan(_ws, cfg, Ids(p));
        var r = ServerMods.Apply(cfg, _ws.Schema, plan, _ws.AllMods(), _ws.GameDir, p["copy"]?.GetValue<bool>() ?? true);
        var res = new JsonObject
        {
            ["ok"] = r.Ok,
            ["error"] = r.Error is null ? null : Texts.Error(new ValueError(r.Error)),
            ["backup"] = r.BackupDir,
            ["copied"] = ToNode(r.Copied),
            ["spawnsChanged"] = r.SpawnsChanged,
            ["plan"] = ToNode(ModsApi.View(r.Plan, Texts)),
        };
        if (r.Ok) res["state"] = LoadMods(server, r.Copied.Count > 0);
        return res;
    }

    /// <summary>Sends {event, ...} to the page (log lines of a running update).</summary>
    public Action<string>? Push { get; set; }

    private bool _updating;

    private JsonObject LaunchState(string server)
    {
        var cfg = _ws.Open(server);
        var o = Launcher.Options(_settings);
        var script = Launcher.ScriptPath(_ws.ProfileDir, server);
        return new JsonObject
        {
            ["server"] = server,
            ["install"] = o.InstallDir,
            ["installOk"] = DedicatedServer.IsInstall(o.InstallDir),
            ["installCustom"] = _settings.ServerInstall is not null,
            ["steamCmd"] = o.SteamCmd,
            ["steamCmdDir"] = DedicatedServer.DefaultSteamCmdDir,
            ["updateMods"] = o.UpdateMods,
            ["updateServer"] = o.UpdateServer,
            ["game"] = ToNode(ServerInstall.Game(_ws.GameDir)),
            ["serverInfo"] = ToNode(ServerInstall.Server(o.InstallDir)),
            ["steam"] = o.Steam,
            ["memoryGb"] = o.MemoryGb,
            ["memoryDefault"] = DedicatedServer.DefaultMemoryGb(),
            ["workshop"] = ToNode(DedicatedServer.WorkshopIds(cfg)),
            ["workshopDir"] = o.InstallDir.Length > 0 ? DedicatedServer.WorkshopContentDir(o.InstallDir) : null,
            ["present"] = ToNode(o.InstallDir.Length == 0 ? [] : DedicatedServer.WorkshopIds(cfg)
                .Where(id => Directory.Exists(Path.Combine(DedicatedServer.WorkshopContentDir(o.InstallDir), id))).ToList()),
            ["script"] = script,
            ["scriptExists"] = File.Exists(script),
            ["restart"] = _settings.Restarts?.GetValueOrDefault(server) is { } rp ? ToNode(rp) : null,
            ["rcon"] = RconApi.Settings(cfg).Password.Length > 0,
            ["updating"] = _updating,
        };
    }

    private JsonObject LaunchSet(JsonObject p)
    {
        if (p.ContainsKey("install")) _settings.ServerInstall = p["install"]?.GetValue<string>() is { Length: > 0 } s ? s : null;
        if (p.ContainsKey("steamCmd")) _settings.SteamCmd = p["steamCmd"]?.GetValue<string>() is { Length: > 0 } c ? c : null;
        if (p["updateMods"] is { } u) _settings.UpdateMods = u.GetValue<bool>();
        if (p["updateServer"] is { } us) _settings.UpdateServer = us.GetValue<bool>();
        if (p["steam"] is { } st) _settings.SteamMode = st.GetValue<bool>();
        if (p.ContainsKey("memoryGb")) _settings.MemoryGb = p["memoryGb"]?.GetValue<int>();
        if (p.ContainsKey("restart")) SetRestart(p["server"]!.GetValue<string>(), p["restart"] as JsonObject);
        _settings.Save();
        _ws.ServerInstallDir = Launcher.Options(_settings).InstallDir is { Length: > 0 } inst ? inst : null;
        return LaunchState(p["server"]!.GetValue<string>());
    }

    /// <summary>Sets or (null) clears a server's restart schedule; the helper talks over RCON, so the server gets an RCON password.</summary>
    private void SetRestart(string server, JsonObject? plan)
    {
        _settings.Restarts ??= new Dictionary<string, RestartPlan>(StringComparer.OrdinalIgnoreCase);
        if (plan is null) { _settings.Restarts.Remove(server); return; }
        RestartPlan rp;
        try
        {
            rp = ServerRestart.Normalize(new RestartPlan(
                plan["times"]!.AsArray().Select(n => n!.GetValue<string>()).ToList(),
                plan["warn"]!.AsArray().Select(n => n!.GetValue<int>()).ToList()));
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("restart.", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(Texts.Error(new ValueError(ex.Message)), ex);
        }
        var cfg = _ws.Open(server);
        var r = RconApi.Enable(cfg, _ws.SchemaFor(cfg));
        if (!r.Ok) throw new InvalidOperationException(string.Join("; ", r.Errors.Select(e => Texts.Error(e.Error))));
        _settings.Restarts[server] = rp;
    }

    private JsonObject PickInstall(string server)
    {
        string? chosen = null;
        _owner.Dispatcher.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Texts.App("launchPickInstall") };
            if (dlg.ShowDialog(_owner) == true) chosen = dlg.FolderName;
        });
        if (chosen is null) return LaunchState(server);
        if (!DedicatedServer.IsInstall(chosen)) throw new InvalidOperationException(Texts.App("launchNotInstall"));
        return LaunchSet(new JsonObject { ["server"] = server, ["install"] = chosen });
    }

    private JsonObject LaunchScript(string server, bool start)
    {
        var o = Launcher.Options(_settings, server: server);
        var path = start ? Launcher.Start(_ws.ProfileDir, server, o) : Launcher.WriteScript(_ws.ProfileDir, server, o);
        var res = LaunchState(server);
        res["written"] = path;
        return res;
    }

    private async Task<JsonNode?> DownloadSteamCmdAsync()
    {
        var exe = await DedicatedServer.DownloadSteamCmdAsync(DedicatedServer.DefaultSteamCmdDir);
        lock (_gate)
        {
            _settings.SteamCmd = exe;
            _settings.Save();
        }
        return new JsonObject { ["steamCmd"] = exe };
    }

    private async Task<JsonNode?> LaunchUpdateAsync(JsonObject p)
    {
        var server = p["server"]!.GetValue<string>();
        ServerConfig cfg;
        LaunchOptions o;
        string profile;
        lock (_gate)
        {
            if (_updating) throw new InvalidOperationException(Texts.App("launchBusy"));
            cfg = _ws.Open(server);
            o = Launcher.Options(_settings);
            profile = _ws.ProfileDir;
            _updating = true;
        }
        try
        {
            void Log(string line) => Push?.Invoke(new JsonObject { ["event"] = "launchLog", ["text"] = line }.ToJsonString(Catalog.Json));
            var r = await Task.Run(() => Launcher.UpdateAsync(cfg, profile, o, Log));
            lock (_gate)
            {
                _ws.AllMods(refresh: true);
                var res = new JsonObject
                {
                    ["ok"] = r.Ok,
                    ["items"] = ToNode(r.Items),
                    ["synced"] = ToNode(r.Synced),
                    ["exitCode"] = r.ExitCode,
                };
                res["state"] = LaunchState(server);
                return res;
            }
        }
        finally
        {
            lock (_gate) _updating = false;
        }
    }

    /// <summary>Installs the server into a folder the user picks (empty, new, or one steamcmd installed before), then uses it.</summary>
    private async Task<JsonNode?> LaunchServerInstallAsync(JsonObject p)
    {
        string? chosen = null;
        _owner.Dispatcher.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Texts.App("launchInstallPick") };
            if (dlg.ShowDialog(_owner) == true) chosen = dlg.FolderName;
        });
        if (chosen is null) return null;
        if (!ServerInstall.CanInstallInto(chosen))
        {
            // A folder with other files: install into a new folder inside it.
            chosen = Path.Combine(chosen, "PZServer");
            if (!ServerInstall.CanInstallInto(chosen)) throw new InvalidOperationException(Texts.Error(new ValueError("server.folderBusy")));
        }
        if (ServerInstall.Manifest(chosen, DedicatedServer.ServerAppId).SteamLibrary)
            throw new InvalidOperationException(Texts.Error(new ValueError("server.steamLibrary")));
        return await LaunchServerUpdateAsync(p, chosen);
    }

    /// <summary>Installs or updates the dedicated server with steamcmd on the game's branch; log lines go to the page.</summary>
    private async Task<JsonNode?> LaunchServerUpdateAsync(JsonObject p, string? installInto)
    {
        var server = p["server"]!.GetValue<string>();
        LaunchOptions o;
        string? gameDir;
        lock (_gate)
        {
            if (_updating) throw new InvalidOperationException(Texts.App("launchBusy"));
            o = Launcher.Options(_settings);
            gameDir = _ws.GameDir;
            _updating = true;
        }
        var dir = installInto ?? o.InstallDir;
        try
        {
            if (string.IsNullOrEmpty(dir)) throw new InvalidOperationException(Texts.App("launchNotInstall"));
            void Log(string line) => Push?.Invoke(new JsonObject { ["event"] = "launchLog", ["text"] = line }.ToJsonString(Catalog.Json));
            var r = await Task.Run(() => Launcher.UpdateServerAsync(gameDir, dir, o.SteamCmd, Log));
            lock (_gate)
            {
                if (r.Ok && installInto is not null)
                {
                    _settings.ServerInstall = installInto;
                    _settings.Save();
                    _ws.ServerInstallDir = Launcher.Options(_settings).InstallDir is { Length: > 0 } inst ? inst : null;
                }
                return new JsonObject
                {
                    ["ok"] = r.Ok,
                    ["error"] = r.Error is null ? null : Texts.Error(new ValueError(r.Error, r.Detail ?? "")),
                    ["version"] = r.Version,
                    ["state"] = LaunchState(server),
                };
            }
        }
        finally
        {
            lock (_gate) _updating = false;
        }
    }

    // ---------- remote console (RCON) ----------

    private ServerConfig OpenLocked(string server) { lock (_gate) return _ws.Open(server); }

    private string RconError(RconException ex) => Texts.Error(ex.Error);

    /// <summary>Whether the server runs, its RCON settings and, when it answers, who is online.</summary>
    private async Task<JsonNode?> RconStateAsync(JsonObject p)
    {
        var cfg = OpenLocked(p["server"]!.GetValue<string>());
        var (port, pwd) = RconApi.Settings(cfg);
        var running = await Task.Run(() => ServerProcess.Find(cfg.ProfileDir, cfg.Name));
        var host = running.Count > 0 ? await Task.Run(() => ServerProcess.HostPlayer(cfg.ProfileDir, cfg.Name)) : null;
        var res = new JsonObject
        {
            ["port"] = port,
            ["hasPassword"] = pwd.Length > 0,
            ["running"] = running.Count > 0,
            ["host"] = host,
        };
        if (running.Count > 0 && pwd.Length > 0 && port > 0)
        {
            try
            {
                res["players"] = ToNode(await RconApi.PlayersAsync(cfg));
                res["connected"] = true;
            }
            catch (RconException ex)
            {
                res["connected"] = false;
                res["error"] = RconError(ex);
            }
        }
        return res;
    }

    private async Task<JsonNode?> RconActionAsync(JsonObject p)
    {
        var cfg = OpenLocked(p["server"]!.GetValue<string>());
        var action = p["action"]!.GetValue<string>();
        try
        {
            var command = action == "raw"
                ? (p["command"]?.GetValue<string>() ?? "").Trim().TrimStart('/')
                : RconApi.Command(action, p["user"]?.GetValue<string>(), p["text"]?.GetValue<string>());
            if (command.Length == 0) throw new RconException("rcon.empty");
            await Task.Run(() => RconApi.CheckAction(cfg, action, p["user"]?.GetValue<string>()));
            var reply = Translations.Clean(await RconApi.RunAsync(cfg, command));
            var refused = RconApi.ReplyError(action, reply);
            return new JsonObject { ["command"] = command, ["reply"] = reply, ["error"] = refused is null ? null : Texts.Error(new ValueError(refused, p["user"]?.GetValue<string>() ?? "")) };
        }
        catch (RconException ex)
        {
            throw new InvalidOperationException(RconError(ex));
        }
    }

    private JsonObject RconEnable(string server)
    {
        var cfg = _ws.Open(server);
        var r = RconApi.Enable(cfg, _ws.SchemaFor(cfg));
        if (!r.Ok) throw new InvalidOperationException(string.Join("; ", r.Errors.Select(e => Texts.Error(e.Error))));
        return new JsonObject { ["ok"] = true, ["backup"] = r.BackupDir, ["running"] = ServerProcess.Find(cfg.ProfileDir, cfg.Name).Count > 0 };
    }

    private JsonObject PlayersAction(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        try
        {
            var backup = PlayersApi.Apply(cfg, p["action"]!.GetValue<string>(), p);
            return new JsonObject { ["ok"] = true, ["backup"] = backup, ["state"] = PlayersApi.State(cfg) };
        }
        catch (ServerDbException ex)
        {
            throw new InvalidOperationException(Texts.Error(new ValueError(ex.Code, ex.Args)));
        }
    }

    private JsonNode? SetDirty(int count)
    {
        DirtyCount = count;
        return null;
    }

    private JsonNode? Copy(string text)
    {
        _owner.Dispatcher.Invoke(() => Clipboard.SetText(text));
        return null;
    }
}

/// <summary>Small per-user settings in %LOCALAPPDATA%\PzServerConfig\settings.json.</summary>
public sealed class Settings
{
    public string? Lang { get; set; }
    public string? Profile { get; set; }
    public string? Server { get; set; }
    /// <summary>Dedicated server folder used by "Start"; null = found in a Steam library.</summary>
    public string? ServerInstall { get; set; }
    public string? SteamCmd { get; set; }
    public bool? UpdateMods { get; set; }
    public bool? UpdateServer { get; set; }
    public bool? SteamMode { get; set; }
    public int? MemoryGb { get; set; }
    /// <summary>Scheduled restarts per server name (the start script of that server runs the helper).</summary>
    public Dictionary<string, RestartPlan>? Restarts { get; set; }
    /// <summary>The world editor's folder (worldeditor.py); null = found next to this app's "apps" folder.</summary>
    public string? WorldEditorDir { get; set; }
    /// <summary>The embedded world editor's work folder (PZWE_ZOMBOID_ROOT); null = found (see EmbeddedEditor.WorkDir).</summary>
    public string? WorldEditorWork { get; set; }
    /// <summary>Look for a new version of this app at start (once a day); null = yes.</summary>
    public bool? UpdateCheck { get; set; }
    public DateTime? UpdateCheckedAt { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PzServerConfig", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
        }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (IOException)
        {
        }
    }
}
