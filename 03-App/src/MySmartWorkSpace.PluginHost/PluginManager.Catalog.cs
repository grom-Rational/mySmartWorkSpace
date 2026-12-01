using System.Collections.ObjectModel;
using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.PluginHost;

public enum CatalogStatus
{
    /// <summary>No plugin share is configured.</summary>
    NotConfigured,

    NotChecked,

    Checking,

    Ready,

    /// <summary>The share cannot be read (offline, no VPN, no rights).</summary>
    Unreachable,
}

/// <summary>The plugin catalog on the share: what can be installed, which installed plugin has an update, and the pending changes.</summary>
public sealed partial class PluginManager
{
    public static readonly TimeSpan CatalogTimeout = PluginStore.DefaultScanTimeout;

    private readonly HashSet<string> _pendingInstalls = new(StringComparer.OrdinalIgnoreCase);
    private CatalogStatus? _catalogStatus;

    /// <summary>Share and staging area.</summary>
    public PluginStore Store { get; }

    /// <summary>Plugins on the share that are not installed.</summary>
    public ObservableCollection<CatalogEntry> Available { get; } = [];

    public CatalogStatus CatalogStatus => _catalogStatus ?? (Store.SourceDirectory is null ? CatalogStatus.NotConfigured : CatalogStatus.NotChecked);

    /// <summary>A new plugin or an update can be installed (the hint at the settings button).</summary>
    public bool HasNews => Available.Any(e => e.CanInstall) || Plugins.Any(p => p.CanUpdate);

    /// <summary>An install, update or removal was prepared; the app has to be restarted to apply it.</summary>
    public bool RestartPending => _pendingInstalls.Count > 0 || Plugins.Any(p => p.UpdatePending || p.RemovalPending);

    /// <summary>The catalog state changed (raised on the thread that made the change; the app calls the methods from the UI thread).</summary>
    public event EventHandler? CatalogChanged;

    /// <summary>Reads the share (in the background, with a time limit) and updates <see cref="Available"/> and the updates of installed plugins. Call from the UI thread.</summary>
    public async Task RefreshCatalogAsync(CancellationToken ct = default)
    {
        if (Store.SourceDirectory is null)
        {
            SetCatalogStatus(CatalogStatus.NotConfigured);
            return;
        }

        if (_catalogStatus == CatalogStatus.Checking)
        {
            return;
        }

        SetCatalogStatus(CatalogStatus.Checking);
        IReadOnlyList<CatalogEntry>? entries;
        try
        {
            entries = await Store.ScanAsync(CatalogTimeout, ct);
        }
        catch (OperationCanceledException)
        {
            SetCatalogStatus(CatalogStatus.NotChecked);
            throw;
        }

        ApplyCatalog(entries);
    }

    private void ApplyCatalog(IReadOnlyList<CatalogEntry>? entries)
    {
        Available.Clear();
        if (entries is null)
        {
            foreach (var plugin in Plugins.Where(p => !p.UpdatePending))
            {
                plugin.AvailableUpdate = null;
            }

            SetCatalogStatus(CatalogStatus.Unreachable);
            return;
        }

        var byId = entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        foreach (var plugin in Plugins.Where(p => !p.UpdatePending))
        {
            plugin.AvailableUpdate = byId.TryGetValue(plugin.Id, out var entry) && IsNewerThanInstalled(entry, plugin) ? entry : null;
        }

        var installed = Plugins.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in entries.Where(e => !installed.Contains(e.Id)))
        {
            entry.Pending = _pendingInstalls.Contains(entry.Id);
            Available.Add(entry);
        }

        SetCatalogStatus(CatalogStatus.Ready);
    }

    /// <summary>An unreadable plugin (no manifest) counts as outdated, so the share's copy repairs it.</summary>
    private static bool IsNewerThanInstalled(CatalogEntry entry, PluginInfo plugin) =>
        plugin.Manifest is null || !PluginStore.TryParseVersion(plugin.Manifest.Version, out var installed) || entry.Version > installed;

    private void SetCatalogStatus(CatalogStatus status)
    {
        _catalogStatus = status;
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Prepares the installation of a plugin from the share; it is active after the next app start. Throws <see cref="PluginLoadException"/> with a readable message.</summary>
    public async Task InstallAsync(CatalogEntry entry, CancellationToken ct = default)
    {
        if (!entry.Compatible)
        {
            throw new PluginLoadException(Loc.T("Das Plugin benötigt eine neuere App-Version.", "The plugin needs a newer app version."));
        }

        entry.IsBusy = true;
        try
        {
            // Progress<T> reports on the caller's context (the UI thread in the app), so bindings can use it directly.
            await Store.StageInstallAsync(entry, entry.Id, new Progress<double>(value => entry.Progress = value), ct);
        }
        finally
        {
            entry.IsBusy = false;
        }

        _pendingInstalls.Add(entry.Id);
        entry.Pending = true;
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Prepares the update of an installed plugin to the version on the share; it is active after the next app start.</summary>
    public async Task UpdateAsync(PluginInfo plugin, CancellationToken ct = default)
    {
        if (plugin.AvailableUpdate is not { Compatible: true } entry || plugin.IsDev)
        {
            throw new PluginLoadException(Loc.T("Für dieses Plugin gibt es kein Update.", "There is no update for this plugin."));
        }

        plugin.IsBusy = true;
        try
        {
            await Store.StageInstallAsync(entry, plugin.FolderName, new Progress<double>(value => plugin.Progress = value), ct);
        }
        finally
        {
            plugin.IsBusy = false;
        }

        plugin.UpdatePending = true;
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Deletes the plugin folder at the next app start. The plugin's data (plugin-data) stays.</summary>
    public void Remove(PluginInfo plugin)
    {
        Store.StageRemove(plugin.FolderName);
        plugin.RemovalPending = true;
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }
}
