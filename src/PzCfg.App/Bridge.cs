using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>Answers the page's requests: {id, method, params} → {id, result} or {id, error}.</summary>
public sealed class Bridge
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
        _startServer = options.Server ?? _settings.Server;
        // A profile given on the command line (tests, copies) is not remembered.
        _persist = options.Profile is null;
    }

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
            var result = await Task.Run(() => { lock (_gate) return Dispatch(method, p); });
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
        "setProfile" => SetProfile(p["dir"]!.GetValue<string>()),
        "pickProfile" => PickProfile(),
        "openFolder" => OpenFolder(p["server"]?.GetValue<string>()),
        "load" => Load(p["server"]!.GetValue<string>()),
        "validate" => Validate(p),
        "save" => Save(p),
        "backups" => ListBackups(p["server"]!.GetValue<string>()),
        "restore" => Restore(p["server"]!.GetValue<string>(), p["id"]!.GetValue<string>()),
        "dirty" => SetDirty(p["count"]!.GetValue<int>()),
        "copy" => Copy(p["text"]!.GetValue<string>()),
        "spawns" => LoadSpawns(p["server"]!.GetValue<string>()),
        "saveSpawns" => SaveSpawns(p),
        "spawnPoints" => SpawnPoints(p),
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
        return new JsonObject { ["profile"] = dir, ["servers"] = ToNode(_ws.Servers()) };
    }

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

    private JsonNode? OpenFolder(string? server)
    {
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
                ["sandboxError"] = cfg.SandboxError,
            },
            ["gameFound"] = cat.Game.HasGame,
        };
    }

    private JsonObject Validate(JsonObject p)
    {
        var kind = p["kind"]!.GetValue<string>() == "sandbox" ? OptionKind.Sandbox : OptionKind.Server;
        var def = _ws.Schema.Find(kind, p["key"]!.GetValue<string>()) ?? throw new InvalidOperationException("Unknown option");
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
        var r = cfg.Apply(_ws.Schema, changes);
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
        if (r.Ok) res["state"] = Load(server);
        return res;
    }

    private JsonNode? ListBackups(string server) => ToNode(Backups.List(_ws.Open(server))
        .Select(b => new { b.Id, b.Dir, Time = b.Time.ToString("yyyy-MM-dd HH:mm:ss"), b.Reason, b.Files }));

    private JsonObject Restore(string server, string id)
    {
        var cfg = _ws.Open(server);
        var before = Backups.Restore(cfg, id);
        return new JsonObject { ["before"] = before, ["state"] = Load(server) };
    }

    private MapPyramid? _pyramid;

    /// <summary>A tile of the world picture for the map page (served as https://pzcfg.app/map/…).</summary>
    public byte[]? Tile(int level, int x, int y) => _pyramid?.Tile(level, x, y);

    private JsonNode? LoadSpawns(string server)
    {
        var cfg = _ws.Open(server);
        _pyramid = _ws.PyramidFor(cfg);
        return ToNode(SpawnApi.State(_ws, cfg, _lang));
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
