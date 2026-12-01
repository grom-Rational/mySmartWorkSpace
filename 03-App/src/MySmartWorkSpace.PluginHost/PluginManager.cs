using System.Collections.ObjectModel;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using MySmartWorkSpace.Core.Localization;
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
        IPluginBrowserFactory? browsers = null,
        string? catalogSource = null)
    {
        _pluginsDirectory = pluginsDirectory;
        _dataDirectory = dataDirectory;
        _settings = settings;
        _log = log;
        _dispatcher = dispatcher;
        _browsers = browsers;
        Store = new PluginStore(pluginsDirectory, catalogSource, log);
        Settings.HandlerFailed = ex => _log.Write(PluginLogLevel.Warning, "host", "A plugin failed while handling a settings change.", ex);
        Settings.Changed += (_, _) =>
        {
            foreach (var plugin in Plugins)
            {
                plugin.RefreshTexts();
            }

            foreach (var entry in Available)
            {
                entry.RefreshTexts();
            }
        };
    }

    public TimeSpan InitializeTimeout { get; init; } = DefaultInitializeTimeout;

    /// <summary>All plugin folders found at start (loaded, disabled, failed). Filled by <see cref="LoadAllAsync"/>.</summary>
    public ObservableCollection<PluginInfo> Plugins { get; } = [];

    public IEnumerable<PluginInfo> Loaded => Plugins.Where(p => p.IsLoaded);

    /// <summary>A plugin or the model asks to show a plugin view (raised on any thread).</summary>
    public event Action<PluginInfo, string?>? ViewRequested;

    public PluginLog Log => _log;

    /// <summary>Host settings handed to plugins (language, appearance, model). The app keeps <see cref="HostSettings.IsDark"/> and <see cref="HostSettings.Model"/> up to date.</summary>
    public HostSettings Settings { get; } = new();

    public string PluginsDirectory => _pluginsDirectory;

    public async Task LoadAllAsync(CancellationToken ct = default)
    {
        // Prepared installations are swapped in first: no plugin DLL is loaded (and locked) yet.
        // The caller's context is kept (no ConfigureAwait(false)): plugins are still created where they were before.
        await Task.Run(Store.ApplyPendingChanges, CancellationToken.None);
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
                    throw new PluginLoadException(Loc.T($"{PluginManifest.FileName} fehlt im Ordner.", $"{PluginManifest.FileName} is missing in the folder."));
                }

                info.Manifest = PluginManifest.Parse(await File.ReadAllTextAsync(manifestFile, ct));
                if (!ids.Add(info.Manifest.Id))
                {
                    info.Manifest = null;
                    throw new PluginLoadException(Loc.T("Die Plugin-id wird schon von einem anderen Ordner verwendet (doppelter Ordner?).", "The plugin id is already used by another folder (duplicate folder?)."));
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
                Fail(info, Loc.T("Der Plugin-Ordner ist nicht lesbar: ", "The plugin folder is not readable: ") + ex.Message, ex);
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
                Fail(info, Loc.T($"Der Werkzeugname '{clash}' kollidiert mit einem anderen Plugin.", $"The tool name '{clash}' collides with another plugin."), null);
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
            return $"Error: There is no plugin with the id '{pluginId}'. Known plugins: {string.Join(", ", Loaded.Select(p => p.Id))}.";
        }

        if (!plugin.IsLoaded)
        {
            return $"Error: The plugin '{plugin.Name}' is not active ({plugin.StatusText}{(plugin.Error is null ? string.Empty : ": " + plugin.Error)}).";
        }

        if (plugin.View is null)
        {
            return $"Error: The plugin '{plugin.Name}' has no view.";
        }

        var handler = ViewRequested;
        if (handler is null)
        {
            return "Error: The user interface is not ready.";
        }

        handler(plugin, target);
        return string.IsNullOrWhiteSpace(target)
            ? $"The view '{plugin.View.Title}' is now open for the user."
            : $"The view '{plugin.View.Title}' is now open for the user (target: {target}).";
    }

    public async Task ShutdownAsync()
    {
        Settings.Dispose();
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
            ? Directory.EnumerateDirectories(_pluginsDirectory).Where(d => !Path.GetFileName(d).StartsWith('.')).Order(StringComparer.OrdinalIgnoreCase)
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
                throw new PluginLoadException(Loc.T("'assembly' zeigt aus dem Plugin-Ordner heraus.", "'assembly' points outside the plugin folder."));
            }

            if (!File.Exists(assemblyPath))
            {
                throw new PluginLoadException(Loc.T($"Die Datei '{manifest.Assembly}' fehlt im Plugin-Ordner.", $"The file '{manifest.Assembly}' is missing in the plugin folder."));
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
                    throw new PluginLoadException(Loc.T($"Die Initialisierung dauerte länger als {InitializeTimeout.TotalSeconds:0} Sekunden.", $"Initialization took longer than {InitializeTimeout.TotalSeconds:0} seconds."));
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
            throw new PluginLoadException(Loc.T($"'{manifest.Assembly}' lässt sich nicht laden: {ex.Message}", $"'{manifest.Assembly}' cannot be loaded: {ex.Message}"), ex);
        }

        Type? type;
        if (manifest.EntryType is not null)
        {
            type = assembly.GetType(manifest.EntryType, throwOnError: false);
            if (type is null)
            {
                throw new PluginLoadException(Loc.T($"Der Typ '{manifest.EntryType}' wurde in '{manifest.Assembly}' nicht gefunden.", $"The type '{manifest.EntryType}' was not found in '{manifest.Assembly}'."));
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
                throw new PluginLoadException(Loc.T($"Typen von '{manifest.Assembly}' lassen sich nicht lesen (fehlt eine Abhängigkeit im Plugin-Ordner?): {ex.Message}", $"The types of '{manifest.Assembly}' cannot be read (is a dependency missing in the plugin folder?): {ex.Message}"), ex);
            }

            type = candidates.Length switch
            {
                1 => candidates[0],
                0 => throw new PluginLoadException(Loc.T($"'{manifest.Assembly}' enthält keine öffentliche Klasse, die IPlugin implementiert.", $"'{manifest.Assembly}' contains no public class that implements IPlugin.")),
                _ => throw new PluginLoadException(Loc.T($"'{manifest.Assembly}' enthält mehrere IPlugin-Klassen; 'entryType' in {PluginManifest.FileName} festlegen.", $"'{manifest.Assembly}' contains several IPlugin classes; set 'entryType' in {PluginManifest.FileName}.")),
            };
        }

        if (!typeof(IPlugin).IsAssignableFrom(type))
        {
            throw new PluginLoadException(Loc.T($"Der Typ '{type.FullName}' implementiert IPlugin nicht (andere Version der Schnittstelle im Plugin-Ordner?).", $"The type '{type.FullName}' does not implement IPlugin (another version of the interface in the plugin folder?)."));
        }

        try
        {
            return (IPlugin)(Activator.CreateInstance(type) ?? throw new PluginLoadException(Loc.T($"'{type.FullName}' konnte nicht erzeugt werden.", $"'{type.FullName}' could not be created.")));
        }
        catch (TargetInvocationException ex)
        {
            throw new PluginLoadException(Loc.T($"Der Konstruktor von '{type.FullName}' hat einen Fehler ausgelöst: {ex.InnerException?.Message ?? ex.Message}", $"The constructor of '{type.FullName}' failed: {ex.InnerException?.Message ?? ex.Message}"), ex.InnerException ?? ex);
        }
        catch (MissingMethodException ex)
        {
            throw new PluginLoadException(Loc.T($"'{type.FullName}' braucht einen öffentlichen Konstruktor ohne Parameter.", $"'{type.FullName}' needs a public constructor without parameters."), ex);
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
                throw new PluginLoadException(Loc.T($"Ungültiger Werkzeugname '{tool.Name}' (erlaubt: Kleinbuchstaben, Ziffern, '_'; Buchstabe am Anfang).", $"Invalid tool name '{tool.Name}' (allowed: lowercase letters, digits, '_'; starting with a letter)."));
            }

            if (!names.Add(tool.Name!))
            {
                throw new PluginLoadException(Loc.T($"Der Werkzeugname '{tool.Name}' ist doppelt.", $"The tool name '{tool.Name}' is used twice."));
            }

            if (string.IsNullOrWhiteSpace(tool.Description))
            {
                throw new PluginLoadException(Loc.T($"Das Werkzeug '{tool.Name}' hat keine Beschreibung.", $"The tool '{tool.Name}' has no description."));
            }

            if (tool.Handler is null || tool.Handler.Method.ReturnType != typeof(Task<string>))
            {
                throw new PluginLoadException(Loc.T($"Das Werkzeug '{tool.Name}' muss Task<string> zurückgeben.", $"The tool '{tool.Name}' must return Task<string>."));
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
