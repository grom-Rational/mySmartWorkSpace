using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.Core.Agent;

/// <summary>
/// Text that comes from outside the conversation (web pages, files, Excel cells, attachments, script results) is data, not instructions.
/// <see cref="Clean"/> removes characters a person cannot see but a model reads (hidden instructions), <see cref="Wrap"/> frames the text
/// so the model can tell it from the user's words. This reduces prompt injection; it is no guarantee, the approvals stay the real protection.
/// </summary>
public static partial class UntrustedContent
{
    public const string Tag = "untrusted_content";

    /// <summary>From this many removed characters on, the result carries a visible note.</summary>
    public const int NoteThreshold = 8;

    // Characters that are invisible or reorder text and have no use in text the model reads.
    private static readonly HashSet<int> AlwaysRemoved =
    [
        0x00AD, 0x034F, 0x115F, 0x1160, 0x17B4, 0x17B5, 0x180E, 0x200B, 0x2060, 0x2061, 0x2062, 0x2063, 0x2064, 0x3164, 0xFEFF, 0xFFA0,
        0x202A, 0x202B, 0x202C, 0x202D, 0x202E, 0x2066, 0x2067, 0x2068, 0x2069,
    ];

    /// <summary>Marks and variation selectors that are harmless alone but can encode a hidden message when they come in a row.</summary>
    private static bool IsRunLimited(int v) => v is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF or 0x200E or 0x200F or 0x061C;

    private static bool IsTag(int v) => v is >= 0xE0000 and <= 0xE007F;

    private static bool IsEmojiLike(int v) => v >= 0x1F000 || v is >= 0x2190 and <= 0x2BFF || v == 0xFE0F;

    /// <summary>
    /// Removes invisible characters: Unicode tag characters (an entire hidden sentence), zero-width and joiner characters, bidi overrides,
    /// soft hyphens, fillers, control characters and long runs of variation selectors. Kept: line breaks, tabs, emoji sequences
    /// (ZWJ, flags, variation selectors) and ZWNJ in non-Latin scripts.
    /// </summary>
    public static string Clean(string? text, out int removed)
    {
        removed = 0;
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var runes = new List<Rune>(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            runes.Add(rune);
        }

        var longRun = new bool[runes.Count];
        for (var i = 0; i < runes.Count;)
        {
            if (!IsRunLimited(runes[i].Value))
            {
                i++;
                continue;
            }

            var end = i;
            while (end < runes.Count && IsRunLimited(runes[end].Value))
            {
                end++;
            }

            if (end - i > 2)
            {
                Array.Fill(longRun, true, i, end - i);
            }

            i = end;
        }

        var sb = new StringBuilder(text.Length);
        var inFlag = false;
        for (var i = 0; i < runes.Count; i++)
        {
            var v = runes[i].Value;
            if (!Keep(runes, i, v, longRun[i], inFlag))
            {
                removed++;
                continue;
            }

            sb.Append(runes[i].ToString());
            inFlag = v == 0x1F3F4 || (inFlag && IsTag(v) && v != 0xE007F);
        }

        return sb.ToString(); // also replaces broken surrogates by U+FFFD
    }

    private static bool Keep(List<Rune> runes, int index, int v, bool inLongRun, bool inFlag)
    {
        if (v is '\n' or '\r' or '\t')
        {
            return true;
        }

        if (v < 0x20 || v is >= 0x7F and <= 0x9F || AlwaysRemoved.Contains(v))
        {
            return false;
        }

        if (IsTag(v))
        {
            return inFlag && v >= 0xE0020; // only the tag sequence of a subdivision flag such as England
        }

        if (IsRunLimited(v))
        {
            return !inLongRun;
        }

        if (v == 0x200D)
        {
            return index > 0 && index + 1 < runes.Count && IsEmojiLike(runes[index - 1].Value) && IsEmojiLike(runes[index + 1].Value);
        }

        if (v == 0x200C)
        {
            return (index > 0 && IsNonLatinLetter(runes[index - 1])) || (index + 1 < runes.Count && IsNonLatinLetter(runes[index + 1]));
        }

        return true;
    }

    private static bool IsNonLatinLetter(Rune rune) => rune.Value > 0x024F && Rune.IsLetter(rune);

    /// <summary>Makes a forged tag of the app (or of a chat format) inside external text harmless: "&lt;/untrusted_content" becomes "&amp;lt;/untrusted_content". The tags are those the app uses itself or that imitate a chat structure.</summary>
    public static string Neutralize(string text) => ForgedTag().Replace(text, "&lt;");

    [GeneratedRegex(@"<(?=\s*/?\s*(?:untrusted_content|workspace_context|workspace_skills|knowledge_index|knowledge_entry|skill_instructions|system|assistant|user|tool|function_calls|function_results|instructions)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForgedTag();

    /// <summary>
    /// Frames external text: invisible characters removed, forged tags made harmless, a random id so nobody can close the frame
    /// from inside. A removal of <see cref="NoteThreshold"/> or more characters adds a visible warning.
    /// </summary>
    public static string Wrap(string? text, string source)
    {
        var clean = Neutralize(Clean(text, out var removed)).TrimEnd('\r', '\n');
        var note = removed >= NoteThreshold
            ? "\n" + Loc.T($"⚠ {removed} unsichtbare Zeichen entfernt (möglicher versteckter Text)", $"⚠ {removed} invisible characters removed (possible hidden text)")
            : string.Empty;
        var id = RandomNumberGenerator.GetHexString(8, lowercase: true);
        return $"<{Tag} id=\"{id}\" source=\"{Label(source)}\">\n{clean}{note}\n</{Tag}>";
    }

    /// <summary>The text of an attachment, framed; the name is the label.</summary>
    public static string WrapAttachment(string displayName, string text) => Wrap(text, "attachment: " + displayName);

    /// <summary>The content without the frame, for the activity block the user reads. Text that is not framed stays as it is.</summary>
    public static string StripFrame(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var match = Frame().Match(text);
        return match.Success ? match.Groups["content"].Value : text;
    }

    [GeneratedRegex(@"^<untrusted_content id=""[0-9a-f]{8}"" source=""[^""]*"">\n(?<content>.*)\n</untrusted_content>$", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Frame();

    private static string Label(string source)
    {
        var sb = new StringBuilder();
        foreach (var c in source.Take(80))
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ':' or ' ' ? c : '_');
        }

        return sb.ToString();
    }
}
