using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>A note about the server's mod set. Level: "error" (the game will not load it), "warn" or "info".</summary>
public sealed record ModNote(string ModId, string Code, string Level, params string[] Args);

/// <summary>A mod folder to copy into the server profile's mods\ so a server using that profile finds it.</summary>
public sealed record ModCopy(string ModId, string From, string To, bool Exists);

/// <summary>What the server's Mods=, WorkshopItems= and Map= become for a chosen list of mods, and why.</summary>
public sealed record ModPlan(
    IReadOnlyList<string> Mods,
    IReadOnlyList<string> WorkshopItems,
    IReadOnlyList<string> Map,
    IReadOnlyList<string> AddedRequires,
    IReadOnlyList<string> MapsAdded,
    IReadOnlyList<string> MapsRemoved,
    IReadOnlyList<ModNote> Notes,
    IReadOnlyList<ModCopy> Copies)
{
    public bool HasErrors => Notes.Any(n => n.Level == "error");
    public string ModsValue => string.Join(';', Mods);
    public string WorkshopValue => string.Join(';', WorkshopItems);
    public string MapValue => string.Join(';', Map);
}

public sealed record ModApplyResult(bool Ok, string? Error, string? BackupDir, IReadOnlyList<string> Copied, bool SpawnsChanged, ModPlan Plan);

/// <summary>
/// The server's mod list, built the way the game's own server settings screen builds it (ServerSettingsScreen.lua and
/// ModSelectorModel.lua in 42.23): Mods= is the ids in load order with each mod's require= ids before it, maps of mods
/// go to the front of Map=, and a map's spawnpoints.lua becomes a spawn region. WorkshopItems= is filled from the
/// mods' Workshop ids, so the server downloads them and joining players get them.
/// </summary>
public static class ServerMods
{
    public const string BaseMap = "Muldraugh, KY";

    /// <summary>Ids of a Mods= / WorkshopItems= / Map= value: split on ';', trimmed, without the old leading '\'.</summary>
    public static List<string> ParseList(string? value, bool stripBackslash = true) => (value ?? "")
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(x => stripBackslash ? x.Replace("\\", "") : x)
        .Where(x => x.Length > 0)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    private static readonly Regex ModLine = new(@"^\s*mod\s*=\s*(.+?)\s*,?\s*$", RegexOptions.Multiline);

    /// <summary>The mods the player has enabled in the game's main menu: &lt;profile&gt;\mods\default.txt (read only).</summary>
    public static List<string> PlayerActive(string playerProfile)
    {
        var path = Path.Combine(playerProfile, "mods", "default.txt");
        if (!File.Exists(path)) return [];
        var text = File.ReadAllText(path);
        // Only the "mods { ... }" block; "maps { ... }" lists map folders.
        var m = Regex.Match(text, @"\bmods\s*\{(?<b>[^}]*)\}", RegexOptions.IgnoreCase);
        var block = m.Success ? m.Groups["b"].Value : text;
        return ModLine.Matches(block).Select(x => x.Groups[1].Value.Trim().Replace("\\", "")).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>The installed mod the game would use for an id: a B42 layout first, as Workspace.ModsFor does.</summary>
    public static ModInfo? Find(IReadOnlyList<ModInfo> all, string id) =>
        all.FirstOrDefault(m => m.Id == id && !m.OldLayout)
        ?? all.FirstOrDefault(m => m.Id == id);

    /// <summary>
    /// Builds the server's lists for <paramref name="wanted"/> (ids in the order the user wants).
    /// <paramref name="currentMap"/> and <paramref name="currentWorkshop"/> are the values now in the .ini: entries that do not
    /// belong to an installed mod (vanilla maps, Workshop items of mods not downloaded here) are kept.
    /// </summary>
    public static ModPlan Plan(IReadOnlyList<ModInfo> all, IEnumerable<string> wanted, string? currentMap, string? currentWorkshop,
        Version game, string serverProfile)
    {
        var notes = new List<ModNote>();
        var order = new List<string>();
        var added = new List<string>();
        var wantedList = wanted.Select(x => x.Trim().Replace("\\", "")).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();

        // Each mod's require= ids go before it, recursively (the game does one level in correctAndSaveModOrder and
        // activates requirements recursively in forceActivateMods).
        void Add(string id, HashSet<string> path)
        {
            if (order.Contains(id)) return;
            if (!path.Add(id)) return; // a require cycle; the game would not load such mods either
            var mod = Find(all, id);
            if (mod is not null)
                foreach (var r in mod.Require)
                {
                    if (order.Contains(r)) continue;
                    if (Find(all, r) is null)
                    {
                        notes.Add(new ModNote(id, "mods.requireMissing", "error", r));
                        continue;
                    }
                    if (!wantedList.Contains(r) && !added.Contains(r)) added.Add(r);
                    Add(r, path);
                }
            path.Remove(id);
            if (!order.Contains(id)) order.Add(id);
        }
        foreach (var id in wantedList) Add(id, new HashSet<string>(StringComparer.Ordinal));
        foreach (var r in added) notes.Add(new ModNote(r, "mods.requireAdded", "info"));

        var mods = order.Select(id => (id, mod: Find(all, id))).ToList();
        var pairs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, mod) in mods)
        {
            if (mod is null)
            {
                notes.Add(new ModNote(id, "mods.notInstalled", "warn"));
                continue;
            }
            if (mod.OldLayout) notes.Add(new ModNote(id, "mods.oldLayout", "error"));
            if (!mod.FitsGame(game))
                notes.Add(new ModNote(id, "mods.version", "error", mod.VersionMin ?? "—", mod.VersionMax ?? "—", game.ToString()));
            foreach (var other in mod.Incompatible)
            {
                if (other == id || !order.Contains(other)) continue;
                var key = string.CompareOrdinal(id, other) < 0 ? id + "\n" + other : other + "\n" + id;
                if (pairs.Add(key)) notes.Add(new ModNote(id, "mods.incompatible", "error", other));
            }
            if (mod.WorkshopId is null) notes.Add(new ModNote(id, "mods.noWorkshop", "info"));
        }

        // WorkshopItems: ids of installed Workshop mods in load order, then items already listed that are not ours to judge.
        var installedItems = all.Where(m => m.WorkshopId is not null).Select(m => m.WorkshopId!).ToHashSet(StringComparer.Ordinal);
        var items = new List<string>();
        foreach (var (_, mod) in mods)
            if (mod?.WorkshopId is { } w && !items.Contains(w)) items.Add(w);
        foreach (var w in ParseList(currentWorkshop, false))
            if (!installedItems.Contains(w) && !items.Contains(w)) items.Add(w);

        // Map: new mod maps go to the front (as the game's maps panel does), maps of mods no longer chosen go away,
        // the rest keeps its order.
        var chosenMaps = mods.SelectMany(x => x.mod?.MapFolders ?? []).Distinct(StringComparer.Ordinal).ToList();
        var otherModMaps = all.Where(m => !order.Contains(m.Id)).SelectMany(m => m.MapFolders)
            .Where(f => !chosenMaps.Contains(f)).ToHashSet(StringComparer.Ordinal);
        var current = ParseList(currentMap, false);
        var mapsAdded = chosenMaps.Where(f => !current.Contains(f)).ToList();
        var mapsRemoved = current.Where(otherModMaps.Contains).ToList();
        var map = mapsAdded.Concat(current.Where(f => !otherModMaps.Contains(f))).Distinct(StringComparer.Ordinal).ToList();
        if (map.Count == 0) map.Add(BaseMap);

        // A server using this profile looks for mods in <profile>\mods (and, with Steam, in its Workshop downloads).
        // Mods that are only on this PC, outside that folder, are copied there.
        var copies = new List<ModCopy>();
        var serverMods = Path.GetFullPath(Path.Combine(serverProfile, "mods"));
        foreach (var (id, mod) in mods)
        {
            if (mod is null || mod.WorkshopId is not null) continue;
            var root = Path.GetFullPath(mod.Root);
            if (IsUnder(root, serverMods)) continue;
            var to = Path.Combine(serverMods, Path.GetFileName(root.TrimEnd('\\')));
            copies.Add(new ModCopy(id, root, to, Directory.Exists(to)));
        }

        return new ModPlan(order, items, map, added, mapsAdded, mapsRemoved, notes, copies);
    }

    private static bool IsUnder(string path, string dir) =>
        path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Writes the plan: Mods=, WorkshopItems= and Map= (with a backup of the server files), spawn regions for the maps
    /// that came and went (only when the server has its own spawn regions file), and copies of local mods.
    /// Mod folders that already exist in the server profile are left as they are.
    /// </summary>
    public static ModApplyResult Apply(ServerConfig cfg, Schema schema, ModPlan plan, IReadOnlyList<ModInfo> all, string? gameDir, bool copyLocal)
    {
        if (plan.HasErrors) return new ModApplyResult(false, "mods.hasErrors", null, [], false, plan);
        var r = cfg.Apply(schema,
        [
            new OptionChange(OptionKind.Server, "Mods", plan.ModsValue),
            new OptionChange(OptionKind.Server, "WorkshopItems", plan.WorkshopValue),
            new OptionChange(OptionKind.Server, "Map", plan.MapValue),
        ]);
        if (!r.Ok) return new ModApplyResult(false, r.Errors[0].Error.Code, null, [], false, plan);

        var spawnsChanged = false;
        if (plan.MapsAdded.Count > 0 || plan.MapsRemoved.Count > 0)
        {
            var chosen = plan.Mods.Select(id => Find(all, id)).Where(m => m is not null).Select(m => m!).ToList();
            var set = Spawns.Load(cfg, gameDir, chosen);
            if (set.Exists && set.Error is null)
            {
                var regions = set.Regions.ToList();
                var before = regions.Count;
                regions.RemoveAll(x => x.File is { } f && plan.MapsRemoved.Any(m => f == MapPointsFile(m)));
                var changed = regions.Count != before;
                foreach (var m in plan.MapsAdded)
                {
                    var file = MapPointsFile(m);
                    if (regions.Any(x => x.File == file)) continue;
                    if (Spawns.ResolveGameFile(file, gameDir, chosen) is not { } path || !File.Exists(path)) continue;
                    regions.Add(new SpawnRegion { Name = m, File = file, Source = path });
                    changed = true;
                }
                if (changed)
                {
                    var s = Spawns.Save(cfg, regions);
                    spawnsChanged = s.Ok && s.Written.Count > 0;
                }
            }
        }

        var copied = new List<string>();
        if (copyLocal)
            foreach (var c in plan.Copies.Where(c => !c.Exists))
            {
                CopyDir(c.From, c.To);
                copied.Add(c.To);
            }
        return new ModApplyResult(true, null, r.BackupDir, copied, spawnsChanged, plan);
    }

    public static string MapPointsFile(string mapFolder) => "media/maps/" + mapFolder + "/spawnpoints.lua";

    private static void CopyDir(string from, string to)
    {
        var tmp = to + ".pzcfg-tmp";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(tmp, Path.GetRelativePath(from, dir)));
        Directory.CreateDirectory(tmp);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(tmp, Path.GetRelativePath(from, file)));
        Directory.Move(tmp, to);
    }
}
