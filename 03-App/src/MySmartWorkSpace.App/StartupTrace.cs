using System.Diagnostics;
using System.IO;

namespace MySmartWorkSpace.App;

/// <summary>
/// Time marks of the start, relative to the start of the process. Only active with MYSMARTWORKSPACE_STARTUP_TRACE=1
/// (otherwise <see cref="Mark"/> costs one boolean check); the last run is written to startup.log in the data folder.
/// </summary>
internal static class StartupTrace
{
    private static readonly bool Enabled = Environment.GetEnvironmentVariable("MYSMARTWORKSPACE_STARTUP_TRACE") == "1";
    private static readonly object Gate = new();
    private static DateTime? _processStartUtc;
    private static string? _file;

    public static void Mark(string name)
    {
        if (!Enabled)
        {
            return;
        }

        var now = DateTime.UtcNow;
        try
        {
            lock (Gate)
            {
                if (_file is null)
                {
                    _processStartUtc = Process.GetCurrentProcess().StartTime.ToUniversalTime();
                    var root = Environment.GetEnvironmentVariable("MYSMARTWORKSPACE_DATA_DIR");
                    root = string.IsNullOrWhiteSpace(root)
                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mySmartWorkSpace")
                        : root;
                    Directory.CreateDirectory(root);
                    _file = Path.Combine(root, "startup.log");
                    File.WriteAllText(_file, string.Empty);
                }

                File.AppendAllText(_file, $"{(now - _processStartUtc!.Value).TotalMilliseconds,8:N0} ms  {name}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Tracing must never disturb the start.
        }
    }
}
