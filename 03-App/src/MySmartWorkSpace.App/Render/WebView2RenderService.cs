using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Rendering;

namespace MySmartWorkSpace.App.Render;

/// <summary>
/// Draws charts (Chart.js), diagrams (Mermaid) and sanitized HTML/SVG to PNG in two invisible, isolated WebView2 instances:
/// one with scripts for the bundled libraries, one without any script for HTML/SVG. Both use a private temporary profile
/// (not the user's browser profile), can only load the bundled assets and refuse every other request.
/// Renders run one at a time; identical requests share one picture (cache).
/// </summary>
public sealed class WebView2RenderService : IRenderService, IDisposable
{
    private const string AssetHost = "render.msws.local";
    private const string StaticHost = "static.msws.local";
    private const int CacheSize = 60;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Dispatcher _dispatcher;
    private readonly string _assetsDirectory;
    private readonly string _workDirectory;
    private readonly SemaphoreSlim _queue = new(1, 1);
    private readonly Dictionary<string, Task<RenderResult>> _cache = [];
    private readonly LinkedList<string> _cacheOrder = new();
    private Window? _window;
    private CoreWebView2Environment? _environment;
    private Surface? _diagram;
    private Surface? _static;
    private bool _disposed;
    private int _generation;

    /// <summary>How long one picture may take before the page is thrown away and started anew (tests shorten it).</summary>
    internal TimeSpan Timeout { get; set; } = RenderLimits.RenderTimeout;

    public WebView2RenderService(Dispatcher dispatcher, string? assetsDirectory = null, string? workDirectory = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _assetsDirectory = assetsDirectory ?? Path.Combine(AppContext.BaseDirectory, "Render", "Assets");
        _workDirectory = workDirectory ?? Path.Combine(Path.GetTempPath(), "mySmartWorkSpace-render", Guid.NewGuid().ToString("N"));
        if (workDirectory is null)
        {
            RemoveStaleFolders(Path.GetDirectoryName(_workDirectory)!);
        }
    }

    /// <summary>Profiles of earlier runs that could not be deleted at exit (e.g. after a crash).</summary>
    private static void RemoveStaleFolders(string parent)
    {
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(parent))
            {
                if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-1))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }

    public Task<RenderResult> RenderAsync(RenderRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed)
        {
            return Task.FromResult(RenderResult.Failure(Loc.T("Darstellung nicht verfügbar", "Rendering is not available")));
        }

        return RenderCachedAsync(request, ct);
    }

    public RenderResult? TryGetCached(RenderRequest request)
    {
        lock (_cache)
        {
            return _cache.TryGetValue(request.CacheKey, out var task) && task.IsCompletedSuccessfully && task.Result.IsSuccess ? task.Result : null;
        }
    }

    private async Task<RenderResult> RenderCachedAsync(RenderRequest request, CancellationToken ct)
    {
        var key = request.CacheKey;
        Task<RenderResult> task;
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out var existing))
            {
                task = existing;
                _cacheOrder.Remove(key);
                _cacheOrder.AddFirst(key);
            }
            else
            {
                task = RunQueuedAsync(request);
                _cache[key] = task;
                _cacheOrder.AddFirst(key);
                while (_cacheOrder.Count > CacheSize)
                {
                    _cache.Remove(_cacheOrder.Last!.Value);
                    _cacheOrder.RemoveLast();
                }
            }
        }

        var result = await task.WaitAsync(ct).ConfigureAwait(true);
        if (!result.IsSuccess)
        {
            // Failures are not remembered, so a later attempt (e.g. after the runtime came back) can succeed.
            lock (_cache)
            {
                if (_cache.TryGetValue(key, out var current) && ReferenceEquals(current, task))
                {
                    _cache.Remove(key);
                    _cacheOrder.Remove(key);
                }
            }
        }

        return result;
    }

    private async Task<RenderResult> RunQueuedAsync(RenderRequest request)
    {
        await _queue.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return RenderResult.Failure(Loc.T("Darstellung nicht verfügbar", "Rendering is not available"));
            }

            var work = OnUi(() => RenderOnUiAsync(request));
            var finished = await Task.WhenAny(work, Task.Delay(Timeout)).ConfigureAwait(false);
            if (finished != work)
            {
                _ = work.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
                await OnUi(ResetAsync).ConfigureAwait(false);
                return RenderResult.Failure(Loc.T(
                    $"Zeitüberschreitung beim Erstellen ({Math.Max(1, (int)Timeout.TotalSeconds)} s)",
                    $"Timed out while drawing ({Math.Max(1, (int)Timeout.TotalSeconds)} s)"));
            }

            return await work.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                await OnUi(ResetAsync).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // the next request starts from scratch anyway
            }

            return RenderResult.Failure(ex.Message);
        }
        finally
        {
            _queue.Release();
        }
    }

    private async Task<RenderResult> RenderOnUiAsync(RenderRequest request)
    {
        await EnsureAsync();
        var width = Math.Clamp(request.Width, 200, RenderLimits.MaxWidth);
        var surface = request.Kind is RenderKind.Chart or RenderKind.Mermaid ? _diagram! : _static!;

        await surface.CallAsync("Emulation.setDeviceMetricsOverride", new { width, height = 800, deviceScaleFactor = 2, mobile = false });
        await surface.CallAsync("Emulation.setDefaultBackgroundColorOverride", new { color = new { r = 0, g = 0, b = 0, a = 0 } });

        string? svg = null;
        switch (request.Kind)
        {
            case RenderKind.Chart:
            {
                var config = JsonSerializer.Deserialize<JsonElement>(request.Payload);
                var value = await surface.EvaluateAsync("renderChart", new { config, width, height = Math.Max(120, request.Height) });
                if (!RenderedOk(value, out var error))
                {
                    return RenderResult.Failure(error);
                }

                break;
            }

            case RenderKind.Mermaid:
            {
                var value = await surface.EvaluateAsync("renderMermaid", new { text = request.Payload, dark = request.Dark, maxWidth = width });
                if (!RenderedOk(value, out var error))
                {
                    return RenderResult.Failure(error);
                }

                svg = value.TryGetProperty("svg", out var svgText) ? svgText.GetString() : null;
                break;
            }

            default:
            {
                Directory.CreateDirectory(StaticFolder);
                var file = Path.Combine(StaticFolder, Guid.NewGuid().ToString("N") + ".html");
                await File.WriteAllTextAsync(file, StaticDocument.Build(request.Payload, request.Dark, width));
                try
                {
                    await surface.NavigateAsync($"https://{StaticHost}/{Path.GetFileName(file)}");
                }
                finally
                {
                    TryDelete(file);
                }

                if (request.Kind == RenderKind.Svg)
                {
                    svg = request.Payload;
                }

                break;
            }
        }

        var (x, y, w, h) = await surface.MeasureStageAsync();
        if (w < 1 || h < 1)
        {
            return RenderResult.Failure(Loc.T("Die Darstellung ist leer", "The drawing is empty"));
        }

        if (h > RenderLimits.MaxHeight)
        {
            return RenderResult.Failure(Loc.T($"Die Darstellung ist zu hoch (mehr als {RenderLimits.MaxHeight} px)", $"The drawing is too tall (more than {RenderLimits.MaxHeight} px)"));
        }

        w = Math.Min(w, RenderLimits.MaxWidth);
        var shot = await surface.CallAsync("Page.captureScreenshot", new
        {
            format = "png",
            fromSurface = true,
            captureBeyondViewport = true,
            clip = new { x, y, width = w, height = h, scale = 1 },
        });
        var png = Convert.FromBase64String(shot.GetProperty("data").GetString() ?? string.Empty);
        var (pixelWidth, pixelHeight) = PngSize(png);
        return new RenderResult(png, pixelWidth, pixelHeight, svg, null);
    }

    private static bool RenderedOk(JsonElement value, out string error)
    {
        error = string.Empty;
        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
        {
            return true;
        }

        error = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("error", out var text) ? text.GetString() ?? "?" : "?";
        return false;
    }

    private string StaticFolder => Path.Combine(_workDirectory, "static");

    private async Task EnsureAsync()
    {
        if (_window is not null && _diagram is not null && _static is not null)
        {
            return;
        }

        await ResetAsync();
        var generation = _generation;
        Directory.CreateDirectory(_workDirectory);
        Directory.CreateDirectory(StaticFolder);
        var diagramView = new WebView2();
        var staticView = new WebView2();
        var grid = new Grid();
        grid.Children.Add(diagramView);
        grid.Children.Add(staticView);
        // Far outside every screen and without taskbar entry: the pages are only drawn, never shown.
        _window = new Window
        {
            Title = "mySmartWorkSpace render",
            Width = 1100,
            Height = 900,
            Left = -32000,
            Top = -32000,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            Content = grid,
        };
        _window.Show();

        _environment = await CoreWebView2Environment.CreateAsync(null, _workDirectory, new CoreWebView2EnvironmentOptions());
        await diagramView.EnsureCoreWebView2Async(_environment);
        await staticView.EnsureCoreWebView2Async(_environment);

        var diagram = new Surface(diagramView, _environment, scripts: true);
        var @static = new Surface(staticView, _environment, scripts: false);
        diagram.MapHost(AssetHost, _assetsDirectory);
        @static.MapHost(StaticHost, StaticFolder);
        diagram.AllowedHosts.Add(AssetHost);
        @static.AllowedHosts.Add(StaticHost);
        await diagram.NavigateAsync($"https://{AssetHost}/render.html");
        if (generation != _generation)
        {
            // The page was thrown away (timeout) while it was still starting.
            throw new OperationCanceledException();
        }

        _diagram = diagram;
        _static = @static;
    }

    private Task ResetAsync()
    {
        _generation++;
        _diagram = null;
        _static = null;
        _environment = null;
        if (_window is { } window)
        {
            _window = null;
            try
            {
                if (window.Content is Grid grid)
                {
                    foreach (var view in grid.Children.OfType<WebView2>())
                    {
                        view.Dispose();
                    }
                }

                window.Close();
            }
            catch (Exception)
            {
                // already gone
            }
        }

        return Task.CompletedTask;
    }

    private Task<T> OnUi<T>(Func<Task<T>> action) => _dispatcher.InvokeAsync(action).Task.Unwrap();

    private Task OnUi(Func<Task> action) => _dispatcher.InvokeAsync(action).Task.Unwrap();

    private static (int Width, int Height) PngSize(byte[] png) =>
        png.Length >= 24 ? (ReadInt(png, 16), ReadInt(png, 20)) : (0, 0);

    private static int ReadInt(byte[] data, int offset) => (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        void Close() => _ = ResetAsync();

        if (!_dispatcher.HasShutdownStarted)
        {
            if (_dispatcher.CheckAccess())
            {
                Close();
            }
            else
            {
                _dispatcher.BeginInvoke(Close);
            }
        }

        // The browser process may still hold files for a moment; leftovers of a crash are removed at the next start.
        _ = Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    if (Directory.Exists(_workDirectory))
                    {
                        Directory.Delete(_workDirectory, recursive: true);
                    }

                    return;
                }
                catch (IOException)
                {
                    await Task.Delay(250);
                }
                catch (UnauthorizedAccessException)
                {
                    await Task.Delay(250);
                }
            }
        });
    }

    /// <summary>One locked-down WebView2: only its own hosts may be loaded, no new windows, no permissions, no DevTools UI.</summary>
    private sealed class Surface
    {
        private readonly WebView2 _view;
        private readonly CoreWebView2Environment _environment;
        private TaskCompletionSource<bool>? _navigation;
        private bool _navigationAllowed;

        public Surface(WebView2 view, CoreWebView2Environment environment, bool scripts)
        {
            _view = view;
            _environment = environment;
            var core = view.CoreWebView2;
            core.Settings.IsScriptEnabled = scripts;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsWebMessageEnabled = false;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnResourceRequested;
            core.NavigationStarting += OnNavigationStarting;
            core.NavigationCompleted += (_, e) =>
            {
                var pending = _navigation;
                _navigation = null;
                pending?.TrySetResult(e.IsSuccess);
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, e) => e.Cancel = true;
        }

        public HashSet<string> AllowedHosts { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void MapHost(string host, string folder) =>
            _view.CoreWebView2.SetVirtualHostNameToFolderMapping(host, folder, CoreWebView2HostResourceAccessKind.DenyCors);

        public async Task NavigateAsync(string url)
        {
            var navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _navigation = navigation;
            _navigationAllowed = true;
            _view.CoreWebView2.Navigate(url);
            if (!await navigation.Task)
            {
                throw new InvalidOperationException(Loc.T("Die Darstellung konnte nicht geladen werden", "The drawing page could not be loaded"));
            }
        }

        public async Task<JsonElement> CallAsync(string method, object? args)
        {
            var result = await _view.CoreWebView2.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(args ?? new { }, Json));
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(result) ? "{}" : result);
            return doc.RootElement.Clone();
        }

        /// <summary>Calls <c>name(data)</c> in the page. The data travels as a JSON string literal, never as code.</summary>
        public async Task<JsonElement> EvaluateAsync(string name, object data)
        {
            var literal = JsonSerializer.Serialize(JsonSerializer.Serialize(data, Json));
            var result = await CallAsync("Runtime.evaluate", new { expression = $"{name}(JSON.parse({literal}))", awaitPromise = true, returnByValue = true });
            if (result.TryGetProperty("exceptionDetails", out var details))
            {
                var text = details.TryGetProperty("exception", out var ex) && ex.TryGetProperty("description", out var description)
                    ? description.GetString()
                    : details.TryGetProperty("text", out var t) ? t.GetString() : null;
                throw new InvalidOperationException(FirstLine(text) ?? "script error");
            }

            return result.GetProperty("result").TryGetProperty("value", out var value) ? value : default;
        }

        /// <summary>Position and size of <c>#stage</c> in CSS pixels, measured through the DOM (works without page script).</summary>
        public async Task<(double X, double Y, int Width, int Height)> MeasureStageAsync()
        {
            var document = await CallAsync("DOM.getDocument", new { depth = 0 });
            var rootId = document.GetProperty("root").GetProperty("nodeId").GetInt32();
            var node = await CallAsync("DOM.querySelector", new { nodeId = rootId, selector = "#stage" });
            var nodeId = node.GetProperty("nodeId").GetInt32();
            if (nodeId == 0)
            {
                return (0, 0, 0, 0);
            }

            var box = await CallAsync("DOM.getBoxModel", new { nodeId });
            var quad = box.GetProperty("model").GetProperty("border").EnumerateArray().Select(v => v.GetDouble()).ToArray();
            return (quad[0], quad[1], (int)Math.Ceiling(quad[2] - quad[0]), (int)Math.Ceiling(quad[5] - quad[1]));
        }

        private void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            if (Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)
                && (uri.Scheme is "data" or "about" || (uri.Scheme == "https" && AllowedHosts.Contains(uri.Host))))
            {
                return;
            }

            e.Response = _environment.CreateWebResourceResponse(null, 403, "Blocked", string.Empty);
        }

        private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            // Only the navigation the service started itself; everything else (redirects, meta refresh, links) is refused.
            if (_navigationAllowed)
            {
                _navigationAllowed = false;
                return;
            }

            e.Cancel = true;
        }

        private static string? FirstLine(string? text) => text?.Split('\n', 2)[0].Trim();
    }
}

/// <summary>The page around sanitized HTML/SVG: a card in the theme colors (so foreign colors stay readable), no script, no network.</summary>
internal static class StaticDocument
{
    public static string Build(string body, bool dark, int width)
    {
        var text = dark ? "#E6EAF0" : "#1B2430";
        var background = dark ? "#1E2530" : "#FFFFFF";
        var border = dark ? "#3A4556" : "#D5DBE3";
        var link = dark ? "#8DB8F0" : "#2F6FB0";
        return $$"""
            <!doctype html>
            <html><head><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'">
            <style>
            html, body { margin: 0; padding: 0; background: transparent; }
            body { font: 14px/1.5 "Segoe UI Variable Text", "Segoe UI", sans-serif; color: {{text}}; }
            #stage { display: inline-block; box-sizing: border-box; max-width: {{width}}px; padding: 14px 16px; background: {{background}}; border: 1px solid {{border}}; border-radius: 10px; }
            a { color: {{link}}; }
            table { border-collapse: collapse; }
            th, td { border: 1px solid {{border}}; padding: 4px 8px; }
            img, svg { max-width: 100%; }
            </style></head>
            <body><div id="stage">{{body}}</div></body></html>
            """;
    }
}
