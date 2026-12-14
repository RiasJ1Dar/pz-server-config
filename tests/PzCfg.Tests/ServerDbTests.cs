using Microsoft.Data.Sqlite;
using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

public sealed class ServerDbTests : IDisposable
{
    private readonly string _root;
    private readonly ServerConfig _cfg;

    public ServerDbTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "pzcfg-db-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "Server"));
        File.WriteAllText(Path.Combine(_root, "Server", "srv.ini"), "Open=true\n");
        _cfg = ServerConfig.Open(_root, "srv");
        MakeDb(ServerDb.PathFor(_cfg));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    /// <summary>The tables and built-in rows a 42.23 server creates on its first start.</summary>
    private static void MakeDb(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var c = new SqliteConnection($"Data Source={path};Pooling=False");
        c.Open();
        var sql = """
            CREATE TABLE [whitelist] ([id] INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL,[world] TEXT DEFAULT '' NULL,[username] TEXT  NULL, [password] TEXT  NULL, [lastConnection] TEXT NULL, [role] INTEGER NOT NULL, [authType] INTEGER NULL DEFAULT 1, [googleKey] TEXT NULL, [steamid] TEXT NULL, [ownerid] TEXT NULL, [displayName] TEXT NULL);
            CREATE TABLE [bannedip] ([ip] TEXT NOT NULL,[username] TEXT NULL, [reason] TEXT NULL);
            CREATE TABLE [role] ([id] INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, [name] TEXT NOT NULL,[description] TEXT NULL, [colorR] REAL NOT NULL, [colorG] REAL NOT NULL, [colorB] REAL NOT NULL, [readonly] BOOLEAN NULL DEFAULT false, [position] INTEGER NOT NULL DEFAULT -1 );
            CREATE TABLE [capabilities] ([name] TEXT NOT NULL,[role] INTEGER);
            CREATE TABLE [defaultRoles] ([name] TEXT NOT NULL,[role] INTEGER);
            CREATE TABLE [allowedsteamid] ([steamid] TEXT NOT NULL);
            CREATE TABLE [bannedid] ([steamid] TEXT NOT NULL, [reason] TEXT NULL);
            """;
        using (var cmd = c.CreateCommand()) { cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        var i = 0;
        foreach (var name in ServerDb.BuiltInRoles)
        {
            i++;
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO role (name, description, colorR, colorG, colorB, readonly, position) VALUES ($n, '', 0.5, 0.5, 0.5, 1, $p)";
            cmd.Parameters.AddWithValue("$n", name);
            cmd.Parameters.AddWithValue("$p", i * 1000);
            cmd.ExecuteNonQuery();
        }
        foreach (var (key, fallback) in ServerDb.DefaultKeys)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO defaultRoles (name, role) SELECT $k, id FROM role WHERE name = $f";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$f", fallback);
            cmd.ExecuteNonQuery();
        }
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO capabilities (name, role) SELECT 'LoginOnServer', id FROM role WHERE name = 'user';
                INSERT INTO whitelist (world, username, password, role) SELECT 'srv', 'admin', 'x', id FROM role WHERE name = 'admin';
                INSERT INTO whitelist (world, username, password, role) SELECT 'other', 'elsewhere', 'x', id FROM role WHERE name = 'user';
                """;
            cmd.ExecuteNonQuery();
        }
    }

    private int RoleId(string name) => ServerDb.Read(_cfg).Roles.Single(r => r.Name == name).Id;

    [Fact]
    public void PasswordHashMatchesWhatTheServerStores()
    {
        // pzcfgtester joined a 42.23 test server with the password "test"; this is the hash the server wrote.
        Assert.Equal("$2a$12$O/BFHoDFPrfFaNPAACmWpu4aKYDXEZpEkI3XOT38oA9QM5hySeydS", ServerDb.HashPassword("test"));
        Assert.Equal("", ServerDb.HashPassword(""));
    }

    [Fact]
    public void EveryCapabilityHasAGroupAndTextsInBothLanguages()
    {
        var grouped = ServerDb.CapabilityGroups.SelectMany(g => g.Capabilities).ToList();
        Assert.Equal(grouped.Count, grouped.Distinct().Count());
        Assert.Equal(ServerDb.KnownCapabilities.OrderBy(c => c), grouped.OrderBy(c => c));
        foreach (var lang in new[] { "uk", "en" })
        {
            var t = AppTexts.Load(lang);
            foreach (var c in ServerDb.KnownCapabilities)
                Assert.True(t.Root["caps"]?[c] is System.Text.Json.Nodes.JsonArray { Count: 2 }, lang + " " + c);
            foreach (var (id, _) in ServerDb.CapabilityGroups)
                Assert.NotEqual("cg_" + id, t.App("cg_" + id));
        }
    }

    [Fact]
    public void ReadsRolesDefaultsAndOnlyThisServersPlayers()
    {
        var s = ServerDb.Read(_cfg);
        Assert.True(s.Exists);
        Assert.Equal(ServerDb.BuiltInRoles, s.Roles.Select(r => r.Name));
        Assert.All(s.Roles, r => Assert.True(r.ReadOnly));
        Assert.Equal(["admin"], s.Players.Select(p => p.Username));
        Assert.Equal(RoleId("user"), s.Defaults["defaultForNewUser"]);
        Assert.Contains("RolesWrite", s.Capabilities);
    }

    [Fact]
    public void MissingDatabaseIsReportedNotCreated()
    {
        var other = ServerConfig.Open(_root, "fresh");
        Assert.False(ServerDb.Read(other).Exists);
        var ex = Assert.Throws<ServerDbException>(() => ServerDb.AddPlayer(other, "bob", "pw", null));
        Assert.Equal("db.missing", ex.Code);
        Assert.False(File.Exists(ServerDb.PathFor(other)));
    }

    [Fact]
    public void CustomRoleCanBeAddedChangedAndDeleted()
    {
        var backup = ServerDb.SaveRole(_cfg, new RoleInput(null, "builder", "Builds", [1, 0.5, 0], ["LoginOnServer", "UseBuildCheat"]), out var id);
        Assert.True(File.Exists(Path.Combine(backup, "srv.db")));
        var role = ServerDb.Read(_cfg).Roles.Single(r => r.Id == id);
        Assert.False(role.ReadOnly);
        Assert.Equal(["LoginOnServer", "UseBuildCheat"], role.Capabilities);
        Assert.True(role.Position < 1000);

        ServerDb.SaveRole(_cfg, new RoleInput(id, "builders", "", null, ["LoginOnServer"]), out _);
        Assert.Equal(["LoginOnServer"], ServerDb.Read(_cfg).Roles.Single(r => r.Id == id).Capabilities);
        Assert.Equal("builders", ServerDb.Read(_cfg).Roles.Single(r => r.Id == id).Name);

        ServerDb.AddPlayer(_cfg, "bob", "pw", id);
        ServerDb.SetDefaultRole(_cfg, "defaultForNewUser", id);
        ServerDb.DeleteRole(_cfg, id);
        var s = ServerDb.Read(_cfg);
        Assert.DoesNotContain(s.Roles, r => r.Id == id);
        Assert.Equal(RoleId("user"), s.Players.Single(p => p.Username == "bob").Role);
        Assert.Equal(RoleId("user"), s.Defaults["defaultForNewUser"]);
    }

    [Fact]
    public void ABuiltInRoleCanBeReplacedByAnEditedCopyAtItsLevel()
    {
        ServerDb.AddPlayer(_cfg, "boss", "pw", RoleId("admin"));
        var admin = RoleId("admin");
        ServerDb.SaveRole(_cfg, new RoleInput(null, "admin2", "mine", null, ["LoginOnServer", "KickUser"], Replaces: admin), out var copy);
        var st = ServerDb.Read(_cfg);
        var c = st.Roles.Single(r => r.Id == copy);
        Assert.Equal(7001, c.Position);
        Assert.Equal(copy, st.Players.Single(p => p.Username == "boss").Role);
        Assert.Equal(copy, st.Defaults["defaultForAdmin"]);
        Assert.Equal(RoleId("moderator"), st.Defaults["defaultForModerator"]);
        // A second copy at the same level goes behind the first one.
        ServerDb.SaveRole(_cfg, new RoleInput(null, "admin3", null, null, ["LoginOnServer"], After: admin), out var second);
        Assert.Equal(7002, ServerDb.Read(_cfg).Roles.Single(r => r.Id == second).Position);
        // Technical roles and custom roles cannot be replaced; a copy of them is fine.
        Assert.Equal("db.badReplace", Assert.Throws<ServerDbException>(() =>
            ServerDb.SaveRole(_cfg, new RoleInput(null, "user2", null, null, ["LoginOnServer"], Replaces: RoleId("user")), out _)).Code);
        Assert.Equal("db.badReplace", Assert.Throws<ServerDbException>(() =>
            ServerDb.SaveRole(_cfg, new RoleInput(null, "x", null, null, [], Replaces: copy), out _)).Code);
        ServerDb.SaveRole(_cfg, new RoleInput(null, "user2", null, null, ["LoginOnServer"], After: RoleId("user")), out var u2);
        Assert.Equal(2001, ServerDb.Read(_cfg).Roles.Single(r => r.Id == u2).Position);
    }

    [Fact]
    public void BuiltInRolesAndBadInputAreRefused()
    {
        Assert.Equal("db.roleReadOnly", Assert.Throws<ServerDbException>(() => ServerDb.DeleteRole(_cfg, RoleId("admin"))).Code);
        Assert.Equal("db.roleReadOnly", Assert.Throws<ServerDbException>(() =>
            ServerDb.SaveRole(_cfg, new RoleInput(RoleId("gm"), "gm", "", null, []), out _)).Code);
        Assert.Equal("db.roleExists", Assert.Throws<ServerDbException>(() =>
            ServerDb.SaveRole(_cfg, new RoleInput(null, "Admin", "", null, []), out _)).Code);
        Assert.Equal("db.badCapability", Assert.Throws<ServerDbException>(() =>
            ServerDb.SaveRole(_cfg, new RoleInput(null, "x", "", null, ["NoSuchThing"]), out _)).Code);
        Assert.Equal("db.playerExists", Assert.Throws<ServerDbException>(() => ServerDb.AddPlayer(_cfg, "ADMIN", "pw", null)).Code);
        Assert.Equal("db.badSteamId", Assert.Throws<ServerDbException>(() => ServerDb.BanSteamId(_cfg, "abc", null, true)).Code);
        Assert.Equal("db.badIp", Assert.Throws<ServerDbException>(() => ServerDb.BanIp(_cfg, "1.2.3", null, null, true)).Code);
    }

    [Fact]
    public void PlayersCanBeAddedChangedBannedAndRemoved()
    {
        ServerDb.AddPlayer(_cfg, "bob", "secret", null);
        var bob = ServerDb.Read(_cfg).Players.Single(p => p.Username == "bob");
        Assert.Equal(RoleId("user"), bob.Role);
        Assert.True(bob.HasPassword);

        ServerDb.SetPlayerRole(_cfg, "bob", RoleId("moderator"));
        Assert.Equal(RoleId("moderator"), ServerDb.Read(_cfg).Players.Single(p => p.Username == "bob").Role);

        ServerDb.BanPlayer(_cfg, "bob", true);
        Assert.Equal(RoleId("banned"), ServerDb.Read(_cfg).Players.Single(p => p.Username == "bob").Role);
        ServerDb.BanPlayer(_cfg, "bob", false);
        Assert.Equal(RoleId("user"), ServerDb.Read(_cfg).Players.Single(p => p.Username == "bob").Role);

        ServerDb.BanPlayer(_cfg, "griefer", true);
        Assert.Equal(RoleId("banned"), ServerDb.Read(_cfg).Players.Single(p => p.Username == "griefer").Role);

        ServerDb.BanSteamId(_cfg, "76561198000000000", "cheating", true);
        ServerDb.BanIp(_cfg, "10.0.0.5", "griefer", "spam", true);
        var s = ServerDb.Read(_cfg);
        Assert.Equal("cheating", s.BannedIds.Single().Reason);
        Assert.Equal("griefer", s.BannedIps.Single().Username);
        ServerDb.BanSteamId(_cfg, "76561198000000000", null, false);
        ServerDb.BanIp(_cfg, "10.0.0.5", null, null, false);
        s = ServerDb.Read(_cfg);
        Assert.Empty(s.BannedIds);
        Assert.Empty(s.BannedIps);

        ServerDb.RemovePlayer(_cfg, "bob");
        Assert.DoesNotContain(ServerDb.Read(_cfg).Players, p => p.Username == "bob");
        Assert.Equal("db.noPlayer", Assert.Throws<ServerDbException>(() => ServerDb.SetPassword(_cfg, "bob", "x")).Code);
    }

    [Fact]
    public void RecognisesTheServerProcessOfAProfile()
    {
        var cmd = @"E:\pzds\jre64\bin\java.exe -Xmx4g -cp ""java/;java/projectzomboid.jar"" zombie.network.GameServer -nosteam ""-cachedir=E:\My Profile"" -servername srv -port 16261";
        Assert.True(ServerProcess.Matches(cmd, @"E:\My Profile\", "srv"));
        Assert.False(ServerProcess.Matches(cmd, @"E:\Other", "srv"));
        Assert.False(ServerProcess.Matches(cmd, @"E:\My Profile", "servertest"));
        Assert.False(ServerProcess.Matches(cmd.Replace("zombie.network.GameServer", "zombie.gameStates.MainScreenState"), @"E:\My Profile", "srv"));
        var coop = @"java.exe -cp ./;projectzomboid.jar zombie.network.GameServer -coop -servername srv -cachedir=D:\p";
        Assert.True(ServerProcess.Matches(coop, @"D:\p", "srv"));
    }
}
