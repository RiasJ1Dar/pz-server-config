using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace PzCfg.Core;

public sealed class RconException(string code, params string[] args) : Exception(code)
{
    public ValueError Error { get; } = new(code, args);
}

/// <summary>
/// The game's remote console (zombie.network.RCONServer): Source RCON over TCP, little-endian packets
/// [size][id][type][body]\0\0, at most 4096 bytes. Commands are the admin chat commands without the slash.
/// </summary>
public static class Rcon
{
    private const int ResponseValue = 0, ExecCommand = 2, AuthResponse = 2, Auth = 3;
    private const int MaxBody = 4096 - 10;

    /// <summary>Runs one command and returns the reply. One connection per command: the game answers in order on a connection.</summary>
    public static async Task<string> RunAsync(string host, int port, string password, string command, TimeSpan timeout, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(password)) throw new RconException("rcon.off");
        if (port <= 0) throw new RconException("rcon.off");
        if (Encoding.UTF8.GetByteCount(command) > MaxBody) throw new RconException("rcon.tooLong");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(host, port, cts.Token);
            var s = tcp.GetStream();
            await Send(s, 1, Auth, password, cts.Token);
            // Reply to auth: an empty RESPONSE_VALUE, then AUTH_RESPONSE whose id is -1 when the password is wrong.
            while (true)
            {
                var (id, type, _) = await Read(s, cts.Token) ?? throw new RconException("rcon.auth");
                if (type != AuthResponse) continue;
                if (id == -1) throw new RconException("rcon.auth");
                break;
            }
            await Send(s, 2, ExecCommand, command, cts.Token);
            // An empty RESPONSE_VALUE after the command is answered only once the command's reply is sent: it marks the end.
            await Send(s, 3, ResponseValue, "", cts.Token);
            var reply = new StringBuilder();
            while (true)
            {
                var p = await Read(s, cts.Token);
                if (p is null) break;
                var (id, type, body) = p.Value;
                if (id == 3)
                {
                    // The game mirrors an empty RESPONSE_VALUE twice; take both so closing does not cut a write short.
                    await Read(s, cts.Token);
                    break;
                }
                if (id == -1 && type == AuthResponse) throw new RconException("rcon.auth");
                if (id == 2) reply.Append(body);
            }
            return reply.ToString();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RconException("rcon.timeout", port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (SocketException)
        {
            throw new RconException("rcon.refused", port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (IOException)
        {
            throw new RconException("rcon.refused", port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private static async Task Send(NetworkStream s, int id, int type, string body, CancellationToken ct)
    {
        var b = Encoding.UTF8.GetBytes(body);
        var buf = new byte[14 + b.Length];
        BinaryPrimitives.WriteInt32LittleEndian(buf, 10 + b.Length);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4), id);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8), type);
        b.CopyTo(buf, 12);
        await s.WriteAsync(buf, ct);
    }

    private static async Task<(int Id, int Type, string Body)?> Read(NetworkStream s, CancellationToken ct)
    {
        var head = new byte[4];
        if (!await Fill(s, head, ct)) return null;
        var size = BinaryPrimitives.ReadInt32LittleEndian(head);
        if (size is < 10 or > 4096) throw new IOException("bad packet size " + size);
        var data = new byte[size];
        if (!await Fill(s, data, ct)) return null;
        var id = BinaryPrimitives.ReadInt32LittleEndian(data);
        var type = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        return (id, type, Encoding.UTF8.GetString(data, 8, size - 10));
    }

    private static async Task<bool> Fill(NetworkStream s, byte[] buf, CancellationToken ct)
    {
        var got = 0;
        while (got < buf.Length)
        {
            var n = await s.ReadAsync(buf.AsMemory(got), ct);
            if (n == 0) return false;
            got += n;
        }
        return true;
    }

    /// <summary>A command argument as CommandBase splits them: spaces only inside "..."; quotes themselves cannot be passed.</summary>
    public static string Quote(string arg) => "\"" + arg.Replace('"', '\'').Replace('\r', ' ').Replace('\n', ' ') + "\"";

    /// <summary>Names from the "players" reply: "Players connected (2): \n-alice\n-bob\n".</summary>
    public static IReadOnlyList<string> ParsePlayers(string reply) => reply
        .Split('\n')
        .Select(l => l.Trim())
        .Where(l => l.StartsWith('-') && l.Length > 1)
        .Select(l => l[1..])
        .ToList();

    public static string NewPassword() => Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
}

/// <summary>The remote console of one server, with its port and password from the .ini.</summary>
public static class RconApi
{
    public const string Host = "127.0.0.1";
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    public static (int Port, string Password) Settings(ServerConfig cfg)
    {
        var port = int.TryParse(cfg.Ini.Get("RCONPort"), out var p) ? p : 27015;
        return (port, cfg.Ini.Get("RCONPassword") ?? "");
    }

    /// <summary>Gives the server an RCON password (and the default port when it is 0); takes effect on the next start.</summary>
    public static SaveResult Enable(ServerConfig cfg, Schema schema)
    {
        var (port, pwd) = Settings(cfg);
        var changes = new List<OptionChange>();
        if (string.IsNullOrEmpty(pwd)) changes.Add(new OptionChange(OptionKind.Server, "RCONPassword", Rcon.NewPassword()));
        if (port <= 0) changes.Add(new OptionChange(OptionKind.Server, "RCONPort", "27015"));
        return cfg.Apply(schema, changes);
    }

    /// <summary>Refuses to kick the player who hosts the server from the game: that would cut the host off their own game.</summary>
    public static void CheckAction(ServerConfig cfg, string action, string? user)
    {
        if (action == "kick" && user is not null
            && ServerProcess.HostPlayer(cfg.ProfileDir, cfg.Name) is { } host && string.Equals(host, user.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new RconException("rcon.kickHost", host);
    }

    public static Task<string> RunAsync(ServerConfig cfg, string command, CancellationToken ct = default)
    {
        var (port, pwd) = Settings(cfg);
        return Rcon.RunAsync(Host, port, pwd, command, Timeout, ct);
    }

    public static async Task<IReadOnlyList<string>> PlayersAsync(ServerConfig cfg, CancellationToken ct = default) =>
        Rcon.ParsePlayers(await RunAsync(cfg, "players", ct));

    /// <summary>The command for an action: message, kick, save or quit.</summary>
    public static string Command(string action, string? user = null, string? text = null) => action switch
    {
        "message" => "servermsg " + Rcon.Quote(Required(text)),
        "kick" => "kickuser " + Rcon.Quote(Required(user)) + (string.IsNullOrWhiteSpace(text) ? "" : " -r " + Rcon.Quote(text)),
        "save" => "save",
        "quit" => "quit",
        _ => throw new RconException("rcon.unknownAction", action),
    };

    /// <summary>When the game ran the command but refused the action, the error code; the game says so only in the reply text.</summary>
    public static string? ReplyError(string action, string reply) => action switch
    {
        "kick" when reply.Contains("can't be kicked", StringComparison.Ordinal) => "rcon.cantKick",
        "kick" when reply.Contains("doesn't exist", StringComparison.Ordinal) => "rcon.notOnline",
        _ => null,
    };

    private static string Required(string? s) => string.IsNullOrWhiteSpace(s) ? throw new RconException("rcon.empty") : s.Trim();
}
