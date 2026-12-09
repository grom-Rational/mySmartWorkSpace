using System.Text;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Skills;

public sealed record WorkspaceToolContext(
    Func<ChatWorkspaceService.Turn> GetTurn,
    Func<string, CancellationToken, Task<string>> ProposeFolder,
    Func<string, Stream, CancellationToken, Task>? ShowFile = null,
    Func<IReadOnlyList<WorkspacePathLink>, CancellationToken, Task>? ShowPaths = null);

public sealed class WorkspaceSkill(WorkspaceToolContext context, IActionApproval? approval) : ISkill
{
    public string Name => "workspace";
    public string Description => "Read, create, edit and delete files or request script execution in the chat workspace.";
    public string Instructions => "Call workspace_info to discover the active directory and this turn's temporary directory. "
        + "Use relative paths with the workspace tools. Save disposable scripts and intermediate files under the temporary directory. "
        + "Put deliverables outside it. Use workspace_list to find files; set showInChat to true whenever the user asks to see paths or directory contents. "
        + "Use workspace_show to display requested results or newly generated images directly in chat. "
        + "The tool adds a chat attachment itself; do not output a Markdown local-file link instead. A confirmed folder switch takes effect on the next user turn.";

    public IReadOnlyList<AgentTool> Tools =>
    [
        new("workspace_info", "Get the active workspace and relative temporary directory.", Info),
        new("workspace_list", "List a relative directory; use an empty path for the workspace root. Set showInChat to true to display Explorer links in the chat.",
            new Func<string, bool, CancellationToken, Task<string>>(List)),
        new("workspace_show", "Show a workspace file in the chat by relative path. Images (PNG, JPG, GIF, WebP) preview inline; PDF, TXT, CSV and MD appear as openable file cards. Maximum 10 MB per file.", ShowAsync),
        new("workspace_read", "Read a UTF-8 text file by relative path.", ReadAsync),
        new("workspace_write", "Write UTF-8 text to a relative path, creating parent directories if needed.", WriteAsync),
        new("workspace_delete", "Delete one file by relative path; does not delete directories.", DeleteAsync),
        new("workspace_python", "With user approval, run a .py script in the workspace. Arguments are a list of strings.", PythonAsync),
        new("workspace_powershell", "With user approval, run a .ps1 script in the workspace. Arguments are a list of strings.", PowerShellAsync),
        new("workspace_switch", "Propose a user-requested existing workspace folder by absolute path. Applies on the next turn after approval.", context.ProposeFolder),
    ];

    private Task<string> Info()
    {
        var turn = context.GetTurn();
        return Task.FromResult($"Workspace: {turn.Path}\nTemporary directory (relative): {turn.ScratchPath}");
    }

    private async Task<string> List(string path, bool showInChat = false, CancellationToken ct = default)
    {
        var turn = context.GetTurn();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, turn.Cancellation);
        ct = cancellation.Token;
        using var lease = await turn.EnterToolAsync(ct);
        var directory = path.Length == 0 ? turn.Root() : turn.Resolve(path);
        using var folder = turn.HoldDirectory(directory);
        var entries = Directory.EnumerateFileSystemEntries(directory)
            .Select(entry => (FullPath: entry, RelativePath: Path.GetRelativePath(turn.Path, entry)))
            .Where(entry => turn.CanList(entry.RelativePath))
            .Take(201).ToArray();
        if (showInChat)
        {
            var show = context.ShowPaths ?? throw new InvalidOperationException(Loc.T("Pfadliste ist nicht verfügbar.", "Path list is unavailable."));
            var paths = new List<WorkspacePathLink> { new(directory, directory) };
            paths.AddRange(entries.Take(200).Select(entry => new WorkspacePathLink(entry.RelativePath,
                Directory.Exists(entry.FullPath) ? entry.FullPath : directory)));
            await show(paths, ct);
        }

        return string.Join('\n', entries.Take(200).Select(entry => entry.RelativePath)) + (entries.Length > 200 ? "\n[truncated]" : "");
    }

    private async Task<string> ReadAsync(string path, CancellationToken ct)
    {
        var turn = context.GetTurn();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, turn.Cancellation);
        ct = cancellation.Token;
        using var lease = await turn.EnterToolAsync(ct);
        var target = turn.Resolve(path);
        using var folder = turn.HoldDirectory(Path.GetDirectoryName(target)!);
        await using var stream = File.OpenRead(turn.Resolve(path));
        ChatWorkspaceService.FolderIdentity.CheckRegularFile(stream.SafeFileHandle, stream.Name);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        var text = new char[64 * 1024 + 1];
        var count = await reader.ReadBlockAsync(text.AsMemory(), ct);
        return new string(text, 0, Math.Min(count, text.Length - 1)) + (count == text.Length ? "\n[truncated]" : "");
    }

    private async Task<string> ShowAsync(string path, CancellationToken ct)
    {
        var show = context.ShowFile ?? throw new InvalidOperationException(Loc.T("Dateivorschau ist nicht verfügbar.", "File preview is unavailable."));
        var turn = context.GetTurn();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, turn.Cancellation);
        ct = cancellation.Token;
        using var lease = await turn.EnterToolAsync(ct);
        var target = turn.Resolve(path);
        using var folder = turn.HoldDirectory(Path.GetDirectoryName(target)!);
        await using var source = File.OpenRead(turn.Resolve(path));
        ChatWorkspaceService.FolderIdentity.CheckRegularFile(source.SafeFileHandle, source.Name);
        if (AttachmentPolicy.Check(target, source.Length, 0) is { } error)
        {
            throw new IOException(error);
        }

        var name = Path.GetFileName(target);
        await show(name, source, ct);
        return Loc.T($"Im Chat angezeigt: {name}", $"Displayed in chat: {name}");
    }

    private async Task<string> WriteAsync(string path, string content, CancellationToken ct)
    {
        var turn = context.GetTurn();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, turn.Cancellation);
        ct = cancellation.Token;
        using var lease = await turn.EnterToolAsync(ct);
        var target = turn.Resolve(path, allowMissing: true);
        var existing = turn.FileExists(path);
        if (existing && turn.Workspace.ManagedId is null && !turn.IsScratch(path)
            && !await ApproveAsync(Loc.T($"die vorhandene Datei „{target}“ ändern", $"modify the existing file “{target}”"), ct))
        {
            return Loc.T("Dateiänderung abgelehnt.", "File change declined.");
        }

        ct.ThrowIfCancellationRequested();
        using var folder = turn.HoldDirectory(Path.GetDirectoryName(target)!, create: true);
        turn.Resolve(path, allowMissing: true);
        await using var stream = new FileStream(target, existing ? FileMode.Open : FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true);
        ChatWorkspaceService.FolderIdentity.CheckRegularFile(stream.SafeFileHandle, target);
        stream.SetLength(0);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false, true));
        await writer.WriteAsync(content.AsMemory(), ct);
        return Loc.T($"Datei geschrieben: {target}", $"File written: {target}");
    }

    private async Task<string> DeleteAsync(string path, CancellationToken ct)
    {
        var turn = context.GetTurn();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, turn.Cancellation);
        ct = cancellation.Token;
        using var lease = await turn.EnterToolAsync(ct);
        var target = turn.Resolve(path);
        if (!turn.FileExists(path))
        {
            throw new FileNotFoundException(target);
        }
        if (!turn.IsScratch(path) && !await ApproveAsync(Loc.T($"die Datei „{target}“ dauerhaft löschen", $"permanently delete the file “{target}”"), ct))
        {
            return Loc.T("Dateilöschung abgelehnt.", "File deletion declined.");
        }

        ct.ThrowIfCancellationRequested();
        using var folder = turn.HoldDirectory(Path.GetDirectoryName(target)!);
        File.Delete(turn.Resolve(path));
        return Loc.T($"Datei gelöscht: {target}", $"File deleted: {target}");
    }

    private Task<string> PythonAsync(string path, string[] arguments, CancellationToken ct) =>
        RunAsync(path, arguments, python: true, ct);

    private Task<string> PowerShellAsync(string path, string[] arguments, CancellationToken ct) =>
        RunAsync(path, arguments, python: false, ct);

    private async Task<string> RunAsync(string path, string[] arguments, bool python, CancellationToken ct)
    {
        var turn = context.GetTurn();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, turn.Cancellation);
        ct = cancellation.Token;
        using var lease = await turn.EnterToolAsync(ct);
        var script = turn.Resolve(path);
        if (!Path.GetExtension(script).Equals(python ? ".py" : ".ps1", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(Loc.T("Unerwartete Skriptdateiendung.", "Unexpected script extension."));
        }

        var runtime = python ? WorkspaceScriptRunner.FindPython(turn.Path) : WorkspaceScriptRunner.WindowsPowerShell();
        var runtimeArguments = python
            ? new[] { "-E", "-s", "-B", "-X", "utf8", script }.Concat(arguments).ToArray()
            : new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", script }.Concat(arguments).ToArray();
        using var folder = turn.HoldDirectory(Path.GetDirectoryName(script)!);
        using var scriptHandle = new FileStream(turn.Resolve(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        ChatWorkspaceService.FolderIdentity.CheckRegularFile(scriptHandle.SafeFileHandle, script);
        var rendered = System.Text.Json.JsonSerializer.Serialize(arguments);
        if (!await ApproveAsync(Loc.T(
            $"das Skript „{script}“ ausführen.\nArbeitsordner: {turn.Path}\nInterpreter: {runtime}\nArgumente: {rendered}\nDas Skript läuft mit deinen Windows-Rechten und kann auch außerhalb des Arbeitsordners zugreifen.",
            $"run the script “{script}”.\nWorking directory: {turn.Path}\nInterpreter: {runtime}\nArguments: {rendered}\nThe script runs with your Windows permissions and can access locations outside the workspace."), ct))
        {
            return Loc.T("Skriptausführung abgelehnt.", "Script execution declined.");
        }

        turn.Resolve(path);
        return await WorkspaceScriptRunner.RunAsync(turn, runtime, runtimeArguments, ct);
    }

    private Task<bool> ApproveAsync(string action, CancellationToken ct) =>
        approval?.ApproveAsync(new ActionApprovalRequest(action, null), ct) ?? Task.FromResult(false);
}
