using System.Diagnostics;
using System.Windows;

namespace MySmartWorkSpace.App;

internal static class AppRestart
{
    /// <summary>Starts a new instance a moment after this one has ended, so both do not compete for the browser profile and the plugin DLLs.</summary>
    public static void Now()
    {
        var exe = Environment.ProcessPath;
        if (exe is null)
        {
            return;
        }

        Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 >nul & start \"\" \"{exe}\"") { CreateNoWindow = true, UseShellExecute = false });
        Application.Current.Shutdown();
    }
}
