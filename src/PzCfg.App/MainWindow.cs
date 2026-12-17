using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>The window: a WebView2 showing the embedded ui/ files, talking to <see cref="Bridge"/>.</summary>
public sealed class MainWindow : Window
{
    private const string Origin = "https://pzcfg.app/";
    private readonly WebView2 _web = new();
    private readonly Bridge _bridge;
    private WorldEditorProxy? _worlded;
    private WorldEditorHost? _worldedHost;  // the host _worlded serves; the bridge replaces it when the work folder changes

    public MainWindow(CliOptions options)
    {
        Title = "PZ Server Studio";
        Width = 1320;
        Height = 880;
        MinWidth = 900;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        using (var icon = typeof(MainWindow).Assembly.GetManifestResourceStream("ui/icon.png"))
        {
            if (icon is not null) Icon = BitmapFrame.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
        Content = _web;
        _bridge = new Bridge(options, this);
        Loaded += async (_, _) => await InitAsync();
        Closed += async (_, _) => { if (_bridge.EditorHost is not null) await _bridge.EditorHost.DisposeAsync(); };
        Closing += (_, e) =>
        {
            if (!_bridge.ForceClose && _bridge.DirtyCount > 0 &&
                MessageBox.Show(this, _bridge.Texts.App("unsaved"), Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                e.Cancel = true;
        };
    }

    private async Task InitAsync()
    {
        try
        {
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PzServerConfig", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, data);
            await _web.EnsureCoreWebView2Async(env);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(this,
                "Microsoft Edge WebView2 Runtime is missing.\nInstall it from https://developer.microsoft.com/microsoft-edge/webview2/ and start the program again.",
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
            return;
        }

        var core = _web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = Debugger.IsAttached || Environment.GetEnvironmentVariable("PZCFG_DEVTOOLS") == "1";
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            var path = new Uri(e.Request.Uri).AbsolutePath;
            if (WorldEditorProxy.Handles(path))
            {
                if (_bridge.EditorHost is null) e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                else
                {
                    if (_worldedHost != _bridge.EditorHost) { _worldedHost = _bridge.EditorHost; _worlded = new WorldEditorProxy(_worldedHost); }
                    _worlded!.Serve(core, e);
                }
            }
            else if (path.StartsWith("/map/", StringComparison.Ordinal)) ServeTile(core, e);
            else if (path.StartsWith("/lots/", StringComparison.Ordinal)) ServeLots(core, e);
            else if (path == "/iso.png") ServeIso(core, e);
            else Serve(core, e);
        };
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)
                Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
        };
        _bridge.Push = json => Dispatcher.InvokeAsync(() => core.PostWebMessageAsJson(json));
        core.WebMessageReceived += async (_, e) =>
        {
            var reply = await _bridge.HandleAsync(e.WebMessageAsJson);
            core.PostWebMessageAsJson(reply);
        };
        if (Environment.GetEnvironmentVariable("PZCFG_UITEST") is { Length: > 0 } test && File.Exists(test))
        {
            // The test script names its steps in document.title; the window shows it, so a screenshot tool can wait for it.
            core.DocumentTitleChanged += (_, _) => Title = "PZ Server Studio · " + core.DocumentTitle;
            core.NavigationCompleted += async (_, _) => await RunUiTestAsync(core, test);
        }
        _web.Source = new Uri(Origin + "index.html");
    }

    /// <summary>
    /// Development aid: PZCFG_UITEST=&lt;file.js&gt; runs that script in the page once it has loaded.
    /// The script sets window.__testResult; it is written to &lt;file.js&gt;.result.json and the window closes.
    /// </summary>
    private async Task RunUiTestAsync(CoreWebView2 core, string script)
    {
        await core.ExecuteScriptAsync(await File.ReadAllTextAsync(script));
        string result = "null";
        var seconds = int.TryParse(Environment.GetEnvironmentVariable("PZCFG_UITEST_SECONDS"), out var sec) && sec > 0 ? sec : 60;
        for (var i = 0; i < seconds * 2 && result == "null"; i++)
        {
            await Task.Delay(500);
            result = await core.ExecuteScriptAsync("window.__testResult === undefined ? null : JSON.stringify(window.__testResult)");
        }
        await File.WriteAllTextAsync(script + ".result.json", result);
        _bridge.ForceClose = true;
        Close();
    }

    /// <summary>/map/&lt;level&gt;/&lt;x&gt;/&lt;y&gt;.png → a tile of the world picture, read off the UI thread.</summary>
    private async void ServeTile(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        using var deferral = e.GetDeferral();
        var parts = new Uri(e.Request.Uri).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        byte[]? png = null;
        if (parts.Length == 4 && int.TryParse(parts[1], out var z) && int.TryParse(parts[2], out var x)
            && int.TryParse(Path.GetFileNameWithoutExtension(parts[3]), out var y) && z >= 0 && x >= 0 && y >= 0)
        {
            try { png = await Task.Run(() => _bridge.Tile(z, x, y)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { png = null; }
        }
        e.Response = png is null
            ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
            : core.Environment.CreateWebResourceResponse(new MemoryStream(png), 200, "OK", "Content-Type: image/png\nCache-Control: max-age=86400");
    }

    /// <summary>/lots/&lt;style&gt;/&lt;cx&gt;/&lt;cy&gt;.png → a cell of the detailed map, drawn off the UI thread.</summary>
    private async void ServeLots(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        using var deferral = e.GetDeferral();
        var parts = new Uri(e.Request.Uri).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        byte[]? png = null;
        if (parts.Length == 4 && int.TryParse(parts[2], out var cx) && int.TryParse(Path.GetFileNameWithoutExtension(parts[3]), out var cy))
        {
            try { png = await Task.Run(() => _bridge.LotTile(parts[1], cx, cy)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { png = null; }
        }
        Respond(core, e, png, "max-age=3600");
    }

    /// <summary>/iso.png?q=… → the isometric picture of an area.</summary>
    private async void ServeIso(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        using var deferral = e.GetDeferral();
        byte[]? png = null;
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(e.Request.Uri).Query)["q"];
        if (q is not null)
        {
            try { png = await Task.Run(() => _bridge.IsoPng(q)); }
            catch (Exception ex) { Debug.WriteLine(ex); png = null; }
        }
        Respond(core, e, png, "no-store");
    }

    private static void Respond(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e, byte[]? png, string cache) =>
        e.Response = png is null
            ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
            : core.Environment.CreateWebResourceResponse(new MemoryStream(png), 200, "OK", $"Content-Type: image/png\nCache-Control: {cache}");

    private static void Serve(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var path = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
        if (path.Length == 0) path = "index.html";
        var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("ui/" + path);
        if (stream is null)
        {
            e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }
        var type = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".png" => "image/png",
            ".svg" => "image/svg+xml",
            _ => "application/octet-stream",
        };
        e.Response = core.Environment.CreateWebResourceResponse(stream, 200, "OK",
            $"Content-Type: {type}\nCache-Control: no-store\nContent-Security-Policy: default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'");
    }
}
