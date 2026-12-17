using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>Reading the game's version from projectzomboid.jar and installing the dedicated server with steamcmd.</summary>
public class ServerInstallTests
{
    // Core.class files compiled from a two-line stand-in (not the game's code): new GameVersion(...) stored into gameVersion.
    private const string Rc4 = "yv66vgAAAD0AJgoAAgADBwAEDAAFAAYBABBqYXZhL2xhbmcvT2JqZWN0AQAGPGluaXQ+AQADKClWBwAIAQAXem9tYmllL2NvcmUvR2FtZVZlcnNpb24IAAoBAAAKAAcADAwABQANAQAYKElJSUxqYXZhL2xhbmcvU3RyaW5nOylWCQAPABAHABEMABIAEwEAEHpvbWJpZS9jb3JlL0NvcmUBABNicmVha01vZEdhbWVWZXJzaW9uAQAZTHpvbWJpZS9jb3JlL0dhbWVWZXJzaW9uOwgAFQEABC1SQzQJAA8AFwwAGAATAQALZ2FtZVZlcnNpb24BAAVvdGhlcgEAAUkBAA1Db25zdGFudFZhbHVlAwAAAAcBAAFzAQASTGphdmEvbGFuZy9TdHJpbmc7CAAgAQAEdGVzdAEABENvZGUBAA9MaW5lTnVtYmVyVGFibGUBAAg8Y2xpbml0PgEAClNvdXJjZUZpbGUBAAlDb3JlLmphdmEAIQAPAAIAAAAEABoAGQAaAAEAGwAAAAIAHAAaAB0AHgABABsAAAACAB8AGgASABMAAAAaABgAEwAAAAIAAQAFAAYAAQAhAAAAHQABAAEAAAAFKrcAAbEAAAABACIAAAAGAAEAAAACAAgAIwAGAAEAIQAAAD4ABgAAAAAAIrsAB1kQKgMDEgm3AAuzAA67AAdZECoQFwMSFLcAC7MAFrEAAAABACIAAAAKAAIAAAAFABAABgABACQAAAACACU=";
    private const string B41 = "yv66vgAAAD0AJAoAAgADBwAEDAAFAAYBABBqYXZhL2xhbmcvT2JqZWN0AQAGPGluaXQ+AQADKClWBwAIAQAXem9tYmllL2NvcmUvR2FtZVZlcnNpb24IAAoBAAAKAAcADAwABQANAQAYKElJSUxqYXZhL2xhbmcvU3RyaW5nOylWCQAPABAHABEMABIAEwEAEHpvbWJpZS9jb3JlL0NvcmUBABNicmVha01vZEdhbWVWZXJzaW9uAQAZTHpvbWJpZS9jb3JlL0dhbWVWZXJzaW9uOwkADwAVDAAWABMBAAtnYW1lVmVyc2lvbgEABW90aGVyAQABSQEADUNvbnN0YW50VmFsdWUDAAAABwEAAXMBABJMamF2YS9sYW5nL1N0cmluZzsIAB4BAAR0ZXN0AQAEQ29kZQEAD0xpbmVOdW1iZXJUYWJsZQEACDxjbGluaXQ+AQAKU291cmNlRmlsZQEACUNvcmUuamF2YQAhAA8AAgAAAAQAGgAXABgAAQAZAAAAAgAaABoAGwAcAAEAGQAAAAIAHQAaABIAEwAAABoAFgATAAAAAgABAAUABgABAB8AAAAdAAEAAQAAAAUqtwABsQAAAAEAIAAAAAYAAQAAAAIACAAhAAYAAQAfAAAAPwAGAAAAAAAjuwAHWRAqAwMSCbcAC7MADrsAB1kQKRBOEBASCbcAC7MAFLEAAAABACAAAAAKAAIAAAAFABAABgABACIAAAACACM=";
    private const string Odd = "yv66vgAAAD0AJgoAAgADBwAEDAAFAAYBABBqYXZhL2xhbmcvT2JqZWN0AQAGPGluaXQ+AQADKClWBwAIAQAXem9tYmllL2NvcmUvR2FtZVZlcnNpb24IAAoBAAAKAAcADAwABQANAQAYKElJSUxqYXZhL2xhbmcvU3RyaW5nOylWCQAPABAHABEMABIAEwEAEHpvbWJpZS9jb3JlL0NvcmUBABNicmVha01vZEdhbWVWZXJzaW9uAQAZTHpvbWJpZS9jb3JlL0dhbWVWZXJzaW9uOwgAFQEAAi14CQAPABcMABgAEwEAC2dhbWVWZXJzaW9uAQAFb3RoZXIBAAFJAQANQ29uc3RhbnRWYWx1ZQMAAAAHAQABcwEAEkxqYXZhL2xhbmcvU3RyaW5nOwgAIAEABHRlc3QBAARDb2RlAQAPTGluZU51bWJlclRhYmxlAQAIPGNsaW5pdD4BAApTb3VyY2VGaWxlAQAJQ29yZS5qYXZhACEADwACAAAABAAaABkAGgABABsAAAACABwAGgAdAB4AAQAbAAAAAgAfABoAEgATAAAAGgAYABMAAAACAAEABQAGAAEAIQAAAB0AAQABAAAABSq3AAGxAAAAAQAiAAAABgABAAAAAgAIACMABgABACEAAAA+AAYAAAAAACK7AAdZECoDAxIJtwALswAOuwAHWREBLAgCEhS3AAuzABaxAAAAAQAiAAAACgACAAAABQAQAAYAAQAkAAAAAgAl";

    [Theory]
    [InlineData(Rc4, "42.23.0-RC4")]
    [InlineData(B41, "41.78.16")]
    [InlineData(Odd, "300.5.-1-x")]
    public void TheVersionComesFromCoreClass(string cls, string version) =>
        Assert.Equal(version, GameVersionReader.FromClass(Convert.FromBase64String(cls)));

    [Fact]
    public void NotAClassGivesNoVersion() => Assert.Null(GameVersionReader.FromClass([1, 2, 3, 4, 5]));

    [Fact]
    public void TheVersionIsReadFromAJar()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pzcfg-jar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "java"));
        try
        {
            using (var zip = System.IO.Compression.ZipFile.Open(Path.Combine(dir, "java", "projectzomboid.jar"), System.IO.Compression.ZipArchiveMode.Create))
            {
                using var s = zip.CreateEntry("zombie/core/Core.class").Open();
                s.Write(Convert.FromBase64String(Rc4));
            }
            Assert.Equal("42.23.0-RC4", GameVersionReader.OfInstall(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void TheInstalledGameHasAVersion()
    {
        var game = GameLocator.FindGameDir();
        if (game is null || !File.Exists(Path.Combine(game, "projectzomboid.jar"))) return;
        Assert.Matches(@"^42\.\d+\.\d+", GameVersionReader.OfInstall(game));
    }

    [Fact]
    public void TheManifestGivesTheMountedBranch()
    {
        const string acf = """
            "AppState"
            {
                "appid"     "380870"
                "buildid"       "27379959"
                "UserConfig" { "BetaKey" "unstable" }
                "MountedConfig" { "BetaKey" "public" }
            }
            """;
        Assert.Equal(("public", "27379959"), ServerInstall.ReadManifest(acf));
        Assert.Equal(("unstable", (string?)null), ServerInstall.ReadManifest("\"UserConfig\" { \"BetaKey\" \"unstable\" }"));
        Assert.Equal(("public", (string?)null), ServerInstall.ReadManifest("{}"));
    }

    [Fact]
    public void AFolderOfASteamLibraryIsLeftToSteam()
    {
        var root = Path.Combine(Path.GetTempPath(), "pzcfg-lib-" + Guid.NewGuid().ToString("N"));
        var app = Path.Combine(root, "steamapps", "common", "Project Zomboid Dedicated Server");
        var own = Path.Combine(root, "pzserver");
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(Path.Combine(own, "steamapps"));
        try
        {
            File.WriteAllText(Path.Combine(root, "steamapps", "appmanifest_380870.acf"), "\"buildid\" \"1\"");
            File.WriteAllText(Path.Combine(own, "steamapps", "appmanifest_380870.acf"), "\"buildid\" \"2\"");
            var lib = ServerInstall.Info(app, "380870");
            Assert.True(lib.SteamLibrary);
            Assert.Equal("1", lib.BuildId);
            var mine = ServerInstall.Info(own, "380870");
            Assert.False(mine.SteamLibrary);
            Assert.Equal("2", mine.BuildId);
            Assert.True(ServerInstall.CanInstallInto(own));
            Assert.True(ServerInstall.CanInstallInto(Path.Combine(root, "new")));
            File.WriteAllText(Path.Combine(root, "steamapps", "common", "note.txt"), "x");
            Assert.False(ServerInstall.CanInstallInto(Path.Combine(root, "steamapps", "common")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void SteamCmdUpdatesTheServerOnTheGamesBranch()
    {
        Assert.Equal(["+force_install_dir", @"D:\pz", "+login", "anonymous", "+app_update", "380870", "+quit"],
            ServerInstall.SteamCmdArgs(@"D:\pz", "public", false));
        Assert.Equal(["+force_install_dir", @"D:\pz", "+login", "anonymous", "+app_update", "380870", "-beta", "unstable", "validate", "+quit"],
            ServerInstall.SteamCmdArgs(@"D:\pz", "unstable", true));
        Assert.DoesNotContain("-beta", ServerInstall.SteamCmdArgs(@"D:\pz", "bad branch; quit", false));
    }
}
