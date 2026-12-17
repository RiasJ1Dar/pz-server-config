using System.Text.Json.Nodes;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>PzServerConfig.exe --mcp: an MCP server over stdio with the same core as the window.</summary>
public static class McpMode
{
    public static async Task<int> RunAsync(CliOptions options)
    {
        var builder = Host.CreateApplicationBuilder([]);
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton(new McpContext(options));
        builder.Services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new() { Name = "pz-server-config", Version = Program.AppVersion };
                o.ServerInstructions =
                    "Edits Project Zomboid (Build 42) server settings: <profile>\\Server\\<name>.ini and <name>_SandboxVars.lua. " +
                    "Values are checked like the game checks them, and every save makes a backup first. " +
                    "Changes take effect on the next server start. Use list_servers first, then find options with get_options. " +
                    "Single-player saves: list_servers also lists them with an id \"save:<mode>/<name>\"; pass it as server to get_options, get_option, list_sections, set_options, " +
                    "list_backups and restore_backup to edit that world's options (map_sand.bin; refused while the game is open; they apply when the save is next loaded). " +
                    "Spawn regions and spawn points (<name>_spawnregions.lua, <name>_spawnpoints.lua): get_spawns, set_spawn_regions, set_spawn_points. " +
                    "Coordinates are world squares (x, y) and floor z, the same numbers the game shows on its map. " +
                    "Mods: list_mods shows installed mods, the server's Mods= list and the mods the player enabled in the game; " +
                    "set_server_mods sets the list and fills WorkshopItems=, Map= and mod map spawn regions the way the game does. " +
                    "A separate dedicated server (not one hosted from the game): update_server installs or updates the server itself with steamcmd on the game's Steam branch " +
                    "and reports both versions (players can join only a server of the same version), update_workshop_mods downloads or updates the WorkshopItems= mods with steamcmd, " +
                    "start_server writes a start script (it updates the mods first) and starts the server in its own console window. " +
                    "Mods' own settings (media\\sandbox-options.txt) are options too: list_sections shows them with kind \"mods\". " +
                    "Players, roles and bans (the server's database, only while it is stopped): get_players, edit_player, save_role, delete_role, set_default_role, ban. " +
                    "A running server (dedicated or Host in the game) through RCON: enable_rcon, online_players, rcon (message, kick, save, quit or any admin command). " +
                    "Pictures of the server's world: map_picture (top-down, buildings by type) and place_view (isometric, as the game draws it), both with marks and spawn points.";
            })
            .WithStdioServerTransport()
            .WithTools<PzTools>();
        await builder.Build().RunAsync();
        return 0;
    }
}

public sealed class McpContext
{
    public Workspace Workspace { get; }
    public string Lang { get; }
    public string? DefaultServer { get; }
    /// <summary>--install and --steamcmd given to --mcp: defaults for the dedicated-server tools.</summary>
    public string? Install { get; }
    public string? SteamCmd { get; }
    public object Gate { get; } = new();

    public McpContext(CliOptions o)
    {
        Workspace = new Workspace(o.Profile is not null && Directory.Exists(o.Profile) ? o.Profile : null);
        Install = o.Install;
        SteamCmd = o.SteamCmd;
        if (Launcher.Options(Settings.Load(), o.Install).InstallDir is { Length: > 0 } inst) Workspace.ServerInstallDir = inst;
        Lang = o.Lang is not null && AppTexts.Languages.Contains(o.Lang) ? o.Lang : "en";
        DefaultServer = o.Server;
    }
}

/// <summary>One point for set_spawn_points.</summary>
public sealed record SpawnPointInput(
    [property: Description("World square X")] int X,
    [property: Description("World square Y")] int Y,
    [property: Description("Floor, 0 = ground (basements are negative)")] int Z = 0,
    [property: Description("Profession id, e.g. unemployed, policeofficer; default unemployed (used for every profession that has no points of its own)")] string? Profession = null);

/// <summary>One region for set_spawn_regions.</summary>
public sealed record SpawnRegionEntry(
    [property: Description("Region name shown to players")] string Name,
    [property: Description("A map's points file, e.g. media/maps/Muldraugh, KY/spawnpoints.lua (see available in get_spawns)")] string? File = null,
    [property: Description("A points file in the profile's Server folder, e.g. servertest_spawnpoints.lua; its points are kept")] string? ServerFile = null);

/// <summary>A mark for the map pictures.</summary>
public sealed record MarkInput(
    [property: Description("World square X")] int X,
    [property: Description("World square Y")] int Y,
    [property: Description("Text next to the mark")] string? Label = null,
    [property: Description("CSS colour, e.g. #22c55e; default yellow")] string? Color = null,
    [property: Description("Width in squares: 1 = a point, more = a rectangle")] int W = 1,
    [property: Description("Height in squares")] int H = 1,
    [property: Description("Level (isometric picture)")] int Z = 0);

/// <summary>One change for set_options.</summary>
public sealed record OptionInput(
    [property: Description("Option key as in the file, e.g. MaxPlayers or ZombieLore.Speed")] string Key,
    [property: Description("New value as text: true/false, a number, an enum number (1..count) or a string")] string Value,
    [property: Description("\"server\" (.ini) or \"sandbox\" (SandboxVars.lua); optional when the key exists in only one")] string? Kind = null);

[McpServerToolType]
public sealed class PzTools(McpContext ctx)
{
    private static string Json(object? o) => JsonSerializer.Serialize(o, Catalog.Json);

    private string Lang(string? lang) => lang is not null && AppTexts.Languages.Contains(lang) ? lang : ctx.Lang;

    /// <summary>A server, or (for the settings tools) a single-player save given as "save:&lt;mode&gt;/&lt;name&gt;" from list_servers.</summary>
    private ServerConfig Open(string? server, bool save = false)
    {
        if (SaveGames.IsId(server))
        {
            if (!save) throw new McpException("This tool works on servers only; a single-player save has only its world (sandbox) options.");
            return ctx.Workspace.Open(server!) is { } c ? c : throw new McpException($"No save '{server}'");
        }
        server ??= ctx.DefaultServer ?? ctx.Workspace.Servers().FirstOrDefault()
            ?? throw new McpException($"No servers in {ctx.Workspace.ProfileDir}\\Server");
        if (!ctx.Workspace.Servers().Contains(server, StringComparer.OrdinalIgnoreCase))
            throw new McpException($"No server named '{server}'. Servers: {string.Join(", ", ctx.Workspace.Servers())}");
        return ctx.Workspace.Open(server);
    }

    private OptionDef Resolve(string key, string? kind, ServerConfig cfg)
    {
        if (key.StartsWith("server:", StringComparison.OrdinalIgnoreCase)) return Resolve(key[7..], "server", cfg);
        if (key.StartsWith("sandbox:", StringComparison.OrdinalIgnoreCase)) return Resolve(key[8..], "sandbox", cfg);
        var s = ctx.Workspace.SchemaFor(cfg);
        if (kind is not null)
            return s.Find(kind.Equals("sandbox", StringComparison.OrdinalIgnoreCase) ? OptionKind.Sandbox : OptionKind.Server, key)
                ?? throw new McpException($"Unknown {kind} option '{key}'");
        var a = s.Find(OptionKind.Server, key);
        var b = s.Find(OptionKind.Sandbox, key);
        if (a is not null && b is not null) throw new McpException($"'{key}' exists in both files; give kind");
        return a ?? b ?? throw new McpException($"Unknown option '{key}'. Use get_options with a query to find it.");
    }

    [McpServerTool(Name = "list_servers", ReadOnly = true, Idempotent = true)]
    [Description("Lists the servers in the game profile (Server\\*.ini), the single-player saves (Saves\\<mode>\\<name>; pass a save's id where a tool takes a server to edit its world options in map_sand.bin, with the game closed), the profile and game folders, and the bundled settings schema version.")]
    public string ListServers()
    {
        lock (ctx.Gate)
        {
            var ws = ctx.Workspace;
            return Json(new
            {
                profile = ws.ProfileDir,
                servers = ws.Servers(),
                saves = SaveGames.List(ws.ProfileDir).Select(g => new { id = g.Id, mode = g.Mode, name = g.Name, lastPlayed = g.LastPlayed.ToString("yyyy-MM-dd HH:mm"), mods = g.Mods }),
                gameDir = ws.GameDir,
                schemaVersion = ws.Schema.GameVersion,
                note = "Changes take effect on the next server start. The server rewrites these files when it starts.",
            });
        }
    }

    private string Manage(Func<object> f)
    {
        try { return Json(f()); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("server.", StringComparison.Ordinal))
        {
            throw new McpException(AppTexts.Load(ctx.Lang).Error(new ValueError(ex.Message)));
        }
    }

    [McpServerTool(Name = "create_server", Destructive = false)]
    [Description("Makes a new server in the profile with the game's default settings and the spawn regions of the game's maps (like the game's Host > Manage settings > Create new). " +
                 "The name must be one the game lists: no . ; : \" and not containing _zombies.")]
    public string CreateServer([Description("New server name")] string name)
    {
        lock (ctx.Gate) return Manage(() => { ServerManage.Create(ctx.Workspace.ProfileDir, name, ctx.Workspace.Schema, ctx.Workspace.GameDir); return new { ok = true, server = name, servers = ctx.Workspace.Servers() }; });
    }

    [McpServerTool(Name = "copy_server", Destructive = false)]
    [Description("Copies a server's settings under a new name; its own spawn points file goes along. With world=true the world (Saves\\Multiplayer\\<name>) and the players' database (db\\<name>.db) are copied too; the server must be stopped for that.")]
    public string CopyServer([Description("Server to copy")] string from, [Description("New name")] string to, [Description("Also copy the world and the players")] bool world = false)
    {
        lock (ctx.Gate) return Manage(() => { ServerManage.Copy(ctx.Workspace.ProfileDir, from, to, world); return new { ok = true, server = to, servers = ctx.Workspace.Servers() }; });
    }

    [McpServerTool(Name = "rename_server", Destructive = true)]
    [Description("Gives a stopped server a new name together with its world, players' database and this program's backups (the game's own rename would leave the world behind). The settings are backed up first.")]
    public string RenameServer([Description("Current name")] string from, [Description("New name")] string to)
    {
        lock (ctx.Gate) return Manage(() => new { ok = true, server = to, backup = ServerManage.Rename(ctx.Workspace.ProfileDir, from, to), servers = ctx.Workspace.Servers() });
    }

    [McpServerTool(Name = "delete_server", Destructive = true)]
    [Description("Takes a stopped server off the list. Nothing is deleted for good: its settings files (and with world=true its world and players' database) move to <profile>\\pzcfg-backups\\_deleted\\<name>-<time>; moving them back restores it.")]
    public string DeleteServer([Description("Server name")] string name, [Description("Also move its world and players' database aside")] bool world = false)
    {
        lock (ctx.Gate) return Manage(() => new { ok = true, movedTo = ServerManage.Delete(ctx.Workspace.ProfileDir, name, world), servers = ctx.Workspace.Servers() });
    }

    private string WorldOp(Func<object> f)
    {
        try { return Json(f()); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("world.", StringComparison.Ordinal) || ex.Message.StartsWith("backup.", StringComparison.Ordinal))
        {
            throw new McpException(AppTexts.Load(ctx.Lang).Error(new ValueError(ex.Message)));
        }
    }

    [McpServerTool(Name = "list_world_backups", ReadOnly = true, Idempotent = true)]
    [Description("Saved copies of a server's world (Saves\\Multiplayer\\<name>), newest first: this app's copies (source copy / reset / restore, in <profile>\\pzcfg-backups\\_worlds) " +
                 "and the game's own zip backups that hold this world (source startup / period / version, in <profile>\\backups). Pass an id to restore_world.")]
    public string ListWorldBackups([Description("Server name; default: the first server")] string? server = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server);
            return Json(new { server = cfg.Name, world = ServerWorld.SaveDir(cfg), exists = ServerWorld.Exists(cfg),
                backups = WorldBackups.List(cfg.ProfileDir, cfg.Name).Select(b => new { b.Id, b.Source, time = b.Time.ToString("yyyy-MM-dd HH:mm:ss"), b.Size, b.Files, b.Path }) });
        }
    }

    [McpServerTool(Name = "backup_world", Destructive = false)]
    [Description("Copies a stopped server's world as it is now into <profile>\\pzcfg-backups\\_worlds.")]
    public string BackupWorld([Description("Server name; default: the first server")] string? server = null)
    {
        lock (ctx.Gate) return WorldOp(() => { var cfg = Open(server); var b = WorldBackups.Copy(cfg.ProfileDir, cfg.Name); return new { ok = true, b.Id, b.Path, b.Files, b.Size }; });
    }

    [McpServerTool(Name = "restore_world", Destructive = true)]
    [Description("Puts a saved copy (an id from list_world_backups) in place of a stopped server's world. Only the world comes back, not the players' accounts or settings. " +
                 "The world in place is put aside first (source restore), so nothing is lost.")]
    public string RestoreWorld([Description("Backup id from list_world_backups")] string id, [Description("Server name; default: the first server")] string? server = null)
    {
        lock (ctx.Gate) return WorldOp(() => { var cfg = Open(server); return new { ok = true, restored = id, putAside = WorldBackups.Restore(cfg.ProfileDir, cfg.Name, id) }; });
    }

    [McpServerTool(Name = "reset_world", Destructive = true)]
    [Description("New world for a stopped server: the world moves aside into <profile>\\pzcfg-backups\\_worlds (it can be restored) and the next start makes a new one. Players' accounts stay.")]
    public string ResetWorld([Description("Server name; default: the first server")] string? server = null)
    {
        lock (ctx.Gate) return WorldOp(() => { var cfg = Open(server); return new { ok = true, putAside = WorldBackups.Reset(cfg.ProfileDir, cfg.Name) }; });
    }

    private string PresetOp(Func<object> f)
    {
        try { return Json(f()); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("preset.", StringComparison.Ordinal))
        {
            throw new McpException(AppTexts.Load(ctx.Lang).Error(new ValueError(ex.Message)));
        }
    }

    [McpServerTool(Name = "list_presets", ReadOnly = true, Idempotent = true)]
    [Description("Sandbox (world option) presets: the game's own (Apocalypse, Outbreak, Extinction, Rising, SixMonthsLater; id game:<name>) " +
                 "and the player's (<profile>\\Sandbox Presets\\<name>.cfg, saved in the game or with save_preset; id user:<name>).")]
    public string ListPresets()
    {
        lock (ctx.Gate)
            return Json(new { dir = SandboxPresets.UserDir(ctx.Workspace.ProfileDir),
                presets = SandboxPresets.List(ctx.Workspace.ProfileDir, ctx.Workspace.GameDir).Select(p => new { p.Id, p.Name, game = p.Game, challenge = p.Challenge, spawn = p.Spawn, p.Path }) });
    }

    [McpServerTool(Name = "apply_preset", Destructive = false)]
    [Description("Applies a preset to a server's or a single-player save's world options, like the game's Apply preset: every world option back to its default, then the preset's values. " +
                 "Writes only what changes, after a backup. Options the server does not have (a mod that is not on) are skipped and listed. " +
                 "A challenge (id challenge:…) gives its world options; with spawn=true its spawn point also becomes the server's only spawn region. " +
                 "A challenge's scripted events (items, a generator, hordes, the cold) run in single player only, not on a server.")]
    public string ApplyPreset([Description("Preset id from list_presets (or the name of your own preset)")] string preset,
        [Description("Server name or save id; default: the first server")] string? server = null,
        [Description("For a challenge on a server: also make its spawn point the only spawn region (the current ones go to a backup)")] bool spawn = false)
    {
        lock (ctx.Gate) return PresetOp(() =>
        {
            var cfg = Open(server, save: true);
            var schema = ctx.Workspace.SchemaFor(cfg);
            var found = SandboxPresets.Find(cfg.ProfileDir, ctx.Workspace.GameDir, preset);
            if (spawn && (!found.Challenge || found.Spawn is null)) throw new McpException("spawn=true is for a challenge (challenge:…) only.");
            if (spawn && cfg.Save is not null) throw new McpException("A single-player save keeps its spawn: spawn=true is for a server.");
            var plan = SandboxPresets.Plan(found, schema);
            var diff = SandboxPresets.Diff(cfg, schema, plan);
            string? backup = null;
            if (diff.Count > 0)
            {
                var r = cfg.Apply(schema, diff);
                if (!r.Ok) throw new McpException(string.Join("; ", r.Errors.Select(e => e.Key + ": " + AppTexts.Load(ctx.Lang).Error(e.Error))));
                backup = r.BackupDir;
            }
            string? spawnBackup = null;
            if (spawn)
            {
                var gl = AppTexts.Load(ctx.Lang).GameLang;
                var title = ctx.Workspace.TranslationsFor(cfg, gl).Get(found.TextKey!, gl) ?? found.Name;
                spawnBackup = SandboxPresets.SetSpawn(cfg, found, title).BackupDir;
            }
            return new { ok = true, changed = diff.Count, unknown = plan.Unknown, invalid = plan.Invalid, backup, spawn = spawn ? found.Spawn : null, spawnBackup };
        });
    }

    [McpServerTool(Name = "save_preset", Destructive = false)]
    [Description("Saves a server's or a save's world options as a preset the game lists in New game and in the server settings: <profile>\\Sandbox Presets\\<name>.cfg. " +
                 "An existing preset is replaced only with overwrite=true (the old file goes to pzcfg-backups\\_presets).")]
    public string SavePreset([Description("Preset name: no . ; : \" \\ / * ? < > |")] string name,
        [Description("Server name or save id; default: the first server")] string? server = null, [Description("Replace a preset of that name")] bool overwrite = false)
    {
        lock (ctx.Gate) return PresetOp(() =>
        {
            var cfg = Open(server, save: true);
            return new { ok = true, path = SandboxPresets.Save(cfg.ProfileDir, name, ctx.Workspace.SchemaFor(cfg), cfg.GetFileValue, overwrite) };
        });
    }

    [McpServerTool(Name = "get_options", ReadOnly = true, Idempotent = true)]
    [Description("Lists options with their current values. Filter by a text query (name, key or description), by section, or to changed/invalid ones.")]
    public string GetOptions(
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Text to look for in names, keys and descriptions")] string? query = null,
        [Description("Section id from list_sections, e.g. server.Players or sandbox.Zombie")] string? section = null,
        [Description("\"server\" or \"sandbox\" to list only one file")] string? kind = null,
        [Description("Only options whose file value differs from the default, is missing or is invalid")] bool notDefaultOnly = false,
        [Description("Include descriptions (longer output)")] bool descriptions = false,
        [Description("Language of names: uk or en")] string? lang = null,
        [Description("Maximum number of options to return")] int limit = 60)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server, true);
            var cat = ctx.Workspace.CatalogFor(cfg, Lang(lang));
            IEnumerable<OptionView> v = cat.Views(cfg);
            if (cfg.Save is not null) v = v.Where(o => o.Kind == "sandbox");
            if (kind is not null) v = v.Where(o => o.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase));
            if (section is not null) v = v.Where(o => o.Section.Equals(section, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(query))
            {
                var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                v = v.Where(o => words.All(w =>
                    o.Key.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    o.Name.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    (o.Description?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false)));
            }
            if (notDefaultOnly) v = v.Where(o => o.Status != "ok" || o.Value != o.Default);
            var all = v.ToList();
            var items = all.Take(Math.Clamp(limit, 1, 500)).Select(o => Compact(o, descriptions)).ToList();
            return Json(new { server = cfg.Name, total = all.Count, returned = items.Count, options = items });
        }
    }

    private static object Compact(OptionView o, bool desc) => new
    {
        id = o.Id,
        name = o.Name,
        type = o.Type,
        value = o.Value,
        @default = o.Default,
        status = o.Status,
        min = o.Min,
        max = o.Max,
        values = o.EnumLabels?.Select((l, i) => $"{i + 1} = {l}").ToList(),
        maxLength = o.MaxLength is > 0 ? o.MaxLength : null,
        section = o.Section,
        mod = o.Mod,
        description = desc ? o.Description : null,
    };

    [McpServerTool(Name = "get_option", ReadOnly = true, Idempotent = true)]
    [Description("Full information about one option: value, default, range or enum values, description, section.")]
    public string GetOption(
        [Description("Option key, e.g. PVP or ZombieLore.Speed; or an id like sandbox:Zombies")] string key,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("\"server\" or \"sandbox\"")] string? kind = null,
        [Description("Language: uk or en")] string? lang = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server, true);
            var def = Resolve(key, kind, cfg);
            return Json(ctx.Workspace.CatalogFor(cfg, Lang(lang)).View(def, cfg));
        }
    }

    [McpServerTool(Name = "list_sections", ReadOnly = true, Idempotent = true)]
    [Description("Lists the option sections (the game's menu groups and pages, options the menu does not show, and kind \"mods\": pages that the server's enabled mods add to SandboxVars.lua).")]
    public string ListSections(
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language: uk or en")] string? lang = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server, true);
            var cat = ctx.Workspace.CatalogFor(cfg, Lang(lang));
            return Json(cat.Sections(cat.Views(cfg).Where(v => cfg.Save is null || v.Kind == "sandbox").ToList()));
        }
    }

    [McpServerTool(Name = "set_options", Destructive = false, Idempotent = true)]
    [Description("Changes options. All values are checked first; if any is invalid nothing is written. Otherwise the current files are backed up and the new values written. Takes effect on the next server start.")]
    public string SetOptions(
        [Description("The changes")] OptionInput[] changes,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language of error messages: uk or en")] string? lang = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server, true);
            var texts = AppTexts.Load(Lang(lang));
            var list = new List<OptionChange>();
            var errors = new List<object>();
            foreach (var c in changes)
            {
                try
                {
                    var def = Resolve(c.Key, c.Kind, cfg);
                    list.Add(new OptionChange(def.Kind, def.Key, c.Value));
                }
                catch (McpException ex)
                {
                    errors.Add(new { key = c.Key, error = ex.Message });
                }
            }
            if (errors.Count > 0) return Json(new { ok = false, written = 0, errors });
            var r = cfg.Apply(ctx.Workspace.SchemaFor(cfg), list);
            return Json(new
            {
                ok = r.Ok,
                written = r.Written,
                backup = r.BackupDir,
                errors = r.Errors.Select(e => new { key = e.Key, kind = e.Kind.ToString().ToLowerInvariant(), error = texts.Error(e.Error) }),
                note = !r.Ok ? "Nothing was written." : cfg.Save is not null ? "Takes effect the next time the save is loaded." : "Takes effect on the next server start.",
            });
        }
    }

    [McpServerTool(Name = "list_backups", ReadOnly = true, Idempotent = true)]
    [Description("Lists the backups this program made of a server's files, newest first.")]
    public string ListBackups([Description("Server name; default: the first server")] string? server = null)
    {
        lock (ctx.Gate)
        {
            return Json(Backups.List(Open(server, true)).Select(b => new { b.Id, time = b.Time.ToString("yyyy-MM-dd HH:mm:ss"), b.Reason, b.Files }));
        }
    }

    [McpServerTool(Name = "restore_backup", Destructive = true)]
    [Description("Puts a backup's files back. The current files are backed up first, so this can be undone.")]
    public string RestoreBackup(
        [Description("Backup id from list_backups")] string id,
        [Description("Server name; default: the first server")] string? server = null)
    {
        lock (ctx.Gate)
        {
            var before = Backups.Restore(Open(server, true), id);
            return Json(new { ok = true, previousStateBackup = before });
        }
    }

    [McpServerTool(Name = "get_spawns", ReadOnly = true, Idempotent = true)]
    [Description("Spawn regions of a server (<name>_spawnregions.lua) with point counts, regions that could be added (map folders with spawnpoints.lua), professions, the SpawnPoint option (if not 0,0,0 every player spawns there) and the world picture bounds. Set points=true or region to get the points themselves.")]
    public string GetSpawns(
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Include every point (long for the game's maps)")] bool points = false,
        [Description("Only this region, with its points")] string? region = null,
        [Description("Language of profession names: uk or en")] string? lang = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server);
            var s = SpawnApi.State(ctx.Workspace, cfg, Lang(lang), points || region is not null);
            if (region is not null)
                s = s with { Regions = s.Regions.Where(r => r.Name.Equals(region, StringComparison.OrdinalIgnoreCase)).ToList() };
            return Json(s);
        }
    }

    [McpServerTool(Name = "set_spawn_regions", Destructive = false, Idempotent = true)]
    [Description("Replaces the list of spawn regions (order = order in the game's list). Map regions use file=, the server's own regions serverfile= (their points are kept). Backs up first; takes effect on the next server start.")]
    public string SetSpawnRegions(
        [Description("All regions, in order")] SpawnRegionEntry[] regions,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language of error messages: uk or en")] string? lang = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server);
            var current = Spawns.Load(cfg, ctx.Workspace.GameDir, ctx.Workspace.ModsFor(cfg));
            var input = regions.Select(r => new SpawnRegionInput(r.Name, r.File, r.ServerFile ?? (r.File is null ? Spawns.DefaultServerFile(cfg) : null)));
            return SaveSpawns(cfg, SpawnApi.FromInput(cfg, input, current), lang);
        }
    }

    [McpServerTool(Name = "set_spawn_points", Destructive = false, Idempotent = true)]
    [Description("Sets the points of one of the server's own regions (a serverfile region), creating the region and its file when missing. The game needs at least one unemployed point; other professions fall back to it. Map regions (file=) cannot be changed. Backs up first; takes effect on the next server start.")]
    public string SetSpawnPoints(
        [Description("The points")] SpawnPointInput[] points,
        [Description("Region name; default: the server name")] string? region = null,
        [Description("Add to the existing points instead of replacing them")] bool append = false,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language of error messages: uk or en")] string? lang = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server);
            var name = region ?? cfg.Name;
            var current = Spawns.Load(cfg, ctx.Workspace.GameDir, ctx.Workspace.ModsFor(cfg));
            if (current.Error is not null) throw new McpException("The spawn regions file cannot be read: " + current.Error);
            var regions = current.Regions.ToList();
            var target = regions.FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (target is { Editable: false })
                throw new McpException($"'{name}' uses a map's points file ({target.File}); its points are not changed here. Pick another region name.");
            if (target is null)
            {
                var file = regions.Any(r => string.Equals(r.ServerFile, Spawns.DefaultServerFile(cfg), StringComparison.OrdinalIgnoreCase))
                    ? cfg.Name + "_" + new string(name.Where(char.IsAsciiLetterOrDigit).ToArray()) + "_spawnpoints.lua"
                    : Spawns.DefaultServerFile(cfg);
                target = new SpawnRegion { Name = name, ServerFile = file };
                regions.Add(target);
            }
            if (!append) target.Professions = [];
            foreach (var p in points)
            {
                var prof = p.Profession ?? Spawns.Unemployed;
                var list = target.Professions.FirstOrDefault(x => x.Name == prof);
                if (list is null) target.Professions.Add(list = new SpawnProfession { Name = prof });
                list.Points.Add(new SpawnPoint(p.X, p.Y, p.Z));
            }
            return SaveSpawns(cfg, regions, lang);
        }
    }

    [McpServerTool(Name = "list_mods", ReadOnly = true, Idempotent = true)]
    [Description("Mods for a server: its Mods= list in load order with checks (missing requirements, wrong game version, incompatible pairs, Build 41 mods), " +
        "WorkshopItems= and Map= as the app would write them, the mods the player has enabled in the game main menu (mods\\default.txt), " +
        "and installed mods (Workshop downloads and local mods) matching a query.")]
    public string ListMods(
        [Description("Words to find installed mods by name, id or Workshop id; empty lists none (use \"*\" for all)")] string? query = null,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Re-scan the mod folders")] bool refresh = false,
        [Description("Language of notes: uk or en")] string? lang = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server);
            var st = ModsApi.State(ctx.Workspace, cfg, AppTexts.Load(Lang(lang)), refresh);
            var words = (query ?? "").Trim() == "*" ? [] : (query ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var found = string.IsNullOrWhiteSpace(query) ? [] : st.Installed
                .Where(m => words.All(w => (m.Name + "\n" + m.Id + "\n" + m.WorkshopId).ToLowerInvariant().Contains(w)))
                .ToList();
            return Json(new
            {
                server = st.Server,
                profile = st.Profile,
                playerProfile = st.PlayerProfile,
                serverMods = st.ServerMods,
                plan = st.Current,
                playerActive = st.PlayerActive,
                installedCount = st.Installed.Count,
                installed = found.Take(200).Select(m => new { m.Id, m.Name, m.Source, m.WorkshopId, m.Fits, m.OldLayout, m.Require, m.Maps }),
                more = Math.Max(0, found.Count - 200),
            });
        }
    }

    [McpServerTool(Name = "set_server_mods", Destructive = false, Idempotent = true)]
    [Description("Sets the server's mods. Mods= gets the ids in this order with each mod's required mods put before it; WorkshopItems= gets the Workshop ids " +
        "(the server downloads them, joining players get them); map mods go to the front of Map= and their spawn regions are added. " +
        "Local mods (not from the Workshop) are copied into the server profile's mods folder when that profile is not the player's. " +
        "Nothing is written while a check fails (missing requirement, wrong game version, incompatible pair, Build 41 mod). Backs up first; takes effect on the next server start.")]
    public string SetServerMods(
        [Description("Mod ids in load order; replaces the list. Leave out with fromGame, add or remove.")] string[]? mods = null,
        [Description("Start from the mods the player enabled in the game main menu")] bool fromGame = false,
        [Description("Mod ids to add at the end")] string[]? add = null,
        [Description("Mod ids to take away")] string[]? remove = null,
        [Description("Copy local mods into the server profile's mods folder")] bool copyLocal = true,
        [Description("Only show what would be written")] bool preview = false,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language of notes: uk or en")] string? lang = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server);
            var texts = AppTexts.Load(Lang(lang));
            var list = mods?.ToList()
                ?? (fromGame ? ServerMods.PlayerActive(ctx.Workspace.PlayerProfileDir) : ServerMods.ParseList(cfg.Ini.Get("Mods")));
            foreach (var a in add ?? []) if (!list.Contains(a)) list.Add(a);
            foreach (var r in remove ?? []) list.Remove(r);
            var plan = ModsApi.Plan(ctx.Workspace, cfg, list);
            if (preview) return Json(new { preview = true, plan = ModsApi.View(plan, texts) });
            var res = ServerMods.Apply(cfg, ctx.Workspace.Schema, plan, ctx.Workspace.AllMods(), ctx.Workspace.GameDir, copyLocal);
            if (res.Copied.Count > 0) ctx.Workspace.AllMods(refresh: true);
            return Json(new
            {
                ok = res.Ok,
                error = res.Error is null ? null : texts.Error(new ValueError(res.Error)),
                backup = res.BackupDir,
                copied = res.Copied,
                spawnRegionsChanged = res.SpawnsChanged,
                plan = ModsApi.View(res.Plan, texts),
                note = res.Ok ? "Takes effect on the next server start." : "Nothing was written.",
            });
        }
    }

    [McpServerTool(Name = "update_workshop_mods", Destructive = false, Idempotent = true)]
    [Description("For a separate dedicated server: downloads or updates the server's WorkshopItems= with steamcmd (anonymous login) into the server's " +
        "steamapps\\workshop folder, where the server looks for them. With nosteam the mods are also copied into the profile's mods folder, " +
        "because a server started without Steam finds mods only there. Can take minutes on the first run. Not needed for a server hosted from the game: Steam updates its mods.")]
    public async Task<string> UpdateWorkshopMods(
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Dedicated server folder (with java\\projectzomboid.jar); default: the app's setting or a Steam library")] string? install = null,
        [Description("steamcmd.exe or its folder; default: the app's setting")] string? steamcmd = null,
        [Description("The server runs without Steam (StartServer64_nosteam): also copy the mods into the profile")] bool? nosteam = null)
    {
        ServerConfig cfg;
        LaunchOptions o;
        lock (ctx.Gate)
        {
            cfg = Open(server);
            o = Launcher.Options(Settings.Load(), install ?? ctx.Install, steamcmd ?? ctx.SteamCmd, steam: nosteam is null ? null : !nosteam.Value);
        }
        if (!DedicatedServer.IsInstall(o.InstallDir)) throw new McpException($"No dedicated server in '{o.InstallDir}'. Give install=.");
        if (o.SteamCmd is null) throw new McpException("steamcmd.exe was not found. Give steamcmd= (the app can download it in the Start view).");
        var log = new List<string>();
        var r = await Launcher.UpdateAsync(cfg, ctx.Workspace.ProfileDir, o, line => { lock (log) log.Add(line); });
        return Json(new
        {
            ok = r.Ok,
            items = r.Items,
            copiedToProfile = r.Synced,
            workshopDir = DedicatedServer.WorkshopContentDir(o.InstallDir),
            log = log.TakeLast(40),
        });
    }

    [McpServerTool(Name = "update_server", Destructive = false, Idempotent = true)]
    [Description("Installs or updates the separate dedicated server (Steam app 380870) with steamcmd (anonymous login), on the same Steam branch as the game " +
        "on this PC, and reports the game's and the server's version: the game joins only a server of the same version (e.g. 42.23.0). " +
        "A server in a Steam library is not touched (Steam updates it); a folder with a running server is refused. A first install is about 4 GB. " +
        "With checkOnly it only reports the versions.")]
    public async Task<string> UpdateServer(
        [Description("Dedicated server folder; default: the app's setting or a Steam library. For a new install: an empty or missing folder")] string? install = null,
        [Description("steamcmd.exe or its folder; default: the app's setting")] string? steamcmd = null,
        [Description("Only report the versions, do not run steamcmd")] bool checkOnly = false)
    {
        LaunchOptions o;
        string? gameDir;
        lock (ctx.Gate)
        {
            o = Launcher.Options(Settings.Load(), install ?? ctx.Install, steamcmd ?? ctx.SteamCmd);
            gameDir = ctx.Workspace.GameDir;
        }
        object Versions() => new
        {
            game = ServerInstall.Game(gameDir),
            server = ServerInstall.Server(o.InstallDir),
            installDir = o.InstallDir,
        };
        if (checkOnly) return Json(Versions());
        if (string.IsNullOrEmpty(o.InstallDir)) throw new McpException("No dedicated server folder. Give install= (an empty folder installs a new server).");
        if (o.SteamCmd is null) throw new McpException("steamcmd.exe was not found. Give steamcmd= (the app can download it in the Start view).");
        var log = new List<string>();
        var r = await Launcher.UpdateServerAsync(gameDir, o.InstallDir, o.SteamCmd, line => { lock (log) log.Add(line); });
        var texts = AppTexts.Load(Lang(null));
        return Json(new
        {
            ok = r.Ok,
            error = r.Error is null ? null : texts.Error(new ValueError(r.Error, r.Detail ?? "")),
            versions = Versions(),
            log = log.TakeLast(30),
        });
    }

    [McpServerTool(Name = "set_restart_schedule", Destructive = false)]
    [Description("Scheduled restarts of a dedicated server started by this app (start_server or its start script); the game has none of its own. " +
                 "At each time the players are warned (servermsg) the given minutes before, the world is saved and the server quits; the start script starts it again, updating the mods first. " +
                 "Uses RCON, so the server gets an RCON password if it has none. Takes effect on the next start_server. Not for a server hosted from the game. Empty times turns it off.")]
    public string SetRestartSchedule(
        [Description("Times of day, local, HH:mm, e.g. [\"06:00\", \"18:00\"]; empty = no scheduled restarts")] string[] times,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Minutes before a restart to warn the players; default 10, 5, 1")] int[]? warn = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server);
            var settings = Settings.Load();
            settings.Restarts ??= new Dictionary<string, RestartPlan>(StringComparer.OrdinalIgnoreCase);
            if (times.Length == 0)
            {
                settings.Restarts.Remove(cfg.Name);
                settings.Save();
                return Json(new { ok = true, server = cfg.Name, restart = (RestartPlan?)null });
            }
            RestartPlan plan;
            try { plan = ServerRestart.Normalize(new RestartPlan(times, warn ?? ServerRestart.DefaultWarn)); }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("restart.", StringComparison.Ordinal))
            {
                throw new McpException(AppTexts.Load(ctx.Lang).Error(new ValueError(ex.Message)));
            }
            var r = RconApi.Enable(cfg, ctx.Workspace.SchemaFor(cfg));
            if (!r.Ok) throw new McpException(string.Join("; ", r.Errors.Select(e => e.Key + ": " + AppTexts.Load(ctx.Lang).Error(e.Error))));
            settings.Restarts[cfg.Name] = plan;
            settings.Save();
            return Json(new { ok = true, server = cfg.Name, restart = plan, next = ServerRestart.Next(DateTime.Now, ServerRestart.ParseTimes(plan.Times)), rconBackup = r.BackupDir,
                note = "Takes effect on the next start_server (the start script is written then)." });
        }
    }

    [McpServerTool(Name = "start_server", Destructive = false)]
    [Description("Starts a separate dedicated server with this profile and server name in its own console window. It writes <profile>\\pzcfg-launch\\<server>.bat, " +
        "which first updates the Workshop mods with steamcmd (unless updateMods=false) and then runs the server like StartServer64.bat. " +
        "With scriptOnly it only writes the script. Stop the server by typing quit in its window.")]
    public string StartServer(
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Only write the start script, do not run it")] bool scriptOnly = false,
        [Description("Update Workshop mods with steamcmd before the start")] bool? updateMods = null,
        [Description("Update the server itself with steamcmd before the start (not for a server in a Steam library)")] bool? updateServer = null,
        [Description("Run without Steam (mods copied into the profile; players cannot get Workshop mods from the server)")] bool? nosteam = null,
        [Description("Java heap in GB; default: half the RAM, 2..8")] int? memoryGb = null,
        [Description("Dedicated server folder; default: the app's setting or a Steam library")] string? install = null,
        [Description("steamcmd.exe or its folder; default: the app's setting")] string? steamcmd = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server);
            var o = Launcher.Options(Settings.Load(), install ?? ctx.Install, steamcmd ?? ctx.SteamCmd, updateMods, nosteam is null ? null : !nosteam.Value, memoryGb, updateServer, cfg.Name);
            if (!DedicatedServer.IsInstall(o.InstallDir)) throw new McpException($"No dedicated server in '{o.InstallDir}'. Give install=.");
            if (o.UpdateMods && o.SteamCmd is null) throw new McpException("steamcmd.exe was not found. Give steamcmd= or updateMods=false.");
            var path = scriptOnly ? Launcher.WriteScript(ctx.Workspace.ProfileDir, cfg.Name, o) : Launcher.Start(ctx.Workspace.ProfileDir, cfg.Name, o);
            return Json(new
            {
                started = !scriptOnly,
                script = path,
                options = o,
                workshopItems = DedicatedServer.WorkshopIds(cfg),
                note = scriptOnly ? "Run the script to start the server." : "The server is starting in its own window; it is ready when the log shows *** SERVER STARTED ***.",
            });
        }
    }

    private string PlayersChange(ServerConfig cfg, string action, JsonObject args, string? lang)
    {
        try
        {
            var backup = PlayersApi.Apply(cfg, action, args);
            return Json(new { ok = true, backup, note = "Takes effect on the next server start." });
        }
        catch (ServerDbException ex)
        {
            throw new McpException(AppTexts.Load(Lang(lang)).Error(new ValueError(ex.Code, ex.Args)));
        }
    }

    [McpServerTool(Name = "get_players", ReadOnly = true, Idempotent = true)]
    [Description("Accounts, roles with their capabilities, default roles and bans from the server's database (<profile>\\db\\<server>.db). exists=false means the server was never started; running lists server process ids (changes are refused while it runs).")]
    public string GetPlayers(
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Include the list of all capability names")] bool capabilities = false)
    {
        lock (ctx.Gate)
        {
            var st = PlayersApi.State(Open(server));
            if (!capabilities) st.Remove("capabilities");
            return st.ToJsonString(Catalog.Json);
        }
    }

    [McpServerTool(Name = "edit_player", Destructive = true)]
    [Description("Changes one account: add (with password, optional role), remove, setRole, setPassword, ban, unban (ban by name gives the role for banned players). Only while the server is stopped; the database is backed up first.")]
    public string EditPlayer(
        [Description("add, remove, setRole, setPassword, ban or unban")] string action,
        [Description("Player's user name")] string username,
        [Description("Password for add or setPassword")] string? password = null,
        [Description("Role name or id for add or setRole")] string? role = null,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language of error messages: uk or en")] string? lang = null)
    {
        lock (ctx.Gate)
        {
            var args = new JsonObject { ["username"] = username, ["password"] = password, ["role"] = role };
            var (act, ban) = action switch
            {
                "add" => ("addPlayer", (bool?)null),
                "remove" => ("removePlayer", null),
                "setRole" => ("setRole", null),
                "setPassword" => ("setPassword", null),
                "ban" => ("banPlayer", true),
                "unban" => ("banPlayer", false),
                _ => throw new McpException("action: add, remove, setRole, setPassword, ban or unban"),
            };
            if (ban is not null) args["ban"] = ban;
            if (role is null) args.Remove("role");
            return PlayersChange(Open(server), act, args, lang);
        }
    }

    [McpServerTool(Name = "save_role", Destructive = false)]
    [Description("Adds a custom role (no id) or changes one (id from get_players). capabilities replaces the whole list; names are from get_players capabilities=true. The game restores built-in roles from its code on every start, so to change admin, moderator, gm, observer or priority give replaces=<that role>: a new role at its level takes over its players and defaults. banned and user can only be copied (after=<role>). Only while the server is stopped.")]
    public string SaveRole(
        [Description("Role name, up to 64 characters")] string name,
        [Description("Capability names, e.g. LoginOnServer, TeleportToPlayer")] string[] capabilities,
        [Description("Id of the role to change; omit to add a new role")] int? id = null,
        [Description("Description")] string? description = null,
        [Description("Colour as three numbers 0..1 (r, g, b)")] double[]? color = null,
        [Description("Role (name or id) to place this one right after, i.e. its level; omit for the lowest level")] string? after = null,
        [Description("Built-in role (name or id) this new role takes the place of")] string? replaces = null,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language of error messages: uk or en")] string? lang = null)
    {
        lock (ctx.Gate)
        {
            var role = new JsonObject
            {
                ["id"] = id, ["name"] = name, ["description"] = description, ["after"] = after, ["replaces"] = replaces,
                ["color"] = color is null ? null : new JsonArray(color.Select(v => (JsonNode)v).ToArray()),
                ["capabilities"] = new JsonArray(capabilities.Select(c => (JsonNode)c).ToArray()),
            };
            return PlayersChange(Open(server), "saveRole", new JsonObject { ["role"] = role }, lang);
        }
    }

    [McpServerTool(Name = "delete_role", Destructive = true)]
    [Description("Deletes a custom role. Its players get the role for ordinary players and default roles pointing to it go back to the built-in ones, as in the game.")]
    public string DeleteRole(
        [Description("Role name or id")] string role,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language of error messages: uk or en")] string? lang = null)
    {
        lock (ctx.Gate) return PlayersChange(Open(server), "deleteRole", new JsonObject { ["role"] = role }, lang);
    }

    [McpServerTool(Name = "set_default_role", Destructive = false, Idempotent = true)]
    [Description("Sets which role the game gives in a case: defaultForNewUser, defaultForUser, defaultForBanned, defaultForPriorityUser, defaultForObserver, defaultForGM, defaultForOverseer, defaultForModerator, defaultForAdmin.")]
    public string SetDefaultRole(
        [Description("One of the defaultFor… keys")] string key,
        [Description("Role name or id")] string role,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language of error messages: uk or en")] string? lang = null)
    {
        lock (ctx.Gate) return PlayersChange(Open(server), "setDefault", new JsonObject { ["key"] = key, ["role"] = role }, lang);
    }

    [McpServerTool(Name = "ban", Destructive = true)]
    [Description("Bans or un-bans a Steam ID or an IP address (give one of them). To ban an account by name use edit_player action=ban.")]
    public string Ban(
        [Description("Steam ID (digits)")] string? steamId = null,
        [Description("Full IP address")] string? ip = null,
        [Description("Reason shown in the list")] string? reason = null,
        [Description("User name to note with an IP ban")] string? username = null,
        [Description("false to remove the ban")] bool ban = true,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language of error messages: uk or en")] string? lang = null)
    {
        lock (ctx.Gate)
        {
            if ((steamId is null) == (ip is null)) throw new McpException("Give steamId or ip.");
            var cfg = Open(server);
            return steamId is not null
                ? PlayersChange(cfg, "banSteamId", new JsonObject { ["steamId"] = steamId, ["reason"] = reason, ["ban"] = ban }, lang)
                : PlayersChange(cfg, "banIp", new JsonObject { ["ip"] = ip, ["username"] = username, ["reason"] = reason, ["ban"] = ban }, lang);
        }
    }

    private async Task<string> RconRun(string? server, string? lang, Func<ServerConfig, Task<object>> body)
    {
        ServerConfig cfg;
        lock (ctx.Gate) cfg = Open(server);
        try
        {
            return Json(await body(cfg));
        }
        catch (RconException ex)
        {
            throw new McpException(AppTexts.Load(Lang(lang)).Error(ex.Error));
        }
    }

    [McpServerTool(Name = "enable_rcon", Destructive = false, Idempotent = true)]
    [Description("Turns on the remote console: sets a random RCONPassword (and RCONPort 27015 when it is 0) in the server's .ini. Works from the next server start.")]
    public string EnableRcon([Description("Server name; default: the first server")] string? server = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server);
            var r = RconApi.Enable(cfg, ctx.Workspace.SchemaFor(cfg));
            var (port, _) = RconApi.Settings(cfg);
            return Json(new { ok = r.Ok, backup = r.BackupDir, port, running = ServerProcess.Find(cfg.ProfileDir, cfg.Name).Count > 0, note = "Takes effect on the next server start." });
        }
    }

    private static List<MapMark> Marks(IEnumerable<MarkInput>? marks) =>
        (marks ?? []).Select(m => new MapMark(m.X, m.Y, m.Label, string.IsNullOrWhiteSpace(m.Color) ? "#ffd84a" : m.Color!, Math.Max(1, m.W), Math.Max(1, m.H), m.Z)).ToList();

    private static string PictureFile(string? path, string name)
    {
        var file = string.IsNullOrWhiteSpace(path) ? Path.Combine(Path.GetTempPath(), "PzServerConfig", name) : Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        return file;
    }

    private static CallToolResult Picture(byte[] png, string file, object info)
    {
        File.WriteAllBytes(file, png);
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = Json(info) }, ImageContentBlock.FromBytes(png, "image/png")],
        };
    }

    [McpServerTool(Name = "map_picture", ReadOnly = true, Idempotent = true)]
    [Description("A top-down picture of a world area drawn from the server's map files (Map= and its mods' maps): ground, roads, water, trees and buildings; style \"types\" colours buildings by purpose (homes, shops, police...) with a legend. Marks are labelled points or rectangles; spawns=true adds the server's spawn points in the area. Up to 2048 squares a side. Returns the picture and the PNG file it was saved to.")]
    public CallToolResult MapPictureTool(
        [Description("World square X of the area's left edge")] int x,
        [Description("World square Y of the area's top edge")] int y,
        [Description("Width in squares (1..2048)")] int width = 512,
        [Description("Height in squares (1..2048)")] int height = 512,
        [Description("plain (default) or types")] string? style = null,
        [Description("Points or rectangles to draw")] MarkInput[]? marks = null,
        [Description("Also draw the server's spawn points in the area")] bool spawns = false,
        [Description("Title in the corner")] string? title = null,
        [Description("PNG file to write; default a file in the temp folder")] string? path = null,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language of the legend: uk or en")] string? lang = null)
    {
        if (width is < 1 or > 2048 || height is < 1 or > 2048) throw new McpException("width and height must be 1..2048");
        lock (ctx.Gate)
        {
            var cfg = Open(server);
            var lots = ctx.Workspace.LotsFor(cfg);
            if (lots.Folders.Count == 0) throw new McpException("No map files found: is the game folder known?");
            var types = string.Equals(style, LotMap.ByType, StringComparison.OrdinalIgnoreCase);
            var px = LotMap.Area(lots, x, y, width, height, types ? LotMap.ByType : LotMap.Plain);
            var all = Marks(marks);
            if (spawns) all.AddRange(MapView.SpawnMarks(ctx.Workspace, cfg, x, y, width, height));
            var png = MapPicture.Render(px, x, y, width, height, all, title, types ? MapView.Legend(Lang(lang)) : null);
            var file = PictureFile(path, $"map_{x}_{y}_{width}x{height}.png");
            return Picture(png, file, new { file, area = new[] { x, y, width, height }, scale = MapPicture.ScaleFor(width, height), marks = all.Count, maps = lots.Folders });
        }
    }

    [McpServerTool(Name = "place_view", ReadOnly = true, Idempotent = true)]
    [Description("An isometric picture of a world area as the game draws it: squares from the server's map files, sprites from the game's and the mods' texture packs. Levels zMin..zMax: 0..0 shows ground floors with their interiors (no roofs), 0..7 also upper floors and roofs. Up to 200 squares a side; the first picture of an area takes a few seconds. Marks are labelled points or rectangles; spawns=true adds the server's spawn points.")]
    public CallToolResult PlaceView(
        [Description("World square X of the area's left corner")] int x,
        [Description("World square Y of the area's top corner")] int y,
        [Description("Width in squares (1..200)")] int width = 100,
        [Description("Height in squares (1..200)")] int height = 100,
        [Description("Lowest level drawn (basements are negative)")] int zMin = 0,
        [Description("Highest level drawn")] int zMax = 0,
        [Description("Points or rectangles to draw")] MarkInput[]? marks = null,
        [Description("Also draw the server's spawn points in the area")] bool spawns = false,
        [Description("Title in the corner")] string? title = null,
        [Description("PNG file to write; default a file in the temp folder")] string? path = null,
        [Description("Server name; default: the first server")] string? server = null)
    {
        if (width is < 1 or > IsoScene.MaxSide || height is < 1 or > IsoScene.MaxSide) throw new McpException($"width and height must be 1..{IsoScene.MaxSide}");
        IsoScene scene;
        lock (ctx.Gate)
        {
            var cfg = Open(server);
            var lots = ctx.Workspace.LotsFor(cfg);
            if (lots.Folders.Count == 0) throw new McpException("No map files found: is the game folder known?");
            var packs = ctx.Workspace.PacksFor(cfg);
            if (packs.SpriteCount == 0) throw new McpException("No texture packs found in the game folder");
            var all = Marks(marks);
            if (spawns) all.AddRange(MapView.SpawnMarks(ctx.Workspace, cfg, x, y, width, height));
            scene = IsoScene.Build(lots, packs, x, y, width, height, zMin, zMax, null, all, ctx.Workspace.ErosionFor(cfg));
        }
        var png = IsoPicture.Render(scene, title);
        var file = PictureFile(path, $"place_{x}_{y}_{width}x{height}_z{scene.ZMin}-{scene.ZMax}.png");
        return Picture(png, file, new
        {
            file, area = new[] { x, y, width, height }, levels = new[] { scene.ZMin, scene.ZMax }, size = new[] { scene.Width, scene.Height },
            scale = Math.Round(scene.Scale, 4), squares = scene.Squares, sprites = scene.Draws.Count,
            missing = scene.Missing.OrderByDescending(kv => kv.Value).Take(20).ToDictionary(),
        });
    }

    [McpServerTool(Name = "online_players", ReadOnly = true, Idempotent = true)]
    [Description("Who is on the running server now (RCON \"players\"); host is the player hosting it from the game (Host), who cannot be kicked here. The server must run with an RCON password (enable_rcon).")]
    public Task<string> OnlinePlayers(
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language of error messages: uk or en")] string? lang = null) =>
        RconRun(server, lang, async cfg => new { players = await RconApi.PlayersAsync(cfg), host = ServerProcess.HostPlayer(cfg.ProfileDir, cfg.Name) });

    [McpServerTool(Name = "rcon", Destructive = true)]
    [Description("Acts on the running server through RCON: message (text to everyone), kick (user, optional text = reason), save (the world), quit (save and stop the server), or raw (command = any admin command without the slash, e.g. help, setaccesslevel \"name\" moderator). Returns the server's reply.")]
    public Task<string> RconCommand(
        [Description("message, kick, save, quit or raw")] string action,
        [Description("Text of the message, or the kick reason")] string? text = null,
        [Description("Player for kick")] string? user = null,
        [Description("Command for raw")] string? command = null,
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language of error messages: uk or en")] string? lang = null) =>
        RconRun(server, lang, async cfg =>
        {
            var cmd = action == "raw" ? (command ?? "").Trim().TrimStart('/') : RconApi.Command(action, user, text);
            if (cmd.Length == 0) throw new RconException("rcon.empty");
            RconApi.CheckAction(cfg, action, user);
            var reply = Translations.Clean(await RconApi.RunAsync(cfg, cmd));
            var refused = RconApi.ReplyError(action, reply);
            return new { ok = refused is null, command = cmd, reply, error = refused is null ? null : AppTexts.Load(Lang(lang)).Error(new ValueError(refused, user ?? "")) };
        });

    private string SaveSpawns(ServerConfig cfg, List<SpawnRegion> regions, string? lang)
    {
        var texts = AppTexts.Load(Lang(lang));
        var r = Spawns.Save(cfg, regions);
        return Json(new
        {
            ok = r.Ok,
            written = r.Written,
            backup = r.BackupDir,
            errors = r.Errors.Select(e => new { region = e.Region, error = texts.Error(new ValueError(e.Code, e.Args.Select(a => Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture) ?? "").ToArray())) }),
            regions = r.Ok ? Spawns.Load(cfg, ctx.Workspace.GameDir, ctx.Workspace.ModsFor(cfg)).Regions.Select(x => SpawnApi.View(x, false)) : null,
            note = r.Ok ? "Takes effect on the next server start." : "Nothing was written.",
        });
    }
}
