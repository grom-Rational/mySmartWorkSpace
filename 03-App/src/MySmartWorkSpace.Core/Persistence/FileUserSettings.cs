using System.Text.Json;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Persistence;

/// <summary>User settings in <c>{root}/settings.json</c>. A missing or unreadable file means defaults.</summary>
public sealed class FileUserSettings(string path) : IUserSettings
{
    public const string ThemeSystem = "system";
    public const string ThemeLight = "light";
    public const string ThemeDark = "dark";

    private sealed record Data(string? Model, string? Language = null, string? Theme = null, string[]? CollapsedSections = null, double? ChatZoom = null, double? PluginZoom = null, double? BrowserZoom = null, string[]? TrustedHosts = null);

    private string? _model;
    private List<string> _trustedHosts = [];
    private string _language = Loc.German;
    private string _theme = ThemeSystem;
    private HashSet<string> _collapsed = [];
    private double _chatZoom = 1;
    private double _pluginZoom = 1;
    private double _browserZoom = 1;
    private bool _loaded;

    public string? Model
    {
        get
        {
            Load();
            return _model;
        }
        set
        {
            Load();
            _model = string.IsNullOrWhiteSpace(value) ? null : value;
            Save();
        }
    }

    public string Language
    {
        get
        {
            Load();
            return _language;
        }
        set
        {
            Load();
            _language = Loc.Normalize(value);
            Save();
        }
    }

    public string Theme
    {
        get
        {
            Load();
            return _theme;
        }
        set
        {
            Load();
            _theme = NormalizeTheme(value);
            Save();
        }
    }

    public IReadOnlySet<string> CollapsedSections
    {
        get
        {
            Load();
            return new HashSet<string>(_collapsed);
        }
        set
        {
            Load();
            _collapsed = [.. value];
            Save();
        }
    }

    public double ChatZoom
    {
        get { Load(); return _chatZoom; }
        set { Load(); _chatZoom = NormalizeZoom(value); Save(); }
    }

    public double PluginZoom
    {
        get { Load(); return _pluginZoom; }
        set { Load(); _pluginZoom = NormalizeZoom(value); Save(); }
    }

    public double BrowserZoom
    {
        get { Load(); return _browserZoom; }
        set { Load(); _browserZoom = NormalizeBrowserZoom(value); Save(); }
    }

    public IReadOnlyList<string> TrustedHosts
    {
        get
        {
            Load();
            return [.. _trustedHosts];
        }
    }

    public bool TrustHost(string host)
    {
        Load();
        if (UrlAccess.NormalizeHost(host) is not { } normalized)
        {
            return false;
        }

        if (!_trustedHosts.Contains(normalized, StringComparer.Ordinal))
        {
            _trustedHosts.Add(normalized);
            _trustedHosts.Sort(StringComparer.Ordinal);
            Save();
        }

        return true;
    }

    public void UntrustHost(string host)
    {
        Load();
        if (_trustedHosts.RemoveAll(h => string.Equals(h, UrlAccess.NormalizeHost(host), StringComparison.Ordinal)) > 0)
        {
            Save();
        }
    }

    private static double NormalizeZoom(double value) => double.IsFinite(value) ? Math.Clamp(value, 0.5, 2.0) : 1;
    private static double NormalizeBrowserZoom(double value) => double.IsFinite(value) ? Math.Clamp(value, 0.25, 5.0) : 1;

    public static string NormalizeTheme(string? theme) => theme?.Trim().ToLowerInvariant() switch
    {
        ThemeLight => ThemeLight,
        ThemeDark => ThemeDark,
        _ => ThemeSystem,
    };

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new Data(_model, _language, _theme, [.. _collapsed.Order()], _chatZoom, _pluginZoom, _browserZoom, [.. _trustedHosts]), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the choice still applies for this run
        }
    }

    private void Load()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Data>(File.ReadAllText(path)) is { } data)
            {
                _model = data.Model;
                _language = Loc.Normalize(data.Language);
                _theme = NormalizeTheme(data.Theme);
                _collapsed = [.. data.CollapsedSections ?? []];
                _chatZoom = NormalizeZoom(data.ChatZoom ?? 1);
                _pluginZoom = NormalizeZoom(data.PluginZoom ?? 1);
                _browserZoom = NormalizeBrowserZoom(data.BrowserZoom ?? 1);
                _trustedHosts = [.. (data.TrustedHosts ?? []).Select(UrlAccess.NormalizeHost).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _model = null;
        }
    }
}
