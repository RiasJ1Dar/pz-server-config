using System.Globalization;
using System.Text.RegularExpressions;
using MoonSharp.Interpreter;

namespace PzCfg.Core;

/// <summary>One of the game's challenges (New game > Challenges): its world options and its spawn point.</summary>
public sealed record GameChallenge(string Id, string Path, SpawnPoint? Spawn, IReadOnlyDictionary<string, string> Values);

/// <summary>
/// The game's challenges, media\lua\client\Challenge\*.lua. The game starts one like a preset: every world option back to its
/// default (MainScreen:setDefaultSandboxVars), then the challenge's OnInitWorld sets SandboxVars, and the player spawns at
/// its x, y, z. The rest of a challenge (items, a generator, timed hordes, the cold of Winter is Coming) is Lua the game runs
/// in single player only; a server does not get it. The files are run here in a sandbox with stand-ins for the game's functions,
/// so only what OnInitWorld writes into SandboxVars comes out.
/// </summary>
public static class GameChallenges
{
    public static string Dir(string gameDir) => System.IO.Path.Combine(gameDir, "media", "lua", "client", "Challenge");

    public static List<GameChallenge> List(string? gameDir)
    {
        var list = new List<GameChallenge>();
        if (gameDir is null || !Directory.Exists(Dir(gameDir))) return list;
        foreach (var path in Directory.EnumerateFiles(Dir(gameDir), "*.lua").OrderBy(p => p, StringComparer.Ordinal))
            if (Load(path) is { } c) list.Add(c);
        return list;
    }

    /// <summary>One challenge file (…\media\lua\client\Challenge\X.lua), or null when it is not a challenge or does not run.</summary>
    public static GameChallenge? Load(string path)
    {
        if (string.Equals(System.IO.Path.GetFileName(path), "ChallengeData.lua", StringComparison.OrdinalIgnoreCase)) return null;
        var lua = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(path)));
        var defines = lua is null ? null : System.IO.Path.Combine(lua, "shared", "defines.lua");
        try { return Read(path, defines is not null && File.Exists(defines) ? File.ReadAllText(defines) : ""); }
        catch (Exception e) when (e is InterpreterException or IOException or FormatException or UnauthorizedAccessException) { return null; }
    }

    private const string Prelude = """
        local stub
        stub = setmetatable({}, { __index = function(t) return t end, __call = function(t) return t end, __newindex = function() end })
        setmetatable(_G, { __index = function() return stub end })
        local function auto(t) return setmetatable(t, { __index = function(tt, k) local n = auto({}) rawset(tt, k, n) return n end }) end
        SandboxVars = auto({})
        __found = {}
        function addChallenge(c) table.insert(__found, c) end
        Events = setmetatable({}, { __index = function(t, k)
            if k == "OnChallengeQuery" then return { Add = function(fn) fn() end } end
            return { Add = function() end, Remove = function() end }
        end })
        """;

    private static readonly Regex SetValue = new(@"getSandboxOptions\(\)\s*:\s*getOptionByName\(\s*""([\w.]+)""\s*\)\s*:\s*setValue\(\s*([-\w.""]+)\s*\)", RegexOptions.CultureInvariant);

    private static GameChallenge? Read(string path, string definesCode)
    {
        var code = File.ReadAllText(path);
        var s = new Script(CoreModules.Preset_SoftSandbox);
        s.Options.DebugPrint = _ => { };
        s.DoString(Prelude);
        if (definesCode.Length > 0) s.DoString(definesCode);
        s.DoString(code);
        var found = s.Globals.Get("__found").Table;
        if (found is null || found.Length == 0) return null;
        var ch = found.Get(1).Table;
        if (ch is null || ch.Get("id").Type != DataType.String) return null;
        if (ch.Get("OnInitWorld").Type == DataType.Function) s.Call(ch.Get("OnInitWorld"));
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        Collect(s.Globals.Get("SandboxVars").Table!, "", values);
        // The Bunker also sets one option when the game starts (OnGameStart): getSandboxOptions():getOptionByName("X"):setValue(v).
        foreach (Match m in SetValue.Matches(code)) values[m.Groups[1].Value] = m.Groups[2].Value.Trim('"');
        SpawnPoint? spawn = null;
        double? N(string k) => ch.Get(k).Type == DataType.Number ? ch.Get(k).Number : null;
        if (N("x") is { } x && N("y") is { } y)
            spawn = N("xcell") is { } cx && N("ycell") is { } cy
                ? new SpawnPoint((int)cx * 300 + (int)x, (int)cy * 300 + (int)y, (int)(N("z") ?? 0))
                : new SpawnPoint((int)x, (int)y, (int)(N("z") ?? 0));
        return new GameChallenge(ch.Get("id").String, path, spawn, values);
    }

    private static void Collect(Table t, string prefix, Dictionary<string, string> into)
    {
        foreach (var pair in t.Pairs)
        {
            if (pair.Key.Type != DataType.String) continue;
            var key = prefix + pair.Key.String;
            switch (pair.Value.Type)
            {
                case DataType.Table: Collect(pair.Value.Table, key + ".", into); break;
                case DataType.Boolean: into[key] = pair.Value.Boolean ? "true" : "false"; break;
                case DataType.Number: into[key] = pair.Value.Number.ToString("R", CultureInfo.InvariantCulture); break;
                case DataType.String: into[key] = pair.Value.String; break;
            }
        }
    }
}
