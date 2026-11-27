using System.Runtime.CompilerServices;
using MySmartWorkSpace.App.ViewModels;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.App.Tests;

public sealed class MainViewModelTests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private readonly DataLayout _layout;
    private readonly FakeAgent _agent = new();
    private readonly FakeBrowserSurface _browser = new();
    private MainViewModel _vm = null!;

    public MainViewModelTests() => _layout = new DataLayout(_dir.Path);

    public async Task InitializeAsync()
    {
        _vm = CreateVm();
        await _vm.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        await _vm.DisposeAsync();
        _dir.Dispose();
    }

    [Fact]
    public void Initialize_CreatesDefaultProject_AndOpensItsBrowserProfile()
    {
        Assert.Equal(MainViewModel.DefaultProjectName, Assert.Single(_vm.Projects).Name);
        Assert.Equal(_vm.Projects[0], _vm.SelectedProject);
        Assert.Equal(_layout.BrowserProfile("allgemein"), Assert.Single(_browser.Profiles));
        Assert.Null(_vm.SelectedThread);
    }

    [Fact]
    public async Task Send_CreatesThread_StreamsAnswer_AndPersists()
    {
        _agent.Enqueue(new AgentTextDelta("Hal"), new AgentTextDelta("lo!"), new AgentTurnCompleted());
        _vm.Input = "Sag hallo";

        await _vm.SendAsync();

        Assert.Equal(["Sag hallo", "Hallo!"], _vm.Messages.Select(m => m.Text));
        var thread = Assert.Single(_vm.Threads);
        Assert.Equal("Sag hallo", thread.Title);
        Assert.Equal(thread, _vm.SelectedThread);
        Assert.Equal(string.Empty, _vm.Input);
        Assert.False(_vm.IsBusy);

        var stored = await new FileChatRepository(_layout).GetMessagesAsync("allgemein", thread.Id);
        Assert.Equal([ChatRole.User, ChatRole.Assistant], stored.Select(m => m.Role));
        Assert.Equal("Hallo!", stored[1].Text);
    }

    [Fact]
    public async Task Send_FirstTurnCreates_LaterTurnsReuseConversation()
    {
        _agent.Enqueue(new AgentMessage("1"), new AgentTurnCompleted());
        _agent.Enqueue(new AgentMessage("2"), new AgentTurnCompleted());

        _vm.Input = "a";
        await _vm.SendAsync();
        _vm.Input = "b";
        await _vm.SendAsync();

        var open = Assert.Single(_agent.Opened);
        Assert.False(open.Resume);
        Assert.Equal(_vm.SelectedThread!.Id, open.ThreadId);
        Assert.Contains("\"Allgemein\"", open.SystemPrompt);
    }

    [Fact]
    public async Task Rename_UpdatesListHeaderAndStorage_AndKeepsMessages()
    {
        _agent.Enqueue(new AgentMessage("1"), new AgentTurnCompleted());
        _vm.Input = "a";
        await _vm.SendAsync();
        var id = _vm.SelectedThread!.Id;

        _vm.BeginRenameCommand.Execute(null);
        Assert.True(_vm.IsRenaming);
        Assert.Equal("a", _vm.RenameText);
        _vm.RenameText = "  Kunde   K26 \n Analyse ";
        await _vm.CommitRenameAsync();

        Assert.False(_vm.IsRenaming);
        Assert.Equal("Kunde K26 Analyse", Assert.Single(_vm.Threads).Title);
        Assert.Equal(id, _vm.SelectedThread!.Id);
        Assert.Equal("Kunde K26 Analyse", _vm.SelectedThread.Title);
        Assert.Equal(2, _vm.Messages.Count);
        var stored = Assert.Single(await new FileChatRepository(_layout).ListThreadsAsync("allgemein"));
        Assert.Equal("Kunde K26 Analyse", stored.Title);
    }

    [Fact]
    public async Task Rename_EmptyOrCancelled_KeepsTitle()
    {
        _agent.Enqueue(new AgentMessage("1"), new AgentTurnCompleted());
        _vm.Input = "a";
        await _vm.SendAsync();

        _vm.BeginRenameCommand.Execute(null);
        _vm.RenameText = "   ";
        await _vm.CommitRenameAsync();
        _vm.BeginRenameCommand.Execute(null);
        _vm.RenameText = "x";
        _vm.CancelRenameCommand.Execute(null);
        await _vm.CommitRenameAsync(); // e.g. LostFocus after Escape

        Assert.Equal("a", _vm.SelectedThread!.Title);
        Assert.Equal("a", Assert.Single(await new FileChatRepository(_layout).ListThreadsAsync("allgemein")).Title);
    }

    [Fact]
    public void Rename_NotPossibleForUnsavedNewChat() => Assert.False(_vm.BeginRenameCommand.CanExecute(null));

    [Fact]
    public async Task ReopeningExistingThread_ResumesSession()
    {
        _agent.Enqueue(new AgentMessage("1"), new AgentTurnCompleted());
        _vm.Input = "a";
        await _vm.SendAsync();
        var threadId = _vm.SelectedThread!.Id;

        // Simulate an app restart.
        await _vm.DisposeAsync();
        _vm = CreateVm();
        await _vm.InitializeAsync();
        Assert.Equal(threadId, _vm.SelectedThread?.Id);
        Assert.Equal(["a", "1"], _vm.Messages.Select(m => m.Text));

        _agent.Enqueue(new AgentMessage("2"), new AgentTurnCompleted());
        _vm.Input = "b";
        await _vm.SendAsync();

        Assert.True(_agent.Opened[^1].Resume);
        Assert.Equal(threadId, _agent.Opened[^1].ThreadId);
    }

    [Fact]
    public async Task ToolCalls_SplitAssistantBubbles_AndAreShown()
    {
        _agent.Enqueue(
            new AgentTextDelta("Ich schaue nach."),
            new AgentToolStarted("browser_navigate", "{\"url\":\"https://x.de\"}"),
            new AgentToolCompleted("browser_navigate", true),
            new AgentTextDelta("Fertig."),
            new AgentTurnCompleted());
        _vm.Input = "los";

        await _vm.SendAsync();

        Assert.Equal(
            [(ChatRole.User, "los"), (ChatRole.Assistant, "Ich schaue nach."), (ChatRole.Tool, "browser_navigate {\"url\":\"https://x.de\"}"), (ChatRole.Assistant, "Fertig.")],
            _vm.Messages.Select(m => (m.Role, m.Text)));
    }

    [Fact]
    public async Task FinalMessage_ReplacesStreamedText()
    {
        _agent.Enqueue(new AgentTextDelta("Entw"), new AgentMessage("Endgültig"), new AgentTurnCompleted());
        _vm.Input = "x";
        await _vm.SendAsync();
        Assert.Equal("Endgültig", _vm.Messages[^1].Text);
        Assert.Equal(2, _vm.Messages.Count);
    }

    [Fact]
    public async Task AgentError_IsShownAndPersisted()
    {
        _agent.Enqueue(new AgentError("Rate limit"), new AgentTurnCompleted());
        _vm.Input = "x";
        await _vm.SendAsync();

        Assert.Equal(ChatRole.Error, _vm.Messages[^1].Role);
        var stored = await new FileChatRepository(_layout).GetMessagesAsync("allgemein", _vm.SelectedThread!.Id);
        Assert.Equal(ChatRole.Error, stored[^1].Role);
    }

    [Fact]
    public async Task OpenFailure_ShowsError_AndRecoversOnNextSend()
    {
        _agent.FailOpen = true;
        _vm.Input = "x";
        await _vm.SendAsync();
        Assert.StartsWith("Fehler", _vm.Status);
        Assert.Equal(ChatRole.Error, _vm.Messages[^1].Role);
        Assert.False(_vm.IsBusy);

        _agent.FailOpen = false;
        _agent.Enqueue(new AgentMessage("ok"), new AgentTurnCompleted());
        _vm.Input = "y";
        await _vm.SendAsync();
        Assert.Equal("ok", _vm.Messages[^1].Text);
    }

    [Fact]
    public async Task Cancel_StopsTurn_AndKeepsPartialText()
    {
        var started = new TaskCompletionSource();
        _agent.Scripts.Enqueue((_, _, ct) => Endless(started, ct));
        _vm.Input = "lang";

        var send = _vm.SendAsync();
        await started.Task;
        Assert.True(_vm.IsBusy);
        _vm.CancelCommand.Execute(null);
        await send;

        Assert.False(_vm.IsBusy);
        Assert.Equal("Abgebrochen", _vm.Status);
        Assert.Equal("teil", _vm.Messages[^1].Text);
    }

    [Fact]
    public async Task SendCommand_DisabledWhenInputEmptyOrBusy()
    {
        _vm.Input = "  ";
        Assert.False(_vm.SendCommand.CanExecute(null));
        _vm.Input = "x";
        Assert.True(_vm.SendCommand.CanExecute(null));

        var started = new TaskCompletionSource();
        _agent.Scripts.Enqueue((_, _, ct) => Endless(started, ct));
        var send = _vm.SendAsync();
        await started.Task;
        _vm.Input = "y";
        Assert.False(_vm.SendCommand.CanExecute(null));
        _vm.CancelCommand.Execute(null);
        await send;
    }

    [Fact]
    public async Task NewThread_ClearsChat_AndNextSendStartsFreshSession()
    {
        _agent.Enqueue(new AgentMessage("1"), new AgentTurnCompleted());
        _vm.Input = "a";
        await _vm.SendAsync();

        await _vm.NewThreadCommand.ExecuteAsync(null);
        Assert.Empty(_vm.Messages);
        Assert.Null(_vm.SelectedThread);
        Assert.Equal(1, _agent.Disposed);

        _agent.Enqueue(new AgentMessage("2"), new AgentTurnCompleted());
        _vm.Input = "b";
        await _vm.SendAsync();
        Assert.Equal(2, _vm.Threads.Count);
        Assert.NotEqual(_agent.Opened[0].ThreadId, _agent.Opened[1].ThreadId);
    }

    [Fact]
    public async Task CreateProject_SwitchesBrowserProfile_AndIsolatesChats()
    {
        _agent.Enqueue(new AgentMessage("1"), new AgentTurnCompleted());
        _vm.Input = "a";
        await _vm.SendAsync();

        _vm.NewProjectName = "Zeiterfassung";
        await _vm.CreateProjectCommand.ExecuteAsync(null);

        Assert.Equal("Zeiterfassung", _vm.SelectedProject!.Name);
        Assert.Equal(["Allgemein", "Zeiterfassung"], _vm.Projects.Select(p => p.Name));
        Assert.Empty(_vm.Threads);
        Assert.Empty(_vm.Messages);
        Assert.Equal(_layout.BrowserProfile("zeiterfassung"), _browser.Profiles[^1]);
        Assert.Equal(string.Empty, _vm.NewProjectName);
    }

    [Fact]
    public async Task Knowledge_IsListed_AndIndexGoesIntoSystemPrompt()
    {
        var kb = new FileKnowledgeBaseFactory(_layout).For("allgemein");
        await kb.SaveAsync("Zeit buchen", ["zeit"], "Schritte");

        // Knowledge saved during a turn (e.g. via knowledge_save) shows up afterwards.
        _agent.Enqueue(new AgentMessage("ok"), new AgentTurnCompleted());
        _vm.Input = "x";
        await _vm.SendAsync();

        Assert.Equal("Zeit buchen", Assert.Single(_vm.Knowledge).Title);
        Assert.Contains("**Zeit buchen**", _agent.Opened[^1].SystemPrompt);
    }

    [Fact]
    public async Task SaveInstructions_PersistsAndIsUsedByNextConversation()
    {
        _vm.Instructions = "Immer auf Deutsch.";
        await _vm.SaveInstructionsCommand.ExecuteAsync(null);

        _agent.Enqueue(new AgentMessage("ok"), new AgentTurnCompleted());
        _vm.Input = "x";
        await _vm.SendAsync();

        Assert.Contains("Immer auf Deutsch.", _agent.Opened[^1].SystemPrompt);
        Assert.Equal("Immer auf Deutsch.", await new FileProjectRepository(_layout).GetInstructionsAsync("allgemein"));
    }

    [Theory]
    [InlineData("kurz", "kurz")]
    [InlineData("zeile1\r\nzeile2", "zeile1 zeile2")]
    public void MakeTitle_SingleLine(string prompt, string expected) => Assert.Equal(expected, MainViewModel.MakeTitle(prompt));

    [Fact]
    public void MakeTitle_Truncates() => Assert.EndsWith("…", MainViewModel.MakeTitle(new string('x', 100)));

    [Fact]
    public async Task AfterSuccessfulWebWork_SkillReviewRunsHidden_AndShowsOnlyUpdateChip()
    {
        await using var vm = new MainViewModel(
            new FileProjectRepository(_layout), new FileChatRepository(_layout), new FileKnowledgeBaseFactory(_layout),
            _agent, _browser, skillReview: new Core.Skills.SkillReviewPolicy());
        await vm.InitializeAsync();
        var prompts = new List<string>();
        _agent.Scripts.Enqueue((_, p, ct) => { prompts.Add(p); return Play(ct, new AgentToolStarted("browser_click", "{\"elementRef\":\"e1\"}"), new AgentToolCompleted("browser_click", true), new AgentMessage("Erledigt.")); });
        _agent.Scripts.Enqueue((_, p, ct) => { prompts.Add(p); return Play(ct, new AgentToolStarted("site_skill_update", "{}"), new AgentToolCompleted("site_skill_update", true), new AgentMessage("OK")); });

        vm.Input = "Klick auf Senden";
        await vm.SendAsync();

        Assert.Equal(["Klick auf Senden", Core.Skills.SkillReviewPolicy.ReviewPrompt], prompts);
        Assert.Equal([ChatRole.User, ChatRole.Tool, ChatRole.Assistant, ChatRole.Tool], vm.Messages.Select(m => m.Role));
        Assert.Equal("Website-Skill aktualisiert", vm.Messages[^1].Text);
        Assert.DoesNotContain(vm.Messages, m => m.Text == "OK" || m.Text.Contains("skill review"));
        Assert.Equal("Bereit", vm.Status);
        Assert.Empty(_agent.Scripts);
    }

    [Fact]
    public async Task WithoutWebWork_NoSkillReview()
    {
        await using var vm = new MainViewModel(
            new FileProjectRepository(_layout), new FileChatRepository(_layout), new FileKnowledgeBaseFactory(_layout),
            _agent, _browser, skillReview: new Core.Skills.SkillReviewPolicy());
        await vm.InitializeAsync();
        _agent.Enqueue(new AgentToolStarted("knowledge_search", "{}"), new AgentMessage("nichts"));

        vm.Input = "Frage";
        await vm.SendAsync();

        Assert.Empty(_agent.Scripts);
        Assert.Equal(3, vm.Messages.Count);
    }

    private static async IAsyncEnumerable<AgentEvent> Play([EnumeratorCancellation] CancellationToken ct, params AgentEvent[] events)
    {
        foreach (var e in events)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return e;
        }
    }

    private MainViewModel CreateVm() => new(
        new FileProjectRepository(_layout),
        new FileChatRepository(_layout),
        new FileKnowledgeBaseFactory(_layout),
        _agent,
        _browser);

    private static async IAsyncEnumerable<AgentEvent> Endless(TaskCompletionSource started, [EnumeratorCancellation] CancellationToken ct)
    {
        yield return new AgentTextDelta("teil");
        started.TrySetResult();
        await Task.Delay(Timeout.Infinite, ct);
        yield break;
    }
}
