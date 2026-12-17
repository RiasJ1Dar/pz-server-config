using System.IO.Compression;
using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>World copies, the game's zip backups and restores, in a throw-away profile.</summary>
public class WorldBackupsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pzcfg-wb-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    private string World(string name = "srv") => WorldBackups.WorldDir(root, name);

    private void MakeWorld(string mark, string name = "srv")
    {
        Directory.CreateDirectory(Path.Combine(World(name), "map"));
        File.WriteAllText(Path.Combine(World(name), "map_t.bin"), mark);
        File.WriteAllText(Path.Combine(World(name), "map", "0_0.bin"), mark + "-chunk");
    }

    /// <summary>A zip the way the game writes it (ZipBackup): the world under Saves\Multiplayer\name with "\" separators, plus db and Server.</summary>
    private string GameZip(string type, int n, string name, string mark)
    {
        var dir = Path.Combine(root, "backups", type);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"backup_{n}.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.Comment = "Backup time: 2026-12-10 at 09:30:00 GMT+02:00\nServerName: " + name;
            void Put(string entry, string text) { using var w = new StreamWriter(zip.CreateEntry(entry).Open()); w.Write(text); }
            Put("readme.txt", "ServerName: " + name);
            Put(@"db\" + name + ".db", "db");
            Put(@"Server\" + name + ".ini", "PVP=true");
            Put($@"Saves\Multiplayer\{name}\map_t.bin", mark);
            Put($@"Saves\Multiplayer\{name}\map\0_0.bin", mark + "-chunk");
        }
        return path;
    }

    [Fact]
    public void CopiesAndTheGamesZipsAreListedNewestFirst()
    {
        MakeWorld("now");
        Assert.Equal("world.none", Assert.Throws<InvalidOperationException>(() => WorldBackups.Copy(root, "other")).Message);
        var copy = WorldBackups.Copy(root, "srv");
        Assert.Equal("copy", copy.Source);
        Assert.Equal(2, copy.Files);
        Assert.Equal("now", File.ReadAllText(Path.Combine(copy.Path, "map_t.bin")));
        var zip = GameZip("startup", 1, "srv", "zipped");
        File.SetLastWriteTime(zip, DateTime.Now.AddDays(1));
        GameZip("period", 1, "another", "x");        // someone else's world: not listed
        var list = WorldBackups.List(root, "srv");
        Assert.Equal(["copy", "startup"], list.Select(b => b.Source));
        Assert.Equal("game:startup/backup_1.zip", list[1].Id);
        Assert.Equal(2, list[1].Files);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 9, 30, 0, TimeSpan.FromHours(2)).LocalDateTime, list[1].Time);   // from the zip's comment, not the file's date
        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5), WorldBackups.MadeAt("Backup time: 2026-01-02 at 03:04:05 GMT" + TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 1, 2)).ToString(@"\+hh\:mm")));
        // A server whose name starts the same is not mixed in.
        MakeWorld("long", "srv-2");
        WorldBackups.Copy(root, "srv-2");
        Assert.Single(WorldBackups.List(root, "srv"), b => b.Source == "copy");
    }

    [Fact]
    public void ARestorePutsTheWorldInPlaceAsideFirst()
    {
        MakeWorld("old");
        var copy = WorldBackups.Copy(root, "srv");
        File.WriteAllText(Path.Combine(World(), "map_t.bin"), "newer");
        var aside = WorldBackups.Restore(root, "srv", copy.Id);
        Assert.Equal("old", File.ReadAllText(Path.Combine(World(), "map_t.bin")));
        Assert.Equal("newer", File.ReadAllText(Path.Combine(aside!, "map_t.bin")));
        Assert.True(Directory.Exists(copy.Path));                 // the copy stays
        Assert.Contains(WorldBackups.List(root, "srv"), b => b.Source == "restore" && b.Path == aside);

        GameZip("version", 2, "srv", "from-zip");
        WorldBackups.Restore(root, "srv", "game:version/backup_2.zip");
        Assert.Equal("from-zip", File.ReadAllText(Path.Combine(World(), "map_t.bin")));
        Assert.Equal("from-zip-chunk", File.ReadAllText(Path.Combine(World(), "map", "0_0.bin")));
        Assert.False(File.Exists(Path.Combine(root, "db", "srv.db")));   // only the world comes back
        Assert.Equal("backup.missing", Assert.Throws<InvalidOperationException>(() => WorldBackups.Restore(root, "srv", "game:startup/backup_9.zip")).Message);
    }

    [Fact]
    public void ARestoreWorksWhenThereIsNoWorldAndAfterAReset()
    {
        MakeWorld("first");
        var aside = WorldBackups.Reset(root, "srv");
        Assert.False(Directory.Exists(World()));
        var reset = Assert.Single(WorldBackups.List(root, "srv"));
        Assert.Equal("reset", reset.Source);
        Assert.Null(WorldBackups.Restore(root, "srv", reset.Id));
        Assert.Equal("first", File.ReadAllText(Path.Combine(World(), "map_t.bin")));
        Assert.True(Directory.Exists(aside));
    }
}
