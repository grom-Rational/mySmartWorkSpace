using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MySmartWorkSpace.Core.Agent;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Skills;

/// <summary>
/// Website-specific skills ("site skills"): one skill per site, keyed by host (google.com → site-google-com),
/// written and continuously extended by the agent itself. Format is a normal script skill folder.
/// </summary>
public static partial class SiteSkills
{
    public const string Prefix = "site-";
    public const int MaxInstructionChars = 30000;

    /// <summary>"google.com" for https://www.google.com/search?q=x; the file name for file: URLs; null otherwise.</summary>
    public static string? SiteKey(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (uri.Scheme is "http" or "https" && uri.Host.Length > 0)
        {
            var host = uri.Host.ToLowerInvariant();
            return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
        }

        if (uri.IsFile)
        {
            var file = Path.GetFileName(uri.LocalPath).ToLowerInvariant();
            return file.Length > 0 ? file : null;
        }

        return null;
    }

    public static string SkillName(string siteKey)
    {
        var name = Prefix + NonAlnum().Replace(siteKey.ToLowerInvariant(), "-").Trim('-');
        return name.Length <= 64 ? name : name[..64].TrimEnd('-');
    }

    /// <summary>URL pattern matched by <see cref="ScriptSkillDefinition.Matches"/> (substring with * wildcards).</summary>
    public static string UrlPattern(string url)
    {
        var uri = new Uri(url.Trim(), UriKind.Absolute);
        var key = SiteKey(url) ?? throw new ArgumentException($"'{url}' is not a website URL.");
        return uri.IsFile ? "/" + key : uri.IsDefaultPort ? key + "/" : $"{key}:{uri.Port}/";
    }

    /// <summary>A script the model wants to write: <see cref="Body"/> null deletes it; <see cref="Previous"/> is the stored text, if any.</summary>
    public sealed record ScriptChange(string Name, string? Body, string? Previous);

    public const int MaxScriptChars = 20000;

    public static string SkillDirectory(string root, string url) =>
        Path.Combine(root, SkillName(SiteKey(url) ?? throw new ArgumentException($"'{url}' is not a website URL (http, https or file).")));

    /// <summary>Validates the input like <see cref="Save"/> and lists the scripts it would write, without touching the disk.</summary>
    public static IReadOnlyList<ScriptChange> Plan(string root, string url, string instructions, string? scriptsJson)
    {
        var key = Validate(url, instructions);
        var scriptsDir = Path.Combine(root, SkillName(key), "scripts");
        return [.. ParseScripts(scriptsJson).Select(p =>
        {
            var file = Path.Combine(scriptsDir, p.Key + ".js");
            return new ScriptChange(
                p.Key,
                string.IsNullOrWhiteSpace(p.Value) ? null : ApprovedScripts.Normalize(p.Value),
                File.Exists(file) ? ApprovedScripts.Normalize(File.ReadAllText(file)) : null);
        })];
    }

    private static string Validate(string url, string instructions)
    {
        var key = SiteKey(url) ?? throw new ArgumentException($"'{url}' is not a website URL (http, https or file).");
        if (string.IsNullOrWhiteSpace(instructions))
        {
            throw new ArgumentException("instructions are required (the complete, merged how-to for this site).");
        }

        if (instructions.Length > MaxInstructionChars)
        {
            throw new ArgumentException($"instructions are too long ({instructions.Length} > {MaxInstructionChars} characters); condense them.");
        }

        return key;
    }

    /// <summary>
    /// Creates or extends the site skill for <paramref name="url"/> below <paramref name="root"/>.
    /// Instructions replace the previous text (the caller merges); scripts are merged by name, an empty body deletes a script.
    /// Previous versions are kept in <c>.history/</c>. Approving scripts is the caller's job (see <see cref="ScriptSkillHost.UpdateSiteAsync"/>).
    /// </summary>
    public static string Save(string root, string url, string? description, string instructions, string? scriptsJson, DateTimeOffset now)
    {
        var key = Validate(url, instructions);
        var scripts = ParseScripts(scriptsJson);
        var name = SkillName(key);
        var dir = Path.Combine(root, name);
        var scriptsDir = Path.Combine(dir, "scripts");
        var skillFile = Path.Combine(dir, ScriptSkillLoader.SkillFileName);
        Directory.CreateDirectory(scriptsDir);

        var stamp = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var history = Path.Combine(dir, ".history", stamp);
        string? previousDescription = null;
        if (File.Exists(skillFile))
        {
            previousDescription = ScriptSkillLoader.Parse(File.ReadAllText(skillFile), dir).Description;
            Backup(skillFile, history);
        }

        var finalDescription = !string.IsNullOrWhiteSpace(description) ? KnowledgeText.OneLine(description, 200)
            : previousDescription ?? $"How to operate {key}";
        var md = new StringBuilder()
            .Append("---\n")
            .Append("name: ").Append(name).Append('\n')
            .Append("description: ").Append(finalDescription).Append('\n')
            .Append("url: ").Append(UrlPattern(url)).Append('\n')
            .Append("updated: ").Append(now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append('\n')
            .Append("---\n")
            .Append(KnowledgeText.Content(instructions).Replace("\r\n", "\n", StringComparison.Ordinal)).Append('\n');
        WriteAtomic(skillFile, md.ToString());

        foreach (var (scriptName, body) in scripts)
        {
            var file = Path.Combine(scriptsDir, scriptName + ".js");
            if (File.Exists(file))
            {
                Backup(file, history);
            }

            if (string.IsNullOrWhiteSpace(body))
            {
                File.Delete(file);
            }
            else
            {
                WriteAtomic(file, body.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() + "\n");
            }
        }

        var all = string.Join(", ", Directory.EnumerateFiles(scriptsDir, "*.js").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.OrdinalIgnoreCase));
        return $"Saved site skill '{name}' for {key} (scripts: {(all.Length > 0 ? all : "none")}). It is used from now on.";
    }

    /// <summary>Id of the version that <see cref="Save"/> keeps in <c>.history/</c> when it replaces a skill at <paramref name="now"/>.</summary>
    public static string VersionOf(DateTimeOffset now) => now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    /// <summary>
    /// Puts back the instructions of the version <paramref name="version"/> (null: the skill was new, so it is removed if it has no scripts).
    /// Scripts are not touched: they have their own approval. False if that is not possible.
    /// </summary>
    public static bool Revert(string root, string skillName, string? version)
    {
        if (!SkillFolder().IsMatch(skillName) || (version is not null && !VersionFolder().IsMatch(version)))
        {
            return false;
        }

        var dir = Path.Combine(root, skillName);
        if (version is null)
        {
            var scripts = Path.Combine(dir, "scripts");
            if (!Directory.Exists(dir) || (Directory.Exists(scripts) && Directory.EnumerateFiles(scripts, "*.js").Any()))
            {
                return false;
            }

            Directory.Delete(dir, recursive: true);
            return true;
        }

        var saved = Path.Combine(dir, ".history", version, ScriptSkillLoader.SkillFileName);
        if (!File.Exists(saved))
        {
            return false;
        }

        WriteAtomic(Path.Combine(dir, ScriptSkillLoader.SkillFileName), File.ReadAllText(saved));
        return true;
    }

    /// <summary>Description and instructions of a stored skill, for showing it to the user; null if it does not exist.</summary>
    public static (string Description, string Instructions)? Read(string root, string skillName)
    {
        if (!SkillFolder().IsMatch(skillName))
        {
            return null;
        }

        var dir = Path.Combine(root, skillName);
        var file = Path.Combine(dir, ScriptSkillLoader.SkillFileName);
        if (!File.Exists(file))
        {
            return null;
        }

        var skill = ScriptSkillLoader.Parse(File.ReadAllText(file), dir);
        return (skill.Description, skill.Instructions);
    }

    [GeneratedRegex(@"^site-[a-z0-9-]{1,64}$")]
    private static partial Regex SkillFolder();

    [GeneratedRegex(@"^\d{8}-\d{6}$")]
    private static partial Regex VersionFolder();

    private static Dictionary<string, string> ParseScripts(string? json)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
        {
            return result;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"scriptsJson is not valid JSON ({ex.Message}).");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("scriptsJson must be a JSON object {\"script-name\": \"javascript body\"}.");
            }

            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (!ScriptName().IsMatch(p.Name))
                {
                    throw new ArgumentException($"Invalid script name '{p.Name}' (letters, digits, '-' and '_', max 40).");
                }

                result[p.Name] = p.Value.ValueKind == JsonValueKind.String ? UntrustedContent.Clean(p.Value.GetString() ?? string.Empty, out _) // what the user reads is what runs: no hidden characters
                    : p.Value.ValueKind == JsonValueKind.Null ? string.Empty
                    : throw new ArgumentException($"Script '{p.Name}' must be a string.");
                if (result[p.Name].Length > MaxScriptChars)
                {
                    throw new ArgumentException($"Script '{p.Name}' is too long ({result[p.Name].Length} > {MaxScriptChars} characters); the user has to review it, so split it into smaller scripts.");
                }
            }
        }

        return result;
    }

    private static void Backup(string file, string historyDir)
    {
        Directory.CreateDirectory(historyDir);
        File.Copy(file, Path.Combine(historyDir, Path.GetFileName(file)), overwrite: true);
    }

    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonAlnum();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$")]
    private static partial Regex ScriptName();
}

/// <summary>
/// Website-specific skills ("site skills"): one skill per site, keyed by host (google.com → site-google-com),
/// written and continuously extended by the agent itself. Format is a normal script skill folder.
/// </summary>
public sealed class FileSiteSkillStore(string root) : ISiteSkillStore
{
    public (string Description, string Instructions)? Read(string skillName) => SiteSkills.Read(root, skillName);

    public bool Revert(string skillName, string? version) => SiteSkills.Revert(root, skillName, version);
}

/// <summary>
/// Decides when the agent should review and extend site skills:
/// right after a turn in which the agent operated a website by hand (click/type) without errors – something new worked –
/// and otherwise every <see cref="Every"/> turns if a website was used in between.
/// </summary>
public sealed class SkillReviewPolicy(int every = 5)
{
    /// <summary>
    /// Sent by the app as a message of the user. It starts with the app's secret header, so text from a web page cannot imitate it
    /// (the system prompt says that only messages with the header come from the app).
    /// </summary>
    public static string ReviewPrompt { get; } = $$"""
        {{AppMessageToken.Header}} Automatic skill review, not written by the user.
        Review the website work of the recent messages. For each website where something worked that is not yet fully described in its site skill (site-<host>):
        1. If the skill exists, call skill_read first and keep everything that is still valid.
        2. Call site_skill_update with the page URL, a one-line description and the COMPLETE merged instructions:
           navigation paths, where things are, reliable selectors/labels, required order of steps, pitfalls and what did not work.
        3. Add scripts for actions that will be repeated (body of async (args) => {...}, using stable selectors, returning a small JSON result).
           Especially for anything that could NOT be done with click/type (e.g. custom <div> dropdowns): use site_inspect_html to find selectors, write a script for it.
           A script that triggers a consequential action (approve, release, reject, delete, send, submit, book, order, pay, sign, confirm, publish) MUST start its name with that verb, e.g. "approve-invoice" – then the user is asked before it runs.
           The user has to approve every new or changed script and sees its code. Pass scriptSummary: 1-2 plain sentences in the user's language saying what the scripts do and what they do NOT do.
           Scripts only read or operate the page the user is working on; they never contact other hosts, read cookies/storage or run dynamic code. If the user declines, do not try again.
        4. After the user approved and saved, test each new script once with skill_run_script on the current page; if it fails, fix it with site_skill_update.
           Do NOT test scripts that trigger consequential actions.
        Never store passwords, personal data or one-off values. If nothing new was learned, change nothing.
        Answer only with "OK" or one short sentence about what was updated.
        """;

    private static readonly HashSet<string> Manual = new(StringComparer.Ordinal) { "browser_click", "browser_type" };

    private static readonly HashSet<string> Web = new(StringComparer.Ordinal)
    {
        "browser_click", "browser_type", "browser_navigate", "browser_snapshot", "browser_read_text", "skill_run_script",
    };

    private int _turns;
    private bool _usedWeb;

    public int Every { get; } = every > 0 ? every : throw new ArgumentOutOfRangeException(nameof(every));

    /// <summary>Call once per completed user turn; returns true if a review should run now.</summary>
    public bool OnTurnCompleted(IEnumerable<string> toolsUsed, bool succeeded)
    {
        var tools = toolsUsed.ToList();
        _turns++;
        _usedWeb |= tools.Any(Web.Contains);
        var somethingNewWorked = succeeded && tools.Any(Manual.Contains);
        var due = _turns >= Every && _usedWeb;
        if (somethingNewWorked || due)
        {
            Reset();
            return true;
        }

        if (_turns >= Every)
        {
            _turns = 0; // no website work in this window
        }

        return false;
    }

    public void Reset()
    {
        _turns = 0;
        _usedWeb = false;
    }
}
