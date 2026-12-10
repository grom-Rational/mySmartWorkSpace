using System.IO;
using System.Runtime.CompilerServices;
using MySmartWorkSpace.App.Browser;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.App.Tests;

public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "msws-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

internal sealed class FakeDialogs : MySmartWorkSpace.App.ViewModels.IDialogService
{
    public MySmartWorkSpace.App.ViewModels.WorkspaceSelection? SelectedWorkspace { get; set; }

    public MySmartWorkSpace.App.ViewModels.WorkspaceSelection? PickWorkspace(IReadOnlyList<MySmartWorkSpace.App.ViewModels.WorkspaceOption> options)
        => SelectedWorkspace;

    public bool Answer { get; set; } = true;

    public List<string> Asked { get; } = [];

    public List<IReadOnlyList<string>> OfferedWorkspacePaths { get; } = [];

    public MySmartWorkSpace.Core.Persistence.WorkspaceDeleteChoice WorkspaceDeletion { get; set; }

    public MySmartWorkSpace.Core.Persistence.WorkspaceDeleteChoice ConfirmChatDeletion(string title, string message, IReadOnlyList<string> paths)
    {
        OfferedWorkspacePaths.Add(paths);
        return WorkspaceDeletion;
    }

    public bool ConfirmDelete(string title, string message)
    {
        Asked.Add(message);
        return Answer;
    }

    public bool ConfirmCredentials { get; set; }

    public List<string> ConfirmedTitles { get; } = [];

    public bool Confirm(string title, string message, string confirmText)
    {
        ConfirmedTitles.Add(title);
        return ConfirmCredentials;
    }
}

internal sealed class FakeBrowserSurface : IBrowserSurface
{
    public List<string> Profiles { get; } = [];

    public event EventHandler<string>? UrlChanged;

    public Task SwitchProfileAsync(string profileDirectory, CancellationToken ct = default)
    {
        Profiles.Add(profileDirectory);
        UrlChanged?.Invoke(this, "about:blank");
        return Task.CompletedTask;
    }

    public List<string> Navigated { get; } = [];

    public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default)
    {
        Navigated.Add(url);
        return Task.FromResult(new PageSnapshot(url, "", [], ""));
    }

    public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => Task.FromResult(new PageSnapshot("", "", [], ""));

    public Task<string> ClickAsync(string elementRef, CancellationToken ct = default) => Task.FromResult("ok");

    public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => Task.FromResult("ok");

    public Task<string> ReadTextAsync(CancellationToken ct = default) => Task.FromResult("");
}

/// <summary>Scriptable agent: each Send plays the next queued script of events.</summary>
internal sealed class FakeAgent : IAgentPort
{
    public Queue<Func<AgentConversationRequest, string, CancellationToken, IAsyncEnumerable<AgentEvent>>> Scripts { get; } = new();

    public List<AgentConversationRequest> Opened { get; } = [];

    public int Disposed { get; set; }

    public bool FailOpen { get; set; }

    /// <summary>Hints handed to a running turn; <see cref="SteerResult"/> decides whether they count as delivered.</summary>
    public List<string> Steered { get; } = [];

    public bool SteerResult { get; set; } = true;

    public List<string> DeletedThreads { get; } = [];

    public Task DeleteThreadAsync(string threadId, CancellationToken ct = default)
    {
        DeletedThreads.Add(threadId);
        return Task.CompletedTask;
    }

    public void Enqueue(params AgentEvent[] events) => Scripts.Enqueue((_, _, ct) => Play(events, ct));

    /// <summary>Attachments of every sent message, in order.</summary>
    public List<IReadOnlyList<AgentAttachment>> SentAttachments { get; } = [];

    public AgentStatus Status { get; set; } = new(AgentConnection.Ready, "octocat");

    public List<AgentModel> Models { get; } = [new("model-a", "Model A"), new("model-b", "Model B")];

    public Task<IReadOnlyList<AgentModel>> ListModelsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AgentModel>>([.. Models]);

    public TaskCompletionSource<AgentStatus>? PendingLogin { get; private set; }

    /// <summary>The consent callback the view model handed to the login (the runtime would call it).</summary>
    public Func<Task<bool>>? ConfirmPlaintextStorage { get; private set; }

    public Task<AgentStatus> GetStatusAsync(CancellationToken ct = default) => Task.FromResult(Status);

    public Task<DeviceLogin> BeginLoginAsync(CancellationToken ct = default, Func<Task<bool>>? confirmPlaintextStorage = null)
    {
        ConfirmPlaintextStorage = confirmPlaintextStorage;
        PendingLogin = new TaskCompletionSource<AgentStatus>();
        return Task.FromResult(new DeviceLogin("ABCD-1234", "https://github.com/login/device", PendingLogin.Task));
    }

    public Task<IAgentConversation> OpenAsync(AgentConversationRequest request, CancellationToken ct = default)
    {
        if (FailOpen)
        {
            throw new InvalidOperationException("not logged in");
        }

        Opened.Add(request);
        return Task.FromResult<IAgentConversation>(new Conversation(this, request));
    }

    private static async IAsyncEnumerable<AgentEvent> Play(AgentEvent[] events, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var e in events)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return e;
        }
    }

    private sealed class Conversation(FakeAgent owner, AgentConversationRequest request) : IAgentConversation
    {
        public string ThreadId => request.ThreadId;

        public IAsyncEnumerable<AgentEvent> SendAsync(string prompt, CancellationToken ct = default) =>
            SendAsync(prompt, [], ct);

        public IAsyncEnumerable<AgentEvent> SendAsync(string prompt, IReadOnlyList<AgentAttachment> attachments, CancellationToken ct = default)
        {
            owner.SentAttachments.Add(attachments);
            return owner.Scripts.Dequeue()(request, prompt, ct);
        }

        public Task<bool> SteerAsync(string text, CancellationToken ct = default)
        {
            if (owner.SteerResult)
            {
                owner.Steered.Add(text);
            }

            return Task.FromResult(owner.SteerResult);
        }

        public ValueTask DisposeAsync()
        {
            owner.Disposed++;
            return ValueTask.CompletedTask;
        }
    }
}
