using System.Text;
using System.Text.RegularExpressions;

namespace MySmartWorkSpace.Core.Agent;

/// <summary>
/// Makes the labels of knowledge entries and skills safe to put into the system prompt and into the index: one line, no hidden
/// characters, no markup that could form a heading, link or tag, and a length limit. What the model writes into a title can then
/// not turn into an instruction in the prompt of every later chat.
/// </summary>
public static partial class KnowledgeText
{
    public const int MaxTitle = 100;
    public const int MaxKeyword = 40;
    public const int MaxKeywords = 10;
    public const int MaxContent = 20000;

    /// <summary>A single line of at most <paramref name="max"/> characters without hidden characters or markup (<c>*</c>, backticks, brackets, angle brackets).</summary>
    public static string OneLine(string? text, int max)
    {
        var clean = UntrustedContent.Clean(text, out _);
        var sb = new StringBuilder(clean.Length);
        foreach (var c in clean)
        {
            sb.Append(c is '\r' or '\n' or '\t' or '*' or '`' or '[' or ']' or '<' or '>' or '|' ? ' ' : c);
        }

        var line = Spaces().Replace(sb.ToString(), " ").Trim().TrimStart('#', '-', '+', '=', '>').Trim();
        return line.Length <= max ? line : line[..max].TrimEnd() + "…";
    }

    public static string Title(string? title) => OneLine(title, MaxTitle);

    /// <summary>Cleaned keywords: at most <see cref="MaxKeywords"/>, each at most <see cref="MaxKeyword"/> characters, no duplicates, none empty.</summary>
    public static IReadOnlyList<string> Keywords(IEnumerable<string>? keywords) =>
        [.. (keywords ?? []).SelectMany(k => (k ?? string.Empty).Split(',')).Select(k => OneLine(k, MaxKeyword)).Where(k => k.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxKeywords)];

    /// <summary>Stored content: hidden characters removed and forged tags of the app made harmless (it stays readable Markdown).</summary>
    public static string Content(string? content) => UntrustedContent.Neutralize(UntrustedContent.Clean(content, out _)).Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
