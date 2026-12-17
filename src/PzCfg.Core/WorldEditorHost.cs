// Reference code for hosting the world editor inside another program (the PZ server configurator).
// Contract: docs/INTEGRATION.md (API 1). No WPF or WebView2 here: this file fits PzCfg.Core.
// Licence: the same as the world editor (MIT). Copy it into the host project and adjust the namespace.

using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PzCfg.Core;

/// <summary>
/// The editor's exe carried inside the host (an embedded resource) and unpacked on first use:
/// &lt;root&gt;\&lt;version&gt;\PzWorldEditor.exe. A copy that is already there with the right SHA-256 is reused,
/// so the exe is written once per version; a damaged or foreign file is replaced.
/// </summary>
public static class WorldEditorBundle
{
    public const string ExeName = "PzWorldEditor.exe";

    /// <summary>Default place: %LOCALAPPDATA%\PzServerConfig\WorldEditor (versions side by side).</summary>
    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PzServerConfig", "WorldEditor");

    /// <param name="open">Opens the embedded exe (e.g. Assembly.GetManifestResourceStream("worlded/PzWorldEditor.exe")).</param>
    /// <param name="version">The editor's version, known at build time (e.g. "0.5.0").</param>
    /// <param name="sha256">Lower-case hex SHA-256 of the exe, known at build time.</param>
    public static string Unpack(Func<Stream> open, string version, string sha256, string? root = null)
    {
        if (version.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || version.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("bad version", nameof(version));
        var dir = Path.Combine(root ?? DefaultRoot, version);
        var exe = Path.Combine(dir, ExeName);
        if (File.Exists(exe) && Hash(exe) == sha256) return exe;
        Directory.CreateDirectory(dir);
        var tmp = exe + "." + Environment.ProcessId + ".tmp";
        try
        {
            using (var src = open())
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                src.CopyTo(dst);
            if (Hash(tmp) != sha256) throw new InvalidDataException("world editor: the embedded exe does not match its SHA-256");
            try { File.Move(tmp, exe, overwrite: true); }
            catch (IOException) when (File.Exists(exe) && Hash(exe) == sha256) { /* another copy of the host won the race */ }
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
        return exe;
    }

    /// <summary>Older unpacked versions, to delete when nothing runs them (keeps <paramref name="keep"/>).</summary>
    public static IEnumerable<string> Stale(string keep, string? root = null)
    {
        var r = root ?? DefaultRoot;
        if (!Directory.Exists(r)) yield break;
        foreach (var d in Directory.EnumerateDirectories(r))
            if (!Path.GetFileName(d).Equals(keep, StringComparison.OrdinalIgnoreCase)) yield return d;
    }

    public static string Hash(string file)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }
}

/// <summary>What the editor printed in its PZWE_READY line.</summary>
public sealed record WorldEditorReady(int Port, int Pid, int Api, string Version, string Work, string ModsDir);

/// <summary>
/// One running editor for this host: started with --embedded on a free port, guarded by a random token,
/// ended with the host (--parent-pid) or by <see cref="DisposeAsync"/>. Thread-safe; start it lazily.
/// </summary>
public sealed class WorldEditorHost : IAsyncDisposable
{
    public const int Api = 1;
    public const string TokenHeader = "X-PZWE-Token";
    public const string LangHeader = "X-PZWE-Lang";

    private readonly string _file;
    private readonly string[] _args;
    private readonly string? _work;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        { Timeout = Timeout.InfiniteTimeSpan };  // builds and previews can take minutes; callers pass their own token
    private Process? _proc;
    private string _token = "";

    /// <param name="file">PzWorldEditor.exe, or python.exe when running from source.</param>
    /// <param name="args">Arguments before the host's own, e.g. ["-I", "-X", "utf8", @"...\worldeditor.py"] for source.</param>
    /// <param name="work">The editor's work folder (PZ Mapping Tools, caches, projects, mods). Keep it the same across
    /// versions, e.g. %USERPROFILE%\PZWorldEditor or a standalone install's folder; null = the editor decides.</param>
    public WorldEditorHost(string file, IEnumerable<string>? args = null, string? work = null)
    {
        _file = file;
        _args = args?.ToArray() ?? [];
        _work = work;
    }

    public WorldEditorReady? Ready { get; private set; }
    public bool Running => _proc is { HasExited: false } && Ready is not null;
    public Uri BaseUri => new($"http://127.0.0.1:{Ready?.Port ?? throw new InvalidOperationException("world editor: not started")}/");

    /// <summary>Lines the editor wrote to stderr (the last 200), for an error report.</summary>
    public IReadOnlyList<string> Log { get { lock (_log) return _log.ToArray(); } }
    private readonly Queue<string> _log = new();

    /// <summary>Starts the editor unless it runs already; returns when it answers.</summary>
    public async Task<WorldEditorReady> EnsureStartedAsync(CancellationToken ct = default)
    {
        if (Running) return Ready!;
        await _gate.WaitAsync(ct);
        try
        {
            if (Running) return Ready!;
            await StopCoreAsync();
            return await StartCoreAsync(ct);
        }
        finally { _gate.Release(); }
    }

    private async Task<WorldEditorReady> StartCoreAsync(CancellationToken ct)
    {
        _token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var psi = new ProcessStartInfo(_file)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = false,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(_file))!,
        };
        foreach (var a in _args) psi.ArgumentList.Add(a);
        foreach (var a in new[] { "--embedded", "--parent-pid", Environment.ProcessId.ToString() }) psi.ArgumentList.Add(a);
        psi.Environment["PZWE_TOKEN"] = _token;          // the editor removes it from its environment at once
        psi.Environment["PZWE_NO_UPDATE_CHECK"] = "1";   // the host updates the editor, not the editor itself
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        if (_work is not null) psi.Environment["PZWE_ZOMBOID_ROOT"] = _work;

        var proc = Process.Start(psi) ?? throw new InvalidOperationException("world editor: did not start");
        _proc = proc;
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (_log) { _log.Enqueue(e.Data); while (_log.Count > 200) _log.Dequeue(); }
        };
        proc.BeginErrorReadLine();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            while (true)
            {
                var line = await proc.StandardOutput.ReadLineAsync(timeout.Token)
                           ?? throw new InvalidOperationException("world editor: exited before it was ready (code "
                                                                  + (proc.WaitForExit(2000) ? proc.ExitCode : -1) + ")");
                if (!line.StartsWith("PZWE_READY ", StringComparison.Ordinal)) continue;
                var j = JsonNode.Parse(line["PZWE_READY ".Length..])!.AsObject();
                var ready = new WorldEditorReady(
                    j["port"]!.GetValue<int>(), j["pid"]!.GetValue<int>(), j["api"]!.GetValue<int>(),
                    j["version"]!.GetValue<string>(), j["work"]?.GetValue<string>() ?? "", j["mods_dir"]?.GetValue<string>() ?? "");
                if (ready.Api != Api) throw new InvalidOperationException($"world editor: API {ready.Api}, this host knows {Api}");
                Ready = ready;
                _ = DrainAsync(proc);  // keep reading stdout so the pipe never fills up
                return ready;
            }
        }
        catch
        {
            Kill(proc);
            _proc = null;
            throw;
        }
    }

    private static async Task DrainAsync(Process p)
    {
        try { while (await p.StandardOutput.ReadLineAsync() is not null) { } }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>A request to the editor with the token (and the page's language). The path is relative to the editor's root,
    /// e.g. "api/info" or "tile/2/3/4.png?v=1".</summary>
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string pathAndQuery, HttpContent? body = null,
        string? lang = null, CancellationToken ct = default)
    {
        await EnsureStartedAsync(ct);
        var req = new HttpRequestMessage(method, new Uri(BaseUri, pathAndQuery.TrimStart('/'))) { Content = body };
        req.Headers.TryAddWithoutValidation(TokenHeader, _token);
        if (lang is not null) req.Headers.TryAddWithoutValidation(LangHeader, lang);
        return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    /// <summary>GET/POST api/&lt;name&gt; and parse the JSON answer (an "error" field becomes an exception).</summary>
    public async Task<JsonNode?> ApiAsync(string name, JsonNode? body = null, string? lang = null, CancellationToken ct = default)
    {
        using var content = body is null ? null : new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var r = await SendAsync(body is null ? HttpMethod.Get : HttpMethod.Post, "api/" + name, content, lang, ct);
        var text = await r.Content.ReadAsStringAsync(ct);
        JsonNode? json;
        try { json = JsonNode.Parse(text); }
        catch (JsonException) { json = null; }  // 403/404 answer in plain text
        if (!r.IsSuccessStatusCode || json is null || json["error"] is not null)
            throw new InvalidOperationException((json?["error"] as JsonValue)?.ToString()
                                                ?? $"world editor: HTTP {(int)r.StatusCode} {text.Trim()}".TrimEnd());
        return json;
    }

    /// <summary>The mod folder the editor named in an «install» message, if it really is one of its mods.</summary>
    public string? ModFolder(string? modId, string? dir)
    {
        if (Ready is null || string.IsNullOrEmpty(Ready.ModsDir) || string.IsNullOrEmpty(modId)) return null;
        if (modId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || modId is "." or "..") return null;
        var root = Path.GetFullPath(Ready.ModsDir).TrimEnd('\\') + "\\";
        var expect = Path.GetFullPath(Path.Combine(root, modId));
        if (dir is not null && !Path.GetFullPath(dir).Equals(expect, StringComparison.OrdinalIgnoreCase)) return null;
        return expect.StartsWith(root, StringComparison.OrdinalIgnoreCase) && Directory.Exists(expect) ? expect : null;
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try { await StopCoreAsync(); }
        finally { _gate.Release(); }
        _http.Dispose();
    }

    private async Task StopCoreAsync()
    {
        var p = _proc;
        _proc = null;
        if (p is null) return;
        try
        {
            if (!p.HasExited && Ready is not null)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var req = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseUri, "api/shutdown"))
                    { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
                req.Headers.TryAddWithoutValidation(TokenHeader, _token);
                try { (await _http.SendAsync(req, cts.Token)).Dispose(); } catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await p.WaitForExitAsync(wait.Token); } catch (OperationCanceledException) { }
            }
        }
        finally
        {
            Kill(p);
            p.Dispose();
            Ready = null;
        }
    }

    private static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: false); }  // not the tree: a game the user started from the editor keeps running
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
