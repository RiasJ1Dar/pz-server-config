using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>
/// The "World" page: the world editor (a separate program) makes basements and map changes as mods; here they go onto
/// the server: copied into the profile's mods folder, turned on in Mods= (with Map= and the Bunker Lift), and a new world.
/// </summary>
public sealed partial class Bridge
{
    private string ProfileModsDir => Path.Combine(_ws.ProfileDir, "mods");

    /// <summary>Where the editor builds its mods: the embedded one's (as it said when it started, else its work folder), or a separate one's.</summary>
    private string? EditorModsDir() =>
        EditorHost is not null
            ? EditorHost.Ready?.ModsDir is { Length: > 0 } m ? m : Path.Combine(_editorWork ?? EmbeddedEditor.WorkDir(_settings), "mods")
            : EditorDir() is { } editor ? WorldEditorApp.ModsDir(editor) : null;

    private string? EditorDir() => WorldEditorApp.Find(_settings.WorldEditorDir, Path.GetDirectoryName(Program.ExePath));

    private string WorldError(InvalidOperationException ex) =>
        ex.Message.StartsWith("world.", StringComparison.Ordinal) || ex.Message.StartsWith("backup.", StringComparison.Ordinal)
            ? Texts.Error(new ValueError(ex.Message)) : ex.Message;

    private static JsonArray BackupsNode(IEnumerable<WorldBackup> list) => new(list.Select(b => (JsonNode)new JsonObject
    {
        ["id"] = b.Id, ["source"] = b.Source, ["time"] = b.Time.ToString("yyyy-MM-dd HH:mm:ss"), ["size"] = b.Size, ["files"] = b.Files, ["path"] = b.Path,
    }).ToArray());

    private JsonObject WorldCopy(string server)
    {
        var cfg = _ws.Open(server);
        try { var b = WorldBackups.Copy(cfg.ProfileDir, cfg.Name); return new JsonObject { ["dir"] = b.Path, ["time"] = b.Time.ToString("yyyy-MM-dd HH:mm:ss") }; }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
    }

    private JsonObject WorldRestore(string server, string id)
    {
        var cfg = _ws.Open(server);
        try { return new JsonObject { ["aside"] = WorldBackups.Restore(cfg.ProfileDir, cfg.Name, id) }; }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
    }

    private JsonObject WorldBackupDelete(string server, string id)
    {
        var cfg = _ws.Open(server);
        try { return new JsonObject { ["path"] = WorldBackups.Delete(cfg.ProfileDir, cfg.Name, id) }; }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
    }

    private JsonObject BackupSpaceNode(string server)
    {
        var s = BackupSpace.Info(_ws.Open(server));
        return new JsonObject
        {
            ["root"] = s.Root, ["total"] = s.Total,
            ["settings"] = s.Settings, ["settingsCount"] = s.SettingsCount,
            ["worlds"] = s.Worlds, ["worldsCount"] = s.WorldsCount,
            ["mods"] = s.Mods, ["modsCount"] = s.ModsCount,
            ["deleted"] = s.Deleted, ["deletedCount"] = s.DeletedCount,
        };
    }

    /// <summary>The embedded editor's points for a mod built before it wrote worlded-spawns.json, by folder and fingerprint.</summary>
    private readonly Dictionary<string, (string Key, List<WorldSpawn> Spawns, int Missing)> _editorSpawns = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Where players can start in a world mod. A mod without worlded-spawns.json gets its points from the embedded editor
    /// (0.5.3+, api/mod_spawns, counted from its Basements.lua) when it runs; else the guessed lift stop or stairs.
    /// Missing: basements the editor found no point in.
    /// </summary>
    private (List<WorldSpawn> Spawns, int Missing) ModSpawns(string dir)
    {
        var own = WorldMods.Spawns(dir);
        if (!own.Any(x => x.Guess) || EditorHost is not { Running: true, Ready: { } ready } host
            || !Version.TryParse(ready.Version, out var v) || v < new Version(0, 5, 3)) return (own, 0);
        var key = WorldMods.Fingerprint(dir);
        if (_editorSpawns.TryGetValue(dir, out var c) && c.Key == key) return (c.Spawns, c.Missing);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            // Bridge calls run on the thread pool (Task.Run in the dispatcher), so waiting here cannot deadlock.
            var j = host.ApiAsync("mod_spawns", new JsonObject { ["dir"] = dir }, null, cts.Token).GetAwaiter().GetResult() as JsonObject;
            if (j is null) return (own, 0);
            var rows = WorldMods.SpawnRows(j, uncheckedIsGuess: true);
            var missing = (j["missing"] as JsonArray)?.Count ?? 0;
            var spawns = rows.Count > 0 ? rows : own;
            _editorSpawns[dir] = (key, spawns, missing);
            return (spawns, missing);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            return (own, 0);
        }
    }

    private JsonObject WorldState(string server)
    {
        var cfg = _ws.Open(server);
        var editor = EditorDir();
        var embedded = EditorHost is not null;
        var srcDir = EditorModsDir();
        var mods = ServerMods.ParseList(cfg.Ini.Get("Mods"));
        var items = ServerMods.ParseList(cfg.Ini.Get("WorkshopItems"), false);
        var src = WorldMods.List(srcDir).ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        var dst = WorldMods.List(ProfileModsDir).ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        var regions = SpawnRegionsOf(cfg);
        var list = new JsonArray();
        foreach (var id in src.Keys.Union(dst.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            src.TryGetValue(id, out var s);
            dst.TryGetValue(id, out var d);
            var m = s ?? d!;
            var linked = s is not null && d is not null && WorldMods.SameFolder(s.Dir, d.Dir);
            var (spawns, missing) = ModSpawns((d ?? s!).Dir);
            list.Add(new JsonObject
            {
                ["id"] = m.Id,
                ["name"] = m.Name,
                ["inEditor"] = s is not null,
                ["built"] = s?.Built ?? d!.Built,
                ["stale"] = s?.Stale ?? false,
                ["maps"] = new JsonArray(m.Maps.Select(x => (JsonNode)x).ToArray()),
                ["lift"] = m.Lift,
                ["basements"] = m.Basements,
                ["installed"] = d is not null,
                ["linked"] = linked,
                // The copy on the server is the one the editor built last.
                ["upToDate"] = d is not null && (s is null || linked || (s.Built && WorldMods.Fingerprint(s.Dir) == WorldMods.Fingerprint(d.Dir))),
                ["inMods"] = mods.Contains(m.Id),
                ["spawns"] = new JsonArray(spawns.Select(x => (JsonNode)new JsonObject { ["x"] = x.X, ["y"] = x.Y, ["z"] = x.Z, ["inside"] = x.Inside, ["guess"] = x.Guess }).ToArray()),
                ["spawnMissing"] = missing,
                // Players start there: the server's only spawn region is this mod's points.
                ["spawnHere"] = spawns.Count > 0 && regions is [{ Inline: true } only]
                    && only.Professions.SelectMany(p => p.Points).ToHashSet().SetEquals(spawns.Select(x => new SpawnPoint(x.X, x.Y, x.Z))),
            });
        }
        return new JsonObject
        {
            ["server"] = server,
            ["editor"] = new JsonObject
            {
                ["dir"] = editor,
                ["modsDir"] = srcDir,
                ["canStart"] = editor is not null && WorldEditorApp.Entry(editor) is not null,
                ["repo"] = WorldEditorApp.Repo,
                ["embedded"] = embedded,
                ["work"] = embedded ? _editorWork : null,
            },
            ["profileMods"] = ProfileModsDir,
            ["mods"] = list,
            ["world"] = ServerWorld.Exists(cfg),
            ["worldDir"] = ServerWorld.SaveDir(cfg),
            ["backups"] = BackupsNode(WorldBackups.List(cfg.ProfileDir, cfg.Name)),
            ["liftMod"] = new JsonObject
            {
                ["id"] = BunkerLift.ModId,
                ["workshopId"] = BunkerLift.WorkshopId,
                ["inMods"] = mods.Contains(BunkerLift.ModId) && items.Contains(BunkerLift.WorkshopId),
            },
        };
    }

    private static List<SpawnRegion> SpawnRegionsOf(ServerConfig cfg)
    {
        try { var f = Spawns.RegionsPath(cfg); return File.Exists(f) ? Spawns.ReadRegions(File.ReadAllText(f)) : []; }
        catch (Exception ex) when (ex is IOException or FormatException or MoonSharp.Interpreter.InterpreterException) { return []; }
    }

    /// <summary>
    /// Players start in this world mod's bunkers: one spawn region named after the mod, its points for "unemployed"
    /// (every profession falls back to it), like a challenge. The old regions file goes to a backup first.
    /// </summary>
    private JsonObject WorldSpawnSet(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        var id = p["mod"]!.GetValue<string>();
        var dir = new[] { ProfileModsDir, EditorModsDir() }.Where(x => x is not null).Select(x => Path.Combine(x!, id))
            .FirstOrDefault(x => WorldMods.Read(x) is not null) ?? throw new InvalidOperationException(Texts.Error(new ValueError("world.notWorldMod")));
        var mod = WorldMods.Read(dir)!;
        var points = ModSpawns(dir).Spawns.Select(x => new SpawnPoint(x.X, x.Y, x.Z)).ToList();
        if (points.Count == 0) throw new InvalidOperationException(Texts.Error(new ValueError("world.noSpawn")));
        var region = new SpawnRegion { Name = mod.Name, Inline = true, Professions = [new SpawnProfession { Name = Spawns.Unemployed, Points = points }] };
        var r = Spawns.Save(cfg, [region]);
        if (!r.Ok) throw new InvalidOperationException(string.Join("; ", r.Errors.Select(e => e.Code)));
        return new JsonObject { ["ok"] = true, ["backup"] = r.BackupDir, ["count"] = points.Count, ["name"] = mod.Name };
    }

    /// <summary>Adds mods to Mods= (their maps go to Map=); with lift, also the Bunker Lift and its Workshop item.</summary>
    private JsonObject AddServerMods(ServerConfig cfg, IReadOnlyList<string> add, bool lift)
    {
        var current = ServerMods.ParseList(cfg.Ini.Get("Mods"));
        var items = ServerMods.ParseList(cfg.Ini.Get("WorkshopItems"), false);
        var wanted = current.Concat(add).Concat(lift ? [BunkerLift.ModId] : []).Distinct(StringComparer.Ordinal).ToList();
        var workshop = lift ? items.Append(BunkerLift.WorkshopId).Distinct().ToList() : items.ToList();
        if (wanted.Count == current.Count && workshop.Count == items.Count) return new JsonObject { ["ok"] = true, ["backup"] = null };
        var all = _ws.AllMods(refresh: true);
        var plan = ServerMods.Plan(all, wanted, cfg.Ini.Get("Map"), string.Join(';', workshop), _ws.GameVersion, _ws.ProfileDir);
        var r = ServerMods.Apply(cfg, _ws.Schema, plan, all, _ws.GameDir, true);
        return new JsonObject
        {
            ["ok"] = r.Ok,
            ["error"] = r.Error is null ? null : Texts.Error(new ValueError(r.Error)),
            ["notes"] = new JsonArray(plan.Notes.Where(n => n.Level == "error").Select(n => (JsonNode)Texts.Error(new ValueError(n.Code, n.Args))).ToArray()),
            ["backup"] = r.BackupDir,
        };
    }

    /// <summary>Copies the editor's built mod onto the server (the old copy is backed up) and turns it on.</summary>
    private JsonObject WorldInstall(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        var id = p["modId"]!.GetValue<string>();
        var mods = EditorModsDir() ?? throw new InvalidOperationException(Texts.Error(new ValueError("world.noEditor")));
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id is "." or "..")
            throw new InvalidOperationException(Texts.Error(new ValueError("world.notWorldMod")));
        var src = Path.Combine(mods, id);
        WorldModInstall w;
        try { w = WorldMods.Install(src, ProfileModsDir, Path.Combine(_ws.ProfileDir, "pzcfg-backups", "_mods")); }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
        var mod = WorldMods.Read(w.Dir)!;
        var res = AddServerMods(cfg, [mod.Id], mod.Lift);
        res["dir"] = w.Dir;
        res["modBackup"] = w.Backup;
        return res;
    }

    /// <summary>
    /// «Put on the server» in the embedded editor: it has built the mod in its mods folder and names it;
    /// the folder is taken only when it really is that mod in the editor's own mods folder.
    /// </summary>
    private JsonObject WorldInstallFrom(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        var src = EditorHost?.ModFolder(p["modId"]?.GetValue<string>(), p["dir"]?.GetValue<string>())
                  ?? throw new InvalidOperationException(Texts.Error(new ValueError("world.notWorldMod")));
        WorldModInstall w;
        try { w = WorldMods.Install(src, ProfileModsDir, Path.Combine(_ws.ProfileDir, "pzcfg-backups", "_mods")); }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
        var mod = WorldMods.Read(w.Dir)!;
        var res = AddServerMods(cfg, [mod.Id], mod.Lift);
        res["dir"] = w.Dir;
        res["modBackup"] = w.Backup;
        res["name"] = mod.Name;
        return res;
    }

    /// <summary>Turns on a world mod that is already in the profile's mods folder.</summary>
    private JsonObject WorldEnable(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        var id = p["modId"]!.GetValue<string>();
        var mod = WorldMods.Read(Path.Combine(ProfileModsDir, id)) ?? throw new InvalidOperationException(Texts.Error(new ValueError("world.notWorldMod")));
        return AddServerMods(cfg, [mod.Id], mod.Lift);
    }

    private JsonObject WorldAddLift(string server) => AddServerMods(_ws.Open(server), [], true);

    private JsonObject WorldNewWorld(string server)
    {
        var cfg = _ws.Open(server);
        try { return new JsonObject { ["dir"] = ServerWorld.MoveToBackup(cfg) }; }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
    }

    /// <summary>Opens the world editor's window, on a project when one is given. An open window is moved there if the editor can (POST /api/goto).</summary>
    private async Task<JsonNode?> WorldEditorOpenAsync(JsonObject p)
    {
        var editor = EditorDir() ?? throw new InvalidOperationException(Texts.Error(new ValueError("world.noEditor")));
        var query = WorldEditorApp.Query(p["modId"]?.GetValue<string>());
        if (await WorldEditorApp.RunningAsync())
        {
            var moved = query.Length > 0 && await GotoAsync(p["modId"]!.GetValue<string>());
            return new JsonObject { ["running"] = true, ["moved"] = moved };
        }
        try { WorldEditorApp.Start(editor, query); }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
        for (var i = 0; i < 60 && !await WorldEditorApp.RunningAsync(); i++) await Task.Delay(250);
        return new JsonObject { ["running"] = await WorldEditorApp.RunningAsync(), ["started"] = true };
    }

    private static async Task<bool> GotoAsync(string modId)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var body = new JsonObject { ["mod"] = modId }.ToJsonString();
            using var r = await http.PostAsync($"http://127.0.0.1:{WorldEditorApp.Port}/api/goto", new StringContent(body, Encoding.UTF8, "application/json"));
            return r.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; }
    }

    /// <summary>The embedded editor's work folder: the user picks it; "mods" means the folder above it.</summary>
    private JsonNode? WorldEditorWorkPick()
    {
        string? chosen = null;
        _owner.Dispatcher.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Texts.App("worldWorkPick"), InitialDirectory = _editorWork ?? "" };
            if (dlg.ShowDialog(_owner) == true) chosen = dlg.FolderName;
        });
        if (chosen is null) return null;
        var (dir, known) = WorldEditorApp.NormalizeWork(chosen);
        return new JsonObject { ["dir"] = dir, ["known"] = known };
    }

    /// <summary>Uses <c>p.dir</c> as the embedded editor's work folder: saved, and the editor restarted there.</summary>
    private async Task<JsonObject> WorldEditorWorkSetAsync(JsonObject p)
    {
        var (dir, known) = WorldEditorApp.NormalizeWork(p["dir"]!.GetValue<string>());
        if (!Directory.Exists(dir)) throw new InvalidOperationException(Texts.Error(new ValueError("world.noWork", dir)));
        _settings.WorldEditorWork = dir;
        _settings.Save();
        var old = EditorHost;
        (EditorHost, _editorWork) = EmbeddedEditor.Create(_settings);
        if (old is not null) await old.DisposeAsync();
        string? modsDir = null;
        if (EditorHost is not null)
        {
            try { modsDir = (await EditorHost.EnsureStartedAsync()).ModsDir; }
            catch (InvalidOperationException ex) { throw new InvalidOperationException(Texts.Error(new ValueError("world.editorFailed", ex.Message)), ex); }
        }
        return new JsonObject { ["dir"] = dir, ["known"] = known, ["work"] = _editorWork, ["modsDir"] = modsDir };
    }

    /// <summary>The user shows where the world editor is (a folder with worldeditor.py).</summary>
    private JsonNode? WorldEditorPick(string server)
    {
        string? chosen = null;
        _owner.Dispatcher.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Texts.App("worldEditorPick") };
            if (dlg.ShowDialog(_owner) == true) chosen = dlg.FolderName;
        });
        if (chosen is null) return null;
        if (!WorldEditorApp.IsEditor(chosen)) throw new InvalidOperationException(Texts.Error(new ValueError("world.notEditor")));
        _settings.WorldEditorDir = chosen;
        _settings.Save();
        return WorldState(server);
    }
}
