using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>
/// The world editor (github.com/RiasJ1Dar/pz-world-editor), a separate program: basements and bunkers, moved,
/// demolished and cleared houses. It lives in &lt;work&gt;\apps\&lt;folder&gt;\ (worldeditor.py), builds its mods in
/// &lt;work&gt;\mods\&lt;id&gt; and runs its window as a local web server on port <see cref="Port"/>.
/// </summary>
public static class WorldEditorApp
{
    public const int Port = 48790;
    public const string Repo = "https://github.com/RiasJ1Dar/pz-world-editor";
    private const string Marker = "worldeditor.py";
    /// <summary>An installed editor (its installer, 0.3+): PzWorldEditor.exe and this marker; that folder is its work folder.</summary>
    private const string InstalledMarker = "PzWorldEditor.json";

    /// <summary>Where the editor's installer puts it by default.</summary>
    public static string DefaultWork => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "PZWorldEditor");

    /// <summary>The editor folder: the one chosen in the settings, else a folder next to this app's own "apps" folder
    /// (&lt;work&gt;\apps\server-config\... → &lt;work&gt;\apps\*\worldeditor.py). Null when none is found.</summary>
    public static string? Find(string? chosen, string? appDir)
    {
        if (IsEditor(chosen)) return Path.GetFullPath(chosen!);

        for (var d = appDir is null ? null : new DirectoryInfo(appDir); d is not null; d = d.Parent)
        {
            if (!d.Name.Equals("apps", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var hit = d.EnumerateDirectories().OrderBy(x => x.Name.Contains("world", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(x => IsEditor(x.FullName));
                if (hit is not null) return hit.FullName;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return IsInstalled(DefaultWork) ? DefaultWork : null;
    }

    public static bool IsEditor(string? dir) =>
        !string.IsNullOrWhiteSpace(dir) && (File.Exists(Path.Combine(dir, Marker)) || IsInstalled(dir));

    private static bool IsInstalled(string? dir) =>
        !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, InstalledMarker)) && File.Exists(Path.Combine(dir, "PzWorldEditor.exe"));

    /// <summary>
    /// A folder the user chose as the editor's work folder: "mods" itself means the folder above it.
    /// <c>Known</c> when it already looks like one (a project in mods\ or PZ Mapping Tools in tools\).
    /// </summary>
    public static (string Dir, bool Known) NormalizeWork(string chosen)
    {
        var dir = Path.GetFullPath(chosen).TrimEnd('\\', '/');
        if (Path.GetFileName(dir).Equals("mods", StringComparison.OrdinalIgnoreCase) && Directory.GetParent(dir) is { } up) dir = up.FullName;
        var known = File.Exists(Path.Combine(dir, "tools", "PZ_Mapping_Tools", "bin", "PZWorldEd.exe"));
        if (!known && Directory.Exists(Path.Combine(dir, "mods")))
        {
            try { known = Directory.EnumerateDirectories(Path.Combine(dir, "mods")).Any(m => File.Exists(Path.Combine(m, "worlded-project.json"))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return (dir, known);
    }

    /// <summary>The work folder the editor writes into: the folder above "apps", otherwise %USERPROFILE%\PZWorldEditor (as the editor decides).</summary>
    public static string WorkDir(string editorDir)
    {
        if (IsInstalled(editorDir)) return Path.GetFullPath(editorDir);
        var parent = Directory.GetParent(Path.GetFullPath(editorDir).TrimEnd('\\', '/'));
        return parent is not null && parent.Name.Equals("apps", StringComparison.OrdinalIgnoreCase) && parent.Parent is not null
            ? parent.Parent.FullName
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "PZWorldEditor");
    }

    public static string ModsDir(string editorDir) => Path.Combine(WorkDir(editorDir), "mods");

    /// <summary>What starts the editor: its exe when built, else WorldEditor.cmd.</summary>
    public static string? Entry(string editorDir) =>
        new[] { "PzWorldEditor.exe", "WorldEditor.cmd" }.Select(f => Path.Combine(editorDir, f)).FirstOrDefault(File.Exists);

    /// <summary>"mod=…&amp;x=…&amp;y=…" for the editor's page; empty when nothing is given.</summary>
    public static string Query(string? modId, int? x = null, int? y = null) =>
        string.Join('&', new (string K, string? V)[] { ("mod", modId), ("x", x?.ToString(CultureInfo.InvariantCulture)), ("y", y?.ToString(CultureInfo.InvariantCulture)) }
            .Where(p => !string.IsNullOrEmpty(p.V)).Select(p => p.K + "=" + Uri.EscapeDataString(p.V!)));

    public static string Url(string query) => $"http://127.0.0.1:{Port}/" + (query.Length > 0 ? "?" + query : "");

    /// <summary>Whether the editor's window is open (its server answers /api/ping).</summary>
    public static async Task<bool> RunningAsync(CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
            using var r = await http.GetAsync($"http://127.0.0.1:{Port}/api/ping", ct);
            return r.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException) { return false; }
    }

    /// <summary>Starts the editor's window (WorldEditor.cmd --open "mod=…").</summary>
    public static void Start(string editorDir, string query)
    {
        var entry = Entry(editorDir) ?? throw new InvalidOperationException("world.noEntry");
        var cmd = entry.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
        var psi = new ProcessStartInfo(cmd ? "cmd.exe" : entry) { WorkingDirectory = editorDir, UseShellExecute = false, CreateNoWindow = true };
        if (cmd) { psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(entry); }
        if (query.Length > 0) { psi.ArgumentList.Add("--open"); psi.ArgumentList.Add(query); }
        Process.Start(psi)?.Dispose();
    }
}

/// <summary>A mod made by the world editor (or by this app before): basements, a map of its own, bunker lift stops.</summary>
public sealed record WorldMod(
    string Id, string Name, string Dir,
    bool Built,                        // 42\mod.info and Basements.lua or 42\media\maps\*\map.info
    bool Stale,                        // the project was changed after the mod was built
    IReadOnlyList<string> Maps,        // its own map folders (houses moved, demolished, land cleared): they go first in Map=
    bool Lift,                         // BunkerLiftData.lua: the Bunker Lift mod is needed
    int Basements);

public sealed record WorldModInstall(string Dir, string? Backup);

/// <summary>
/// Where a player can start in a world mod's bunker: inside (a lift stop underground) or at its entrance.
/// Guess: not from the editor's worlded-spawns.json (a mod built before editor 0.5.1) but read off its lift or stairs,
/// a square that may hold the lift or the stairs themselves.
/// </summary>
public sealed record WorldSpawn(int X, int Y, int Z, bool Inside, bool Guess = false);

/// <summary>World mods: listing them, comparing two copies and copying one into the server's profile.</summary>
public static class WorldMods
{
    public const string ProjectFile = "worlded-project.json";

    private static string V42(string dir) => Path.Combine(dir, "42");

    private static string? BasementsLua(string dir)
    {
        var shared = Path.Combine(V42(dir), "media", "lua", "shared");
        if (!Directory.Exists(shared)) return null;
        try { return Directory.EnumerateFiles(shared, "Basements.lua", SearchOption.AllDirectories).FirstOrDefault(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static List<string> MapsOf(string dir)
    {
        var maps = Path.Combine(V42(dir), "media", "maps");
        try
        {
            return Directory.Exists(maps)
                ? Directory.EnumerateDirectories(maps).Where(m => File.Exists(Path.Combine(m, "map.info"))).Select(Path.GetFileName).OfType<string>()
                    .Order(StringComparer.OrdinalIgnoreCase).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static bool HasLift(string dir)
    {
        var shared = Path.Combine(V42(dir), "media", "lua", "shared");
        try { return Directory.Exists(shared) && Directory.EnumerateFiles(shared, "BunkerLiftData.lua", SearchOption.AllDirectories).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>A world mod in this folder, or null when it is some other mod.</summary>
    public static WorldMod? Read(string dir)
    {
        var info = Path.Combine(V42(dir), "mod.info");
        var proj = Path.Combine(dir, ProjectFile);
        var lua = BasementsLua(dir);
        var maps = MapsOf(dir);
        var built = File.Exists(info) && (lua is not null || maps.Count > 0);
        var ours = File.Exists(proj) || lua is not null;
        if (!ours) return null;
        var id = Path.GetFileName(Path.GetFullPath(dir).TrimEnd('\\', '/'));
        string name = id;
        JsonObject? json = null;
        try { if (File.Exists(proj)) json = JsonNode.Parse(File.ReadAllText(proj)) as JsonObject; }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { }
        if (json?["name"]?.GetValue<string>() is { Length: > 0 } n) name = n;
        else if (File.Exists(info))
            foreach (var line in File.ReadLines(info))
                if (line.StartsWith("name=", StringComparison.OrdinalIgnoreCase)) { name = line[5..].Trim(); break; }
        var stale = built && File.Exists(proj) && File.GetLastWriteTimeUtc(proj) > File.GetLastWriteTimeUtc(info).AddSeconds(2);
        int basements = json?["placements"] is JsonArray a ? a.Count
            : lua is null ? 0 : File.ReadAllText(lua).Split("stairDir=").Length - 1;
        return new WorldMod(id, name, Path.GetFullPath(dir), built, stale, maps, HasLift(dir), basements);
    }

    private static readonly Regex LiftEntry = new(@"\{\s*key\s*=.*?floors\s*=\s*\{(?<floors>.*?)\}\s*\}\s*\)", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly Regex LiftBox = new(@"x1\s*=\s*(?<x1>-?\d+)\s*,\s*y1\s*=\s*(?<y1>-?\d+)\s*,\s*x2\s*=\s*(?<x2>-?\d+)\s*,\s*y2\s*=\s*(?<y2>-?\d+)", RegexOptions.CultureInvariant);
    private static readonly Regex LiftFloor = new(@"\{\s*z\s*=\s*(?<z>-?\d+)\s*,\s*x\s*=\s*(?<x>-?\d+)\s*,\s*y\s*=\s*(?<y>-?\d+)\s*\}", RegexOptions.CultureInvariant);
    private static readonly Regex Entrance = new(@"\{\s*x\s*=\s*(?<x>-?\d+)\s*,\s*y\s*=\s*(?<y>-?\d+)\s*,\s*stairDir", RegexOptions.CultureInvariant);

    private static int Int(Match m, string g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);

    /// <summary>
    /// Where players can start in the built mod's bunkers. The editor writes them to 42\worlded-spawns.json (api 1):
    /// a free square in the biggest room of each basement. A mod built before that: a bunker with a lift
    /// (BunkerLiftData.lua) gives its top stop underground, any other basement (Basements.lua) the top of its stairs.
    /// </summary>
    public static List<WorldSpawn> Spawns(string dir)
    {
        var list = new List<WorldSpawn>();
        var file = Path.Combine(V42(dir), "worlded-spawns.json");
        try
        {
            if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject j && SpawnRows(j) is { Count: > 0 } rows) return rows;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or FormatException) { list.Clear(); }
        var boxes = new List<(int X1, int Y1, int X2, int Y2)>();
        var shared = Path.Combine(V42(dir), "media", "lua", "shared");
        try
        {
            if (!Directory.Exists(shared)) return list;
            foreach (var f in Directory.EnumerateFiles(shared, "BunkerLiftData.lua", SearchOption.AllDirectories))
                foreach (Match lift in LiftEntry.Matches(File.ReadAllText(f)))
                {
                    var top = LiftFloor.Matches(lift.Groups["floors"].Value).Select(m => new WorldSpawn(Int(m, "x"), Int(m, "y"), Int(m, "z"), true, true))
                        .Where(s => s.Z < 0).MaxBy(s => s.Z);
                    if (top is null) continue;
                    list.Add(top);
                    if (LiftBox.Match(lift.Value) is { Success: true } b) boxes.Add((Int(b, "x1"), Int(b, "y1"), Int(b, "x2"), Int(b, "y2")));
                }
            if (BasementsLua(dir) is { } lua)
                foreach (Match m in Entrance.Matches(File.ReadAllText(lua)))
                {
                    int x = Int(m, "x"), y = Int(m, "y");
                    if (!boxes.Any(b => x >= b.X1 - 2 && x <= b.X2 + 2 && y >= b.Y1 - 2 && y <= b.Y2 + 2)) list.Add(new WorldSpawn(x, y, 0, false, true));
                }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>
    /// The rows of worlded-spawns.json, or of the editor's api/mod_spawns answer (api 1): the project's own start point
    /// (kind "start") when there is one, else a point in each basement. With <paramref name="uncheckedIsGuess"/> (the editor's
    /// answer for an old mod) a point it could not check for free floor (free: false) counts as a guess.
    /// Empty for a format this app does not know.
    /// </summary>
    public static List<WorldSpawn> SpawnRows(JsonObject j, bool uncheckedIsGuess = false)
    {
        var list = new List<WorldSpawn>();
        if (j["api"]?.GetValue<int>() != 1 || j["spawns"] is not JsonArray a) return list;
        var rows = a.OfType<JsonObject>().ToList();
        var start = rows.Where(e => e["kind"]?.GetValue<string>() == "start").ToList();
        foreach (var e in start.Count > 0 ? start : rows.Where(e => (e["kind"]?.GetValue<string>() ?? "basement") == "basement"))
            if (e["x"]?.GetValue<int>() is { } x && e["y"]?.GetValue<int>() is { } y && e["z"]?.GetValue<int>() is { } z)
                list.Add(new WorldSpawn(x, y, z, z < 0, uncheckedIsGuess && e["free"]?.GetValue<bool>() == false));
        return list;
    }

    /// <summary>The world mods in a mods folder (projects of the world editor, built or not).</summary>
    public static List<WorldMod> List(string? modsDir)
    {
        if (string.IsNullOrEmpty(modsDir) || !Directory.Exists(modsDir)) return [];
        try { return Directory.EnumerateDirectories(modsDir).Select(Read).OfType<WorldMod>().OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> Files(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).Equals(ProjectFile, StringComparison.OrdinalIgnoreCase));

    /// <summary>The files of a mod (paths, sizes, contents), without the editor's project file: equal for two equal copies.</summary>
    public static string Fingerprint(string dir)
    {
        if (!Directory.Exists(dir)) return "";
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var f in Files(dir).Select(f => (Rel: Path.GetRelativePath(dir, f).Replace('\\', '/').ToLowerInvariant(), Full: f)).OrderBy(f => f.Rel, StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes(f.Rel + "\n"));
            using var s = File.OpenRead(f.Full);
            sha.AppendData(SHA256.HashData(s));
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    public static bool SameFolder(string a, string b) =>
        string.Equals(DedicatedServer.RealPath(a).TrimEnd('\\'), DedicatedServer.RealPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Copies a built mod into &lt;profile&gt;\mods\&lt;id&gt; (without the project file). An older copy there is moved to
    /// &lt;backupRoot&gt;\&lt;id&gt;-&lt;time&gt; first. Nothing is copied when both are the same folder (a link).
    /// </summary>
    public static WorldModInstall Install(string srcDir, string profileModsDir, string backupRoot)
    {
        var mod = Read(srcDir) ?? throw new InvalidOperationException("world.notWorldMod");
        if (!mod.Built) throw new InvalidOperationException("world.notBuilt");
        var dst = Path.Combine(profileModsDir, mod.Id);
        if (Directory.Exists(dst) && SameFolder(srcDir, dst)) return new WorldModInstall(dst, null);
        string? backup = null;
        if (Directory.Exists(dst))
        {
            backup = Path.Combine(backupRoot, mod.Id + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(backupRoot);
            Directory.Move(dst, backup);
            BackupSpace.PruneMods(backupRoot);
        }
        var tmp = dst + ".pzcfg-tmp";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        try
        {
            foreach (var f in Files(srcDir))
            {
                var to = Path.Combine(tmp, Path.GetRelativePath(srcDir, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to);
            }
            Directory.Move(tmp, dst);
        }
        catch
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            if (backup is not null && !Directory.Exists(dst)) Directory.Move(backup, dst);
            throw;
        }
        return new WorldModInstall(dst, backup);
    }
}

/// <summary>The Bunker Lift mod (Steam Workshop): a world mod with BunkerLiftData.lua needs it for its lifts.</summary>
public static class BunkerLift
{
    public const string ModId = "BunkerLift";
    public const string WorkshopId = "3857720053";
}

/// <summary>The server's world save: basements and map changes appear only when a world is created.</summary>
public static class ServerWorld
{
    public static string SaveDir(ServerConfig cfg) => Path.Combine(cfg.ProfileDir, "Saves", "Multiplayer", cfg.Name);

    public static bool Exists(ServerConfig cfg)
    {
        var d = SaveDir(cfg);
        try { return Directory.Exists(d) && Directory.EnumerateFileSystemEntries(d).Any(); }
        catch (IOException) { return false; }
    }

    /// <summary>Moves the world to &lt;profile&gt;\pzcfg-backups\_worlds\&lt;server&gt;-&lt;time&gt;; the next start makes a new one. Players' accounts (db) stay.</summary>
    public static string MoveToBackup(ServerConfig cfg) => WorldBackups.Reset(cfg.ProfileDir, cfg.Name);
}
