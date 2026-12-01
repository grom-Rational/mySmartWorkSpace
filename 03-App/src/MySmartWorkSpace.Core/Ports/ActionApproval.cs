using System.Text.RegularExpressions;
using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.Core.Ports;

/// <summary>A consequential browser action the user has to allow first.</summary>
/// <param name="Action">Verb phrase for the card in the current language, e.g. "auf „Freigeben“ klicken" / "click “Approve”".</param>
/// <param name="PageUrl">Page the action happens on.</param>
/// <param name="ElementRef">Element to highlight in the browser; null for scripts.</param>
public sealed record ActionApprovalRequest(string Action, string? PageUrl, string? ElementRef = null);

/// <summary>Asks the user to allow a critical action. Waits without time limit; cancellation (Stop) throws.</summary>
public interface IActionApproval
{
    Task<bool> ApproveAsync(ActionApprovalRequest request, CancellationToken ct = default);
}

/// <summary>Detects critical actions by words in element or script names (spec 8.7).</summary>
public static partial class CriticalActions
{
    public static readonly IReadOnlyList<string> Words =
    [
        "genehmigen", "freigeben", "ablehnen", "löschen", "entfernen", "senden", "absenden", "buchen", "bestellen",
        "kaufen", "bezahlen", "unterschreiben", "bestätigen", "veröffentlichen",
        "approve", "release", "reject", "delete", "remove", "send", "submit", "book", "order", "buy", "pay", "sign",
        "confirm", "publish",
    ];

    /// <summary>Message returned to the agent when the user declined.</summary>
    public const string DeniedMessage =
        "DENIED: The user did not allow this action. Do NOT try to achieve it another way (other element, script, keyboard). " +
        "Tell the user that you stopped and ask how to proceed.";

    /// <summary>
    /// True if a word of <paramref name="text"/> starts with a critical word (so "Freigeben", "Rechnung freigeben",
    /// "Submit order", "delete_row", "approve-invoice" match, but "Design" or "Facebook" do not).
    /// </summary>
    public static bool IsCritical(string? text) => !string.IsNullOrWhiteSpace(text) && Pattern().IsMatch(text);

    // Word stems at the start of a word; short/ambiguous words must end there ("Buchungen", "Payment", "Sign in" are harmless).
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:genehmig|freigeb|freigab|ablehn|lösch|loesch|entfern|send(?:en)?(?!\p{L})|absend|buchen(?!\p{L})|bestell|kaufen(?!\p{L})|bezahl|unterschreib|bestätig|veröffentlich|approv|releas|reject|delet|remov|submit|book(?!\p{L})|order(?!\p{L})|buy(?!\p{L})|pay(?!\p{L})|sign(?!\p{L})(?!\s*(?:in|up|out|on)\b)|confirm|publish)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>
/// Browser decorator used for the agent: clicks and Enter on elements with a critical name need the user's approval.
/// Element names come from the latest snapshot the agent saw.
/// </summary>
public sealed class GuardedBrowser(IBrowserPort inner, IActionApproval approval) : IBrowserPort
{
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private string? _url;

    public IBrowserPort Inner => inner;

    public async Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default) => Remember(await inner.NavigateAsync(url, ct).ConfigureAwait(false));

    public async Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => Remember(await inner.SnapshotAsync(ct).ConfigureAwait(false));

    public async Task<string> ClickAsync(string elementRef, CancellationToken ct = default)
    {
        if (!await AllowAsync(elementRef, ClickVerb, ct).ConfigureAwait(false))
        {
            return CriticalActions.DeniedMessage;
        }

        return await inner.ClickAsync(elementRef, ct).ConfigureAwait(false);
    }

    public async Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default)
    {
        if (submit && !await AllowAsync(elementRef, EnterVerb, ct).ConfigureAwait(false))
        {
            return CriticalActions.DeniedMessage;
        }

        return await inner.TypeAsync(elementRef, text, submit, ct).ConfigureAwait(false);
    }

    public Task<string> ReadTextAsync(CancellationToken ct = default) => inner.ReadTextAsync(ct);

    public Task<DownloadedFile> DownloadAsync(string url, CancellationToken ct = default) => inner.DownloadAsync(url, ct);

    public Task<string> RunScriptAsync(string functionBody, string argsJson, CancellationToken ct = default) => inner.RunScriptAsync(functionBody, argsJson, ct);

    private async Task<bool> AllowAsync(string elementRef, string verb, CancellationToken ct)
    {
        string? name;
        lock (_names)
        {
            _names.TryGetValue(elementRef ?? string.Empty, out name);
        }

        if (name is null)
        {
            // Element not seen yet (e.g. page changed): look it up so a fresh "Löschen" button cannot slip through.
            await SnapshotAsync(ct).ConfigureAwait(false);
            lock (_names)
            {
                _names.TryGetValue(elementRef ?? string.Empty, out name);
            }
        }

        if (!CriticalActions.IsCritical(name))
        {
            return true;
        }

        var action = verb == ClickVerb
            ? Loc.T($"auf „{name}“ klicken", $"click “{name}”")
            : Loc.T($"in „{name}“ Enter drücken", $"press Enter in “{name}”");
        return await approval.ApproveAsync(new ActionApprovalRequest(action, _url, elementRef), ct).ConfigureAwait(false);
    }

    private const string ClickVerb = "click";
    private const string EnterVerb = "enter";

    private PageSnapshot Remember(PageSnapshot snapshot)
    {
        lock (_names)
        {
            _url = snapshot.Url;
            foreach (var e in snapshot.Elements)
            {
                _names[e.Ref] = string.IsNullOrWhiteSpace(e.Name) ? e.Role : e.Name;
            }
        }

        return snapshot;
    }
}
