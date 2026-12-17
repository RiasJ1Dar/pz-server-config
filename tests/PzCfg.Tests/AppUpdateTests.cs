using System.Net;
using System.Security.Cryptography;
using System.Text;
using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>The app's own update: the release JSON, versions, the checked download and the swap (with a fake GitHub).</summary>
public class AppUpdateTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pzcfg-update-" + Guid.NewGuid().ToString("N"));

    public AppUpdateTests() => Directory.CreateDirectory(root);
    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    private const string Release = """
        {"tag_name":"v0.9.0","html_url":"https://github.com/RiasJ1Dar/pz-server-config/releases/tag/v0.9.0","body":"notes",
         "assets":[{"name":"PzServerConfig-selfcontained.exe","size":10,"browser_download_url":"https://x/sc.exe"},
                   {"name":"PzServerConfig.exe","size":5,"browser_download_url":"https://x/fx.exe"},
                   {"name":"SHA256SUMS.txt","size":1,"browser_download_url":"https://x/sums"}]}
        """;

    private sealed class FakeGitHub(Dictionary<string, byte[]> files) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Asked.Add(req.RequestUri!.ToString());
            return Task.FromResult(files.TryGetValue(req.RequestUri!.ToString(), out var b)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(b) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [Fact]
    public void VersionsAndTheReleaseJson()
    {
        Assert.True(AppUpdate.Compare("0.10.0", "0.9.9") > 0);
        Assert.True(AppUpdate.Compare("v0.8.0", "0.8.0") == 0);
        Assert.True(AppUpdate.Compare("0.8", "0.8.1") < 0);
        var u = AppUpdate.Parse(Release, "0.8.0", AppUpdate.AssetFor(false));
        Assert.True(u.Newer);
        Assert.Equal("0.9.0", u.Latest);
        Assert.Equal("https://x/fx.exe", u.AssetUrl);
        Assert.Equal(5, u.AssetSize);
        Assert.Equal("https://x/sums", u.SumsUrl);
        Assert.Equal("https://x/sc.exe", AppUpdate.Parse(Release, "0.8.0", AppUpdate.AssetFor(true)).AssetUrl);
        Assert.False(AppUpdate.Parse(Release, "0.9.0", "PzServerConfig.exe").Newer);
        Assert.False(AppUpdate.Parse(Release, "1.0.0", "PzServerConfig.exe").Newer);
    }

    [Fact]
    public async Task OfflineIsNoNews()
    {
        using var http = new HttpClient(new FakeGitHub([]));
        var u = await AppUpdate.CheckAsync(http, "0.8.0", "PzServerConfig.exe");
        Assert.False(u.Newer);
        Assert.Equal("HTTP 404", u.Error);
    }

    [Fact]
    public async Task DownloadsChecksAndSwaps()
    {
        var exe = Path.Combine(root, "PzServerConfig.exe");
        File.WriteAllText(exe, "old");
        var fresh = Encoding.UTF8.GetBytes("new exe");
        var sums = $"{Convert.ToHexStringLower(SHA256.HashData([1]))}  PzServerConfig-selfcontained.exe\n{Convert.ToHexStringLower(SHA256.HashData(fresh))}  PzServerConfig.exe\n";
        var gh = new FakeGitHub(new() { ["https://x/fx.exe"] = fresh, ["https://x/sums"] = Encoding.ASCII.GetBytes(sums) });
        using var http = new HttpClient(gh);
        var u = AppUpdate.Parse(Release, "0.8.0", "PzServerConfig.exe");
        var got = await AppUpdate.DownloadAsync(http, u, exe);
        Assert.Equal(exe + ".new", got);
        AppUpdate.Swap(exe, got);
        Assert.Equal("new exe", File.ReadAllText(exe));
        Assert.Equal("old", File.ReadAllText(exe + ".old"));
        Assert.False(File.Exists(exe + ".new"));
        AppUpdate.CleanOld(exe);
        Assert.False(File.Exists(exe + ".old"));
        Assert.True(File.Exists(exe));
    }

    [Fact]
    public async Task AWrongHashLeavesNothing()
    {
        var exe = Path.Combine(root, "PzServerConfig.exe");
        File.WriteAllText(exe, "old");
        var sums = new string('a', 64) + "  PzServerConfig.exe\n";
        using var http = new HttpClient(new FakeGitHub(new() { ["https://x/fx.exe"] = [9, 9], ["https://x/sums"] = Encoding.ASCII.GetBytes(sums) }));
        var u = AppUpdate.Parse(Release, "0.8.0", "PzServerConfig.exe");
        var ex = await Assert.ThrowsAsync<UpdateException>(() => AppUpdate.DownloadAsync(http, u, exe));
        Assert.Equal("update.badHash", ex.Code);
        Assert.False(File.Exists(exe + ".new"));
        Assert.Equal("old", File.ReadAllText(exe));

        // a release without its file in the sums list is refused too
        using var http2 = new HttpClient(new FakeGitHub(new() { ["https://x/sums"] = "x  other.exe\n"u8.ToArray() }));
        Assert.Equal("update.noSums", (await Assert.ThrowsAsync<UpdateException>(() => AppUpdate.DownloadAsync(http2, u, exe))).Code);
    }

    [Fact]
    public void SwapKeepsAnOldOneThatIsStillInUse()
    {
        var exe = Path.Combine(root, "PzServerConfig.exe");
        File.WriteAllText(exe, "v2");
        File.WriteAllText(exe + ".old", "v1");
        File.WriteAllText(exe + ".new", "v3");
        using (File.Open(exe + ".old", FileMode.Open, FileAccess.Read, FileShare.Read))  // like an MCP client still running v1
        {
            AppUpdate.Swap(exe, exe + ".new");
        }
        Assert.Equal("v3", File.ReadAllText(exe));
        Assert.Equal("v1", File.ReadAllText(exe + ".old"));
        Assert.Equal("v2", File.ReadAllText(exe + "." + Environment.ProcessId + ".old"));
        AppUpdate.CleanOld(exe);
        Assert.Equal(["PzServerConfig.exe"], Directory.GetFiles(root).Select(Path.GetFileName));
    }
}
