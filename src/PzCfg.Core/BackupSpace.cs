using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace PzCfg.Core;

/// <summary>How much room this app's backups take in a profile (&lt;profile&gt;\pzcfg-backups), by kind.</summary>
public sealed record BackupSpaceInfo(string Root, long Settings, int SettingsCount, long Worlds, int WorldsCount,
    long Mods, int ModsCount, long Deleted, int DeletedCount)
{
    public long Total => Settings + Worlds + Mods + Deleted;
}

/// <summary>Keeps this app's backups from growing without end.</summary>
public static class BackupSpace
{
    /// <summary>Old copies of a world mod kept on each install (the editor keeps the project and its own backups).</summary>
    public const int KeepMods = 3;

    public static string Root(string profile) => Path.Combine(profile, "pzcfg-backups");
    public static string ModsDir(string profile) => Path.Combine(Root(profile), "_mods");
    public static string DeletedDir(string profile) => Path.Combine(Root(profile), "_deleted");

    public static long Size(string dir)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", System.IO.SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static (long Size, int Count) Folders(string dir)
    {
        if (!Directory.Exists(dir)) return (0, 0);
        var list = Directory.EnumerateDirectories(dir).ToList();
        return (list.Sum(Size), list.Count);
    }

    public static BackupSpaceInfo Info(ServerConfig cfg)
    {
        var settings = Folders(cfg.BackupRoot);
        var worlds = Folders(WorldBackups.AppDir(cfg.ProfileDir));
        var mods = Folders(ModsDir(cfg.ProfileDir));
        var deleted = Folders(DeletedDir(cfg.ProfileDir));
        return new BackupSpaceInfo(Root(cfg.ProfileDir), settings.Size, settings.Count, worlds.Size, worlds.Count,
            mods.Size, mods.Count, deleted.Size, deleted.Count);
    }

    private static readonly Regex ModCopy = new(@"^(?<id>.+)-(?<t>\d{8}-\d{6})$", RegexOptions.CultureInvariant);

    /// <summary>Removes old copies of world mods (&lt;id&gt;-&lt;yyyyMMdd-HHmmss&gt;), keeping the newest <paramref name="keep"/> of each mod.</summary>
    public static List<string> PruneMods(string root, int keep = KeepMods)
    {
        var removed = new List<string>();
        if (!Directory.Exists(root)) return removed;
        var groups = Directory.EnumerateDirectories(root)
            .Select(d => (Dir: d, M: ModCopy.Match(Path.GetFileName(d))))
            .Where(x => x.M.Success)
            .GroupBy(x => x.M.Groups["id"].Value, StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups)
            foreach (var old in g.OrderByDescending(x => DateTime.ParseExact(x.M.Groups["t"].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)).Skip(keep))
            {
                try { Directory.Delete(old.Dir, true); removed.Add(old.Dir); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        return removed;
    }

    /// <summary>Sends a folder to the Windows Recycle Bin, where the user can still get it back.</summary>
    public static void Recycle(string dir) =>
        FileSystem.DeleteDirectory(dir, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);

    /// <summary>Servers deleted by this app (their files went to _deleted): to the Recycle Bin. Returns how many.</summary>
    public static int RecycleDeleted(string profile)
    {
        var dir = DeletedDir(profile);
        if (!Directory.Exists(dir)) return 0;
        var n = 0;
        foreach (var d in Directory.EnumerateDirectories(dir)) { Recycle(d); n++; }
        return n;
    }
}
