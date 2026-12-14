using System.ComponentModel;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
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
                    "Changes take effect on the next server start. Use list_servers first, then find options with get_options.";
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
    public object Gate { get; } = new();

    public McpContext(CliOptions o)
    {
        Workspace = new Workspace(o.Profile is not null && Directory.Exists(o.Profile) ? o.Profile : null);
        Lang = o.Lang is not null && AppTexts.Languages.Contains(o.Lang) ? o.Lang : "en";
        DefaultServer = o.Server;
    }
}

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

    private ServerConfig Open(string? server)
    {
        server ??= ctx.DefaultServer ?? ctx.Workspace.Servers().FirstOrDefault()
            ?? throw new InvalidOperationException($"No servers in {ctx.Workspace.ProfileDir}\\Server");
        if (!ctx.Workspace.Servers().Contains(server, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"No server named '{server}'. Servers: {string.Join(", ", ctx.Workspace.Servers())}");
        return ctx.Workspace.Open(server);
    }

    private OptionDef Resolve(string key, string? kind)
    {
        if (key.StartsWith("server:", StringComparison.OrdinalIgnoreCase)) return Resolve(key[7..], "server");
        if (key.StartsWith("sandbox:", StringComparison.OrdinalIgnoreCase)) return Resolve(key[8..], "sandbox");
        var s = ctx.Workspace.Schema;
        if (kind is not null)
            return s.Find(kind.Equals("sandbox", StringComparison.OrdinalIgnoreCase) ? OptionKind.Sandbox : OptionKind.Server, key)
                ?? throw new InvalidOperationException($"Unknown {kind} option '{key}'");
        var a = s.Find(OptionKind.Server, key);
        var b = s.Find(OptionKind.Sandbox, key);
        if (a is not null && b is not null) throw new InvalidOperationException($"'{key}' exists in both files; give kind");
        return a ?? b ?? throw new InvalidOperationException($"Unknown option '{key}'. Use get_options with a query to find it.");
    }

    [McpServerTool(Name = "list_servers", ReadOnly = true, Idempotent = true)]
    [Description("Lists the servers in the game profile (Server\\*.ini), the profile and game folders, and the bundled settings schema version.")]
    public string ListServers()
    {
        lock (ctx.Gate)
        {
            var ws = ctx.Workspace;
            return Json(new
            {
                profile = ws.ProfileDir,
                servers = ws.Servers(),
                gameDir = ws.GameDir,
                schemaVersion = ws.Schema.GameVersion,
                note = "Changes take effect on the next server start. The server rewrites these files when it starts.",
            });
        }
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
            var cfg = Open(server);
            var cat = ctx.Workspace.CatalogFor(cfg, Lang(lang));
            IEnumerable<OptionView> v = cat.Views(cfg);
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
            var cfg = Open(server);
            var def = Resolve(key, kind);
            return Json(ctx.Workspace.CatalogFor(cfg, Lang(lang)).View(def, cfg));
        }
    }

    [McpServerTool(Name = "list_sections", ReadOnly = true, Idempotent = true)]
    [Description("Lists the option sections (the game's menu groups and pages, plus options the menu does not show).")]
    public string ListSections(
        [Description("Server name; default: the first server")] string? server = null,
        [Description("Language: uk or en")] string? lang = null)
    {
        lock (ctx.Gate)
        {
            var cfg = Open(server);
            var cat = ctx.Workspace.CatalogFor(cfg, Lang(lang));
            return Json(cat.Sections(cat.Views(cfg)));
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
            var cfg = Open(server);
            var texts = AppTexts.Load(Lang(lang));
            var list = new List<OptionChange>();
            var errors = new List<object>();
            foreach (var c in changes)
            {
                try
                {
                    var def = Resolve(c.Key, c.Kind);
                    list.Add(new OptionChange(def.Kind, def.Key, c.Value));
                }
                catch (InvalidOperationException ex)
                {
                    errors.Add(new { key = c.Key, error = ex.Message });
                }
            }
            if (errors.Count > 0) return Json(new { ok = false, written = 0, errors });
            var r = cfg.Apply(ctx.Workspace.Schema, list);
            return Json(new
            {
                ok = r.Ok,
                written = r.Written,
                backup = r.BackupDir,
                errors = r.Errors.Select(e => new { key = e.Key, kind = e.Kind.ToString().ToLowerInvariant(), error = texts.Error(e.Error) }),
                note = r.Ok ? "Takes effect on the next server start." : "Nothing was written.",
            });
        }
    }

    [McpServerTool(Name = "list_backups", ReadOnly = true, Idempotent = true)]
    [Description("Lists the backups this program made of a server's files, newest first.")]
    public string ListBackups([Description("Server name; default: the first server")] string? server = null)
    {
        lock (ctx.Gate)
        {
            return Json(Backups.List(Open(server)).Select(b => new { b.Id, time = b.Time.ToString("yyyy-MM-dd HH:mm:ss"), b.Reason, b.Files }));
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
            var before = Backups.Restore(Open(server), id);
            return Json(new { ok = true, previousStateBackup = before });
        }
    }
}
