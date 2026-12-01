using System.Runtime.InteropServices;
using System.Text;
using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.App.ViewModels;

/// <summary>Texts of the start screen (greeting, first name).</summary>
public static class StartScreen
{
    public static string Greeting(DateTime now, string? firstName)
    {
        var part = now.Hour switch
        {
            < 5 => Loc.T("Gute Nacht", "Good night"),
            < 11 => Loc.T("Guten Morgen", "Good morning"),
            < 18 => Loc.T("Guten Tag", "Good afternoon"),
            _ => Loc.T("Guten Abend", "Good evening"),
        };
        return string.IsNullOrWhiteSpace(firstName) ? part : $"{part}, {firstName}";
    }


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
