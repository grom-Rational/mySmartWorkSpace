using System.Text.Json;
using System.Text.RegularExpressions;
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
    Version AbstractionsVersion)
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
            throw new PluginLoadException($"{FileName} ist kein gültiges JSON: {ex.Message}", ex);
        }

        if (raw is null)
        {
            throw new PluginLoadException($"{FileName} ist leer.");
        }

        var id = raw.Id?.Trim() ?? string.Empty;
        if (!IdPattern().IsMatch(id))
        {
            throw new PluginLoadException($"{FileName}: 'id' fehlt oder ist ungültig (erlaubt: Kleinbuchstaben, Ziffern und '-', mit Buchstabe am Anfang, höchstens 32 Zeichen).");
        }

        if (Reserved.Contains(id))
        {
            throw new PluginLoadException($"{FileName}: Die id '{id}' ist für den Host reserviert.");
        }

        var assembly = raw.Assembly?.Trim();
        if (string.IsNullOrEmpty(assembly) || Path.IsPathRooted(assembly) || assembly.Contains("..", StringComparison.Ordinal))
        {
            throw new PluginLoadException($"{FileName}: 'assembly' muss ein relativer Dateiname innerhalb des Plugin-Ordners sein.");
        }

        if (!System.Version.TryParse(raw.AbstractionsVersion, out var abstractions))
        {
            throw new PluginLoadException($"{FileName}: 'abstractionsVersion' fehlt oder ist ungültig (z. B. \"1.0\").");
        }

        return new PluginManifest(
            id,
            string.IsNullOrWhiteSpace(raw.Name) ? id : raw.Name.Trim(),
            string.IsNullOrWhiteSpace(raw.Version) ? "?" : raw.Version.Trim(),
            string.IsNullOrWhiteSpace(raw.Description) ? null : raw.Description.Trim(),
            assembly,
            string.IsNullOrWhiteSpace(raw.EntryType) ? null : raw.EntryType.Trim(),
            abstractions);
    }

    /// <summary>Throws if the plugin was built against a contract version this host does not support.</summary>
    public void EnsureCompatible()
    {
        var host = PluginApi.Current;
        if (AbstractionsVersion.Major != host.Major || AbstractionsVersion.Minor > host.Minor)
        {
            throw new PluginLoadException(
                $"Das Plugin wurde für die Plugin-Schnittstelle {AbstractionsVersion.Major}.{AbstractionsVersion.Minor} gebaut, diese App unterstützt {host.Major}.{host.Minor}. Bitte Plugin oder App aktualisieren.");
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
    }
}
