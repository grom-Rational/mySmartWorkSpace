using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Threading;
using MySmartWorkSpace.Core.Agent;
using MySmartWorkSpace.Core.Ports;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MySmartWorkSpace.App.Browser;

/// <summary>The browser panel visible to the user and controllable by the agent.</summary>
public interface IBrowserSurface : IBrowserPort
{
    /// <summary>Switches to the persistent profile (cookies, logins) of a project.</summary>
    Task SwitchProfileAsync(string profileDirectory, CancellationToken ct = default);

    /// <summary>Raised on the UI thread whenever the displayed URL changes.</summary>
    event EventHandler<string>? UrlChanged;

    /// <summary>Outlines an element (scrolled into view) while the user decides; null removes the outline.</summary>
    Task HighlightAsync(string? elementRef) => Task.CompletedTask;
}

/// <summary>
/// WebView2 based implementation. Logins persist per project profile and Windows/Entra SSO is enabled
/// (AllowSingleSignOnUsingOSPrimaryAccount). Clicks and typing use the DevTools Input domain so pages
/// receive trusted events, exactly like a real user.
/// </summary>
public sealed class WebView2Browser : IBrowserSurface, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Decorator _host;
    private readonly Dispatcher _dispatcher;
    private WebView2? _view;
    private string? _profileDirectory;
    private TaskCompletionSource<bool>? _navigation;

    public WebView2Browser(Decorator host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _dispatcher = host.Dispatcher;
    }

    public event EventHandler<string>? UrlChanged;

    public TimeSpan NavigationTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public string? CurrentUrl => _view?.CoreWebView2?.Source;

    public Task SwitchProfileAsync(string profileDirectory, CancellationToken ct = default) => OnUi(async () =>
    {
        var full = Path.GetFullPath(profileDirectory);
        if (string.Equals(full, _profileDirectory, StringComparison.OrdinalIgnoreCase) && _view?.CoreWebView2 is not null)
        {
            return true;
        }

        DisposeView();
        Directory.CreateDirectory(full);
        var view = new WebView2();
        _host.Child = view;
        var options = new CoreWebView2EnvironmentOptions { AllowSingleSignOnUsingOSPrimaryAccount = true };
        var environment = await CoreWebView2Environment.CreateAsync(null, full, options);
        await view.EnsureCoreWebView2Async(environment);
        var core = view.CoreWebView2;
        core.NavigationStarting += (_, _) => _navigation ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.NavigationCompleted += (_, e) =>
        {
            var pending = _navigation;
            _navigation = null;
            pending?.TrySetResult(e.IsSuccess);
        };
        core.SourceChanged += (_, _) => UrlChanged?.Invoke(this, core.Source);
        _view = view;
        _profileDirectory = full;
        return true;
    });

    public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default) => OnUi(async () =>
    {
        var core = RequireCore();
        var normalized = AgentToolbox.NormalizeUrl(url);
        var navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _navigation = navigation;
        core.Navigate(normalized);
        await WaitAsync(navigation.Task, NavigationTimeout, ct);
        await Task.Delay(400, ct); // let client-side frameworks render
        return await SnapshotCoreAsync(core);
    });

    public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => OnUi(() => SnapshotCoreAsync(RequireCore()));

    public Task<string> ClickAsync(string elementRef, CancellationToken ct = default) => OnUi(async () =>
    {
        var core = RequireCore();
        var target = await LocateAsync(core, elementRef);
        if (target.Error is not null)
        {
            return "Error: " + target.Error;
        }

        if (target.Width > 0 && target.Height > 0)
        {
            await MouseAsync(core, "mouseMoved", target.X, target.Y);
            await MouseAsync(core, "mousePressed", target.X, target.Y);
            await MouseAsync(core, "mouseReleased", target.X, target.Y);
        }
        else
        {
            await core.ExecuteScriptAsync(BrowserScripts.ClickFallback(elementRef));
        }

        await SettleAsync(ct);
        return $"Clicked {elementRef} ({target.Label}). Now on: {core.DocumentTitle} ({core.Source})";
    });

    public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => OnUi(async () =>
    {
        var core = RequireCore();
        var prepared = JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync(BrowserScripts.PrepareType(elementRef, text ?? string.Empty))) ?? "Error: no result";
        if (prepared.StartsWith("Error", StringComparison.Ordinal))
        {
            return prepared;
        }

        if (prepared == "ok")
        {
            if (string.IsNullOrEmpty(text))
            {
                await KeyAsync(core, "Delete", "Delete", 46, null);
            }
            else
            {
                await core.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text }));
            }
        }

        if (submit)
        {
            await KeyAsync(core, "Enter", "Enter", 13, "\r");
            await SettleAsync(ct);
        }

        return $"Typed into {elementRef}{(submit ? " and pressed Enter" : string.Empty)}. Now on: {core.DocumentTitle} ({core.Source})";
    });

    public Task<string> ReadTextAsync(CancellationToken ct = default) => OnUi(async () =>
        JsonSerializer.Deserialize<string>(await RequireCore().ExecuteScriptAsync(BrowserScripts.ReadText)) ?? string.Empty);

    public Task HighlightAsync(string? elementRef) => OnUi(async () =>
    {
        await RequireCore().ExecuteScriptAsync(BrowserScripts.Highlight(elementRef));
        return true;
    });

    public long MaxDownloadBytes { get; init; } = 100L * 1024 * 1024;

    public TimeSpan ScriptTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public Task<string> RunScriptAsync(string functionBody, string argsJson, CancellationToken ct = default) => OnUi(async () =>
    {
        var core = RequireCore();
        var expression = $"(async (args) => {{\n{functionBody}\n}})({argsJson})";
        var raw = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
        {
            expression,
            awaitPromise = true,
            returnByValue = true,
            userGesture = true,
            timeout = ScriptTimeout.TotalMilliseconds,
        }));
        var result = ParseEvaluateResult(raw);
        await SettleAsync(ct);
        return result;
    });

    /// <summary>Turns a CDP Runtime.evaluate response into the JSON value, or throws with the page's error message.</summary>
    internal static string ParseEvaluateResult(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;
        if (root.TryGetProperty("exceptionDetails", out var ex))
        {
            var message = ex.TryGetProperty("exception", out var e) && e.TryGetProperty("description", out var d)
                ? d.GetString()
                : ex.TryGetProperty("text", out var t) ? t.GetString() : "Script failed.";
            throw new InvalidOperationException("Script error: " + (message ?? "unknown").Split('\n')[0]);
        }

        return root.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) ? v.GetRawText() : "null";
    }

    public async Task<DownloadedFile> DownloadAsync(string url, CancellationToken ct = default)
    {
        var uri = new Uri(url, UriKind.Absolute);
        if (uri.IsFile)
        {
            return new DownloadedFile(url, Path.GetFileName(uri.LocalPath), null, await File.ReadAllBytesAsync(uri.LocalPath, ct));
        }

        // Copy the browser's cookies (all domains, so SSO redirects work) into a private HttpClient.
        var (cookiesJson, userAgent) = await OnUi(async () =>
        {
            var core = RequireCore();
            return (await core.CallDevToolsProtocolMethodAsync("Network.getAllCookies", "{}"), core.Settings.UserAgent);
        });
        var jar = new System.Net.CookieContainer();
        using (var doc = JsonDocument.Parse(cookiesJson))
        {
            foreach (var c in doc.RootElement.GetProperty("cookies").EnumerateArray())
            {
                try
                {
                    jar.Add(new System.Net.Cookie(
                        c.GetProperty("name").GetString()!,
                        c.GetProperty("value").GetString() ?? string.Empty,
                        c.GetProperty("path").GetString() ?? "/",
                        c.GetProperty("domain").GetString()!));
                }
                catch (System.Net.CookieException)
                {
                    // values with characters .NET rejects are irrelevant for downloads
                }
            }
        }

        using var handler = new System.Net.Http.HttpClientHandler { CookieContainer = jar, UseCookies = true, AllowAutoRedirect = true };
        using var http = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        using var response = await http.GetAsync(uri, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Download failed: HTTP {(int)response.StatusCode} {response.ReasonPhrase} ({uri.Host}).");
        }

        var contentType = response.Content.Headers.ContentType?.MediaType;
        if (response.Content.Headers.ContentLength > MaxDownloadBytes)
        {
            throw new InvalidOperationException($"File is larger than {MaxDownloadBytes / 1024 / 1024} MB.");
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (contentType is "text/html")
        {
            throw new InvalidOperationException("The server returned a web page instead of the file (not signed in, or downloads are blocked for this file).");
        }

        var name = response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"')
            ?? Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        return new DownloadedFile(url, name, contentType, bytes);
    }

    /// <summary>User-initiated navigation from the address bar (does not wait).</summary>
    public void NavigateFromAddressBar(string url)
    {
        _dispatcher.VerifyAccess();
        RequireCore().Navigate(AgentToolbox.NormalizeUrl(url));
    }

    public void GoBack()
    {
        if (_view?.CoreWebView2?.CanGoBack == true)
        {
            _view.CoreWebView2.GoBack();
        }
    }

    public void Reload() => _view?.CoreWebView2?.Reload();

    internal Task<string> ExecuteForTestAsync(string script) => OnUi(() => RequireCore().ExecuteScriptAsync(script));

    public void Dispose()
    {
        if (_dispatcher.CheckAccess())
        {
            DisposeView();
        }
        else
        {
            _dispatcher.Invoke(DisposeView);
        }
    }

    internal static PageSnapshot ParseSnapshot(string json)
    {
        var raw = JsonSerializer.Deserialize<RawSnapshot>(json, Json) ?? throw new InvalidOperationException("Empty snapshot.");
        var elements = (raw.Elements ?? []).Select(e => new PageElement(e.Ref ?? "?", e.Role ?? "element", e.Name ?? string.Empty, e.Value)).ToList();
        return new PageSnapshot(raw.Url ?? string.Empty, raw.Title ?? string.Empty, elements, raw.Text ?? string.Empty);
    }

    private static async Task<PageSnapshot> SnapshotCoreAsync(CoreWebView2 core) =>
        ParseSnapshot(await core.ExecuteScriptAsync(BrowserScripts.Snapshot));

    private static async Task<Target> LocateAsync(CoreWebView2 core, string elementRef) =>
        JsonSerializer.Deserialize<Target>(await core.ExecuteScriptAsync(BrowserScripts.Locate(elementRef)), Json) ?? new Target { Error = "Element not found." };

    private static Task MouseAsync(CoreWebView2 core, string type, double x, double y) =>
        core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x, y, button = type == "mouseMoved" ? "none" : "left", clickCount = 1 }));

    private static async Task KeyAsync(CoreWebView2 core, string key, string code, int keyCode, string? text)
    {
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyDown", key, code, windowsVirtualKeyCode = keyCode, nativeVirtualKeyCode = keyCode, text }));
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyUp", key, code, windowsVirtualKeyCode = keyCode, nativeVirtualKeyCode = keyCode }));
    }

    private static async Task WaitAsync(Task task, TimeSpan timeout, CancellationToken ct)
    {
        var finished = await Task.WhenAny(task, Task.Delay(timeout, ct));
        ct.ThrowIfCancellationRequested();
        if (finished != task)
        {
            throw new TimeoutException($"Page did not finish loading within {timeout.TotalSeconds:0}s.");
        }
    }

    /// <summary>After an interaction: give the page time and wait for a navigation it may have triggered.</summary>
    private async Task SettleAsync(CancellationToken ct)
    {
        await Task.Delay(300, ct);
        if (_navigation is { } pending)
        {
            await Task.WhenAny(pending.Task, Task.Delay(NavigationTimeout, ct));
            await Task.Delay(300, ct);
        }
    }

    private CoreWebView2 RequireCore() =>
        _view?.CoreWebView2 ?? throw new InvalidOperationException("The browser is not ready yet (no project opened).");

    private void DisposeView()
    {
        if (_view is not null)
        {
            _host.Child = null;
            _view.Dispose();
            _view = null;
            _profileDirectory = null;
        }
    }

    private Task<T> OnUi<T>(Func<Task<T>> action) =>
        _dispatcher.CheckAccess() ? action() : _dispatcher.InvokeAsync(action).Task.Unwrap();

    private sealed class Target
    {
        public string? Error { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public string? Label { get; set; }
    }

    private sealed class RawSnapshot
    {
        public string? Url { get; set; }
        public string? Title { get; set; }
        public List<RawElement>? Elements { get; set; }
        public string? Text { get; set; }
    }

    private sealed class RawElement
    {
        public string? Ref { get; set; }
        public string? Role { get; set; }
        public string? Name { get; set; }
        public string? Value { get; set; }
    }
}
