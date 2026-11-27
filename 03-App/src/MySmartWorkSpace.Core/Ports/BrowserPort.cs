namespace MySmartWorkSpace.Core.Ports;

/// <summary>An interactive element found on the current page, addressable via <see cref="Ref"/>.</summary>
public sealed record PageElement(string Ref, string Role, string Name, string? Value = null);

public sealed record PageSnapshot(string Url, string Title, IReadOnlyList<PageElement> Elements, string TextExcerpt);

/// <summary>A file fetched with the browser's session (cookies / SSO).</summary>
public sealed record DownloadedFile(string Url, string FileName, string? ContentType, byte[] Content);

/// <summary>The browser shared by user and agent. All methods are safe to call from any thread.</summary>
public interface IBrowserPort
{
    Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default);
    Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default);
    Task<string> ClickAsync(string elementRef, CancellationToken ct = default);
    Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default);
    Task<string> ReadTextAsync(CancellationToken ct = default);

    /// <summary>Downloads a URL in the background using the browser's login session, without navigating.</summary>
    Task<DownloadedFile> DownloadAsync(string url, CancellationToken ct = default) =>
        throw new NotSupportedException("This browser cannot download files.");

    /// <summary>
    /// Runs <paramref name="functionBody"/> as the body of <c>async (args) =&gt; { ... }</c> in the current page
    /// and returns the awaited result serialized as JSON ("null" for undefined).
    /// </summary>
    Task<string> RunScriptAsync(string functionBody, string argsJson, CancellationToken ct = default) =>
        throw new NotSupportedException("This browser cannot run scripts.");
}
