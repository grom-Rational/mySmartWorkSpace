using System.ComponentModel;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Skills;

namespace MySmartWorkSpace.Core.Tests;

public sealed class SkillRegistryTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private SkillContext Context() => new(new FileKnowledgeBase(_dir.Path), new AgentToolboxTests.FakeBrowser());

    [Fact]
    public void Default_ContainsBrowserAndKnowledgeTools()
    {
        var skills = SkillRegistry.CreateDefault().Create(Context());

        Assert.Equal(["knowledge", "browser"], skills.Select(s => s.Name));
        var tools = skills.SelectMany(s => s.Tools).Select(t => t.Name).ToList();
        Assert.Equal(MySmartWorkSpace.Core.Agent.AgentToolbox.ToolNames.Order(), tools.Order());
    }

    [Fact]
    public void DuplicateToolNames_AreRejected()
    {
        var registry = SkillRegistry.CreateDefault().Add(_ => new TestSkill("dup", "browser_click"));

        var ex = Assert.Throws<InvalidOperationException>(() => registry.Create(Context()));
        Assert.Contains("browser_click", ex.Message);
    }

    [Fact]
    public async Task ToolHandlers_AreInvocable()
    {
        var intent = new MySmartWorkSpace.Core.Ports.UserIntent();
        intent.BeginTurn("Merk dir das bitte");
        var skills = SkillRegistry.CreateDefault().Create(new SkillContext(new FileKnowledgeBase(_dir.Path), new AgentToolboxTests.FakeBrowser(), Intent: intent));
        var save = skills.SelectMany(s => s.Tools).Single(t => t.Name == "knowledge_save");

        var result = await (Task<string>)save.Handler.DynamicInvoke("Zeit buchen", "zeit", "1. Schritt", CancellationToken.None)!;

        Assert.Contains("Saved knowledge entry", result);
    }

    [Fact]
    public async Task KnowledgeSave_WithoutRequestOrApproval_SavesNothing()
    {
        var skills = SkillRegistry.CreateDefault().Create(Context());
        var save = skills.SelectMany(s => s.Tools).Single(t => t.Name == "knowledge_save");

        var result = await (Task<string>)save.Handler.DynamicInvoke("Zeit buchen", "zeit", "1. Schritt", CancellationToken.None)!;

        Assert.StartsWith("Error: knowledge can only be saved", result);
        Assert.Empty(await new FileKnowledgeBase(_dir.Path).ListAsync());
    }

    [Fact]
    public void AllToolParameters_HaveDescriptions()
    {
        foreach (var tool in SkillRegistry.CreateDefault().Create(Context()).SelectMany(s => s.Tools))
        {
            foreach (var p in tool.Handler.Method.GetParameters().Where(p => p.ParameterType != typeof(CancellationToken)))
            {
                Assert.True(p.GetCustomAttributes(typeof(DescriptionAttribute), false).Length > 0, $"{tool.Name}.{p.Name} lacks [Description]");
            }

            Assert.Equal(typeof(Task<string>), tool.Handler.Method.ReturnType);
        }
    }

    [Fact]
    public void BuildPrompt_ListsSkillsToolsAndInstructions()
    {
        var prompt = SkillRegistry.BuildPrompt([new TestSkill("excel", "excel_find") { Instructions = "Use excel_find first." }]);

        Assert.Contains("## Skill: excel", prompt);
        Assert.Contains("Tools: excel_find", prompt);
        Assert.Contains("Use excel_find first.", prompt);
    }

    private sealed class TestSkill(string name, string tool) : ISkill
    {
        public string Name => name;

        public string Description => "Test skill.";

        public string? Instructions { get; init; }

        public IReadOnlyList<AgentTool> Tools { get; } = [new(tool, "t", (CancellationToken _) => Task.FromResult("ok"))];
    }
}
