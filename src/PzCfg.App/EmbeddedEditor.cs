using System.IO;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>Which world editor the window embeds at /worlded/.</summary>
internal static class EmbeddedEditor
{
    /// <summary>
    /// Development: PZCFG_WORLDED_SOURCE=&lt;world editor source folder&gt; runs worldeditor.py with its .venv.
    /// Null when there is no editor to embed.
    /// </summary>
    public static WorldEditorHost? Create()
    {
        if (Environment.GetEnvironmentVariable("PZCFG_WORLDED_SOURCE") is { Length: > 0 } src
            && File.Exists(Path.Combine(src, "worldeditor.py")))
        {
            var py = Path.Combine(src, ".venv", "Scripts", "python.exe");
            return new WorldEditorHost(File.Exists(py) ? py : "python.exe",
                ["-I", "-X", "utf8", Path.Combine(src, "worldeditor.py")],
                Environment.GetEnvironmentVariable("PZCFG_WORLDED_WORK") is { Length: > 0 } w ? w : null);
        }
        return null;
    }
}
