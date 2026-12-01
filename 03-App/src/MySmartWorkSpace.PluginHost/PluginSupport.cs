using System.Text.Json;
using MySmartWorkSpace.Plugins;

namespace MySmartWorkSpace.PluginHost;

/// <summary>Host log for plugin loading and plugin messages. Never throws.</summary>
public sealed class PluginLog(string file)
{
    private const long MaxBytes = 1024 * 1024;
    private readonly object _gate = new();

    public string File { get; } = file;

    public void Write(PluginLogLevel level, string pluginId, string message, Exception? exception = null)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(File))!);
                var info = new FileInfo(File);
                if (info.Exists && info.Length > MaxBytes)
                {
                    System.IO.File.Move(File, File + ".old", overwrite: true);
                }

                var text = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {level,-11} [{pluginId}] {message}";
                if (exception is not null)
                {
                    text += Environment.NewLine + exception;
                }

                System.IO.File.AppendAllText(File, text + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // logging must never break the app
        }
    }
}

/// <summary>Which plugins the user switched off.</summary>
public interface IPluginSettings
{
    bool IsDisabled(string pluginId);

    void SetDisabled(string pluginId, bool disabled);
}

/// <summary>Stores the switched-off plugins in <c>plugins.json</c>: <c>{ "disabled": ["id", ...] }</c>.</summary>
public sealed class FilePluginSettings(string file) : IPluginSettings
{
    private readonly object _gate = new();

    public bool IsDisabled(string pluginId)
    {
        lock (_gate)
        {
            return Read().Contains(pluginId, StringComparer.OrdinalIgnoreCase);
        }
    }

    public void SetDisabled(string pluginId, bool disabled)
    {
        lock (_gate)
        {
            var set = Read().Where(i => !string.Equals(i, pluginId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (disabled)
            {
                set.Add(pluginId);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            var temp = file + ".tmp";
            System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(new Stored { Disabled = [.. set.Order(StringComparer.OrdinalIgnoreCase)] }, new JsonSerializerOptions { WriteIndented = true }));
            System.IO.File.Move(temp, file, overwrite: true);
        }
    }

    private List<string> Read()
    {
        try
        {
            return System.IO.File.Exists(file) ? JsonSerializer.Deserialize<Stored>(System.IO.File.ReadAllText(file))?.Disabled ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return [];
        }
    }

    private sealed class Stored
    {
        public List<string> Disabled { get; set; } = [];
    }
}

/// <summary>Creates the WebView2 environments and invisible browsers plugins ask for (implemented by the app on top of WebView2).</summary>
public interface IPluginBrowserFactory
{
    Task<IPluginBrowser> CreateAsync(string pluginId, WebViewOptions? options, CancellationToken cancellationToken);

    Task<Microsoft.Web.WebView2.Core.CoreWebView2Environment> GetEnvironmentAsync(string pluginId, WebViewOptions? options, CancellationToken cancellationToken);
}
