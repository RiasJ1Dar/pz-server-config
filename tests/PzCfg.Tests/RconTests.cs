using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using PzCfg.Core;

namespace PzCfg.Tests;

public sealed class RconTests
{
    /// <summary>Answers like zombie.network.RCONServer: auth gives an empty value then AUTH_RESPONSE (id or -1);
    /// a command's reply comes in 4086-byte pieces; an empty RESPONSE_VALUE is mirrored twice.</summary>
    private static async Task FakeServer(TcpListener l, string password, Func<string, string> exec, List<string> seen)
    {
        try { await Serve(l, password, exec, seen); }
        catch (IOException) { }
    }

    private static async Task Serve(TcpListener l, string password, Func<string, string> exec, List<string> seen)
    {
        using var c = await l.AcceptTcpClientAsync();
        var s = c.GetStream();
        var auth = false;
        while (true)
        {
            var head = new byte[4];
            if (!await Fill(s, head)) return;
            var size = BinaryPrimitives.ReadInt32LittleEndian(head);
            var data = new byte[size];
            if (!await Fill(s, data)) return;
            var id = BinaryPrimitives.ReadInt32LittleEndian(data);
            var type = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
            var body = Encoding.UTF8.GetString(data, 8, size - 10);
            if (type == 3)
            {
                auth = body == password;
                await Write(s, id, 0, []);
                await Write(s, auth ? id : -1, 2, []);
                if (!auth) return;
            }
            else if (!auth)
            {
                await Write(s, -1, 2, []);
                return;
            }
            else if (type == 2)
            {
                seen.Add(body);
                var reply = Encoding.UTF8.GetBytes(exec(body));
                for (var i = 0; i < reply.Length; i += 4086)
                    await Write(s, id, 0, reply[i..Math.Min(reply.Length, i + 4086)]);
            }
            else if (type == 0)
            {
                await Write(s, id, 0, []);
                await Write(s, id, 0, []);
            }
        }
    }

    private static async Task Write(NetworkStream s, int id, int type, byte[] body)
    {
        var buf = new byte[14 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(buf, 10 + body.Length);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4), id);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(8), type);
        body.CopyTo(buf, 12);
        await s.WriteAsync(buf);
    }

    private static async Task<bool> Fill(NetworkStream s, byte[] buf)
    {
        var got = 0;
        while (got < buf.Length)
        {
            var n = await s.ReadAsync(buf.AsMemory(got));
            if (n == 0) return false;
            got += n;
        }
        return true;
    }

    private static async Task<(string Reply, List<string> Seen)> Run(string password, string given, string command, Func<string, string> exec)
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        var seen = new List<string>();
        var server = FakeServer(l, password, exec, seen);
        try
        {
            var reply = await Rcon.RunAsync("127.0.0.1", port, given, command, TimeSpan.FromSeconds(5));
            return (reply, seen);
        }
        finally
        {
            await server;
            l.Stop();
        }
    }

    [Fact]
    public async Task RunsACommandAndJoinsAReplyInPieces()
    {
        var big = new string('я', 5000); // 10000 bytes: three packets
        var (reply, seen) = await Run("pw", "pw", "servermsg \"привіт\"", _ => big);
        Assert.Equal(big, reply);
        Assert.Equal(["servermsg \"привіт\""], seen);
    }

    [Fact]
    public async Task WrongPasswordAndClosedPortAreReported()
    {
        var ex = await Assert.ThrowsAsync<RconException>(() => Run("pw", "nope", "players", _ => ""));
        Assert.Equal("rcon.auth", ex.Error.Code);
        var off = await Assert.ThrowsAsync<RconException>(() => Rcon.RunAsync("127.0.0.1", 1, "", "players", TimeSpan.FromSeconds(1)));
        Assert.Equal("rcon.off", off.Error.Code);
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        var refused = await Assert.ThrowsAsync<RconException>(() => Rcon.RunAsync("127.0.0.1", port, "pw", "players", TimeSpan.FromSeconds(3)));
        Assert.Equal("rcon.refused", refused.Error.Code);
    }

    [Fact]
    public async Task PlayersReplyIsParsed()
    {
        var (reply, _) = await Run("pw", "pw", "players", _ => "Players connected (2): \n-alice\n-Bob Smith\n");
        Assert.Equal(["alice", "Bob Smith"], Rcon.ParsePlayers(reply));
        Assert.Empty(Rcon.ParsePlayers("Players connected (0): \n"));
    }

    [Fact]
    public void CommandsQuoteArgumentsTheWayTheGameSplitsThem()
    {
        Assert.Equal("servermsg \"Restart in 5 min, say 'bye'\"", RconApi.Command("message", text: "Restart in 5 min, say \"bye\""));
        Assert.Equal("kickuser \"Bob Smith\" -r \"AFK\"", RconApi.Command("kick", "Bob Smith", "AFK"));
        Assert.Equal("kickuser \"bob\"", RconApi.Command("kick", "bob", " "));
        Assert.Equal("quit", RconApi.Command("quit"));
        Assert.Equal("rcon.empty", Assert.Throws<RconException>(() => RconApi.Command("message", text: "  ")).Error.Code);
    }

    [Fact]
    public void HostPlayerComesFromTheCoopServerArguments()
    {
        Assert.Equal("pzcfghost", ServerProcess.HostOf(
            "java.exe -Xmx4g zombie.network.GameServer -coop -servername servertest -adminusername pzcfghost -adminpassword x -cachedir=D:\\p"));
        Assert.Equal("Bob Smith", ServerProcess.HostOf("java zombie.network.GameServer -coop -adminusername \"Bob Smith\""));
        Assert.Null(ServerProcess.HostOf("java zombie.network.GameServer -servername servertest -adminusername admin"));
    }

    [Fact]
    public void RefusedKickIsAnErrorThoughTheCommandRan()
    {
        Assert.Equal("rcon.cantKick", RconApi.ReplyError("kick", "This user can't be kicked."));
        Assert.Equal("rcon.notOnline", RconApi.ReplyError("kick", "User bob doesn't exist."));
        Assert.Null(RconApi.ReplyError("kick", "User bob kicked."));
        Assert.Null(RconApi.ReplyError("raw", "This user can't be kicked."));
    }
}
