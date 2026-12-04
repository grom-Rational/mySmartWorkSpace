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

    /// <summary>Filter for the open-file dialog: only the supported extensions, visible in the label (no "all files").</summary>
    public static string DialogFilter
    {
        get
        {
            static string Entry(string label, IEnumerable<string> exts)
            {
                var pattern = string.Join(';', exts.Select(e => "*" + e));
                return $"{label} ({pattern.Replace(";", ", ", StringComparison.Ordinal)})|{pattern}";
            }

            var images = MimeTypes.Where(m => IsImage(m.Value)).Select(m => m.Key);
            var texts = MimeTypes.Where(m => m.Value.StartsWith("text/", StringComparison.Ordinal)).Select(m => m.Key);
            return string.Join('|',
                Entry(Loc.T("Alle unterstützten Dateien", "All supported files"), MimeTypes.Keys),
                Entry(Loc.T("Bilder", "Images"), images),
                Entry("PDF", [".pdf"]),
                Entry(Loc.T("Textdateien", "Text files"), texts));
        }
    }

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
