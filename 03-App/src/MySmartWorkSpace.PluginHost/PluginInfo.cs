using System.ComponentModel;
using System.Runtime.CompilerServices;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Plugins;

namespace MySmartWorkSpace.PluginHost;

public enum PluginStatus
{
    /// <summary>Loaded and running.</summary>
    Loaded,

    /// <summary>Switched off by the user; not loaded.</summary>
    Disabled,

    /// <summary>Could not be loaded or started; <see cref="PluginInfo.Error"/> says why.</summary>
    Failed,
}

/// <summary>One plugin folder as shown in the plugin overview and used by the host.</summary>
public sealed class PluginInfo(string directory) : INotifyPropertyChanged
{
    private PluginStatus _status = PluginStatus.Failed;
    private string? _error;
    private int? _badge;
    private bool _enabled = true;
    private bool _restartRequired;
    private CatalogEntry? _availableUpdate;
    private bool _updatePending;
    private bool _removalPending;
    private bool _busy;
    private double _progress;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Directory { get; } = directory;

    public PluginManifest? Manifest { get; internal set; }

    /// <summary>Manifest id, or the folder name if the manifest is unreadable.</summary>
    public string Id => Manifest?.Id ?? Path.GetFileName(Directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    public string Name => Manifest?.Name ?? Id;

    public string Version => Manifest?.Version ?? "?";

    public string? Description => Manifest?.Description;

    /// <summary>Name of the plugin's folder below the plugins folder.</summary>
    public string FolderName => Path.GetFileName(Directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    /// <summary>A development build: the catalog never replaces it.</summary>
    public bool IsDev => Manifest?.Dev == true;

    /// <summary>A newer version on the share, or null.</summary>
    public CatalogEntry? AvailableUpdate
    {
        get => _availableUpdate;
        internal set
        {
            if (Set(ref _availableUpdate, value))
            {
                RaiseCatalogProperties();
            }
        }
    }

    /// <summary>An update was prepared; it is installed at the next start.</summary>
    public bool UpdatePending
    {
        get => _updatePending;
        internal set
        {
            if (Set(ref _updatePending, value))
            {
                RaiseCatalogProperties();
            }
        }
    }

    /// <summary>The plugin is deleted at the next start.</summary>
    public bool RemovalPending
    {
        get => _removalPending;
        internal set
        {
            if (Set(ref _removalPending, value))
            {
                RaiseCatalogProperties();
            }
        }
    }

    public bool CanUpdate => AvailableUpdate is { Compatible: true } && !IsDev && !UpdatePending && !RemovalPending && !IsBusy;

    public bool CanRemove => !RemovalPending && !IsBusy;

    /// <summary>An update is being prepared (copy, checksum, unpack); <see cref="Progress"/> runs from 0 to 1.</summary>
    public bool IsBusy
    {
        get => _busy;
        internal set
        {
            if (Set(ref _busy, value))
            {
                Progress = 0;
                RaiseCatalogProperties();
                Raise(nameof(BusyText));
            }
        }
    }

    public double Progress
    {
        get => _progress;
        internal set
        {
            if (Set(ref _progress, value))
            {
                Raise(nameof(BusyText));
            }
        }
    }

    public string BusyText => BusyTexts.For(Progress);

    /// <summary>One line about updates or pending changes; empty if there is nothing to say.</summary>
    public string NoticeText
    {
        get
        {
            if (RemovalPending)
            {
                return Loc.T("Wird nach dem Neustart entfernt.", "Will be removed after the restart.");
            }

            if (UpdatePending)
            {
                return Loc.T($"Wird nach dem Neustart auf Version {AvailableUpdate?.VersionText} aktualisiert.", $"Will be updated to version {AvailableUpdate?.VersionText} after the restart.");
            }

            if (IsDev)
            {
                return AvailableUpdate is null
                    ? Loc.T("Entwicklungsstand: wird nicht durch den Share ersetzt.", "Development build: it is not replaced by the share.")
                    : Loc.T(
                        $"Entwicklungsstand: wird nicht aktualisiert, obwohl der Share Version {AvailableUpdate.VersionText} hat. Zum Aktualisieren den Plugin-Ordner entfernen oder \"dev\" in plugin.json ausschalten.",
                        $"Development build: not updated although the share has version {AvailableUpdate.VersionText}. To update, remove the plugin folder or switch \"dev\" off in plugin.json.");
            }

            if (AvailableUpdate is null)
            {
                return string.Empty;
            }

            return AvailableUpdate.Compatible
                ? Loc.T($"Update verfügbar: Version {AvailableUpdate.VersionText}", $"Update available: version {AvailableUpdate.VersionText}")
                : Loc.T($"Version {AvailableUpdate.VersionText} benötigt eine neuere App-Version.", $"Version {AvailableUpdate.VersionText} needs a newer app version.");
        }
    }

    public bool HasNotice => NoticeText.Length > 0;

    private void RaiseCatalogProperties()
    {
        Raise(nameof(CanUpdate));
        Raise(nameof(CanRemove));
        Raise(nameof(NoticeText));
        Raise(nameof(HasNotice));
    }

    public PluginStatus Status
    {
        get => _status;
        internal set
        {
            if (Set(ref _status, value))
            {
                Raise(nameof(StatusText));
                Raise(nameof(IsLoaded));
            }
        }
    }

    public bool IsLoaded => Status == PluginStatus.Loaded;

    public bool HasView => IsLoaded && View is not null;

    public string? Error
    {
        get => _error;
        internal set => Set(ref _error, value);
    }

    /// <summary>Badge number set by the plugin (null = none).</summary>
    public int? Badge
    {
        get => _badge;
        internal set
        {
            if (Set(ref _badge, value))
            {
                Raise(nameof(HasBadge));
            }
        }
    }

    public bool HasBadge => Badge is > 0;

    /// <summary>The user's switch. Changing it takes effect at the next app start (<see cref="RestartRequired"/>).</summary>
    public bool Enabled
    {
        get => _enabled;
        internal set => Set(ref _enabled, value);
    }

    /// <summary>The switch as it was when the app started (what is actually running).</summary>
    public bool EnabledAtStart { get; internal set; } = true;

    public bool RestartRequired
    {
        get => _restartRequired;
        internal set
        {
            if (Set(ref _restartRequired, value))
            {
                Raise(nameof(StatusText));
            }
        }
    }

    public string StatusText
    {
        get
        {
            var text = Status switch
            {
                PluginStatus.Loaded => Loc.T("Aktiv", "Active"),
                PluginStatus.Disabled => Loc.T("Deaktiviert", "Disabled"),
                _ => Loc.T("Fehlerhaft", "Failed"),
            };
            return RestartRequired ? text + Loc.T(" (Änderung gilt nach Neustart)", " (change applies after restart)") : text;
        }
    }

    internal IPlugin? Instance { get; set; }

    /// <summary>The plugin's settings page, or null if it has none. Call on the UI thread.</summary>
    public System.Windows.FrameworkElement? CreateSettingsView() => Instance?.CreateSettingsView();

    public IPluginView? View { get; internal set; }

    public IReadOnlyList<PluginTool> Tools { get; internal set; } = [];

    public string? Instructions { get; internal set; }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Raise(name);
        return true;
    }

    /// <summary>Re-reads language-dependent texts (status) after the interface language changed.</summary>
    public void RefreshTexts()
    {
        Raise(nameof(StatusText));
        Raise(nameof(NoticeText));
        Raise(nameof(BusyText));
    }

    private void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
