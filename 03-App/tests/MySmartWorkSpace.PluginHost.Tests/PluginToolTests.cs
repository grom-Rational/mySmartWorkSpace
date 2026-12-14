using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Skills;
using MySmartWorkSpace.Plugins;

namespace MySmartWorkSpace.PluginHost.Tests;

public class PluginToolTests
{
    private static async Task<(PluginManager Manager, PluginSandbox Box)> LoadSampleAsync()
    {
        var box = new PluginSandbox();
        box.AddSample("sample");
        var manager = box.CreateManager();
        await manager.LoadAllAsync();
        return (manager, box);
    }

    private static AgentTool Tool(ISkill skill, string name) => skill.Tools.Single(t => t.Name == name);

    [Fact]
    public async Task Tool_names_get_the_plugin_prefix_and_instructions_come_along()
    {
        var (manager, box) = await LoadSampleAsync();
        using var _ = box;

        var skill = manager.SkillFor("sample");

        Assert.Equal(["sample_echo", "sample_secret", "sample_wipe", "sample_boom", "sample_webview"], skill.Tools.Select(t => t.Name));
        Assert.Contains("sample_echo", skill.Instructions);
        Assert.Equal("echo: hallo", await Tool(skill, "sample_echo").CallAsync("hallo", CancellationToken.None));
    }

    [Fact]
    public async Task Plugin_tool_results_are_passed_on_unchanged_by_decision()
    {
        var (manager, box) = await LoadSampleAsync();
        using var _ = box;

        var skill = manager.SkillFor("sample");
        var host = new PluginsHostSkill(manager);

        Assert.All(skill.Tools, t => Assert.Equal(ResultTrust.Trusted, t.Trust));
        Assert.All(host.Tools, t => Assert.Equal(ResultTrust.Trusted, t.Trust));
        Assert.Equal("echo: hallo", await Tool(skill, "sample_echo").CallAsync("hallo", CancellationToken.None)); // no frame around the text
    }

    [Fact]
    public async Task Display_only_results_go_to_the_user_and_never_to_the_model()
    {
        var (manager, box) = await LoadSampleAsync();
        using var _ = box;
        var display = new FakeDisplay();

        var result = await Tool(manager.SkillFor("sample", display: display), "sample_secret").CallAsync();

        Assert.DoesNotContain("TOP-SECRET-PAYLOAD", result);
        Assert.Equal(PluginToolInterceptor.DisplayOnlyPlaceholder, result);
        var shown = Assert.Single(display.Shown);
        Assert.Equal("TOP-SECRET-PAYLOAD", shown.Text);
        Assert.Equal("Beispiel-Plugin", shown.Source);
    }

    [Fact]
    public async Task Display_only_results_are_withheld_when_there_is_no_way_to_show_them()
    {
        var (manager, box) = await LoadSampleAsync();
        using var _ = box;

        var result = await Tool(manager.SkillFor("sample"), "sample_secret").CallAsync();

        Assert.StartsWith("Error", result);
        Assert.DoesNotContain("TOP-SECRET-PAYLOAD", result);
    }

    [Fact]
    public async Task Critical_tools_need_the_users_approval_for_calls_of_the_model()
    {
        var (manager, box) = await LoadSampleAsync();
        using var _ = box;
        var denied = new FakeApproval(allow: false);
        var allowed = new FakeApproval(allow: true);

        Assert.Equal(CriticalActions.DeniedMessage, await Tool(manager.SkillFor("sample", denied), "sample_wipe").CallAsync());
        Assert.Equal(CriticalActions.DeniedMessage, await Tool(manager.SkillFor("sample"), "sample_wipe").CallAsync());
        Assert.Equal("wiped", await Tool(manager.SkillFor("sample", allowed), "sample_wipe").CallAsync());

        Assert.Contains("wipe", Assert.Single(allowed.Requests).Action);
        Assert.Single(denied.Requests);
    }

    [Fact]
    public async Task Tools_that_are_not_critical_run_without_asking()
    {
        var (manager, box) = await LoadSampleAsync();
        using var _ = box;
        var approval = new FakeApproval(allow: false);

        var result = await Tool(manager.SkillFor("sample", approval), "sample_echo").CallAsync("x", CancellationToken.None);

        Assert.Equal("echo: x", result);
        Assert.Empty(approval.Requests);
    }

    [Fact]
    public async Task A_failing_tool_becomes_an_error_text_instead_of_an_exception()
    {
        var (manager, box) = await LoadSampleAsync();
        using var _ = box;

        var result = await Tool(manager.SkillFor("sample"), "sample_boom").CallAsync();

        Assert.StartsWith("Error", result);
        Assert.Contains("kaputt", result);
        Assert.Contains("sample", File.ReadAllText(box.LogFile));
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed()
    {
        var (manager, box) = await LoadSampleAsync();
        using var _ = box;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var interceptor = Tool(manager.SkillFor("sample"), "sample_echo").Interceptor!;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interceptor.InvokeAsync(() => Task.FromCanceled<string>(cts.Token), cts.Token));
    }

    [Fact]
    public async Task The_host_skill_lists_plugins_and_opens_their_view()
    {
        var (manager, box) = await LoadSampleAsync();
        using var _ = box;
        var host = new PluginsHostSkill(manager);
        string? target = null;
        manager.ViewRequested += (_, t) => target = t;

        var list = await (Task<string>)host.Tools.Single(t => t.Name == "plugins_list").Handler.DynamicInvoke()!;
        var open = await (Task<string>)host.Tools.Single(t => t.Name == "plugins_open_view").Handler.DynamicInvoke("sample", "A-17")!;

        Assert.Contains("id=sample", list);
        Assert.Contains("toolPrefix=sample_", list);
        Assert.DoesNotContain("Error", open);
        Assert.Equal("A-17", target);
    }

    [Fact]
    public async Task Registering_plugins_adds_their_skills_and_the_host_skill_only_when_something_is_loaded()
    {
        var (manager, box) = await LoadSampleAsync();
        using var _ = box;
        using var empty = new PluginSandbox();

        var skills = new SkillRegistry().AddPlugins(manager).Create(new SkillContext(null!, null!));
        var none = new SkillRegistry().AddPlugins(empty.CreateManager()).Create(new SkillContext(null!, null!));

        Assert.Contains(skills, s => s.Name == "sample");
        Assert.Contains(skills, s => s.Name == "plugins");
        Assert.Empty(none);
    }
}
