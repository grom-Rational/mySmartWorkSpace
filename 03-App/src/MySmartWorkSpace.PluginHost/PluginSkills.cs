using System.ComponentModel;
using System.Text;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Skills;
using MySmartWorkSpace.Plugins;

namespace MySmartWorkSpace.PluginHost;

/// <summary>
/// Wraps a plugin tool call made by the model: asks the user first for critical tools, turns exceptions into an error text
/// for the model and keeps display-only results away from the model. It never applies to clicks in a plugin's own view.
/// </summary>
internal sealed class PluginToolInterceptor(PluginInfo plugin, PluginTool tool, string toolName, IActionApproval? approval, IUserDisplay? display, PluginLog log) : IToolInterceptor
{
    internal const string DisplayOnlyPlaceholder =
        "The result was shown to the user directly in the chat and is not visible to you for privacy reasons. " +
        "Do not summarize it and do not guess its content. Tell the user that they can see the result above.";

    public async Task<string> InvokeAsync(Func<Task<string>> invoke, CancellationToken ct)
    {
        if (tool.Critical)
        {
            if (approval is null || !await approval.ApproveAsync(new ActionApprovalRequest(Loc.T($"das Werkzeug „{tool.Name}“ des Plugins „{plugin.Name}“ ausführen", $"run the tool “{tool.Name}” of the plugin “{plugin.Name}”"), null), ct).ConfigureAwait(false))
            {
                return CriticalActions.DeniedMessage;
            }
        }

        var displayOnly = tool.ResultVisibility == ToolResultVisibility.DisplayOnly;
        string text;
        try
        {
            text = await invoke().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Write(PluginLogLevel.Error, plugin.Id, $"Werkzeug '{tool.Name}' ist fehlgeschlagen.", ex);

            // The message of a display-only tool may contain the protected data.
            return displayOnly
                ? $"Error: The plugin tool '{toolName}' failed (details in the plugin log)."
                : $"Error: The plugin tool '{toolName}' failed: {ex.Message}";
        }

        if (!displayOnly)
        {
            return text;
        }

        if (display is null)
        {
            return $"Error: The result of '{toolName}' may only be shown to the user and there is no way to show it here.";
        }

        try
        {
            await display.ShowAsync(plugin.Name, text, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Write(PluginLogLevel.Error, plugin.Id, $"Anzeige des Ergebnisses von '{tool.Name}' fehlgeschlagen.", ex);
            return $"Error: The result of '{toolName}' could not be shown to the user.";
        }

        return DisplayOnlyPlaceholder;
    }
}

/// <summary>The tools of one plugin for one conversation. Tool names get the plugin id as prefix.</summary>
public sealed class PluginSkill : ISkill
{
    public PluginSkill(PluginInfo plugin, SkillContext context, PluginLog log)
    {
        Name = plugin.Id;
        Description = $"Plugin \"{plugin.Name}\": " + (plugin.Description ?? plugin.Name);
        Instructions = plugin.Instructions;
        var prefix = plugin.Manifest!.ToolPrefix;
        // By decision the results of plugin tools are passed on unchanged (the plugin author is trusted; what a plugin fetches from outside is its own concern).
        Tools = [.. plugin.Tools.Select(t => new AgentTool(
            prefix + t.Name,
            t.Description,
            t.Handler,
            new PluginToolInterceptor(plugin, t, prefix + t.Name, context.Approval, context.Display, log),
            ResultTrust.Trusted))];
    }

    public string Name { get; }

    public string Description { get; }

    public string? Instructions { get; }

    public IReadOnlyList<AgentTool> Tools { get; }
}

/// <summary>Host tools for all plugins: list them and show a plugin's view to the user.</summary>
public sealed class PluginsHostSkill : ISkill
{
    public const string ListTool = "plugins_list";
    public const string OpenViewTool = "plugins_open_view";

    public PluginsHostSkill(PluginManager manager)
    {
        Tools =
        [
            new(ListTool, "List the installed plugins with id, name, description, whether they have a view and their tool prefix.",
                () => Task.FromResult(Describe(manager)), Trust: ResultTrust.Trusted),
            new(OpenViewTool, "Show a plugin's view to the user in the main area of the app, optionally focused on one item (e.g. a request id). The user then works in the view themselves.",
                ([Description("Plugin id from plugins_list")] string pluginId,
                 [Description("Optional target inside the view, e.g. an item id; empty for the start page")] string target) =>
                    Task.FromResult(manager.RequestOpenView(pluginId, string.IsNullOrWhiteSpace(target) ? null : target.Trim())), Trust: ResultTrust.Trusted),
        ];
    }

    public string Name => "plugins";

    public string Description => "Plugins add tools and views of other applications to this app.";

    public string? Instructions =>
        "- Plugin tools are named <pluginId>_<tool>. Call plugins_list to see which plugins exist.\n" +
        "- If the user wants to look at, decide on or edit something in a plugin, open its view with plugins_open_view instead of describing every detail; the user acts in the view.\n" +
        "- Some tool results are shown to the user only; you will be told so instead of getting the data. Never guess such content.";

    public IReadOnlyList<AgentTool> Tools { get; }

    private static string Describe(PluginManager manager)
    {
        var sb = new StringBuilder();
        foreach (var p in manager.Loaded)
        {
            sb.Append("- id=").Append(p.Id).Append(", name=").Append(p.Name);
            if (p.Description is not null)
            {
                sb.Append(", description=").Append(p.Description);
            }

            sb.Append(", view=").Append(p.View is null ? "no" : "yes").Append(", toolPrefix=").Append(p.Manifest!.ToolPrefix).Append('\n');
        }

        return sb.Length == 0 ? "No plugins are active." : sb.ToString();
    }
}

public static class PluginSkillRegistration
{
    /// <summary>Registers the skills of all plugins that were loaded successfully (call after <see cref="PluginManager.LoadAllAsync"/>).</summary>
    public static SkillRegistry AddPlugins(this SkillRegistry registry, PluginManager manager)
    {
        foreach (var plugin in manager.Loaded.ToList())
        {
            registry.Add(ctx => new PluginSkill(plugin, ctx, manager.Log));
        }

        if (manager.Loaded.Any())
        {
            registry.Add(_ => new PluginsHostSkill(manager));
        }

        return registry;
    }
}
