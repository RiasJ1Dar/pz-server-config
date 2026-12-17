using System.IO;
using System.Text.Json.Nodes;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>The world editor the window embeds at /worlded/ (the "World" page).</summary>
internal static class EmbeddedEditor
{
    /// <summary>
    /// The editor's work folder (its projects and the mods it builds): the same for every version, so the one of a
    /// separately installed editor when there is one, otherwise %USERPROFILE%\PZWorldEditor.
    /// </summary>
    public static string WorkDir(Settings settings) =>
        settings.WorldEditorWork is { Length: > 0 } chosen && Directory.Exists(chosen) ? chosen
        : WorldEditorApp.Find(settings.WorldEditorDir, Path.GetDirectoryName(Program.ExePath)) is { } found ? WorldEditorApp.WorkDir(found)
        : WorldEditorApp.DefaultWork;

    /// <summary>
    /// Development: PZCFG_WORLDED_SOURCE=&lt;world editor source folder&gt; runs worldeditor.py with its .venv.
    /// Null when there is no editor to embed.
    /// </summary>
    public static (WorldEditorHost? Host, string? Work) Create(Settings settings)
    {
        var given = Environment.GetEnvironmentVariable("PZCFG_WORLDED_WORK") is { Length: > 0 } w ? w : null;
        if (Environment.GetEnvironmentVariable("PZCFG_WORLDED_SOURCE") is { Length: > 0 } src
            && File.Exists(Path.Combine(src, "worldeditor.py")))
        {
            var py = Path.Combine(src, ".venv", "Scripts", "python.exe");
            var work = given ?? (settings.WorldEditorWork is { Length: > 0 } c && Directory.Exists(c) ? c : WorldEditorApp.WorkDir(src));
            return (new WorldEditorHost(File.Exists(py) ? py : "python.exe", ["-I", "-X", "utf8", Path.Combine(src, "worldeditor.py")], work), work);
        }
        if (Bundled() is { } exe)
        {
            var work = given ?? WorkDir(settings);
            return (new WorldEditorHost(exe, null, work), work);
        }
        return (null, null);
    }

    /// <summary>
    /// The editor exe inside this app, unpacked to %LOCALAPPDATA%\PzServerConfig\WorldEditor\&lt;version&gt;
    /// (checked by the SHA-256 written at build time); older versions there are removed. Null when the app has none.
    /// </summary>
    private static string? Bundled()
    {
        var asm = typeof(EmbeddedEditor).Assembly;
        using var pin = asm.GetManifestResourceStream("worlded/PzWorldEditor.json");
        if (pin is null) return null;
        var j = JsonNode.Parse(pin)!;
        var version = j["version"]!.GetValue<string>();
        try
        {
            var exe = WorldEditorBundle.Unpack(() => asm.GetManifestResourceStream("worlded/" + WorldEditorBundle.ExeName)!,
                version, j["sha256"]!.GetValue<string>());
            foreach (var old in WorldEditorBundle.Stale(version))
            {
                try { Directory.Delete(old, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }  // still running: next time
            }
            return exe;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }
}
