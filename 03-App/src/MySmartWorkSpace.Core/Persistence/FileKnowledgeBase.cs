using System.Text;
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
public sealed class FileKnowledgeBase(string directory) : IKnowledgeBase
{
    public const string IndexFileName = "MEMORY.md";
    private const string KeywordsPrefix = "Keywords:";
    private readonly SemaphoreSlim _gate = new(1, 1);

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
            result.Add(Parse(Path.GetFileNameWithoutExtension(file), text, File.GetLastWriteTimeUtc(file)));
        }

        return result.OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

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

    public async Task<KnowledgeEntry> SaveAsync(string title, IEnumerable<string> keywords, string content, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(content);
        var cleanKeywords = (keywords ?? [])
            .Select(k => k.Trim())
            .Where(k => k.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Same title => update the existing entry instead of creating duplicates.
            var existing = (await ListAsync(ct).ConfigureAwait(false))
                .FirstOrDefault(e => string.Equals(e.Title, title.Trim(), StringComparison.CurrentCultureIgnoreCase));
            var slug = existing?.Slug ?? Slug.From(title);
            var path = Path.Combine(Directory, slug + ".md");
            await FileIo.WriteAllTextAtomicAsync(path, Render(title.Trim(), cleanKeywords, content.Trim()), ct).ConfigureAwait(false);
            await FileIo.WriteAllTextAtomicAsync(Path.Combine(Directory, IndexFileName), BuildIndex(await ListAsync(ct).ConfigureAwait(false)), ct).ConfigureAwait(false);
            return Parse(slug, await File.ReadAllTextAsync(path, ct).ConfigureAwait(false), File.GetLastWriteTimeUtc(path));
        }
        finally
        {
            _gate.Release();
        }
    }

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
            sb.Append("- **").Append(e.Title).Append("** (`").Append(e.Slug).Append("`)");
            if (e.Keywords.Count > 0)
            {
                sb.Append(" — Keywords: ").Append(string.Join(", ", e.Keywords));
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
