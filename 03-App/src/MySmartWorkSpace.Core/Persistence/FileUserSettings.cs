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

    private sealed record Data(string? Model, string? Language = null, string? Theme = null, string[]? CollapsedSections = null);

    private string? _model;
    private string _language = Loc.German;
    private string _theme = ThemeSystem;
    private HashSet<string> _collapsed = [];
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
            File.WriteAllText(path, JsonSerializer.Serialize(new Data(_model, _language, _theme, [.. _collapsed.Order()]), new JsonSerializerOptions { WriteIndented = true }));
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
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _model = null;
        }
    }
}
