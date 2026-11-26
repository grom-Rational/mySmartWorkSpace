using System.Text;
using Grom.Copilot;
using Grom.Core.Agent;
using Grom.Core.Domain;
using Grom.Core.Persistence;
using Grom.Core.Ports;

namespace Grom.E2E.Tests;

/// <summary>
/// Live tests against the real Copilot runtime (uses the logged-in GitHub account and consumes requests).
/// Run only these: dotnet test --filter Category=Live ; skip them: --filter Category!=Live
/// </summary>
[Trait("Category", "Live")]
public sealed class LiveAgentTests : IDisposable
{
    private static readonly Project TestProject = new("e2e", "E2E-Test", DateTimeOffset.UnixEpoch);
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Agent_UsesKnowledgeBase_ToAnswer()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        await kb.SaveAsync("Projekt-Codename", ["codename", "projekt"], "Der geheime Codename des Projekts lautet NACHTFALKE-7.");

        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var (answer, tools) = await AskAsync(agent, kb, new NoBrowser(), Guid.NewGuid().ToString(), resume: false,
            "Wie lautet der Codename des Projekts? Schau in der Wissensbasis nach.");

        Assert.Contains(tools, t => t.StartsWith("knowledge_", StringComparison.Ordinal));
        Assert.Contains("NACHTFALKE-7", answer);
    }

    [Fact]
    public async Task Agent_SavesKnowledge_WhenUserAsks()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));

        var (_, tools) = await AskAsync(agent, kb, new NoBrowser(), Guid.NewGuid().ToString(), resume: false,
            "/remember Unser Teammeeting ist jeden Dienstag um 9:30 Uhr in Raum Merkur.");

        Assert.Contains("knowledge_save", tools);
        var entries = await kb.ListAsync();
        Assert.NotEmpty(entries);
        Assert.Contains(entries, e => e.Content.Contains("Merkur", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Conversation_IsResumedAfterRestart()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        var copilotDir = Path.Combine(_dir.Path, "copilot");
        var threadId = Guid.NewGuid().ToString();

        await using (var first = new CopilotAgent(copilotDir))
        {
            await AskAsync(first, kb, new NoBrowser(), threadId, resume: false,
                "Merke dir für dieses Gespräch: Mein Lieblingstier ist der Kolibri. Antworte nur mit OK.");
        }

        await using var second = new CopilotAgent(copilotDir);
        var (answer, _) = await AskAsync(second, kb, new NoBrowser(), threadId, resume: true,
            "Was ist mein Lieblingstier? Antworte mit einem Wort.");

        Assert.Contains("Kolibri", answer, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Coworking_AgentFillsFormInRealBrowser()
    {
        await using var harness = await BrowserHarness.StartAsync(Path.Combine(_dir.Path, "profile"));
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));

        var (answer, tools) = await AskAsync(agent, kb, harness.Browser, Guid.NewGuid().ToString(), resume: false,
            $"Öffne {BrowserHarness.TestPage("form.html")} im Browser, trage im Feld Name 'Grom' ein, wähle Team Beta " +
            "und klicke auf 'Begrüßen'. Sag mir dann, was im Ergebnis steht.");

        Assert.Contains("browser_navigate", tools);
        Assert.Contains("browser_click", tools);
        Assert.Contains("Hallo, Grom! Team: Beta", await harness.Browser.ReadTextAsync());
        Assert.Contains("Hallo, Grom", answer);
    }

    private static async Task<(string Answer, List<string> Tools)> AskAsync(
        IAgentPort agent, IKnowledgeBase kb, IBrowserPort browser, string threadId, bool resume, string prompt)
    {
        var system = SystemPromptBuilder.Build(TestProject, string.Empty, await kb.GetIndexMarkdownAsync());
        await using var conversation = await agent.OpenAsync(new AgentConversationRequest(threadId, resume, system, Path.GetTempPath(), kb, browser));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var answer = new StringBuilder();
        var tools = new List<string>();
        var errors = new List<string>();
        await foreach (var evt in conversation.SendAsync(prompt, timeout.Token))
        {
            switch (evt)
            {
                case AgentMessage m:
                    answer.AppendLine(m.Text);
                    break;
                case AgentToolStarted t:
                    tools.Add(t.ToolName);
                    break;
                case AgentError e:
                    errors.Add(e.Message);
                    break;
            }
        }

        Assert.True(errors.Count == 0, "Agent errors: " + string.Join(" | ", errors));
        return (answer.ToString(), tools);
    }

    private sealed class NoBrowser : IBrowserPort
    {
        public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default) => throw new InvalidOperationException("No browser in this test.");
        public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => throw new InvalidOperationException("No browser in this test.");
        public Task<string> ClickAsync(string elementRef, CancellationToken ct = default) => throw new InvalidOperationException("No browser in this test.");
        public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => throw new InvalidOperationException("No browser in this test.");
        public Task<string> ReadTextAsync(CancellationToken ct = default) => throw new InvalidOperationException("No browser in this test.");
    }
}
