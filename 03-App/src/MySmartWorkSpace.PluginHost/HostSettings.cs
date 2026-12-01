using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Plugins;

namespace MySmartWorkSpace.PluginHost;

/// <summary>
/// The host settings as plugins see them. The language follows <see cref="Loc"/> live; appearance and model are set by the app.
/// <see cref="Changed"/> is raised on the thread that changed the value (the UI thread in the app). A plugin whose handler throws
/// is reported to <see cref="HandlerFailed"/> and does not affect the host or the other plugins.
/// </summary>
public sealed class HostSettings : IPluginHostSettings, IDisposable
{
    private readonly EventHandler _onLanguageChanged;
    private EventHandler? _changed;
    private bool _isDark;
    private string? _model;

    public HostSettings()
    {
        _onLanguageChanged = (_, _) => Raise();
        Loc.Changed += _onLanguageChanged;
    }

    public event EventHandler? Changed
    {
        add => _changed += value;
        remove => _changed -= value;
    }

    /// <summary>Called when a <see cref="Changed"/> handler throws.</summary>
    public Action<Exception>? HandlerFailed { get; set; }

    public string Language => Loc.Language;

    public bool IsDark
    {
        get => _isDark;
        set => _isDark = value;
    }

    public string? Model
    {
        get => _model;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? null : value;
            if (_model == normalized)
            {
                return;
            }

            _model = normalized;
            Raise();
        }
    }

    public void Dispose() => Loc.Changed -= _onLanguageChanged;

    private void Raise()
    {
        foreach (var handler in _changed?.GetInvocationList() ?? [])
        {
            try
            {
                ((EventHandler)handler)(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                HandlerFailed?.Invoke(ex);
            }
        }
    }
}
