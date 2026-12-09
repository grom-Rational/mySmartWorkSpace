using System.IO.Compression;
using System.Security.Cryptography;
using System.Windows.Threading;

namespace MySmartWorkSpace.PluginHost.Tests;

/// <summary>A fake plugin share and plugins folder in a temp dir.</summary>
internal sealed class StoreSandbox : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "msws-store-tests", Guid.NewGuid().ToString("N"));

    public StoreSandbox()
    {
        Directory.CreateDirectory(Plugins);
        Directory.CreateDirectory(Share);
    }

    public string Plugins => Path.Combine(_root, "plugins");

    public string Share => Path.Combine(_root, "share");

    public PluginLog Log => new(Path.Combine(_root, "plugins.log"));

    public PluginStore Store => new(Plugins, Share, Log);

    public PluginManager Manager() => new(
        Plugins, id => Path.Combine(_root, "data", id), new FakeSettings(), Log, Dispatcher.CurrentDispatcher, catalogSource: Share);

    /// <summary>Publishes a ZIP the way publish-plugin.ps1 does (folder-less, plus checksum file). Returns the ZIP path.</summary>
    public string Publish(string id, string version, string? manifestVersion = null, string abstractions = "1.0", bool checksum = true, string? manifestId = null, bool dev = false, bool wrapInFolder = false)
    {
        var directory = Path.Combine(Share, id);
        Directory.CreateDirectory(directory);
        var zip = Path.Combine(directory, $"{id}-{version}.zip");
        var manifest = $$"""{ "id": "{{manifestId ?? id}}", "name": "{{id}}", "version": "{{manifestVersion ?? version}}", "assembly": "{{id}}.dll", "abstractionsVersion": "{{abstractions}}"{{(dev ? ", \"dev\": true" : "")}} }""";
        var prefix = wrapInFolder ? id + "/" : string.Empty;
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            Write(archive, prefix + "plugin.json", manifest);
            Write(archive, prefix + id + ".dll", "dll " + version);
            Write(archive, prefix + "sub/data.txt", "x");
        }

        if (checksum)
        {
            File.WriteAllText(zip + ".sha256", Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip))).ToLowerInvariant() + "  " + Path.GetFileName(zip));
        }

        return zip;
    }

    /// <summary>A plugin folder as it exists after an installation.</summary>
    public string Install(string id, string version)
    {
        var folder = Path.Combine(Plugins, id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "plugin.json"), $$"""{ "id": "{{id}}", "name": "{{id}}", "version": "{{version}}", "assembly": "{{id}}.dll", "abstractionsVersion": "1.0" }""");
        File.WriteAllText(Path.Combine(folder, id + ".dll"), "dll " + version);
        return folder;
    }

    private static void Write(ZipArchive archive, string name, string text)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(text);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

public class PluginStoreTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Offers_only_the_highest_version_of_each_plugin()
    {
        using var sb = new StoreSandbox();
        sb.Publish("demo", "1.0.0");
        sb.Publish("demo", "1.10.0");
        sb.Publish("demo", "1.2.0");
        sb.Publish("other", "2.0.0");

        var entries = await sb.Store.ScanAsync(Timeout);

        Assert.NotNull(entries);
        Assert.Equal(["demo", "other"], entries.Select(e => e.Id));
        Assert.Equal("1.10.0", entries.Single(e => e.Id == "demo").VersionText);
    }

    [Fact]
    public async Task Skips_zips_without_checksum_or_with_a_manifest_that_does_not_match_the_name()
    {
        using var sb = new StoreSandbox();
        sb.Publish("nosum", "1.0.0", checksum: false);
        sb.Publish("wrongver", "1.0.0", manifestVersion: "1.1.0");
        sb.Publish("wrongid", "1.0.0", manifestId: "someone-else");
        sb.Publish("good", "1.0.0");

        var entries = await sb.Store.ScanAsync(Timeout);

        Assert.Equal(["good"], entries!.Select(e => e.Id));
    }

    [Fact]
    public async Task Falls_back_to_the_next_lower_version_when_the_highest_is_not_offerable()
    {
        using var sb = new StoreSandbox();
        sb.Publish("demo", "1.0.0");
        sb.Publish("demo", "1.1.0", checksum: false);

        var entries = await sb.Store.ScanAsync(Timeout);

        Assert.Equal("1.0.0", entries!.Single().VersionText);
    }

    [Fact]
    public async Task Reports_an_unreachable_share_as_null_without_throwing()
    {
        using var sb = new StoreSandbox();
        var store = new PluginStore(sb.Plugins, Path.Combine(sb.Share, "missing"), sb.Log);
        Assert.Null(await store.ScanAsync(Timeout));
        Assert.Null(await new PluginStore(sb.Plugins, null, sb.Log).ScanAsync(Timeout));
    }

    [Fact]
    public async Task Marks_plugins_for_a_newer_interface_as_incompatible()
    {
        using var sb = new StoreSandbox();
        sb.Publish("future", "1.0.0", abstractions: "9.0");

        var entry = (await sb.Store.ScanAsync(Timeout))!.Single();

        Assert.False(entry.Compatible);
        Assert.False(entry.CanInstall);
    }

    [Fact]
    public async Task Install_is_prepared_and_applied_at_the_next_start()
    {
        using var sb = new StoreSandbox();
        sb.Publish("demo", "1.0.0", wrapInFolder: true);
        var entry = (await sb.Store.ScanAsync(Timeout))!.Single();

        await sb.Store.StageInstallAsync(entry, "demo");

        Assert.False(Directory.Exists(Path.Combine(sb.Plugins, "demo")));
        sb.Store.ApplyPendingChanges();
        Assert.Equal("dll 1.0.0", File.ReadAllText(Path.Combine(sb.Plugins, "demo", "demo.dll")));
        Assert.True(File.Exists(Path.Combine(sb.Plugins, "demo", "sub", "data.txt")));
        Assert.True(File.Exists(Path.Combine(sb.Plugins, "demo", "plugin.json")));
        Assert.False(Directory.Exists(Path.Combine(sb.Plugins, ".install")));
    }

    [Fact]
    public async Task Update_replaces_the_installed_folder_completely()
    {
        using var sb = new StoreSandbox();
        var folder = sb.Install("demo", "1.0.0");
        File.WriteAllText(Path.Combine(folder, "old-only.txt"), "x");
        sb.Publish("demo", "1.1.0");
        var entry = (await sb.Store.ScanAsync(Timeout))!.Single();

        await sb.Store.StageInstallAsync(entry, "demo");
        sb.Store.ApplyPendingChanges();

        Assert.Equal("dll 1.1.0", File.ReadAllText(Path.Combine(folder, "demo.dll")));
        Assert.False(File.Exists(Path.Combine(folder, "old-only.txt")));
        Assert.False(Directory.Exists(Path.Combine(sb.Plugins, ".trash")));
    }

    [Fact]
    public async Task A_wrong_checksum_is_rejected_and_nothing_is_staged()
    {
        using var sb = new StoreSandbox();
        var zip = sb.Publish("demo", "1.0.0");
        File.WriteAllText(zip + ".sha256", new string('0', 64));
        var entry = (await sb.Store.ScanAsync(Timeout))!.Single();

        await Assert.ThrowsAsync<PluginLoadException>(() => sb.Store.StageInstallAsync(entry, "demo"));

        sb.Store.ApplyPendingChanges();
        Assert.False(Directory.Exists(Path.Combine(sb.Plugins, "demo")));
    }

    [Fact]
    public async Task Remove_deletes_the_folder_at_the_next_start_and_can_be_cancelled()
    {
        using var sb = new StoreSandbox();
        sb.Install("gone", "1.0.0");
        sb.Install("kept", "1.0.0");
        sb.Store.StageRemove("gone");
        sb.Store.StageRemove("kept");
        sb.Store.CancelPending("kept");

        Assert.True(Directory.Exists(Path.Combine(sb.Plugins, "gone")));
        sb.Store.ApplyPendingChanges();

        Assert.False(Directory.Exists(Path.Combine(sb.Plugins, "gone")));
        Assert.True(Directory.Exists(Path.Combine(sb.Plugins, "kept")));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_locked_plugin_folder_keeps_the_old_version_and_the_change_is_retried_next_start()
    {
        using var sb = new StoreSandbox();
        var folder = sb.Install("demo", "1.0.0");
        sb.Publish("demo", "1.1.0");
        var entry = (await sb.Store.ScanAsync(Timeout))!.Single();
        await sb.Store.StageInstallAsync(entry, "demo");

        using (new FileStream(Path.Combine(folder, "demo.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            sb.Store.ApplyPendingChanges();
            Assert.Contains("1.0.0", File.ReadAllText(Path.Combine(folder, "plugin.json")));
            Assert.True(Directory.Exists(Path.Combine(sb.Plugins, ".install", "demo")));
        }

        sb.Store.ApplyPendingChanges();
        Assert.Equal("dll 1.1.0", File.ReadAllText(Path.Combine(folder, "demo.dll")));
    }

    [Fact]
    public async Task Staging_reports_rising_progress_up_to_one()
    {
        using var sb = new StoreSandbox();
        sb.Publish("demo", "1.0.0");
        var entry = (await sb.Store.ScanAsync(Timeout))!.Single();
        var values = new List<double>();

        await sb.Store.StageInstallAsync(entry, "demo", new SyncProgress(values.Add));

        Assert.NotEmpty(values);
        Assert.All(values, v => Assert.InRange(v, 0.0, 1.0));
        Assert.Equal(values.Order(), values);
        Assert.Equal(1.0, values[^1]);
    }

    private sealed class SyncProgress(Action<double> onReport) : IProgress<double>
    {
        public void Report(double value) => onReport(value);
    }

    [Fact]
    public async Task A_folder_that_became_a_dev_build_after_staging_is_not_replaced()
    {
        using var sb = new StoreSandbox();
        var folder = sb.Install("demo", "1.0.0");
        sb.Publish("demo", "1.1.0");
        var entry = (await sb.Store.ScanAsync(Timeout))!.Single();
        await sb.Store.StageInstallAsync(entry, "demo");
        File.WriteAllText(Path.Combine(folder, "plugin.json"), """{ "id": "demo", "name": "demo", "version": "9.9.9", "assembly": "demo.dll", "abstractionsVersion": "1.0", "dev": true }""");

        sb.Store.ApplyPendingChanges();

        Assert.Contains("9.9.9", File.ReadAllText(Path.Combine(folder, "plugin.json")));
        Assert.Equal("dll 1.0.0", File.ReadAllText(Path.Combine(folder, "demo.dll")));
        Assert.False(Directory.Exists(Path.Combine(sb.Plugins, ".install")));
    }

    [Fact]
    public async Task Leftover_part_folders_are_cleaned_up_and_applying_twice_is_harmless()
    {
        using var sb = new StoreSandbox();
        var part = Path.Combine(sb.Plugins, ".install", "broken.part");
        Directory.CreateDirectory(part);
        File.WriteAllText(Path.Combine(part, "x"), "x");

        sb.Store.ApplyPendingChanges();
        sb.Store.ApplyPendingChanges();

        Assert.False(Directory.Exists(part));
        await Task.CompletedTask;
    }
}

public class PluginCatalogTests
{
    [Fact]
    public async Task Lists_uninstalled_plugins_as_available_and_installed_ones_with_a_newer_version_as_update()
    {
        using var sb = new StoreSandbox();
        sb.Install("same", "1.0.0");
        sb.Install("old", "1.0.0");
        sb.Install("mine", "1.0.0");
        sb.Publish("same", "1.0");
        sb.Publish("old", "1.2.0");
        sb.Publish("mine", "2.0.0", dev: true);
        sb.Publish("new", "1.0.0");
        sb.Publish("broken", "3.0.0", abstractions: "9.0");
        var manager = sb.Manager();
        await manager.LoadAllAsync();
        // the sample plugins here carry no real DLL: they fail to load, which does not matter for the catalog
        await manager.RefreshCatalogAsync();

        Assert.Equal(CatalogStatus.Ready, manager.CatalogStatus);
        Assert.Equal(["broken", "new"], manager.Available.Select(e => e.Id).Order());
        Assert.False(manager.Available.Single(e => e.Id == "broken").CanInstall);
        Assert.Null(manager.Plugins.Single(p => p.Id == "same").AvailableUpdate);
        Assert.Equal("1.2.0", manager.Plugins.Single(p => p.Id == "old").AvailableUpdate!.VersionText);
        Assert.True(manager.Plugins.Single(p => p.Id == "old").CanUpdate);
        Assert.True(manager.HasNews);
    }

    [Fact]
    public async Task A_dev_plugin_is_never_offered_an_update()
    {
        using var sb = new StoreSandbox();
        var folder = sb.Install("mine", "1.0.0");
        File.WriteAllText(Path.Combine(folder, "plugin.json"), """{ "id": "mine", "name": "mine", "version": "1.0.0", "assembly": "mine.dll", "abstractionsVersion": "1.0", "dev": true }""");
        sb.Publish("mine", "2.0.0");
        var manager = sb.Manager();
        await manager.LoadAllAsync();
        await manager.RefreshCatalogAsync();

        var plugin = manager.Plugins.Single();
        Assert.True(plugin.IsDev);
        Assert.False(plugin.CanUpdate);
        Assert.True(plugin.HasNotice);
        Assert.Contains("2.0.0", plugin.NoticeText);
        await Assert.ThrowsAsync<PluginLoadException>(() => manager.UpdateAsync(plugin));
    }

    [Fact]
    public async Task An_unreachable_share_leaves_installed_plugins_alone()
    {
        using var sb = new StoreSandbox();
        sb.Install("demo", "1.0.0");
        var manager = new PluginManager(sb.Plugins, id => Path.Combine(sb.Plugins, "..", "data", id), new FakeSettings(), sb.Log, Dispatcher.CurrentDispatcher,
            catalogSource: Path.Combine(sb.Share, "missing"));
        await manager.LoadAllAsync();

        await manager.RefreshCatalogAsync();

        Assert.Equal(CatalogStatus.Unreachable, manager.CatalogStatus);
        Assert.Empty(manager.Available);
        Assert.False(manager.HasNews);
        Assert.Single(manager.Plugins);
    }

    [Fact]
    public async Task Install_update_and_remove_report_a_pending_restart()
    {
        using var sb = new StoreSandbox();
        sb.Install("old", "1.0.0");
        sb.Install("bye", "1.0.0");
        sb.Publish("old", "1.1.0");
        sb.Publish("new", "1.0.0");
        var manager = sb.Manager();
        await manager.LoadAllAsync();
        await manager.RefreshCatalogAsync();
        Assert.False(manager.RestartPending);

        await manager.InstallAsync(manager.Available.Single(e => e.Id == "new"));
        await manager.UpdateAsync(manager.Plugins.Single(p => p.Id == "old"));
        manager.Remove(manager.Plugins.Single(p => p.Id == "bye"));

        Assert.True(manager.RestartPending);
        Assert.True(manager.Available.Single().Pending);
        Assert.True(manager.Plugins.Single(p => p.Id == "old").UpdatePending);
        Assert.True(manager.Plugins.Single(p => p.Id == "bye").RemovalPending);

        manager.Store.ApplyPendingChanges();
        Assert.True(Directory.Exists(Path.Combine(sb.Plugins, "new")));
        Assert.False(Directory.Exists(Path.Combine(sb.Plugins, "bye")));
        Assert.Contains("1.1.0", File.ReadAllText(Path.Combine(sb.Plugins, "old", "plugin.json")));
    }

    [Fact]
    public async Task Pending_changes_are_applied_by_LoadAllAsync_before_plugins_are_discovered()
    {
        using var sb = new StoreSandbox();
        sb.Publish("fresh", "1.0.0");
        var first = sb.Manager();
        await first.LoadAllAsync();
        await first.RefreshCatalogAsync();
        await first.InstallAsync(first.Available.Single());

        var second = sb.Manager();
        await second.LoadAllAsync();

        Assert.Equal("fresh", second.Plugins.Single().Id);
        Assert.DoesNotContain(second.Plugins, p => p.FolderName.StartsWith('.'));
    }
}
