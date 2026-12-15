using System.Text.RegularExpressions;

namespace MySmartWorkSpace.Core.Ports;

/// <summary>
/// What the user asked for in the current turn. Only the user's own messages count (typed or steered in), never text from pages, files or
/// tool results, so a source cannot talk the model into "saving on request". Knowledge is saved without a card only when the user asked
/// to remember something in this turn; at most <see cref="MaxSavesPerTurn"/> saves per turn either way.
/// </summary>
public sealed partial class UserIntent
{
    public const int MaxSavesPerTurn = 3;

    private readonly object _lock = new();
    private bool _remember;
    private int _saves;

    /// <summary>Starts a turn. <paramref name="userText"/> is the user's message; null for turns the app starts itself (such as the skill review).</summary>
    public void BeginTurn(string? userText)
    {
        lock (_lock)
        {
            _remember = IsRememberRequest(userText);
            _saves = 0;
        }
    }

    /// <summary>Adds a message the user steers into the running turn.</summary>
    public void Add(string? userText)
    {
        if (IsRememberRequest(userText))
        {
            lock (_lock)
            {
                _remember = true;
            }
        }
    }

    public bool RememberRequested
    {
        get
        {
            lock (_lock)
            {
                return _remember;
            }
        }
    }

    /// <summary>Counts one save of this turn; false once the limit is reached.</summary>
    public bool TrySpendSave()
    {
        lock (_lock)
        {
            if (_saves >= MaxSavesPerTurn)
            {
                return false;
            }

            _saves++;
            return true;
        }
    }

    /// <summary>"/remember", "merk dir …", "speicher das", "remember this", "save that" and similar.</summary>
    public static bool IsRememberRequest(string? text) => !string.IsNullOrWhiteSpace(text) && Trigger().IsMatch(text);

    [GeneratedRegex(
        @"(?<![\w/])/remember\b|\bmerk(?:e|t)?\s+(?:dir|euch|das|es|dies|diese[sn]?)\b|\bmerk\s+dir\b|\bspeicher(?:e|n)?\s+(?:das|dies|diese[sn]?|es)\b|\bnotier(?:e)?\s+dir\b|\bremember\s+(?:this|that|it|to)\b|\bsave\s+(?:this|that|it)\s+(?:to|in|as)\s+(?:the\s+)?(?:knowledge|memory)\b|\bplease\s+remember\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Trigger();
}
