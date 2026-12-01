using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.PluginHost;
using MySmartWorkSpace.Plugins;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MySmartWorkSpace.App.Browser;

/// <summary>
/// Creates the invisible browsers for plugins. They use the same profile folder as the visible browser (same logins, Windows/Entra SSO)
/// but are separate WebView2 instances in an off-screen window, so they never disturb the tab the user sees.
/// </summary>
public sealed class WebView2PluginBrowserFactory(Func<string> profileDirectory, Dispatcher dispatcher) : IPluginBrowserFactory
{
    private readonly Dictionary<(string Profile, string Arguments), Task<CoreWebView2Environment>> _environments = [];

    public Task<IPluginBrowser> CreateAsync(string pluginId, WebViewOptions? options, CancellationToken cancellationToken) =>
        dispatcher.InvokeAsync(async () =>
        {
            var environment = await GetEnvironmentAsync(pluginId, options, cancellationToken);
            return (IPluginBrowser)await WebView2PluginBrowser.CreateAsync(pluginId, environment, cancellationToken);
        }).Task.Unwrap();

    /// <summary>One environment per profile folder and argument set; WebView2 requires identical options for the same folder within the process.</summary>
    public Task<CoreWebView2Environment> GetEnvironmentAsync(string pluginId, WebViewOptions? options, CancellationToken cancellationToken) =>
        dispatcher.InvokeAsync(() =>
        {
            var profile = Path.GetFullPath(options?.ProfileDirectory ?? profileDirectory());
            var arguments = options?.AdditionalBrowserArguments ?? string.Empty;
            if (!_environments.TryGetValue((profile, arguments), out var environment))
            {
                Directory.CreateDirectory(profile);
                var environmentOptions = new CoreWebView2EnvironmentOptions { AllowSingleSignOnUsingOSPrimaryAccount = true };
                if (arguments.Length > 0)
                {
                    environmentOptions.AdditionalBrowserArguments = arguments;
                }

                _environments[(profile, arguments)] = environment = CoreWebView2Environment.CreateAsync(null, profile, environmentOptions);
            }

            return environment.WaitAsync(cancellationToken);
        }).Task.Unwrap();
}

/// <summary>An invisible browser; <see cref="ShowAsync"/> shows it in a window when the user has to act (e.g. sign in).</summary>
internal sealed class WebView2PluginBrowser : IPluginBrowser
{
    private const double OffScreen = -20000;
    private readonly Window _window;
    private readonly WebView2 _view;
    private readonly Dispatcher _dispatcher;
    private TaskCompletionSource<bool>? _navigation;
    private bool _disposed;

    private WebView2PluginBrowser(Window window, WebView2 view)
    {
        _window = window;
        _view = view;
        _dispatcher = window.Dispatcher;
    }

    public TimeSpan NavigationTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan ScriptTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public long MaxDownloadBytes { get; init; } = 100L * 1024 * 1024;

    private volatile string? _currentUrl;

    public string? CurrentUrl => _disposed ? null : _currentUrl;

    public static async Task<WebView2PluginBrowser> CreateAsync(string pluginId, CoreWebView2Environment environment, CancellationToken ct)
    {
        var view = new WebView2();
        var window = new Window
        {
            Title = "mySmartWorkSpace – " + pluginId,
            Width = 1100,
            Height = 800,
            WindowStyle = WindowStyle.SingleBorderWindow,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = OffScreen,
            Top = OffScreen,
            Content = view,
        };
        var browser = new WebView2PluginBrowser(window, view);
        window.Closing += (_, e) =>
        {
            if (!browser._disposed)
            {
                e.Cancel = true; // the user closing the sign-in window only hides it
                browser.MoveOffScreen();
            }
        };
        try
        {
            window.Show();
            await view.EnsureCoreWebView2Async(environment).WaitAsync(ct);
        }
        catch
        {
            browser._disposed = true;
            window.Close();
            throw;
        }

        var core = view.CoreWebView2;
        core.SourceChanged += (_, _) => browser._currentUrl = core.Source;
        core.NavigationStarting += (_, _) => browser._navigation ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.NavigationCompleted += (_, e) =>
        {
            var pending = browser._navigation;
            browser._navigation = null;
            pending?.TrySetResult(e.IsSuccess);
        };
        return browser;
    }

    public Task NavigateAsync(string url, CancellationToken cancellationToken = default) => OnUi(async () =>
    {
        var core = RequireCore();
        var navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _navigation = navigation;
        core.Navigate(url);
        var finished = await Task.WhenAny(navigation.Task, Task.Delay(NavigationTimeout, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        if (finished != navigation.Task)
        {
            throw new TimeoutException(Core.Localization.Loc.T($"Die Seite wurde nicht innerhalb von {NavigationTimeout.TotalSeconds:0} Sekunden geladen.", $"The page did not load within {NavigationTimeout.TotalSeconds:0} seconds."));
        }

        return true;
    });

    public Task<string> RunScriptAsync(string functionBody, string argsJson = "{}", CancellationToken cancellationToken = default) => OnUi(async () =>
    {
        var core = RequireCore();
        var expression = $"(async (args) => {{\n{functionBody}\n}})({(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson)})";
        var raw = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
        {
            expression,
            awaitPromise = true,
            returnByValue = true,
            userGesture = true,
            timeout = ScriptTimeout.TotalMilliseconds,
        }));
        return WebView2Browser.ParseEvaluateResult(raw);
    });

    public async Task<PluginDownload> DownloadAsync(string url, CancellationToken cancellationToken = default)
    {
        var file = await BrowserDownloads.DownloadAsync(url, () => OnUi(async () =>
        {
            var core = RequireCore();
            return (await core.CallDevToolsProtocolMethodAsync("Network.getAllCookies", "{}"), core.Settings.UserAgent);
        }), MaxDownloadBytes, cancellationToken);
        return new PluginDownload(file.Url, file.FileName, file.ContentType, file.Content);
    }

    public Task ShowAsync(string? title = null, CancellationToken cancellationToken = default) => OnUi(() =>
    {
        RequireCore();
        if (title is not null)
        {
            _window.Title = title;
        }

        var area = SystemParameters.WorkArea;
        _window.Left = area.Left + Math.Max(0, (area.Width - _window.Width) / 2);
        _window.Top = area.Top + Math.Max(0, (area.Height - _window.Height) / 2);
        _window.ShowInTaskbar = true;
        _window.Activate();
        return Task.FromResult(true);
    });

    public Task HideAsync(CancellationToken cancellationToken = default) => OnUi(() =>
    {
        MoveOffScreen();
        return Task.FromResult(true);
    });

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await OnUi(() =>
        {
            _disposed = true;
            _window.Content = null;
            _view.Dispose();
            _window.Close();
            return Task.FromResult(true);
        });
    }

    private void MoveOffScreen()
    {
        _window.ShowInTaskbar = false;
        _window.Left = OffScreen;
        _window.Top = OffScreen;
    }

    private Microsoft.Web.WebView2.Core.CoreWebView2 RequireCore() =>
        _disposed ? throw new ObjectDisposedException(nameof(WebView2PluginBrowser)) : _view.CoreWebView2 ?? throw new InvalidOperationException(Core.Localization.Loc.T("Der Browser ist nicht bereit.", "The browser is not ready."));

    private Task<T> OnUi<T>(Func<Task<T>> action) =>
        _dispatcher.CheckAccess() ? action() : _dispatcher.InvokeAsync(action).Task.Unwrap();
}
