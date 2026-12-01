using System.Reflection;
using System.Runtime.Loader;

namespace MySmartWorkSpace.PluginHost;

/// <summary>
/// Loads one plugin with its own dependencies, isolated from the host and other plugins. Only the plugin contract
/// (<c>MySmartWorkSpace.Plugin.Abstractions</c>) and the .NET/WPF framework come from the host, so types can be exchanged
/// while each plugin may use its own versions of other packages (e.g. a different Copilot SDK).
/// </summary>
internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private static readonly string[] FrameworkPrefixes =
        ["System.", "Microsoft.Win32.", "Microsoft.CSharp", "Microsoft.VisualBasic", "Presentation", "WindowsBase", "UIAutomation", "ReachFramework", "netstandard", "mscorlib", "WindowsFormsIntegration", "Microsoft.Web.WebView2"];

    private readonly AssemblyDependencyResolver _resolver;

    public PluginLoadContext(string pluginAssemblyPath, string name)
        : base("plugin:" + name, isCollectible: false)
    {
        _resolver = new AssemblyDependencyResolver(pluginAssemblyPath);
    }

    internal static string SharedAssemblyName { get; } = typeof(Plugins.IPlugin).Assembly.GetName().Name!;

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var name = assemblyName.Name;
        if (name is null || name == SharedAssemblyName || name.StartsWith("Microsoft.Web.WebView2", StringComparison.Ordinal))
        {
            return null; // resolved by the default context, so the types are the host's
        }

        if (FrameworkPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
        {
            // Framework assemblies come from the host, unless a plugin dependency needs a newer version than the host has
            // (e.g. System.Collections.Immutable 11 required by a package on a net10 host): then the plugin's own copy is used.
            try
            {
                return Default.LoadFromAssemblyName(assemblyName);
            }
            catch (Exception ex) when (ex is FileNotFoundException or FileLoadException)
            {
                var own = _resolver.ResolveAssemblyToPath(assemblyName);
                return own is null ? null : LoadFromAssemblyPath(own);
            }
        }

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path is null ? null : LoadFromAssemblyPath(path);
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? nint.Zero : LoadUnmanagedDllFromPath(path);
    }
}
