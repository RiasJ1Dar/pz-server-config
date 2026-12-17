using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

public class LaunchTests
{
    [Fact]
    public void SteamCmdArgsDownloadEachItemIntoTheServer()
    {
        var a = DedicatedServer.SteamCmdArgs(@"E:\srv", ["111", "x", "222", "111"], validate: false);
        Assert.Equal(["+force_install_dir", @"E:\srv", "+login", "anonymous",
            "+workshop_download_item", "108600", "111", "+workshop_download_item", "108600", "222", "+quit"], a);
    }

    [Fact]
    public void ReadsSteamCmdResults()
    {
        var r = new Dictionary<string, WorkshopItemResult>();
        DedicatedServer.ParseLine("Success. Downloaded item 111 to \"e:\\srv\\steamapps\\workshop\\content\\108600\\111\" (5 bytes)", r);
        DedicatedServer.ParseLine("ERROR! Download item 222 failed (File Not Found).", r);
        Assert.True(r["111"].Ok);
        Assert.False(r["222"].Ok);
        Assert.Equal("File Not Found", r["222"].Message);
    }

    [Fact]
    public void ScriptUpdatesModsThenStartsLikeTheGameScript()
    {
        var s = DedicatedServer.StartScript(@"C:\App\PzServerConfig.exe", @"E:\My Profile", "srv",
            new LaunchOptions(@"E:\pzds", @"D:\steamcmd\steamcmd.exe", UpdateMods: true, Steam: false, MemoryGb: 6));
        Assert.Contains(@"C:\App\PzServerConfig.exe --update-mods --update-server --profile ""E:\My Profile"" --server srv --install E:\pzds --steamcmd D:\steamcmd\steamcmd.exe --nosteam", s);
        Assert.Contains("-Dzomboid.steam=0", s);
        Assert.Contains("-Xms6g -Xmx6g", s);
        Assert.Contains(@"""-cachedir=E:\My Profile"" -servername srv", s);
        Assert.Contains(@"-cp ""java/;java/projectzomboid.jar"" zombie.network.GameServer", s);
        Assert.True(s.IndexOf("--update-mods") < s.IndexOf("java.exe"));
        var noUpdate = DedicatedServer.StartScript("a.exe", @"E:\p", "srv", new LaunchOptions(@"E:\pzds", null, UpdateMods: false, UpdateServer: false));
        Assert.DoesNotContain("--update-mods", noUpdate);
        Assert.DoesNotContain("--update-server", noUpdate);
        var serverOnly = DedicatedServer.StartScript("a.exe", @"E:\p", "srv", new LaunchOptions(@"E:\pzds", null, UpdateMods: false));
        Assert.Contains("a.exe --update-server --profile", serverOnly);
        Assert.Contains("-Dzomboid.steam=1", noUpdate);
    }

    [Fact]
    public void RealPathResolvesJunctionsInTheServerFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "pzcfg-real-" + Guid.NewGuid().ToString("N"));
        var real = Directory.CreateDirectory(Path.Combine(root, "real", "pzds")).FullName;
        var link = Path.Combine(root, "servers");
        try
        {
            // A junction like D:\Modding\Zomboid\servers -> E:\...; the server refuses to start through it.
            Directory.CreateSymbolicLink(link, Path.Combine(root, "real"));
        }
        catch (IOException) { Directory.Delete(root, true); return; }
        catch (UnauthorizedAccessException) { Directory.Delete(root, true); return; }
        try
        {
            Assert.Equal(real, DedicatedServer.RealPath(Path.Combine(link, "pzds")));
            Assert.Equal(real, DedicatedServer.RealPath(real));
        }
        finally
        {
            Directory.Delete(link);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void SyncCopiesWorkshopModsButNotTheUsersOwn()
    {
        var root = Path.Combine(Path.GetTempPath(), "pzcfg-launch-" + Guid.NewGuid().ToString("N"));
        try
        {
            var item = Path.Combine(DedicatedServer.WorkshopContentDir(Path.Combine(root, "srv")), "111", "mods");
            Directory.CreateDirectory(Path.Combine(item, "A", "common"));
            File.WriteAllText(Path.Combine(item, "A", "common", "f.txt"), "1");
            Directory.CreateDirectory(Path.Combine(item, "B"));
            var profile = Path.Combine(root, "profile");
            Directory.CreateDirectory(Path.Combine(profile, "mods", "B")); // the user's own folder
            File.WriteAllText(Path.Combine(profile, "mods", "B", "mine.txt"), "x");

            var done = DedicatedServer.SyncToProfile(Path.Combine(root, "srv"), ["111"], profile);
            Assert.Single(done);
            Assert.True(File.Exists(Path.Combine(profile, "mods", "A", "common", "f.txt")));
            Assert.True(File.Exists(Path.Combine(profile, "mods", "B", "mine.txt")));
            Assert.Empty(DedicatedServer.SyncToProfile(Path.Combine(root, "srv"), ["111"], profile)); // unchanged: nothing to do

            File.WriteAllText(Path.Combine(item, "A", "common", "f.txt"), "2");
            File.SetLastWriteTimeUtc(Path.Combine(item, "A", "common", "f.txt"), DateTime.UtcNow.AddMinutes(1));
            Assert.Single(DedicatedServer.SyncToProfile(Path.Combine(root, "srv"), ["111"], profile));
            Assert.Equal("2", File.ReadAllText(Path.Combine(profile, "mods", "A", "common", "f.txt")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
