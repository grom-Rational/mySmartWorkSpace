using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Skills;

public enum ScriptFindingKind
{
    Network,
    Storage,
    DynamicCode,
    Navigation,
    PageChange,
}

public sealed record ScriptFinding(ScriptFindingKind Kind, int Line, CheckLevel Level, string Message);

/// <summary>
/// Looks for risky constructs in a site script (network, cookies/storage, dynamic code, navigation) so the approval card
/// does not depend on the model's own description. This is a reviewing aid, not a sandbox: the user still reads the code.
/// </summary>
public static class ScriptAnalyzer
{
    private sealed record Rule(ScriptFindingKind Kind, Regex Pattern, string De, string En, CheckLevel Level = CheckLevel.Warning);

    private static Regex R(string pattern) => new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private static readonly Regex NetworkCall = R(@"\bfetch\s*\(|\bXMLHttpRequest\b|\bsendBeacon\b|\bWebSocket\b|\bEventSource\b|\bimport\s*\(|\bimportScripts\b|\bnew\s+Image\s*\(");
    private static readonly Regex UrlLiteral = R(@"https?://([^/'""`\s)\\]+)");
    private static readonly Regex RelativeLiteral = R(@"\b(?:fetch|open)\s*\(\s*(?:\w+\s*,\s*)?['""`]/(?!/)");

    private static readonly Rule[] Rules =
    [
        new(ScriptFindingKind.Storage, R(@"\bdocument\s*\.\s*cookie\b|\bcookieStore\b|\b(?:localStorage|sessionStorage|indexedDB)\b|\bnavigator\s*\.\s*credentials\b"),
            "Greift auf Cookies oder Browser-Speicher zu", "Accesses cookies or browser storage"),
        new(ScriptFindingKind.DynamicCode, R(@"\beval\s*\(|\bnew\s+Function\b|\bFunction\s*\(|\bdocument\s*\.\s*write\s*\(|\b(?:setTimeout|setInterval)\s*\(\s*[""'`]|\binsertAdjacentHTML\b|createElement\s*\(\s*[""']script"),
            "Führt dynamisch erzeugten Code aus", "Runs dynamically generated code"),
        new(ScriptFindingKind.DynamicCode, R(@"\batob\s*\(|String\s*\.\s*fromCharCode|\\x[0-9a-fA-F]{2}|\b(?:window|globalThis|self|top|parent|this)\s*\["),
            "Enthält verschleierten Code", "Contains obfuscated code"),
        new(ScriptFindingKind.Navigation, R(@"\bwindow\s*\.\s*open\s*\(|\blocation\s*(?:\.\s*href\s*)?=(?!=)|\blocation\s*\.\s*(?:assign|replace)\s*\(|\.\s*submit\s*\("),
            "Verlässt die Seite oder sendet ein Formular", "Leaves the page or submits a form"),
        new(ScriptFindingKind.PageChange, R(@"\.\s*click\s*\(|\.\s*(?:value|checked|textContent|innerText|innerHTML|outerHTML)\s*=(?!=)|\bdispatchEvent\b|\.\s*(?:remove|append|appendChild|prepend|replaceWith|setAttribute)\s*\("),
            "Verändert die Seite", "Changes the page", CheckLevel.Notice),
    ];

    public static IReadOnlyList<ScriptFinding> Analyze(string body, string? siteHost)
    {
        var findings = new List<ScriptFinding>();
        var lines = SplitLines(body);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (NetworkCall.IsMatch(line))
            {
                var (level, message) = ClassifyNetwork(line, siteHost);
                findings.Add(new(ScriptFindingKind.Network, i + 1, level, message));
            }

            foreach (var rule in Rules.Where(r => r.Pattern.IsMatch(line)))
            {
                findings.Add(new(rule.Kind, i + 1, rule.Level, Loc.T(rule.De, rule.En)));
            }
        }

        return findings;
    }

    public static string[] SplitLines(string body) => ApprovedScripts.Normalize(body).Split('\n');

    private static (CheckLevel Level, string Message) ClassifyNetwork(string line, string? siteHost)
    {
        var match = UrlLiteral.Match(line);
        if (match.Success)
        {
            var host = match.Groups[1].Value.ToLowerInvariant();
            return IsOwnSite(host, siteHost)
                ? (CheckLevel.Notice, Loc.T($"Netzwerkzugriff auf die eigene Seite ({host})", $"Network access to the site itself ({host})"))
                : (CheckLevel.Warning, Loc.T($"Sendet oder lädt Daten von {host}", $"Sends or loads data to/from {host}"));
        }

        return RelativeLiteral.IsMatch(line)
            ? (CheckLevel.Notice, Loc.T("Netzwerkzugriff auf die eigene Seite", "Network access to the site itself"))
            : (CheckLevel.Warning, Loc.T("Netzwerkzugriff mit nicht erkennbarem Ziel", "Network access to an unrecognizable target"));
    }

    private static bool IsOwnSite(string host, string? siteHost)
    {
        if (string.IsNullOrEmpty(siteHost))
        {
            return false;
        }

        var name = host.Split(':')[0];
        return name.Equals(siteHost, StringComparison.Ordinal) || name.EndsWith("." + siteHost, StringComparison.Ordinal);
    }
}

/// <summary>Builds what the approval card shows for a script: the model's summary, the app's own checks and the code or its diff.</summary>
public static class ScriptReview
{
    private const int MaxSummaryChars = 600;
    private const int DiffContext = 2;
    private const long MaxDiffCells = 4_000_000;

    /// <param name="previous">Last approved or stored version; null shows the whole script.</param>
    public static ApprovalDetails Build(string body, string? previous, string? siteHost, string? summary)
    {
        var findings = ScriptAnalyzer.Analyze(body, siteHost);
        var warned = findings.Where(f => f.Level == CheckLevel.Warning).Select(f => f.Line).ToHashSet();
        var code = Code(body, previous, warned);
        var text = string.IsNullOrWhiteSpace(summary) ? null : summary.Trim();
        if (text is { Length: > MaxSummaryChars })
        {
            text = text[..MaxSummaryChars].TrimEnd() + "…";
        }

        return new ApprovalDetails(text, Checks(findings), code, warned.Count > 0);
    }

    /// <summary>The whole text with numbered lines, or only the changes against <paramref name="previous"/> (with context).</summary>
    public static List<CodeLine> Code(string body, string? previous, HashSet<int>? warned = null)
    {
        warned ??= [];
        return previous is null || ApprovedScripts.Normalize(previous) == ApprovedScripts.Normalize(body)
            ? ScriptAnalyzer.SplitLines(body).Select((text, i) => new CodeLine(i + 1, text, CodeLineKind.Normal, warned.Contains(i + 1))).ToList()
            : Diff(ScriptAnalyzer.SplitLines(previous), ScriptAnalyzer.SplitLines(body), warned);
    }

    private static List<ApprovalCheck> Checks(IReadOnlyList<ScriptFinding> findings)
    {
        var checks = new List<ApprovalCheck>();
        AddGroup(checks, findings, ScriptFindingKind.Network, Loc.T("Kein Netzwerkzugriff", "No network access"));
        AddGroup(checks, findings, ScriptFindingKind.Storage, Loc.T("Kein Zugriff auf Cookies oder Speicher", "No access to cookies or storage"));
        AddGroup(checks, findings, ScriptFindingKind.DynamicCode, Loc.T("Kein dynamisch erzeugter oder verschleierter Code", "No dynamically generated or obfuscated code"));
        AddGroup(checks, findings, ScriptFindingKind.Navigation, okText: null);
        var changes = findings.Count(f => f.Kind == ScriptFindingKind.PageChange);
        checks.Add(changes == 0
            ? new ApprovalCheck(Loc.T("Seite wird nicht verändert", "Page is not changed"), CheckLevel.Ok)
            : new ApprovalCheck(Loc.T($"Verändert die Seite ({changes}×)", $"Changes the page ({changes}×)"), CheckLevel.Notice));
        return checks;
    }

    private static void AddGroup(List<ApprovalCheck> checks, IReadOnlyList<ScriptFinding> findings, ScriptFindingKind kind, string? okText)
    {
        var group = findings.Where(f => f.Kind == kind).ToList();
        if (group.Count == 0)
        {
            if (okText is not null)
            {
                checks.Add(new ApprovalCheck(okText, CheckLevel.Ok));
            }

            return;
        }

        foreach (var same in group.GroupBy(f => (f.Message, f.Level)))
        {
            checks.Add(new ApprovalCheck($"{same.Key.Message} ({LineRef(same.Select(f => f.Line).Distinct().ToList())})", same.Key.Level));
        }
    }

    private static string LineRef(List<int> lines)
    {
        var shown = string.Join(", ", lines.Take(5)) + (lines.Count > 5 ? ", …" : string.Empty);
        return lines.Count == 1 ? Loc.T($"Zeile {shown}", $"line {shown}") : Loc.T($"Zeilen {shown}", $"lines {shown}");
    }

    private static List<CodeLine> Diff(string[] old, string[] now, HashSet<int> warned)
    {
        var ops = Operations(old, now);
        var keep = new bool[ops.Count];
        var number = 0;
        var numbers = new int[ops.Count];
        for (var i = 0; i < ops.Count; i++)
        {
            numbers[i] = ops[i].Kind == CodeLineKind.Removed ? 0 : ++number;
        }

        for (var i = 0; i < ops.Count; i++)
        {
            var flagged = numbers[i] > 0 && warned.Contains(numbers[i]);
            if (ops[i].Kind == CodeLineKind.Normal && !flagged)
            {
                continue;
            }

            for (var k = Math.Max(0, i - DiffContext); k <= Math.Min(ops.Count - 1, i + DiffContext); k++)
            {
                keep[k] = true;
            }
        }

        var result = new List<CodeLine>();
        for (var i = 0; i < ops.Count; i++)
        {
            if (keep[i])
            {
                result.Add(new CodeLine(numbers[i] > 0 ? numbers[i] : null, ops[i].Text, ops[i].Kind, numbers[i] > 0 && warned.Contains(numbers[i])));
            }
            else if (result.Count == 0 || result[^1].Kind != CodeLineKind.Gap)
            {
                result.Add(new CodeLine(null, "…", CodeLineKind.Gap));
            }
        }

        return result;
    }

    private static List<(CodeLineKind Kind, string Text)> Operations(string[] old, string[] now)
    {
        var ops = new List<(CodeLineKind, string)>();
        if ((long)old.Length * now.Length > MaxDiffCells)
        {
            ops.AddRange(old.Select(l => (CodeLineKind.Removed, l)));
            ops.AddRange(now.Select(l => (CodeLineKind.Added, l)));
            return ops;
        }

        var lcs = new int[old.Length + 1, now.Length + 1];
        for (var i = old.Length - 1; i >= 0; i--)
        {
            for (var j = now.Length - 1; j >= 0; j--)
            {
                lcs[i, j] = old[i] == now[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        int a = 0, b = 0;
        while (a < old.Length || b < now.Length)
        {
            if (a < old.Length && b < now.Length && old[a] == now[b])
            {
                ops.Add((CodeLineKind.Normal, now[b]));
                a++;
                b++;
            }
            else if (a < old.Length && (b == now.Length || lcs[a + 1, b] >= lcs[a, b + 1]))
            {
                ops.Add((CodeLineKind.Removed, old[a++]));
            }
            else
            {
                ops.Add((CodeLineKind.Added, now[b++]));
            }
        }

        return ops;
    }
}

/// <summary>
/// Remembers which exact script text the user has approved, per skill folder (<c>approved-scripts.json</c>: script → SHA-256).
/// A script whose text differs from the approved one – changed by the model or on disk – needs a new approval before it runs.
/// </summary>
public static class ApprovedScripts
{
    public const string FileName = "approved-scripts.json";

    public static string Normalize(string body) => body.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();

    public static string Hash(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(body))));

    public static bool IsApproved(string skillDirectory, string script, string body) =>
        Read(skillDirectory).TryGetValue(script, out var hash) && string.Equals(hash, Hash(body), StringComparison.OrdinalIgnoreCase);

    public static bool HasAny(string skillDirectory) => Read(skillDirectory).Count > 0;

    public static void Record(string skillDirectory, string script, string body)
    {
        var all = Read(skillDirectory);
        all[script] = Hash(body);
        Write(skillDirectory, all);
    }

    public static void Forget(string skillDirectory, string script)
    {
        var all = Read(skillDirectory);
        if (all.Remove(script))
        {
            Write(skillDirectory, all);
        }
    }

    private static Dictionary<string, string> Read(string skillDirectory)
    {
        var file = Path.Combine(skillDirectory, FileName);
        try
        {
            if (File.Exists(file)
                && JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) is { } stored)
            {
                return new Dictionary<string, string>(stored, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // An unreadable list simply means nothing is approved yet; the user is asked again.
        }

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    private static void Write(string skillDirectory, Dictionary<string, string> all)
    {
        Directory.CreateDirectory(skillDirectory);
        var file = Path.Combine(skillDirectory, FileName);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        File.Move(tmp, file, overwrite: true);
    }
}
