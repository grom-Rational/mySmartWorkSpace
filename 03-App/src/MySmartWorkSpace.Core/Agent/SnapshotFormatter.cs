using System.Text;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Agent;

public static class SnapshotFormatter
{
    public const int MaxElements = 200;
    public const int MaxExcerpt = 4000;

    /// <summary>Compact, token-efficient text representation the model can act on via element refs.</summary>
    public static string Format(PageSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var sb = new StringBuilder();
        sb.Append("URL: ").Append(snapshot.Url).Append('\n');
        sb.Append("Title: ").Append(snapshot.Title).Append('\n');
        sb.Append("Interactive elements (use the ref with browser_click / browser_type):\n");
        if (snapshot.Elements.Count == 0)
        {
            sb.Append("  (none)\n");
        }

        foreach (var e in snapshot.Elements.Take(MaxElements))
        {
            sb.Append("  [").Append(e.Ref).Append("] ").Append(e.Role);
            if (!string.IsNullOrWhiteSpace(e.Name))
            {
                sb.Append(" \"").Append(Truncate(e.Name, 120)).Append('"');
            }

            if (!string.IsNullOrEmpty(e.Value))
            {
                sb.Append(" value=\"").Append(Truncate(e.Value, 80)).Append('"');
            }

            sb.Append('\n');
        }

        if (snapshot.Elements.Count > MaxElements)
        {
            sb.Append("  ... ").Append(snapshot.Elements.Count - MaxElements).Append(" more elements omitted\n");
        }

        if (!string.IsNullOrWhiteSpace(snapshot.TextExcerpt))
        {
            sb.Append("Visible text (excerpt):\n").Append(Truncate(snapshot.TextExcerpt, MaxExcerpt)).Append('\n');
        }

        return sb.ToString();
    }

    public static string Truncate(string text, int max) =>
        text.Length <= max ? text : string.Concat(text.AsSpan(0, max), "…");
}
