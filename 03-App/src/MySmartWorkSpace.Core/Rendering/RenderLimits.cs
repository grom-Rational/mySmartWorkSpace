namespace MySmartWorkSpace.Core.Rendering;

/// <summary>Central limits for charts, diagrams, HTML/SVG and images shown in the chat.</summary>
public static class RenderLimits
{
    /// <summary>Maximum number of data points of a chart (all series together).</summary>
    public const int MaxDataPoints = 5000;

    public const int MaxSeries = 20;

    public const int MaxLabels = 500;

    public const int MaxTextLength = 200;

    public const int MaxMermaidSource = 20_000;

    public const int MaxHtmlSource = 200_000;

    public const int MaxSvgSource = 400_000;

    /// <summary>Width of the rendered picture in CSS pixels (it is captured at double density).</summary>
    public const int DefaultWidth = 760;

    public const int MaxWidth = 2000;

    public const int MaxHeight = 4000;

    public static readonly TimeSpan RenderTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Maximum size of an image fetched from the web after the user clicked "Bild laden".</summary>
    public const long MaxWebImageBytes = 10L * 1024 * 1024;

    public const long MaxLocalImageBytes = 20L * 1024 * 1024;

    public const int MaxDataUrlBytes = 5 * 1024 * 1024;
}
