using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>"How friends connect": this PC's firewall, the router's port forwarding and the internet address, for one server.</summary>
public sealed partial class Bridge
{
    private (int Default, int Udp, bool Steam, bool Upnp, List<string> Apps) ConnectParams(ServerConfig cfg)
    {
        var def = int.TryParse(cfg.Ini.Get("DefaultPort"), out var d) && d > 0 ? d : 16261;
        var udp = int.TryParse(cfg.Ini.Get("UDPPort"), out var u) && u > 0 ? u : 16262;
        var upnp = !string.Equals(cfg.Ini.Get("UPnP"), "false", StringComparison.OrdinalIgnoreCase);
        // Both ports: a server hosted from the game always runs with Steam (UDPPort too); only a dedicated one started with
        // -nosteam (the "Launch" tab's setting, kept in "steam") leaves UDPPort unused.
        var steam = true;
        var apps = new[] { _ws.GameDir, _ws.ServerInstallDir }.Where(x => !string.IsNullOrEmpty(x)).Select(x => x!.TrimEnd('\\') + "\\").ToList();
        return (def, udp, steam, upnp, apps);
    }

    /// <summary>
    /// The router's UPnP error 501 to forwarding, and which router: such a router has turned forwarding off itself, usually
    /// because the provider keeps it behind the provider's own NAT (whose address may change from one check to the next).
    /// Kept while the app runs; the router button asks again.
    /// </summary>
    private static (string Error, string Router)? _routerBlocked;

    private string ConnectError(string code, params object[] args) =>
        Texts.Error(new ValueError(code, args.Select(a => Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture) ?? "").ToArray()));

    private async Task<JsonNode?> ConnectCheckAsync(JsonObject p)
    {
        var cfg = OpenLocked(p["server"]!.GetValue<string>());
        var (def, udp, steam, upnp, apps) = ConnectParams(cfg);
        var report = await Task.Run(() => Connectivity.CheckAsync(def, udp, steam, upnp, apps));
        var node = ToNode(report)!.AsObject();
        node["running"] = await Task.Run(() => ServerProcess.Find(cfg.ProfileDir, cfg.Name).Count > 0);
        node["dedicatedSteam"] = Launcher.Options(_settings).Steam;
        node["command"] = "netsh " + Connectivity.FirewallCommand(report.Ports.Select(x => x.Port));
        if (report.RouterFound && _routerBlocked is { } b && b.Router == report.RouterName) node["routerBlocked"] = b.Error;
        return node;
    }

    /// <summary>Adds the inbound UDP rule for the server's ports with netsh; Windows asks for administrator rights.</summary>
    private async Task<JsonNode?> ConnectFirewallAsync(JsonObject p)
    {
        var cfg = OpenLocked(p["server"]!.GetValue<string>());
        var (def, udp, steam, _, _) = ConnectParams(cfg);
        var ports = steam ? new[] { def, udp } : [def];
        var psi = new ProcessStartInfo("netsh", Connectivity.FirewallCommand(ports)) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            using var proc = Process.Start(psi)!;
            await proc.WaitForExitAsync();
            if (proc.ExitCode != 0) throw new InvalidOperationException(ConnectError("connect.firewallFailed", proc.ExitCode));
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)  // the user said no to the administrator prompt
        {
            throw new InvalidOperationException(ConnectError("connect.cancelled"));
        }
        return await ConnectCheckAsync(p);
    }

    /// <summary>Asks the router (UPnP) to forward the server's ports to this PC, as the game's server does with UPnP=true.</summary>
    private async Task<JsonNode?> ConnectRouterAsync(JsonObject p)
    {
        var cfg = OpenLocked(p["server"]!.GetValue<string>());
        var (def, udp, steam, _, _) = ConnectParams(cfg);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        var router = await Connectivity.FindRouterAsync(http, TimeSpan.FromSeconds(2.5)) ?? throw new InvalidOperationException(ConnectError("connect.noRouter"));
        var lan = Connectivity.LanIpFor(router.Control.Host) ?? throw new InvalidOperationException(ConnectError("connect.noLan"));
        _routerBlocked = null;
        foreach (var port in steam ? new[] { def, udp } : [def])
            if (await Connectivity.MappingAsync(http, router, port) is null && await Connectivity.AddMappingAsync(http, router, port, lan) is { } error)
            {
                // 501 "Action Failed": the router answers but has turned forwarding off itself (e.g. miniupnpd behind the provider's
                // NAT). Not a refusal of this port: the dialog explains it instead of an error.
                if (!error.StartsWith("501", StringComparison.Ordinal))
                    throw new InvalidOperationException(ConnectError("connect.routerRefused", port, error));
                _routerBlocked = (error, router.Name);
                break;
            }
        return await ConnectCheckAsync(p);
    }
}
