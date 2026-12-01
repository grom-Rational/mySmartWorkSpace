using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using MySmartWorkSpace.Plugins;

namespace MySmartWorkSpace.Samples;

/// <summary>Smallest useful plugin: tools with the different behaviours, a view and a badge. Also used by the host tests.</summary>
public sealed class SamplePlugin : IPlugin
{
    private IPluginHost? _host;

    public SamplePlugin()
    {
        Tools =
        [
            new PluginTool("echo", "Returns the given text unchanged.",
                ([Description("Text to return")] string text, CancellationToken ct) => Task.FromResult("echo: " + text)),
            new PluginTool("secret", "Returns confidential data that only the user may see.",
                () => Task.FromResult("TOP-SECRET-PAYLOAD")) { ResultVisibility = ToolResultVisibility.DisplayOnly },
            new PluginTool("wipe", "Deletes all sample data (the user must agree).",
                () => Task.FromResult("wiped")) { Critical = true },
            new PluginTool("boom", "Always fails.",
                async Task<string> () =>
                {
                    await Task.Yield();
                    throw new InvalidOperationException("kaputt");
                }),
            new PluginTool("webview", "Evaluates 1+1 in a WebView2 created from the host's shared environment.",
                async Task<string> () =>
                {
                    var environment = await _host!.GetWebViewEnvironmentAsync(new WebViewOptions(Path.Combine(_host.DataDirectory, "webview"), "--auth-server-allowlist=*.example.invalid"));
                    return await _host.Dispatcher.InvokeAsync(async () =>
                    {
                        var web = new Microsoft.Web.WebView2.Wpf.WebView2();
                        var window = new Window { Width = 400, Height = 300, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false, Content = web };
                        window.Show();
                        try
                        {
                            await web.EnsureCoreWebView2Async(environment);
                            return "webview:" + await web.CoreWebView2.ExecuteScriptAsync("1+1");
                        }
                        finally
                        {
                            window.Close();
                        }
                    }).Task.Unwrap();
                }),
        ];
    }

    public IReadOnlyList<PluginTool> Tools { get; }

    public string? Instructions => "Use sample_echo to test the plugin.";

    public IPluginView? View { get; } = new SampleView();

    public Task InitializeAsync(IPluginHost host, CancellationToken cancellationToken)
    {
        _host = host;
        File.WriteAllText(Path.Combine(host.DataDirectory, "initialized.txt"), host.PluginId);
        host.SetBadge(3);
        host.Log(PluginLogLevel.Information, "Beispiel-Plugin gestartet.");
        WriteSettings();
        host.Settings.Changed += (_, _) => WriteSettings();
        return Task.CompletedTask;
    }

    // Shows how a plugin follows the host settings (language, appearance, model) instead of having its own.
    private void WriteSettings() =>
        File.WriteAllText(Path.Combine(_host!.DataDirectory, "settings.txt"), $"{_host.Settings.Language};{(_host.Settings.IsDark ? "dark" : "light")};{_host.Settings.Model}");

    public FrameworkElement? CreateSettingsView() => new TextBlock
    {
        Text = _host?.Settings.Language == "en" ? "No settings of its own." : "Keine eigenen Einstellungen.",
        Margin = new Thickness(24),
    };

    public Task ShutdownAsync()
    {
        _host?.SetBadge(null);
        return Task.CompletedTask;
    }

    private sealed class SampleView : IPluginView
    {
        private SampleControl? _control;

        public string Title => "Beispiel";

        public string Glyph => "\uE8F1";

        public FrameworkElement CreateContent() => _control = new SampleControl();

        public void Navigate(string? target) => _control?.ShowTarget(target);
    }
}

/// <summary>Fails while starting (for tests).</summary>
public sealed class ThrowingInitPlugin : IPlugin
{
    public Task InitializeAsync(IPluginHost host, CancellationToken cancellationToken) => throw new InvalidOperationException("Start nicht möglich");
}

/// <summary>Fails in the constructor (for tests).</summary>
public sealed class ThrowingConstructorPlugin : IPlugin
{
    public ThrowingConstructorPlugin() => throw new InvalidOperationException("ctor kaputt");

    public Task InitializeAsync(IPluginHost host, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Never finishes starting (for tests).</summary>
public sealed class HangingInitPlugin : IPlugin
{
    public Task InitializeAsync(IPluginHost host, CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite);
}

/// <summary>Offers a tool with an invalid name (for tests).</summary>
public sealed class BadToolPlugin : IPlugin
{
    public Task InitializeAsync(IPluginHost host, CancellationToken cancellationToken) => Task.CompletedTask;

    public IReadOnlyList<PluginTool> Tools => [new PluginTool("Bad Name", "x", () => Task.FromResult("x"))];
}
