using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace MySmartWorkSpace.Tools.HiddenDesktopHost;

/// <summary>
/// Stands in for <c>dotnet.exe</c> as the test host launcher (runsettings <c>DotNetHostPath</c>) and runs the real
/// <c>dotnet.exe</c> with the same arguments on a private, invisible Windows desktop. Windows of the tests (WebView2,
/// the app under test) then never appear on the user's desktop and cannot take the focus. Exit code and streams are
/// passed through; the whole process tree is killed if this process dies.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        var dotnet = FindDotnet();
        var commandLine = BuildCommandLine(dotnet, args);

        // Visible mode (debugging) and CI: no desktop, just run dotnet.
        var visible = Environment.GetEnvironmentVariable("MSWS_E2E_VISIBLE") == "1"
            || string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true", StringComparison.OrdinalIgnoreCase);

        IntPtr desktop = IntPtr.Zero;
        string? desktopName = null;
        if (!visible)
        {
            desktopName = "msws-e2e-" + Environment.ProcessId;
            desktop = NativeMethods.CreateDesktop(desktopName, null, IntPtr.Zero, 0, NativeMethods.GenericAll, IntPtr.Zero);
            if (desktop == IntPtr.Zero)
            {
                Console.Error.WriteLine($"HiddenDesktopHost: no private desktop ({new Win32Exception(Marshal.GetLastPInvokeError()).Message}); tests run on the normal desktop.");
                desktopName = null;
            }
        }

        try
        {
            return Run(commandLine, desktopName);
        }
        finally
        {
            if (desktop != IntPtr.Zero)
            {
                NativeMethods.CloseDesktop(desktop);
            }
        }
    }

    private static int Run(string commandLine, string? desktopName)
    {
        using var job = new JobObject();

        var startup = new NativeMethods.STARTUPINFO { lpDesktop = desktopName is null ? null : "WinSta0\\" + desktopName };
        startup.cb = Marshal.SizeOf(startup);
        var stdIn = NativeMethods.GetStdHandle(NativeMethods.StdInput);
        var stdOut = NativeMethods.GetStdHandle(NativeMethods.StdOutput);
        var stdErr = NativeMethods.GetStdHandle(NativeMethods.StdError);
        if (IsUsable(stdIn) && IsUsable(stdOut) && IsUsable(stdErr))
        {
            startup.dwFlags = NativeMethods.StartfUseStdHandles;
            startup.hStdInput = stdIn;
            startup.hStdOutput = stdOut;
            startup.hStdError = stdErr;
        }

        if (!NativeMethods.CreateProcess(null, commandLine, IntPtr.Zero, IntPtr.Zero, true, NativeMethods.CreateSuspended, IntPtr.Zero, null, ref startup, out var process))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "HiddenDesktopHost: could not start dotnet.exe");
        }

        try
        {
            // Assign before the first instruction runs, so no child escapes the job.
            job.Assign(process.hProcess);
            NativeMethods.ResumeThread(process.hThread);
            NativeMethods.WaitForSingleObject(process.hProcess, NativeMethods.Infinite);
            NativeMethods.GetExitCodeProcess(process.hProcess, out var exitCode);
            return unchecked((int)exitCode);
        }
        finally
        {
            NativeMethods.CloseHandle(process.hThread);
            NativeMethods.CloseHandle(process.hProcess);
        }
    }

    private static bool IsUsable(IntPtr handle) => handle != IntPtr.Zero && handle != new IntPtr(-1);

    private static string FindDotnet()
    {
        var self = Environment.ProcessPath;
        var candidates = new List<string?> { Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            candidates.Add(Path.Combine(dir.Trim(), "dotnet.exe"));
        }

        candidates.Add(Path.Combine(Environment.GetEnvironmentVariable("ProgramFiles") ?? @"C:\Program Files", "dotnet", "dotnet.exe"));

        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate)
                && !string.Equals(Path.GetFullPath(candidate), self, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("HiddenDesktopHost: dotnet.exe not found.");
    }

    private static string BuildCommandLine(string executable, IEnumerable<string> args)
    {
        var line = new StringBuilder();
        AppendQuoted(line, executable);
        foreach (var arg in args)
        {
            line.Append(' ');
            AppendQuoted(line, arg);
        }

        return line.ToString();
    }

    /// <summary>Quotes one argument for CreateProcess (backslashes before a quote are doubled).</summary>
    private static void AppendQuoted(StringBuilder line, string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
        {
            line.Append(arg);
            return;
        }

        line.Append('"');
        var backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                line.Append('\\', backslashes * 2 + 1).Append('"');
            }
            else
            {
                line.Append('\\', backslashes).Append(c);
            }

            backslashes = 0;
        }

        line.Append('\\', backslashes * 2).Append('"');
    }
}
