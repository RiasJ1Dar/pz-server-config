using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

public class ConnectivityTests
{
    [Theory]
    [InlineData("93.170.1.2", "public")]
    [InlineData("192.168.1.10", "private")]
    [InlineData("10.0.0.1", "private")]
    [InlineData("172.20.3.4", "private")]
    [InlineData("172.32.3.4", "public")]
    [InlineData("100.64.0.1", "cgnat")]
    [InlineData("100.127.255.254", "cgnat")]
    [InlineData("100.128.0.1", "public")]
    [InlineData("0.0.0.0", "unknown")]
    [InlineData(null, "unknown")]
    [InlineData("not an ip", "unknown")]
    public void TheRoutersAddressIsSortedOut(string? ip, string kind) => Assert.Equal(kind, Connectivity.Kind(ip));

    [Theory]
    [InlineData("*", 16261, true)]
    [InlineData("16261", 16261, true)]
    [InlineData("16261,16262", 16262, true)]
    [InlineData("16000-17000", 16261, true)]
    [InlineData("27015", 16261, false)]
    [InlineData("16262-16300", 16261, false)]
    public void PortLists(string ports, int port, bool inside) => Assert.Equal(inside, Connectivity.PortIn(ports, port));

    private static readonly string[] Apps = [@"D:\Steam\steamapps\common\ProjectZomboid\"];
    private static Connectivity.FwRule Rule(string name, bool allow = true, int protocol = 17, string? ports = "16261", string? app = null, bool inbound = true, bool enabled = true, int profiles = 7) =>
        new(name, enabled, inbound, allow, protocol, ports, app, profiles);

    [Fact]
    public void FirewallRulesForTheServersPort()
    {
        Assert.Equal(("off", null), Connectivity.Firewall(false, [Rule("x")], 2, 16261, Apps));
        Assert.Equal(("allowed", "ports"), Connectivity.Firewall(true, [Rule("ports")], 2, 16261, Apps));
        // the game's own rule (Windows asks on its first start): any port, but only for the game
        Assert.Equal(("allowed", "game"), Connectivity.Firewall(true,
            [Rule("game", protocol: 256, ports: "*", app: @"D:\Steam\steamapps\common\ProjectZomboid\ProjectZomboid64.exe")], 2, 16261, Apps));
        // a rule for another program, for TCP only, outbound, off or for another network profile does not count
        Assert.Equal(("missing", null), Connectivity.Firewall(true,
            [Rule("other", app: @"C:\Other\a.exe"), Rule("tcp", protocol: 6), Rule("out", inbound: false), Rule("off", enabled: false), Rule("domain", profiles: 1)],
            2, 16261, Apps));
        // any program, any port: Windows has many of those for its services; not a rule for the server
        Assert.Equal(("missing", null), Connectivity.Firewall(true, [Rule("svc", protocol: 256, ports: "*")], 2, 16261, Apps));
        // a block rule wins
        Assert.Equal(("blocked", "block"), Connectivity.Firewall(true, [Rule("ports"), Rule("block", allow: false)], 2, 16261, Apps));
    }

    [Fact]
    public void TheFirewallCommandNamesTheRuleAndPorts() =>
        Assert.Equal("advfirewall firewall add rule name=\"Project Zomboid server (PZ Server Studio)\" dir=in action=allow protocol=UDP localport=16261,16262",
            Connectivity.FirewallCommand([16261, 16262]));
}

/// <summary>A pretend router on 127.0.0.1: its description and the WANIPConnection actions the check uses.</summary>
public class ConnectivityRouterTests
{
    private const string Svc = "urn:schemas-upnp-org:service:WANIPConnection:1";

    private static async Task Serve(System.Net.Sockets.TcpListener l, Dictionary<int, string> maps, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using var c = await l.AcceptTcpClientAsync(ct);
            var s = c.GetStream();
            var buf = new byte[16384]; var got = 0;
            string req;
            while (true)
            {
                got += await s.ReadAsync(buf.AsMemory(got), ct);
                req = System.Text.Encoding.UTF8.GetString(buf, 0, got);
                var head = req.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (head < 0) continue;
                var len = System.Text.RegularExpressions.Regex.Match(req, @"Content-Length:\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!len.Success || got - head - 4 >= int.Parse(len.Groups[1].Value)) break;
            }
            string body; var status = "200 OK";
            if (req.StartsWith("GET", StringComparison.Ordinal))
                body = $"<?xml version=\"1.0\"?><root xmlns=\"urn:schemas-upnp-org:device-1-0\"><device><friendlyName>Test router</friendlyName><deviceList><device><serviceList>"
                    + $"<service><serviceType>urn:schemas-upnp-org:service:Layer3Forwarding:1</serviceType><controlURL>/l3f</controlURL></service>"
                    + $"<service><serviceType>{Svc}</serviceType><controlURL>/ctl/IPConn</controlURL></service></serviceList></device></deviceList></device></root>";
            else
            {
                var act = System.Text.RegularExpressions.Regex.Match(req, "SOAPAction:\\s*\"[^#]+#(\\w+)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value;
                string Arg(string n) => System.Text.RegularExpressions.Regex.Match(req, $"<{n}>(.*?)</{n}>").Groups[1].Value;
                string? inner = act switch
                {
                    "GetExternalIPAddress" => "<NewExternalIPAddress>93.170.1.2</NewExternalIPAddress>",
                    "GetSpecificPortMappingEntry" => maps.TryGetValue(int.Parse(Arg("NewExternalPort")), out var ip) ? $"<NewInternalClient>{ip}</NewInternalClient>" : null,
                    "AddPortMapping" when Arg("NewExternalPort") == "16999" => null,  // like a router that cannot open ports
                    "AddPortMapping" => (maps[int.Parse(Arg("NewExternalPort"))] = Arg("NewInternalClient")) is not null && Arg("NewProtocol") == "UDP" ? "" : null,
                    _ => null,
                };
                if (inner is null) { status = "500 Internal Server Error"; body = "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><s:Fault><detail><UPnPError><errorCode>" + (act == "AddPortMapping" ? "501</errorCode><errorDescription>Action Failed</errorDescription>" : "714</errorCode>") + "</UPnPError></detail></s:Fault></s:Body></s:Envelope>"; }
                else body = $"<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body><u:{act}Response xmlns:u=\"{Svc}\">{inner}</u:{act}Response></s:Body></s:Envelope>";
            }
            var bytes = System.Text.Encoding.UTF8.GetBytes(body);
            var resp = System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/xml\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
            await s.WriteAsync(resp, ct); await s.WriteAsync(bytes, ct);
        }
    }

    [Fact]
    public async Task ReadsTheRouterAndItsPortForwarding()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var maps = new Dictionary<int, string> { [16261] = "192.168.31.4" };
        var server = Serve(l, maps, cts.Token);
        try
        {
            var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var r = await Connectivity.ReadRouterAsync(http, $"http://127.0.0.1:{port}/desc.xml");
            Assert.NotNull(r);
            Assert.Equal("Test router", r.Name);
            Assert.Equal($"http://127.0.0.1:{port}/ctl/IPConn", r.Control.ToString());
            Assert.Equal("93.170.1.2", await Connectivity.ExternalIpAsync(http, r));
            Assert.Equal("192.168.31.4", await Connectivity.MappingAsync(http, r, 16261));
            Assert.Null(await Connectivity.MappingAsync(http, r, 16262));
            Assert.Null(await Connectivity.AddMappingAsync(http, r, 16262, "192.168.31.4"));
            Assert.Equal("192.168.31.4", await Connectivity.MappingAsync(http, r, 16262));
            Assert.Equal("501 Action Failed", await Connectivity.AddMappingAsync(http, r, 16999, "192.168.31.4"));
            // a device outside this network is not asked
            Assert.Null(await Connectivity.ReadRouterAsync(http, "http://93.170.1.2:5000/desc.xml"));
        }
        finally { cts.Cancel(); l.Stop(); try { await server; } catch (Exception) { } }
    }
}
