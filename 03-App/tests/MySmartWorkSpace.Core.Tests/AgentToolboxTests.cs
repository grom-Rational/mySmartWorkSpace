using MySmartWorkSpace.Core.Agent;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Rendering;

namespace MySmartWorkSpace.Core.Tests;

public sealed class AgentToolboxTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FileKnowledgeBase _kb;
    private readonly FakeBrowser _browser = new();
    private readonly AgentToolbox _box;

    public AgentToolboxTests()
    {
        _kb = new FileKnowledgeBase(_dir.Path);
        _box = new AgentToolbox(_kb, _browser);
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task KnowledgeSave_ThenSearch_ThenRead()
    {
        var saved = await _box.KnowledgeSaveAsync("Zeit buchen", "zeiterfassung, projekt", "1. Öffne Portal");
        Assert.Contains("zeit-buchen", saved);

        var search = await _box.KnowledgeSearchAsync("zeiterfassung");
        Assert.Contains("Zeit buchen (slug: zeit-buchen)", search);

        var read = await _box.KnowledgeReadAsync("zeit-buchen");
        Assert.Contains("1. Öffne Portal", read);
        Assert.Contains("Keywords: zeiterfassung, projekt", read);
    }

    [Fact]
    public async Task KnowledgeSave_RequiresTitleAndContent() =>
        Assert.StartsWith("Error", await _box.KnowledgeSaveAsync(" ", "", "x"));

    [Fact]
    public async Task KnowledgeRead_Unknown_GivesGuidance() =>
        Assert.Contains("knowledge_search", await _box.KnowledgeReadAsync("nope"));

    [Fact]
    public async Task KnowledgeSearch_NoHits_SaysSo() =>
        Assert.Contains("No knowledge entries", await _box.KnowledgeSearchAsync("nothing"));

    [Fact]
    public async Task BrowserNavigate_NormalizesUrl_AndFormatsSnapshot()
    {
        var result = await _box.BrowserNavigateAsync("example.com");
        Assert.Equal("https://example.com/", _browser.LastUrl);
        Assert.Contains("[e1] button \"OK\"", result);
    }

    [Fact]
    public async Task BrowserErrors_AreReturnedAsText()
    {
        _browser.Fail = true;
        Assert.Equal("Error: boom", await _box.BrowserClickAsync("e1"));
        Assert.Equal("Error: boom", await _box.BrowserSnapshotAsync());
    }

    [Fact]
    public async Task BrowserNavigate_InvalidUrl_ReturnsError() =>
        Assert.StartsWith("Error", await _box.BrowserNavigateAsync("not a url"));

    [Fact]
    public async Task Cancellation_IsNotSwallowed()
    {
        _browser.Cancel = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _box.BrowserSnapshotAsync());
    }

    [Theory]
    [InlineData("https://a.de/x?y=1", "https://a.de/x?y=1")]
    [InlineData("intranet.firma.de", "https://intranet.firma.de/")]
    [InlineData("http://localhost:5000", "http://localhost:5000/")]
    [InlineData("file:///C:/test.html", "file:///C:/test.html")]
    public void NormalizeUrl_Valid(string input, string expected) =>
        Assert.Equal(expected, AgentToolbox.NormalizeUrl(input));

    [Theory]
    [InlineData("")]
    [InlineData("javascript:alert(1)")]
    [InlineData("hello")]
    public void NormalizeUrl_Invalid(string input) =>
        Assert.Throws<ArgumentException>(() => AgentToolbox.NormalizeUrl(input));

    [Fact]
    public void ToolNames_AreUnique() =>
        Assert.Equal(AgentToolbox.ToolNames.Count, AgentToolbox.ToolNames.Distinct().Count());

    internal sealed class FakeBrowser : IBrowserPort
    {
        public bool Fail { get; set; }
        public bool Cancel { get; set; }
        public string? LastUrl { get; private set; }

        private static PageSnapshot Snap(string url) => new(url, "T", [new PageElement("e1", "button", "OK")], "text");

        public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default)
        {
            Check();
            LastUrl = url;
            return Task.FromResult(Snap(url));
        }

        public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default)
        {
            Check();
            return Task.FromResult(Snap(LastUrl ?? "about:blank"));
        }

        public Task<string> ClickAsync(string elementRef, CancellationToken ct = default)
        {
            Check();
            return Task.FromResult("clicked");
        }

        public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default)
        {
            Check();
            return Task.FromResult("typed");
        }

        public Task<string> ReadTextAsync(CancellationToken ct = default)
        {
            Check();
            return Task.FromResult("text");
        }

        private void Check()
        {
            if (Cancel)
            {
                throw new OperationCanceledException();
            }

            if (Fail)
            {
                throw new InvalidOperationException("boom");
            }
        }
    }
}

public class SnapshotFormatterTests
{
    [Fact]
    public void Format_IncludesRefsValuesAndText()
    {
        var text = SnapshotFormatter.Format(new PageSnapshot("https://x", "Titel",
            [new PageElement("e1", "textbox", "Name", "Max"), new PageElement("e2", "link", "")], "Hallo"));

        Assert.Contains("URL: https://x", text);
        Assert.Contains("[e1] textbox \"Name\" value=\"Max\"", text);
        Assert.Contains("[e2] link\n", text);
        Assert.Contains("Visible text (excerpt):\nHallo", text);
    }

    [Fact]
    public void Format_CapsElementCount()
    {
        var elements = Enumerable.Range(1, SnapshotFormatter.MaxElements + 5).Select(i => new PageElement($"e{i}", "link", "x")).ToList();
        var text = SnapshotFormatter.Format(new PageSnapshot("u", "t", elements, ""));
        Assert.Contains("5 more elements omitted", text);
        Assert.DoesNotContain($"[e{SnapshotFormatter.MaxElements + 1}]", text);
    }

    [Fact]
    public void Format_NoElements() =>
        Assert.Contains("(none)", SnapshotFormatter.Format(new PageSnapshot("u", "t", [], "")));
}

public class SystemPromptBuilderTests
{
    private static readonly Project P = new("p", "Zeiterfassung", DateTimeOffset.UnixEpoch);

    [Fact]
    public void Build_ContainsProjectKnowledgeAndRules()
    {
        var prompt = SystemPromptBuilder.Build(P, "Sei knapp.", "# Knowledge index\n- **Zeit buchen**");

        Assert.Contains("\"Zeiterfassung\"", prompt);
        Assert.Contains("- **Zeit buchen**", prompt);
        Assert.Contains("Sei knapp.", prompt);
        Assert.Contains("Only call knowledge_save when the user explicitly asks", prompt);
        Assert.Contains("Never enter passwords", prompt);
    }

    [Fact]
    public void Build_WithoutInstructions_OmitsSection() =>
        Assert.DoesNotContain("Project instructions", SystemPromptBuilder.Build(P, "  ", "idx"));

    [Fact]
    public void Build_ExplainsChartsDiagramsAndPictures_WithExamplesTheAppAccepts()
    {
        var prompt = SystemPromptBuilder.Build(P, string.Empty, "idx");

        Assert.Contains("```chart", prompt);
        Assert.Contains("```mermaid", prompt);
        Assert.Contains("```html and ```svg", prompt);
        Assert.Contains(SystemPromptBuilder.BarExample, prompt);
        Assert.Contains(SystemPromptBuilder.ScatterExample, prompt);
        Assert.Contains("\"points\":[{\"x\":1,\"y\":2}]", prompt);
        Assert.True(ChartSpecParser.Parse(SystemPromptBuilder.BarExample).IsValid);
        Assert.True(ChartSpecParser.Parse(SystemPromptBuilder.ScatterExample).IsValid);
    }
}
