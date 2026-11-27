using MySmartWorkSpace.Core.Persistence;

namespace MySmartWorkSpace.Core.Tests;

public sealed class FileKnowledgeBaseTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FileKnowledgeBase _kb;

    public FileKnowledgeBaseTests() => _kb = new FileKnowledgeBase(_dir.Path);

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Save_WritesReadableMarkdown_AndIndex()
    {
        var entry = await _kb.SaveAsync("Urlaub beantragen", ["urlaub", " hr ", ""], "1. Portal öffnen\n2. Antrag stellen");

        Assert.Equal("urlaub-beantragen", entry.Slug);
        Assert.Equal(["urlaub", "hr"], entry.Keywords);
        var file = await File.ReadAllTextAsync(Path.Combine(_dir.Path, "urlaub-beantragen.md"));
        Assert.StartsWith("# Urlaub beantragen\n\nKeywords: urlaub, hr\n\n1. Portal öffnen", file);
        var index = await File.ReadAllTextAsync(Path.Combine(_dir.Path, FileKnowledgeBase.IndexFileName));
        Assert.Contains("**Urlaub beantragen** (`urlaub-beantragen`) — Keywords: urlaub, hr", index);
    }

    [Fact]
    public async Task Save_SameTitle_UpdatesInsteadOfDuplicating()
    {
        await _kb.SaveAsync("Workflow", ["a"], "v1");
        await _kb.SaveAsync("workflow", ["b"], "v2");

        var all = await _kb.ListAsync();

        var entry = Assert.Single(all);
        Assert.Equal("v2", entry.Content);
    }

    [Fact]
    public async Task List_IgnoresIndexFile_AndSurvivesNewInstance()
    {
        await _kb.SaveAsync("A", [], "x");
        var all = await new FileKnowledgeBase(_dir.Path).ListAsync();
        Assert.Equal(["A"], all.Select(e => e.Title));
    }

    [Fact]
    public async Task Search_RanksTitleAndKeywordsAboveContent()
    {
        await _kb.SaveAsync("Reisekosten abrechnen", ["spesen"], "Belege hochladen");
        await _kb.SaveAsync("Belege archivieren", ["ablage"], "Reisekosten nicht hier");
        await _kb.SaveAsync("Unrelated", [], "nothing");

        var hits = await _kb.SearchAsync("reisekosten");

        Assert.Equal(["Reisekosten abrechnen", "Belege archivieren"], hits.Select(h => h.Title));
    }

    [Fact]
    public async Task Search_MatchesKeywords_AndReturnsEmptyForNoMatch()
    {
        await _kb.SaveAsync("Reisekosten abrechnen", ["spesen"], "Belege");
        Assert.Single(await _kb.SearchAsync("Spesen?"));
        Assert.Empty(await _kb.SearchAsync("xyz"));
    }

    [Theory]
    [InlineData("urlaub-beantragen")]
    [InlineData("Urlaub beantragen")]
    [InlineData("URLAUB BEANTRAGEN")]
    public async Task Read_BySlugOrTitle(string key)
    {
        await _kb.SaveAsync("Urlaub beantragen", [], "x");
        Assert.NotNull(await _kb.ReadAsync(key));
    }

    [Fact]
    public async Task Read_Unknown_ReturnsNull() => Assert.Null(await _kb.ReadAsync("nope"));

    [Fact]
    public async Task Index_WhenEmpty_SaysSo() =>
        Assert.Contains("no entries yet", await _kb.GetIndexMarkdownAsync());

    [Fact]
    public void Parse_HandlesHandWrittenFilesWithoutKeywords()
    {
        var e = FileKnowledgeBase.Parse("s", "\r\n# Titel\r\n\r\nInhalt\r\nZeile 2", DateTime.UtcNow);
        Assert.Equal("Titel", e.Title);
        Assert.Empty(e.Keywords);
        Assert.Equal("Inhalt\nZeile 2", e.Content);
    }

    [Fact]
    public void Parse_WithoutHeading_UsesSlugAsTitle()
    {
        var e = FileKnowledgeBase.Parse("my-slug", "just text", DateTime.UtcNow);
        Assert.Equal("my-slug", e.Title);
        Assert.Equal("just text", e.Content);
    }

    [Fact]
    public async Task Delete_MovesToTrash_AndUpdatesIndex()
    {
        var keep = await _kb.SaveAsync("Bleibt", [], "a");
        var gone = await _kb.SaveAsync("Weg", [], "geheim");

        Assert.True(await _kb.DeleteAsync(gone.Slug));

        Assert.Equal([keep.Slug], (await _kb.ListAsync()).Select(x => x.Slug));
        Assert.Null(await _kb.ReadAsync("Weg"));
        var index = await File.ReadAllTextAsync(Path.Combine(_dir.Path, FileKnowledgeBase.IndexFileName));
        Assert.DoesNotContain("Weg", index);
        var trashed = Assert.Single(Directory.GetFiles(Path.Combine(_dir.Path, FileKnowledgeBase.TrashFolderName)));
        Assert.Contains("geheim", await File.ReadAllTextAsync(trashed));

        Assert.False(await _kb.DeleteAsync(gone.Slug));
        Assert.False(await _kb.DeleteAsync("../MEMORY"));
        Assert.False(await _kb.DeleteAsync("MEMORY"));
    }

    [Fact]
    public async Task PurgeTrash_RemovesOnlyOldEntries()
    {
        var e = await _kb.SaveAsync("Alt", [], "x");
        await _kb.DeleteAsync(e.Slug);
        var now = DateTime.UtcNow;

        Assert.Equal(0, _kb.PurgeTrash(TimeSpan.FromDays(30), now.AddDays(29)));
        Assert.Equal(1, _kb.PurgeTrash(TimeSpan.FromDays(30), now.AddDays(31)));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dir.Path, FileKnowledgeBase.TrashFolderName)));
    }
}
