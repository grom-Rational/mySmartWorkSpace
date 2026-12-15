using System.ComponentModel;
using MySmartWorkSpace.Core.Agent;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Skills;

/// <summary>Persistent project memory (search, read, save). Saving goes through <see cref="KnowledgeSaveGate"/>.</summary>
public sealed class KnowledgeSkill : ISkill
{
    public KnowledgeSkill(IKnowledgeBase knowledge, IActionApproval? approval = null, IUserDisplay? display = null, UserIntent? intent = null, string? chatId = null)
    {
        var box = new AgentToolbox(knowledge, NullBrowser.Instance);
        var gate = new KnowledgeSaveGate(knowledge, approval, display, intent, chatId);
        Tools =
        [
            new("knowledge_search", "Search the project knowledge base (learned workflows, facts, preferences). Returns titles and slugs.",
                ([Description("Search terms")] string query, CancellationToken ct) => box.KnowledgeSearchAsync(query, ct), Trust: ResultTrust.Trusted),
            new("knowledge_read", "Read the full content of a knowledge base entry by slug or title.",
                ([Description("Slug or exact title of the entry")] string slug, CancellationToken ct) => box.KnowledgeReadAsync(slug, ct), Trust: ResultTrust.Trusted),
            new("knowledge_save", "Save or update a knowledge base entry. ONLY call this when the user explicitly asked to remember or save something. If the user did not ask in this message, the app shows the user a card to approve.",
                ([Description("Short descriptive title; an existing entry with the same title is updated")] string title,
                 [Description("Comma separated keywords")] string keywords,
                 [Description("Markdown content, ideally step-by-step instructions that work without further explanation")] string content,
                 CancellationToken ct) => gate.SaveAsync(title, keywords, content, ct), Trust: ResultTrust.Trusted),
        ];
    }

    public string Name => "knowledge";

    public string Description => "Persistent memory of this project (learned workflows, facts, preferences).";

    public string? Instructions => null; // covered by the base system prompt

    public IReadOnlyList<AgentTool> Tools { get; }
}

/// <summary>Drives the browser panel shared with the user.</summary>
public sealed class BrowserSkill : ISkill
{
    public BrowserSkill(IBrowserPort browser)
    {
        var box = new AgentToolbox(NullKnowledge.Instance, browser);
        Tools =
        [
            new("browser_navigate", "Open a URL in the shared browser panel and return a snapshot of the loaded page.",
                ([Description("Absolute URL, e.g. https://example.com")] string url, CancellationToken ct) => box.BrowserNavigateAsync(url, ct), Trust: ResultTrust.Untrusted),
            new("browser_snapshot", "Return URL, title, interactive elements (with refs) and a visible-text excerpt of the current page.",
                (CancellationToken ct) => box.BrowserSnapshotAsync(ct), Trust: ResultTrust.Untrusted),
            new("browser_click", "Click an element of the current page by its ref from the latest snapshot.",
                ([Description("Element ref, e.g. e12")] string elementRef, CancellationToken ct) => box.BrowserClickAsync(elementRef, ct), Trust: ResultTrust.Untrusted),
            new("browser_type", "Type text into an input/textarea by ref (replaces the current value). Optionally submit with Enter.",
                ([Description("Element ref, e.g. e7")] string elementRef,
                 [Description("Text to enter")] string text,
                 [Description("Press Enter / submit the form afterwards")] bool submit,
                 CancellationToken ct) => box.BrowserTypeAsync(elementRef, text, submit, ct), Trust: ResultTrust.Untrusted),
            new("browser_read_text", "Return the full visible text of the current page (for reading content).",
                (CancellationToken ct) => box.BrowserReadTextAsync(ct), Trust: ResultTrust.Untrusted),
        ];
    }

    public string Name => "browser";

    public string Description => "Operate the browser panel the user also sees (navigate, read, click, type).";

    public string? Instructions => null; // covered by the base system prompt

    public IReadOnlyList<AgentTool> Tools { get; }
}

internal sealed class NullBrowser : IBrowserPort
{
    public static readonly NullBrowser Instance = new();

    public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => throw new NotSupportedException();

    public Task<string> ClickAsync(string elementRef, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<string> ReadTextAsync(CancellationToken ct = default) => throw new NotSupportedException();
}

internal sealed class NullKnowledge : IKnowledgeBase
{
    public static readonly NullKnowledge Instance = new();

    public Task<IReadOnlyList<Domain.KnowledgeEntry>> ListAsync(CancellationToken ct = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<Domain.KnowledgeEntry>> SearchAsync(string query, int maxResults = 5, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Domain.KnowledgeEntry?> ReadAsync(string slugOrTitle, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<Domain.KnowledgeEntry> SaveAsync(string title, IEnumerable<string> keywords, string content, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<string> GetIndexMarkdownAsync(CancellationToken ct = default) => throw new NotSupportedException();

    public Task<bool> DeleteAsync(string slug, CancellationToken ct = default) => throw new NotSupportedException();
}
