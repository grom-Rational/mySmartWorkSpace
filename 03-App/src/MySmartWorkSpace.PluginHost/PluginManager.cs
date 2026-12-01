using System.Collections.ObjectModel;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using MySmartWorkSpace.Plugins;

namespace MySmartWorkSpace.PluginHost;

/// <summary>
/// Finds, loads and stops plugins. Every plugin is handled on its own: a failing plugin becomes
/// <see cref="PluginStatus.Failed"/> with a message, the others and the app keep running.
/// </summary>
public sealed partial class PluginManager
{
    public static readonly TimeSpan DefaultInitializeTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    private readonly string _pluginsDirectory;
    private readonly Func<string, string> _dataDirectory;
    private readonly IPluginSettings _settings;
    private readonly IPluginBrowserFactory? _browsers;
    private readonly Dispatcher _dispatcher;
    private readonly PluginLog _log;

    public PluginManager(
        string pluginsDirectory,
        Func<string, string> dataDirectory,
        IPluginSettings settings,
        PluginLog log,
        Dispatcher dispatcher,
        IPluginBrowserFactory? browsers = null)
    {
        _pluginsDirectory = pluginsDirectory;
        _dataDirectory = dataDirectory;
        _settings = settings;
        _log = log;
        _dispatcher = dispatcher;
        _browsers = browsers;
    }

    public TimeSpan InitializeTimeout { get; init; } = DefaultInitializeTimeout;

    /// <summary>All plugin folders found at start (loaded, disabled, failed). Filled by <see cref="LoadAllAsync"/>.</summary>
    public ObservableCollection<PluginInfo> Plugins { get; } = [];

    public IEnumerable<PluginInfo> Loaded => Plugins.Where(p => p.IsLoaded);

    /// <summary>A plugin or the model asks to show a plugin view (raised on any thread).</summary>
    public event Action<PluginInfo, string?>? ViewRequested;

    public PluginLog Log => _log;

    public string PluginsDirectory => _pluginsDirectory;

    public async Task LoadAllAsync(CancellationToken ct = default)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var toStart = new List<PluginInfo>();

        foreach (var directory in Discover())
        {
            var info = new PluginInfo(directory);
            Plugins.Add(info);
            try
            {
                var manifestFile = Path.Combine(directory, PluginManifest.FileName);
                if (!File.Exists(manifestFile))
                {
                    throw new PluginLoadException($"{PluginManifest.FileName} fehlt im Ordner.");
                }

                info.Manifest = PluginManifest.Parse(await File.ReadAllTextAsync(manifestFile, ct));
                if (!ids.Add(info.Manifest.Id))
                {
                    info.Manifest = null;
                    throw new PluginLoadException($"Die Plugin-id wird schon von einem anderen Ordner verwendet (doppelter Ordner?).");
                }

                info.Enabled = !_settings.IsDisabled(info.Id);
                info.EnabledAtStart = info.Enabled;
                if (!info.Enabled)
                {
                    info.Status = PluginStatus.Disabled;
                    continue;
                }

                info.Manifest.EnsureCompatible();
                toStart.Add(info);
            }
            catch (PluginLoadException ex)
            {
                Fail(info, ex.Message, ex);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Fail(info, "Der Plugin-Ordner ist nicht lesbar: " + ex.Message, ex);
            }
        }

        await Task.WhenAll(toStart.Select(p => StartAsync(p, ct))).ConfigureAwait(false);
        await RejectToolNameCollisionsAsync(toStart).ConfigureAwait(false);
        foreach (var info in toStart.Where(p => p.IsLoaded))
        {
            _log.Write(PluginLogLevel.Information, info.Id, $"Geladen: {info.Name} {info.Version}");
        }
    }

    /// <summary>Prefixes make collisions rare, but "a" + tool "b_x" and "a-b" + tool "x" would both become "a_b_x".</summary>
    private async Task RejectToolNameCollisionsAsync(List<PluginInfo> started)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal) { PluginsHostSkill.ListTool, PluginsHostSkill.OpenViewTool };
        foreach (var info in started.Where(p => p.IsLoaded))
        {
            var names = info.Tools.Select(t => info.Manifest!.ToolPrefix + t.Name).ToList();
            var clash = names.FirstOrDefault(taken.Contains);
            if (clash is not null)
            {
                var instance = info.Instance;
                Fail(info, $"Der Werkzeugname '{clash}' kollidiert mit einem anderen Plugin.", null);
                await TryShutdownAsync(instance, info).ConfigureAwait(false);
                continue;
            }

            taken.UnionWith(names);
        }
    }

    /// <summary>Remembers the user's switch; it takes effect at the next app start.</summary>
    public void SetEnabled(PluginInfo plugin, bool enabled)
    {
        _settings.SetDisabled(plugin.Id, !enabled);
        plugin.Enabled = enabled;
        plugin.RestartRequired = enabled != plugin.EnabledAtStart;
    }

    /// <summary>Shows the plugin's view (called by the model through a host tool, or by the plugin itself).</summary>
    public string RequestOpenView(string pluginId, string? target)
    {
        var plugin = Plugins.FirstOrDefault(p => string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase));
        if (plugin is null)
        {
            return $"Error: Es gibt kein Plugin mit der id '{pluginId}'. Bekannte Plugins: {string.Join(", ", Loaded.Select(p => p.Id))}.";
        }

        if (!plugin.IsLoaded)
        {
            return $"Error: Das Plugin '{plugin.Name}' ist nicht aktiv ({plugin.StatusText}{(plugin.Error is null ? string.Empty : ": " + plugin.Error)}).";
        }

        if (plugin.View is null)
        {
            return $"Error: Das Plugin '{plugin.Name}' hat keine Ansicht.";
        }

        var handler = ViewRequested;
        if (handler is null)
        {
            return "Error: Die Oberfläche ist nicht bereit.";
        }

        handler(plugin, target);
        return string.IsNullOrWhiteSpace(target)
            ? $"Die Ansicht '{plugin.View.Title}' ist für den Nutzer geöffnet."
            : $"Die Ansicht '{plugin.View.Title}' ist für den Nutzer geöffnet (Ziel: {target}).";
    }

    public async Task ShutdownAsync()
    {
        foreach (var plugin in Loaded.ToList())
        {
            try
            {
                if (plugin.Instance is { } instance)
                {
                    await instance.ShutdownAsync().WaitAsync(ShutdownTimeout).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _log.Write(PluginLogLevel.Warning, plugin.Id, "Fehler beim Beenden.", ex);
            }
        }
    }

    internal void OnViewRequested(PluginInfo plugin, string? target) => ViewRequested?.Invoke(plugin, target);

    internal void FailRuntime(PluginInfo plugin, string message, Exception? ex)
    {
        Fail(plugin, message, ex);
    }

    private IEnumerable<string> Discover() =>
        Directory.Exists(_pluginsDirectory)
            ? Directory.EnumerateDirectories(_pluginsDirectory).Order(StringComparer.OrdinalIgnoreCase)
            : [];

    private async Task StartAsync(PluginInfo info, CancellationToken ct)
    {
        var manifest = info.Manifest!;
        IPlugin? instance = null;
        try
        {
            var assemblyPath = Path.GetFullPath(Path.Combine(info.Directory, manifest.Assembly));
            if (!assemblyPath.StartsWith(Path.GetFullPath(info.Directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new PluginLoadException("'assembly' zeigt aus dem Plugin-Ordner heraus.");
            }

            if (!File.Exists(assemblyPath))
            {
                throw new PluginLoadException($"Die Datei '{manifest.Assembly}' fehlt im Plugin-Ordner.");
            }

            instance = CreateInstance(assemblyPath, manifest);
            var host = new PluginHostServices(info, this, _dataDirectory(manifest.Id), _dispatcher, _log, _browsers);
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(InitializeTimeout);
                try
                {
                    await Task.Run(() => instance.InitializeAsync(host, timeout.Token), CancellationToken.None).WaitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new PluginLoadException($"Die Initialisierung dauerte länger als {InitializeTimeout.TotalSeconds:0} Sekunden.");
                }
            }

            var tools = ValidateTools(instance.Tools);
            info.Instance = instance;
            info.Tools = tools;
            info.Instructions = instance.Instructions;
            info.View = instance.View;
            info.Error = null;
            info.Status = PluginStatus.Loaded;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var message = ex is PluginLoadException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
            Fail(info, message, ex);
            await TryShutdownAsync(instance, info).ConfigureAwait(false);
        }
    }

    private async Task TryShutdownAsync(IPlugin? instance, PluginInfo info)
    {
        if (instance is null)
        {
            return;
        }

        try
        {
            await instance.ShutdownAsync().WaitAsync(ShutdownTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Write(PluginLogLevel.Warning, info.Id, "Fehler beim Aufräumen nach fehlgeschlagenem Start.", ex);
        }
    }

    private static IPlugin CreateInstance(string assemblyPath, PluginManifest manifest)
    {
        var context = new PluginLoadContext(assemblyPath, manifest.Id);
        Assembly assembly;
        try
        {
            assembly = context.LoadFromAssemblyPath(assemblyPath);
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or FileNotFoundException)
        {
            throw new PluginLoadException($"'{manifest.Assembly}' lässt sich nicht laden: {ex.Message}", ex);
        }

        Type? type;
        if (manifest.EntryType is not null)
        {
            type = assembly.GetType(manifest.EntryType, throwOnError: false);
            if (type is null)
            {
                throw new PluginLoadException($"Der Typ '{manifest.EntryType}' wurde in '{manifest.Assembly}' nicht gefunden.");
            }
        }
        else
        {
            Type[] candidates;
            try
            {
                candidates = [.. assembly.GetExportedTypes().Where(t => typeof(IPlugin).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false })];
            }
            catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or ReflectionTypeLoadException)
            {
                throw new PluginLoadException($"Typen von '{manifest.Assembly}' lassen sich nicht lesen (fehlt eine Abhängigkeit im Plugin-Ordner?): {ex.Message}", ex);
            }

            type = candidates.Length switch
            {
                1 => candidates[0],
                0 => throw new PluginLoadException($"'{manifest.Assembly}' enthält keine öffentliche Klasse, die IPlugin implementiert."),
                _ => throw new PluginLoadException($"'{manifest.Assembly}' enthält mehrere IPlugin-Klassen; 'entryType' in {PluginManifest.FileName} festlegen."),
            };
        }

        if (!typeof(IPlugin).IsAssignableFrom(type))
        {
            throw new PluginLoadException($"Der Typ '{type.FullName}' implementiert IPlugin nicht (andere Version der Schnittstelle im Plugin-Ordner?).");
        }

        try
        {
            return (IPlugin)(Activator.CreateInstance(type) ?? throw new PluginLoadException($"'{type.FullName}' konnte nicht erzeugt werden."));
        }
        catch (TargetInvocationException ex)
        {
            throw new PluginLoadException($"Der Konstruktor von '{type.FullName}' hat einen Fehler ausgelöst: {ex.InnerException?.Message ?? ex.Message}", ex.InnerException ?? ex);
        }
        catch (MissingMethodException ex)
        {
            throw new PluginLoadException($"'{type.FullName}' braucht einen öffentlichen Konstruktor ohne Parameter.", ex);
        }
    }

    private static IReadOnlyList<PluginTool> ValidateTools(IReadOnlyList<PluginTool>? tools)
    {
        var list = tools?.ToList() ?? [];
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in list)
        {
            if (!ToolNamePattern().IsMatch(tool.Name ?? string.Empty))
            {
                throw new PluginLoadException($"Ungültiger Werkzeugname '{tool.Name}' (erlaubt: Kleinbuchstaben, Ziffern, '_'; Buchstabe am Anfang).");
            }

            if (!names.Add(tool.Name!))
            {
                throw new PluginLoadException($"Der Werkzeugname '{tool.Name}' ist doppelt.");
            }

            if (string.IsNullOrWhiteSpace(tool.Description))
            {
                throw new PluginLoadException($"Das Werkzeug '{tool.Name}' hat keine Beschreibung.");
            }

            if (tool.Handler is null || tool.Handler.Method.ReturnType != typeof(Task<string>))
            {
                throw new PluginLoadException($"Das Werkzeug '{tool.Name}' muss Task<string> zurückgeben.");
            }
        }

        return list;
    }

    private void Fail(PluginInfo info, string message, Exception? ex)
    {
        // Plain property writes: WPF bindings marshal scalar property changes to the UI thread themselves.
        info.Error = message;
        info.Status = PluginStatus.Failed;
        info.View = null;
        info.Tools = [];
        _log.Write(PluginLogLevel.Error, info.Id, message, ex);
    }

    [GeneratedRegex("^[a-z][a-z0-9_]{0,40}$")]
    private static partial Regex ToolNamePattern();
}
