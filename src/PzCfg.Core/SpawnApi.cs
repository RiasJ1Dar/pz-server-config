namespace PzCfg.Core;

public sealed record SpawnProfessionView(string Name, IReadOnlyList<int[]> Points);

public sealed record SpawnRegionView(
    string Name, string? File, string? ServerFile, bool Inline, bool Editable,
    string? Source, string? Error, int Count, IReadOnlyList<SpawnProfessionView>? Professions);

public sealed record MapInfoView(string Map, int[] Bounds, int Width, int Height, int Levels, int Tile);

public sealed record SpawnStateView(
    string Server, bool Exists, string Path, string? Error,
    IReadOnlyList<SpawnRegionView> Regions, IReadOnlyList<SpawnRegionRef> Available,
    IReadOnlyList<SpawnProfessionInfo> Professions, MapInfoView? Map,
    string? SpawnPoint, string DefaultServerFile, string? MapList);

/// <summary>Input for saving: a region as the window or an MCP client sends it.</summary>
public sealed record SpawnRegionInput(
    string Name, string? File = null, string? ServerFile = null, bool Inline = false,
    IReadOnlyList<SpawnProfessionView>? Professions = null);

/// <summary>What the window and the MCP tools share for spawn regions.</summary>
public static class SpawnApi
{
    public static SpawnStateView State(Workspace ws, ServerConfig cfg, string lang, bool withPoints = true)
    {
        var mods = ws.ModsFor(cfg);
        var set = Spawns.Load(cfg, ws.GameDir, mods);
        var texts = AppTexts.Load(lang);
        var tr = ws.TranslationsFor(cfg, texts.GameLang);
        var map = ws.PyramidFor(cfg);
        return new SpawnStateView(
            cfg.Name, set.Exists, set.RegionsPath, set.Error,
            set.Regions.Select(r => View(r, withPoints)).ToList(),
            Spawns.Available(ws.GameDir, mods),
            Spawns.Professions(ws.GameDir, tr, texts.GameLang),
            map is null ? null : new MapInfoView(map.MapName, map.Bounds, map.Width, map.Height, map.Levels, MapPyramid.TileSize),
            cfg.Ini.Get("SpawnPoint"),
            Spawns.DefaultServerFile(cfg),
            cfg.Ini.Get("Map"));
    }

    public static SpawnRegionView View(SpawnRegion r, bool withPoints) => new(
        r.Name, r.File, r.ServerFile, r.Inline, r.Editable, r.Source, r.Error, r.Count,
        withPoints ? r.Professions.Select(p => new SpawnProfessionView(p.Name, p.Points.Select(x => new[] { x.X, x.Y, x.Z }).ToList())).ToList() : null);

    /// <summary>
    /// Turns input into regions to save. Points of map files (file=) are never written; for a serverfile
    /// region without points given, the points in its file are kept.
    /// </summary>
    public static List<SpawnRegion> FromInput(ServerConfig cfg, IEnumerable<SpawnRegionInput> input, SpawnSet current)
    {
        var res = new List<SpawnRegion>();
        foreach (var i in input)
        {
            var r = new SpawnRegion { Name = i.Name ?? "" };
            if (!string.IsNullOrEmpty(i.File)) r.File = i.File;
            else if (!string.IsNullOrEmpty(i.ServerFile)) r.ServerFile = i.ServerFile;
            else r.Inline = true;
            if (r.Editable)
            {
                if (i.Professions is not null)
                    r.Professions = i.Professions.Select(p => new SpawnProfession
                    {
                        Name = p.Name ?? "",
                        Points = (p.Points ?? []).Where(a => a is { Length: >= 2 }).Select(a => new SpawnPoint(a[0], a[1], a.Length > 2 ? a[2] : 0)).ToList(),
                    }).ToList();
                else
                {
                    var old = current.Regions.FirstOrDefault(o =>
                        (r.ServerFile is not null && string.Equals(o.ServerFile, r.ServerFile, StringComparison.OrdinalIgnoreCase)) ||
                        (r.Inline && o.Inline && o.Name == r.Name));
                    if (old is not null) r.Professions = old.Professions;
                    else if (r.ServerFile is not null && Spawns.ServerFilePath(cfg, r.ServerFile) is { } path && File.Exists(path))
                    {
                        try { r.Professions = Spawns.ReadPoints(File.ReadAllText(path)); }
                        catch (Exception ex) when (ex is MoonSharp.Interpreter.InterpreterException or FormatException) { }
                    }
                }
            }
            res.Add(r);
        }
        return res;
    }
}
