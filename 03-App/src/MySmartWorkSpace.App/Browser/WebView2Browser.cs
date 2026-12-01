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
public sealed partial class WebView2Browser : IBrowserSurface, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Decorator _host;
    private readonly Dispatcher _dispatcher;
    private WebView2? _view;
    private string? _profileDirectory;
    private TaskCompletionSource<bool>? _navigation;
    private readonly List<FrameInfo> _frames = [];
    private int _frameCounter;
    private readonly Dictionary<string, PageElement> _known = new(StringComparer.Ordinal);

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
        core.FrameCreated += (_, e) => TrackFrame(e.Frame, null);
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
        var (resolved, error) = await ResolveStaleRefAsync(core, elementRef);
        if (error is not null)
        {
            return error;
        }

        TryResolveRef(resolved, out var frame, out var local);
        var target = await LocateAsync(core, frame, local);
        if (target.Error is not null)
        {
            return "Error: " + target.Error;
        }

        if (!await MouseClickAsync(core, frame, target))
        {
            await ExecuteAsync(core, frame, BrowserScripts.ClickFallback(local));
        }

        await SettleAsync(ct);
        return $"Clicked {elementRef}{Remapped(elementRef, resolved)} ({target.Label}). Now on: {core.DocumentTitle} ({core.Source})";
    });

    public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => OnUi(async () =>
    {
        var core = RequireCore();
        var (resolved, error) = await ResolveStaleRefAsync(core, elementRef);
        if (error is not null)
        {
            return error;
        }

        TryResolveRef(resolved, out var frame, out var local);
        if (frame is not null)
        {
            // Script focus() inside a (cross-origin) iframe is not reliable - a trusted click focuses the frame and the field.
            var target = await LocateAsync(core, frame, local);
            if (target.Error is null && target.Tag != "select")
            {
                await MouseClickAsync(core, frame, target);
                await Task.Delay(100, ct);
            }
        }

        var prepared = JsonSerializer.Deserialize<string>(await ExecuteAsync(core, frame, BrowserScripts.PrepareType(local, text ?? string.Empty))) ?? "Error: no result";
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

        return $"Typed into {elementRef}{Remapped(elementRef, resolved)}{(submit ? " and pressed Enter" : string.Empty)}. Now on: {core.DocumentTitle} ({core.Source})";
    });

    public Task<string> ReadTextAsync(CancellationToken ct = default) => OnUi(async () =>
    {
        var sb = new System.Text.StringBuilder(JsonSerializer.Deserialize<string>(await RequireCore().ExecuteScriptAsync(BrowserScripts.ReadText)) ?? string.Empty);
        foreach (var frame in _frames.ToList())
        {
            var raw = await TryFrameScriptAsync(frame, BrowserScripts.ReadText);
            var text = raw is null ? null : JsonSerializer.Deserialize<string>(raw);
            if (!string.IsNullOrWhiteSpace(text))
            {
                sb.Append("\n\n[Frame f").Append(frame.Id).Append("]\n").Append(text);
            }
        }

        return sb.ToString();
    });

    public Task HighlightAsync(string? elementRef) => OnUi(async () =>
    {
        var core = RequireCore();
        await core.ExecuteScriptAsync(BrowserScripts.Highlight(null));
        foreach (var f in _frames.ToList())
        {
            await TryFrameScriptAsync(f, BrowserScripts.Highlight(null));
        }

        if (elementRef is not null && TryResolveRef(elementRef, out var frame, out var local))
        {
            await ExecuteAsync(core, frame, BrowserScripts.Highlight(local));
        }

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

    internal static PageSnapshot ParseSnapshot(string json) => Combine(Deserialize(json), []);

    private static RawSnapshot Deserialize(string json) =>
        JsonSerializer.Deserialize<RawSnapshot>(json, Json) ?? throw new InvalidOperationException("Empty snapshot.");

    /// <summary>
    /// Merges the top document and its visible iframes (spec 9.3). Frames inside an open dialog come first,
    /// their refs carry the frame prefix ("f3:e12") so actions are routed to the right document.
    /// </summary>
    internal static PageSnapshot Combine(RawSnapshot main, IReadOnlyList<(int Id, RawSnapshot Doc, bool Dialog)> frames)
    {
        static IEnumerable<PageElement> Map(RawSnapshot doc, string prefix) =>
            (doc.Elements ?? []).Select(e => new PageElement(prefix + (e.Ref ?? "?"), e.Role ?? "element", e.Name ?? string.Empty, e.Value));

        var dialogs = frames.Where(f => f.Dialog).ToList();
        var others = frames.Where(f => !f.Dialog).ToList();
        var elements = new List<PageElement>();
        var text = new System.Text.StringBuilder();
        if (main.Hidden > 0)
        {
            text.Append("[Note: a dialog/overlay is open; ").Append(main.Hidden)
                .Append(" elements of the page behind it are hidden. Close the dialog to reach them.]\n");
        }

        foreach (var (id, doc, _) in dialogs)
        {
            elements.AddRange(Map(doc, $"f{id}:"));
            text.Append("[Dialog content (frame f").Append(id).Append(")]\n").Append(doc.Text).Append("\n\n");
        }

        elements.AddRange(Map(main, string.Empty));
        if (dialogs.Count > 0 && !string.IsNullOrWhiteSpace(main.Text))
        {
            text.Append("[Page around the dialog]\n");
        }

        text.Append(main.Text);
        foreach (var (id, doc, _) in others)
        {
            elements.AddRange(Map(doc, $"f{id}:"));
            if (!string.IsNullOrWhiteSpace(doc.Text))
            {
                text.Append("\n\n[Frame f").Append(id).Append("]\n").Append(doc.Text);
            }
        }

        return new PageSnapshot(main.Url ?? string.Empty, main.Title ?? string.Empty, elements, text.ToString());
    }

    /// <summary>Matches a child frame to its &lt;iframe&gt; box in the parent document: by name, then URL, then URL without query.</summary>
    internal static RawFrame? MatchFrame(IReadOnlyList<RawFrame>? boxes, string? name, string? url)
    {
        if (boxes is null)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(name) && boxes.FirstOrDefault(b => b.Name == name) is { } byName)
        {
            return byName;
        }

        if (string.IsNullOrEmpty(url))
        {
            return null;
        }

        return boxes.FirstOrDefault(b => b.Src == url)
            ?? boxes.FirstOrDefault(b => !string.IsNullOrEmpty(b.Src) && StripQuery(b.Src) == StripQuery(url));

        static string StripQuery(string u) => u.Split('?', '#')[0];
    }

    private async Task<PageSnapshot> SnapshotCoreAsync(CoreWebView2 core)
    {
        var main = Deserialize(await core.ExecuteScriptAsync(BrowserScripts.Snapshot));
        var docs = new Dictionary<FrameInfo, RawSnapshot>();
        foreach (var frame in _frames.ToList())
        {
            if (await TryFrameScriptAsync(frame, BrowserScripts.Snapshot) is { } json && json != "null")
            {
                docs[frame] = Deserialize(json);
            }
        }

        var placement = new Dictionary<FrameInfo, (bool Visible, bool Dialog)>();
        (bool Visible, bool Dialog) Place(FrameInfo f)
        {
            if (placement.TryGetValue(f, out var known))
            {
                return known;
            }

            var parentDoc = f.Parent is null ? main : docs.GetValueOrDefault(f.Parent);
            var parent = f.Parent is null ? (Visible: true, Dialog: false) : Place(f.Parent);
            var box = parentDoc is null || !docs.TryGetValue(f, out var own) ? null : MatchFrame(parentDoc.Frames, SafeName(f), own.Url);
            var result = (parent.Visible && box is { Shown: true }, parent.Dialog || box is { Modal: true });
            placement[f] = result;
            return result;
        }

        var visible = docs.Keys.Select(f => (Frame: f, Place: Place(f))).Where(x => x.Place.Visible)
            .Select(x => (x.Frame.Id, docs[x.Frame], x.Place.Dialog)).ToList();
        var snapshot = Combine(main, visible);
        foreach (var e in snapshot.Elements)
        {
            _known[e.Ref] = e;
        }

        return snapshot;
    }

    private static string Remapped(string original, string resolved) =>
        resolved == original ? string.Empty : $" (page re-rendered, same element is now {resolved})";

    /// <summary>
    /// Stale refs (spec 9.4): if the element is gone because the page re-rendered, a fresh snapshot is taken and the
    /// unique element with the same role and name is used instead. Otherwise the error carries the fresh snapshot,
    /// saving the agent a round trip.
    /// </summary>
    private async Task<(string Ref, string? Error)> ResolveStaleRefAsync(CoreWebView2 core, string elementRef)
    {
        if (TryResolveRef(elementRef, out var frame, out var local)
            && (await LocateAsync(core, frame, local)).Error is null)
        {
            return (elementRef, null);
        }

        _known.TryGetValue(elementRef, out var previous);
        var fresh = await SnapshotCoreAsync(core);
        if (previous is not null)
        {
            var matches = fresh.Elements.Where(e => e.Role == previous.Role && e.Name == previous.Name && !string.IsNullOrWhiteSpace(e.Name)).ToList();
            if (matches.Count == 1)
            {
                return (matches[0].Ref, null);
            }
        }

        var reason = previous is null
            ? $"Error: Element {elementRef} not found."
            : $"Error: Element {elementRef} ({previous.Role} \"{previous.Name}\") not found - the page changed.";
        return (elementRef, reason + " Here is the current page, use these refs:\n" + SnapshotFormatter.Format(fresh));
    }

    private void TrackFrame(CoreWebView2Frame frame, FrameInfo? parent)
    {
        var info = new FrameInfo(++_frameCounter, frame, parent);
        _frames.Add(info);
        frame.Destroyed += (_, _) => _frames.Remove(info);
        frame.FrameCreated += (_, e) => TrackFrame(e.Frame, info);
    }

    private static string? SafeName(FrameInfo f)
    {
        try
        {
            return f.Frame.Name;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>Runs a script in a frame; null if the frame is gone or does not answer in time.</summary>
    private static async Task<string?> TryFrameScriptAsync(FrameInfo frame, string script)
    {
        try
        {
            if (frame.Frame.IsDestroyed() != 0)
            {
                return null;
            }

            var run = frame.Frame.ExecuteScriptAsync(script);
            return await Task.WhenAny(run, Task.Delay(3000)) == run ? await run : null;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return null;
        }
    }

    private bool TryResolveRef(string elementRef, out FrameInfo? frame, out string local)
    {
        frame = null;
        local = elementRef;
        var match = FrameRef().Match(elementRef ?? string.Empty);
        if (!match.Success)
        {
            return true;
        }

        var id = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        frame = _frames.FirstOrDefault(f => f.Id == id);
        local = match.Groups[2].Value;
        return frame is not null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^f(\d+):(.+)$")]
    private static partial System.Text.RegularExpressions.Regex FrameRef();

    private static async Task<string> ExecuteAsync(CoreWebView2 core, FrameInfo? frame, string script) =>
        frame is null ? await core.ExecuteScriptAsync(script) : await TryFrameScriptAsync(frame, script) ?? "null";

    private static async Task<Target> LocateAsync(CoreWebView2 core, FrameInfo? frame, string elementRef) =>
        JsonSerializer.Deserialize<Target>(await ExecuteAsync(core, frame, BrowserScripts.Locate(elementRef)), Json)
        ?? new Target { Error = $"Element {elementRef} not found. Take a new browser_snapshot." };

    /// <summary>Top-page viewport box of a frame's content area, or null if it cannot be determined.</summary>
    private async Task<(double X, double Y, double W, double H)?> FrameBoxAsync(CoreWebView2 core, FrameInfo frame)
    {
        (double X, double Y) origin = (0, 0);
        if (frame.Parent is not null)
        {
            if (await FrameBoxAsync(core, frame.Parent) is not { } p)
            {
                return null;
            }

            origin = (p.X, p.Y);
        }

        var boxes = JsonSerializer.Deserialize<List<RawFrame>>(await ExecuteAsync(core, frame.Parent, BrowserScripts.FrameRects), Json);
        var url = JsonSerializer.Deserialize<string>(await TryFrameScriptAsync(frame, "location.href") ?? "null");
        return MatchFrame(boxes, SafeName(frame), url) is { } box ? (origin.X + box.X, origin.Y + box.Y, box.W, box.H) : null;
    }

    /// <summary>Trusted mouse click at the element's center (mapped through iframes); false if not possible.</summary>
    private async Task<bool> MouseClickAsync(CoreWebView2 core, FrameInfo? frame, Target target)
    {
        if (target.Width <= 0 || target.Height <= 0)
        {
            return false;
        }

        double x = target.X, y = target.Y;
        if (frame is not null)
        {
            if (await FrameBoxAsync(core, frame) is not { } box || x < 0 || y < 0 || x > box.W || y > box.H)
            {
                return false;
            }

            x += box.X;
            y += box.Y;
        }

        await MouseAsync(core, "mouseMoved", x, y);
        await MouseAsync(core, "mousePressed", x, y);
        await MouseAsync(core, "mouseReleased", x, y);
        return true;
    }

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
            _frames.Clear();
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
        public string? Tag { get; set; }
    }

    private sealed record FrameInfo(int Id, CoreWebView2Frame Frame, FrameInfo? Parent);

    internal sealed class RawSnapshot
    {
        public string? Url { get; set; }
        public string? Title { get; set; }
        public List<RawElement>? Elements { get; set; }
        public string? Text { get; set; }
        public List<RawFrame>? Frames { get; set; }
        public bool Overlay { get; set; }
        public int Hidden { get; set; }
    }

    internal sealed class RawFrame
    {
        public string? Name { get; set; }
        public string? Src { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double W { get; set; }
        public double H { get; set; }
        public bool Shown { get; set; }
        public bool Modal { get; set; }
    }

    internal sealed class RawElement
    {
        public string? Ref { get; set; }
        public string? Role { get; set; }
        public string? Name { get; set; }
        public string? Value { get; set; }
    }
}
