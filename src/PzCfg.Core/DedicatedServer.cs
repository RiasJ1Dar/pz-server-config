using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>How the app starts a dedicated server and keeps its Workshop mods up to date.</summary>
public sealed record LaunchOptions(
    string InstallDir,
    string? SteamCmd,
    bool UpdateMods = true,
    bool Steam = true,
    int MemoryGb = 8,
    bool UpdateServer = true,
    RestartPlan? Restart = null,
    string? Lang = null);

/// <summary>One Workshop item after a steamcmd run.</summary>
public sealed record WorkshopItemResult(string Id, bool Ok, string? Message);

public sealed record WorkshopUpdateResult(bool Ok, string? Error, IReadOnlyList<WorkshopItemResult> Items, IReadOnlyList<string> Synced, int ExitCode);

/// <summary>
/// The dedicated server (Steam app 380870): finding it, updating the Workshop mods a server lists in WorkshopItems= with
/// steamcmd, and starting it with a given profile (-cachedir) and server name.
/// A server started from the game ("Host") is not handled here: the game and Steam keep its mods current.
/// </summary>
public static class DedicatedServer
{
    public const string ServerAppId = "380870";
    public const string GameAppId = "108600";
    public const string SteamCmdZipUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

    /// <summary>Where the app puts steamcmd when it downloads it.</summary>
    public static string DefaultSteamCmdDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PzServerConfig", "steamcmd");

    public static bool IsInstall(string? dir) => dir is not null &&
        File.Exists(Path.Combine(dir, "java", "projectzomboid.jar")) &&
        File.Exists(Path.Combine(dir, "jre64", "bin", "java.exe"));

    /// <summary>
    /// The folder with every junction or symbolic link in it resolved. The server checks that its own files lie
    /// under its folder and stops with "Invalid prefix found" when it is started through a link to another drive.
    /// </summary>
    public static string RealPath(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return dir;
        var full = Path.GetFullPath(dir);
        var root = Path.GetPathRoot(full)!;
        var cur = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            cur = Path.Combine(cur, part);
            try
            {
                var info = new DirectoryInfo(cur);
                if (info.Exists && info.LinkTarget is not null && info.ResolveLinkTarget(true) is { } target)
                    cur = target.FullName;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return cur;
    }

    /// <summary>The dedicated server in a Steam library, or null.</summary>
    public static string? FindInstall()
    {
        foreach (var lib in GameLocator.SteamLibraries())
        {
            var dir = Path.Combine(lib, "steamapps", "common", GameLocator.DedicatedFolder);
            if (IsInstall(dir)) return dir;
        }
        return null;
    }

    public static string? FindSteamCmd(string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            var p = Directory.Exists(preferred) ? Path.Combine(preferred, "steamcmd.exe") : preferred;
            if (File.Exists(p)) return Path.GetFullPath(p);
        }
        var def = Path.Combine(DefaultSteamCmdDir, "steamcmd.exe");
        return File.Exists(def) ? def : null;
    }

    /// <summary>Downloads steamcmd from Valve and unpacks it into <paramref name="dir"/>; returns steamcmd.exe.</summary>
    public static async Task<string> DownloadSteamCmdAsync(string dir, CancellationToken ct = default)
    {
        Directory.CreateDirectory(dir);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PzServerConfig");
        var bytes = await http.GetByteArrayAsync(SteamCmdZipUrl, ct);
        using var zip = new ZipArchive(new MemoryStream(bytes));
        var full = Path.GetFullPath(dir);
        foreach (var e in zip.Entries)
        {
            var to = Path.GetFullPath(Path.Combine(full, e.FullName));
            if (!to.StartsWith(full.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) continue;
            if (e.FullName.EndsWith('/')) { Directory.CreateDirectory(to); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            e.ExtractToFile(to, overwrite: true);
        }
        var exe = Path.Combine(full, "steamcmd.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("steamcmd.exe is not in the downloaded archive");
        return exe;
    }

    /// <summary>Workshop items a server uses: WorkshopItems= of its .ini, valid ids only.</summary>
    public static List<string> WorkshopIds(ServerConfig cfg) =>
        ServerMods.ParseList(cfg.Ini.Get("WorkshopItems"), false).Where(IsWorkshopId).ToList();

    public static bool IsWorkshopId(string s) => s.Length is > 0 and <= 20 && s.All(char.IsAsciiDigit);

    /// <summary>Where the server keeps Workshop downloads; steamcmd with force_install_dir puts them in the same place.</summary>
    public static string WorkshopContentDir(string installDir) =>
        Path.Combine(installDir, "steamapps", "workshop", "content", GameAppId);

    /// <summary>steamcmd arguments: anonymous login, one workshop_download_item per id, into the server's folder.</summary>
    public static IReadOnlyList<string> SteamCmdArgs(string installDir, IEnumerable<string> ids, bool validate)
    {
        var a = new List<string> { "+force_install_dir", installDir, "+login", "anonymous" };
        foreach (var id in ids.Where(IsWorkshopId).Distinct())
        {
            a.Add("+workshop_download_item");
            a.Add(GameAppId);
            a.Add(id);
            if (validate) a.Add("validate");
        }
        a.Add("+quit");
        return a;
    }

    private static readonly Regex Ok = new(@"Success\. Downloaded item (\d+)", RegexOptions.IgnoreCase);
    private static readonly Regex Fail = new(@"ERROR! Download item (\d+) failed \(([^)]*)\)", RegexOptions.IgnoreCase);

    /// <summary>Reads steamcmd's own lines: which items it downloaded and which failed.</summary>
    public static void ParseLine(string line, IDictionary<string, WorkshopItemResult> results)
    {
        if (Ok.Match(line) is { Success: true } m) results[m.Groups[1].Value] = new WorkshopItemResult(m.Groups[1].Value, true, null);
        else if (Fail.Match(line) is { Success: true } f) results[f.Groups[1].Value] = new WorkshopItemResult(f.Groups[1].Value, false, f.Groups[2].Value);
    }

    /// <summary>
    /// Downloads or updates the server's Workshop items with steamcmd (an item already current is only checked).
    /// With <paramref name="syncToProfile"/> (a server started without Steam), the mods inside the items are also copied
    /// into the profile's mods folder, so that server finds them.
    /// </summary>
    public static async Task<WorkshopUpdateResult> UpdateWorkshopAsync(string steamCmd, string installDir, IReadOnlyList<string> ids,
        bool validate, string? syncToProfile, Action<string>? log, CancellationToken ct = default)
    {
        if (ids.Count == 0) return new WorkshopUpdateResult(true, null, [], [], 0);
        var psi = new ProcessStartInfo(steamCmd)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(steamCmd)!,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var a in SteamCmdArgs(installDir, ids, validate)) psi.ArgumentList.Add(a);
        var results = new Dictionary<string, WorkshopItemResult>();
        using var p = new Process { StartInfo = psi };
        void OnLine(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return;
            lock (results) ParseLine(s, results);
            log?.Invoke(s.TrimEnd());
        }
        p.OutputDataReceived += (_, e) => OnLine(e.Data);
        p.ErrorDataReceived += (_, e) => OnLine(e.Data);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } throw; }

        var items = ids.Distinct().Select(id => results.TryGetValue(id, out var r) ? r
            : Directory.Exists(Path.Combine(WorkshopContentDir(installDir), id)) ? new WorkshopItemResult(id, true, "present")
            : new WorkshopItemResult(id, false, "not downloaded")).ToList();
        var synced = syncToProfile is null ? [] : SyncToProfile(installDir, ids, syncToProfile);
        var ok = items.All(i => i.Ok);
        return new WorkshopUpdateResult(ok, ok ? null : "workshop.failed", items, synced, p.ExitCode);
    }


    /// <summary>
    /// Copies the mods of downloaded Workshop items into &lt;profile&gt;\mods. A folder the app copied before (it has a
    /// marker file) is replaced when the item changed; a folder of the user's own is never touched.
    /// </summary>
    public static List<string> SyncToProfile(string installDir, IEnumerable<string> ids, string profile)
    {
        var done = new List<string>();
        var modsDir = Path.Combine(profile, "mods");
        foreach (var id in ids.Where(IsWorkshopId).Distinct())
        {
            var src = Path.Combine(WorkshopContentDir(installDir), id, "mods");
            if (!Directory.Exists(src)) continue;
            foreach (var mod in Directory.EnumerateDirectories(src))
            {
                var to = Path.Combine(modsDir, Path.GetFileName(mod));
                var stamp = id + " " + NewestWrite(mod).ToString("O");
                if (Directory.Exists(to))
                {
                    var marker = Path.Combine(to, ModLocator.WorkshopMarker);
                    if (!File.Exists(marker)) continue; // the user's own folder
                    if (File.ReadAllText(marker).Trim() == stamp) continue;
                    Directory.Delete(to, true);
                }
                CopyDir(mod, to);
                File.WriteAllText(Path.Combine(to, ModLocator.WorkshopMarker), stamp);
                done.Add(to);
            }
        }
        return done;
    }

    private static DateTime NewestWrite(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(Directory.GetLastWriteTimeUtc(dir)).Max();

    private static void CopyDir(string from, string to)
    {
        var tmp = to + ".pzcfg-tmp";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(tmp);
        foreach (var d in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(tmp, Path.GetRelativePath(from, d)));
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(f, Path.Combine(tmp, Path.GetRelativePath(from, f)));
        Directory.Move(tmp, to);
    }

    /// <summary>A sensible heap: half the RAM, between 2 and 8 GB (StartServer64.bat asks for 16 GB, too much for many PCs).</summary>
    public static int DefaultMemoryGb()
    {
        var total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024);
        return (int)Math.Clamp(Math.Floor(total / 2), 2, 8);
    }

    /// <summary>java.exe arguments as in StartServer64.bat, with the profile folder, server name and heap size.</summary>
    public static IReadOnlyList<string> JavaArgs(string profile, string server, bool steam, int memoryGb) =>
    [
        "-Djava.awt.headless=true", "-Dzomboid.steam=" + (steam ? "1" : "0"), "-Dzomboid.znetlog=1",
        "-XX:+UseZGC", "-XX:-CreateCoredumpOnCrash", "-XX:-OmitStackTraceInFastThrow",
        $"-Xms{memoryGb}g", $"-Xmx{memoryGb}g",
        "-Djava.library.path=natives/", "-cp", "java/;java/projectzomboid.jar",
        "zombie.network.GameServer", "-statistic", "0",
        "-cachedir=" + profile, "-servername", server,
    ];

    /// <summary>A command line for cmd.exe: arguments quoted when they need it.</summary>
    public static string Quote(string a) => a.Length > 0 && a.IndexOfAny([' ', '\t', '"', '&', '(', ')', '^', ';', ',']) < 0 ? a : "\"" + a.Replace("\"", "\\\"") + "\"";

    /// <summary>
    /// A .bat that updates the Workshop mods with steamcmd (reading WorkshopItems= at run time through the app) and starts the server.
    /// </summary>
    public static string StartScript(string appExe, string profile, string server, LaunchOptions o)
    {
        profile = RealPath(profile);
        o = o with { InstallDir = RealPath(o.InstallDir) };
        var nl = "\r\n";
        var java = Path.Combine(o.InstallDir, "jre64", "bin", "java.exe");
        var sb = new System.Text.StringBuilder();
        sb.Append("@echo off").Append(nl).Append("chcp 65001 >nul").Append(nl);
        sb.Append("rem PZ Server Studio: start of the dedicated server \"").Append(server).Append('"').Append(nl);
        var flag = ServerRestart.FlagPath(profile, server);
        if (o.Restart is not null)
        {
            sb.Append("rem Restarts at ").Append(string.Join(", ", o.Restart.Times)).Append(": the helper quits the server and leaves ")
              .Append(Path.GetFileName(flag)).Append("; then this script starts it again.").Append(nl);
            sb.Append(":loop").Append(nl);
        }
        // The server itself is updated only where steamcmd installed it: Steam keeps a Steam library's copy current.
        var updateServer = o.UpdateServer && !ServerInstall.Manifest(o.InstallDir, ServerAppId).SteamLibrary;
        if (o.UpdateMods || updateServer)
        {
            sb.Append(updateServer ? "echo Updating the server and its Workshop mods..." : "echo Updating Workshop mods...").Append(nl);
            sb.Append(Quote(appExe)).Append(o.UpdateMods ? " --update-mods" : "").Append(updateServer ? " --update-server" : "")
              .Append(" --profile ").Append(Quote(profile))
              .Append(" --server ").Append(Quote(server)).Append(" --install ").Append(Quote(o.InstallDir));
            if (o.SteamCmd is not null) sb.Append(" --steamcmd ").Append(Quote(o.SteamCmd));
            if (!o.Steam) sb.Append(" --nosteam");
            sb.Append(nl);
            sb.Append("if errorlevel 1 echo Something was not updated; see the log above or in the app.").Append(nl);
        }
        if (o.Restart is not null)
        {
            sb.Append("if exist ").Append(Quote(flag)).Append(" del ").Append(Quote(flag)).Append(nl);
            sb.Append("start \"\" /b ").Append(Quote(appExe)).Append(" --restarter --profile ").Append(Quote(profile))
              .Append(" --server ").Append(Quote(server)).Append(" --at ").Append(string.Join(',', o.Restart.Times))
              .Append(" --warn ").Append(o.Restart.Warn.Count == 0 ? "0" : string.Join(',', o.Restart.Warn));
            if (o.Lang is not null) sb.Append(" --lang ").Append(o.Lang);
            sb.Append(nl);
        }
        sb.Append("cd /d ").Append(Quote(o.InstallDir)).Append(nl);
        sb.Append(Quote(java)).Append(' ').Append(string.Join(' ', JavaArgs(profile, server, o.Steam, o.MemoryGb).Select(Quote))).Append(nl);
        if (o.Restart is not null)
        {
            sb.Append("if exist ").Append(Quote(flag)).Append(" (").Append(nl);
            sb.Append("  del ").Append(Quote(flag)).Append(nl);
            sb.Append("  echo [PZ Server Studio] Scheduled restart: starting the server again in 10 s...").Append(nl);
            sb.Append("  timeout /t 10 /nobreak >nul").Append(nl);
            sb.Append("  goto loop").Append(nl);
            sb.Append(')').Append(nl);
        }
        sb.Append("pause").Append(nl);
        return sb.ToString();
    }

    /// <summary>Starts the server in its own console window, where its log shows and commands (quit, save) can be typed.</summary>
    public static Process Start(string profile, string server, LaunchOptions o)
    {
        if (!IsInstall(o.InstallDir)) throw new DirectoryNotFoundException("No dedicated server in " + o.InstallDir);
        var java = Path.Combine(o.InstallDir, "jre64", "bin", "java.exe");
        var psi = new ProcessStartInfo(java)
        {
            UseShellExecute = false,
            CreateNoWindow = false,
            WorkingDirectory = o.InstallDir,
        };
        foreach (var a in JavaArgs(profile, server, o.Steam, o.MemoryGb)) psi.ArgumentList.Add(a);
        return Process.Start(psi) ?? throw new InvalidOperationException("java.exe did not start");
    }
}
