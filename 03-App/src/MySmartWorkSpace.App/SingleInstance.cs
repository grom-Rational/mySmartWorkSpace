using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MySmartWorkSpace.App;

/// <summary>
/// One running app per data folder. A second start (e.g. another click in the start menu while the first one is still loading) does not start
/// a second app: it asks the running one to come to the front and ends at once. The mutex lives as long as the process.
/// </summary>
internal static class SingleInstance
{
    private static readonly TimeSpan RestartWait = TimeSpan.FromSeconds(30);
    private static Mutex? _mutex;
    private static EventWaitHandle? _activate;

    /// <summary>The tools that start without a main window (and the test mode) are not limited to one instance.</summary>
    public static bool AppliesTo(string[] args)
    {
        foreach (var arg in args)
        {
            if (arg.StartsWith("--veloapp", StringComparison.OrdinalIgnoreCase)
                || arg is "--smoke-test" or "--render-png" or "--render-icon" or "--sparky-gallery")
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The name depends on the data folder, so tests and other data folders (MYSMARTWORKSPACE_DATA_DIR) run side by side.</summary>
    internal static string NameFor(string? dataDirectory)
    {
        var key = string.IsNullOrWhiteSpace(dataDirectory) ? "default" : Path.GetFullPath(dataDirectory).TrimEnd('\\').ToLowerInvariant();
        return @"Local\mySmartWorkSpace-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
    }

    /// <summary>
    /// True if this process is the only instance. Otherwise the running instance is asked to show itself and false is returned.
    /// After a restart requested by the app itself (<paramref name="waitForPrevious"/>) the old instance is still shutting down, so its end is awaited.
    /// </summary>
    public static bool TryAcquire(bool waitForPrevious)
    {
        var name = NameFor(Environment.GetEnvironmentVariable("MYSMARTWORKSPACE_DATA_DIR"));
        _activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-activate");
        _mutex = new Mutex(true, name, out var isFirst);
        if (isFirst)
        {
            return true;
        }

        if (waitForPrevious)
        {
            try
            {
                return _mutex.WaitOne(RestartWait);
            }
            catch (AbandonedMutexException)
            {
                // The previous instance ended without releasing it (crash): the mutex is ours now.
                return true;
            }
        }

        // The user just started this process, so Windows lets it hand the foreground over.
        AllowSetForegroundWindow(-1);
        _activate.Set();
        return false;
    }

    /// <summary>Calls <paramref name="onActivate"/> (on a background thread) whenever another start asked this instance to show itself.</summary>
    public static void Listen(Action onActivate)
    {
        var handle = _activate;
        if (handle is null || _mutex is null)
        {
            return;
        }

        new Thread(() =>
        {
            while (handle.WaitOne())
            {
                onActivate();
            }
        })
        { IsBackground = true, Name = "SingleInstance" }.Start();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
