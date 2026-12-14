using System.Management;

namespace PzCfg.Core;

/// <summary>Finds a running server (dedicated or hosted from the game) that uses a given profile and server name.</summary>
public static class ServerProcess
{
    /// <summary>Process ids of java servers (zombie.network.GameServer) for this profile folder and server name.</summary>
    public static IReadOnlyList<int> Find(string profileDir, string server)
    {
        var found = new List<int>();
        try
        {
            using var q = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'java.exe' OR Name = 'javaw.exe'");
            foreach (var o in q.Get().Cast<ManagementObject>())
            {
                using (o)
                {
                    if (o["CommandLine"] is string cmd && Matches(cmd, profileDir, server))
                        found.Add(Convert.ToInt32(o["ProcessId"], System.Globalization.CultureInfo.InvariantCulture));
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
        }
        return found;
    }

    /// <summary>Whether a java command line is the game's server for this profile and server name.</summary>
    public static bool Matches(string cmd, string profileDir, string server)
    {
        if (!cmd.Contains("zombie.network.GameServer", StringComparison.Ordinal)) return false;
        var args = Split(cmd);
        var name = "servertest";
        string? cache = null;
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "-servername" && i + 1 < args.Count) name = args[i + 1];
            else if (args[i].StartsWith("-cachedir=", StringComparison.Ordinal)) cache = args[i]["-cachedir=".Length..];
        }
        if (!string.Equals(name, server, StringComparison.OrdinalIgnoreCase)) return false;
        var target = Norm(profileDir);
        if (cache is null) return string.Equals(target, Norm(GameLocator.DefaultProfileDir), StringComparison.OrdinalIgnoreCase);
        return string.Equals(target, Norm(cache), StringComparison.OrdinalIgnoreCase)
            || string.Equals(Norm(DedicatedServer.RealPath(profileDir)), Norm(DedicatedServer.RealPath(cache)), StringComparison.OrdinalIgnoreCase);
    }

    private static string Norm(string p)
    {
        try { return Path.GetFullPath(p.Trim('"')).TrimEnd('\\', '/'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return p; }
    }

    /// <summary>Splits a Windows command line on spaces outside double quotes and drops the quotes.</summary>
    public static List<string> Split(string cmd)
    {
        var list = new List<string>();
        var cur = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var ch in cmd)
        {
            if (ch == '"') { quoted = !quoted; continue; }
            if (ch == ' ' && !quoted)
            {
                if (cur.Length > 0) { list.Add(cur.ToString()); cur.Clear(); }
                continue;
            }
            cur.Append(ch);
        }
        if (cur.Length > 0) list.Add(cur.ToString());
        return list;
    }
}
