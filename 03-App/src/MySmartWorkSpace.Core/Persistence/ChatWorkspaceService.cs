using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.Core.Persistence;

public enum WorkspaceDeleteChoice { Keep, Delete, Cancel }

public sealed class ChatWorkspaceService(DataLayout layout, FileChatRepository chats)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HashSet<FolderIdentity> _running = [];
    private string JournalDirectory => Path.Combine(layout.Root, "workspace-cleanup");
    internal const string ScratchPrefix = ".sparky-tmp-";

    public string GetPath(ChatThread thread) => GetPath(Assignment(thread));

    public static string GetExplorerDirectory(WorkspacePathLink link)
    {
        var path = Normalize(link.Directory);
        CheckTreePath(path);
        if ((File.GetAttributes(path) & FileAttributes.Directory) == 0)
        {
            throw UnsafePath(path);
        }

        return path;
    }

    public ChatWorkspace Assignment(ChatThread thread) => thread.Workspace ?? new(LegacyProjectId: thread.ProjectId);

    public string GetPath(ChatWorkspace workspace) => workspace switch
    {
        { ManagedId: { } id, LinkedPath: null, LegacyProjectId: null } when Guid.TryParseExact(id, "D", out _) => layout.Workspace(id),
        { ManagedId: null, LinkedPath: { } path, LegacyProjectId: null } => path,
        { ManagedId: null, LinkedPath: null, LegacyProjectId: { } id } => layout.Project(id),
        _ => throw new IOException(Loc.T("Ungültige Arbeitsordner-Zuordnung.", "Invalid workspace assignment.")),
    };

    public ChatWorkspace Link(string path)
    {
        var normalized = Normalize(path);
        ValidateLocation(normalized);
        return new(LinkedPath: normalized);
    }

    public async Task<ChatThread> ChangeAsync(ChatThread thread, ChatWorkspace workspace, string? ownWorkspaceId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            OpenFolder(workspace);
            return await chats.SetWorkspaceAsync(thread, workspace, ownWorkspaceId, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Turn> BeginAsync(ChatThread thread, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var workspace = Assignment(thread);
            var path = OpenFolder(workspace);
            var identity = FolderIdentity.Read(path);
            if (!_running.Add(identity))
            {
                throw new IOException(Loc.T("In diesem Arbeitsordner läuft bereits ein Auftrag.", "A turn is already running in this workspace."));
            }

            try
            {
                await RetryCleanupAsync(path, identity, ct).ConfigureAwait(false);
                var name = ScratchPrefix + Guid.NewGuid().ToString("N");
                CheckTreePath(Path.Combine(path, name), allowMissing: true);
                Directory.CreateDirectory(Path.Combine(path, name));
                return new Turn(this, workspace, path, name, identity, ct);
            }
            catch
            {
                _running.Remove(identity);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> DeleteChatAsync(ChatThread thread, Func<IReadOnlyList<string>, WorkspaceDeleteChoice> choose, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var ids = ManagedIds(thread).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (ids.Length == 0)
            {
                await chats.DeleteThreadAsync(thread.ProjectId, thread.Id, ct);
                return true;
            }

            var references = await chats.ReadWorkspaceReferencesAsync(ct);
            var candidates = new List<(string Path, FolderIdentity Identity, bool Empty)>();
            foreach (var id in ids)
            {
                var path = GetPath(new ChatWorkspace(ManagedId: id));
                if (!CheckTreePath(path, allowMissing: true))
                {
                    continue;
                }

                var identity = FolderIdentity.Read(path);
                if (_running.Contains(identity) || references.Any(other => other.Id != thread.Id && References(other, id, path)))
                {
                    continue;
                }

                candidates.Add((path, identity, !Directory.EnumerateFileSystemEntries(path).Any()));
            }

            var withContents = candidates.Where(candidate => !candidate.Empty).Select(candidate => candidate.Path).ToArray();
            var choice = withContents.Length == 0 ? WorkspaceDeleteChoice.Keep : choose(withContents);
            if (choice == WorkspaceDeleteChoice.Cancel)
            {
                return false;
            }

            foreach (var candidate in candidates.Where(candidate => candidate.Empty || choice == WorkspaceDeleteChoice.Delete))
            {
                VerifyFolder(candidate.Path, candidate.Identity);
                if (!candidate.Empty)
                {
                    CheckDeletionTree(candidate.Path);
                }

                Directory.Delete(candidate.Path, recursive: !candidate.Empty);
            }

            await chats.DeleteThreadAsync(thread.ProjectId, thread.Id, ct);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static IEnumerable<string> ManagedIds(ChatThread thread)
    {
        if (thread.Workspace?.ManagedId is { } active)
        {
            yield return active;
        }

        if (thread.OwnWorkspaceId is { } own)
        {
            yield return own;
        }
    }

    private bool References(ChatThread thread, string id, string path)
    {
        if (ManagedIds(thread).Contains(id, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        var linked = GetPath(thread);
        return IsWithin(linked, path) || (thread.Workspace?.LinkedPath is not null
            && CheckTreePath(linked, allowMissing: true)
            && FolderIdentity.Read(linked) == FolderIdentity.Read(path));
    }

    private string OpenFolder(ChatWorkspace workspace)
    {
        var path = Normalize(GetPath(workspace));
        if (workspace.ManagedId is not null)
        {
            CheckTreePath(path, allowMissing: true);
            Directory.CreateDirectory(path);
        }
        else if (workspace.LegacyProjectId is null)
        {
            ValidateLocation(path);
        }

        CheckTreePath(path);
        return path;
    }

    private void ValidateLocation(string path)
    {
        CheckTreePath(path);
        if (path.Equals(Path.TrimEndingDirectorySeparator(Path.GetPathRoot(path)!), StringComparison.OrdinalIgnoreCase))
        {
            throw UnsafePath(path);
        }

        var physical = FolderIdentity.CanonicalPath(path);
        var appRoot = Directory.Exists(layout.Root) ? FolderIdentity.CanonicalPath(layout.Root) : layout.Root;
        var workspaces = Directory.Exists(layout.WorkspacesDirectory) ? FolderIdentity.CanonicalPath(layout.WorkspacesDirectory) : layout.WorkspacesDirectory;
        foreach (var candidate in new[] { path, physical })
        {
            if (new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                        Environment.SpecialFolder.CommonApplicationData }
                .Select(folder => Environment.GetFolderPath(folder))
                .Any(root => root.Length > 0 && (IsWithin(candidate, root) || IsWithin(root, candidate)))
                || IsWithin(appRoot, candidate)
                || (IsWithin(candidate, appRoot) && !string.Equals(Path.GetDirectoryName(candidate), workspaces, StringComparison.OrdinalIgnoreCase)))
            {
                throw UnsafePath(path);
            }
        }

        if (Directory.Exists(layout.Root))
        {
            var rootIdentity = FolderIdentity.Read(layout.Root);
            for (string? ancestor = path; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
            {
                if (FolderIdentity.Read(ancestor) == rootIdentity
                    && !string.Equals(Path.GetDirectoryName(physical), workspaces, StringComparison.OrdinalIgnoreCase))
                {
                    throw UnsafePath(path);
                }
            }
        }
    }

    private static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw UnsafePath(path);
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var tail = full[Path.GetPathRoot(full)!.Length..];
        if (tail.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(UnsafeSegment))
        {
            throw UnsafePath(path);
        }

        return full;
    }

    private static bool UnsafeSegment(string segment) => segment.Length > 0
        && (segment.EndsWith('.') || segment.EndsWith(' ') || segment.Contains('~') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || System.Text.RegularExpressions.Regex.IsMatch(segment.Split('.')[0], @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]|CONIN\$|CONOUT\$)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant));

    private static IOException UnsafePath(string path) =>
        new(Loc.T($"Nicht zulässiger Arbeitsordnerpfad: {path}", $"Unsafe workspace path: {path}"));

    private static bool IsWithin(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    internal static bool CheckTreePath(string path, bool allowMissing = false)
    {
        var root = Path.GetPathRoot(path)!;
        var current = root;
        foreach (var segment in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (IOException ex) when (allowMissing && ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw UnsafePath(current);
            }
        }

        return true;
    }

    private static void CheckDeletionTree(string path)
    {
        foreach (var item in Directory.EnumerateFileSystemEntries(path))
        {
            var attributes = File.GetAttributes(item);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw UnsafePath(item);
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                CheckDeletionTree(item);
            }
        }
    }

    private static void VerifyFolder(string path, FolderIdentity identity)
    {
        CheckTreePath(path);
        if (FolderIdentity.Read(path) != identity)
        {
            throw UnsafePath(path);
        }
    }

    private async Task RetryCleanupAsync(string path, FolderIdentity identity, CancellationToken ct)
    {
        if (!Directory.Exists(JournalDirectory))
        {
            return;
        }

        foreach (var entry in Directory.EnumerateFiles(JournalDirectory, "*.json"))
        {
            var pending = await FileIo.ReadJsonAsync<PendingCleanup>(entry, ct).ConfigureAwait(false);
            if (pending is not null && pending.Folder == identity && ValidScratch(pending.Name))
            {
                RemoveScratch(path, identity, pending.Name, pending.Scratch);
                File.Delete(entry);
            }
        }
    }

    private static bool ValidScratch(string name) => name.StartsWith(ScratchPrefix, StringComparison.Ordinal)
        && Guid.TryParseExact(name[ScratchPrefix.Length..], "N", out _);

    private static void RemoveScratch(string path, FolderIdentity identity, string name, FolderIdentity scratch)
    {
        VerifyFolder(path, identity);
        var target = Path.Combine(path, name);
        if (CheckTreePath(target, allowMissing: true))
        {
            VerifyFolder(target, scratch);
            CheckDeletionTree(target);
            Directory.Delete(target, recursive: true);
        }
    }

    public sealed class Turn : IAsyncDisposable
    {
        private readonly ChatWorkspaceService _owner;
        private readonly FolderIdentity _identity;
        private readonly FolderIdentity _scratchIdentity;
        private readonly string _scratchName;
        private readonly SemaphoreSlim _tools = new(1, 1);
        private int _disposed;
        private bool _unsafeToClean;

        internal Turn(ChatWorkspaceService owner, ChatWorkspace workspace, string path, string scratchName, FolderIdentity identity, CancellationToken cancellation)
        {
            _owner = owner;
            _identity = identity;
            _scratchName = scratchName;
            _scratchIdentity = FolderIdentity.Read(System.IO.Path.Combine(path, scratchName));
            Path = path;
            Workspace = workspace;
            Cancellation = cancellation;
        }

        public string Path { get; }
        public string ScratchPath => _scratchName;
        public ChatWorkspace Workspace { get; }
        public CancellationToken Cancellation { get; }

        public string Root()
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            VerifyFolder(Path, _identity);
            return Path;
        }

        public async Task<IDisposable> EnterToolAsync(CancellationToken ct)
        {
            await _tools.WaitAsync(ct).ConfigureAwait(false);
            if (_disposed != 0)
            {
                _tools.Release();
                throw new ObjectDisposedException(nameof(Turn));
            }

            return new ToolLease(_tools);
        }

        private sealed class ToolLease(SemaphoreSlim gate) : IDisposable
        {
            public void Dispose() => gate.Release();
        }

        public bool CanList(string relative)
        {
            try
            {
                Resolve(relative);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }

        public bool FileExists(string relative)
        {
            var path = Resolve(relative, allowMissing: true);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                {
                    throw UnsafePath(path);
                }

                return true;
            }
            catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }
        }

        public bool IsScratch(string relative) =>
            relative.StartsWith(_scratchName + "\\", StringComparison.OrdinalIgnoreCase)
            || relative.StartsWith(_scratchName + "/", StringComparison.OrdinalIgnoreCase);

        public IDisposable HoldDirectory(string path, bool create = false)
        {
            var handles = new List<SafeFileHandle>();
            var root = System.IO.Path.GetPathRoot(path)!;
            var current = root;
            try
            {
                foreach (var part in path[root.Length..].Split(System.IO.Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                {
                    current = System.IO.Path.Combine(current, part);
                    if (create && IsWithin(current, Path) && !Directory.Exists(current))
                    {
                        Directory.CreateDirectory(current);
                    }

                    handles.Add(FolderIdentity.HoldDirectory(current));
                }

                VerifyFolder(Path, _identity);
                if (IsWithin(path, System.IO.Path.Combine(Path, _scratchName)))
                {
                    VerifyFolder(System.IO.Path.Combine(Path, _scratchName), _scratchIdentity);
                }

                return new DirectoryLease(handles);
            }
            catch
            {
                foreach (var handle in handles) handle.Dispose();
                throw;
            }
        }

        private sealed class DirectoryLease(List<SafeFileHandle> handles) : IDisposable
        {
            public void Dispose()
            {
                foreach (var handle in handles) handle.Dispose();
            }
        }

        public string Resolve(string relative, bool allowMissing = false)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            VerifyFolder(Path, _identity);
            var segments = relative.Split(['\\', '/']);
            if (relative.Length == 0 || System.IO.Path.IsPathRooted(relative)
                || segments.Any(segment => segment.Length == 0 || UnsafeSegment(segment)))
            {
                throw UnsafePath(relative);
            }

            if ((Workspace.LegacyProjectId is not null && new[] { "chats", "memory", "browser-profile", "skills", "project.json", "instructions.md" }
                .Contains(segments[0], StringComparer.OrdinalIgnoreCase))
                || (segments[0].StartsWith(ScratchPrefix, StringComparison.OrdinalIgnoreCase)
                    && !segments[0].Equals(_scratchName, StringComparison.OrdinalIgnoreCase)))
            {
                throw UnsafePath(relative);
            }

            var path = System.IO.Path.Combine(Path, System.IO.Path.Combine(segments));
            if (CheckTreePath(path, allowMissing) && (File.GetAttributes(path) & FileAttributes.Directory) == 0)
            {
                using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                FolderIdentity.CheckRegularFile(file, path);
            }
            if (segments[0].Equals(_scratchName, StringComparison.OrdinalIgnoreCase))
            {
                VerifyFolder(System.IO.Path.Combine(Path, _scratchName), _scratchIdentity);
            }
            return path;
        }

        public void KeepScratch() => _unsafeToClean = true;

        public async ValueTask DisposeAsync()
        {
            await _tools.WaitAsync().ConfigureAwait(false);
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                _tools.Release();
                return;
            }

            _tools.Release();
            await _owner._gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var journal = System.IO.Path.Combine(_owner.JournalDirectory, _scratchName + ".json");
                if (_unsafeToClean)
                {
                    throw new IOException(Loc.T($"Prozessende nicht bestätigt; temporäre Dateien bleiben in {Path}\\{_scratchName}.",
                        $"Process exit not verified; temporary files remain in {Path}\\{_scratchName}."));
                }

                try
                {
                    RemoveScratch(Path, _identity, _scratchName, _scratchIdentity);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    await FileIo.WriteJsonAtomicAsync(journal, new PendingCleanup(_identity, _scratchName, _scratchIdentity), CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
            }
            finally
            {
                _owner._running.Remove(_identity);
                _owner._gate.Release();
            }
        }
    }

    private sealed record PendingCleanup(FolderIdentity Folder, string Name, FolderIdentity Scratch);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct FolderIdentity(ulong Volume, ulong Low, ulong High)
    {
        public static FolderIdentity Read(string path)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException("Windows directory identity is required.");
            }

            using var handle = CreateFile(path, 0, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 18, out var identity, (uint)Marshal.SizeOf<FolderIdentity>()))
            {
                throw new IOException(path, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }

            return identity;
        }

        public static string CanonicalPath(string path)
        {
            using var handle = CreateFile(path, 0, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            var buffer = new System.Text.StringBuilder(32768);
            var length = handle.IsInvalid ? 0 : GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0 || length >= buffer.Capacity)
            {
                throw new IOException(path, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }

            var full = buffer.ToString();
            return full.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + full[8..] : full[4..];
        }

        public static void CheckRegularFile(SafeFileHandle handle, string path)
        {
            if (!GetFileInformationByHandle(handle, out var info))
            {
                throw new IOException(path, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }

            if (info.Links != 1 || (info.Attributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                throw UnsafePath(path);
            }
        }

        public static SafeFileHandle HoldDirectory(string path)
        {
            var handle = CreateFile(path, 0x80, 1, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info))
            {
                var error = new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                handle.Dispose();
                throw new IOException(path, error);
            }

            if ((info.Attributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint)) != (uint)FileAttributes.Directory)
            {
                handle.Dispose();
                throw UnsafePath(path);
            }

            return handle;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInfo
        {
            public uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh,
                Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out FolderIdentity info, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, System.Text.StringBuilder path, uint size, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfo info);
    }
}
