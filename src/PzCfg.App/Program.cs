using System.Windows;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>
/// Command line: PzServerConfig.exe [--mcp | --update-mods | --update-server] [--profile &lt;dir&gt;] [--server &lt;name&gt;] [--lang uk|en]
/// [--install &lt;dedicated server dir&gt;] [--steamcmd &lt;steamcmd.exe&gt;] [--nosteam]
/// </summary>
public sealed record CliOptions(bool Mcp, string? Profile, string? Server, string? Lang)
{
    public bool UpdateMods { get; init; }
    public bool UpdateServer { get; init; }
    public string? Install { get; init; }
    public string? SteamCmd { get; init; }
    public bool NoSteam { get; init; }
    /// <summary>--restarter --at 06:00,18:00 --warn 10,5,1: the scheduled-restart helper the start script runs next to the server.</summary>
    public bool Restarter { get; init; }
    public string? At { get; init; }
    public string? Warn { get; init; }

    public static CliOptions Parse(string[] args)
    {
        bool mcp = false, update = false, updateServer = false, nosteam = false, restarter = false;
        string? profile = null, server = null, lang = null, install = null, steamcmd = null, at = null, warn = null;
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (a.ToLowerInvariant())
            {
                case "--mcp": mcp = true; break;
                case "--profile": profile = Next(); break;
                case "--server": server = Next(); break;
                case "--lang": lang = Next(); break;
                case "--update-mods": update = true; break;
                case "--update-server": updateServer = true; break;
                case "--install": install = Next(); break;
                case "--steamcmd": steamcmd = Next(); break;
                case "--nosteam": nosteam = true; break;
                case "--restarter": restarter = true; break;
                case "--at": at = Next(); break;
                case "--warn": warn = Next(); break;
            }
        }
        return new CliOptions(mcp, profile, server, lang) { UpdateMods = update, UpdateServer = updateServer, Install = install, SteamCmd = steamcmd, NoSteam = nosteam,
            Restarter = restarter, At = at, Warn = warn };
    }
}

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var options = CliOptions.Parse(args);
        if (options.Mcp) return McpMode.RunAsync(options).GetAwaiter().GetResult();
        if (options.Restarter) return Launcher.RunRestarter(options);
        if (options.UpdateMods || options.UpdateServer) return Launcher.RunCli(options);

        if (Bridge.SingleFile) AppUpdate.CleanOld(ExePath);  // what an update left behind
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.DispatcherUnhandledException += (_, e) =>
        {
            MessageBox.Show(e.Exception.ToString(), "PZ Server Config", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
        app.Run(new MainWindow(options));
        return 0;
    }

    public static string ExePath => Environment.ProcessPath ?? "PzServerConfig.exe";

    public static string AppVersion =>
        typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
