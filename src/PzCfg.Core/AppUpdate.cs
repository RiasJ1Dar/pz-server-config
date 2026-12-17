using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>What GitHub says about the latest release.</summary>
public sealed record UpdateInfo(
    string Current, string? Latest, bool Newer, string? Url, string? Notes,
    string? AssetName, string? AssetUrl, long AssetSize, string? SumsUrl, string? Error = null);

/// <summary>
/// The app's own update: the latest GitHub release, its exe of the same kind (framework-dependent or self-contained),
/// checked against the release's SHA256SUMS.txt, swapped in place of the running exe (Windows lets a running exe be renamed).
/// </summary>
public static partial class AppUpdate
{
    public const string Repo = "RiasJ1Dar/pz-server-studio";
    public const string SumsName = "SHA256SUMS.txt";
    public static string LatestApi => $"https://api.github.com/repos/{Repo}/releases/latest";

    /// <summary>The release asset of this kind of build.</summary>
    public static string AssetFor(bool selfContained) => selfContained ? "PzServerConfig-selfcontained.exe" : "PzServerConfig.exe";

    /// <summary>Numeric compare of "0.8.0", "v0.10.1"...; missing parts count as 0.</summary>
    public static int Compare(string a, string b)
    {
        var x = Parts(a); var y = Parts(b);
        for (var i = 0; i < 3; i++)
        {
            var c = x[i].CompareTo(y[i]);
            if (c != 0) return c;
        }
        return 0;
    }

    private static int[] Parts(string v)
    {
        var p = new int[3];
        var m = Digits().Matches(v);
        for (var i = 0; i < 3 && i < m.Count; i++) p[i] = int.TryParse(m[i].Value, out var n) ? n : 0;
        return p;
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    /// <summary>Reads the JSON of /releases/latest.</summary>
    public static UpdateInfo Parse(string json, string current, string assetName)
    {
        var j = JsonNode.Parse(json)!.AsObject();
        var latest = j["tag_name"]?.GetValue<string>()?.TrimStart('v', 'V');
        string? assetUrl = null, sumsUrl = null;
        long size = 0;
        if (j["assets"] is JsonArray assets)
        {
            foreach (var a in assets)
            {
                var name = a?["name"]?.GetValue<string>();
                var url = a?["browser_download_url"]?.GetValue<string>();
                if (name is null || url is null) continue;
                if (name.Equals(assetName, StringComparison.OrdinalIgnoreCase)) { assetUrl = url; size = a!["size"]?.GetValue<long>() ?? 0; }
                else if (name.Equals(SumsName, StringComparison.OrdinalIgnoreCase)) sumsUrl = url;
            }
        }
        var newer = !string.IsNullOrEmpty(latest) && Compare(latest, current) > 0;
        return new UpdateInfo(current, latest, newer, j["html_url"]?.GetValue<string>(), j["body"]?.GetValue<string>(),
            assetName, assetUrl, size, sumsUrl);
    }

    public static HttpClient NewClient(string current, HttpMessageHandler? handler = null)
    {
        var http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromMinutes(10);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PzServerConfig/" + current);  // no user data: GitHub only wants a name
        return http;
    }

    /// <summary>Asks GitHub; offline or rate-limited gives an <see cref="UpdateInfo"/> with <c>Error</c>, never throws.</summary>
    public static async Task<UpdateInfo> CheckAsync(HttpClient http, string current, string assetName, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestApi);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var r = await http.SendAsync(req, timeout.Token);
            if (!r.IsSuccessStatusCode)
                return new UpdateInfo(current, null, false, null, null, assetName, null, 0, null, $"HTTP {(int)r.StatusCode}");
            return Parse(await r.Content.ReadAsStringAsync(timeout.Token), current, assetName);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        {
            return new UpdateInfo(current, null, false, null, null, assetName, null, 0, null, ex.GetType().Name);
        }
    }

    /// <summary>The hash for <paramref name="name"/> in a SHA256SUMS.txt ("&lt;hex&gt;  &lt;name&gt;" lines).</summary>
    public static string? HashIn(string sums, string name)
    {
        foreach (var line in sums.Split('\n'))
        {
            var parts = line.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*').Equals(name, StringComparison.OrdinalIgnoreCase)
                && parts[0].Length == 64)
                return parts[0].ToLowerInvariant();
        }
        return null;
    }

    /// <summary>
    /// Downloads the new exe next to <paramref name="exe"/> as "&lt;exe&gt;.new" and checks its SHA-256 against the release's list.
    /// Throws <see cref="UpdateException"/> (code update.*) and leaves nothing behind when anything is wrong.
    /// </summary>
    public static async Task<string> DownloadAsync(HttpClient http, UpdateInfo info, string exe, IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (info.AssetUrl is null) throw new UpdateException("update.noAsset", info.AssetName ?? "");
        if (info.SumsUrl is null) throw new UpdateException("update.noSums");
        var expected = HashIn(await http.GetStringAsync(info.SumsUrl, ct), info.AssetName!)
                       ?? throw new UpdateException("update.noSums");
        var target = exe + ".new";
        try
        {
            await using (var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using var r = await http.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                r.EnsureSuccessStatusCode();
                var total = r.Content.Headers.ContentLength ?? info.AssetSize;
                await using var src = await r.Content.ReadAsStreamAsync(ct);
                var buf = new byte[1 << 16];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await file.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if (total > 0) progress?.Report((double)done / total);
                }
            }
            string actual;
            await using (var check = File.OpenRead(target)) actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, ct));
            if (actual != expected) throw new UpdateException("update.badHash", info.AssetName!);
            return target;
        }
        catch (UnauthorizedAccessException)
        {
            TryDelete(target);
            throw new UpdateException("update.noAccess", Path.GetDirectoryName(exe) ?? exe);
        }
        catch
        {
            TryDelete(target);
            throw;
        }
    }

    /// <summary>
    /// Puts <paramref name="newFile"/> in place of <paramref name="exe"/>: the running exe becomes "&lt;exe&gt;.old"
    /// (removed on a later start by <see cref="CleanOld"/>). On failure the old exe is put back.
    /// </summary>
    public static void Swap(string exe, string newFile)
    {
        var old = exe + ".old";
        TryDelete(old);
        if (File.Exists(old)) old = exe + "." + Environment.ProcessId + ".old";  // an older one still runs (an MCP client)
        File.Move(exe, old);
        try { File.Move(newFile, exe); }
        catch
        {
            File.Move(old, exe);
            throw;
        }
    }

    /// <summary>Removes "&lt;exe&gt;.old" files left by an update; those still running stay until next time.</summary>
    public static void CleanOld(string exe)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(exe));
        if (dir is null || !Directory.Exists(dir)) return;
        foreach (var f in Directory.EnumerateFiles(dir, Path.GetFileName(exe) + ".*old")) TryDelete(f);
        TryDelete(exe + ".new");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>An update error with a text code (update.*) for the app's translations.</summary>
public sealed class UpdateException(string code, params string[] args) : Exception(code)
{
    public string Code { get; } = code;
    public string[] Args { get; } = args;
}
