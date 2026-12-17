using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PzCfg.Core;

/// <summary>One UDP port the server needs (DefaultPort always; UDPPort in Steam mode).</summary>
public sealed record PortCheck(int Port, string Key, bool Listening, string Firewall, string? FirewallRule, string Router, string? RouterTo);

/// <summary>What stands between friends and the server: this PC's firewall, the router, the provider.</summary>
public sealed record ConnectivityReport(
    IReadOnlyList<PortCheck> Ports,
    IReadOnlyList<string> LanIps,
    bool FirewallKnown, bool FirewallOn,
    bool UpnpOption,
    bool RouterFound, string? RouterName, string? ExternalIp,
    string ExternalKind,            // public, private (a second router in front), cgnat (the provider's), unknown
    string? Address);               // what to give friends: external IP:DefaultPort, or null

/// <summary>
/// Checks, on this PC and its router only (no outside service), whether friends can reach a server.
/// The game's server listens on DefaultPort (UDP) and, in Steam mode, on UDPPort (UDP); with UPnP=true it asks the router
/// to forward both (GameServer: PortMapper.addMapping).
/// </summary>
public static class Connectivity
{
    public const string RuleName = "Project Zomboid server (PZ Server Studio)";

    public static List<string> LanIps() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => n.GetIPProperties())
            .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
            .SelectMany(p => p.UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.Address.ToString())
            .Distinct().ToList();

    /// <summary>The IPv4 default gateways of the working network connections (usually the home router).</summary>
    public static List<IPAddress> Gateways() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().GatewayAddresses)
            .Select(g => g.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))
            .Distinct().ToList();

    public static bool Listening(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Any(e => e.Port == port);

    /// <summary>public, private (another router in front of this one), cgnat (the provider shares one address) or unknown.</summary>
    public static string Kind(string? ip)
    {
        if (ip is null || !IPAddress.TryParse(ip, out var a) || a.AddressFamily != AddressFamily.InterNetwork) return "unknown";
        var b = a.GetAddressBytes();
        if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)) return "private";
        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return "cgnat";
        if (b[0] == 0 || b[0] == 127 || (b[0] == 169 && b[1] == 254)) return "unknown";
        return "public";
    }

    /// <summary>Does a firewall rule's port list ("*", "16261", "16261-16262", "16261,16262") take in <paramref name="port"/>?</summary>
    public static bool PortIn(string? ports, int port)
    {
        if (string.IsNullOrWhiteSpace(ports) || ports.Trim() == "*") return true;
        foreach (var part in ports.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var r = part.Split('-');
            if (r.Length == 1 && int.TryParse(r[0], out var p) && p == port) return true;
            if (r.Length == 2 && int.TryParse(r[0], out var lo) && int.TryParse(r[1], out var hi) && port >= lo && port <= hi) return true;
        }
        return false;
    }

    public sealed record FwRule(string Name, bool Enabled, bool Inbound, bool Allow, int Protocol, string? Ports, string? App, int Profiles);

    /// <summary>
    /// Windows Firewall for one port: "allowed" (an inbound allow rule for UDP that port, for any program or for one of
    /// <paramref name="apps"/>), "blocked" (an inbound block rule), "missing" (Windows asks on first start or drops it), "off".
    /// </summary>
    public static (string State, string? Rule) Firewall(bool on, IEnumerable<FwRule> rules, int profiles, int port, IReadOnlyList<string> apps)
    {
        if (!on) return ("off", null);
        bool Applies(FwRule r) => r.Enabled && r.Inbound && (r.Profiles & profiles) != 0 && (r.Protocol is 17 or 256) && PortIn(r.Ports, port)
            && (string.IsNullOrEmpty(r.App) || apps.Any(a => r.App.StartsWith(a, StringComparison.OrdinalIgnoreCase)));
        var list = rules.Where(Applies).ToList();
        if (list.FirstOrDefault(r => !r.Allow) is { } block) return ("blocked", block.Name);
        // A rule for any port of any program is not a rule for the server: Windows has many of those for system services.
        if (list.FirstOrDefault(r => r.Allow && !(string.IsNullOrEmpty(r.App) && (r.Ports is null or "*"))) is { } allow) return ("allowed", allow.Name);
        return ("missing", null);
    }

    /// <summary>The Windows Firewall rules and whether it is on for the current network; null when it cannot be read.</summary>
    public static (bool On, int Profiles, List<FwRule> Rules)? ReadFirewall()
    {
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type is null) return null;
            dynamic fw = Activator.CreateInstance(type)!;
            int profiles = fw.CurrentProfileTypes;
            var on = false;
            foreach (var p in new[] { 1, 2, 4 })
                if ((profiles & p) != 0 && (bool)fw.FirewallEnabled[p]) on = true;
            var rules = new List<FwRule>();
            foreach (dynamic r in fw.Rules)
            {
                rules.Add(new FwRule((string)(r.Name ?? ""), (bool)r.Enabled, (int)r.Direction == 1, (int)r.Action == 1, (int)r.Protocol,
                    (string?)r.LocalPorts, (string?)r.ApplicationName, (int)r.Profiles));
            }
            return (on, profiles, rules);
        }
        catch (Exception) { return null; }  // COM: no firewall service, no rights; the check says "unknown"
    }

    /// <summary>The command that adds the inbound rule for the ports (it needs administrator rights: Windows asks).</summary>
    public static string FirewallCommand(IEnumerable<int> ports) =>
        $"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow protocol=UDP localport={string.Join(',', ports)}";

    // ---- the router (UPnP IGD) ----

    public sealed record Router(string Name, Uri Control, string Service);

    private static readonly string[] Services =
    [
        "urn:schemas-upnp-org:service:WANIPConnection:2",
        "urn:schemas-upnp-org:service:WANIPConnection:1",
        "urn:schemas-upnp-org:service:WANPPPConnection:1",
    ];

    /// <summary>Asks the local network for an internet gateway (SSDP), then reads its description; null when none answers.</summary>
    /// <summary>Every IPv4 address of this PC's working network adapters (VPN and virtual adapters too).</summary>
    public static List<IPAddress> LocalIps() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.Address).Distinct().ToList();

    /// <summary>This PC's address on the network <paramref name="host"/> is on (the router's LAN), else the first LAN address.</summary>
    public static string? LanIpFor(string host)
    {
        if (IPAddress.TryParse(host, out var h) && h.AddressFamily == AddressFamily.InterNetwork)
        {
            var hb = h.GetAddressBytes();
            foreach (var a in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
                         .SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                var ab = a.Address.GetAddressBytes(); var mb = a.IPv4Mask.GetAddressBytes();
                if (mb.Length == 4 && Enumerable.Range(0, 4).All(i => (ab[i] & mb[i]) == (hb[i] & mb[i])) && !mb.All(b => b == 0)) return a.Address.ToString();
            }
        }
        return LanIps().FirstOrDefault();
    }

    public static async Task<Router?> FindRouterAsync(HttpClient http, TimeSpan wait)
    {
        var locations = new HashSet<string>();
        var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
        var sockets = new List<UdpClient>();
        try
        {
            // Unbound, Windows sends a multicast through the adapter with the lowest metric, often a VPN or virtual one,
            // so the router never hears it. Ask through every adapter (bound to its address, multicast out of it), and
            // also ask each default gateway directly.
            sockets.Add(new UdpClient(AddressFamily.InterNetwork));
            foreach (var ip in LocalIps())
            {
                try
                {
                    var u = new UdpClient(new IPEndPoint(ip, 0));
                    u.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, ip.GetAddressBytes());
                    sockets.Add(u);
                }
                catch (SocketException) { }
            }
            var gateways = Gateways().Select(g => new IPEndPoint(g, 1900)).ToList();
            foreach (var st in new[] { "urn:schemas-upnp-org:device:InternetGatewayDevice:1", "urn:schemas-upnp-org:device:InternetGatewayDevice:2" })
            {
                var msg = Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {st}\r\n\r\n");
                foreach (var (u, i) in sockets.Select((u, i) => (u, i)))
                    foreach (var to in i == 0 ? gateways.Prepend(target) : [target])
                    {
                        try { await u.SendAsync(msg, msg.Length, to); }
                        catch (SocketException) { }  // one unreachable adapter or gateway must not stop the others
                    }
            }
            var pending = sockets.ToDictionary(u => u.ReceiveAsync(), u => u);
            var until = DateTime.UtcNow + wait;
            while (pending.Count > 0 && DateTime.UtcNow < until)
            {
                var timeout = Task.Delay(until - DateTime.UtcNow);
                var done = await Task.WhenAny(pending.Keys.Cast<Task>().Append(timeout));
                if (done == timeout) break;
                var recv = (Task<UdpReceiveResult>)done;
                var u = pending[recv]; pending.Remove(recv);
                if (recv.IsCompletedSuccessfully)
                {
                    var m = Regex.Match(Encoding.ASCII.GetString(recv.Result.Buffer), @"^LOCATION:\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                    if (m.Success) locations.Add(m.Groups[1].Value.Trim());
                    pending[u.ReceiveAsync()] = u;
                }
            }
        }
        finally
        {
            foreach (var u in sockets) u.Dispose();  // also ends the receives still waiting
        }
        foreach (var loc in locations)
            if (await ReadRouterAsync(http, loc) is { } r) return r;
        return null;
    }

    /// <summary>Reads a gateway's description (the LOCATION an SSDP answer gives); null when it is not an internet gateway.</summary>
    public static async Task<Router?> ReadRouterAsync(HttpClient http, string location)
    {
        try
        {
            var uri = new Uri(location);
            if (!IsLocal(uri.Host)) return null;  // only a device on this network
            var xml = XDocument.Parse(await http.GetStringAsync(uri));
            XNamespace ns = xml.Root!.Name.Namespace;
            var name = xml.Descendants(ns + "friendlyName").FirstOrDefault()?.Value ?? uri.Host;
            foreach (var s in xml.Descendants(ns + "service"))
            {
                var type = s.Element(ns + "serviceType")?.Value;
                var control = s.Element(ns + "controlURL")?.Value;
                if (type is null || control is null || !Services.Contains(type)) continue;
                var baseUri = xml.Root.Element(ns + "URLBase")?.Value is { Length: > 0 } b ? new Uri(b) : uri;
                return new Router(name, new Uri(baseUri, control), type);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Xml.XmlException or UriFormatException) { }
        return null;
    }

    private static bool IsLocal(string host) => IPAddress.TryParse(host, out var a) && (Kind(a.ToString()) == "private" || IPAddress.IsLoopback(a));

    private static async Task<XElement?> SoapAsync(HttpClient http, Router r, string action, params (string Name, string Value)[] args) =>
        (await SoapOrErrorAsync(http, r, action, args)).Response;

    /// <summary>The action's response, or the router's UPnP error ("501 Action Failed") when it refuses.</summary>
    private static async Task<(XElement? Response, string? Error)> SoapOrErrorAsync(HttpClient http, Router r, string action, params (string Name, string Value)[] args)
    {
        var body = new StringBuilder();
        body.Append("<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>");
        body.Append($"<u:{action} xmlns:u=\"{r.Service}\">");
        foreach (var (n, v) in args) body.Append('<').Append(n).Append('>').Append(System.Security.SecurityElement.Escape(v)).Append("</").Append(n).Append('>');
        body.Append($"</u:{action}></s:Body></s:Envelope>");
        using var req = new HttpRequestMessage(HttpMethod.Post, r.Control) { Content = new StringContent(body.ToString(), Encoding.UTF8, "text/xml") };
        req.Headers.TryAddWithoutValidation("SOAPAction", $"\"{r.Service}#{action}\"");
        using var res = await http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)  // 500 + UPnPError: e.g. 714 no such mapping, 501 the router could not do it
        {
            var code = Regex.Match(text, "<errorCode>(\\d+)</errorCode>");
            var what = Regex.Match(text, "<errorDescription>([^<]*)</errorDescription>");
            return (null, code.Success ? (code.Groups[1].Value + " " + what.Groups[1].Value).Trim() : "HTTP " + (int)res.StatusCode);
        }
        return (XDocument.Parse(text).Descendants().FirstOrDefault(e => e.Name.LocalName == action + "Response"), null);
    }

    private static string? Arg(XElement? e, string name) => e?.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value;

    public static async Task<string?> ExternalIpAsync(HttpClient http, Router r) =>
        Arg(await SoapAsync(http, r, "GetExternalIPAddress"), "NewExternalIPAddress");

    /// <summary>Where the router forwards UDP <paramref name="port"/>: the internal address, or null when it does not.</summary>
    public static async Task<string?> MappingAsync(HttpClient http, Router r, int port)
    {
        var e = await SoapAsync(http, r, "GetSpecificPortMappingEntry", ("NewRemoteHost", ""), ("NewExternalPort", port.ToString(CultureInfo.InvariantCulture)), ("NewProtocol", "UDP"));
        return e is null ? null : Arg(e, "NewInternalClient");
    }

    /// <summary>
    /// Asks the router to forward UDP <paramref name="port"/> to <paramref name="lanIp"/> (as the game's server does with UPnP=true);
    /// null when it did, else the router's UPnP error.
    /// </summary>
    public static async Task<string?> AddMappingAsync(HttpClient http, Router r, int port, string lanIp)
    {
        var (_, error) = await SoapOrErrorAsync(http, r, "AddPortMapping",
            ("NewRemoteHost", ""), ("NewExternalPort", port.ToString(CultureInfo.InvariantCulture)), ("NewProtocol", "UDP"),
            ("NewInternalPort", port.ToString(CultureInfo.InvariantCulture)), ("NewInternalClient", lanIp), ("NewEnabled", "1"),
            ("NewPortMappingDescription", "PZ Server " + port), ("NewLeaseDuration", "0"));
        return error;
    }

    /// <summary>
    /// The whole check. <paramref name="apps"/>: folders of the programs that run the server (the game, the dedicated server),
    /// whose firewall rules count.
    /// </summary>
    public static async Task<ConnectivityReport> CheckAsync(int defaultPort, int udpPort, bool steam, bool upnpOption, IReadOnlyList<string> apps)
    {
        var lan = LanIps();
        var fw = ReadFirewall();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
        Router? router = null;
        string? ext = null;
        try
        {
            router = await FindRouterAsync(http, TimeSpan.FromSeconds(2.5));
            if (router is not null) ext = await ExternalIpAsync(http, router);
        }
        catch (Exception ex) when (ex is SocketException or HttpRequestException or TaskCanceledException or System.Xml.XmlException) { }
        var ports = new List<PortCheck>();
        foreach (var (port, key) in steam ? new[] { (defaultPort, "DefaultPort"), (udpPort, "UDPPort") } : [(defaultPort, "DefaultPort")])
        {
            var (state, rule) = fw is { } f ? Firewall(f.On, f.Rules, f.Profiles, port, apps) : ("unknown", null);
            string routerState = "unknown";
            string? to = null;
            if (router is not null)
            {
                try
                {
                    to = await MappingAsync(http, router, port);
                    routerState = to is null ? "missing" : lan.Contains(to) ? "ok" : "other";
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Xml.XmlException) { }
            }
            ports.Add(new PortCheck(port, key, Listening(port), state, rule, routerState, to));
        }
        var kind = Kind(ext);
        return new ConnectivityReport(ports, lan, fw is not null, fw?.On ?? false, upnpOption, router is not null, router?.Name, ext, kind,
            kind == "public" ? ext + ":" + defaultPort.ToString(CultureInfo.InvariantCulture) : null);
    }
}
