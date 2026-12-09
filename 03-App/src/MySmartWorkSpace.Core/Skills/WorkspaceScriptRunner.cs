using System.ComponentModel;
using System.Collections;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Persistence;

namespace MySmartWorkSpace.Core.Skills;

internal static class WorkspaceScriptRunner
{
    private const int OutputLimit = 12_000;

    internal static string WindowsPowerShell() => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    internal static string FindPython(string workspace)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var aliasFolder = Path.Combine(local, "Microsoft", "WindowsApps");
        foreach (var part in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var directory = part.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory) || directory.StartsWith(@"\\", StringComparison.Ordinal))
            {
                continue;
            }

            directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            if (directory.Equals(aliasFolder, StringComparison.OrdinalIgnoreCase)
                || directory.Equals(workspace, StringComparison.OrdinalIgnoreCase)
                || directory.StartsWith(workspace + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var exe = Path.Combine(directory, "python.exe");
            if (File.Exists(exe))
            {
                try
                {
                    ChatWorkspaceService.CheckTreePath(exe);
                    return exe;
                }
                catch (IOException)
                {
                    // Do not run Windows app aliases or Python reached through redirected PATH entries.
                }
            }
        }

        throw new FileNotFoundException(Loc.T("Python wurde nicht im Windows-PATH gefunden.", "Python was not found on the Windows PATH."));
    }

    internal static async Task<string> RunAsync(ChatWorkspaceService.Turn turn, string exe, string[] args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var scratch = turn.Resolve(turn.ScratchPath);
        using var folder = turn.HoldDirectory(scratch);
        var stdout = turn.Resolve(Path.Combine(turn.ScratchPath, Guid.NewGuid().ToString("N") + ".out"), allowMissing: true);
        var stderr = turn.Resolve(Path.Combine(turn.ScratchPath, Guid.NewGuid().ToString("N") + ".err"), allowMissing: true);
        var attributes = new SecurityAttributes { Size = Marshal.SizeOf<SecurityAttributes>(), Inherit = 1 };
        using var output = Open(stdout, 0x40000000, 1, ref attributes);
        using var error = Open(stderr, 0x40000000, 1, ref attributes);
        using var input = Open("NUL", 0x80000000, 3, ref attributes);
        using var job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid)
        {
            throw LastError();
        }

        var limits = new JobLimits { Basic = new BasicLimits { Flags = 0x2000 } };
        Require(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<JobLimits>()));
        using var inheritance = new InheritedHandles(input, output, error);
        using var environment = new ScriptEnvironment(scratch);
        var startup = new ExtendedStartupInfo
        {
            Base = new StartupInfo
            {
                Size = Marshal.SizeOf<ExtendedStartupInfo>(), Flags = 0x100,
                Input = input.DangerousGetHandle(), Output = output.DangerousGetHandle(), Error = error.DangerousGetHandle(),
            },
            Attributes = inheritance.List,
        };
        var command = new StringBuilder(string.Join(' ', new[] { exe }.Concat(args).Select(Quote)));
        // Assign the suspended process to the kill-on-close job before any script or child can run.
        Require(CreateProcess(exe, command, IntPtr.Zero, IntPtr.Zero, true, 0x08080404, environment.Block, turn.Root(), ref startup, out var created));
        using var process = new SafeFileHandle(created.Process, ownsHandle: true);
        using var thread = new SafeFileHandle(created.Thread, ownsHandle: true);

        if (!AssignProcessToJobObject(job, process))
        {
            var failure = LastError();
            Require(TerminateProcess(process, 1));
            throw failure;
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (ResumeThread(thread) == uint.MaxValue)
            {
                throw LastError();
            }

            while (ActiveProcesses(job) != 0)
            {
                ct.ThrowIfCancellationRequested();
                if (stopwatch.Elapsed >= TimeSpan.FromMinutes(5))
                {
                    throw new TimeoutException(Loc.T("Skriptlauf nach fünf Minuten beendet.", "Script execution stopped after five minutes."));
                }

                if (new FileInfo(stdout).Length + new FileInfo(stderr).Length > 8 * 1024 * 1024)
                {
                    throw new IOException(Loc.T("Skript wegen zu großer Ausgabe beendet.", "Script stopped because its output exceeded the limit."));
                }

                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            try
            {
                if (ActiveProcesses(job) != 0)
                {
                    Require(TerminateJobObject(job, 1));
                    var termination = Stopwatch.StartNew();
                    while (ActiveProcesses(job) != 0 && termination.Elapsed < TimeSpan.FromSeconds(5))
                    {
                        await Task.Delay(50).ConfigureAwait(false);
                    }

                    if (ActiveProcesses(job) != 0)
                    {
                        throw new IOException(Loc.T("Skriptprozessbaum läuft noch.", "The script process tree is still running."));
                    }
                }

                if (WaitForSingleObject(process, 5000) != 0)
                {
                    throw new IOException(Loc.T("Skriptprozess ist noch nicht beendet.", "The script process has not exited."));
                }
            }
            catch (Exception ex) when (ex is Win32Exception or IOException)
            {
                turn.KeepScratch();
                throw;
            }
        }

        Require(GetExitCodeProcess(process, out var exitCode));
        output.Dispose();
        error.Dispose();
        var result = $"Exit code: {exitCode}\nstdout:\n{ReadOutput(stdout)}\nstderr:\n{ReadOutput(stderr)}";
        return exitCode == 0 ? result : throw new IOException(result);
    }

    private static string ReadOutput(string path)
    {
        using var reader = File.OpenText(path);
        var chars = new char[OutputLimit + 1];
        var count = reader.ReadBlock(chars, 0, chars.Length);
        return new string(chars, 0, Math.Min(count, OutputLimit)) + (count > OutputLimit ? "\n[truncated]" : "");
    }

    internal static string Quote(string argument)
    {
        if (argument.Contains('\0'))
        {
            throw new ArgumentException("Script arguments cannot contain null characters.");
        }

        var result = new StringBuilder("\"");
        var escapes = 0;
        foreach (var ch in argument)
        {
            if (ch == '\\')
            {
                escapes++;
                continue;
            }

            result.Append('\\', ch == '"' ? 2 * escapes + 1 : escapes).Append(ch);
            escapes = 0;
        }

        return result.Append('\\', escapes * 2).Append('"').ToString();
    }

    private static uint ActiveProcesses(SafeFileHandle job)
    {
        Require(QueryInformationJobObject(job, 1, out var statistics, Marshal.SizeOf<JobAccounting>(), IntPtr.Zero));
        return statistics.ActiveProcesses;
    }

    private static SafeFileHandle Open(string path, uint access, uint mode, ref SecurityAttributes attributes)
    {
        var result = CreateFile(path, access, 7, ref attributes, mode, 0x80, IntPtr.Zero);
        if (result.IsInvalid)
        {
            var error = LastError();
            result.Dispose();
            throw error;
        }

        return result;
    }

    private static Win32Exception LastError() => new(Marshal.GetLastWin32Error());
    private static void Require(bool result) { if (!result) throw LastError(); }

    private sealed class ScriptEnvironment(string scratch) : IDisposable
    {
        public IntPtr Block { get; } = Marshal.StringToHGlobalUni(string.Join('\0', Environment.GetEnvironmentVariables()
            .Cast<DictionaryEntry>().Select(entry => (Key: (string)entry.Key, Value: (string?)entry.Value))
            .Where(entry => !entry.Key.Equals("TEMP", StringComparison.OrdinalIgnoreCase) && !entry.Key.Equals("TMP", StringComparison.OrdinalIgnoreCase))
            .Append((Key: "TEMP", Value: scratch)).Append((Key: "TMP", Value: scratch)).OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .Select(entry => $"{entry.Key}={entry.Value}")) + "\0\0");

        public void Dispose() => Marshal.FreeHGlobal(Block);
    }

    private sealed class InheritedHandles : IDisposable
    {
        private readonly IntPtr _handles;
        public IntPtr List { get; }

        internal InheritedHandles(params SafeFileHandle[] handles)
        {
            nuint size = 0;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            List = Marshal.AllocHGlobal(checked((int)size));
            _handles = Marshal.AllocHGlobal(IntPtr.Size * handles.Length);
            var initialized = false;
            try
            {
                Require(InitializeProcThreadAttributeList(List, 1, 0, ref size));
                initialized = true;
                Marshal.Copy(handles.Select(handle => handle.DangerousGetHandle()).ToArray(), 0, _handles, handles.Length);
                Require(UpdateProcThreadAttribute(List, 0, 0x20002, _handles, (nuint)(IntPtr.Size * handles.Length), IntPtr.Zero, IntPtr.Zero));
            }
            catch
            {
                if (initialized) DeleteProcThreadAttributeList(List);
                Marshal.FreeHGlobal(_handles);
                Marshal.FreeHGlobal(List);
                throw;
            }
        }

        public void Dispose()
        {
            DeleteProcThreadAttributeList(List);
            Marshal.FreeHGlobal(_handles);
            Marshal.FreeHGlobal(List);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Size; public IntPtr Descriptor; public int Inherit; }
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        public short Show, ReservedSize;
        public IntPtr ReservedData, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedStartupInfo { public StartupInfo Base; public IntPtr Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public IntPtr Process, Thread; public int ProcessId, ThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinWorkingSet, MaxWorkingSet;
        public uint ActiveLimit;
        public nuint Affinity;
        public uint Priority, Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct JobAccounting
    {
        public long UserTime, KernelTime, PeriodUserTime, PeriodKernelTime;
        public uint Faults, TotalProcesses, ActiveProcesses, TerminatedProcesses;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, ref SecurityAttributes security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref JobLimits info, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, out JobAccounting info, int size, IntPtr returned);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string exe, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity, bool inherit, uint flags,
        IntPtr environment, string directory, ref ExtendedStartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, nuint attribute, IntPtr value, nuint size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeFileHandle process, uint code);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeFileHandle process, out uint code);
}
