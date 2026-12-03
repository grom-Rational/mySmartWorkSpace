using System.Security.Cryptography;
using System.Text;

namespace MySmartWorkSpace.App.Render;

public enum RenderKind
{
    /// <summary>Payload = Chart.js configuration (JSON) built by the app from a validated chart description.</summary>
    Chart,

    /// <summary>Payload = Mermaid diagram text.</summary>
    Mermaid,

    /// <summary>Payload = already sanitized HTML fragment.</summary>
    Html,

    /// <summary>Payload = already sanitized SVG document.</summary>
    Svg,
}

/// <summary>What to draw. <paramref name="Height"/> is only used by charts (CSS pixels).</summary>
public sealed record RenderRequest(RenderKind Kind, string Payload, bool Dark, int Width, int Height = 0)
{
    /// <summary>Same request → same picture; used as cache key.</summary>
    public string CacheKey => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Kind}|{Dark}|{Width}|{Height}|{Payload}")));
}

/// <summary>A picture (PNG at double density) or an error text; <see cref="Svg"/> is set when a vector version exists.</summary>
public sealed record RenderResult(byte[]? Png, int PixelWidth, int PixelHeight, string? Svg, string? Error)
{
    public bool IsSuccess => Png is not null && Error is null;

    public static RenderResult Failure(string error) => new(null, 0, 0, null, error);
}

/// <summary>Draws charts, diagrams and HTML/SVG to pictures. Never throws for bad input: problems come back as <see cref="RenderResult.Error"/>.</summary>
public interface IRenderService
{
    Task<RenderResult> RenderAsync(RenderRequest request, CancellationToken ct = default);

    /// <summary>The finished picture if this exact request was already drawn successfully (no waiting); the chat re-renders its text often.</summary>
    RenderResult? TryGetCached(RenderRequest request);
}

/// <summary>The render service the chat uses; null in tests, then the blocks stay plain code.</summary>
public static class RenderServices
{
    public static IRenderService? Current { get; set; }
}
