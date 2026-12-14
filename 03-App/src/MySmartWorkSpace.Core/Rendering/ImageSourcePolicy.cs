using System.Text.RegularExpressions;
using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.Core.Rendering;

public enum ImageSourceKind
{
    /// <summary>Embedded in the text; <see cref="ImageLocation.Data"/> holds the bytes.</summary>
    DataUrl,

    /// <summary>A file inside an allowed folder; <see cref="ImageLocation.Path"/> is the full path.</summary>
    LocalFile,

    /// <summary>An https image that is only fetched after the user clicks "Bild laden".</summary>
    Web,

    Blocked,
}

public sealed record ImageLocation(ImageSourceKind Kind, string? Path = null, string? Url = null, string? Host = null, byte[]? Data = null, string? Reason = null)
{
    public static ImageLocation Block(string reason) => new(ImageSourceKind.Blocked, Reason: reason);
}

/// <summary>
/// Decides where a Markdown image may come from. Data URLs and files inside the allowed folders show directly,
/// https images wait for a click, everything else (other folders, network shares, http, scripts) is blocked.
/// </summary>
public static partial class ImageSourcePolicy
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

    /// <summary>Folders of a project that hold the app's own data (browser login, chats, knowledge); never shown as pictures.</summary>
    internal static readonly HashSet<string> ProtectedFolders = new(StringComparer.OrdinalIgnoreCase) { "browser-profile", "chats", "memory" };

    [GeneratedRegex(@"^data:image/(png|jpe?g|gif|bmp|webp);base64,(?<data>[A-Za-z0-9+/=\s]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DataUrlPattern();

    public static ImageLocation Classify(string? source, IEnumerable<string> allowedRoots)
    {
        ArgumentNullException.ThrowIfNull(allowedRoots);
        var text = source?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return ImageLocation.Block(Loc.T("keine Bildquelle", "no image source"));
        }

        if (text.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return ClassifyDataUrl(text);
        }

        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && !IsDrivePath(text))
        {
            return uri.Scheme switch
            {
                "https" => new ImageLocation(ImageSourceKind.Web, Url: uri.AbsoluteUri, Host: uri.Host),
                "http" => ImageLocation.Block(Loc.T("nur https-Bilder werden geladen", "only https images are loaded")),
                "file" => ClassifyFile(uri.LocalPath, allowedRoots),
                _ => ImageLocation.Block(Loc.T($"Adressart „{uri.Scheme}“ ist nicht erlaubt", $"address type “{uri.Scheme}” is not allowed")),
            };
        }

        return ClassifyFile(text, allowedRoots);
    }

    private static ImageLocation ClassifyDataUrl(string text)
    {
        if (text.StartsWith("data:image/svg", StringComparison.OrdinalIgnoreCase))
        {
            return ImageLocation.Block(Loc.T("SVG-Bilder bitte als svg-Block schreiben", "write SVG images as an svg block"));
        }

        var match = DataUrlPattern().Match(text);
        if (!match.Success)
        {
            return ImageLocation.Block(Loc.T("ungültiges oder nicht erlaubtes data-Bild", "invalid or not allowed data image"));
        }

        var base64 = Regex.Replace(match.Groups["data"].Value, @"\s+", string.Empty);
        if (base64.Length > (RenderLimits.MaxDataUrlBytes / 3 * 4) + 4)
        {
            return ImageLocation.Block(Loc.T("das eingebettete Bild ist zu groß", "the embedded image is too large"));
        }

        try
        {
            return new ImageLocation(ImageSourceKind.DataUrl, Data: Convert.FromBase64String(base64));
        }
        catch (FormatException)
        {
            return ImageLocation.Block(Loc.T("ungültige Base64-Daten", "invalid base64 data"));
        }
    }

    private static ImageLocation ClassifyFile(string path, IEnumerable<string> allowedRoots)
    {
        var roots = allowedRoots.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => Path.GetFullPath(r)).ToList();
        if (roots.Count == 0)
        {
            return ImageLocation.Block(Loc.T("kein Ordner für lokale Bilder freigegeben", "no folder is allowed for local images"));
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
        {
            return ImageLocation.Block(Loc.T("Netzwerk- und Gerätepfade sind nicht erlaubt", "network and device paths are not allowed"));
        }

        // Alternate data streams ("file.png:stream") and wildcards never belong in an image path.
        var withoutDrive = IsDrivePath(path) ? path[2..] : path;
        if (withoutDrive.AsSpan().IndexOfAny(":*?\"<>|") >= 0)
        {
            return ImageLocation.Block(Loc.T("ungültiger Dateipfad", "invalid file path"));
        }

        string full;
        try
        {
            full = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(roots[0], path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ImageLocation.Block(Loc.T("ungültiger Dateipfad", "invalid file path"));
        }

        var root = roots.FirstOrDefault(r => IsInside(full, r));
        if (root is null)
        {
            return ImageLocation.Block(Loc.T("die Datei liegt außerhalb des Projektordners", "the file is outside the project folder"));
        }

        if (ProtectedFolders.Contains(Path.GetRelativePath(root, full).Split(Path.DirectorySeparatorChar)[0]))
        {
            return ImageLocation.Block(Loc.T("Dateien der App selbst (Browser, Chats, Wissen) werden nicht angezeigt", "the app's own files (browser, chats, knowledge) are not shown"));
        }

        if (!Extensions.Contains(Path.GetExtension(full)))
        {
            return ImageLocation.Block(Loc.T("Dateityp wird nicht als Bild angezeigt", "file type is not shown as an image"));
        }

        if (!File.Exists(full))
        {
            return ImageLocation.Block(Loc.T("Datei nicht gefunden", "file not found"));
        }

        if (HasReparsePoint(full, root))
        {
            return ImageLocation.Block(Loc.T("Verknüpfungen werden nicht verfolgt", "links are not followed"));
        }

        if (new FileInfo(full).Length > RenderLimits.MaxLocalImageBytes)
        {
            return ImageLocation.Block(Loc.T("die Bilddatei ist zu groß", "the image file is too large"));
        }

        return new ImageLocation(ImageSourceKind.LocalFile, Path: full);
    }

    private static bool IsDrivePath(string text) => text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':';

    internal static bool IsInside(string full, string root)
    {
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A junction or symbolic link inside the folder could point anywhere, so no part of the path below the root may be one.</summary>
    internal static bool HasReparsePoint(string full, string root)
    {
        var current = full;
        while (current.Length > root.Length && IsInside(current, root))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }

            current = Path.GetDirectoryName(current) ?? root;
        }

        return false;
    }
}
