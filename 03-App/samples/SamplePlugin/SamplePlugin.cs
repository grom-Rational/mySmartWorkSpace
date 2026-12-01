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
        return Task.CompletedTask;
    }

    public FrameworkElement? CreateSettingsView() => new TextBlock { Text = "Keine Einstellungen." };

    public Task ShutdownAsync()
    {
        _host?.SetBadge(null);
        return Task.CompletedTask;
    }

    private sealed class SampleView : IPluginView
    {
        private TextBlock? _text;

        public string Title => "Beispiel";

        public string Glyph => "\uE8F1";

        public FrameworkElement CreateContent() => _text = new TextBlock { Text = "Beispiel-Ansicht", Margin = new Thickness(24) };

        public void Navigate(string? target) => _text!.Text = "Ziel: " + target;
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
