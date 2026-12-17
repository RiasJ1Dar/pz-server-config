using System.IO;
using System.Text.Json.Nodes;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>The "Basements" page: the game's ready-made basements and bunkers, the placement check and the mod.</summary>
public sealed partial class Bridge
{
    private string Msg(BasementMsg m) => BasementTexts.Format(Texts, m);

    /// <summary>An error of the basements code (an i18n key, "key:argument" for one argument) in the user's language.</summary>
    private Exception Localized(Exception ex)
    {
        var parts = ex.Message.Split(':', 2);
        var text = Texts.Get("app", parts[0]);
        return text is null ? ex : new InvalidOperationException(parts.Length > 1 ? Texts.App(parts[0], parts[1]) : text, ex);
    }

    private BasementCatalog BasementCat() =>
        BasementCatalog.Load(_ws.GameDir) ?? throw new InvalidOperationException(Texts.App("bsmNoGame"));

    private string ModsDir => Path.Combine(_ws.ProfileDir, "mods");

    private JsonObject BasementState(string server)
    {
        var cfg = _ws.Open(server);
        var res = new JsonObject
        {
            ["server"] = server,
            ["modsDir"] = ModsDir,
            ["world"] = ServerWorld.Exists(cfg),
            ["worldDir"] = ServerWorld.SaveDir(cfg),
        };
        var cat = BasementCatalog.Load(_ws.GameDir);
        res["ok"] = cat is not null;
        if (cat is null) return res;
        var en = _lang != "uk";
        var texts = BasementCatalog.Texts;
        var items = new JsonArray();
        foreach (var d in cat.Items())
        {
            texts.TryGetValue(d.Name, out var tx);
            items.Add(new JsonObject
            {
                ["name"] = d.Name,
                ["title"] = tx is null ? d.Name : en ? tx.TitleEn : tx.Title,
                ["group"] = tx is null ? (en ? "Other" : "Інше") : en ? tx.GroupEn : tx.Group,
                ["info"] = new JsonArray((tx is null ? [] : en ? tx.InfoEn : tx.Info).Select(s => (JsonNode)s).ToArray()),
                ["w"] = d.Width, ["h"] = d.Height, ["sx"] = d.StairX, ["sy"] = d.StairY, ["dir"] = d.StairDir,
                ["levels"] = d.Levels, ["byGame"] = d.RegisteredByGame,
                ["inMap"] = new JsonArray((tx?.InMap ?? []).Select(a => (JsonNode)new JsonArray(a[0], a[1], a[2])).ToArray()),
            });
        }
        res["items"] = items;
        var mods = ServerMods.ParseList(cfg.Ini.Get("Mods"));
        res["projects"] = new JsonArray(BasementProject.List(ModsDir).Select(p => (JsonNode)ProjectNode(p, mods, ModsDir)).ToArray());
        // The optional Bunker Lift mod that turns the stops of deep bunkers into a lift.
        res["liftMod"] = new JsonObject
        {
            ["id"] = BasementLifts.ModId,
            ["installed"] = ServerMods.Find(_ws.AllMods(), BasementLifts.ModId) is not null,
            ["inMods"] = mods.Contains(BasementLifts.ModId),
            ["workshopId"] = BasementLifts.WorkshopId,
        };
        return res;
    }

    private static JsonObject ProjectNode(BasementProject p, IReadOnlyList<string> mods, string modsDir) => new()
    {
        ["modId"] = p.ModId,
        // Houses moved or demolished in the world editor: the mod has its own map, saved there only.
        ["ownMap"] = BasementMod.HasOwnMap(Path.Combine(modsDir, p.ModId)),
        ["name"] = p.Name,
        ["inMods"] = mods.Contains(p.ModId),
        ["placements"] = new JsonArray(p.Placements.Select(q => (JsonNode)new JsonObject
        {
            ["basement"] = q.Basement, ["x"] = q.X, ["y"] = q.Y, ["z"] = q.Z,
        }).ToArray()),
    };

    private static List<BasementPlacement> Placements(JsonNode? n) =>
        (n as JsonArray ?? []).OfType<JsonObject>().Select(q => new BasementPlacement(q["basement"]!.GetValue<string>(),
            q["x"]!.GetValue<int>(), q["y"]!.GetValue<int>(), q["z"]?.GetValue<int>() ?? 0)).ToList();

    private JsonObject BasementCheckAt(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        var cat = BasementCat();
        var r = BasementCheck.Check(cat, _ws.LotsFor(cfg), p["name"]!.GetValue<string>(), p["x"]!.GetValue<int>(), p["y"]!.GetValue<int>(),
            Placements(p["placements"]));
        var lift = BasementLifts.For(cat, new BasementPlacement(p["name"]!.GetValue<string>(), p["x"]!.GetValue<int>(), p["y"]!.GetValue<int>()));
        return new JsonObject
        {
            ["status"] = r.Status,
            ["problems"] = new JsonArray(r.Problems.Select(m => (JsonNode)Msg(m)).ToArray()),
            ["warnings"] = new JsonArray(r.Warnings.Select(m => (JsonNode)Msg(m)).ToArray()),
            ["footprint"] = new JsonObject { ["x"] = r.Footprint.X, ["y"] = r.Footprint.Y, ["w"] = r.Footprint.W, ["h"] = r.Footprint.H, ["levels"] = r.Footprint.Levels },
            ["stairs"] = new JsonArray(r.Stairs.Select(s => (JsonNode)new JsonArray(s[0], s[1])).ToArray()),
            ["entry"] = new JsonArray(r.Entry[0], r.Entry[1]),
            // The bunker lift the mod will add: the levels it stops at below the surface.
            ["lift"] = lift is null ? null : new JsonArray(lift.Floors.Select(f => (JsonNode)f.Z).ToArray()),
        };
    }

    private JsonObject BasementSave(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        var cat = BasementCat();
        var proj = new BasementProject
        {
            ModId = p["modId"]?.GetValue<string>()?.Trim() ?? "",
            Name = p["name"]?.GetValue<string>()?.Trim() ?? "",
            Placements = Placements(p["placements"]).Select(q => q with { StairDir = cat.Def(q.Basement)?.StairDir }).ToList(),
        };
        if (proj.Name.Length == 0) proj.Name = proj.ModId;
        BasementModWrite w;
        try { w = BasementMod.Write(cat, _ws.LotsFor(cfg), proj, ModsDir, Path.Combine(_ws.ProfileDir, "pzcfg-backups", "_mods")); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { throw Localized(ex); }
        _ws.AllMods(refresh: true);
        var mods = ServerMods.ParseList(cfg.Ini.Get("Mods"));
        return new JsonObject
        {
            ["dir"] = w.Dir,
            ["backup"] = w.BackupDir,
            ["warnings"] = new JsonArray(w.Warnings.Select(m => (JsonNode)Msg(m)).ToArray()),
            ["project"] = ProjectNode(proj, mods, ModsDir),
        };
    }

    /// <summary>Turns the Bunker Lift mod on: Mods= gets its id and WorkshopItems= its Workshop item, so the server
    /// downloads it from the Steam Workshop even when it is not installed on this PC.</summary>
    private JsonObject BasementAddLiftMod(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        var current = ServerMods.ParseList(cfg.Ini.Get("Mods"));
        var items = ServerMods.ParseList(cfg.Ini.Get("WorkshopItems"), false);
        if (current.Contains(BasementLifts.ModId) && items.Contains(BasementLifts.WorkshopId)) return new JsonObject { ["ok"] = true, ["backup"] = null };
        var all = _ws.AllMods(refresh: true);
        var plan = ServerMods.Plan(all, [.. current.Where(m => m != BasementLifts.ModId), BasementLifts.ModId], cfg.Ini.Get("Map"),
            string.Join(';', items.Append(BasementLifts.WorkshopId).Distinct()), _ws.GameVersion, _ws.ProfileDir);
        var r = ServerMods.Apply(cfg, _ws.Schema, plan, all, _ws.GameDir, true);
        return new JsonObject
        {
            ["ok"] = r.Ok,
            ["error"] = r.Error is null ? null : Texts.Error(new ValueError(r.Error)),
            ["notes"] = new JsonArray(plan.Notes.Where(n => n.Level == "error").Select(n => (JsonNode)Texts.Error(new ValueError(n.Code, n.Args))).ToArray()),
            ["backup"] = r.BackupDir,
        };
    }

    private JsonObject BasementAddToMods(JsonObject p)
    {
        var server = p["server"]!.GetValue<string>();
        var id = p["modId"]!.GetValue<string>();
        var cfg = _ws.Open(server);
        var current = ServerMods.ParseList(cfg.Ini.Get("Mods"));
        if (current.Contains(id)) return new JsonObject { ["ok"] = true, ["backup"] = null };
        if (ServerMods.Find(_ws.AllMods(refresh: true), id) is null) throw new InvalidOperationException(Texts.App("bsmSaveFirst"));
        var plan = ModsApi.Plan(_ws, cfg, [.. current, id]);
        var r = ServerMods.Apply(cfg, _ws.Schema, plan, _ws.AllMods(), _ws.GameDir, true);
        return new JsonObject
        {
            ["ok"] = r.Ok,
            ["error"] = r.Error is null ? null : Texts.Error(new ValueError(r.Error)),
            ["notes"] = new JsonArray(plan.Notes.Where(n => n.Level == "error").Select(n => (JsonNode)Texts.Error(new ValueError(n.Code, n.Args))).ToArray()),
            ["backup"] = r.BackupDir,
        };
    }

    private JsonObject BasementNewWorld(string server)
    {
        var cfg = _ws.Open(server);
        try { return new JsonObject { ["dir"] = ServerWorld.MoveToBackup(cfg) }; }
        catch (InvalidOperationException ex) { throw Localized(ex); }
    }

    private readonly Dictionary<string, byte[]?> _bsmThumbs = new(StringComparer.Ordinal);
    private TexturePacks? _bsmPacks;

    /// <summary>
    /// The picture of a catalog basement (served as https://pzcfg.app/bsm.png?name=…): its floor with the most rooms,
    /// drawn from the game's .pzby and tile packs.
    /// </summary>
    public byte[]? BasementThumb(string name)
    {
        lock (_bsmThumbs)
            if (_bsmThumbs.TryGetValue(name, out var hit)) return hit;
        var cat = BasementCatalog.Load(_ws.GameDir);
        var file = cat?.Pzby(name);
        byte[]? png = null;
        if (file is not null)
        {
            TexturePacks packs;
            lock (_bsmThumbs) packs = _bsmPacks ??= new TexturePacks(TexturePacks.FilesFor(_ws.GameDir, []));
            var level = Enumerable.Range(0, file.Levels)
                .Select(l => (l, area: file.Rooms.Where(r => r.Level == l && r.Name != "emptyoutside").Sum(r => r.Rects.Sum(q => q.W * q.H))))
                .OrderByDescending(x => x.area).ThenBy(x => x.l).First().l;
            var squares = file.Squares(level).Select(s => (0, s.X, s.Y, (IReadOnlyList<string>)s.Tiles)).ToList();
            if (squares.Count > 0)
            {
                int x0 = squares.Min(s => s.X), y0 = squares.Min(s => s.Y);
                int w = Math.Min(IsoScene.MaxSide, squares.Max(s => s.X) - x0 + 1), h = Math.Min(IsoScene.MaxSide, squares.Max(s => s.Y) - y0 + 1);
                var scale = Math.Clamp(420.0 / ((w + h) * 32), 0.05, 0.5);
                var scene = IsoScene.FromSquares(packs, squares, x0, y0, w, h, 0, 0, scale);
                png = IsoPicture.Render(scene, crop: true);
            }
        }
        lock (_bsmThumbs)
        {
            if (_bsmThumbs.Count > 80) _bsmThumbs.Clear();
            _bsmThumbs[name] = png;
        }
        return png;
    }
}
