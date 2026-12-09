using System.Diagnostics;
using System.Windows;

namespace MySmartWorkSpace.App;

internal static class AppRestart
{
    /// <summary>Tells the new instance that the old one is still ending (see <see cref="SingleInstance"/>).</summary>
    public const string Argument = "--restart";

    /// <summary>Starts a new instance a moment after this one has ended, so both do not compete for the browser profile and the plugin DLLs.</summary>
    public static void Now()
    {
        var exe = Environment.ProcessPath;
        if (exe is null)
        {
            return;
        }

        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 >nul & start \"\" \"{exe}\" {Argument}") { CreateNoWindow = true, UseShellExecute = false });
        Application.Current.Shutdown();
    }
}
