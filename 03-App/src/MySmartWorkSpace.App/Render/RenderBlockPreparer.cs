using System.IO;
using System.Security.Cryptography;
using System.Text;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Rendering;

namespace MySmartWorkSpace.App.Render;

/// <summary>The checked, ready-to-draw form of a diagram/HTML/SVG block (or the reason why it cannot be drawn).</summary>
internal sealed record PreparedBlock(RenderRequest? Request, string? Error, ChartSpec? Spec, IReadOnlyList<string> Links, string? Svg);

/// <summary>
/// Turns the text of a fenced block into a <see cref="RenderRequest"/>: validates charts, sanitizes HTML and SVG.
/// The chat re-renders its whole text for every streamed token, so results are remembered per block.
/// </summary>
internal static class RenderBlockPreparer
{
    private const int CacheSize = 120;

    private static readonly Dictionary<string, PreparedBlock> Cache = [];
    private static readonly Queue<string> Order = new();

    /// <summary>The block kind for a fence info string (<c>chart</c>, <c>mermaid</c>, <c>html</c>, <c>svg</c>), or null for ordinary code.</summary>
    public static RenderKind? KindOf(string? info)
    {
        var name = info?.Trim().Split([' ', '\t', '{'], 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant();
        return name switch
        {
            "chart" => RenderKind.Chart,
            "mermaid" => RenderKind.Mermaid,
            "html" => RenderKind.Html,
            "svg" => RenderKind.Svg,
            _ => null,
        };
    }

    public static PreparedBlock Prepare(RenderKind kind, string source, bool dark, IReadOnlyList<string> imageRoots)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}|{dark}|{string.Join(';', imageRoots)}|{source}")));
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var known))
            {
                return known;
            }
        }

        var prepared = PrepareCore(kind, source, dark, imageRoots);
        lock (Cache)
        {
            if (Cache.TryAdd(key, prepared))
            {
                Order.Enqueue(key);
                while (Order.Count > CacheSize)
                {
                    Cache.Remove(Order.Dequeue());
                }
            }
        }

        return prepared;
    }

    private static PreparedBlock PrepareCore(RenderKind kind, string source, bool dark, IReadOnlyList<string> imageRoots)
    {
        switch (kind)
        {
            case RenderKind.Chart:
            {
                var parsed = ChartSpecParser.Parse(source);
                if (!parsed.IsValid)
                {
                    return Fail("chart: " + parsed.Error);
                }

                var chart = ChartJsConfigBuilder.Build(parsed.Spec!, dark);
                return new PreparedBlock(new RenderRequest(RenderKind.Chart, chart.ConfigJson, dark, RenderLimits.DefaultWidth, chart.Height), null, parsed.Spec, [], null);
            }

            case RenderKind.Mermaid:
            {
                var text = source.Trim();
                if (text.Length == 0)
                {
                    return Fail(Loc.T("mermaid: Der Block ist leer.", "mermaid: The block is empty."));
                }

                if (text.Length > RenderLimits.MaxMermaidSource)
                {
                    return Fail(Loc.T($"mermaid: Der Text ist zu lang (mehr als {RenderLimits.MaxMermaidSource} Zeichen).", $"mermaid: The text is too long (more than {RenderLimits.MaxMermaidSource} characters)."));
                }

                return new PreparedBlock(new RenderRequest(RenderKind.Mermaid, text, dark, RenderLimits.DefaultWidth), null, null, [], null);
            }

            case RenderKind.Html:
            {
                var html = HtmlSanitizing.SanitizeHtml(source, reference => LocalImageDataUrl(reference, imageRoots));
                return html.Error is not null
                    ? Fail("html: " + html.Error)
                    : new PreparedBlock(new RenderRequest(RenderKind.Html, html.Html, dark, RenderLimits.DefaultWidth), null, null, html.Links, null);
            }

            default:
            {
                var svg = HtmlSanitizing.SanitizeSvg(source);
                return svg.Error is not null
                    ? Fail("svg: " + svg.Error)
                    : new PreparedBlock(new RenderRequest(RenderKind.Svg, svg.Svg!, dark, RenderLimits.DefaultWidth), null, null, [], svg.Svg);
            }
        }
    }

    private static PreparedBlock Fail(string error) => new(null, error, null, [], null);

    /// <summary>Reads an image from an allowed folder and embeds it, so the isolated renderer never needs file access.</summary>
    private static string? LocalImageDataUrl(string reference, IReadOnlyList<string> imageRoots)
    {
        var source = ImageSourcePolicy.Classify(reference, imageRoots);
        if (source.Kind != ImageSourceKind.LocalFile || source.Path is null)
        {
            return null;
        }

        try
        {
            var mime = Path.GetExtension(source.Path).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                _ => null,
            };
            return mime is null ? null : $"data:{mime};base64,{Convert.ToBase64String(File.ReadAllBytes(source.Path))}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
