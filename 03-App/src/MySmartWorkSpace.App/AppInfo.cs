using System.Reflection;

namespace MySmartWorkSpace.App;

internal static class AppInfo
{
    /// <summary>Product version without build metadata, e.g. "1.0.0".</summary>
    public static string Version { get; } =
        (Assembly.GetEntryAssembly() ?? typeof(AppInfo).Assembly)
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";
}
