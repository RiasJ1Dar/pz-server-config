using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>A game or server folder: its version (as the game shows it, e.g. 42.23.0-RC4), Steam branch and build.</summary>
/// <param name="SteamLibrary">The folder is a Steam library's app folder: the Steam client keeps it up to date, steamcmd must not.</param>
public sealed record InstallInfo(string? Version, string? Branch, string? BuildId, bool SteamLibrary);

public sealed record ServerUpdateResult(bool Ok, string? Error, string? Detail, string? Version, int ExitCode);

/// <summary>
/// The game's version string, read from zombie/core/Core.class in projectzomboid.jar: the class builds it in its static
/// initializer as <c>new GameVersion(42, 23, 0, "-RC4")</c>. A client may join a server only when both strings are equal
/// (GameClient compares them), so this is what decides whether the game and the dedicated server fit together.
/// </summary>
public static class GameVersionReader
{
    private static readonly Dictionary<string, (DateTime Stamp, string? Version)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The version of a game or server folder (projectzomboid.jar at its root or in java\), or null.</summary>
    public static string? OfInstall(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        foreach (var jar in new[] { Path.Combine(dir, "projectzomboid.jar"), Path.Combine(dir, "java", "projectzomboid.jar") })
            if (File.Exists(jar)) return FromJar(jar);
        return null;
    }

    public static string? FromJar(string jar)
    {
        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(jar); }
        catch (IOException) { return null; }
        lock (Cache)
            if (Cache.TryGetValue(jar, out var c) && c.Stamp == stamp) return c.Version;
        string? v = null;
        try
        {
            using var zip = ZipFile.OpenRead(jar);
            if (zip.GetEntry("zombie/core/Core.class") is { } e)
            {
                using var s = e.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                v = FromClass(ms.ToArray());
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { v = null; }
        lock (Cache) Cache[jar] = (stamp, v);
        return v;
    }

    /// <summary>Finds <c>new GameVersion(a, b, c, "suffix")</c> stored into Core.gameVersion and returns "a.b.c" + suffix.</summary>
    public static string? FromClass(byte[] b)
    {
        try
        {
            var r = new Reader(b);
            if (r.U4() != 0xCAFEBABE) return null;
            r.U2(); r.U2();
            var n = r.U2();
            var tag = new byte[n];
            var a = new int[n];
            var c = new int[n];
            var utf = new string?[n];
            for (var i = 1; i < n; i++)
            {
                tag[i] = r.U1();
                switch (tag[i])
                {
                    case 1: utf[i] = Encoding.UTF8.GetString(r.Bytes(r.U2())); break;
                    case 3: case 4: r.Skip(4); break;
                    case 5: case 6: r.Skip(8); i++; break;
                    case 7: case 8: case 16: case 19: case 20: a[i] = r.U2(); break;
                    case 9: case 10: case 11: case 12: case 17: case 18: a[i] = r.U2(); c[i] = r.U2(); break;
                    case 15: r.U1(); a[i] = r.U2(); break;
                    default: return null;
                }
            }
            string? Utf(int i) => i > 0 && i < n && tag[i] == 1 ? utf[i] : null;
            string? ClassName(int i) => i > 0 && i < n && tag[i] == 7 ? Utf(a[i]) : null;
            (string? Cls, string? Name, string? Desc) Member(int i)
            {
                if (i <= 0 || i >= n || tag[i] is not (9 or 10)) return (null, null, null);
                var nt = c[i];
                return nt > 0 && nt < n && tag[nt] == 12 ? (ClassName(a[i]), Utf(a[nt]), Utf(c[nt])) : (null, null, null);
            }

            r.Skip(6);
            r.Skip(2 * r.U2());
            for (var f = r.U2(); f > 0; f--) { r.Skip(6); SkipAttributes(r); }
            byte[]? code = null;
            for (var m = r.U2(); m > 0; m--)
            {
                r.U2();
                var name = Utf(r.U2());
                r.U2();
                for (var at = r.U2(); at > 0; at--)
                {
                    var an = Utf(r.U2());
                    var len = (int)r.U4();
                    if (name == "<clinit>" && an == "Code")
                    {
                        var body = new Reader(r.Bytes(len));
                        body.Skip(4);
                        code = body.Bytes((int)body.U4());
                    }
                    else r.Skip(len);
                }
                if (code is not null) break;
            }
            if (code is null) return null;

            const string Gv = "zombie/core/GameVersion";
            for (var p = 0; p + 6 <= code.Length; p++)
            {
                if (code[p] != 0xB7 || code[p + 3] != 0xB3) continue;
                var init = Member((code[p + 1] << 8) | code[p + 2]);
                if (init != (Gv, "<init>", "(IIILjava/lang/String;)V")) continue;
                if (Member((code[p + 4] << 8) | code[p + 5]).Name != "gameVersion") continue;
                // The string pushed just before the call: ldc (1 byte index) or ldc_w (2 bytes).
                foreach (var (start, idx) in new[] { (p - 2, p - 2 >= 0 && code[p - 2] == 0x12 ? code[p - 1] : -1),
                                                     (p - 3, p - 3 >= 0 && code[p - 3] == 0x13 ? (code[p - 2] << 8) | code[p - 1] : -1) })
                {
                    if (idx <= 0 || idx >= n || tag[idx] != 8) continue;
                    var suffix = Utf(a[idx]) ?? "";
                    var ints = new int[3];
                    if (Ints(code, start, 2, ints, out var before) && before >= 4 && code[before - 1] == 0x59 && code[before - 4] == 0xBB
                        && ClassName((code[before - 3] << 8) | code[before - 2]) == Gv)
                        return $"{ints[0]}.{ints[1]}.{ints[2]}{suffix}";
                }
            }
            return null;
        }
        catch (IndexOutOfRangeException) { return null; }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Reads int pushes backwards from <paramref name="end"/>: ints[k], ints[k-1] … ints[0]; where they begin.</summary>
    private static bool Ints(byte[] code, int end, int k, int[] ints, out int begin)
    {
        begin = end;
        if (k < 0) return true;
        if (end - 1 >= 0 && code[end - 1] is >= 0x02 and <= 0x08)
        {
            ints[k] = code[end - 1] - 3;
            if (Ints(code, end - 1, k - 1, ints, out begin)) return true;
        }
        if (end - 2 >= 0 && code[end - 2] == 0x10)
        {
            ints[k] = (sbyte)code[end - 1];
            if (Ints(code, end - 2, k - 1, ints, out begin)) return true;
        }
        if (end - 3 >= 0 && code[end - 3] == 0x11)
        {
            ints[k] = (short)((code[end - 2] << 8) | code[end - 1]);
            if (Ints(code, end - 3, k - 1, ints, out begin)) return true;
        }
        return false;
    }

    private static void SkipAttributes(Reader r)
    {
        for (var at = r.U2(); at > 0; at--) { r.U2(); r.Skip((int)r.U4()); }
    }

    private sealed class Reader(byte[] b)
    {
        private int _p;
        public byte U1() => b[_p++];
        public int U2() { var v = (b[_p] << 8) | b[_p + 1]; _p += 2; return v; }
        public uint U4() { var v = (uint)((b[_p] << 24) | (b[_p + 1] << 16) | (b[_p + 2] << 8) | b[_p + 3]); _p += 4; return v; }
        public byte[] Bytes(int n) { if (n < 0 || _p + n > b.Length) throw new IndexOutOfRangeException(); var r = b[_p..(_p + n)]; _p += n; return r; }
        public void Skip(int n) { if (n < 0 || _p + n > b.Length) throw new IndexOutOfRangeException(); _p += n; }
    }
}

/// <summary>Installing and updating the dedicated server (Steam app 380870) with steamcmd, on the game's own Steam branch.</summary>
public static class ServerInstall
{
    /// <summary>The Steam manifest of an app folder: &lt;lib&gt;\steamapps\appmanifest_&lt;id&gt;.acf for a Steam library,
    /// &lt;dir&gt;\steamapps\appmanifest_&lt;id&gt;.acf for a folder steamcmd installed into (force_install_dir).</summary>
    public static (string? Path, bool SteamLibrary) Manifest(string dir, string appId)
    {
        var own = Path.Combine(dir, "steamapps", $"appmanifest_{appId}.acf");
        if (File.Exists(own)) return (own, false);
        var full = Path.GetFullPath(dir).TrimEnd('\\');
        var common = Path.GetDirectoryName(full);
        var steamapps = common is null ? null : Path.GetDirectoryName(common);
        if (common is not null && steamapps is not null
            && Path.GetFileName(common).Equals("common", StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(steamapps).Equals("steamapps", StringComparison.OrdinalIgnoreCase))
        {
            var lib = Path.Combine(steamapps, $"appmanifest_{appId}.acf");
            return (File.Exists(lib) ? lib : null, true);
        }
        return (null, false);
    }

    private static readonly Regex BuildRx = new("\"buildid\"\\s+\"(\\d+)\"", RegexOptions.IgnoreCase);
    private static readonly Regex BetaRx = new("\"BetaKey\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);

    /// <summary>The branch of a manifest: the installed one (MountedConfig) first, then the chosen one (UserConfig); "public" when none.</summary>
    public static (string Branch, string? BuildId) ReadManifest(string text)
    {
        var build = BuildRx.Match(text) is { Success: true } m ? m.Groups[1].Value : null;
        var mounted = text.IndexOf("\"MountedConfig\"", StringComparison.OrdinalIgnoreCase);
        var beta = (mounted >= 0 ? BetaRx.Match(text, mounted) : Match.Empty) is { Success: true } mb ? mb
            : BetaRx.Match(text);
        var branch = beta.Success && beta.Groups[1].Value.Length > 0 ? beta.Groups[1].Value : "public";
        return (branch, build);
    }

    public static InstallInfo Info(string? dir, string appId)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return new InstallInfo(null, null, null, false);
        var (path, lib) = Manifest(dir, appId);
        string? branch = null, build = null;
        if (path is not null)
        {
            try { (branch, build) = ReadManifest(File.ReadAllText(path)); }
            catch (IOException) { }
        }
        return new InstallInfo(GameVersionReader.OfInstall(dir), branch, build, lib);
    }

    public static InstallInfo Game(string? gameDir) => Info(gameDir, DedicatedServer.GameAppId);
    public static InstallInfo Server(string? installDir) => Info(installDir, DedicatedServer.ServerAppId);

    /// <summary>A folder steamcmd may install the server into: missing, empty, or a server steamcmd installed before.</summary>
    public static bool CanInstallInto(string dir)
    {
        if (!Directory.Exists(dir)) return true;
        if (!Directory.EnumerateFileSystemEntries(dir).Any()) return true;
        return File.Exists(Path.Combine(dir, "steamapps", $"appmanifest_{DedicatedServer.ServerAppId}.acf"));
    }

    /// <summary>steamcmd arguments: anonymous login, app_update 380870 into the folder, on <paramref name="branch"/> unless public.</summary>
    public static IReadOnlyList<string> SteamCmdArgs(string installDir, string? branch, bool validate)
    {
        var a = new List<string> { "+force_install_dir", installDir, "+login", "anonymous", "+app_update", DedicatedServer.ServerAppId };
        if (!string.IsNullOrEmpty(branch) && branch != "public" && Regex.IsMatch(branch, "^[A-Za-z0-9_.\\-]+$"))
        {
            a.Add("-beta");
            a.Add(branch);
        }
        if (validate) a.Add("validate");
        a.Add("+quit");
        return a;
    }

    private static readonly Regex SuccessRx = new(@"Success! App '380870' (fully installed|already up to date)", RegexOptions.IgnoreCase);
    private static readonly Regex ErrorRx = new(@"(ERROR!|Error!)\s*(.+)$", RegexOptions.IgnoreCase);

    /// <summary>Java processes running from inside the folder: a running server keeps its files open.</summary>
    public static bool Running(string installDir)
    {
        // Compare real paths: the folder may be reached through a junction (D:\x -> E:\x) while java runs from the target.
        var root = DedicatedServer.RealPath(Path.GetFullPath(installDir)).TrimEnd('\\') + "\\";
        foreach (var p in Process.GetProcessesByName("java"))
        {
            try
            {
                if (p.MainModule?.FileName is { } f && DedicatedServer.RealPath(Path.GetDirectoryName(f)!).TrimEnd('\\') is var d
                    && (d + "\\").StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            finally { p.Dispose(); }
        }
        return false;
    }

    /// <summary>
    /// Installs or updates the dedicated server in <paramref name="installDir"/> with steamcmd. A folder of a Steam library is
    /// refused (the Steam client updates it), and so is a folder with a running server.
    /// </summary>
    public static async Task<ServerUpdateResult> UpdateAsync(string steamCmd, string installDir, string? branch, bool validate,
        Action<string>? log, CancellationToken ct = default)
    {
        installDir = Path.GetFullPath(installDir);
        if (Manifest(installDir, DedicatedServer.ServerAppId).SteamLibrary) return new ServerUpdateResult(false, "server.steamLibrary", null, null, -1);
        if (!CanInstallInto(installDir)) return new ServerUpdateResult(false, "server.folderBusy", null, null, -1);
        if (Running(installDir)) return new ServerUpdateResult(false, "server.running", null, null, -1);
        Directory.CreateDirectory(installDir);
        var psi = new ProcessStartInfo(steamCmd)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(steamCmd)!,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in SteamCmdArgs(installDir, branch, validate)) psi.ArgumentList.Add(a);
        var success = false;
        string? error = null;
        using var p = new Process { StartInfo = psi };
        void OnLine(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return;
            lock (psi)
            {
                if (SuccessRx.IsMatch(s)) success = true;
                else if (ErrorRx.Match(s) is { Success: true } m) error = m.Groups[2].Value.Trim();
            }
            log?.Invoke(s.TrimEnd());
        }
        p.OutputDataReceived += (_, e) => OnLine(e.Data);
        p.ErrorDataReceived += (_, e) => OnLine(e.Data);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } throw; }
        var ok = success && DedicatedServer.IsInstall(installDir);
        return new ServerUpdateResult(ok, ok ? null : error is null ? "server.updateFailed" : "server.steamcmdError", ok ? null : error,
            GameVersionReader.OfInstall(installDir), p.ExitCode);
    }
}
