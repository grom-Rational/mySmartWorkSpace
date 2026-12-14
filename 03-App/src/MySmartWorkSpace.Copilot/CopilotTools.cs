using MySmartWorkSpace.Core.Skills;
using Microsoft.Copilot;
using Microsoft.Extensions.AI;

namespace MySmartWorkSpace.Copilot;

/// <summary>Exposes skill tools to the Copilot runtime as custom tools.</summary>
internal static class CopilotTools
{
    public static List<AIFunction> Create(IEnumerable<ISkill> skills)
    {
        var noPrompt = new CopilotToolOptions { SkipPermission = true };
        return skills
            .SelectMany(s => s.Tools)
            .Select(t =>
            {
                AIFunction function = CopilotTool.DefineTool(
                    t.Handler,
                    toolOptions: noPrompt,
                    factoryOptions: new AIFunctionFactoryOptions { Name = t.Name, Description = t.Description });
                var interceptor = ToolTrust.InterceptorFor(t); // frames untrusted results (web, files, Excel) as data
                return interceptor is null ? function : new InterceptedFunction(function, interceptor);
            })
            .ToList();
    }

    /// <summary>Runs every call through the tool's interceptor; the result is always the text the interceptor returns.</summary>
    internal sealed class InterceptedFunction(AIFunction inner, IToolInterceptor interceptor) : DelegatingAIFunction(inner)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) =>
            await interceptor.InvokeAsync(async () => ToText(await base.InvokeCoreAsync(arguments, cancellationToken).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);

        private static string ToText(object? result) => result switch
        {
            null => string.Empty,
            string s => s,
            System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } e => e.GetString() ?? string.Empty,
            System.Text.Json.JsonElement e => e.GetRawText(),
            _ => result.ToString() ?? string.Empty,
        };
    }
}
