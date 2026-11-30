using System.Text.Json;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Persistence;

/// <summary>User settings in <c>{root}/settings.json</c>. A missing or unreadable file means defaults.</summary>
public sealed class FileUserSettings(string path) : IUserSettings
{
    private sealed record Data(string? Model);

    private string? _model;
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
            _model = string.IsNullOrWhiteSpace(value) ? null : value;
            _loaded = true;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(new Data(_model), new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the choice still applies for this run
            }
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
            if (File.Exists(path))
            {
                _model = JsonSerializer.Deserialize<Data>(File.ReadAllText(path))?.Model;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _model = null;
        }
    }
}
