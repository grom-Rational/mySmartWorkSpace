using System.Text.RegularExpressions;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Skills;

namespace MySmartWorkSpace.Core.Agent;

/// <summary>
/// The only way the model saves knowledge. "Only when the user asks" is enforced here instead of being asked for in a prompt:
/// if the user asked to remember something in this turn the entry is saved at once and shown in the chat with Show/Undo;
/// otherwise the user has to approve a card with the content (a diff when an entry is replaced). Without an approval channel
/// nothing is saved. Entries are cleaned (hidden characters, forged tags), limited in size and keep a record of their origin.
/// </summary>
public sealed partial class KnowledgeSaveGate(IKnowledgeBase knowledge, IActionApproval? approval, IUserDisplay? display, UserIntent? intent, string? chatId)
{
    public async Task<string> SaveAsync(string title, string keywords, string content, CancellationToken ct = default)
    {
        var cleanTitle = KnowledgeText.Title(title);
        if (cleanTitle.Length == 0 || string.IsNullOrWhiteSpace(content))
        {
            return "Error: title and content are required.";
        }

        var cleanContent = KnowledgeText.Content(content);
        if (cleanContent.Length == 0)
        {
            return "Error: title and content are required.";
        }

        if (cleanContent.Length > KnowledgeText.MaxContent)
        {
            return $"Error: the entry is too long ({cleanContent.Length} > {KnowledgeText.MaxContent} characters). Condense it or split it into several entries.";
        }

        var cleanKeywords = KnowledgeText.Keywords((keywords ?? string.Empty).Split(','));
        var requested = intent?.RememberRequested == true;
        if (!requested && approval is null)
        {
            return "Error: knowledge can only be saved when the user asks for it or approves it, and neither is possible here.";
        }

        if (intent is not null && !intent.TrySpendSave())
        {
            return $"Error: at most {UserIntent.MaxSavesPerTurn} knowledge entries can be saved per turn.";
        }

        var origin = KnowledgeOrigin.Requested;
        if (!requested)
        {
            var existing = await knowledge.ReadAsync(cleanTitle, ct).ConfigureAwait(false);
            var request = new ActionApprovalRequest(
                Loc.T($"Wissen speichern: „{cleanTitle}“", $"save knowledge: “{cleanTitle}”"),
                null,
                Details: Review(cleanContent, existing),
                AllowText: Loc.T("Speichern", "Save"));
            if (!await approval!.ApproveAsync(request, ct).ConfigureAwait(false))
            {
                return CriticalActions.DeniedMessage;
            }

            origin = KnowledgeOrigin.Approved;
        }

        var result = await knowledge.SaveAsync(cleanTitle, cleanKeywords, cleanContent, origin, chatId, ct).ConfigureAwait(false);
        if (display is not null)
        {
            await display.ShowKnowledgeAsync(new KnowledgeNotice(
                Guid.NewGuid().ToString("N"), KnowledgeSource.Knowledge, result.Entry.Slug, result.Entry.Title, result.PreviousVersion, origin == KnowledgeOrigin.Requested ? "requested" : "approved"), ct).ConfigureAwait(false);
        }

        return $"Saved knowledge entry '{result.Entry.Title}' (slug: {result.Entry.Slug}).";
    }

    /// <summary>What the card shows: the app's own checks and the text (as a diff when an entry is replaced).</summary>
    internal static ApprovalDetails Review(string content, KnowledgeEntry? existing)
    {
        var oldHosts = existing is null ? [] : Hosts(existing.Content).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newHosts = Hosts(content).Where(h => !oldHosts.Contains(h)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var warned = new HashSet<int>();
        var lines = ScriptAnalyzer.SplitLines(content);
        for (var i = 0; i < lines.Length; i++)
        {
            if (Hosts(lines[i]).Any(h => newHosts.Contains(h, StringComparer.OrdinalIgnoreCase)))
            {
                warned.Add(i + 1);
            }
        }

        var code = ScriptReview.Code(content, existing?.Content, warned);
        var checks = new List<ApprovalCheck>();
        if (existing is null)
        {
            checks.Add(new ApprovalCheck(Loc.T($"Neuer Eintrag ({lines.Length} Zeilen)", $"New entry ({lines.Length} lines)"), CheckLevel.Notice));
        }
        else
        {
            var added = code.Count(l => l.Kind == CodeLineKind.Added);
            var removed = code.Count(l => l.Kind == CodeLineKind.Removed);
            checks.Add(new ApprovalCheck(Loc.T($"Ersetzt den vorhandenen Eintrag (+{added} / −{removed} Zeilen)", $"Replaces the existing entry (+{added} / −{removed} lines)"), CheckLevel.Notice));
            if (existing.Origin == KnowledgeOrigin.Modified)
            {
                checks.Add(new ApprovalCheck(Loc.T("Der vorhandene Eintrag wurde außerhalb der App geändert.", "The existing entry was changed outside the app."), CheckLevel.Warning));
            }
        }

        foreach (var host in newHosts)
        {
            checks.Add(new ApprovalCheck(Loc.T($"Enthält eine Adresse, die vorher nicht im Eintrag stand: {host}", $"Contains an address that was not in the entry before: {host}"), CheckLevel.Warning));
        }

        return new ApprovalDetails(null, checks, code, checks.Any(c => c.Level == CheckLevel.Warning));
    }

    private static IEnumerable<string> Hosts(string text) =>
        Address().Matches(text).Select(m => m.Groups[1].Value.ToLowerInvariant());

    [GeneratedRegex(@"https?://([^/\s)>\]""'`:?#]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();
}
