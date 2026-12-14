using PzCfg.Core;

namespace PzCfg.Tests;

/// <summary>
/// Optional checks on copies of real server files. Set PZCFG_SAMPLE_DIR to a profile folder
/// (one with Server\*.ini); the files are copied to a temporary folder first and never changed in place.
/// </summary>
public sealed class RealFilesTests
{
    private static string? SampleDir => Environment.GetEnvironmentVariable("PZCFG_SAMPLE_DIR");

    [Fact]
    public void EveryOptionOfRealFilesSurvivesARoundTrip()
    {
        if (SampleDir is null) Assert.Skip("PZCFG_SAMPLE_DIR is not set");
        var schema = Schema.LoadBundled();
        foreach (var name in ServerConfig.ListServers(SampleDir))
        {
            var tmp = Path.Combine(Path.GetTempPath(), "pzcfg-real-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(tmp, "Server"));
            foreach (var f in Directory.GetFiles(Path.Combine(SampleDir, "Server"), name + "*"))
                File.Copy(f, Path.Combine(tmp, "Server", Path.GetFileName(f)));
            try
            {
                var cfg = ServerConfig.Open(tmp, name);
                Assert.Null(cfg.SandboxError);
                var iniBefore = File.ReadAllBytes(cfg.IniPath);
                Assert.Equal(iniBefore, cfg.Ini.ToBytes());
                if (cfg.Sandbox is not null) Assert.Equal(File.ReadAllBytes(cfg.SandboxPath), cfg.Sandbox.ToBytes());

                // Write every option back with its own (or default) value, then change each one and read it back.
                var changes = new List<OptionChange>();
                foreach (var def in schema.All)
                {
                    if (def.Kind == OptionKind.Sandbox && cfg.Sandbox is null) continue;
                    var v = cfg.GetFileValue(def);
                    if (v is null || Values.Validate(def, v, out _) is not null) v = def.Default;
                    if (v is null) continue;
                    changes.Add(new OptionChange(def.Kind, def.Key, v));
                }
                var r = cfg.Apply(schema, changes);
                Assert.True(r.Ok, string.Join("; ", r.Errors.Select(e => e.Key + " " + e.Error.Code)));
                foreach (var c in changes)
                {
                    var def = schema.Find(c.Kind, c.Key)!;
                    Values.Validate(def, c.Value, out var norm);
                    Assert.Equal(norm, cfg.GetFileValue(def));
                }
            }
            finally
            {
                Directory.Delete(tmp, recursive: true);
            }
        }
    }
}
