using System.Text.Json;
using System.Text.RegularExpressions;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Plugins;

namespace MySmartWorkSpace.PluginHost;

/// <summary>A plugin cannot be loaded; the message is shown to the user in the plugin overview.</summary>
public sealed class PluginLoadException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Content of <c>plugin.json</c> in the plugin folder.</summary>
public sealed partial record PluginManifest(
    string Id,
    string Name,
    string Version,
    string? Description,
    string Assembly,
    string? EntryType,
    Version AbstractionsVersion,
    bool Dev = false)
{
    public const string FileName = "plugin.json";

    /// <summary>Ids the host uses itself (tool prefixes of built-in skills and of the plugin host).</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "knowledge", "browser", "skill", "site", "excel", "plugin", "plugins", "scripts", "memory",
    };

    /// <summary>Prefix of the plugin's tool names: the id with '-' replaced by '_'.</summary>
    public string ToolPrefix => Id.Replace('-', '_') + "_";

    public static PluginManifest Parse(string json)
    {
        Raw? raw;
        try
        {
            raw = JsonSerializer.Deserialize<Raw>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web) { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new PluginLoadException(Loc.T($"{FileName} ist kein gültiges JSON: {ex.Message}", $"{FileName} is not valid JSON: {ex.Message}"), ex);
        }

        if (raw is null)
        {
            throw new PluginLoadException(Loc.T($"{FileName} ist leer.", $"{FileName} is empty."));
        }

        var id = raw.Id?.Trim() ?? string.Empty;
        if (!IdPattern().IsMatch(id))
        {
            throw new PluginLoadException(Loc.T($"{FileName}: 'id' fehlt oder ist ungültig (erlaubt: Kleinbuchstaben, Ziffern und '-', mit Buchstabe am Anfang, höchstens 32 Zeichen).", $"{FileName}: 'id' is missing or invalid (allowed: lowercase letters, digits and '-', starting with a letter, at most 32 characters)."));
        }

        if (Reserved.Contains(id))
        {
            throw new PluginLoadException(Loc.T($"{FileName}: Die id '{id}' ist für den Host reserviert.", $"{FileName}: The id '{id}' is reserved for the host."));
        }

        var assembly = raw.Assembly?.Trim();
        if (string.IsNullOrEmpty(assembly) || Path.IsPathRooted(assembly) || assembly.Contains("..", StringComparison.Ordinal))
        {
            throw new PluginLoadException(Loc.T($"{FileName}: 'assembly' muss ein relativer Dateiname innerhalb des Plugin-Ordners sein.", $"{FileName}: 'assembly' must be a relative file name inside the plugin folder."));
        }

        if (!System.Version.TryParse(raw.AbstractionsVersion, out var abstractions))
        {
            throw new PluginLoadException(Loc.T($"{FileName}: 'abstractionsVersion' fehlt oder ist ungültig (z. B. \"1.0\").", $"{FileName}: 'abstractionsVersion' is missing or invalid (e.g. \"1.0\")."));
        }

        return new PluginManifest(
            id,
            string.IsNullOrWhiteSpace(raw.Name) ? id : raw.Name.Trim(),
            string.IsNullOrWhiteSpace(raw.Version) ? "?" : raw.Version.Trim(),
            string.IsNullOrWhiteSpace(raw.Description) ? null : raw.Description.Trim(),
            assembly,
            string.IsNullOrWhiteSpace(raw.EntryType) ? null : raw.EntryType.Trim(),
            abstractions,
            raw.Dev == true);
    }

    /// <summary>False if the plugin was built against a contract version this host does not support.</summary>
    public bool IsCompatible
    {
        get
        {
            var host = PluginApi.Current;
            return AbstractionsVersion.Major == host.Major && AbstractionsVersion.Minor <= host.Minor;
        }
    }

    /// <summary>Throws if the plugin was built against a contract version this host does not support.</summary>
    public void EnsureCompatible()
    {
        if (!IsCompatible)
        {
            var host = PluginApi.Current;
            throw new PluginLoadException(Loc.T(
                $"Das Plugin wurde für die Plugin-Schnittstelle {AbstractionsVersion.Major}.{AbstractionsVersion.Minor} gebaut, diese App unterstützt {host.Major}.{host.Minor}. Bitte Plugin oder App aktualisieren.",
                $"The plugin was built for plugin interface {AbstractionsVersion.Major}.{AbstractionsVersion.Minor}, this app supports {host.Major}.{host.Minor}. Please update the plugin or the app."));
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$")]
    private static partial Regex IdPattern();

    private sealed class Raw
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Version { get; set; }
        public string? Description { get; set; }
        public string? Assembly { get; set; }
        public string? EntryType { get; set; }
        public string? AbstractionsVersion { get; set; }
        public bool? Dev { get; set; }
    }
}
