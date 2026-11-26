using System.ComponentModel;
using Grom.Core.Agent;
using Microsoft.Copilot;
using Microsoft.Extensions.AI;

namespace Grom.Copilot;

/// <summary>Exposes <see cref="AgentToolbox"/> to the Copilot runtime as custom tools.</summary>
internal static class CopilotTools
{
    public static List<AIFunction> Create(AgentToolbox box)
    {
        var noPrompt = new CopilotToolOptions { SkipPermission = true };
        return
        [
            Tool("knowledge_search", "Search the project knowledge base (learned workflows, facts, preferences). Returns titles and slugs.",
                ([Description("Search terms")] string query, CancellationToken ct) => box.KnowledgeSearchAsync(query, ct), noPrompt),
            Tool("knowledge_read", "Read the full content of a knowledge base entry by slug or title.",
                ([Description("Slug or exact title of the entry")] string slug, CancellationToken ct) => box.KnowledgeReadAsync(slug, ct), noPrompt),
            Tool("knowledge_save", "Save or update a knowledge base entry. ONLY call this when the user explicitly asked to remember or save something.",
                ([Description("Short descriptive title; an existing entry with the same title is updated")] string title,
                 [Description("Comma separated keywords")] string keywords,
                 [Description("Markdown content, ideally step-by-step instructions that work without further explanation")] string content,
                 CancellationToken ct) => box.KnowledgeSaveAsync(title, keywords, content, ct), noPrompt),
            Tool("browser_navigate", "Open a URL in the shared browser panel and return a snapshot of the loaded page.",
                ([Description("Absolute URL, e.g. https://example.com")] string url, CancellationToken ct) => box.BrowserNavigateAsync(url, ct), noPrompt),
            Tool("browser_snapshot", "Return URL, title, interactive elements (with refs) and a visible-text excerpt of the current page.",
                (CancellationToken ct) => box.BrowserSnapshotAsync(ct), noPrompt),
            Tool("browser_click", "Click an element of the current page by its ref from the latest snapshot.",
                ([Description("Element ref, e.g. e12")] string elementRef, CancellationToken ct) => box.BrowserClickAsync(elementRef, ct), noPrompt),
            Tool("browser_type", "Type text into an input/textarea by ref (replaces the current value). Optionally submit with Enter.",
                ([Description("Element ref, e.g. e7")] string elementRef,
                 [Description("Text to enter")] string text,
                 [Description("Press Enter / submit the form afterwards")] bool submit,
                 CancellationToken ct) => box.BrowserTypeAsync(elementRef, text, submit, ct), noPrompt),
            Tool("browser_read_text", "Return the full visible text of the current page (for reading content).",
                (CancellationToken ct) => box.BrowserReadTextAsync(ct), noPrompt),
        ];
    }

    private static AIFunction Tool(string name, string description, Delegate handler, CopilotToolOptions options) =>
        CopilotTool.DefineTool(handler, toolOptions: options, factoryOptions: new AIFunctionFactoryOptions { Name = name, Description = description });
}
