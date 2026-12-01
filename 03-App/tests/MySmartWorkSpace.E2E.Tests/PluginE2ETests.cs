using System.Diagnostics;
using MySmartWorkSpace.App.Browser;

namespace MySmartWorkSpace.E2E.Tests;

/// <summary>Plugins in the real app and the invisible plugin browser with real WebView2.</summary>
public sealed class PluginE2ETests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task App_LoadsPluginsFromTheDataFolder_AndSurvivesABrokenOne()
    {
        var data = Path.Combine(_dir.Path, "data");
        CopySample(Path.Combine(data, "plugins", "sample"));
        var broken = Path.Combine(data, "plugins", "broken");
        Directory.CreateDirectory(broken);
        await File.WriteAllTextAsync(Path.Combine(broken, "plugin.json"), "{ nope");

        var resultFile = Path.Combine(_dir.Path, "smoke.txt");
        var start = new ProcessStartInfo(AppSmokeTests.FindAppExe()) { UseShellExecute = false };
        start.ArgumentList.Add("--smoke-test");
        start.ArgumentList.Add(resultFile);
        start.Environment["MYSMARTWORKSPACE_DATA_DIR"] = data;
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("mySmartWorkSpace.exe did not finish within 90s.");
        }

        Assert.Equal("OK", await File.ReadAllTextAsync(resultFile));
        Assert.True(File.Exists(Path.Combine(data, "plugin-data", "sample", "initialized.txt")), "the sample plugin was not started");
        var log = await File.ReadAllTextAsync(Path.Combine(data, "plugins.log"));
        Assert.Contains("[sample] Geladen", log);
        Assert.Contains("[broken]", log);
    }

    [Fact]
    public async Task PluginBrowser_RunsScriptsInTheSharedProfile_WithoutDisturbingTheVisibleBrowser()
    {
        var profile = Path.Combine(_dir.Path, "profile");
        await using var visible = await BrowserHarness.StartAsync(profile);
        await visible.Browser.NavigateAsync(BrowserHarness.TestPage("form.html"));

        var factory = new WebView2PluginBrowserFactory(() => profile, visible.Dispatcher);
        await using var hidden = await factory.CreateAsync("e2e", null, CancellationToken.None);
        await hidden.NavigateAsync(BrowserHarness.TestPage("page2.html"));

        var title = await hidden.RunScriptAsync("return document.title + ':' + args.n;", """{"n": 7}""");
        Assert.EndsWith(":7\"", title);
        Assert.Contains("page2.html", hidden.CurrentUrl);

        // The tab the user (and Sparky) sees is untouched.
        Assert.Contains("form.html", await visible.UiAsync(() => visible.Browser.CurrentUrl));
        var snapshot = await visible.Browser.SnapshotAsync();
        Assert.Equal("Sparky Testformular", snapshot.Title);

        await Assert.ThrowsAsync<InvalidOperationException>(() => hidden.RunScriptAsync("throw new Error('kaputt');"));
        await hidden.ShowAsync("Anmeldung");
        await hidden.HideAsync();

        var file = await hidden.DownloadAsync(BrowserHarness.TestPage("page2.html"));
        Assert.Equal("page2.html", file.FileName);
        Assert.NotEmpty(file.Content);
    }

    [Fact]
    public async Task Plugin_ShowsItsOwnXamlView_AndUsesTheHostsWebViewEnvironment()
    {
        var data = Path.Combine(_dir.Path, "data");
        CopySample(Path.Combine(data, "plugins", "sample"));
        using var ui = new UiThread();

        var (heading, target, webview) = await ui.InvokeAsync(async () =>
        {
            if (System.Windows.Application.Current is null)
            {
                _ = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            }

            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var manager = new PluginHost.PluginManager(
                Path.Combine(data, "plugins"),
                id => Path.Combine(data, "plugin-data", id),
                new PluginHost.FilePluginSettings(Path.Combine(data, "plugins.json")),
                new PluginHost.PluginLog(Path.Combine(data, "plugins.log")),
                dispatcher,
                new WebView2PluginBrowserFactory(() => Path.Combine(data, "profile"), dispatcher));
            await manager.LoadAllAsync();
            var plugin = Assert.Single(manager.Plugins);
            Assert.True(plugin.IsLoaded, plugin.Error);

            // XAML of the plugin's own assembly, with a resource dictionary loaded by pack URI, inside an isolated load context.
            var content = (System.Windows.Controls.UserControl)plugin.View!.CreateContent();
            plugin.View.Navigate("A-17");
            var panel = (System.Windows.Controls.StackPanel)content.Content;
            var headingBlock = (System.Windows.Controls.TextBlock)panel.Children[0];
            var targetBlock = (System.Windows.Controls.TextBlock)panel.Children[1];
            var accent = ((System.Windows.Media.SolidColorBrush)headingBlock.Foreground).Color;

            var skill = new PluginHost.PluginSkill(plugin, new MySmartWorkSpace.Core.Skills.SkillContext(null!, null!), manager.Log);
            var tool = skill.Tools.Single(t => t.Name == "sample_webview");
            var result = await tool.Interceptor!.InvokeAsync(() => (Task<string>)tool.Handler.DynamicInvoke()!, CancellationToken.None);
            return (accent.ToString(), targetBlock.Text, result);
        });

        Assert.Equal("#FF6F8FAF", heading);
        Assert.Equal("Ziel: A-17", target);
        Assert.Equal("webview:2", webview);
    }

    private static void CopySample(string target)
    {
        var source = Path.Combine(AppContext.BaseDirectory, "TestPlugins", "sample");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }
}
