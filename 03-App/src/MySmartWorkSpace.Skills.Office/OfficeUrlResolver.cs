using System.Text.RegularExpressions;
using System.Web;

namespace MySmartWorkSpace.Skills.Office;

/// <summary>
/// Maps the URL of a document opened in Office for the web (SharePoint / OneDrive for Business)
/// to a URL that returns the raw file when requested with the user's session.
/// </summary>
public static partial class OfficeUrlResolver
{
    private static readonly string[] FileExtensions = [".xlsx", ".xlsm", ".xls", ".docx", ".pptx", ".csv"];

    /// <summary>Returns the download URL, or null if the URL does not point to a known Office document.</summary>
    public static Uri? ResolveDownloadUrl(string? pageUrl)
    {
        if (string.IsNullOrWhiteSpace(pageUrl) || !Uri.TryCreate(pageUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (uri.IsFile)
        {
            return HasFileExtension(uri.LocalPath) ? uri : null;
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            return null;
        }

        var query = HttpUtility.ParseQueryString(uri.Query);
        var path = Uri.UnescapeDataString(uri.AbsolutePath);

        // .../_layouts/15/Doc.aspx?sourcedoc={GUID}&file=x.xlsx (also Doc2.aspx, WopiFrame.aspx, xlviewer.aspx)
        var layouts = path.IndexOf("/_layouts/", StringComparison.OrdinalIgnoreCase);
        if (layouts >= 0)
        {
            var id = ParseGuid(query["sourcedoc"]) ?? ParseGuid(query["UniqueId"]);
            if (id is null)
            {
                return null;
            }

            var site = StripShareLinkPrefix(uri.AbsolutePath[..IndexOfRaw(uri.AbsolutePath, "/_layouts/")]);
            return new Uri($"{uri.GetLeftPart(UriPartial.Authority)}{site}/_layouts/15/download.aspx?UniqueId={id:D}");
        }

        // Direct file URL, e.g. https://tenant.sharepoint.com/sites/x/Shared Documents/a.xlsx (optionally behind /:x:/r/)
        if (HasFileExtension(path))
        {
            var clean = StripShareLinkPrefix(uri.AbsolutePath);
            return new Uri($"{uri.GetLeftPart(UriPartial.Authority)}{clean}?download=1");
        }

        return null;
    }

    /// <summary>File name from the page URL ("file" query parameter or last path segment), for display only.</summary>
    public static string? GuessFileName(string? pageUrl)
    {
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var file = HttpUtility.ParseQueryString(uri.Query)["file"];
        if (!string.IsNullOrWhiteSpace(file))
        {
            return file;
        }

        var last = Uri.UnescapeDataString(uri.Segments.LastOrDefault() ?? string.Empty);
        return HasFileExtension(last) ? last : null;
    }

    private static bool HasFileExtension(string path) =>
        FileExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static Guid? ParseGuid(string? value) =>
        Guid.TryParse(value?.Trim().Trim('{', '}'), out var g) ? g : null;

    private static int IndexOfRaw(string path, string marker) => path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);

    /// <summary>Sharing links look like /:x:/r/sites/... or /:x:/s/...; the real path follows the prefix.</summary>
    private static string StripShareLinkPrefix(string path) => ShareLinkPrefix().Replace(path, string.Empty).TrimEnd('/');

    [GeneratedRegex("^/:[a-z]:/[a-z]", RegexOptions.IgnoreCase)]
    private static partial Regex ShareLinkPrefix();
}
