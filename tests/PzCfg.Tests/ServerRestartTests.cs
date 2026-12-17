using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>Scheduled restarts: the times, the helper (on a fake clock, with a fake server and RCON) and the start script's loop.</summary>
public class ServerRestartTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pzcfg-restart-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    [Fact]
    public void TimesAndWarningsAreCheckedAndTheNextOneFound()
    {
        Assert.Equal(["06:00", "18:30"], ServerRestart.Normalize(new RestartPlan(["18:30, 6:00", "06:00"], [1, 10, 5, 5])).Times);
        Assert.Equal([10, 5, 1], ServerRestart.Normalize(new RestartPlan(["06:00"], [1, 10, 5, 5])).Warn);
        Assert.Equal("restart.badTime", Assert.Throws<InvalidOperationException>(() => ServerRestart.ParseTimes(["25:00"])).Message);
        Assert.Equal("restart.none", Assert.Throws<InvalidOperationException>(() => ServerRestart.ParseTimes([" "])).Message);
        Assert.Equal("restart.badWarn", Assert.Throws<InvalidOperationException>(() => ServerRestart.ParseWarn([0])).Message);
        var times = ServerRestart.ParseTimes(["06:00", "18:00"]);
        Assert.Equal(new DateTime(2026, 12, 17, 18, 0, 0), ServerRestart.Next(new DateTime(2026, 12, 17, 12, 0, 0), times));
        Assert.Equal(new DateTime(2026, 12, 18, 6, 0, 0), ServerRestart.Next(new DateTime(2026, 12, 17, 18, 0, 0), times));
    }

    private sealed class Fake
    {
        public DateTime Now = new(2026, 12, 17, 5, 50, 30);
        public bool Running = true;
        public bool QuitWorks = true;
        public readonly List<(DateTime At, string Cmd)> Sent = [];

        public ServerRestart.Host Host(string flag) => new()
        {
            Running = () => Running,
            Rcon = cmd =>
            {
                Sent.Add((Now, cmd));
                if (cmd == "quit") { if (!QuitWorks) throw new IOException("refused"); Running = false; }
                return Task.FromResult("ok");
            },
            WarnText = m => $"in {m} min",
            NowText = "now",
            Flag = flag,
            Clock = () => Now,
            Delay = (d, _) => { Now += d; return Task.CompletedTask; },
        };
    }

    [Fact]
    public async Task TheHelperWarnsSavesLeavesTheFlagAndQuits()
    {
        var f = new Fake();
        var flag = Path.Combine(root, "s.restart");
        Assert.Equal(0, await ServerRestart.RunAsync(new RestartPlan(["06:00"], [10, 5, 1]), f.Host(flag)));
        Assert.Equal(["servermsg \"in 5 min\"", "servermsg \"in 1 min\"", "servermsg \"now\"", "save", "quit"], f.Sent.Select(s => s.Cmd));
        Assert.True(f.Sent[0].At >= new DateTime(2026, 12, 17, 5, 55, 0) && f.Sent[0].At < new DateTime(2026, 12, 17, 5, 55, 10));   // the 10-minute one was already past
        Assert.True(f.Sent[2].At >= new DateTime(2026, 12, 17, 6, 0, 0));
        Assert.True(File.Exists(flag));   // the start script starts it again
    }

    [Fact]
    public async Task AServerClosedByHandIsNotRestarted()
    {
        var f = new Fake();
        var flag = Path.Combine(root, "s.restart");
        var host = f.Host(flag);
        var task = ServerRestart.RunAsync(new RestartPlan(["06:00"], [1]), new ServerRestart.Host
        {
            Running = () => f.Now < new DateTime(2026, 12, 17, 5, 52, 0),
            Rcon = host.Rcon, WarnText = host.WarnText, NowText = host.NowText, Flag = flag, Clock = host.Clock, Delay = host.Delay,
        });
        Assert.Equal(0, await task);
        Assert.Empty(f.Sent);
        Assert.False(File.Exists(flag));
    }

    [Fact]
    public async Task WithoutRconTheServerKeepsRunningAndNoFlagStays()
    {
        var f = new Fake { QuitWorks = false };
        var flag = Path.Combine(root, "s.restart");
        Assert.Equal(1, await ServerRestart.RunAsync(new RestartPlan(["06:00"], []), f.Host(flag)));
        Assert.False(File.Exists(flag));
        Assert.Equal(3, f.Sent.Count(s => s.Cmd == "quit"));
    }

    [Fact]
    public void TheStartScriptLoopsOnlyWithASchedule()
    {
        var install = Path.Combine(root, "server");
        Directory.CreateDirectory(Path.Combine(install, "java"));
        var plain = DedicatedServer.StartScript(@"C:\app\PzServerConfig.exe", root, "srv", new LaunchOptions(install, null, UpdateMods: false));
        Assert.DoesNotContain(":loop", plain);
        Assert.DoesNotContain("--restarter", plain);
        var o = new LaunchOptions(install, null, UpdateMods: false, Restart: new RestartPlan(["06:00", "18:00"], [10, 1]), Lang: "uk");
        var s = DedicatedServer.StartScript(@"C:\app\PzServerConfig.exe", root, "srv", o);
        var flag = ServerRestart.FlagPath(DedicatedServer.RealPath(root), "srv");
        Assert.Contains(":loop", s);
        Assert.Contains(" --restarter --profile ", s);
        Assert.Contains(" --at 06:00,18:00 --warn 10,1 --lang uk", s);
        var java = s.IndexOf("java.exe", s.IndexOf("--restarter", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(java > 0);
        Assert.Contains("goto loop", s[java..]);
        Assert.Contains(DedicatedServer.Quote(flag), s[java..]);
        Assert.True(s.IndexOf("del", StringComparison.Ordinal) < s.IndexOf("--restarter", StringComparison.Ordinal));   // an old flag goes first
    }
}
