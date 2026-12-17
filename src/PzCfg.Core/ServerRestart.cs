using System.Globalization;

namespace PzCfg.Core;

/// <summary>When a dedicated server restarts by itself: times of day (HH:mm, local time) and the minutes before them players are warned.</summary>
public sealed record RestartPlan(IReadOnlyList<string> Times, IReadOnlyList<int> Warn);

/// <summary>
/// Scheduled restarts of a dedicated server started by this app's start script. The game has no such thing itself, only the
/// console/RCON commands servermsg, save and quit. So the start script runs in a loop and, next to the server, a helper
/// (PzServerConfig.exe --restarter) that at the time warns the players, saves the world, leaves a flag file and quits the server;
/// the script starts it again (updating the mods first) only when the flag is there, so a quit by hand still ends it.
/// The helper lives only while its server runs. Errors are InvalidOperationException with a code: restart.badTime, restart.badWarn, restart.none.
/// </summary>
public static class ServerRestart
{
    public static readonly int[] DefaultWarn = [10, 5, 1];

    /// <summary>The flag the helper leaves before it quits the server: &lt;profile&gt;\pzcfg-launch\&lt;server&gt;.restart.</summary>
    public static string FlagPath(string profile, string server) => Path.Combine(profile, "pzcfg-launch", server + ".restart");

    /// <summary>"6:00, 18:30" or a list of such: sorted, without repeats. Refuses a bad time.</summary>
    public static List<TimeOnly> ParseTimes(IEnumerable<string> items)
    {
        var list = new SortedSet<TimeOnly>();
        foreach (var part in items.SelectMany(s => s.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)))
        {
            if (!TimeOnly.TryParseExact(part.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                throw new InvalidOperationException("restart.badTime");
            list.Add(t);
        }
        if (list.Count == 0) throw new InvalidOperationException("restart.none");
        if (list.Count > 24) throw new InvalidOperationException("restart.badTime");
        return list.ToList();
    }

    /// <summary>Minutes of warning, 1–120, largest first, without repeats.</summary>
    public static List<int> ParseWarn(IEnumerable<int> items)
    {
        var list = items.Distinct().OrderByDescending(m => m).ToList();
        if (list.Count > 10 || list.Any(m => m is < 1 or > 120)) throw new InvalidOperationException("restart.badWarn");
        return list;
    }

    /// <summary>Checks and normalises a plan: times as HH:mm.</summary>
    public static RestartPlan Normalize(RestartPlan plan) =>
        new(ParseTimes(plan.Times).Select(t => t.ToString("HH:mm", CultureInfo.InvariantCulture)).ToList(), ParseWarn(plan.Warn));

    /// <summary>The next restart after <paramref name="now"/> (local time).</summary>
    public static DateTime Next(DateTime now, IReadOnlyList<TimeOnly> times)
    {
        foreach (var t in times.Order())
        {
            var at = now.Date + t.ToTimeSpan();
            if (at > now) return at;
        }
        return now.Date.AddDays(1) + times.Min().ToTimeSpan();
    }

    /// <summary>What the helper needs from the outside, so it can be tested without a server.</summary>
    public sealed class Host
    {
        public required Func<bool> Running { get; init; }
        public required Func<string, Task<string>> Rcon { get; init; }
        public required Func<int, string> WarnText { get; init; }
        public required string NowText { get; init; }
        public required string Flag { get; init; }
        public Func<DateTime> Clock { get; init; } = () => DateTime.Now;
        public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;
        public Action<string> Log { get; init; } = _ => { };
        public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(5);
        /// <summary>How long to wait for the server to show up after the script started it (mods may still be updating).</summary>
        public TimeSpan StartWait { get; init; } = TimeSpan.FromMinutes(15);
    }

    /// <summary>
    /// The helper: waits for the server, then for the next time; warns, saves, leaves the flag and quits the server.
    /// Returns 0 after a restart was started or when the server stopped by itself, 1 when the server could not be quit.
    /// </summary>
    public static async Task<int> RunAsync(RestartPlan plan, Host h, CancellationToken ct = default)
    {
        var times = ParseTimes(plan.Times);
        var warn = ParseWarn(plan.Warn);
        var start = h.Clock();
        while (!h.Running())
        {
            if (h.Clock() - start > h.StartWait) { h.Log("The server did not start; no restart scheduled."); return 0; }
            await h.Delay(h.Poll, ct);
        }
        var at = Next(h.Clock(), times);
        h.Log($"Next restart: {at:yyyy-MM-dd HH:mm}");
        var pending = warn.Select(m => (When: at.AddMinutes(-m), Minutes: m)).Where(w => w.When > h.Clock()).ToList();
        var lastCheck = h.Clock();
        while (h.Clock() < at)
        {
            await h.Delay(h.Poll, ct);
            if (h.Clock() - lastCheck >= TimeSpan.FromSeconds(20) || h.Clock() >= at)
            {
                lastCheck = h.Clock();
                if (!h.Running()) { h.Log("The server stopped; nothing to restart."); return 0; }
            }
            // Only the latest warning that is due: after a sleep of the PC, no burst of old ones.
            var due = pending.Where(w => w.When <= h.Clock()).ToList();
            if (due.Count == 0) continue;
            pending.RemoveAll(w => w.When <= h.Clock());
            if (h.Clock() < at) await Say(h, "servermsg " + PzCfg.Core.Rcon.Quote(h.WarnText(due.Min(w => w.Minutes))));
        }
        await Say(h, "servermsg " + PzCfg.Core.Rcon.Quote(h.NowText));
        await Say(h, "save");
        await h.Delay(TimeSpan.FromSeconds(5), ct);
        Directory.CreateDirectory(Path.GetDirectoryName(h.Flag)!);
        File.WriteAllText(h.Flag, at.ToString("O", CultureInfo.InvariantCulture));
        for (var i = 0; i < 3; i++)
        {
            if (await Say(h, "quit")) { h.Log("Quit sent; the start script starts the server again."); return 0; }
            await h.Delay(TimeSpan.FromSeconds(10), ct);
            if (!h.Running()) return 0;
        }
        File.Delete(h.Flag);
        h.Log("Could not quit the server over RCON; it keeps running.");
        return 1;
    }

    private static async Task<bool> Say(Host h, string command)
    {
        try
        {
            var reply = await h.Rcon(command);
            h.Log(command.Split(' ')[0] + ": " + reply.Trim());
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            h.Log(command.Split(' ')[0] + " failed: " + e.Message);
            return false;
        }
    }
}
