using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.Core.Domain;

/// <summary>Which files can be attached to a chat message and how many/how large (spec 9.5).</summary>
public static class AttachmentPolicy
{
    public const int MaxFiles = 5;
    public const long MaxBytes = 10L * 1024 * 1024;

    private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".pdf"] = "application/pdf",
        [".txt"] = "text/plain",
        [".csv"] = "text/csv",
        [".md"] = "text/markdown",
    };

    /// <summary>"PNG, JPG, …" for dialogs and messages.</summary>
    public static string SupportedList => "PNG, JPG, GIF, WebP, PDF, TXT, CSV, MD";

    /// <summary>Filter for the open-file dialog.</summary>
    public static string DialogFilter =>
        Loc.T("Bilder und Dokumente", "Images and documents") + "|" + string.Join(';', MimeTypes.Keys.Select(k => "*" + k));

    public static string? MimeTypeFor(string path) => MimeTypes.GetValueOrDefault(Path.GetExtension(path ?? string.Empty));

    public static bool IsImage(string? mimeType) => mimeType?.StartsWith("image/", StringComparison.Ordinal) == true;

    /// <summary>Null if the file can be attached, otherwise a user-facing reason.</summary>
    public static string? Check(string path, long size, int alreadyAttached)
    {
        var name = Path.GetFileName(path);
        if (alreadyAttached >= MaxFiles)
        {
            return Loc.T($"Höchstens {MaxFiles} Dateien pro Nachricht.", $"At most {MaxFiles} files per message.");
        }

        if (MimeTypeFor(path) is null)
        {
            return Loc.T($"„{name}“: Dateityp wird nicht unterstützt ({SupportedList}).", $"“{name}”: file type not supported ({SupportedList}).");
        }

        if (size > MaxBytes)
        {
            return Loc.T($"„{name}“ ist größer als {MaxBytes / 1024 / 1024} MB.", $"“{name}” is larger than {MaxBytes / 1024 / 1024} MB.");
        }

        return size == 0 ? Loc.T($"„{name}“ ist leer.", $"“{name}” is empty.") : null;
    }
}
