using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Skills;
using MySmartWorkSpace.Skills.Office;

namespace MySmartWorkSpace.Skills.Tests;

/// <summary>
/// Every tool the model can call has to say where its result comes from. A new tool without a decision fails here, so nobody can add
/// a channel for outside text that bypasses the filter and the frame (see UntrustedContent).
/// </summary>
public sealed class ToolTrustCompletenessTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "msw-trust-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private List<AgentTool> AllTools()
    {
        var registry = SkillRegistry.CreateDefault()
            .Add(ctx => new ExcelSkill(ctx.Browser))
            .Add(ctx => new ScriptSkillHost(ctx.Browser, [], learnRoot: Path.Combine(_dir, "skills"), approval: ctx.Approval));
        var skills = registry.Create(new SkillContext(new FileKnowledgeBase(Path.Combine(_dir, "memory")), new NoBrowser())).ToList();
        skills.Add(new WorkspaceSkill(new WorkspaceToolContext(() => throw new NotSupportedException(), (_, _) => Task.FromResult(string.Empty)), null));
        return [.. skills.SelectMany(s => s.Tools)];
    }

    [Fact]
    public void EveryToolHasAnExplicitDecision()
    {
        var undecided = AllTools().Where(t => t.Trust is null).Select(t => t.Name).ToList();

        Assert.True(undecided.Count == 0, "Tools without a result trust: " + string.Join(", ", undecided));
    }

    [Fact]
    public void TheClassification_IsExactlyThisTable_SoAChangeIsAConsciousOne()
    {
        var expected = new Dictionary<string, ResultTrust>
        {
            // outside text: pages, cells, files, script output
            ["browser_navigate"] = ResultTrust.Untrusted,
            ["browser_snapshot"] = ResultTrust.Untrusted,
            ["browser_click"] = ResultTrust.Untrusted,
            ["browser_type"] = ResultTrust.Untrusted,
            ["browser_read_text"] = ResultTrust.Untrusted,
            ["excel_find"] = ResultTrust.Untrusted,
            ["excel_read"] = ResultTrust.Untrusted,
            ["skill_run_script"] = ResultTrust.Untrusted,
            ["site_inspect_html"] = ResultTrust.Untrusted,
            ["workspace_read"] = ResultTrust.Untrusted,
            ["workspace_list"] = ResultTrust.Untrusted,
            ["workspace_python"] = ResultTrust.Untrusted,

            // texts of the app itself, or instructions the model is meant to follow (framed separately)
            ["knowledge_search"] = ResultTrust.Trusted,
            ["knowledge_read"] = ResultTrust.Trusted,
            ["knowledge_save"] = ResultTrust.Trusted,
            ["skill_read"] = ResultTrust.Trusted,
            ["site_skill_update"] = ResultTrust.Trusted,
            ["workspace_info"] = ResultTrust.Trusted,
            ["workspace_show"] = ResultTrust.Trusted,
            ["workspace_write"] = ResultTrust.Trusted,
            ["workspace_delete"] = ResultTrust.Trusted,
            ["workspace_switch"] = ResultTrust.Trusted,
        };

        var actual = AllTools().ToDictionary(t => t.Name, t => t.Trust!.Value);

        Assert.Equal(expected.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"), actual.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}"));
    }

    private sealed class NoBrowser : IBrowserPort
    {
        public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> ClickAsync(string elementRef, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> ReadTextAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
