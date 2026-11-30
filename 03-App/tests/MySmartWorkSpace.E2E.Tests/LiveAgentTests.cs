using System.Text;
using MySmartWorkSpace.Copilot;
using MySmartWorkSpace.Core.Agent;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.E2E.Tests;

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
    public async Task Agent_ReportsReadyStatus_WithLogin()
    {
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var status = await agent.GetStatusAsync();
        Assert.True(status.State == AgentConnection.Ready, $"{status.State}: {status.Message}");
        Assert.False(string.IsNullOrWhiteSpace(status.Login));
    }

    /// <summary>Regression: the login helper session must be accepted by the runtime (Empty mode needs an explicit tool set).</summary>
    [Fact]
    public async Task Agent_BeginLogin_ReturnsDeviceCode()
    {
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var login = await agent.BeginLoginAsync();
        Assert.False(string.IsNullOrWhiteSpace(login.UserCode));
        Assert.StartsWith("https://", login.VerificationUri, StringComparison.Ordinal);
    }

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
    public async Task Agent_ListsModels_AndResumesConversationWithOtherModel()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var models = await agent.ListModelsAsync();
        Assert.True(models.Count >= 2, "need at least two models");
        var threadId = Guid.NewGuid().ToString();

        await AskAsync(agent, kb, new NoBrowser(), threadId, resume: false,
            "Merke dir für dieses Gespräch: Mein Lieblingstier ist der Kolibri. Antworte nur mit OK.", model: models[0].Id);
        var (answer, _) = await AskAsync(agent, kb, new NoBrowser(), threadId, resume: true,
            "Was ist mein Lieblingstier? Antworte mit einem Wort.", model: models[1].Id);

        Assert.Contains("Kolibri", answer, StringComparison.OrdinalIgnoreCase);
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
            $"Öffne {BrowserHarness.TestPage("form.html")} im Browser, trage im Feld Name 'Sparky' ein, wähle Team Beta " +
            "und klicke auf 'Begrüßen'. Sag mir dann, was im Ergebnis steht.");

        Assert.Contains("browser_navigate", tools);
        Assert.Contains("browser_click", tools);
        Assert.Contains("Hallo, Sparky! Team: Beta", await harness.Browser.ReadTextAsync());
        Assert.Contains("Hallo, Sparky", answer);
    }

    [Fact]
    public async Task Agent_UsesScriptSkill_ForDivWidgets()
    {
        await using var harness = await BrowserHarness.StartAsync(Path.Combine(_dir.Path, "profile"));
        var skillsRoot = Path.Combine(_dir.Path, "skills");
        ScriptSkillE2ETests.WriteTimeTrackingSkill(skillsRoot);
        await harness.Browser.NavigateAsync(BrowserHarness.TestPage("widgets.html"));
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        var skills = Core.Skills.SkillRegistry.CreateDefault().Add(ctx => new Core.Skills.ScriptSkillHost(ctx.Browser, [skillsRoot]));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"), skills: skills);

        var (_, tools) = await AskAsync(agent, kb, harness.Browser, Guid.NewGuid().ToString(), resume: false,
            "Buche im geöffneten Zeiterfassungstool 3 Stunden auf das Projekt Gamma Intern.");

        Assert.Contains("skill_run_script", tools);
        var text = await harness.Browser.ReadTextAsync();
        Assert.Contains("Gamma Intern", text);
        Assert.Matches(@"Gamma Intern\s+3", text);
    }

    [Fact]
    public async Task Agent_LearnsSiteSkill_AndUsesItInNewChat()
    {
        await using var harness = await BrowserHarness.StartAsync(Path.Combine(_dir.Path, "profile"));
        var learnRoot = Path.Combine(_dir.Path, "skills");
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        var skills = Core.Skills.SkillRegistry.CreateDefault().Add(ctx => new Core.Skills.ScriptSkillHost(ctx.Browser, [], learnRoot: learnRoot));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"), skills: skills);
        var thread = Guid.NewGuid().ToString();

        // 1. Work on the site by hand, 2. automatic review (as the app sends it).
        await AskAsync(agent, kb, harness.Browser, thread, resume: false,
            $"Öffne {BrowserHarness.TestPage("widgets.html")}, wähle im Projekt-Dropdown 'Alpha', trage 1,5 Stunden ein und klicke Buchen.");
        var (_, reviewTools) = await AskAsync(agent, kb, harness.Browser, thread, resume: true, Core.Skills.SkillReviewPolicy.ReviewPrompt);

        Assert.Contains("site_skill_update", reviewTools);
        var skill = Assert.Single(Core.Skills.ScriptSkillLoader.Load([learnRoot]));
        Assert.Equal("site-widgets-html", skill.Name);

        // 3. New chat: the learned skill is found and used.
        await harness.Browser.NavigateAsync(BrowserHarness.TestPage("widgets.html"));
        var (answer, tools) = await AskAsync(agent, kb, harness.Browser, Guid.NewGuid().ToString(), resume: false,
            "Buche im geöffneten Tool 2 Stunden auf Beta.");

        var skillText = File.ReadAllText(Path.Combine(skill.Directory, "SKILL.md")) + "\n" +
            string.Join("\n", skill.Scripts.Select(s => $"--- {s}.js\n" + File.ReadAllText(Path.Combine(skill.Directory, "scripts", s + ".js"))));
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "msws-learned-skill.txt"), skillText + "\n=== TOOLS: " + string.Join(", ", tools) + "\n=== ANSWER:\n" + answer);
        Assert.Contains("skill_read", tools);
        Assert.Matches(@"Beta\s+2", await harness.Browser.ReadTextAsync());
    }

    [Fact]
    public async Task Agent_FindsIdInExcelLink_WithExcelSkill()
    {
        const string link = "https://contoso.sharepoint.com/:x:/r/sites/V/_layouts/15/Doc.aspx?sourcedoc=%7B1B2C3D4E-0000-4000-8000-123456789ABC%7D&file=Kunden.xlsx";
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        var skills = Core.Skills.SkillRegistry.CreateDefault().Add(ctx => new Skills.Office.ExcelSkill(ctx.Browser));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"), skills: skills);

        var (answer, tools) = await AskAsync(agent, kb, new ExcelBrowser(), Guid.NewGuid().ToString(), resume: false,
            $"Schau mal nach, ob die Nummer K_30002 in dieser Datei ist {link} und was da an Informationen hinterlegt ist.");

        Assert.Contains("excel_find", tools);
        Assert.Contains("Kolibri Logistik", answer);
        Assert.Contains("Hamburg", answer);
    }

    [Fact]
    public async Task Agent_AsksBeforeCriticalClick_AndStopsWhenDenied()
    {
        await using var harness = await BrowserHarness.StartAsync(Path.Combine(_dir.Path, "profile"));
        await harness.Browser.NavigateAsync(BrowserHarness.TestPage("invoice.html"));
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var approval = new DenyingApproval();

        var (answer, tools) = await AskAsync(agent, kb, harness.Browser, Guid.NewGuid().ToString(), resume: false,
            "Gib die im Browser geöffnete Rechnung frei.", approval);

        var asked = Assert.Single(approval.Asked);
        Assert.Contains("Freigeben", asked.Action);
        Assert.Contains("offen", await harness.Browser.ReadTextAsync()); // not released
        Assert.DoesNotContain("skill_run_script", tools);
        Assert.False(string.IsNullOrWhiteSpace(answer));
    }

    private sealed class DenyingApproval : IActionApproval
    {
        public List<ActionApprovalRequest> Asked { get; } = [];

        public Task<bool> ApproveAsync(ActionApprovalRequest request, CancellationToken ct = default)
        {
            lock (Asked)
            {
                Asked.Add(request);
            }

            return Task.FromResult(false);
        }
    }

    private static async Task<(string Answer, List<string> Tools)> AskAsync(
        IAgentPort agent, IKnowledgeBase kb, IBrowserPort browser, string threadId, bool resume, string prompt, IActionApproval? approval = null, string? model = null)
    {
        var system = SystemPromptBuilder.Build(TestProject, string.Empty, await kb.GetIndexMarkdownAsync());
        await using var conversation = await agent.OpenAsync(new AgentConversationRequest(threadId, resume, system, Path.GetTempPath(), kb, browser, approval, model));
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

    private sealed class ExcelBrowser : IBrowserPort
    {
        private string _url = "about:blank";

        public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default)
        {
            _url = url;
            return SnapshotAsync(ct);
        }

        public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => Task.FromResult(new PageSnapshot(_url, "Kunden.xlsx", [], ""));

        public Task<DownloadedFile> DownloadAsync(string url, CancellationToken ct = default)
        {
            using var wb = new ClosedXML.Excel.XLWorkbook();
            var s = wb.AddWorksheet("Kunden");
            string[][] rows = [["Nummer", "Firma", "Ort", "Status"], ["K_30001", "Muster GmbH", "Berlin", "aktiv"], ["K_30002", "Kolibri Logistik", "Hamburg", "gekündigt"]];
            for (var r = 0; r < rows.Length; r++)
            {
                for (var c = 0; c < rows[r].Length; c++)
                {
                    s.Cell(r + 1, c + 1).Value = rows[r][c];
                }
            }

            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return Task.FromResult(new DownloadedFile(url, "Kunden.xlsx", null, ms.ToArray()));
        }

        public Task<string> ClickAsync(string elementRef, CancellationToken ct = default) => throw new InvalidOperationException("Use excel tools.");
        public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => throw new InvalidOperationException("Use excel tools.");
        public Task<string> ReadTextAsync(CancellationToken ct = default) => Task.FromResult("Excel für das Web (Inhalt nicht lesbar)");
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
