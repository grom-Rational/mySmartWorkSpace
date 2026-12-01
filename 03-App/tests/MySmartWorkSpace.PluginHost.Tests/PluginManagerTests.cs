using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Plugins;
using System.Runtime.Loader;

// Tests switch the global interface language (Loc); they must not run next to others that read texts.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace MySmartWorkSpace.PluginHost.Tests;

public class PluginManifestTests
{
    private static string Json(string id = "demo", string assembly = "Demo.dll", string abstractions = "1.0") =>
        $$"""{ "id": "{{id}}", "name": "Demo", "version": "2.1.0", "description": "d", "assembly": "{{assembly}}", "abstractionsVersion": "{{abstractions}}" }""";

    [Fact]
    public void Parses_a_valid_manifest()
    {
        var m = PluginManifest.Parse(Json("freigabe-hub"));
        Assert.Equal("freigabe-hub", m.Id);
        Assert.Equal("Demo", m.Name);
        Assert.Equal("freigabe_hub_", m.ToolPrefix);
        Assert.Equal(new Version(1, 0), m.AbstractionsVersion);
    }

    [Theory]
    [InlineData("Demo")]
    [InlineData("1demo")]
    [InlineData("de mo")]
    [InlineData("demo_x")]
    [InlineData("")]
    [InlineData("browser")]
    [InlineData("plugins")]
    public void Rejects_invalid_or_reserved_ids(string id) =>
        Assert.Throws<PluginLoadException>(() => PluginManifest.Parse(Json(id)));

    [Theory]
    [InlineData("..\\evil.dll")]
    [InlineData("sub/../../evil.dll")]
    [InlineData("C:\\evil.dll")]
    [InlineData("")]
    public void Rejects_assemblies_outside_the_plugin_folder(string assembly) =>
        Assert.Throws<PluginLoadException>(() => PluginManifest.Parse(Json(assembly: assembly)));

    [Fact]
    public void Rejects_broken_json_and_missing_version()
    {
        Assert.Throws<PluginLoadException>(() => PluginManifest.Parse("{ nope"));
        Assert.Throws<PluginLoadException>(() => PluginManifest.Parse("""{ "id": "demo", "assembly": "a.dll" }"""));
    }

    [Theory]
    [InlineData("1.0", true)]
    [InlineData("1.1", true)]
    [InlineData("1.5", false)]
    [InlineData("2.0", false)]
    [InlineData("0.9", false)]
    public void Accepts_only_the_supported_contract_version(string version, bool ok)
    {
        var manifest = PluginManifest.Parse(Json(abstractions: version));
        if (ok)
        {
            manifest.EnsureCompatible();
        }
        else
        {
            var ex = Assert.Throws<PluginLoadException>(manifest.EnsureCompatible);
            Assert.Contains(version, ex.Message);
        }
    }
}

public class PluginManagerTests
{
    [Fact]
    public async Task Loads_a_plugin_isolated_with_view_badge_and_data_folder()
    {
        using var box = new PluginSandbox();
        box.AddSample("sample");
        var manager = box.CreateManager();

        await manager.LoadAllAsync();

        var plugin = Assert.Single(manager.Plugins);
        Assert.True(plugin.Status == PluginStatus.Loaded, plugin.Error);
        Assert.Equal("Beispiel", plugin.View!.Title);
        Assert.Equal(3, plugin.Badge);
        Assert.Equal(5, plugin.Tools.Count);
        Assert.True(File.Exists(Path.Combine(box.DataRoot, "sample", "initialized.txt")));

        var context = AssemblyLoadContext.GetLoadContext(plugin.Instance!.GetType().Assembly);
        Assert.StartsWith("plugin:", context!.Name);
        Assert.Same(typeof(IPlugin).Assembly, AssemblyLoadContext.Default.Assemblies.Single(a => a.GetName().Name == PluginLoadContext.SharedAssemblyName));
    }

    [Fact]
    public async Task Plugins_follow_the_host_settings_and_their_texts_follow_the_language()
    {
        using var box = new PluginSandbox();
        box.AddSample("sample");
        var manager = box.CreateManager();
        manager.Settings.IsDark = true;
        manager.Settings.Model = "m1";
        await manager.LoadAllAsync();
        var file = Path.Combine(box.DataRoot, "sample", "settings.txt");
        var before = Loc.Language;
        try
        {
            Loc.Language = Loc.German;
            Assert.Equal("de;dark;m1", File.ReadAllText(file));

            manager.Settings.Model = "m2";
            Assert.Equal("de;dark;m2", File.ReadAllText(file));

            var plugin = manager.Plugins.Single();
            var refreshed = new List<string?>();
            plugin.PropertyChanged += (_, e) => refreshed.Add(e.PropertyName);
            Loc.Language = Loc.English;
            Assert.Equal("en;dark;m2", File.ReadAllText(file));
            Assert.Equal("Active", plugin.StatusText);
            Assert.Contains(nameof(PluginInfo.StatusText), refreshed);
        }
        finally
        {
            Loc.Language = before;
        }
    }

    [Fact]
    public void A_failing_settings_handler_does_not_stop_the_others()
    {
        using var settings = new HostSettings();
        var failures = new List<Exception>();
        var called = false;
        settings.HandlerFailed = failures.Add;
        settings.Changed += (_, _) => throw new InvalidOperationException("plugin bug");
        settings.Changed += (_, _) => called = true;

        settings.Model = "x";

        Assert.True(called);
        Assert.Single(failures);
    }

    [Fact]
    public async Task A_broken_plugin_is_marked_failed_and_the_others_keep_running()
    {
        using var box = new PluginSandbox();
        box.AddSample("a-good");
        box.AddSample("b-nomanifest", manifestText: "{ not json");
        box.AddSample("c-version", e => { e["id"] = "oldapi"; e["abstractionsVersion"] = "2.0"; });
        box.AddSample("d-missingdll", e => { e["id"] = "nodll"; e["assembly"] = "Nope.dll"; });
        box.AddSample("e-ctor", e => { e["id"] = "ctorfail"; e["entryType"] = "MySmartWorkSpace.Samples.ThrowingConstructorPlugin"; });
        box.AddSample("f-init", e => { e["id"] = "initfail"; e["entryType"] = "MySmartWorkSpace.Samples.ThrowingInitPlugin"; });
        box.AddSample("g-badtool", e => { e["id"] = "badtool"; e["entryType"] = "MySmartWorkSpace.Samples.BadToolPlugin"; });
        box.AddSample("h-notype", e => { e["id"] = "notype"; e["entryType"] = "Does.Not.Exist"; });
        Directory.CreateDirectory(Path.Combine(box.PluginsDirectory, "i-empty"));
        var manager = box.CreateManager();

        await manager.LoadAllAsync();

        Assert.Equal(PluginStatus.Loaded, manager.Plugins.Single(p => p.Id == "sample").Status);
        var failed = manager.Plugins.Where(p => p.Id != "sample").ToList();
        Assert.Equal(8, failed.Count);
        Assert.All(failed, p =>
        {
            Assert.Equal(PluginStatus.Failed, p.Status);
            Assert.False(string.IsNullOrWhiteSpace(p.Error));
        });
        Assert.Contains("2.0", manager.Plugins.Single(p => p.Id == "oldapi").Error);
        Assert.Contains("Nope.dll", manager.Plugins.Single(p => p.Id == "nodll").Error);
        Assert.Contains("Start nicht möglich", manager.Plugins.Single(p => p.Id == "initfail").Error);
        Assert.Contains("ctor kaputt", manager.Plugins.Single(p => p.Id == "ctorfail").Error);
        Assert.Contains("Bad Name", manager.Plugins.Single(p => p.Id == "badtool").Error);
        Assert.Contains("[initfail]", File.ReadAllText(box.LogFile));
    }

    [Fact]
    public async Task A_plugin_that_never_finishes_starting_is_failed_after_the_timeout()
    {
        using var box = new PluginSandbox();
        box.AddSample("hang", e => { e["id"] = "hang"; e["entryType"] = "MySmartWorkSpace.Samples.HangingInitPlugin"; });
        var manager = box.CreateManager(TimeSpan.FromMilliseconds(300));

        await manager.LoadAllAsync();

        var plugin = Assert.Single(manager.Plugins);
        Assert.Equal(PluginStatus.Failed, plugin.Status);
        Assert.Contains("Sekunden", plugin.Error);
    }

    [Fact]
    public async Task A_duplicate_id_marks_the_second_folder_failed()
    {
        using var box = new PluginSandbox();
        box.AddSample("one");
        box.AddSample("two");
        var manager = box.CreateManager();

        await manager.LoadAllAsync();

        Assert.Equal(1, manager.Plugins.Count(p => p.IsLoaded));
        Assert.Equal(1, manager.Plugins.Count(p => p.Status == PluginStatus.Failed));
    }

    [Fact]
    public async Task A_disabled_plugin_is_not_loaded_and_switching_is_remembered_until_restart()
    {
        using var box = new PluginSandbox();
        box.AddSample("sample");
        box.Settings.SetDisabled("sample", true);
        var manager = box.CreateManager();

        await manager.LoadAllAsync();

        var plugin = Assert.Single(manager.Plugins);
        Assert.Equal(PluginStatus.Disabled, plugin.Status);
        Assert.Empty(manager.Loaded);
        Assert.False(File.Exists(Path.Combine(box.DataRoot, "sample", "initialized.txt")));

        manager.SetEnabled(plugin, true);
        Assert.False(box.Settings.IsDisabled("sample"));
        Assert.True(plugin.RestartRequired);
        manager.SetEnabled(plugin, false);
        Assert.False(plugin.RestartRequired);
    }

    [Fact]
    public async Task Shutdown_calls_the_plugin_and_clears_its_badge()
    {
        using var box = new PluginSandbox();
        box.AddSample("sample");
        var manager = box.CreateManager();
        await manager.LoadAllAsync();

        await manager.ShutdownAsync();

        Assert.Null(manager.Plugins.Single().Badge);
    }

    [Fact]
    public async Task Open_view_reaches_the_ui_and_reports_unknown_or_inactive_plugins()
    {
        using var box = new PluginSandbox();
        box.AddSample("sample");
        box.AddSample("bad", e => { e["id"] = "bad"; e["entryType"] = "MySmartWorkSpace.Samples.ThrowingInitPlugin"; });
        var manager = box.CreateManager();
        await manager.LoadAllAsync();
        (PluginInfo, string?)? requested = null;
        manager.ViewRequested += (p, t) => requested = (p, t);

        var ok = manager.RequestOpenView("sample", "A-17");

        Assert.DoesNotContain("Error", ok);
        Assert.Equal("A-17", requested!.Value.Item2);
        Assert.StartsWith("Error", manager.RequestOpenView("nope", null));
        Assert.StartsWith("Error", manager.RequestOpenView("bad", null));
    }
}

public class FilePluginSettingsTests
{
    [Fact]
    public void Remembers_disabled_plugins_across_instances()
    {
        var file = Path.Combine(Path.GetTempPath(), "msws-plugin-tests", Guid.NewGuid().ToString("N"), "plugins.json");
        var settings = new FilePluginSettings(file);
        Assert.False(settings.IsDisabled("x"));

        settings.SetDisabled("x", true);
        settings.SetDisabled("y", true);
        settings.SetDisabled("y", false);

        var again = new FilePluginSettings(file);
        Assert.True(again.IsDisabled("x"));
        Assert.False(again.IsDisabled("y"));
    }

    [Fact]
    public void An_unreadable_file_means_nothing_is_disabled()
    {
        var file = Path.Combine(Path.GetTempPath(), "msws-plugin-tests", Guid.NewGuid().ToString("N"), "plugins.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "garbage");
        Assert.False(new FilePluginSettings(file).IsDisabled("x"));
    }
}
