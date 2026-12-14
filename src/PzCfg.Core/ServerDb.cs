using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace PzCfg.Core;

public sealed record RoleInfo(int Id, string Name, string Description, double[] Color, bool ReadOnly, int Position, IReadOnlyList<string> Capabilities, int Players);

public sealed record PlayerInfo(int Id, string Username, int Role, string? SteamId, string? LastConnection, string? DisplayName, bool HasPassword);

public sealed record BanInfo(string Value, string? Username, string? Reason);

public sealed record ServerDbState(
    string Path,
    bool Exists,
    IReadOnlyList<RoleInfo> Roles,
    IReadOnlyDictionary<string, int> Defaults,
    IReadOnlyList<PlayerInfo> Players,
    IReadOnlyList<BanInfo> BannedIds,
    IReadOnlyList<BanInfo> BannedIps,
    IReadOnlyList<string> Capabilities);

/// <summary>Input for a custom role: Id null = a new role.</summary>
/// <param name="After">Role whose level the role gets: it is placed right after that role (like moving it there in the game's list).</param>
/// <param name="Replaces">A built-in role this new role takes the place of: its players and the defaults pointing to it move to the new role.</param>
public sealed record RoleInput(int? Id, string Name, string? Description, double[]? Color, IReadOnlyList<string> Capabilities, int? After = null, int? Replaces = null);

/// <summary>
/// The server's own database, &lt;profile&gt;\db\&lt;server&gt;.db (SQLite): roles, their capabilities, default roles,
/// accounts (table whitelist) and bans. The game keeps roles in memory while it runs and writes them back,
/// so the database is changed only while the server is stopped; every change backs the file up first.
/// </summary>
public static class ServerDb
{
    /// <summary>Roles the game defines in code (Roles.addStatic): shown, never changed or deleted.</summary>
    public static readonly string[] BuiltInRoles = ["banned", "user", "priority", "observer", "gm", "moderator", "admin"];

    /// <summary>Built-in roles the game itself depends on; they can be copied but not replaced.</summary>
    public static readonly string[] TechnicalRoles = ["banned", "user"];

    /// <summary>Keys of the defaultRoles table and the built-in role the game falls back to.</summary>
    public static readonly (string Key, string Fallback)[] DefaultKeys =
    [
        ("defaultForBanned", "banned"), ("defaultForNewUser", "user"), ("defaultForUser", "user"),
        ("defaultForPriorityUser", "priority"), ("defaultForObserver", "observer"), ("defaultForGM", "gm"),
        ("defaultForOverseer", "gm"), ("defaultForModerator", "moderator"), ("defaultForAdmin", "admin"),
    ];

    /// <summary>Capabilities of Build 42.23 (zombie.characters.Capability), in the game's order; None is left out.</summary>
    public static readonly string[] KnownCapabilities =
    [
        "LoginOnServer", "PriorityLogin", "CantBeKickedIfTooLaggy", "ToggleGodModHimself", "ToggleInvisibleHimself",
        "ToggleInvincibleHimself", "ToggleNoclipHimself", "SeePlayersConnected", "TeleportToPlayer", "TeleportToCoordinates",
        "SeePublicServerOptions", "CanOpenLockedDoors", "CanGoInsideSafehouses", "CanAlwaysJoinServer", "SeesInvisiblePlayers",
        "CanSeeMessageForAdmin", "PVPLogTool", "CanSeePlayersStats", "CantBeKickedByAnticheat", "CantBeKickedByUser",
        "CantBeBannedByAnticheat", "CantBeBannedByUser", "SeeWorldMap", "CanMedicalCheat", "UIManagerProcessCommands",
        "UseDebugContextMenu", "ToggleGodModEveryone", "ToggleInvisibleEveryone", "ToggleNoclipEveryone",
        "TeleportPlayerToAnotherPlayer", "MakeEventsAlarmGunshot", "StartStopRain", "AddItem", "AddXP", "SeeNetworkUsers",
        "UseLootZed", "UseLootLog", "CreateHorde", "CreateStory", "KickUser", "DisplayServerMessage",
        "CanModifyPlayerStatsInThePlayerStatsUI", "CanModifyBodyStats", "AdminChat", "HideFromSteamUserList",
        "ToggleWriteRoleNameAbove", "BanUnbanUser", "EditMapSymbols", "ManipulateWhitelist", "ChangeAccessLevel",
        "CanSetupSafehouses", "CanSetupNonPVPZone", "FactionCheat", "AnswerTickets", "RolesRead", "ToggleUnlimitedEndurance",
        "ToggleKnowAllRecipes", "ToggleUnlimitedAmmo", "ToggleUnlimitedCarry", "UseMovablesCheat", "UseFastMoveCheat",
        "UseBuildCheat", "UseFarmingCheat", "UseFishingCheat", "UseHealthCheat", "UseMechanicsCheat",
        "UseTimedActionInstantCheat", "UseZombieDontAttackCheat", "GeneralCheats", "ModifyNetworkUsers", "EditItem",
        "GetSteamScoreboard", "GetStatistic", "SandboxOptions", "ReadUserLog", "AddUserlog", "WorkWithUserlog",
        "ClimateManager", "InspectPlayerInventory", "AnimalCheats", "DebugConsole", "PopmanManage", "ManipulateVehicle",
        "ManipulateMods", "ManipulateZombie", "CanSeeAll", "CanHearAll", "UseBrushToolManager", "IgnoreChatSlowMode",
        "EmptyLinesInChat", "SaveWorld", "QuitWorld", "ChangeAndReloadServerOptions", "ReloadLuaFiles", "BypassLuaChecksum",
        "RolesWrite", "ConnectWithDebug",
    ];

    /// <summary>Groups of capabilities for the role editor; a capability in no group is shown under "other".</summary>
    public static readonly (string Id, string[] Capabilities)[] CapabilityGroups =
    [
        ("login", ["LoginOnServer", "PriorityLogin", "CanAlwaysJoinServer", "CantBeKickedIfTooLaggy", "ConnectWithDebug", "BypassLuaChecksum", "HideFromSteamUserList"]),
        ("protect", ["CantBeKickedByAnticheat", "CantBeKickedByUser", "CantBeBannedByAnticheat", "CantBeBannedByUser"]),
        ("self", ["ToggleGodModHimself", "ToggleInvisibleHimself", "ToggleInvincibleHimself", "ToggleNoclipHimself", "ToggleUnlimitedEndurance",
            "ToggleKnowAllRecipes", "ToggleUnlimitedAmmo", "ToggleUnlimitedCarry", "UseFastMoveCheat", "UseTimedActionInstantCheat",
            "UseZombieDontAttackCheat", "UseBuildCheat", "UseMovablesCheat", "UseFarmingCheat", "UseFishingCheat", "UseHealthCheat",
            "UseMechanicsCheat", "CanMedicalCheat", "AnimalCheats", "GeneralCheats", "FactionCheat", "ToggleWriteRoleNameAbove"]),
        ("others", ["ToggleGodModEveryone", "ToggleInvisibleEveryone", "ToggleNoclipEveryone", "CanModifyPlayerStatsInThePlayerStatsUI",
            "CanModifyBodyStats", "InspectPlayerInventory", "CanSeePlayersStats"]),
        ("move", ["TeleportToPlayer", "TeleportToCoordinates", "TeleportPlayerToAnotherPlayer", "CanOpenLockedDoors", "CanGoInsideSafehouses", "SeeWorldMap"]),
        ("info", ["SeePlayersConnected", "SeesInvisiblePlayers", "SeePublicServerOptions", "CanSeeAll", "CanHearAll", "SeeNetworkUsers",
            "GetSteamScoreboard", "GetStatistic", "PVPLogTool", "UseLootLog", "CanSeeMessageForAdmin"]),
        ("items", ["AddItem", "AddXP", "EditItem", "UseLootZed", "UseBrushToolManager"]),
        ("world", ["StartStopRain", "ClimateManager", "MakeEventsAlarmGunshot", "CreateHorde", "CreateStory", "ManipulateZombie",
            "ManipulateVehicle", "PopmanManage", "EditMapSymbols", "CanSetupSafehouses", "CanSetupNonPVPZone", "SaveWorld"]),
        ("chat", ["AdminChat", "DisplayServerMessage", "IgnoreChatSlowMode", "EmptyLinesInChat", "AnswerTickets"]),
        ("moderation", ["KickUser", "BanUnbanUser", "ManipulateWhitelist", "ChangeAccessLevel", "ModifyNetworkUsers", "ReadUserLog", "AddUserlog", "WorkWithUserlog"]),
        ("admin", ["RolesRead", "RolesWrite", "SandboxOptions", "ChangeAndReloadServerOptions", "ReloadLuaFiles", "ManipulateMods",
            "QuitWorld", "DebugConsole", "UseDebugContextMenu", "UIManagerProcessCommands"]),
    ];

    public const int MaxRoleName = 64;
    public const int MaxRoleDescription = 512;
    public const int MaxRoles = 255;

    public static string PathFor(ServerConfig cfg) => System.IO.Path.Combine(cfg.ProfileDir, "db", cfg.Name + ".db");

    private static SqliteConnection Open(string path, bool write)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 5,
        };
        var c = new SqliteConnection(cs.ToString());
        c.Open();
        return c;
    }

    public static ServerDbState Read(ServerConfig cfg)
    {
        var path = PathFor(cfg);
        if (!File.Exists(path)) return new ServerDbState(path, false, [], new Dictionary<string, int>(), [], [], [], KnownCapabilities);
        using var c = Open(path, false);
        var caps = new Dictionary<int, List<string>>();
        foreach (var (name, role) in Rows(c, "SELECT name, role FROM capabilities", r => (r.GetString(0), r.IsDBNull(1) ? -1 : r.GetInt32(1))))
        {
            if (!caps.TryGetValue(role, out var l)) caps[role] = l = [];
            l.Add(name);
        }
        var players = Rows(c, "SELECT id, username, role, steamid, lastConnection, displayName, password FROM whitelist WHERE world = $w ORDER BY LOWER(username)",
            r => new PlayerInfo(r.GetInt32(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetInt32(2), Str(r, 3), Str(r, 4), Str(r, 5), !string.IsNullOrEmpty(Str(r, 6))),
            ("$w", cfg.Name));
        var count = players.GroupBy(p => p.Role).ToDictionary(g => g.Key, g => g.Count());
        var roles = Rows(c, "SELECT id, name, description, colorR, colorG, colorB, readonly, position FROM role ORDER BY position, id",
            r => new RoleInfo(r.GetInt32(0), r.GetString(1), Str(r, 2) ?? "", [r.GetDouble(3), r.GetDouble(4), r.GetDouble(5)],
                !r.IsDBNull(6) && r.GetBoolean(6), r.GetInt32(7),
                caps.TryGetValue(r.GetInt32(0), out var l) ? l.OrderBy(n => Array.IndexOf(KnownCapabilities, n) is var i && i < 0 ? int.MaxValue : i).ToList() : [],
                count.GetValueOrDefault(r.GetInt32(0))));
        var defaults = Rows(c, "SELECT name, role FROM defaultRoles", r => (r.GetString(0), r.IsDBNull(1) ? -1 : r.GetInt32(1)))
            .GroupBy(d => d.Item1).ToDictionary(g => g.Key, g => g.First().Item2);
        var ids = Rows(c, "SELECT steamid, reason FROM bannedid ORDER BY steamid", r => new BanInfo(r.GetString(0), null, Str(r, 1)));
        var ips = Rows(c, "SELECT ip, username, reason FROM bannedip ORDER BY ip", r => new BanInfo(r.GetString(0), Str(r, 1), Str(r, 2)));
        var allCaps = KnownCapabilities.Concat(caps.Values.SelectMany(l => l).Where(n => n != "None")).Distinct().ToList();
        return new ServerDbState(path, true, roles, defaults, players, ids, ips, allCaps);
    }

    private static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture);

    private static List<T> Rows<T>(SqliteConnection c, string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    private static int Exec(SqliteConnection c, SqliteTransaction tx, string sql, params (string, object?)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }

    private static T? Scalar<T>(SqliteConnection c, SqliteTransaction? tx, string sql, params (string, object?)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        var o = cmd.ExecuteScalar();
        if (o is null || o is DBNull) return default;
        var type = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(o, type, CultureInfo.InvariantCulture);
    }

    /// <summary>The stored form of a password, as the server makes it: BCrypt (fixed salt of PZcrypt) of the MD5 hex.</summary>
    public static string HashPassword(string password)
    {
        if (password.Length == 0) return "";
        var md5 = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(password)));
        return BCrypt.Net.BCrypt.HashPassword(md5, "$2a$12$O/BFHoDFPrfFaNPAACmWpu");
    }

    /// <summary>Copies the database (and the server's files) to a new backup folder, then runs the change in one transaction.</summary>
    private static string Change(ServerConfig cfg, string reason, Action<SqliteConnection, SqliteTransaction> change)
    {
        var path = PathFor(cfg);
        if (!File.Exists(path)) throw new ServerDbException("db.missing");
        var backup = Backups.Create(cfg, reason);
        File.Copy(path, System.IO.Path.Combine(backup, System.IO.Path.GetFileName(path)), overwrite: true);
        using var c = Open(path, true);
        using var tx = c.BeginTransaction();
        change(c, tx);
        tx.Commit();
        return backup;
    }

    private static int RoleIdByName(SqliteConnection c, SqliteTransaction? tx, string name) =>
        Scalar<int?>(c, tx, "SELECT id FROM role WHERE name = $n", ("$n", name)) ?? throw new ServerDbException("db.noRole", name);

    private static (string Name, bool ReadOnly) RoleById(SqliteConnection c, SqliteTransaction? tx, int id)
    {
        var name = Scalar<string>(c, tx, "SELECT name FROM role WHERE id = $id", ("$id", id)) ?? throw new ServerDbException("db.noRole", id.ToString(CultureInfo.InvariantCulture));
        return (name, Scalar<long>(c, tx, "SELECT readonly FROM role WHERE id = $id", ("$id", id)) != 0);
    }

    /// <summary>Adds or changes a custom role. Returns the backup folder.</summary>
    public static string SaveRole(ServerConfig cfg, RoleInput input, out int id)
    {
        var name = (input.Name ?? "").Trim();
        if (name.Length is 0 or > MaxRoleName) throw new ServerDbException("db.roleName", MaxRoleName.ToString(CultureInfo.InvariantCulture));
        var desc = (input.Description ?? "").Trim();
        if (desc.Length > MaxRoleDescription) throw new ServerDbException("db.roleDescription", MaxRoleDescription.ToString(CultureInfo.InvariantCulture));
        var known = Read(cfg).Capabilities.ToHashSet();
        var caps = input.Capabilities.Distinct().ToList();
        if (caps.FirstOrDefault(n => !known.Contains(n)) is { } bad) throw new ServerDbException("db.badCapability", bad);
        var color = input.Color is { Length: 3 } col ? col.Select(v => Math.Clamp(v, 0, 1)).ToArray() : [0.9, 0.9, 0.9];
        int result = 0;
        var backup = Change(cfg, "roles", (c, tx) =>
        {
            var other = Scalar<int?>(c, tx, "SELECT id FROM role WHERE LOWER(name) = LOWER($n)", ("$n", name));
            if (input.Id is { } existing)
            {
                var (_, ro) = RoleById(c, tx, existing);
                if (ro) throw new ServerDbException("db.roleReadOnly");
                if (other is { } o && o != existing) throw new ServerDbException("db.roleExists", name);
                if (input.Replaces is not null) throw new ServerDbException("db.badReplace");
                Exec(c, tx, "UPDATE role SET name = $n, description = $d, colorR = $r, colorG = $g, colorB = $b WHERE id = $id AND readonly = 0",
                    ("$n", name), ("$d", desc), ("$r", color[0]), ("$g", color[1]), ("$b", color[2]), ("$id", existing));
                if (input.After is { } after && after != existing)
                    Exec(c, tx, "UPDATE role SET position = $p WHERE id = $id", ("$p", PositionAfter(c, tx, after, existing)), ("$id", existing));
                result = existing;
            }
            else
            {
                if (other is not null) throw new ServerDbException("db.roleExists", name);
                if (Scalar<long>(c, tx, "SELECT COUNT(*) FROM role") >= MaxRoles) throw new ServerDbException("db.tooManyRoles");
                if (input.Replaces is { } rep)
                {
                    var (repName, repRo) = RoleById(c, tx, rep);
                    if (!repRo || TechnicalRoles.Contains(repName)) throw new ServerDbException("db.badReplace");
                }
                // Like Roles.addRole: without a level a new role goes first in the list.
                var pos = (input.After ?? input.Replaces) is { } a ? PositionAfter(c, tx, a, null)
                    : (Scalar<long?>(c, tx, "SELECT MIN(position) FROM role") ?? 1000) - 1;
                Exec(c, tx, "INSERT INTO role (name, description, colorR, colorG, colorB, readonly, position) VALUES ($n, $d, $r, $g, $b, 0, $p)",
                    ("$n", name), ("$d", desc), ("$r", color[0]), ("$g", color[1]), ("$b", color[2]), ("$p", pos));
                result = Scalar<int>(c, tx, "SELECT last_insert_rowid()");
                if (input.Replaces is { } r)
                {
                    Exec(c, tx, "UPDATE whitelist SET role = $n WHERE role = $o", ("$n", result), ("$o", r));
                    Exec(c, tx, "UPDATE defaultRoles SET role = $n WHERE role = $o", ("$n", result), ("$o", r));
                }
            }
            Exec(c, tx, "DELETE FROM capabilities WHERE role = $id", ("$id", result));
            foreach (var cap in caps)
                Exec(c, tx, "INSERT INTO capabilities (name, role) VALUES ($n, $id)", ("$n", cap), ("$id", result));
        });
        id = result;
        return backup;
    }

    /// <summary>
    /// The position right after a role and the custom roles already behind it, below the next built-in role.
    /// The game keeps custom roles in such slots (Roles.updatePositions: built-in position + 1, + 2, …).
    /// </summary>
    private static long PositionAfter(SqliteConnection c, SqliteTransaction tx, int afterId, int? self)
    {
        RoleById(c, tx, afterId);
        var basePos = Scalar<long>(c, tx, "SELECT position FROM role WHERE id = $id", ("$id", afterId));
        var nextBuiltIn = Scalar<long?>(c, tx, "SELECT MIN(position) FROM role WHERE readonly = 1 AND position > $p", ("$p", basePos)) ?? long.MaxValue;
        var last = Scalar<long?>(c, tx, "SELECT MAX(position) FROM role WHERE position >= $p AND position < $n AND id <> $self",
            ("$p", basePos), ("$n", nextBuiltIn), ("$self", self ?? -1)) ?? basePos;
        if (last + 1 >= nextBuiltIn) throw new ServerDbException("db.tooManyRoles");
        return last + 1;
    }

    /// <summary>Deletes a custom role: its players get the role for users and defaults pointing to it go back to the built-in ones, as the game does.</summary>
    public static string DeleteRole(ServerConfig cfg, int id) => Change(cfg, "roles", (c, tx) =>
    {
        var (_, ro) = RoleById(c, tx, id);
        if (ro) throw new ServerDbException("db.roleReadOnly");
        var userRole = Scalar<int?>(c, tx, "SELECT role FROM defaultRoles WHERE name = 'defaultForUser'") is { } u && u != id ? u : RoleIdByName(c, tx, "user");
        Exec(c, tx, "UPDATE whitelist SET role = $u WHERE role = $id", ("$u", userRole), ("$id", id));
        foreach (var (key, fallback) in DefaultKeys)
            Exec(c, tx, "UPDATE defaultRoles SET role = $f WHERE name = $k AND role = $id", ("$f", RoleIdByName(c, tx, fallback)), ("$k", key), ("$id", id));
        Exec(c, tx, "DELETE FROM capabilities WHERE role = $id", ("$id", id));
        Exec(c, tx, "DELETE FROM role WHERE id = $id AND readonly = 0", ("$id", id));
    });

    public static string SetDefaultRole(ServerConfig cfg, string key, int roleId)
    {
        if (DefaultKeys.All(d => d.Key != key)) throw new ServerDbException("db.badDefault", key);
        return Change(cfg, "roles", (c, tx) =>
        {
            RoleById(c, tx, roleId);
            if (Exec(c, tx, "UPDATE defaultRoles SET role = $r WHERE name = $k", ("$r", roleId), ("$k", key)) == 0)
                Exec(c, tx, "INSERT INTO defaultRoles (name, role) VALUES ($k, $r)", ("$k", key), ("$r", roleId));
        });
    }

    private static int PlayerId(SqliteConnection c, SqliteTransaction tx, ServerConfig cfg, string username) =>
        Scalar<int?>(c, tx, "SELECT id FROM whitelist WHERE username = $u AND world = $w", ("$u", username), ("$w", cfg.Name))
        ?? throw new ServerDbException("db.noPlayer", username);

    public static string SetPlayerRole(ServerConfig cfg, string username, int roleId) => Change(cfg, "players", (c, tx) =>
    {
        RoleById(c, tx, roleId);
        var id = PlayerId(c, tx, cfg, username);
        Exec(c, tx, "UPDATE whitelist SET role = $r WHERE id = $id", ("$r", roleId), ("$id", id));
    });

    public static bool IsValidUsername(string name) =>
        name.Length is > 0 and <= 64 && name.Trim() == name && !name.Any(char.IsControl);

    /// <summary>A new account, as /adduser makes it: password stored the server's way, role for new users unless given.</summary>
    public static string AddPlayer(ServerConfig cfg, string username, string password, int? roleId)
    {
        if (!IsValidUsername(username)) throw new ServerDbException("db.badUsername");
        return Change(cfg, "players", (c, tx) =>
        {
            if (Scalar<int?>(c, tx, "SELECT id FROM whitelist WHERE LOWER(username) = LOWER($u) AND world = $w", ("$u", username), ("$w", cfg.Name)) is not null)
                throw new ServerDbException("db.playerExists", username);
            var role = roleId ?? Scalar<int?>(c, tx, "SELECT role FROM defaultRoles WHERE name = 'defaultForNewUser'") ?? RoleIdByName(c, tx, "user");
            RoleById(c, tx, role);
            Exec(c, tx, "INSERT INTO whitelist (world, username, password, authType, role) VALUES ($w, $u, $p, 1, $r)",
                ("$w", cfg.Name), ("$u", username), ("$p", HashPassword(password)), ("$r", role));
        });
    }

    public static string SetPassword(ServerConfig cfg, string username, string password) => Change(cfg, "players", (c, tx) =>
    {
        var id = PlayerId(c, tx, cfg, username);
        Exec(c, tx, "UPDATE whitelist SET password = $p, authType = 1 WHERE id = $id", ("$p", HashPassword(password)), ("$id", id));
    });

    /// <summary>Removes an account. The character in the world save stays; the name can register again unless the server is closed.</summary>
    public static string RemovePlayer(ServerConfig cfg, string username) => Change(cfg, "players", (c, tx) =>
    {
        var id = PlayerId(c, tx, cfg, username);
        Exec(c, tx, "DELETE FROM whitelist WHERE id = $id", ("$id", id));
    });

    /// <summary>Bans or un-bans a player by name, as /banuser does without IP or Steam ID: the role for banned (or for users).</summary>
    public static string BanPlayer(ServerConfig cfg, string username, bool ban)
    {
        if (!IsValidUsername(username)) throw new ServerDbException("db.badUsername");
        return Change(cfg, "bans", (c, tx) =>
        {
            var key = ban ? ("defaultForBanned", "banned") : ("defaultForUser", "user");
            var role = Scalar<int?>(c, tx, "SELECT role FROM defaultRoles WHERE name = $k", ("$k", key.Item1)) ?? RoleIdByName(c, tx, key.Item2);
            var id = Scalar<int?>(c, tx, "SELECT id FROM whitelist WHERE username = $u AND world = $w", ("$u", username), ("$w", cfg.Name));
            if (id is null)
            {
                if (!ban) throw new ServerDbException("db.noPlayer", username);
                Exec(c, tx, "INSERT INTO whitelist (world, username, role, password) VALUES ($w, $u, $r, $p)",
                    ("$w", cfg.Name), ("$u", username), ("$r", role), ("$p", HashPassword("BANNEDPASS" + username)));
            }
            else Exec(c, tx, "UPDATE whitelist SET role = $r WHERE id = $id", ("$r", role), ("$id", id));
        });
    }

    public static bool IsValidSteamId(string id) => id.Length is >= 5 and <= 20 && id.All(char.IsAsciiDigit);

    public static string BanSteamId(ServerConfig cfg, string steamId, string? reason, bool ban)
    {
        if (!IsValidSteamId(steamId)) throw new ServerDbException("db.badSteamId");
        return Change(cfg, "bans", (c, tx) =>
        {
            Exec(c, tx, "DELETE FROM bannedid WHERE steamid = $s", ("$s", steamId));
            if (ban) Exec(c, tx, "INSERT INTO bannedid (steamid, reason) VALUES ($s, $r)", ("$s", steamId), ("$r", reason ?? ""));
        });
    }

    /// <summary>A full IPv4 (four numbers) or IPv6 address; short forms like 1.2.3 that .NET also accepts are refused.</summary>
    public static bool IsValidIp(string ip) =>
        System.Net.IPAddress.TryParse(ip, out _) && (ip.Contains(':') || ip.Split('.').Length == 4);

    public static string BanIp(ServerConfig cfg, string ip, string? username, string? reason, bool ban)
    {
        if (!IsValidIp(ip)) throw new ServerDbException("db.badIp");
        return Change(cfg, "bans", (c, tx) =>
        {
            Exec(c, tx, "DELETE FROM bannedip WHERE ip = $ip", ("$ip", ip));
            if (ban) Exec(c, tx, "INSERT INTO bannedip (ip, username, reason) VALUES ($ip, $u, $r)", ("$ip", ip), ("$u", username), ("$r", reason ?? ""));
        });
    }
}

/// <summary>A refused database change; Code is a key of the "err" texts, Args fill its {0}, {1}.</summary>
public sealed class ServerDbException(string code, params string[] args) : InvalidOperationException(code)
{
    public string Code { get; } = code;
    public string[] Args { get; } = args;
}
