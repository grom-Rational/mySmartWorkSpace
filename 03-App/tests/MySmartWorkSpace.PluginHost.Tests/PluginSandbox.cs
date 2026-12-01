using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Skills;
using MySmartWorkSpace.Plugins;
using System.Windows.Threading;

namespace MySmartWorkSpace.PluginHost.Tests;

/// <summary>A plugins folder in a temp dir, filled with copies of the built sample plugin.</summary>
internal sealed class PluginSandbox : IDisposable
{
    private static readonly string SampleSource = Path.Combine(AppContext.BaseDirectory, "TestPlugins", "sample");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "msws-plugin-tests", Guid.NewGuid().ToString("N"));

    public PluginSandbox()
    {
        Directory.CreateDirectory(PluginsDirectory);
    }

    public string PluginsDirectory => Path.Combine(_root, "plugins");

    public string DataRoot => Path.Combine(_root, "data");

    public string LogFile => Path.Combine(_root, "plugins.log");

    public FakeSettings Settings { get; } = new();

    /// <summary>Copies the sample plugin into a new folder and rewrites its manifest (sample defaults when no override).</summary>
    public string AddSample(string folder, Action<Dictionary<string, object?>>? edit = null, string? manifestText = null)
    {
        var target = Path.Combine(PluginsDirectory, folder);
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(SampleSource, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(SampleSource, file);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(target, relative))!);
            File.Copy(file, Path.Combine(target, relative), overwrite: true);
        }

        var manifestFile = Path.Combine(target, PluginManifest.FileName);
        if (manifestText is not null)
        {
            File.WriteAllText(manifestFile, manifestText);
        }
        else
        {
            var manifest = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object?>>(File.ReadAllText(manifestFile))!;
            edit?.Invoke(manifest);
            File.WriteAllText(manifestFile, System.Text.Json.JsonSerializer.Serialize(manifest));
        }

        return target;
    }

    public PluginManager CreateManager(TimeSpan? timeout = null) => new(
        PluginsDirectory,
        id => Path.Combine(DataRoot, id),
        Settings,
        new PluginLog(LogFile),
        Dispatcher.CurrentDispatcher)
    {
        InitializeTimeout = timeout ?? PluginManager.DefaultInitializeTimeout,
    };

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // best effort (loaded plugin DLLs stay locked until the process ends)
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal sealed class FakeSettings : IPluginSettings
{
    private readonly HashSet<string> _disabled = [];

    public bool IsDisabled(string pluginId) => _disabled.Contains(pluginId);

    public void SetDisabled(string pluginId, bool disabled)
    {
        if (disabled)
        {
            _disabled.Add(pluginId);
        }
        else
        {
            _disabled.Remove(pluginId);
        }
    }
}

internal sealed class FakeApproval(bool allow) : IActionApproval
{
    public List<ActionApprovalRequest> Requests { get; } = [];

    public Task<bool> ApproveAsync(ActionApprovalRequest request, CancellationToken ct = default)
    {
        Requests.Add(request);
        return Task.FromResult(allow);
    }
}

internal sealed class FakeDisplay : IUserDisplay
{
    public List<(string Source, string Text)> Shown { get; } = [];

    public Task ShowAsync(string source, string text, CancellationToken ct = default)
    {
        Shown.Add((source, text));
        return Task.CompletedTask;
    }
}

internal static class PluginTestExtensions
{
    public static async Task<string> CallAsync(this AgentTool tool, params object?[] args)
    {
        // Same path as the agent runtime: the interceptor surrounds the handler call.
        var interceptor = tool.Interceptor ?? throw new InvalidOperationException("no interceptor");
        return await interceptor.InvokeAsync(() => (Task<string>)tool.Handler.DynamicInvoke(args)!, CancellationToken.None);
    }

    public static ISkill SkillFor(this PluginManager manager, string id, IActionApproval? approval = null, IUserDisplay? display = null) =>
        new PluginSkill(manager.Plugins.Single(p => p.Id == id), new SkillContext(null!, null!, null, approval, display), manager.Log);
}
