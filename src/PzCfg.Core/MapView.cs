namespace PzCfg.Core;

/// <summary>What the map pictures (top-down and isometric) share in the window and the MCP tools.</summary>
public static class MapView
{
    /// <summary>The spawn map's region colours, in the same order as the window (own regions are green).</summary>
    public static readonly string[] Palette =
        ["#f59e0b", "#38bdf8", "#a78bfa", "#f472b6", "#34d399", "#fb923c", "#facc15", "#818cf8", "#2dd4bf", "#e879f9", "#a3e635", "#fda4af"];
    public const string Own = "#22c55e";

    /// <summary>The server's spawn points inside an area as marks; each region's first point carries its name.</summary>
    public static List<MapMark> SpawnMarks(Workspace ws, ServerConfig cfg, int x, int y, int w, int h, int maxLabels = 40)
    {
        var set = Spawns.Load(cfg, ws.GameDir, ws.ModsFor(cfg));
        var marks = new List<MapMark>();
        var seen = new HashSet<(int, int)>();
        for (var i = 0; i < set.Regions.Count; i++)
        {
            var r = set.Regions[i];
            var color = r.Editable ? Own : Palette[i % Palette.Length];
            var labelled = false;
            foreach (var p in r.Professions.SelectMany(p => p.Points))
                if (p.X >= x && p.X < x + w && p.Y >= y && p.Y < y + h && seen.Add((p.X, p.Y)))
                {
                    marks.Add(new MapMark(p.X, p.Y, labelled ? null : r.Name, color, 1, 1, p.Z));
                    labelled = true;
                }
        }
        if (marks.Count(m => m.Label is not null) > maxLabels) marks = marks.Select(m => m with { Label = null }).ToList();
        if (ParseSpawnPoint(cfg.Ini.Get("SpawnPoint")) is { } sp && sp.X >= x && sp.X < x + w && sp.Y >= y && sp.Y < y + h)
            marks.Add(new MapMark(sp.X, sp.Y, "SpawnPoint", "#ef4444", 1, 1, sp.Z));
        return marks;
    }

    /// <summary>The SpawnPoint option as the server reads it: exactly x,y,z, ignored when x and y are both 0.</summary>
    public static SpawnPoint? ParseSpawnPoint(string? v)
    {
        var parts = (v ?? "").Split(',');
        if (parts.Length != 3) return null;
        var n = new int[3];
        for (var i = 0; i < 3; i++)
            if (!int.TryParse(parts[i].Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out n[i])) return null;
        return n[0] == 0 && n[1] == 0 ? null : new SpawnPoint(n[0], n[1], n[2]);
    }

    /// <summary>Building types with their names in the app's language, for a legend.</summary>
    public static List<(string Label, uint Rgb)> Legend(string lang)
    {
        var texts = AppTexts.Load(lang);
        return LotMap.Types.Select(t => (texts.App("mapType_" + t.Id), t.Rgb)).ToList();
    }
}
