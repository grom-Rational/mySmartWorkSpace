using System.Windows.Threading;
using MySmartWorkSpace.Plugins;

namespace MySmartWorkSpace.PluginHost;

/// <summary>The host services of one plugin.</summary>
internal sealed class PluginHostServices : IPluginHost
{
    private readonly PluginInfo _info;
    private readonly PluginManager _manager;
    private readonly PluginLog _log;
    private readonly IPluginBrowserFactory? _browsers;

    public PluginHostServices(PluginInfo info, PluginManager manager, string dataDirectory, Dispatcher dispatcher, PluginLog log, IPluginBrowserFactory? browsers)
    {
        _info = info;
        _manager = manager;
        _log = log;
        _browsers = browsers;
        DataDirectory = dataDirectory;
        Dispatcher = dispatcher;
        Directory.CreateDirectory(dataDirectory);
    }

    public string PluginId => _info.Id;

    public IPluginHostSettings Settings => _manager.Settings;

    public string DataDirectory { get; }

    public Dispatcher Dispatcher { get; }

    public void Log(PluginLogLevel level, string message, Exception? exception = null) => _log.Write(level, PluginId, message, exception);

    public void SetBadge(int? count) => _info.Badge = count;

    public void OpenView(string? target = null) => _manager.OnViewRequested(_info, target);

    public Task<IPluginBrowser> CreateBackgroundBrowserAsync(WebViewOptions? options = null, CancellationToken cancellationToken = default) =>
        _browsers is null
            ? throw new NotSupportedException("This app does not provide background browsers.")
            : _browsers.CreateAsync(PluginId, options, cancellationToken);

    public Task<Microsoft.Web.WebView2.Core.CoreWebView2Environment> GetWebViewEnvironmentAsync(WebViewOptions? options = null, CancellationToken cancellationToken = default) =>
        _browsers is null
            ? throw new NotSupportedException("This app does not provide WebView2 environments.")
            : _browsers.GetEnvironmentAsync(PluginId, options, cancellationToken);
}
