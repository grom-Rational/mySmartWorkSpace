using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using AngleSharp.Html.Parser;
using Ganss.Xss;
using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.Core.Rendering;

/// <summary>HTML that is safe to draw: no script, no forms, no external loads. <see cref="Links"/> are the http(s) links found in it.</summary>
public sealed record SanitizedHtml(string Html, IReadOnlyList<string> Links, string? Error = null);

public sealed record SanitizedSvg(string? Svg, string? Error);

/// <summary>
/// First line of defense for HTML and SVG that Sparky wrote. The renderer additionally runs without any script and without network access,
/// so a mistake here still cannot execute code or send data anywhere.
/// </summary>
public static partial class HtmlSanitizing
{
    private static readonly XNamespace SvgNamespace = "http://www.w3.org/2000/svg";
    private static readonly string[] HtmlTags =
    [
        "a", "abbr", "article", "aside", "b", "blockquote", "br", "caption", "code", "col", "colgroup", "dd", "del", "details", "div", "dl", "dt", "em",
        "figcaption", "figure", "footer", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hr", "i", "img", "ins", "kbd", "li", "main", "mark", "nav",
        "ol", "p", "pre", "q", "s", "samp", "section", "small", "span", "strong", "style", "sub", "summary", "sup", "table", "tbody", "td", "tfoot",
        "th", "thead", "tr", "u", "ul",
    ];

    private static readonly string[] HtmlAttributes =
    [
        "align", "alt", "border", "cellpadding", "cellspacing", "class", "colspan", "dir", "height", "href", "id", "lang", "open", "rowspan", "scope",
        "src", "start", "style", "title", "valign", "value", "width",
    ];

    private static readonly HashSet<string> SvgElements = new(StringComparer.Ordinal)
    {
        "svg", "g", "defs", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "text", "tspan", "title", "desc", "linearGradient",
        "radialGradient", "stop", "clipPath", "mask", "pattern", "marker", "symbol", "use", "image", "style", "filter", "feGaussianBlur", "feOffset",
        "feBlend", "feColorMatrix", "feComposite", "feFlood", "feMerge", "feMergeNode", "feDropShadow", "feMorphology",
    };

    [GeneratedRegex(@"url\(\s*['""]?\s*(?!#)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExternalUrl();

    [GeneratedRegex(@"@import|expression\s*\(|javascript:|vbscript:|-moz-binding|behavior\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptyCss();

    [GeneratedRegex(@"^data:image/(png|jpe?g|gif|webp);base64,[A-Za-z0-9+/=\s]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DataImage();

    [GeneratedRegex(@"^\s*([0-9]*\.?[0-9]+)\s*(px)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PixelLength();

    /// <param name="html">What Sparky wrote.</param>
    /// <param name="resolveImage">Turns a local image reference (relative path) into a data URL, or null to drop the image.</param>
    public static SanitizedHtml SanitizeHtml(string? html, Func<string, string?>? resolveImage = null)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return new SanitizedHtml(string.Empty, [], Loc.T("Der html-Block ist leer.", "The html block is empty."));
        }

        if (html.Length > RenderLimits.MaxHtmlSource)
        {
            return new SanitizedHtml(string.Empty, [], Loc.T($"Das HTML ist zu groß (mehr als {RenderLimits.MaxHtmlSource} Zeichen).", $"The HTML is too large (more than {RenderLimits.MaxHtmlSource} characters)."));
        }

        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        foreach (var tag in HtmlTags)
        {
            sanitizer.AllowedTags.Add(tag);
        }

        sanitizer.AllowedAttributes.Clear();
        foreach (var attribute in HtmlAttributes)
        {
            sanitizer.AllowedAttributes.Add(attribute);
        }

        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.Add("http");
        sanitizer.AllowedSchemes.Add("https");
        sanitizer.AllowedSchemes.Add("data");
        sanitizer.AllowDataAttributes = false;

        var clean = sanitizer.Sanitize(html);
        var document = new HtmlParser().ParseDocument(clean);
        var links = new List<string>();

        foreach (var image in document.QuerySelectorAll("img").ToList())
        {
            var source = image.GetAttribute("src")?.Trim();
            string? resolved = null;
            if (!string.IsNullOrEmpty(source))
            {
                resolved = DataImage().IsMatch(source) ? source : source.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? null : resolveImage?.Invoke(source);
            }

            if (resolved is null)
            {
                image.Remove();
            }
            else
            {
                image.SetAttribute("src", resolved);
            }
        }

        foreach (var anchor in document.QuerySelectorAll("a").ToList())
        {
            var href = anchor.GetAttribute("href")?.Trim();
            if (Uri.TryCreate(href, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            {
                if (links.Count < 10 && !links.Contains(uri.AbsoluteUri, StringComparer.Ordinal))
                {
                    links.Add(uri.AbsoluteUri);
                }

                anchor.SetAttribute("href", uri.AbsoluteUri);
            }
            else
            {
                anchor.RemoveAttribute("href");
            }
        }

        foreach (var style in document.QuerySelectorAll("style").ToList())
        {
            if (ScriptyCss().IsMatch(style.TextContent) || ExternalUrl().IsMatch(style.TextContent))
            {
                style.Remove();
            }
        }

        foreach (var styled in document.QuerySelectorAll("[style]").ToList())
        {
            var value = styled.GetAttribute("style") ?? string.Empty;
            if (ScriptyCss().IsMatch(value) || ExternalUrl().IsMatch(value))
            {
                styled.RemoveAttribute("style");
            }
        }

        var head = document.Head?.InnerHtml ?? string.Empty;
        var body = document.Body?.InnerHtml ?? string.Empty;
        return new SanitizedHtml(head + body, links);
    }

    /// <summary>Checks and cleans an SVG document. Returns it with fixed pixel size, or an error text.</summary>
    public static SanitizedSvg SanitizeSvg(string? svg)
    {
        if (string.IsNullOrWhiteSpace(svg))
        {
            return new SanitizedSvg(null, Loc.T("Der svg-Block ist leer.", "The svg block is empty."));
        }

        if (svg.Length > RenderLimits.MaxSvgSource)
        {
            return new SanitizedSvg(null, Loc.T($"Das SVG ist zu groß (mehr als {RenderLimits.MaxSvgSource} Zeichen).", $"The SVG is too large (more than {RenderLimits.MaxSvgSource} characters)."));
        }

        XDocument document;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersFromEntities = 0 };
            using var reader = XmlReader.Create(new StringReader(svg.Trim()), settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            return new SanitizedSvg(null, Loc.T($"Kein gültiges SVG: {ex.Message}", $"Not valid SVG: {ex.Message}"));
        }

        var root = document.Root;
        if (root is null || !string.Equals(root.Name.LocalName, "svg", StringComparison.Ordinal) || (root.Name.Namespace != XNamespace.None && root.Name.Namespace != SvgNamespace))
        {
            return new SanitizedSvg(null, Loc.T("Das Wurzelelement muss <svg> sein.", "The root element must be <svg>."));
        }

        CleanElement(root);
        root.SetAttributeValue(XNamespace.Xmlns + "xlink", null);
        var (width, height) = Size(root);
        root.SetAttributeValue("width", width.ToString(CultureInfo.InvariantCulture));
        root.SetAttributeValue("height", height.ToString(CultureInfo.InvariantCulture));
        if (root.Attribute("viewBox") is null)
        {
            root.SetAttributeValue("viewBox", string.Create(CultureInfo.InvariantCulture, $"0 0 {width} {height}"));
        }

        return new SanitizedSvg(root.ToString(SaveOptions.DisableFormatting), null);
    }

    private static void CleanElement(XElement element)
    {
        element.Name = SvgNamespace + element.Name.LocalName;
        foreach (var attribute in element.Attributes().ToList())
        {
            if (!KeepAttribute(element, attribute))
            {
                attribute.Remove();
            }
        }

        foreach (var child in element.Elements().ToList())
        {
            var name = child.Name.LocalName;
            if (string.Equals(name, "a", StringComparison.Ordinal))
            {
                // links make no sense in a picture: keep the content
                child.ReplaceWith(child.Nodes());
                continue;
            }

            if (!SvgElements.Contains(name) || (child.Name.Namespace != XNamespace.None && child.Name.Namespace != SvgNamespace))
            {
                child.Remove();
                continue;
            }

            if (string.Equals(name, "style", StringComparison.Ordinal) && (ScriptyCss().IsMatch(child.Value) || ExternalUrl().IsMatch(child.Value)))
            {
                child.Remove();
                continue;
            }

            if (string.Equals(name, "image", StringComparison.Ordinal) && !HasDataImage(child))
            {
                child.Remove();
                continue;
            }

            CleanElement(child);
        }
    }

    private static bool HasDataImage(XElement image)
    {
        var href = image.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value;
        return href is not null && DataImage().IsMatch(href.Trim());
    }

    private static bool KeepAttribute(XElement owner, XAttribute attribute)
    {
        var name = attribute.Name.LocalName;
        var value = attribute.Value;
        if (attribute.IsNamespaceDeclaration)
        {
            return true;
        }

        if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) || attribute.Name.Namespace == XNamespace.Xml)
        {
            return false;
        }

        if (string.Equals(name, "href", StringComparison.OrdinalIgnoreCase))
        {
            var text = value.Trim();
            return text.StartsWith('#') || (string.Equals(owner.Name.LocalName, "image", StringComparison.Ordinal) && DataImage().IsMatch(text));
        }

        return !ScriptyCss().IsMatch(value) && !ExternalUrl().IsMatch(value) && !value.Contains("data:text", StringComparison.OrdinalIgnoreCase);
    }

    private static (int Width, int Height) Size(XElement root)
    {
        double? width = Pixels(root.Attribute("width")?.Value);
        double? height = Pixels(root.Attribute("height")?.Value);
        double? boxWidth = null;
        double? boxHeight = null;
        if (root.Attribute("viewBox")?.Value is { } viewBox)
        {
            var parts = viewBox.Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4
                && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var w)
                && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var h)
                && w > 0 && h > 0)
            {
                boxWidth = w;
                boxHeight = h;
            }
        }

        var ratio = boxWidth.HasValue && boxHeight.HasValue ? boxHeight.Value / boxWidth.Value : (double?)null;
        var finalWidth = width ?? boxWidth ?? (height.HasValue && ratio.HasValue ? height.Value / ratio.Value : 600);
        var finalHeight = height ?? (ratio.HasValue ? finalWidth * ratio.Value : boxHeight ?? 400);
        return (
            (int)Math.Clamp(Math.Round(finalWidth), 20, RenderLimits.MaxWidth),
            (int)Math.Clamp(Math.Round(finalHeight), 20, RenderLimits.MaxHeight));
    }

    private static double? Pixels(string? value)
    {
        var match = value is null ? null : PixelLength().Match(value);
        return match is { Success: true } && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;
    }
}
