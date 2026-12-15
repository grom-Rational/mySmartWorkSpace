using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MySmartWorkSpace.Core.Agent;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Persistence;

/// <summary>
/// Knowledge stored as human-readable Markdown, one file per entry:
/// <code>
/// # Title
///
/// Keywords: a, b, c
///
/// Content ...
/// </code>
/// MEMORY.md is regenerated as index after every save.
/// </summary>
public sealed partial class FileKnowledgeBase(string directory) : IKnowledgeBase
{
    public const string IndexFileName = "MEMORY.md";
    public const string MetaFolderName = ".meta";
    public const string HistoryFolderName = ".history";
    private const string KeywordsPrefix = "Keywords:";
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The app's own record of an entry: where it came from and a hash of the file it wrote. Only the app creates it.</summary>
    private sealed record Meta(string Origin, DateTimeOffset SavedAt, string? ChatId, string Hash);

    public string Directory { get; } = Path.GetFullPath(directory);

    public async Task<IReadOnlyList<KnowledgeEntry>> ListAsync(CancellationToken ct = default)
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            return [];
        }

        var result = new List<KnowledgeEntry>();
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.md"))
        {
            if (string.Equals(Path.GetFileName(file), IndexFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
            var slug = Path.GetFileNameWithoutExtension(file);
            result.Add(await WithProvenanceAsync(Parse(slug, text, File.GetLastWriteTimeUtc(file)), text, ct).ConfigureAwait(false));
        }

        return result.OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Compares the file with the app's record: no record = saved before provenance existed; a different hash = changed outside the app.</summary>
    private async Task<KnowledgeEntry> WithProvenanceAsync(KnowledgeEntry entry, string fileText, CancellationToken ct)
    {
        Meta? meta;
        try
        {
            meta = await FileIo.ReadJsonAsync<Meta>(MetaPath(entry.Slug), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            return entry with { Origin = KnowledgeOrigin.Modified }; // an unreadable record is not trustworthy
        }

        if (meta is null)
        {
            return entry;
        }

        var origin = !string.Equals(meta.Hash, Hash(fileText), StringComparison.OrdinalIgnoreCase) ? KnowledgeOrigin.Modified
            : Enum.TryParse<KnowledgeOrigin>(meta.Origin, true, out var parsed) && parsed is KnowledgeOrigin.Requested or KnowledgeOrigin.Approved ? parsed
            : KnowledgeOrigin.Modified;
        return entry with { Origin = origin, SavedAt = meta.SavedAt, ChatId = meta.ChatId };
    }

    private string MetaPath(string slug) => Path.Combine(Directory, MetaFolderName, slug + ".json");

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();

    internal static string Hash(string fileText) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(fileText))));

    public async Task<IReadOnlyList<KnowledgeEntry>> SearchAsync(string query, int maxResults = 5, CancellationToken ct = default)
    {
        var terms = Tokenize(query);
        var entries = await ListAsync(ct).ConfigureAwait(false);
        if (terms.Count == 0)
        {
            return entries.Take(maxResults).ToList();
        }

        return entries
            .Select(e => (Entry: e, Score: Score(e, terms)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Entry.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(maxResults)
            .Select(x => x.Entry)
            .ToList();
    }

    public async Task<KnowledgeEntry?> ReadAsync(string slugOrTitle, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(slugOrTitle))
        {
            return null;
        }

        var entries = await ListAsync(ct).ConfigureAwait(false);
        var key = slugOrTitle.Trim();
        return entries.FirstOrDefault(e => string.Equals(e.Slug, key, StringComparison.OrdinalIgnoreCase))
            ?? entries.FirstOrDefault(e => string.Equals(e.Title, key, StringComparison.CurrentCultureIgnoreCase))
            ?? entries.FirstOrDefault(e => e.Slug == Slug.From(key));
    }

    public async Task<KnowledgeEntry> SaveAsync(string title, IEnumerable<string> keywords, string content, CancellationToken ct = default) =>
        (await SaveCoreAsync(title, keywords, content, null, null, ct).ConfigureAwait(false)).Entry;

    public Task<KnowledgeSaveResult> SaveAsync(string title, IEnumerable<string> keywords, string content, KnowledgeOrigin origin, string? chatId, CancellationToken ct = default)
    {
        if (origin is not (KnowledgeOrigin.Requested or KnowledgeOrigin.Approved))
        {
            throw new ArgumentException("An entry the app saves for the user is either requested or approved.", nameof(origin));
        }

        return SaveCoreAsync(title, keywords, content, origin, chatId, ct);
    }

    private async Task<KnowledgeSaveResult> SaveCoreAsync(string title, IEnumerable<string> keywords, string content, KnowledgeOrigin? origin, string? chatId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var cleanTitle = KnowledgeText.Title(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(cleanTitle, nameof(title));
        var cleanKeywords = KnowledgeText.Keywords(keywords);
        var cleanContent = KnowledgeText.Content(content);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Same title => update the existing entry instead of creating duplicates.
            var existing = (await ListAsync(ct).ConfigureAwait(false))
                .FirstOrDefault(e => string.Equals(e.Title, cleanTitle, StringComparison.CurrentCultureIgnoreCase));
            var slug = existing?.Slug ?? Slug.From(cleanTitle);
            var path = Path.Combine(Directory, slug + ".md");
            var previous = existing is not null && File.Exists(path) ? BackUp(slug, path) : null;
            var text = Render(cleanTitle, cleanKeywords, cleanContent);
            await FileIo.WriteAllTextAtomicAsync(path, text, ct).ConfigureAwait(false);
            if (origin is { } o)
            {
                await FileIo.WriteJsonAtomicAsync(MetaPath(slug), new Meta(o.ToString(), DateTimeOffset.UtcNow, chatId, Hash(text)), ct).ConfigureAwait(false);
            }
            else if (File.Exists(MetaPath(slug)))
            {
                File.Delete(MetaPath(slug)); // written without a record (older API): it counts as saved before provenance existed
            }

            await FileIo.WriteAllTextAtomicAsync(Path.Combine(Directory, IndexFileName), BuildIndex(await ListAsync(ct).ConfigureAwait(false)), ct).ConfigureAwait(false);
            var saved = await WithProvenanceAsync(Parse(slug, await File.ReadAllTextAsync(path, ct).ConfigureAwait(false), File.GetLastWriteTimeUtc(path)), text, ct).ConfigureAwait(false);
            return new KnowledgeSaveResult(saved, previous);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Copies the current file and its record to .history; the returned id names that version.</summary>
    private string BackUp(string slug, string path)
    {
        var id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
        var history = Path.Combine(Directory, HistoryFolderName);
        System.IO.Directory.CreateDirectory(history);
        File.Copy(path, Path.Combine(history, $"{slug}-{id}.md"), overwrite: true);
        if (File.Exists(MetaPath(slug)))
        {
            File.Copy(MetaPath(slug), Path.Combine(history, $"{slug}-{id}.json"), overwrite: true);
        }

        return id;
    }

    public async Task<bool> RevertAsync(string slug, string? previousVersion, CancellationToken ct = default)
    {
        if (!ValidSlug(slug) || (previousVersion is not null && !VersionId().IsMatch(previousVersion)))
        {
            return false;
        }

        if (previousVersion is null)
        {
            return await DeleteAsync(slug, ct).ConfigureAwait(false);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var saved = Path.Combine(Directory, HistoryFolderName, $"{slug}-{previousVersion}.md");
            if (!File.Exists(saved))
            {
                return false;
            }

            var text = await File.ReadAllTextAsync(saved, ct).ConfigureAwait(false);
            await FileIo.WriteAllTextAtomicAsync(Path.Combine(Directory, slug + ".md"), text, ct).ConfigureAwait(false);
            var meta = Path.Combine(Directory, HistoryFolderName, $"{slug}-{previousVersion}.json");
            if (File.Exists(meta))
            {
                File.Copy(meta, MetaPath(slug), overwrite: true);
            }
            else if (File.Exists(MetaPath(slug)))
            {
                File.Delete(MetaPath(slug));
            }

            await FileIo.WriteAllTextAtomicAsync(Path.Combine(Directory, IndexFileName), BuildIndex(await ListAsync(ct).ConfigureAwait(false)), ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool ValidSlug(string slug) =>
        !string.IsNullOrWhiteSpace(slug) && slug.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !slug.Contains("..", StringComparison.Ordinal);

    [GeneratedRegex(@"^\d{8}-\d{6}-\d{3}$")]
    private static partial Regex VersionId();

    public async Task<string> GetIndexMarkdownAsync(CancellationToken ct = default) =>
        BuildIndex(await ListAsync(ct).ConfigureAwait(false));

    public const string TrashFolderName = ".trash";

    public async Task<bool> DeleteAsync(string slug, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(slug) || slug.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || slug.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var path = Path.Combine(Directory, slug + ".md");
            if (!File.Exists(path) || string.Equals(slug + ".md", IndexFileName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var trash = Path.Combine(Directory, TrashFolderName);
            System.IO.Directory.CreateDirectory(trash);
            var target = Path.Combine(trash, $"{slug}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.md");
            File.Move(path, target);
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow); // trash age counts from deletion
            if (File.Exists(MetaPath(slug)))
            {
                File.Delete(MetaPath(slug));
            }
            await FileIo.WriteAllTextAtomicAsync(Path.Combine(Directory, IndexFileName), BuildIndex(await ListAsync(ct).ConfigureAwait(false)), ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Deletes trash entries older than <paramref name="maxAge"/>. Returns the number of removed files.</summary>
    public int PurgeTrash(TimeSpan maxAge, DateTime utcNow)
    {
        var trash = Path.Combine(Directory, TrashFolderName);
        if (!System.IO.Directory.Exists(trash))
        {
            return 0;
        }

        var removed = 0;
        foreach (var file in System.IO.Directory.EnumerateFiles(trash, "*.md"))
        {
            if (utcNow - File.GetLastWriteTimeUtc(file) > maxAge)
            {
                try
                {
                    File.Delete(file);
                    removed++;
                }
                catch (IOException)
                {
                }
            }
        }

        return removed;
    }

    internal static string BuildIndex(IReadOnlyList<KnowledgeEntry> entries)
    {
        var sb = new StringBuilder("# Knowledge index\n\n");
        if (entries.Count == 0)
        {
            sb.Append("_(no entries yet)_\n");
            return sb.ToString();
        }

        foreach (var e in entries)
        {
            // The index goes into the system prompt of every chat: titles and keywords are labels, so they are cut down to plain one-line text.
            var keywords = KnowledgeText.Keywords(e.Keywords);
            sb.Append("- **").Append(KnowledgeText.Title(e.Title)).Append("** (`").Append(KnowledgeText.OneLine(e.Slug, 80)).Append("`)");
            if (keywords.Count > 0)
            {
                sb.Append(" — Keywords: ").Append(string.Join(", ", keywords));
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    internal static string Render(string title, IReadOnlyList<string> keywords, string content) =>
        $"# {title}\n\n{KeywordsPrefix} {string.Join(", ", keywords)}\n\n{content}\n";

    internal static KnowledgeEntry Parse(string slug, string text, DateTime updatedUtc)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var title = slug;
        var keywords = new List<string>();
        var index = 0;

        while (index < lines.Count && string.IsNullOrWhiteSpace(lines[index]))
        {
            index++;
        }

        if (index < lines.Count && lines[index].StartsWith("# ", StringComparison.Ordinal))
        {
            title = lines[index][2..].Trim();
            index++;
        }

        while (index < lines.Count && string.IsNullOrWhiteSpace(lines[index]))
        {
            index++;
        }

        if (index < lines.Count && lines[index].StartsWith(KeywordsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            keywords = lines[index][KeywordsPrefix.Length..]
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            index++;
        }

        var content = string.Join('\n', lines.Skip(index)).Trim();
        return new KnowledgeEntry(slug, title, keywords, content, new DateTimeOffset(DateTime.SpecifyKind(updatedUtc, DateTimeKind.Utc)));
    }

    private static List<string> Tokenize(string? text) =>
        (text ?? string.Empty)
            .ToLowerInvariant()
            .Split((char[])[' ', ',', ';', '.', ':', '-', '_', '/', '\t', '\n', '?', '!', '(', ')', '"', '\''], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 2)
            .Distinct()
            .ToList();

    private static int Score(KnowledgeEntry entry, List<string> terms)
    {
        var title = entry.Title.ToLowerInvariant();
        var keywords = string.Join(' ', entry.Keywords).ToLowerInvariant();
        var content = entry.Content.ToLowerInvariant();
        var score = 0;
        foreach (var term in terms)
        {
            if (title.Contains(term, StringComparison.Ordinal))
            {
                score += 3;
            }

            if (keywords.Contains(term, StringComparison.Ordinal))
            {
                score += 3;
            }

            if (content.Contains(term, StringComparison.Ordinal))
            {
                score += 1;
            }
        }

        return score;
    }
}

public sealed class FileKnowledgeBaseFactory(DataLayout layout) : IKnowledgeBaseFactory
{
    public IKnowledgeBase For(string projectId) => new FileKnowledgeBase(layout.Memory(projectId));
}
