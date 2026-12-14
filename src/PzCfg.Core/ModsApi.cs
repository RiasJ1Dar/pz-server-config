namespace PzCfg.Core;

public sealed record ModView(
    string Id, string Name, string Source, string? WorkshopId, string Root, bool Fits, bool OldLayout,
    IReadOnlyList<string> Require, IReadOnlyList<string> Incompatible, IReadOnlyList<string> Maps,
    string? VersionMin, string? VersionMax);

public sealed record ModNoteView(string ModId, string Code, string Level, string Text);

public sealed record ModPlanView(
    IReadOnlyList<string> Mods, string WorkshopItems, string Map,
    IReadOnlyList<string> AddedRequires, IReadOnlyList<string> MapsAdded, IReadOnlyList<string> MapsRemoved,
    IReadOnlyList<ModNoteView> Notes, IReadOnlyList<ModCopy> Copies, bool HasErrors);

public sealed record ModsStateView(
    string Server, string Profile, string PlayerProfile, bool SameProfile,
    IReadOnlyList<ModView> Installed, IReadOnlyList<string> ServerMods, string WorkshopItems, string Map,
    IReadOnlyList<string> PlayerActive, ModPlanView Current);

/// <summary>Mods for the window and MCP: what is installed, what the server and the player use, and plans.</summary>
public static class ModsApi
{
    public static ModView View(ModInfo m, Version game) => new(
        m.Id, m.Name, m.Source, m.WorkshopId, m.Root, m.FitsGame(game), m.OldLayout,
        m.Require, m.Incompatible, m.MapFolders, m.VersionMin, m.VersionMax);

    public static ModPlanView View(ModPlan p, AppTexts texts) => new(
        p.Mods, p.WorkshopValue, p.MapValue, p.AddedRequires, p.MapsAdded, p.MapsRemoved,
        p.Notes.Select(n => new ModNoteView(n.ModId, n.Code, n.Level, texts.Error(new ValueError(n.Code, n.Args)))).ToList(),
        p.Copies, p.HasErrors);

    public static ModPlan Plan(Workspace ws, ServerConfig cfg, IEnumerable<string> mods, bool refresh = false) =>
        ServerMods.Plan(ws.AllMods(refresh), mods, cfg.Ini.Get("Map"), cfg.Ini.Get("WorkshopItems"), ws.GameVersion, ws.ProfileDir);

    public static ModsStateView State(Workspace ws, ServerConfig cfg, AppTexts texts, bool refresh = false)
    {
        var all = ws.AllMods(refresh);
        var current = ServerMods.ParseList(cfg.Ini.Get("Mods"));
        var player = ws.PlayerProfileDir;
        List<string> active;
        try { active = ServerMods.PlayerActive(player); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { active = []; }
        return new ModsStateView(
            cfg.Name, ws.ProfileDir, player,
            string.Equals(Path.GetFullPath(ws.ProfileDir).TrimEnd('\\'), Path.GetFullPath(player).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase),
            all.GroupBy(m => m.Id, StringComparer.Ordinal).Select(g => ServerMods.Find(g.ToList(), g.Key)!)
                .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).Select(m => View(m, ws.GameVersion)).ToList(),
            current, cfg.Ini.Get("WorkshopItems") ?? "", cfg.Ini.Get("Map") ?? "",
            active, View(Plan(ws, cfg, current), texts));
    }
}
