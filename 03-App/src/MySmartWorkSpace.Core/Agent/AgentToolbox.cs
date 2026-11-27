using System.Text;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Agent;

/// <summary>
/// SDK-independent implementation of every tool the agent can call.
/// Adapters (e.g. Copilot SDK) only wrap these methods; all behaviour is unit-testable here.
/// Errors are returned as text so the model can react instead of the turn failing.
/// </summary>
public sealed class AgentToolbox(IKnowledgeBase knowledge, IBrowserPort browser)
{
    public static readonly IReadOnlyList<string> ToolNames =
    [
        "knowledge_search", "knowledge_read", "knowledge_save",
        "browser_navigate", "browser_snapshot", "browser_click", "browser_type", "browser_read_text",
    ];

    public async Task<string> KnowledgeSearchAsync(string query, CancellationToken ct = default)
    {
        var hits = await knowledge.SearchAsync(query, 5, ct).ConfigureAwait(false);
        if (hits.Count == 0)
        {
            return $"No knowledge entries match '{query}'.";
        }

        var sb = new StringBuilder();
        foreach (var e in hits)
        {
            sb.Append("- ").Append(e.Title).Append(" (slug: ").Append(e.Slug).Append(')');
            if (e.Keywords.Count > 0)
            {
                sb.Append(" — ").Append(string.Join(", ", e.Keywords));
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    public async Task<string> KnowledgeReadAsync(string slugOrTitle, CancellationToken ct = default)
    {
        var entry = await knowledge.ReadAsync(slugOrTitle, ct).ConfigureAwait(false);
        return entry is null
            ? $"No knowledge entry '{slugOrTitle}' found. Use knowledge_search to find the right slug."
            : $"# {entry.Title}\nKeywords: {string.Join(", ", entry.Keywords)}\n\n{entry.Content}";
    }

    public async Task<string> KnowledgeSaveAsync(string title, string keywords, string content, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(content))
        {
            return "Error: title and content are required.";
        }

        var entry = await knowledge.SaveAsync(title, (keywords ?? string.Empty).Split(','), content, ct).ConfigureAwait(false);
        return $"Saved knowledge entry '{entry.Title}' (slug: {entry.Slug}).";
    }

    public Task<string> BrowserNavigateAsync(string url, CancellationToken ct = default) =>
        Guard(async () =>
        {
            var normalized = NormalizeUrl(url);
            return SnapshotFormatter.Format(await browser.NavigateAsync(normalized, ct).ConfigureAwait(false));
        });

    public Task<string> BrowserSnapshotAsync(CancellationToken ct = default) =>
        Guard(async () => SnapshotFormatter.Format(await browser.SnapshotAsync(ct).ConfigureAwait(false)));

    public Task<string> BrowserClickAsync(string elementRef, CancellationToken ct = default) =>
        Guard(() => browser.ClickAsync(elementRef, ct));

    public Task<string> BrowserTypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) =>
        Guard(() => browser.TypeAsync(elementRef, text ?? string.Empty, submit, ct));

    public Task<string> BrowserReadTextAsync(CancellationToken ct = default) =>
        Guard(async () => SnapshotFormatter.Truncate(await browser.ReadTextAsync(ct).ConfigureAwait(false), 20000));

    /// <summary>Accepts "example.com" as well as absolute http(s)/file URLs.</summary>
    public static string NormalizeUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("URL is required.");
        }

        var trimmed = url.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var abs) && abs.Scheme is "http" or "https" or "file")
        {
            return abs.AbsoluteUri;
        }

        if (Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out var https) && https.Host.Contains('.'))
        {
            return https.AbsoluteUri;
        }

        throw new ArgumentException($"'{url}' is not a valid http(s) URL.");
    }

    private static async Task<string> Guard(Func<Task<string>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return $"Error: {ex.Message}";
        }
    }
}
