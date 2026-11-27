using System.Runtime.InteropServices;
using System.Text;

namespace MySmartWorkSpace.App.ViewModels;

/// <summary>Texts of the start screen (greeting, first name, saying of the day).</summary>
public static class StartScreen
{
    private static readonly string[] Sayings =
    [
        "Wer A sagt, muss nicht B sagen. Er kann auch erkennen, dass A falsch war. – Bertolt Brecht",
        "Einfachheit ist die höchste Stufe der Vollendung. – Leonardo da Vinci",
        "Der beste Weg, die Zukunft vorauszusagen, ist, sie zu gestalten. – Willy Brandt",
        "Auch aus Steinen, die einem in den Weg gelegt werden, kann man Schönes bauen. – Goethe",
        "Es ist nicht wenig Zeit, die wir haben, sondern viel Zeit, die wir nicht nutzen. – Seneca",
        "Phantasie ist wichtiger als Wissen, denn Wissen ist begrenzt. – Albert Einstein",
        "Wer immer tut, was er schon kann, bleibt immer das, was er schon ist. – Henry Ford",
        "Ordnung ist das halbe Leben – die andere Hälfte erledigt Sparky.",
        "Man muss das Unmögliche versuchen, um das Mögliche zu erreichen. – Hermann Hesse",
        "Nichts ist so beständig wie der Wandel. – Heraklit",
        "Kleine Taten, die man ausführt, sind besser als große, die man plant. – George C. Marshall",
        "Das Geheimnis des Vorankommens besteht darin, den ersten Schritt zu tun. – Mark Twain",
        "Qualität ist kein Zufall, sie ist immer das Ergebnis angestrengten Denkens. – John Ruskin",
        "Automatisiere das Langweilige, damit Zeit für das Wichtige bleibt.",
    ];

    public static string Greeting(DateTime now, string? firstName)
    {
        var part = now.Hour switch
        {
            < 5 => "Gute Nacht",
            < 11 => "Guten Morgen",
            < 18 => "Guten Tag",
            _ => "Guten Abend",
        };
        return string.IsNullOrWhiteSpace(firstName) ? part : $"{part}, {firstName}";
    }

    /// <summary>Changes once per day, stable within a day.</summary>
    public static string SayingOfTheDay(DateOnly day) => Sayings[day.DayNumber % Sayings.Length];

    /// <summary>
    /// First name from a Windows display name: "Groll, Michael" → Michael; "Groll Michael" / "Michael Groll"
    /// → the part that is not contained in the account name (mgroll); otherwise the first word.
    /// </summary>
    public static string? FirstName(string? displayName, string? userName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return string.IsNullOrWhiteSpace(userName) ? null : Capitalize(userName.Split('.', '_')[0]);
        }

        var comma = displayName.Split(',', 2, StringSplitOptions.TrimEntries);
        if (comma.Length == 2 && comma[1].Length > 0)
        {
            return comma[1].Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        }

        var words = displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1 && !string.IsNullOrWhiteSpace(userName))
        {
            var user = userName.ToLowerInvariant();
            var notInAccount = words.Where(w => !user.Contains(w.ToLowerInvariant())).ToList();
            if (notInAccount.Count == 1)
            {
                return notInAccount[0];
            }
        }

        return words[0];
    }

    /// <summary>Display name of the logged-on Windows user (AD "Anzeigename"), null if unavailable.</summary>
    public static string? WindowsDisplayName()
    {
        try
        {
            var size = 256u;
            var buffer = new StringBuilder((int)size);
            return GetUserNameEx(3 /* NameDisplay */, buffer, ref size) ? buffer.ToString() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    [DllImport("secur32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserNameEx(int nameFormat, StringBuilder userName, ref uint size);
}
