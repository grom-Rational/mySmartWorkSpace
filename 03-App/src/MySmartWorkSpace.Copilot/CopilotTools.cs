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
            .Select(t => CopilotTool.DefineTool(
                t.Handler,
                toolOptions: noPrompt,
                factoryOptions: new AIFunctionFactoryOptions { Name = t.Name, Description = t.Description }))
            .ToList();
    }
}
