using PzCfg.Core;

namespace PzCfg.Tests;

public sealed class ModSandboxTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pzcfg-modsb-" + Guid.NewGuid().ToString("N"));
    private static readonly Version Game = new(42, 23, 0);

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }

    private const string Sample = """
        VERSION = 1,
        /* a comment /* nested */ still a comment */
        option MyMod.Enabled
        {type = boolean, default = TRUE, page = MyMod, translation = MyMod_Enabled,}

        option MyMod.Speed
        {
            type = double, min = 0.5, max = 10, default = 1,
            page = MyMod, translation = MyMod_Speed,
        }
        option MyMod.Count {type = integer, min = -1, max = 100, default = 5, page =, translation =,}
        option MyMod.Mode {type = enum, numValues = 3, default = 2, page = MyMod, translation = MyMod_Mode, valueTranslation = MyMod_Modes,}
        option MyMod.Items {type = string, default = Base.Axe;Base.Saw, page = Loot,}
        option MyMod.LostDefault {type = boolean, page = MyMod, default = true}
        option MyMod.Broken {type = integer, min = 1, default = 2, page = MyMod,}
        option MyMod.Odd {type = float, default = 1,}
        """;

    private ModInfo Mod(string id, string? optionsText, string where = "42")
    {
        var root = Path.Combine(_dir, id);
        Directory.CreateDirectory(Path.Combine(root, "42"));
        Directory.CreateDirectory(Path.Combine(root, "common"));
        File.WriteAllText(Path.Combine(root, "42", "mod.info"), $"name={id} mod\nid={id}\n");
        if (optionsText is not null)
        {
            var media = Path.Combine(root, where, "media");
            Directory.CreateDirectory(media);
            File.WriteAllText(Path.Combine(media, "sandbox-options.txt"), optionsText);
        }
        return ModLocator.Read(root, Game, null)!;
    }

    [Fact]
    public void ParsesLikeTheGame()
    {
        var mod = Mod("MyMod", null);
        var defs = ModSandbox.Parse(Sample, mod).ToDictionary(d => d.Key);
        // LostDefault: the last value has no comma, so the game never sees "default" and drops the option.
        // Broken: no max. Odd: unknown type.
        Assert.Equal(["MyMod.Enabled", "MyMod.Speed", "MyMod.Count", "MyMod.Mode", "MyMod.Items"], defs.Keys);

        Assert.Equal(OptionType.Boolean, defs["MyMod.Enabled"].Type);
        Assert.Equal("true", defs["MyMod.Enabled"].Default);
        Assert.Equal("MyMod_Enabled", defs["MyMod.Enabled"].Tr);
        Assert.Equal("MyMod", defs["MyMod.Enabled"].Group);
        Assert.Equal("MyMod mod", defs["MyMod.Enabled"].ModName);

        Assert.Equal((0.5, 10.0, "1.0"), (defs["MyMod.Speed"].Min!.Value, defs["MyMod.Speed"].Max!.Value, defs["MyMod.Speed"].Default));

        // "page =," means no page: the game shows it in no menu; the program puts it on a page named after the mod.
        Assert.Equal(ModSandbox.NoPagePrefix + "MyMod", defs["MyMod.Count"].Group);
        Assert.Null(defs["MyMod.Count"].Tr);
        Assert.Equal("5", defs["MyMod.Count"].Default);

        Assert.Equal(3, defs["MyMod.Mode"].Count);
        Assert.Equal("2", defs["MyMod.Mode"].Default);
        Assert.Equal("MyMod_Modes", defs["MyMod.Mode"].ValueTr);

        Assert.Equal("Base.Axe;Base.Saw", defs["MyMod.Items"].Default);
        Assert.Equal("Loot", defs["MyMod.Items"].Group);
    }

    [Fact]
    public void WholeFileIsRejectedWithoutVersionOrWithAnUnknownBlock()
    {
        Assert.Throws<FormatException>(() => ModSandbox.Parse("option A.B {type = boolean, default = true,}"));
        Assert.Throws<FormatException>(() => ModSandbox.Parse("VERSION = 1, page A {x = 1,}"));
    }

    [Fact]
    public void SchemaGetsModOptionsAndPagesInLoadOrder()
    {
        var s = Schema.LoadBundled();
        var a = Mod("ModA", Sample);
        // ModB's file is in common\: the game falls back to it when the version folder has none.
        var b = Mod("ModB", "VERSION = 1,\noption MyMod.Speed {type = double, min = 0, max = 1, default = 0, page = X,}\n" +
                            "option ModB.Zombies {type = integer, min = 0, max = 9, default = 1, page = Zombie,}\n" +
                            "option Zombies {type = integer, min = 0, max = 9, default = 1, page = Zombie,}\n", "common");
        var c = Mod("ModC", null);
        var m = s.WithMods([a, b, c]);
        Assert.Same(s, s.WithMods([c]));
        Assert.Equal(s.Sandbox.Count + 6, m.Sandbox.Count);
        // MyMod.Speed stays ModA's; "Zombies" stays the game's.
        Assert.Equal(10.0, m.Find(OptionKind.Sandbox, "MyMod.Speed")!.Max);
        Assert.Null(m.Find(OptionKind.Sandbox, "Zombies")!.ModId);
        // ModB.Zombies goes onto the game's own Zombie page, which gets no mod page entry.
        Assert.Equal("ModB", m.Find(OptionKind.Sandbox, "ModB.Zombies")!.ModId);
        var modPages = m.SandboxPages.Where(p => p.ModName is not null).Select(p => p.Id).ToList();
        Assert.Equal(["MyMod", ModSandbox.NoPagePrefix + "ModA"], modPages); // Loot is the game's page
    }

    [Fact]
    public void ModOptionIsSavedIntoANewTableOfSandboxVars()
    {
        var profile = Path.Combine(_dir, "profile");
        Directory.CreateDirectory(Path.Combine(profile, "Server"));
        File.WriteAllText(Path.Combine(profile, "Server", "t.ini"), "Mods=ModA\n");
        File.WriteAllText(Path.Combine(profile, "Server", "t_SandboxVars.lua"), "SandboxVars = {\n    VERSION = 6,\n    Zombies = 4,\n}\n");
        var schema = Schema.LoadBundled().WithMods([Mod("ModA", Sample)]);
        var cfg = ServerConfig.Open(profile, "t");
        var bad = cfg.Apply(schema, [new OptionChange(OptionKind.Sandbox, "MyMod.Speed", "11")]);
        Assert.False(bad.Ok);
        var r = cfg.Apply(schema, [
            new OptionChange(OptionKind.Sandbox, "MyMod.Speed", "2.5"),
            new OptionChange(OptionKind.Sandbox, "MyMod.Mode", "3"),
            new OptionChange(OptionKind.Sandbox, "MyMod.Items", "Base.Hammer"),
        ]);
        Assert.True(r.Ok);
        Assert.Equal("2.5", cfg.Sandbox!.Get("MyMod.Speed"));
        Assert.Equal("3", cfg.Sandbox.Get("MyMod.Mode"));
        Assert.Equal("Base.Hammer", cfg.Sandbox.Get("MyMod.Items"));
        Assert.Contains("MyMod = {", File.ReadAllText(cfg.SandboxPath));
    }

    [Fact]
    public void CatalogShowsModPagesAfterTheGamesAndLabelsEnumsWithValueTranslation()
    {
        var schema = Schema.LoadBundled().WithMods([Mod("ModA", Sample)]);
        var cat = new Catalog(schema, Translations.Empty, AppTexts.Load("en"));
        var views = cat.Views(null);
        var sections = cat.Sections(views);
        var firstMod = sections.ToList().FindIndex(x => x.Kind == "mods");
        Assert.True(firstMod > 0);
        Assert.All(sections.Skip(firstMod), x => Assert.Equal("mods", x.Kind));
        Assert.Contains(sections, x => x.Id == "sandbox." + ModSandbox.NoPagePrefix + "ModA" && x.Name == "ModA mod");
        var count = views.Single(v => v.Key == "MyMod.Count");
        Assert.False(count.InGameMenu);
        Assert.Equal("ModA mod", count.Mod);
        Assert.Equal(["1", "2", "3"], views.Single(v => v.Key == "MyMod.Mode").EnumLabels);
    }
}
