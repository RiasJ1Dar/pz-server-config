using System.Buffers.Binary;
using System.Text;
using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>Single-player saves: map_sand.bin read and written byte for byte, the saves of a profile, editing one like a server.</summary>
public class SaveGamesTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pzcfg-saves-" + Guid.NewGuid().ToString("N"));

    public SaveGamesTests() => Directory.CreateDirectory(root);

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    /// <summary>A map_sand.bin as the game writes it (SandboxOptions.save): "SAND", 253, 6, count, pairs, preset.</summary>
    private static byte[] Sand(string preset, params (string Name, string Value)[] items)
    {
        using var ms = new MemoryStream();
        void Int(int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); ms.Write(b); }
        void Str(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            Span<byte> b = stackalloc byte[2];
            BinaryPrimitives.WriteInt16BigEndian(b, (short)bytes.Length);
            ms.Write(b);
            ms.Write(bytes);
        }
        ms.Write("SAND"u8);
        Int(253); Int(6); Int(items.Length);
        foreach (var (n, v) in items) { Str(n); Str(v); }
        Str(preset);
        return ms.ToArray();
    }

    private static readonly (string, string)[] Items =
    [
        ("Zombies", "4"), ("ZombieLore.Speed", "2"), ("ZombieConfig.PopulationMultiplier", "0.65"),
        ("ZombieVoronoiNoise", "true"), ("Map.AllowMiniMap", "false"), ("SomeMod.Unknown", "Привіт"),
    ];

    private string MakeSave(string mode, string name, byte[] sand, string? mods = null)
    {
        var dir = Path.Combine(root, "Saves", mode, name);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "map_sand.bin"), sand);
        if (mods is not null) File.WriteAllText(Path.Combine(dir, "mods.txt"), mods);
        return dir;
    }

    [Fact]
    public void TheFileIsReadAndWrittenByteForByte()
    {
        var data = Sand("Apocalypse", Items);
        var bin = SandboxBin.Parse(data);
        Assert.Equal((253, 6, "Apocalypse"), (bin.WorldVersion, bin.Version, bin.Preset));
        Assert.Equal(6, bin.Items.Count);
        Assert.Equal("0.65", bin.Get("ZombieConfig.PopulationMultiplier"));
        Assert.Equal("Привіт", bin.Get("SomeMod.Unknown"));
        Assert.Equal(data, bin.ToBytes());
        bin.Set("ZombieLore.Speed", "1");
        bin.Set("New.Option", "3");
        var again = SandboxBin.Parse(bin.ToBytes());
        Assert.Equal("1", again.Get("ZombieLore.Speed"));
        Assert.Equal("3", again.Get("New.Option"));
        Assert.Equal(1, again.Items.ToList().FindIndex(x => x.Name == "ZombieLore.Speed"));
        Assert.Throws<FormatException>(() => SandboxBin.Parse("NOPE0000000000000000"u8.ToArray()));
        Assert.Throws<FormatException>(() => SandboxBin.Parse(data[..^5]));
    }

    /// <summary>With PZCFG_SAND_SAMPLE pointing at a map_sand.bin the game wrote: read and written back unchanged, every name known.</summary>
    [Fact]
    public void ARealFileRoundTrips()
    {
        var path = Environment.GetEnvironmentVariable("PZCFG_SAND_SAMPLE");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) Assert.Skip("PZCFG_SAND_SAMPLE is not set");
        var data = File.ReadAllBytes(path);
        var bin = SandboxBin.Parse(data);
        Assert.Equal(data, bin.ToBytes());
        var keys = Schema.LoadBundled().Sandbox.Select(o => o.Key).ToHashSet();
        Assert.All(bin.Items, i => Assert.Contains(i.Name, keys));
    }

    [Fact]
    public void SavesOfAProfile()
    {
        MakeSave("Sandbox", "Old", Sand("", Items));
        MakeSave("Apocalypse", "New", Sand("Apocalypse", Items), """
            VERSION = 1,
            mods
            {
                mod = \ModA,
                mod = \ModB,
            }
            maps
            {
                map = Muldraugh, KY,
            }
            """);
        File.SetLastWriteTime(Path.Combine(root, @"Saves\Sandbox\Old\map_sand.bin"), DateTime.Now.AddDays(-2));
        // What a client keeps of servers it joined is not a single-player game; a folder without map_sand.bin is no save.
        MakeSave("Multiplayer", "1234_server", Sand("", Items));
        Directory.CreateDirectory(Path.Combine(root, @"Saves\Sandbox\Empty"));
        var list = SaveGames.List(root);
        Assert.Equal(["save:Apocalypse/New", "save:Sandbox/Old"], list.Select(s => s.Id));
        Assert.Equal(["ModA", "ModB"], list[0].Mods);
        Assert.Equal(["Muldraugh, KY"], list[0].Maps);
        Assert.Null(SaveGames.Open(root, "save:Multiplayer/1234_server"));
        Assert.Null(SaveGames.Open(root, "save:Sandbox/../Old"));
        Assert.Null(SaveGames.Open(root, "save:Sandbox/Empty"));
        Assert.Empty(SaveGames.List(Path.Combine(root, "nothing")));
    }

    [Fact]
    public void ASaveIsEditedLikeAServerWithABackup()
    {
        var dir = MakeSave("Sandbox", "Mine", Sand("", Items));
        var schema = Schema.LoadBundled();
        var cfg = ServerConfig.Open(root, "save:Sandbox/Mine");
        Assert.NotNull(cfg.Save);
        Assert.False(cfg.IniExists);
        var speed = schema.Find(OptionKind.Sandbox, "ZombieLore.Speed")!;
        Assert.Equal("2", cfg.GetFileValue(speed));
        Assert.Null(cfg.GetFileValue(schema.Find(OptionKind.Server, "PVP")!));

        var r = cfg.Apply(schema, [new(OptionKind.Sandbox, "ZombieLore.Speed", "1"), new(OptionKind.Sandbox, "ZombieConfig.PopulationMultiplier", "2")]);
        Assert.True(r.Ok, string.Join("; ", r.Errors.Select(e => e.Key + " " + e.Error.Code)));
        Assert.Equal(1, r.Written);
        var bin = SandboxBin.Load(Path.Combine(dir, "map_sand.bin"));
        Assert.Equal("1", bin.Get("ZombieLore.Speed"));
        Assert.Equal("2.0", bin.Get("ZombieConfig.PopulationMultiplier"));
        Assert.Equal("Привіт", bin.Get("SomeMod.Unknown"));
        Assert.StartsWith(Path.Combine(root, "pzcfg-backups", "_saves", "Sandbox", "Mine"), r.BackupDir);
        Assert.Equal(Sand("", Items), File.ReadAllBytes(Path.Combine(r.BackupDir!, "map_sand.bin")));

        // The same value again writes nothing; a server option is refused.
        Assert.Equal(0, cfg.Apply(schema, [new(OptionKind.Sandbox, "ZombieLore.Speed", "1")]).Written);
        var bad = cfg.Apply(schema, [new(OptionKind.Server, "PVP", "false")]);
        Assert.False(bad.Ok);
        Assert.Equal("save.serverOption", bad.Errors[0].Error.Code);

        // A backup goes back into the save.
        var id = Path.GetFileName(r.BackupDir!);
        Backups.Restore(cfg, id);
        Assert.Equal(Sand("", Items), File.ReadAllBytes(Path.Combine(dir, "map_sand.bin")));
        Assert.Equal("2", cfg.GetFileValue(speed));
    }

    [Fact]
    public void ValuesAndTheGameProcess()
    {
        var schema = Schema.LoadBundled();
        var dbl = schema.Find(OptionKind.Sandbox, "ZombieConfig.PopulationMultiplier")!;
        Assert.Equal("2.0", ServerConfig.BinValue(dbl, "2"));
        Assert.Equal("0.65", ServerConfig.BinValue(dbl, "0.65"));
        Assert.Equal("3", ServerConfig.BinValue(schema.Find(OptionKind.Sandbox, "ZombieLore.Speed")!, "3"));
        Assert.True(SaveGames.UsesProfile(@"""C:\Steam\ProjectZomboid64.exe"" -cachedir=""" + root + @"""", root));
        Assert.False(SaveGames.UsesProfile(@"""C:\Steam\ProjectZomboid64.exe"" -cachedir=D:\other", root));
        Assert.True(SaveGames.UsesProfile(@"""C:\Steam\ProjectZomboid64.exe""", GameLocator.DefaultProfileDir));
    }
}
