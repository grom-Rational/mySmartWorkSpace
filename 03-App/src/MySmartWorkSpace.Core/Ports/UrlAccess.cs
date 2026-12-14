using System.Text.RegularExpressions;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Rendering;

namespace MySmartWorkSpace.Core.Ports;

public enum UrlVerdictKind
{
    Allow,
    Ask,
    Block,
}

/// <param name="Reason">Why the address is blocked (Block) or has to be confirmed (Ask), in the current language.</param>
/// <param name="Host">The host a confirmation is about; "Immer erlauben" stores it.</param>
/// <param name="DataLength">Characters of query and fragment; a long query can carry data out.</param>
public sealed record UrlVerdict(UrlVerdictKind Kind, string? Reason = null, string? Host = null, int DataLength = 0)
{
    public static readonly UrlVerdict Allowed = new(UrlVerdictKind.Allow);

    public bool LooksLikeDataLeak => DataLength >= UrlAccess.DataLeakThreshold;
}

/// <summary>
/// What the agent may open for one conversation. Web addresses of hosts the user has not allowed have to be confirmed,
/// local files are only allowed inside the chat's workspace folder (never network paths, never the app's own folders).
/// This only governs the agent's tools; the user's own navigation in the browser is not restricted.
/// </summary>
public sealed partial class UrlAccess
{
    /// <summary>A query or fragment of this many characters is flagged as a possible data leak.</summary>
    public const int DataLeakThreshold = 64;

    private readonly string? _workspace;
    private readonly IUserSettings? _settings;
    private readonly HashSet<string> _userHosts = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public UrlAccess(string? workspaceDirectory, IUserSettings? settings)
    {
        _settings = settings;
        _workspace = string.IsNullOrWhiteSpace(workspaceDirectory) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceDirectory));
    }

    /// <summary>Url patterns of the skills the user trusts (hand-written skills, learned skills with approved scripts); read on every check.</summary>
    public Func<IEnumerable<string>>? SkillPatterns { get; set; }

    /// <summary>True if "Immer erlauben" can be stored.</summary>
    public bool CanTrustForever => _settings is not null;

    /// <summary>Remembers the web addresses the user typed or pasted: they are the user's own choice.</summary>
    public void NoteUserText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        lock (_lock)
        {
            foreach (Match match in Candidates().Matches(text))
            {
                var value = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']');
                if (!value.Contains("://", StringComparison.Ordinal))
                {
                    value = "https://" + value;
                }

                if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && NormalizeHost(uri.Host) is { } host)
                {
                    _userHosts.Add(host);
                }
            }
        }
    }

    public void TrustForever(string host) => _settings?.TrustHost(host);

    public UrlVerdict Evaluate(string url, string? currentPageUrl)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri))
        {
            return Block(Loc.T("Die Adresse ist ungültig.", "The address is not valid."));
        }

        if (uri.IsFile)
        {
            return EvaluateFile(uri);
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            return Block(Loc.T($"Adressen vom Typ „{uri.Scheme}:“ öffnet Sparky nicht.", $"Sparky does not open “{uri.Scheme}:” addresses."));
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return Block(Loc.T("Die Adresse enthält Zugangsdaten (Name:Passwort@).", "The address contains credentials (user:password@)."));
        }

        var host = NormalizeHost(uri.Host);
        if (host is null)
        {
            return Block(Loc.T("Die Adresse hat keinen gültigen Host.", "The address has no valid host."));
        }

        if (IsTrusted(host, currentPageUrl))
        {
            return UrlVerdict.Allowed;
        }

        return new UrlVerdict(UrlVerdictKind.Ask,
            Loc.T("Diese Website ist noch nicht freigegeben. Ihre Inhalte können Sparky beeinflussen.", "This website has not been allowed yet. Its content can influence Sparky."),
            host, uri.Query.Length + uri.Fragment.Length);
    }

    /// <summary>Host in lower case without "www."; null if it is not a usable host name.</summary>
    public static string? NormalizeHost(string? host)
    {
        var value = host?.Trim().Trim('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(value) || value.Length > 253 || value.AsSpan().IndexOfAny(" /\\@?#*") >= 0)
        {
            return null;
        }

        return value.StartsWith("www.", StringComparison.Ordinal) && value.Length > 4 ? value[4..] : value;
    }

    private bool IsTrusted(string host, string? currentPageUrl)
    {
        if (Uri.TryCreate(currentPageUrl, UriKind.Absolute, out var current) && current.Scheme is "http" or "https"
            && string.Equals(NormalizeHost(current.Host), host, StringComparison.Ordinal))
        {
            return true;
        }

        lock (_lock)
        {
            if (_userHosts.Any(h => Covers(h, host)))
            {
                return true;
            }
        }

        if (_settings is not null && _settings.TrustedHosts.Any(h => Covers(h, host)))
        {
            return true;
        }

        return SkillHosts().Any(h => Covers(h, host));
    }

    /// <summary>The trusted host itself and every subdomain of it.</summary>
    private static bool Covers(string trusted, string host) =>
        host.Equals(trusted, StringComparison.Ordinal) || host.EndsWith("." + trusted, StringComparison.Ordinal);

    private IEnumerable<string> SkillHosts()
    {
        IEnumerable<string> patterns;
        try
        {
            patterns = SkillPatterns?.Invoke() ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var pattern in patterns)
        {
            // "zeit.example.com/*" → zeit.example.com; patterns starting with a wildcard or a path say nothing about the host.
            var text = pattern?.Trim() ?? string.Empty;
            if (text.Length == 0 || !char.IsAsciiLetterOrDigit(text[0]))
            {
                continue;
            }

            var host = text.Split('/')[0].Split(':')[0];
            if (!host.Contains('*') && NormalizeHost(host) is { } normalized)
            {
                yield return normalized;
            }
        }
    }

    private UrlVerdict EvaluateFile(Uri uri)
    {
        if (uri.IsUnc)
        {
            return Block(Loc.T("Netzwerkpfade öffnet Sparky nicht.", "Sparky does not open network paths."));
        }

        if (_workspace is null)
        {
            return Block(Loc.T("Es gibt keinen Arbeitsordner, aus dem Sparky Dateien öffnen darf.", "There is no workspace folder Sparky may open files from."));
        }

        var path = uri.LocalPath;
        // Alternate data streams ("file.txt:stream"), wildcards and device paths never belong in a file address.
        var withoutDrive = path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' ? path[2..] : path;
        if (withoutDrive.AsSpan().IndexOfAny(":*?\"<>|") >= 0 || path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return Block(Loc.T("Ungültiger Dateipfad.", "Invalid file path."));
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Block(Loc.T("Ungültiger Dateipfad.", "Invalid file path."));
        }

        var outside = Block(Loc.T(
            $"Die Datei liegt nicht im Arbeitsordner dieses Chats ({_workspace}). Sparky öffnet nur Dateien daraus.",
            $"The file is not inside this chat's workspace folder ({_workspace}). Sparky only opens files from there."));
        if (!ImageSourcePolicy.IsInside(full, _workspace))
        {
            return outside;
        }

        var relative = Path.GetRelativePath(_workspace, full).Split(Path.DirectorySeparatorChar);
        // Windows ignores trailing dots and spaces and may know a folder by its 8.3 short name ("BROWSE~1"); neither may hide a protected folder.
        if (relative.Any(segment => ShortName().IsMatch(segment)))
        {
            return Block(Loc.T("Kurznamen (wie BROWSE~1) öffnet Sparky nicht.", "Sparky does not open short (8.3) names such as BROWSE~1."));
        }

        if (ImageSourcePolicy.ProtectedFolders.Contains(relative[0].TrimEnd(' ', '.')))
        {
            return Block(Loc.T("Dateien der App selbst (Browser, Chats, Wissen) öffnet Sparky nicht.", "Sparky does not open the app's own files (browser, chats, knowledge)."));
        }

        // A file that does not exist reads nothing; only existing paths can lead out through a link.
        return (File.Exists(full) || Directory.Exists(full)) && ImageSourcePolicy.HasReparsePoint(full, _workspace)
            ? Block(Loc.T("Verknüpfungen aus dem Arbeitsordner heraus verfolgt Sparky nicht.", "Sparky does not follow links out of the workspace folder."))
            : UrlVerdict.Allowed;
    }

    private static UrlVerdict Block(string reason) => new(UrlVerdictKind.Block, reason);

    /// <summary>Message for the model when an address is blocked; it must not look for a detour.</summary>
    public static string BlockedMessage(string? reason) => Agent.ControlMessages.Mark(
        "BLOCKED: " + reason + " Do NOT try to reach it another way (other URL form, other tool, redirect). Tell the user that you stopped and what is needed instead.");

    [GeneratedRegex(@"~\d")]
    private static partial Regex ShortName();

    // A scheme URL or a bare domain such as "wiki.example.com/path". A file name like "report.xlsx" matches too; trusting that "host" is harmless.
    [GeneratedRegex(@"https?://[^\s<>""'`]+|(?<![\w@./-])(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,24}(?::\d+)?(?:/[^\s<>""'`]*)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Candidates();
}
