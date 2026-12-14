using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>Starting a dedicated server and updating its Workshop mods; shared by the window, MCP and the command line.</summary>
public static class Launcher
{
    /// <summary>What a start uses: the app's settings, with anything given explicitly put first.</summary>
    public static LaunchOptions Options(Settings s, string? install = null, string? steamCmd = null, bool? updateMods = null,
        bool? steam = null, int? memoryGb = null) => new(
        InstallDir: (install ?? s.ServerInstall ?? DedicatedServer.FindInstall()) is { Length: > 0 } dir ? DedicatedServer.RealPath(dir) : "",
        SteamCmd: DedicatedServer.FindSteamCmd(steamCmd ?? s.SteamCmd),
        UpdateMods: updateMods ?? s.UpdateMods ?? true,
        Steam: steam ?? s.SteamMode ?? true,
        MemoryGb: Math.Clamp(memoryGb ?? s.MemoryGb ?? DedicatedServer.DefaultMemoryGb(), 1, 64));

    /// <summary>The start script of a server: &lt;profile&gt;\pzcfg-launch\&lt;server&gt;.bat.</summary>
    public static string ScriptPath(string profile, string server) => Path.Combine(profile, "pzcfg-launch", server + ".bat");

    public static string WriteScript(string profile, string server, LaunchOptions o)
    {
        if (!DedicatedServer.IsInstall(o.InstallDir)) throw new DirectoryNotFoundException("No dedicated server in '" + o.InstallDir + "'");
        var path = ScriptPath(profile, server);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var text = DedicatedServer.StartScript(Program.ExePath, profile, server, o);
        File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
        return path;
    }

    /// <summary>Writes the script and runs it in its own console window (not attached to this process's streams).</summary>
    public static string Start(string profile, string server, LaunchOptions o)
    {
        var path = WriteScript(profile, server, o);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)! });
        return path;
    }

    public static Task<WorkshopUpdateResult> UpdateAsync(ServerConfig cfg, string profile, LaunchOptions o, Action<string>? log, CancellationToken ct = default)
    {
        if (!DedicatedServer.IsInstall(o.InstallDir)) throw new DirectoryNotFoundException("No dedicated server in '" + o.InstallDir + "'");
        if (o.SteamCmd is null) throw new FileNotFoundException("steamcmd.exe was not found");
        return DedicatedServer.UpdateWorkshopAsync(o.SteamCmd, o.InstallDir, DedicatedServer.WorkshopIds(cfg), validate: false,
            syncToProfile: o.Steam ? null : profile, log, ct);
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int pid);

    /// <summary>
    /// PzServerConfig.exe --update-mods --profile &lt;dir&gt; --server &lt;name&gt; [--install &lt;dir&gt;] [--steamcmd &lt;exe&gt;] [--nosteam]:
    /// what the start script runs first. Prints to the console of the script; exit code 1 when an item failed.
    /// </summary>
    public static int RunCli(CliOptions o)
    {
        AttachConsole(-1);
        var output = Console.Out;
        try
        {
            var settings = Settings.Load();
            var ws = new Workspace(o.Profile is not null && Directory.Exists(o.Profile) ? o.Profile : settings.Profile);
            var server = o.Server ?? ws.Servers().FirstOrDefault() ?? throw new InvalidOperationException("No servers in " + ws.ProfileDir);
            var cfg = ws.Open(server);
            var opts = Options(settings, o.Install, o.SteamCmd, steam: o.NoSteam ? false : null);
            var ids = DedicatedServer.WorkshopIds(cfg);
            output.WriteLine($"[PZ Server Config] {server}: {ids.Count} Workshop item(s)");
            if (ids.Count == 0) return 0;
            var r = UpdateAsync(cfg, ws.ProfileDir, opts, line => output.WriteLine("  " + line)).GetAwaiter().GetResult();
            foreach (var i in r.Items)
                output.WriteLine($"[PZ Server Config] {i.Id}: {(i.Ok ? "OK" : "FAILED")}{(i.Message is null ? "" : " (" + i.Message + ")")}");
            foreach (var s in r.Synced) output.WriteLine("[PZ Server Config] copied to " + s);
            return r.Ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            output.WriteLine("[PZ Server Config] " + ex.Message);
            return 1;
        }
        finally
        {
            output.Flush();
        }
    }
}
