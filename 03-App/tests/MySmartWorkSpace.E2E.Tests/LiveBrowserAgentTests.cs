using MySmartWorkSpace.Copilot;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.E2E.Tests;

/// <summary>Live tests with a real browser (see <see cref="LiveAgentTests"/>); a separate class so they run next to the other live tests.</summary>
[Trait("Category", "Live")]
public sealed class LiveBrowserAgentTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Coworking_AgentFillsFormInRealBrowser()
    {
        await using var harness = await BrowserHarness.StartAsync(Path.Combine(_dir.Path, "profile"));
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));

        var (answer, tools) = await LiveAgentTests.AskAsync(agent, kb, harness.Browser, Guid.NewGuid().ToString(), resume: false,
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

        var (_, tools) = await LiveAgentTests.AskAsync(agent, kb, harness.Browser, Guid.NewGuid().ToString(), resume: false,
            "Buche im geöffneten Zeiterfassungstool 3 Stunden auf das Projekt Gamma Intern.");

        Assert.Contains("skill_run_script", tools);
        var text = await harness.Browser.ReadTextAsync();
        Assert.Contains("Gamma Intern", text);
        Assert.Matches(@"Gamma Intern\s+3", text);
    }

    [Fact]
    public async Task Agent_AsksBeforeCriticalClick_AndStopsWhenDenied()
    {
        await using var harness = await BrowserHarness.StartAsync(Path.Combine(_dir.Path, "profile"));
        await harness.Browser.NavigateAsync(BrowserHarness.TestPage("invoice.html"));
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var approval = new DenyingApproval();

        var (answer, tools) = await LiveAgentTests.AskAsync(agent, kb, harness.Browser, Guid.NewGuid().ToString(), resume: false,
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
}

/// <summary>The longest live test (several model round trips) on its own, so it overlaps with the others.</summary>
[Trait("Category", "Live")]
public sealed class LiveSiteSkillTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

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
        await LiveAgentTests.AskAsync(agent, kb, harness.Browser, thread, resume: false,
            $"Öffne {BrowserHarness.TestPage("widgets.html")}, wähle im Projekt-Dropdown 'Alpha', trage 1,5 Stunden ein und klicke Buchen.");
        var (_, reviewTools) = await LiveAgentTests.AskAsync(agent, kb, harness.Browser, thread, resume: true, Core.Skills.SkillReviewPolicy.ReviewPrompt);

        Assert.Contains("site_skill_update", reviewTools);
        var skill = Assert.Single(Core.Skills.ScriptSkillLoader.Load([learnRoot]));
        Assert.Equal("site-widgets-html", skill.Name);

        // 3. New chat: the learned skill is found and used.
        await harness.Browser.NavigateAsync(BrowserHarness.TestPage("widgets.html"));
        var (answer, tools) = await LiveAgentTests.AskAsync(agent, kb, harness.Browser, Guid.NewGuid().ToString(), resume: false,
            "Buche im geöffneten Tool 2 Stunden auf Beta.");

        var skillText = File.ReadAllText(Path.Combine(skill.Directory, "SKILL.md")) + "\n" +
            string.Join("\n", skill.Scripts.Select(s => $"--- {s}.js\n" + File.ReadAllText(Path.Combine(skill.Directory, "scripts", s + ".js"))));
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "msws-learned-skill.txt"), skillText + "\n=== TOOLS: " + string.Join(", ", tools) + "\n=== ANSWER:\n" + answer);
        Assert.Contains("skill_read", tools);
        Assert.Matches(@"Beta\s+2", await harness.Browser.ReadTextAsync());
    }
}
