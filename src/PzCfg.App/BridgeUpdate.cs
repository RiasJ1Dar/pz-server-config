using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>The app's own update: a check against the latest GitHub release and, for a release exe, the swap.</summary>
public sealed partial class Bridge
{
    private UpdateInfo? _update;

    /// <summary>A release exe (one file) can replace itself; a development build (exe + dlls) only links to the release.</summary>
    public static bool SingleFile => string.IsNullOrEmpty(typeof(Bridge).Assembly.Location);
    private static bool SelfContained => string.IsNullOrEmpty(typeof(object).Assembly.Location);

    /// <summary>
    /// p.force: ask now. Otherwise asks at most once a day, and not at all when turned off
    /// (settings or PZCFG_NO_UPDATE_CHECK=1).
    /// </summary>
    private async Task<JsonObject> UpdateCheckAsync(JsonObject p)
    {
        var force = p["force"]?.GetValue<bool>() == true;
        var auto = _settings.UpdateCheck != false && Environment.GetEnvironmentVariable("PZCFG_NO_UPDATE_CHECK") != "1";
        if (!force && (!auto || _settings.UpdateCheckedAt is { } at && DateTime.UtcNow - at < TimeSpan.FromHours(20)))
            return new JsonObject { ["checked"] = false, ["auto"] = auto, ["current"] = Program.AppVersion };
        using var http = AppUpdate.NewClient(Program.AppVersion);
        var u = await AppUpdate.CheckAsync(http, Program.AppVersion, AppUpdate.AssetFor(SelfContained));
        if (u.Error is null)
        {
            _settings.UpdateCheckedAt = DateTime.UtcNow;
            _settings.Save();
        }
        _update = u;
        return new JsonObject
        {
            ["checked"] = true, ["auto"] = auto, ["current"] = u.Current, ["latest"] = u.Latest, ["newer"] = u.Newer,
            ["url"] = u.Url, ["error"] = u.Error is null ? null : Texts.Error(new ValueError("update.offline", u.Error)),
            ["canApply"] = u.Newer && SingleFile && u.AssetUrl is not null && u.SumsUrl is not null,
            ["size"] = u.AssetSize,
        };
    }

    private JsonObject UpdateAuto(JsonObject p)
    {
        _settings.UpdateCheck = p["on"]!.GetValue<bool>();
        _settings.Save();
        return new JsonObject { ["auto"] = _settings.UpdateCheck };
    }

    /// <summary>Downloads the new exe, checks its hash, puts it in place of this one, starts it and closes this window.</summary>
    private async Task<JsonObject> UpdateApplyAsync()
    {
        var u = _update is { Newer: true } ? _update : null;
        if (u is null || !SingleFile) throw new InvalidOperationException(Texts.Error(new ValueError("update.none")));
        var exe = Program.ExePath;
        try
        {
            using var http = AppUpdate.NewClient(Program.AppVersion);
            var last = -1;
            var progress = new Progress<double>(f =>
            {
                var pct = (int)(f * 100);
                if (pct == last) return;
                last = pct;
                Push?.Invoke(new JsonObject { ["event"] = "updateProgress", ["percent"] = pct }.ToJsonString());
            });
            var fresh = await AppUpdate.DownloadAsync(http, u, exe, progress);
            AppUpdate.Swap(exe, fresh);
        }
        catch (UpdateException ex)
        {
            throw new InvalidOperationException(Texts.Error(new ValueError(ex.Code, ex.Args)), ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException(Texts.Error(new ValueError("update.failed", ex.Message)), ex);
        }

        // the new exe, with this run's arguments; a UI test's script is not passed on
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Environment.CurrentDirectory };
        foreach (var a in Environment.GetCommandLineArgs().Skip(1)) psi.ArgumentList.Add(a);
        psi.Environment.Remove("PZCFG_UITEST");
        var started = Process.Start(psi);
        _ = Task.Run(async () =>
        {
            await Task.Delay(800);  // the reply reaches the page first
            _owner.Dispatcher.Invoke(() => { ForceClose = true; _owner.Close(); });
        });
        return new JsonObject { ["ok"] = true, ["version"] = u.Latest, ["pid"] = started?.Id };
    }
}
