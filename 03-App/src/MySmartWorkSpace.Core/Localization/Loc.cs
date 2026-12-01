using System.Globalization;

namespace MySmartWorkSpace.Core.Localization;

/// <summary>
/// Interface language of the app: German (default) or English. <see cref="T"/> picks the text of the current language;
/// <see cref="Changed"/> is raised (on the calling thread) when the language is switched, so views can update live.
/// </summary>
public static class Loc
{
    public const string German = "de";
    public const string English = "en";

    private static volatile string _language = German;

    /// <summary>Raised after <see cref="Language"/> changed to a different value.</summary>
    public static event EventHandler? Changed;

    public static string Language
    {
        get => _language;
        set
        {
            var normalized = Normalize(value);
            if (_language == normalized)
            {
                return;
            }

            _language = normalized;
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    public static bool IsEnglish => _language == English;

    public static CultureInfo Culture => CultureInfo.GetCultureInfo(IsEnglish ? "en-GB" : "de-DE");

    /// <summary>"en" for English (case-insensitive), otherwise "de".</summary>
    public static string Normalize(string? language) =>
        string.Equals(language?.Trim(), English, StringComparison.OrdinalIgnoreCase) ? English : German;

    public static string T(string de, string en) => IsEnglish ? en : de;
}
