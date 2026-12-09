using System.IO;
using System.Windows;
using MySmartWorkSpace.App.Browser;
using MySmartWorkSpace.App.ViewModels;
using MySmartWorkSpace.Copilot;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.PluginHost;

namespace MySmartWorkSpace.App;

/// <summary>
/// Composition root. Command line:
/// <c>--smoke-test &lt;resultFile&gt;</c> starts the full UI incl. browser, writes "OK" (or the error) and exits.
/// Set MYSMARTWORKSPACE_DATA_DIR to use a different data folder (tests do this).
/// </summary>
public partial class App : Application
{
    private CopilotAgent? _agent;
    private MainViewModel? _viewModel;
    private WebView2Browser? _browser;
    private PluginManager? _plugins;
    private Render.WebView2RenderService? _renderService;
    private long _lastErrorDialog;
    private Sparky.SplashWindow? _splash;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        StartupTrace.Mark("OnStartup");
        var smokeResultFile = GetSmokeResultFile(e.Args);
        DispatcherUnhandledException += (_, args) =>
        {
            // Plugin and app errors end up in the plugin log too, so the cause can be found afterwards.
            _plugins?.Log.Write(MySmartWorkSpace.Plugins.PluginLogLevel.Error, "app", "Unhandled error in the user interface.", args.Exception);
            var now = Environment.TickCount64;
            if (now - _lastErrorDialog > 2000)
            {
                _lastErrorDialog = now;
                MessageBox.Show(args.Exception.Message, Loc.T("mySmartWorkSpace – unerwarteter Fehler", "mySmartWorkSpace – unexpected error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }

            args.Handled = true;
        };

        try
        {
            SingleInstance.Listen(() => Dispatcher.BeginInvoke(ShowMainWindow));
            if (e.Args.Contains("--sparky-gallery"))
            {
                MainWindow = new Sparky.SparkyGalleryWindow();
                MainWindow.Show();
                return;
            }

            var pngIndex = Array.IndexOf(e.Args, "--render-png");
            if (pngIndex >= 0 && pngIndex + 1 < e.Args.Length)
            {
                var size = pngIndex + 2 < e.Args.Length && int.TryParse(e.Args[pngIndex + 2], out var s) ? s : 1024;
                Sparky.SparkyStyle.WritePng(e.Args[pngIndex + 1], Sparky.SparkyStyle.Current, size);
                Shutdown(0);
                return;
            }

            var iconIndex = Array.IndexOf(e.Args, "--render-icon");
            if (iconIndex >= 0 && iconIndex + 1 < e.Args.Length)
            {
                Sparky.SparkyStyle.WriteIcon(e.Args[iconIndex + 1], Sparky.SparkyStyle.Current);
                Shutdown(0);
                return;
            }

            var splashIndex = Array.IndexOf(e.Args, "--render-splash");
            if (splashIndex >= 0 && splashIndex + 1 < e.Args.Length)
            {
                Sparky.SplashWindow.WriteNativeCard(e.Args[splashIndex + 1], Sparky.SparkyStyle.Current);
                Shutdown(0);
                return;
            }

            var layout = DataLayout.Default();
            var settings = new FileUserSettings(layout.SettingsFile);
            Loc.Language = settings.Language;
            var splash = Task.CompletedTask;
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (smokeResultFile is null)
            {
                _splash = new Sparky.SplashWindow(Sparky.SparkyStyle.Current, Loc.T("Version ", "Version ") + AppInfo.Version, continuesNativeSplash: EarlySplash.IsVisible);
                splash = _splash.RunAsync(ready.Task);
                // Back to the message loop so the splash is painted before the heavy work below blocks the UI thread.
                await Task.WhenAny(_splash.Rendered, Task.Delay(TimeSpan.FromSeconds(3)));
            }

            StartupTrace.Mark("Splash shown, starting heavy work");
            // Deleted knowledge stays recoverable in memory\.trash for 30 days.
            new FileKnowledgeBase(layout.Memory("allgemein")).PurgeTrash(TimeSpan.FromDays(30), DateTime.UtcNow);
            var window = new MainWindow();
            StartupTrace.Mark("MainWindow created");
            // The splash was created first and is therefore the MainWindow by default. With ShutdownMode OnMainWindowClose the app
            // would end as soon as the splash fades out while the plugins are still loading (slow cold start).
            MainWindow = window;
            _renderService = new Render.WebView2RenderService(Dispatcher);
            Render.RenderServices.Current = _renderService;
            _browser = new WebView2Browser(window.BrowserHost, settings);
            Directory.CreateDirectory(layout.SkillsDirectory);
            _plugins = new PluginManager(layout.PluginsDirectory, layout.PluginData, new FilePluginSettings(layout.PluginSettingsFile), new PluginLog(layout.PluginLogFile),
                Dispatcher, new WebView2PluginBrowserFactory(() => layout.BrowserProfile("allgemein"), Dispatcher), PluginSource());
            _plugins.Settings.IsDark = ThemeManager.IsDark;
            _plugins.Settings.Model = settings.Model;
            StartupTrace.Mark("Loading plugins");
            await _plugins.LoadAllAsync();
            StartupTrace.Mark("Plugins loaded");
            var skills = MySmartWorkSpace.Core.Skills.SkillRegistry.CreateDefault()
                .Add(ctx => new MySmartWorkSpace.Skills.Office.ExcelSkill(ctx.Browser))
                .Add(ctx => new MySmartWorkSpace.Core.Skills.ScriptSkillHost(ctx.Browser, [
                    layout.SkillsDirectory,
                    ctx.ProjectDirectory is null ? null : Path.Combine(ctx.ProjectDirectory, "skills"),
                ], learnRoot: layout.SkillsDirectory, approval: ctx.Approval))
                .AddPlugins(_plugins);
            _agent = new CopilotAgent(layout.CopilotDirectory, skills: skills);
            _viewModel = new MainViewModel(
                new FileProjectRepository(layout),
                new FileChatRepository(layout),
                new FileKnowledgeBaseFactory(layout),
                _agent,
                _browser,
                skillReview: new MySmartWorkSpace.Core.Skills.SkillReviewPolicy(),
                dialogs: new WpfDialogService(window),
                settings: settings,
                userFirstName: ViewModels.StartScreen.FirstName(ViewModels.StartScreen.WindowsDisplayName(), Environment.UserName));
            _viewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ViewModels.MainViewModel.SelectedModel))
                {
                    _plugins.Settings.Model = _viewModel.SelectedModel?.Id;
                }
            };
            window.Attach(_viewModel, _browser);
            window.AttachPlugins(_plugins, settings);
            window.Closing += OnMainWindowClosing;
            window.ContentRendered += (_, _) => StartupTrace.Mark("MainWindow painted");
            window.Show();
            StartupTrace.Mark("MainWindow shown");
            await _viewModel.InitializeAsync();
            StartupTrace.Mark("ViewModel initialized");
            if (smokeResultFile is null)
            {
                window.BrowserPlacementFile = Path.Combine(layout.Root, "browser-window.json");
                window.RestoreBrowserPlacement();
            }
            _ = _viewModel.CheckConnectionAsync();
            if (smokeResultFile is null || PluginSourceOverride() is not null)
            {
                _ = _plugins.RefreshCatalogAsync();
            }

            ready.TrySetResult();
            await splash;
            window.Activate();

            if (smokeResultFile is null)
            {
                await new Updates.UpdateService(new Updates.VelopackUpdateSource(), new Updates.WpfUpdatePrompt(window), TimeSpan.FromSeconds(10)).RunAsync();
            }

            if (smokeResultFile is not null)
            {
                var ok = _browser.CurrentUrl is not null && _viewModel.SelectedProject is not null;
                await File.WriteAllTextAsync(smokeResultFile, ok ? "OK" : "FAIL: browser or project not initialized");
                Shutdown(ok ? 0 : 1);
            }
        }
        catch (Exception ex)
        {
            // The splash is topmost and would cover the error dialog.
            EarlySplash.Close();
            _splash?.Close();
            if (smokeResultFile is not null)
            {
                await File.WriteAllTextAsync(smokeResultFile, "FAIL: " + ex);
                Shutdown(2);
                return;
            }

            MessageBox.Show(ex.ToString(), Loc.T("mySmartWorkSpace konnte nicht starten", "mySmartWorkSpace could not start"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>Another start of the app asked the running one to show itself (see <see cref="SingleInstance"/>). While loading or shutting down there is nothing to show.</summary>
    private void ShowMainWindow()
    {
        if (_closingStarted || MainWindow is not { IsVisible: true } window || window is Sparky.SplashWindow)
        {
            return;
        }

        if (window.WindowState == WindowState.Minimized)
        {
            SystemCommands.RestoreWindow(window);
        }

        window.Activate();
        // Activate alone may only flash the taskbar button; toggling Topmost brings the window to the front.
        window.Topmost = true;
        window.Topmost = false;
    }

    /// <summary>Plugin share set by MYSMARTWORKSPACE_PLUGIN_SOURCE (tests, other locations), or null.</summary>
    private static string? PluginSourceOverride()
    {
        var configured = Environment.GetEnvironmentVariable("MYSMARTWORKSPACE_PLUGIN_SOURCE");
        return string.IsNullOrWhiteSpace(configured) ? null : configured;
    }

    /// <summary>The plugin share: the override, else the "plugins" folder next to the app releases on the Rational share.</summary>
    private static string PluginSource() =>
        PluginSourceOverride() ?? Path.Combine(Updates.VelopackUpdateSource.DefaultShare, "plugins");

    protected override void OnExit(ExitEventArgs e)
    {
        // Normally everything was already shut down while the window closed (see OnMainWindowClosing); this covers the other ways to end the app.
        Task.Run(DisposeServicesAsync).Wait(TimeSpan.FromSeconds(10));
        _browser?.Dispose();
        base.OnExit(e);
    }

    private bool _servicesDisposed;
    private bool _closingStarted;
    private bool _closeAllowed;

    // Plugins clean up on the UI thread, so they are shut down before the message loop ends (blocking in OnExit would make them time out).
    private async void OnMainWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closeAllowed)
        {
            return;
        }

        e.Cancel = true;
        if (_closingStarted)
        {
            return;
        }

        _closingStarted = true;
        (sender as Window)?.Hide();
        try
        {
            await DisposeServicesAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
        {
            _plugins?.Log.Write(MySmartWorkSpace.Plugins.PluginLogLevel.Warning, "app", "Shutdown did not finish in time.", ex);
        }

        _closeAllowed = true;
        (sender as Window)?.Close();
    }

    private async Task DisposeServicesAsync()
    {
        if (_servicesDisposed)
        {
            return;
        }

        _servicesDisposed = true;
        Render.RenderServices.Current = null;
        _renderService?.Dispose();
        // Ensure the Copilot runtime flushes session state before the process ends.
        if (_viewModel is not null)
        {
            await _viewModel.DisposeAsync();
        }

        if (_plugins is not null)
        {
            await _plugins.ShutdownAsync();
        }

        if (_agent is not null)
        {
            await _agent.DisposeAsync();
        }
    }

    private static string? GetSmokeResultFile(string[] args)
    {
        var index = Array.IndexOf(args, "--smoke-test");
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}
