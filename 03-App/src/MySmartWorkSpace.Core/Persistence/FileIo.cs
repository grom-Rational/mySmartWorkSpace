using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MySmartWorkSpace.Core.Persistence;

internal static class FileIo
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static readonly JsonSerializerOptions JsonLine = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    /// <summary>Writes via a temp file and atomic replace so a crash never leaves a half-written file.</summary>
    public static async Task WriteAllTextAtomicAsync(string path, string content, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, content, Utf8NoBom, ct).ConfigureAwait(false);
        // A reader (or a virus scanner) holding the target for a moment makes the replace fail with "access denied"; it passes right after.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5)
            {
                await Task.Delay(25 * (attempt + 1), ct).ConfigureAwait(false);
            }
        }
    }

    public static Task WriteJsonAtomicAsync<T>(string path, T value, CancellationToken ct) =>
        WriteAllTextAtomicAsync(path, JsonSerializer.Serialize(value, Json), ct);

    public static async Task<T?> ReadJsonAsync<T>(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return default;
        }

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(stream, Json, ct).ConfigureAwait(false);
    }

    public static async Task AppendLineAsync(string path, string line, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.AppendAllTextAsync(path, line + "\n", Utf8NoBom, ct).ConfigureAwait(false);
    }
}
