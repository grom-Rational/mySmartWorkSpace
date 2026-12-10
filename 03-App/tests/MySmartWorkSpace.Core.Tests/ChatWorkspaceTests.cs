using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Skills;

namespace MySmartWorkSpace.Core.Tests;

public sealed class ChatWorkspaceTests : IDisposable
{
    private readonly TempDir _temp = new();

    [Fact]
    public async Task SharesManagedFolderAcrossRestartAndArchive_AndOnlyLastChatMayDeleteIt()
    {
        var (layout, chats, service) = Setup();
        var first = await chats.CreateThreadAsync("project", "First");
        var second = await chats.CreateThreadAsync("project", "Second");
        Assert.NotEqual(service.GetPath(first), service.GetPath(second));
        second = await service.ChangeAsync(second, service.Assignment(first), second.OwnWorkspaceId, default);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using (var turn = await service.BeginAsync(first, timeout.Token))
        {
            await File.WriteAllTextAsync(turn.Resolve("report.txt", allowMissing: true), "keep", timeout.Token);
            await Assert.ThrowsAsync<IOException>(() => service.BeginAsync(second, timeout.Token));
        }

        second = await chats.MoveThreadAsync("project", second.Id, "archive", timeout.Token);
        var restarted = new FileChatRepository(layout);
        service = new ChatWorkspaceService(layout, restarted);
        second = Assert.Single(await restarted.ListThreadsAsync("archive", timeout.Token));
        var report = Path.Combine(service.GetPath(first), "report.txt");
        Assert.Equal(service.GetPath(first), service.GetPath(second));
        Assert.True(await service.DeleteChatAsync(first, paths =>
        {
            Assert.Empty(paths);
            return Task.FromResult(WorkspaceDeleteChoice.Keep);
        }, timeout.Token));
        Assert.True(File.Exists(report));
        Assert.False(await service.DeleteChatAsync(second, paths =>
        {
            Assert.Equal(service.GetPath(second), Assert.Single(paths));
            return Task.FromResult(WorkspaceDeleteChoice.Cancel);
        }, timeout.Token));
        Assert.True(await service.DeleteChatAsync(second, _ => Task.FromResult(WorkspaceDeleteChoice.Delete), timeout.Token));
        Assert.False(File.Exists(report));
    }

    [Fact]
    public async Task LegacyProjectRemainsAttachedAcrossArchiveAndInternalFilesStayHidden()
    {
        var (layout, chats, service) = Setup();
        var thread = await chats.CreateThreadAsync("project", "Legacy");
        var metadata = Path.Combine(layout.Chat("project", thread.Id), "thread.json");
        await FileIo.WriteJsonAtomicAsync(metadata, thread with { Workspace = null, OwnWorkspaceId = null }, default);
        thread = await chats.MoveThreadAsync("project", thread.Id, "archive");
        Assert.Equal(layout.Project("project"), service.GetPath(thread));
        await using var turn = await service.BeginAsync(thread, default);
        Assert.Throws<IOException>(() => turn.Resolve(@"chats\internal.json", allowMissing: true));
        Assert.Throws<IOException>(() => turn.Resolve(@"..\outside.txt", allowMissing: true));
        Assert.Throws<IOException>(() => service.Link(layout.Chats("archive")));
    }

    [Fact]
    public async Task RetryRemovesOnlyTheOriginalScratchFolder_AndLinkedFolderRemains()
    {
        var (_, chats, service) = Setup();
        var linked = Directory.CreateDirectory(Path.Combine(_temp.Path, "linked")).FullName;
        var thread = await chats.CreateThreadAsync("project", "Linked");
        thread = await service.ChangeAsync(thread, service.Link(linked), thread.OwnWorkspaceId, default);
        var turn = await service.BeginAsync(thread, default);
        var scratch = Path.Combine(turn.Path, turn.ScratchPath);
        var keep = turn.Resolve("keep.txt", allowMissing: true);
        await File.WriteAllTextAsync(keep, "keep");
        using (File.Create(Path.Combine(scratch, "locked.txt")))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => turn.DisposeAsync().AsTask());
        }
        Assert.True(Directory.Exists(scratch));
        await using (await service.BeginAsync(thread, default))
        {
            Assert.False(Directory.Exists(scratch));
            Assert.True(File.Exists(keep));
        }
        Assert.True(await service.DeleteChatAsync(thread, paths =>
        {
            Assert.Empty(paths);
            return Task.FromResult(WorkspaceDeleteChoice.Keep);
        }));
        Assert.True(File.Exists(keep));
    }

    [Fact]
    public async Task ToolsApproveEditsAndRejectNonPythonScripts()
    {
        var (_, chats, service) = Setup();
        var linked = Directory.CreateDirectory(Path.Combine(_temp.Path, "linked")).FullName;
        var thread = await chats.CreateThreadAsync("project", "Tools");
        thread = await service.ChangeAsync(thread, service.Link(linked), thread.OwnWorkspaceId, default);
        await using var turn = await service.BeginAsync(thread, default);
        var approval = new Approval();
        var skill = new WorkspaceSkill(new(() => turn, (_, _) => throw new InvalidOperationException()), approval);
        var write = (Func<string, string, CancellationToken, Task<string>>)skill.Tools.Single(tool => tool.Name == "workspace_write").Handler;
        Assert.DoesNotContain(skill.Tools, tool => tool.Name == "workspace_powershell");
        var run = (Func<string, string[], CancellationToken, Task<string>>)skill.Tools.Single(tool => tool.Name == "workspace_python").Handler;
        await write("keep.txt", "unchanged", default);
        await write("keep.txt", "declined", default);
        Assert.Equal("unchanged", await File.ReadAllTextAsync(Path.Combine(linked, "keep.txt")));
        await write("test.ps1", "Write-Output test", default);
        await Assert.ThrowsAsync<IOException>(() => run("test.ps1", [], default));
        Assert.Single(approval.Requests);
    }

    [PythonFact]
    public async Task PythonRequiresApprovalAndRunsInTheTurnFolder()
    {
        var (_, chats, service) = Setup();
        var thread = await chats.CreateThreadAsync("project", "Python");
        await using var turn = await service.BeginAsync(thread, default);
        var approval = new Approval();
        var skill = new WorkspaceSkill(new(() => turn, (_, _) => throw new InvalidOperationException()), approval);
        var run = (Func<string, string[], CancellationToken, Task<string>>)skill.Tools.Single(tool => tool.Name == "workspace_python").Handler;
        var script = Path.Combine(turn.ScratchPath, "test.py");
        var output = Path.Combine(turn.Path, "ran.txt");
        await File.WriteAllTextAsync(turn.Resolve(script, allowMissing: true),
            "import os, sys\nfrom pathlib import Path\nPath('ran.txt').write_text(sys.argv[1])\nprint(os.getcwd())");
        await run(script, ["two words"], default);
        Assert.False(File.Exists(output));
        approval.Allow = true;
        var result = await run(script, ["two words"], default);
        Assert.Contains("Exit code: 0", result);
        Assert.Contains(turn.Path, result, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("two words", await File.ReadAllTextAsync(output));
        Assert.Equal(2, approval.Requests.Count);
        Assert.Contains("two words", approval.Requests.Last().Action);
    }

    [PythonFact]
    public async Task StopWaitsForChildProcessBeforeScratchCleanup()
    {
        var (_, chats, service) = Setup();
        var thread = await chats.CreateThreadAsync("project", "Stop");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var readinessTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await using var turn = await service.BeginAsync(thread, stop.Token);
        var scratch = Path.Combine(turn.Path, turn.ScratchPath);
        var marker = Path.Combine(scratch, "child.pid");
        var python = WorkspaceScriptRunner.FindPython(turn.Path);
        var run = WorkspaceScriptRunner.RunAsync(turn, python,
            ["-E", "-s", "-c", "import os, subprocess, sys, time\nfrom pathlib import Path\n"
                + "child = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(300)'])\n"
                + "(Path(os.environ['TEMP']) / 'child.pid').write_text(str(child.pid))\ntime.sleep(300)"], stop.Token);
        try
        {
            while (!File.Exists(marker) || new FileInfo(marker).Length == 0)
            {
                if (run.IsCompleted)
                {
                    throw new InvalidOperationException(await run);
                }

                await Task.Delay(50, readinessTimeout.Token);
            }

            var id = int.Parse(await File.ReadAllTextAsync(marker, readinessTimeout.Token));
            using var child = System.Diagnostics.Process.GetProcessById(id);
            Assert.False(child.HasExited);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            Assert.True(child.HasExited);
        }
        finally
        {
            await stop.CancelAsync();
            if (!run.IsCompleted) await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10)));
        }

        await turn.DisposeAsync();
        Assert.False(Directory.Exists(scratch));
    }

    private (DataLayout Layout, FileChatRepository Chats, ChatWorkspaceService Service) Setup()
    {
        var layout = new DataLayout(Path.Combine(_temp.Path, "app"));
        var chats = new FileChatRepository(layout);
        return (layout, chats, new ChatWorkspaceService(layout, chats));
    }

    public void Dispose() => _temp.Dispose();

    private sealed class PythonFactAttribute : FactAttribute
    {
        public PythonFactAttribute()
        {
            try
            {
                WorkspaceScriptRunner.FindPython(Path.GetTempPath());
            }
            catch (FileNotFoundException)
            {
                Skip = "Python is not available on PATH.";
            }
        }
    }

    private sealed class Approval : IActionApproval
    {
        public bool Allow { get; set; }
        public List<ActionApprovalRequest> Requests { get; } = [];
        public Task<bool> ApproveAsync(ActionApprovalRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(Allow);
        }
    }
}
