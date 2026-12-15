using System.Text;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Skills;

/// <summary>
/// One tool the agent can call. <see cref="Handler"/> is a delegate whose parameters carry
/// <see cref="System.ComponentModel.DescriptionAttribute"/>s; the agent adapter derives the JSON schema from it.
/// It must return <c>Task&lt;string&gt;</c> and may take a trailing <see cref="CancellationToken"/>.
/// An <see cref="Interceptor"/> wraps every call of the model (approval, error handling, result filtering).
/// </summary>
public sealed record AgentTool(string Name, string Description, Delegate Handler, IToolInterceptor? Interceptor = null, ResultTrust? Trust = null);

/// <summary>
/// Where the text a tool returns comes from. <see cref="Untrusted"/> results (web pages, files, Excel, script output) are cleaned and framed
/// as data before the model sees them. <see cref="Trusted"/> results are written by the app itself. A tool without a value counts as untrusted;
/// a test makes sure every tool of the app has one.
/// </summary>
public enum ResultTrust
{
    Trusted,
    Untrusted,
}

/// <summary>Applies the result trust of a tool: untrusted results are framed, messages of the app ("DENIED", "BLOCKED") never are.</summary>
public static class ToolTrust
{
    /// <summary>The interceptor the adapter has to use for <paramref name="tool"/> (its own, wrapped by the framing if the result is untrusted).</summary>
    public static IToolInterceptor? InterceptorFor(AgentTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return (tool.Trust ?? ResultTrust.Untrusted) == ResultTrust.Untrusted ? new UntrustedResultInterceptor(tool.Name, tool.Interceptor) : tool.Interceptor;
    }
}

internal sealed class UntrustedResultInterceptor(string toolName, IToolInterceptor? inner) : IToolInterceptor
{
    public async Task<string> InvokeAsync(Func<Task<string>> invoke, CancellationToken ct)
    {
        var result = inner is null ? await invoke().ConfigureAwait(false) : await inner.InvokeAsync(invoke, ct).ConfigureAwait(false);
        return Agent.ControlMessages.IsControl(result) ? result : Agent.UntrustedContent.Wrap(result, toolName);
    }
}

/// <summary>Surrounds a tool call made by the model. <paramref name="invoke"/> runs the tool and returns its result text.</summary>
public interface IToolInterceptor
{
    Task<string> InvokeAsync(Func<Task<string>> invoke, CancellationToken ct);
}

/// <summary>A cohesive capability (browser, knowledge, excel, …) made of tools plus usage guidance for the model.</summary>
public interface ISkill
{
    /// <summary>Short id, e.g. "excel".</summary>
    string Name { get; }

    /// <summary>When to use the skill; one or two sentences.</summary>
    string Description { get; }

    /// <summary>Optional usage rules appended to the system prompt.</summary>
    string? Instructions { get; }

    IReadOnlyList<AgentTool> Tools { get; }
}

/// <summary>Everything a skill may depend on for one conversation. <paramref name="ProjectDirectory"/> is null outside a project.</summary>
public sealed record SkillContext(IKnowledgeBase Knowledge, IBrowserPort Browser, string? ProjectDirectory = null, IActionApproval? Approval = null, IUserDisplay? Display = null, UserIntent? Intent = null, string? ThreadId = null);

/// <summary>Creates the skills for a conversation. Skills are registered once at startup and instantiated per conversation.</summary>
public sealed class SkillRegistry
{
    private readonly List<Func<SkillContext, ISkill>> _factories = [];

    /// <summary>Registry with the built-in skills (knowledge, browser).</summary>
    public static SkillRegistry CreateDefault() => new SkillRegistry()
        .Add(ctx => new KnowledgeSkill(ctx.Knowledge, ctx.Approval, ctx.Display, ctx.Intent, ctx.ThreadId))
        .Add(ctx => new BrowserSkill(ctx.Browser));

    public SkillRegistry Add(Func<SkillContext, ISkill> factory)
    {
        _factories.Add(factory ?? throw new ArgumentNullException(nameof(factory)));
        return this;
    }

    public IReadOnlyList<ISkill> Create(SkillContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var skills = _factories.Select(f => f(context)).ToList();
        var duplicate = skills.SelectMany(s => s.Tools).GroupBy(t => t.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Tool name '{duplicate.Key}' is defined by more than one skill.");
        }

        return skills;
    }

    /// <summary>System prompt section describing all skills.</summary>
    public static string BuildPrompt(IEnumerable<ISkill> skills)
    {
        var sb = new StringBuilder("\n<workspace_skills>\n");
        foreach (var skill in skills)
        {
            sb.Append("## Skill: ").Append(skill.Name).Append('\n')
              .Append(skill.Description.Trim()).Append('\n')
              .Append("Tools: ").Append(string.Join(", ", skill.Tools.Select(t => t.Name))).Append('\n');
            if (!string.IsNullOrWhiteSpace(skill.Instructions))
            {
                sb.Append(skill.Instructions.Trim()).Append('\n');
            }

            sb.Append('\n');
        }

        return sb.Append("</workspace_skills>\n").ToString();
    }
}
