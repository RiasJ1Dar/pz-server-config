using System.Text.Json.Nodes;

namespace PzCfg.Core;

/// <summary>Players and roles for the window and MCP: one state shape and one set of actions over ServerDb.</summary>
public static class PlayersApi
{
    public static JsonObject State(ServerConfig cfg)
    {
        var s = ServerDb.Read(cfg);
        var running = ServerProcess.Find(cfg.ProfileDir, cfg.Name);
        var names = s.Roles.ToDictionary(r => r.Id, r => r.Name);
        return new JsonObject
        {
            ["server"] = cfg.Name,
            ["path"] = s.Path,
            ["exists"] = s.Exists,
            ["running"] = new JsonArray(running.Select(p => (JsonNode)p).ToArray()),
            ["roles"] = new JsonArray(s.Roles.Select(r => (JsonNode)new JsonObject
            {
                ["id"] = r.Id,
                ["name"] = r.Name,
                ["description"] = r.Description,
                ["color"] = new JsonArray(r.Color.Select(v => (JsonNode)Math.Round(v, 3)).ToArray()),
                ["readOnly"] = r.ReadOnly,
                ["technical"] = r.ReadOnly && ServerDb.TechnicalRoles.Contains(r.Name),
                ["position"] = r.Position,
                ["capabilities"] = new JsonArray(r.Capabilities.Select(c => (JsonNode)c).ToArray()),
                ["players"] = r.Players,
            }).ToArray()),
            ["defaults"] = new JsonArray(ServerDb.DefaultKeys.Select(d => (JsonNode)new JsonObject
            {
                ["key"] = d.Key,
                ["role"] = s.Defaults.TryGetValue(d.Key, out var id) ? id : null,
                ["roleName"] = s.Defaults.TryGetValue(d.Key, out var id2) && names.TryGetValue(id2, out var n) ? n : null,
            }).ToArray()),
            ["players"] = new JsonArray(s.Players.Select(p => (JsonNode)new JsonObject
            {
                ["username"] = p.Username,
                ["role"] = p.Role,
                ["roleName"] = names.GetValueOrDefault(p.Role),
                ["steamId"] = p.SteamId,
                ["lastConnection"] = p.LastConnection,
                ["displayName"] = p.DisplayName,
                ["hasPassword"] = p.HasPassword,
            }).ToArray()),
            ["bannedIds"] = new JsonArray(s.BannedIds.Select(b => (JsonNode)new JsonObject { ["steamId"] = b.Value, ["reason"] = b.Reason }).ToArray()),
            ["bannedIps"] = new JsonArray(s.BannedIps.Select(b => (JsonNode)new JsonObject { ["ip"] = b.Value, ["username"] = b.Username, ["reason"] = b.Reason }).ToArray()),
            ["capabilities"] = new JsonArray(s.Capabilities.Select(c => (JsonNode)c).ToArray()),
            ["groups"] = Groups(s.Capabilities),
        };
    }

    /// <summary>The capability groups, each with the capabilities this database knows; the rest go to "other".</summary>
    private static JsonArray Groups(IReadOnlyList<string> all)
    {
        var known = all.ToHashSet();
        var used = new HashSet<string>();
        var list = new JsonArray();
        foreach (var (id, caps) in ServerDb.CapabilityGroups)
        {
            var present = caps.Where(known.Contains).ToList();
            used.UnionWith(present);
            if (present.Count > 0) list.Add(new JsonObject { ["id"] = id, ["capabilities"] = new JsonArray(present.Select(c => (JsonNode)c).ToArray()) });
        }
        var rest = all.Where(c => !used.Contains(c)).ToList();
        if (rest.Count > 0) list.Add(new JsonObject { ["id"] = "other", ["capabilities"] = new JsonArray(rest.Select(c => (JsonNode)c).ToArray()) });
        return list;
    }

    private static string Str(JsonObject p, string key) => p[key]?.GetValue<string>() ?? throw new ServerDbException("db.missingArg", key);
    private static string? OptStr(JsonObject p, string key) => p[key]?.GetValue<string>();

    /// <summary>The id of a role given as "role" (name or id) or "roleId".</summary>
    public static int? RoleArg(ServerConfig cfg, JsonObject p, string key = "role")
    {
        var node = p[key] ?? p[key + "Id"];
        if (node is null) return null;
        if (node.GetValueKind() == System.Text.Json.JsonValueKind.Number) return node.GetValue<int>();
        var name = node.GetValue<string>();
        if (int.TryParse(name, out var n)) return n;
        return ServerDb.Read(cfg).Roles.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))?.Id
               ?? throw new ServerDbException("db.noRole", name);
    }

    /// <summary>Runs one change; refused while the server runs. Returns the backup folder.</summary>
    public static string Apply(ServerConfig cfg, string action, JsonObject p)
    {
        if (ServerProcess.Find(cfg.ProfileDir, cfg.Name).Count > 0) throw new ServerDbException("db.running");
        bool Ban() => p["ban"]?.GetValue<bool>() ?? true;
        switch (action)
        {
            case "saveRole":
            {
                var r = p["role"] as JsonObject ?? p;
                var caps = r["capabilities"]?.AsArray().Select(n => n!.GetValue<string>()).ToList() ?? [];
                var color = r["color"]?.AsArray().Select(n => n!.GetValue<double>()).ToArray();
                return ServerDb.SaveRole(cfg, new RoleInput(r["id"]?.GetValue<int>(), Str(r, "name"), OptStr(r, "description"), color, caps,
                    RoleArg(cfg, r, "after"), RoleArg(cfg, r, "replaces")), out _);
            }
            case "deleteRole": return ServerDb.DeleteRole(cfg, RoleArg(cfg, p) ?? throw new ServerDbException("db.missingArg", "role"));
            case "setDefault": return ServerDb.SetDefaultRole(cfg, Str(p, "key"), RoleArg(cfg, p) ?? throw new ServerDbException("db.missingArg", "role"));
            case "setRole": return ServerDb.SetPlayerRole(cfg, Str(p, "username"), RoleArg(cfg, p) ?? throw new ServerDbException("db.missingArg", "role"));
            case "addPlayer": return ServerDb.AddPlayer(cfg, Str(p, "username"), OptStr(p, "password") ?? "", RoleArg(cfg, p));
            case "setPassword": return ServerDb.SetPassword(cfg, Str(p, "username"), Str(p, "password"));
            case "removePlayer": return ServerDb.RemovePlayer(cfg, Str(p, "username"));
            case "banPlayer": return ServerDb.BanPlayer(cfg, Str(p, "username"), Ban());
            case "banSteamId": return ServerDb.BanSteamId(cfg, Str(p, "steamId"), OptStr(p, "reason"), Ban());
            case "banIp": return ServerDb.BanIp(cfg, Str(p, "ip"), OptStr(p, "username"), OptStr(p, "reason"), Ban());
            default: throw new ServerDbException("db.badAction", action);
        }
    }
}
