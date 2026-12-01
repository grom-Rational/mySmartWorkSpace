using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace MySmartWorkSpace.Plugins;

/// <summary>Version of this contract. Plugins declare the version they were built against as <c>abstractionsVersion</c> in plugin.json.</summary>
public static class PluginApi
{
    /// <summary>Breaking changes raise the major version; the host rejects plugins with a different major version.</summary>
    public const int Major = 1;

    /// <summary>Additive changes raise the minor version; the host rejects plugins built against a newer minor version than it knows.</summary>
    public const int Minor = 1;

    public static Version Current { get; } = new(Major, Minor);
}

/// <summary>Who may see the result of a tool call.</summary>
public enum ToolResultVisibility
{
    /// <summary>The result goes to the language model (default).</summary>
    Model,

    /// <summary>
    /// The result is shown to the user only. The model receives a short placeholder instead,
    /// so the content (for example HR data) never reaches the AI.
    /// </summary>
    DisplayOnly,
}

/// <summary>
/// One tool Sparky can call. <see cref="Handler"/> is a delegate whose parameters carry
/// <see cref="System.ComponentModel.DescriptionAttribute"/>s (the JSON schema is derived from them).
/// It must return <c>Task&lt;string&gt;</c> and may take a trailing <see cref="CancellationToken"/>.
/// </summary>
/// <param name="Name">Short name in lower snake case (a-z, 0-9, _). The host prefixes it with the plugin id: <c>&lt;id&gt;_&lt;name&gt;</c>.</param>
/// <param name="Description">What the tool does and when to use it (for the model).</param>
/// <param name="Handler">The implementation.</param>
public sealed record PluginTool(string Name, string Description, Delegate Handler)
{
    /// <summary>The host asks the user before every call made by the model (Erlauben/Ablehnen). Does not apply to clicks in the plugin's own view.</summary>
    public bool Critical { get; init; }

    public ToolResultVisibility ResultVisibility { get; init; } = ToolResultVisibility.Model;
}

/// <summary>The view a plugin adds to the main area of the app.</summary>
public interface IPluginView
{
    /// <summary>Entry name in the sidebar.</summary>
    string Title { get; }

    /// <summary>Icon of the sidebar entry: one character of the "Segoe Fluent Icons" font, e.g. "\uE8F1".</summary>
    string Glyph { get; }

    /// <summary>Creates the content. Called on the UI thread, once per load (again after "Neu laden").</summary>
    FrameworkElement CreateContent();

    /// <summary>The model or the user asks to show a specific item (e.g. a request id). Called on the UI thread after <see cref="CreateContent"/>.</summary>
    void Navigate(string? target);
}

/// <summary>A plugin. The host creates exactly one instance through the public parameterless constructor.</summary>
public interface IPlugin
{
    /// <summary>Called once at app start on a background thread. Keep it short (it blocks the start, timeout 30 s); start long work in the background.</summary>
    Task InitializeAsync(IPluginHost host, CancellationToken cancellationToken);

    /// <summary>Tools for Sparky. Read once after <see cref="InitializeAsync"/>.</summary>
    IReadOnlyList<PluginTool> Tools => [];

    /// <summary>Optional hints for the model on how to use the tools (appended to the system prompt).</summary>
    string? Instructions => null;

    /// <summary>Optional view in the main area. Read once after <see cref="InitializeAsync"/>.</summary>
    IPluginView? View => null;

    /// <summary>Optional settings page, shown in a window from the plugin overview. Called on the UI thread.</summary>
    FrameworkElement? CreateSettingsView() => null;

    /// <summary>Called when the app closes. Release resources.</summary>
    Task ShutdownAsync() => Task.CompletedTask;
}

/// <summary>
/// Settings the user makes once in the host: interface language, appearance and language model. Plugins in plugin mode follow them
/// and hide their own versions of these settings. Raised on the UI thread (since interface 1.1).
/// </summary>
public interface IPluginHostSettings
{
    /// <summary>Interface language: "de" or "en".</summary>
    string Language { get; }

    /// <summary>True if the host runs with the dark appearance. It is fixed while the app runs (a change applies after a restart).</summary>
    bool IsDark { get; }

    /// <summary>Id of the language model the user chose in the host; null means "automatic" (the plugin picks its own default).</summary>
    string? Model { get; }

    /// <summary>Raised when <see cref="Language"/> or <see cref="Model"/> changed.</summary>
    event EventHandler? Changed;
}

public enum PluginLogLevel
{
    Information,
    Warning,
    Error,
}

/// <summary>Services of the host for one plugin.</summary>
public interface IPluginHost
{
    string PluginId { get; }

    /// <summary>Settings of the host that plugins inherit instead of asking the user again (since interface 1.1).</summary>
    IPluginHostSettings Settings { get; }

    /// <summary>Folder for the plugin's own data (created by the host). Do not write into the plugin folder.</summary>
    string DataDirectory { get; }

    /// <summary>Dispatcher of the UI thread.</summary>
    Dispatcher Dispatcher { get; }

    /// <summary>Writes to the host log (plugins.log in the data folder of the app), tagged with the plugin id.</summary>
    void Log(PluginLogLevel level, string message, Exception? exception = null);

    /// <summary>Number shown as badge at the sidebar entry; null hides it. Thread-safe.</summary>
    void SetBadge(int? count);

    /// <summary>Brings the plugin's view to the front (and navigates to <paramref name="target"/>). Thread-safe.</summary>
    void OpenView(string? target = null);

    /// <summary>
    /// Creates an invisible browser session, separate from the tab the user sees. Without <paramref name="options"/> it uses the logins
    /// (cookies, Windows/Entra SSO) shared by all plugins and the app. Dispose it when done.
    /// </summary>
    Task<IPluginBrowser> CreateBackgroundBrowserAsync(WebViewOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// For plugins that run their own WebView2 controls (own windows, downloads, client certificates, PDF viewers): returns the shared
    /// WebView2 environment for the given profile and browser arguments (created once per combination, Windows/Entra SSO enabled).
    /// Create <c>WebView2</c> controls with it on the UI thread. <c>Microsoft.Web.WebView2</c> comes from the host; do not ship your own copy.
    /// Using a profile folder that another environment in this process uses with different arguments fails (a WebView2 restriction).
    /// </summary>
    Task<CoreWebView2Environment> GetWebViewEnvironmentAsync(WebViewOptions? options = null, CancellationToken cancellationToken = default);
}

/// <summary>Where the browser keeps its logins and which extra Chromium arguments it starts with.</summary>
/// <param name="ProfileDirectory">Absolute profile (user data) folder; null = the profile shared by the app and all plugins.</param>
/// <param name="AdditionalBrowserArguments">Extra Chromium arguments, e.g. <c>--auth-server-allowlist=*.example.com</c> for single sign-on to intranet hosts.</param>
public sealed record WebViewOptions(string? ProfileDirectory = null, string? AdditionalBrowserArguments = null);

/// <summary>An invisible browser. All members are thread-safe.</summary>
public interface IPluginBrowser : IAsyncDisposable
{
    string? CurrentUrl { get; }

    /// <summary>Navigates and waits until the page has loaded (or the timeout hit, then an exception is thrown).</summary>
    Task NavigateAsync(string url, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <paramref name="functionBody"/> as the body of <c>async (args) =&gt; { ... }</c> in the current page and returns
    /// the awaited result as JSON ("null" for undefined). Typical use: <c>fetch</c> calls with the page's login session.
    /// </summary>
    Task<string> RunScriptAsync(string functionBody, string argsJson = "{}", CancellationToken cancellationToken = default);

    /// <summary>Downloads a URL with the browser's login session without navigating.</summary>
    Task<PluginDownload> DownloadAsync(string url, CancellationToken cancellationToken = default);

    /// <summary>Shows the browser in a window (e.g. when the user has to sign in or solve a challenge); <see cref="HideAsync"/> hides it again.</summary>
    Task ShowAsync(string? title = null, CancellationToken cancellationToken = default);

    Task HideAsync(CancellationToken cancellationToken = default);
}

public sealed record PluginDownload(string Url, string FileName, string? ContentType, byte[] Content);
