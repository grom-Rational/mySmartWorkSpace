using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MySmartWorkSpace.App.Browser;
using MySmartWorkSpace.Core.Agent;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Skills;

namespace MySmartWorkSpace.App.ViewModels;

public sealed class MainViewModel : ObservableObject, IAsyncDisposable
{
    public const string DefaultProjectName = "Allgemein";
    private const int TitleLength = 60;

    private readonly IProjectRepository _projects;
    private readonly IChatRepository _chats;
    private readonly IKnowledgeBaseFactory _knowledgeFactory;
    private readonly IAgentPort _agent;
    private readonly IBrowserSurface _browser;
    private readonly TimeProvider _clock;
    private readonly SkillReviewPolicy? _skillReview;

    private Project? _selectedProject;
    private ChatThread? _selectedThread;
    private IAgentConversation? _conversation;
    private CancellationTokenSource? _turnCts;
    private string _input = string.Empty;
    private string _newProjectName = string.Empty;
    private string _instructions = string.Empty;
    private string _status = "Bereit";
    private bool _isBusy;
    private bool _isRenaming;
    private string _renameText = string.Empty;

    public MainViewModel(
        IProjectRepository projects,
        IChatRepository chats,
        IKnowledgeBaseFactory knowledgeFactory,
        IAgentPort agent,
        IBrowserSurface browser,
        TimeProvider? clock = null,
        SkillReviewPolicy? skillReview = null)
    {
        _projects = projects;
        _chats = chats;
        _knowledgeFactory = knowledgeFactory;
        _agent = agent;
        _browser = browser;
        _clock = clock ?? TimeProvider.System;
        _skillReview = skillReview;

        SendCommand = new AsyncRelayCommand(SendAsync, CanSend);
        CancelCommand = new RelayCommand(() => _turnCts?.Cancel(), () => IsBusy);
        CreateProjectCommand = new AsyncRelayCommand(CreateProjectAsync, () => !string.IsNullOrWhiteSpace(NewProjectName) && !IsBusy);
        NewThreadCommand = new AsyncRelayCommand(() => SelectThreadAsync(null), () => SelectedProject is not null && !IsBusy);
        SaveInstructionsCommand = new AsyncRelayCommand(SaveInstructionsAsync, () => SelectedProject is not null);
        BeginRenameCommand = new RelayCommand(BeginRename, () => SelectedThread is not null);
        CommitRenameCommand = new AsyncRelayCommand(() => RunSafeAsync(CommitRenameAsync));
        CancelRenameCommand = new RelayCommand(() => IsRenaming = false);
    }

    public ObservableCollection<Project> Projects { get; } = [];

    public ObservableCollection<ChatThread> Threads { get; } = [];

    public ObservableCollection<MessageViewModel> Messages { get; } = [];

    public ObservableCollection<KnowledgeEntry> Knowledge { get; } = [];

    public AsyncRelayCommand SendCommand { get; }

    public RelayCommand CancelCommand { get; }

    public AsyncRelayCommand CreateProjectCommand { get; }

    public AsyncRelayCommand NewThreadCommand { get; }

    public AsyncRelayCommand SaveInstructionsCommand { get; }

    /// <summary>Starts editing the title of the selected chat (double-click/F2/context menu in the list, click on the header).</summary>
    public RelayCommand BeginRenameCommand { get; }

    public AsyncRelayCommand CommitRenameCommand { get; }

    public RelayCommand CancelRenameCommand { get; }

    public bool IsRenaming
    {
        get => _isRenaming;
        private set => SetProperty(ref _isRenaming, value);
    }

    public string RenameText
    {
        get => _renameText;
        set => SetProperty(ref _renameText, value);
    }

    private void BeginRename()
    {
        if (SelectedThread is null)
        {
            return;
        }

        RenameText = SelectedThread.Title;
        IsRenaming = true;
    }

    /// <summary>Saves the edited title; an empty or unchanged title just ends editing.</summary>
    public async Task CommitRenameAsync()
    {
        if (!IsRenaming)
        {
            return;
        }

        IsRenaming = false;
        await RenameThreadAsync(SelectedThread, RenameText);
    }

    public async Task RenameThreadAsync(ChatThread? thread, string title, CancellationToken ct = default)
    {
        var project = SelectedProject;
        var clean = string.Join(' ', (title ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (thread is null || project is null || clean.Length == 0 || clean == thread.Title)
        {
            return;
        }

        await _chats.RenameThreadAsync(project.Id, thread.Id, clean, ct);
        var renamed = thread with { Title = clean };
        var wasSelected = _selectedThread?.Id == thread.Id;
        if (wasSelected)
        {
            _selectedThread = renamed; // set before replacing, so the list's selection echo is a no-op
        }

        var index = Threads.ToList().FindIndex(t => t.Id == thread.Id);
        if (index >= 0)
        {
            Threads[index] = renamed;
        }

        if (wasSelected)
        {
            OnPropertyChanged(nameof(SelectedThread));
        }

        Status = $"Chat umbenannt in „{clean}“";
    }

    /// <summary>Bound to the project selector; switching loads threads, knowledge and the browser profile.</summary>
    public Project? SelectedProject
    {
        get => _selectedProject;
        set
        {
            if (value is not null && value != _selectedProject)
            {
                _ = RunSafeAsync(() => SelectProjectAsync(value));
            }
        }
    }

    public ChatThread? SelectedThread
    {
        get => _selectedThread;
        set
        {
            if (value is not null && value != _selectedThread)
            {
                _ = RunSafeAsync(() => SelectThreadAsync(value));
            }
        }
    }

    public string Input
    {
        get => _input;
        set
        {
            if (SetProperty(ref _input, value))
            {
                SendCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string NewProjectName
    {
        get => _newProjectName;
        set
        {
            if (SetProperty(ref _newProjectName, value))
            {
                CreateProjectCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string Instructions
    {
        get => _instructions;
        set => SetProperty(ref _instructions, value);
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SendCommand.NotifyCanExecuteChanged();
                CancelCommand.NotifyCanExecuteChanged();
                CreateProjectCommand.NotifyCanExecuteChanged();
                NewThreadCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var projects = await _projects.ListAsync(ct);
        if (projects.Count == 0)
        {
            projects = [await _projects.CreateAsync(DefaultProjectName, ct)];
        }

        Projects.Clear();
        foreach (var p in projects)
        {
            Projects.Add(p);
        }

        await SelectProjectAsync(Projects[0], ct);
    }

    public async Task SelectProjectAsync(Project project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        await CloseConversationAsync();
        SetProperty(ref _selectedProject, project, nameof(SelectedProject));
        SaveInstructionsCommand.NotifyCanExecuteChanged();
        NewThreadCommand.NotifyCanExecuteChanged();
        SendCommand.NotifyCanExecuteChanged();

        Instructions = await _projects.GetInstructionsAsync(project.Id, ct);
        await ReloadKnowledgeAsync(ct);
        Threads.Clear();
        foreach (var t in await _chats.ListThreadsAsync(project.Id, ct))
        {
            Threads.Add(t);
        }

        await SelectThreadAsync(Threads.FirstOrDefault(), ct);

        try
        {
            await _browser.SwitchProfileAsync(_projects.GetBrowserProfileDirectory(project.Id), ct);
            Status = $"Projekt „{project.Name}“ geöffnet";
        }
        catch (Exception ex)
        {
            Status = $"Browser konnte nicht gestartet werden: {ex.Message}";
        }
    }

    /// <summary>Selects a thread; <c>null</c> starts a new, not yet persisted chat.</summary>
    public async Task SelectThreadAsync(ChatThread? thread, CancellationToken ct = default)
    {
        await CloseConversationAsync();
        IsRenaming = false;
        SetProperty(ref _selectedThread, thread, nameof(SelectedThread));
        BeginRenameCommand.NotifyCanExecuteChanged();
        Messages.Clear();
        if (thread is null || SelectedProject is null)
        {
            return;
        }

        foreach (var m in await _chats.GetMessagesAsync(SelectedProject.Id, thread.Id, ct))
        {
            Messages.Add(MessageViewModel.From(m));
        }
    }

    public async Task SendAsync()
    {
        var project = SelectedProject;
        var prompt = Input.Trim();
        if (project is null || prompt.Length == 0 || IsBusy)
        {
            return;
        }

        IsBusy = true;
        Status = "Sparky arbeitet …";
        Input = string.Empty;
        _turnCts = new CancellationTokenSource();
        var ct = _turnCts.Token;
        MessageViewModel? current = null;

        try
        {
            var thread = SelectedThread;
            var resume = thread is not null && Messages.Count > 0;
            if (thread is null)
            {
                thread = await _chats.CreateThreadAsync(project.Id, MakeTitle(prompt), ct);
                Threads.Insert(0, thread);
                SetProperty(ref _selectedThread, thread, nameof(SelectedThread));
                BeginRenameCommand.NotifyCanExecuteChanged();
            }

            await AddMessageAsync(project, thread, ChatRole.User, prompt);
            var conversation = await EnsureConversationAsync(project, thread, resume, ct);
            var toolsUsed = new List<string>();
            var succeeded = true;

            await foreach (var evt in conversation.SendAsync(prompt, ct))
            {
                switch (evt)
                {
                    case AgentTextDelta delta:
                        current ??= AddLiveMessage();
                        current.Text += delta.Text;
                        break;
                    case AgentMessage message:
                        current ??= AddLiveMessage();
                        current.Text = message.Text;
                        await PersistAsync(project, thread, current);
                        current = null;
                        break;
                    case AgentToolStarted tool:
                        toolsUsed.Add(tool.ToolName);
                        current = await FinishLiveMessageAsync(project, thread, current);
                        await AddMessageAsync(project, thread, ChatRole.Tool, DescribeTool(tool));
                        break;
                    case AgentToolCompleted { Success: false }:
                        succeeded = false;
                        break;
                    case AgentError error:
                        succeeded = false;
                        current = await FinishLiveMessageAsync(project, thread, current);
                        await AddMessageAsync(project, thread, ChatRole.Error, error.Message);
                        break;
                }
            }

            current = await FinishLiveMessageAsync(project, thread, current);
            if (_skillReview?.OnTurnCompleted(toolsUsed, succeeded) == true)
            {
                await ReviewSkillsAsync(project, thread, conversation, ct);
            }

            Status = "Bereit";
        }
        catch (OperationCanceledException)
        {
            current = await FinishLiveMessageAsync(project, SelectedThread, current);
            Status = "Abgebrochen";
        }
        catch (Exception ex)
        {
            current = await FinishLiveMessageAsync(project, SelectedThread, current);
            if (SelectedThread is not null)
            {
                await AddMessageAsync(project, SelectedThread, ChatRole.Error, ex.Message);
            }

            Status = "Fehler: " + ex.Message;
            await CloseConversationAsync();
        }
        finally
        {
            _turnCts.Dispose();
            _turnCts = null;
            IsBusy = false;
            await ReloadKnowledgeAsync(CancellationToken.None);
        }
    }

    public async ValueTask DisposeAsync() => await CloseConversationAsync();

    /// <summary>
    /// Asks the agent to fold what it just learned into the site skills. Runs in the same conversation (it knows what happened),
    /// but its text answer is not shown; only actual skill updates appear as a chip. Failures never break the user's turn.
    /// </summary>
    private async Task ReviewSkillsAsync(Project project, ChatThread thread, IAgentConversation conversation, CancellationToken ct)
    {
        Status = "Sparky ergänzt den Website-Skill …";
        try
        {
            await foreach (var evt in conversation.SendAsync(SkillReviewPolicy.ReviewPrompt, ct))
            {
                if (evt is AgentToolStarted { ToolName: "site_skill_update" })
                {
                    await AddMessageAsync(project, thread, ChatRole.Tool, "Website-Skill aktualisiert");
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Status = "Skill-Prüfung fehlgeschlagen: " + ex.Message;
        }
    }

    internal static string MakeTitle(string prompt)
    {
        var singleLine = string.Join(' ', prompt.Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return singleLine.Length <= TitleLength ? singleLine : singleLine[..TitleLength].TrimEnd() + "…";
    }

    internal static string DescribeTool(AgentToolStarted tool) =>
        string.IsNullOrWhiteSpace(tool.Arguments) || tool.Arguments == "{}"
            ? tool.ToolName
            : $"{tool.ToolName} {SnapshotFormatter.Truncate(tool.Arguments, 200)}";

    private bool CanSend() => !IsBusy && SelectedProject is not null && !string.IsNullOrWhiteSpace(Input);

    private async Task CreateProjectAsync()
    {
        var project = await _projects.CreateAsync(NewProjectName.Trim());
        NewProjectName = string.Empty;
        var index = 0;
        while (index < Projects.Count && string.Compare(Projects[index].Name, project.Name, StringComparison.CurrentCultureIgnoreCase) < 0)
        {
            index++;
        }

        Projects.Insert(index, project);
        await SelectProjectAsync(project);
    }

    private async Task SaveInstructionsAsync()
    {
        if (SelectedProject is null)
        {
            return;
        }

        await _projects.SaveInstructionsAsync(SelectedProject.Id, Instructions);
        await CloseConversationAsync(); // next message picks up the new instructions
        Status = "Projektanweisungen gespeichert";
    }

    private async Task<IAgentConversation> EnsureConversationAsync(Project project, ChatThread thread, bool resume, CancellationToken ct)
    {
        if (_conversation is not null && _conversation.ThreadId == thread.Id)
        {
            return _conversation;
        }

        await CloseConversationAsync();
        var knowledge = _knowledgeFactory.For(project.Id);
        var prompt = SystemPromptBuilder.Build(
            project,
            await _projects.GetInstructionsAsync(project.Id, ct),
            await knowledge.GetIndexMarkdownAsync(ct));
        _conversation = await _agent.OpenAsync(
            new AgentConversationRequest(thread.Id, resume, prompt, _projects.GetProjectDirectory(project.Id), knowledge, _browser), ct);
        return _conversation;
    }

    private async Task CloseConversationAsync()
    {
        var conversation = _conversation;
        _conversation = null;
        _skillReview?.Reset();
        if (conversation is not null)
        {
            try
            {
                await conversation.DisposeAsync();
            }
            catch (Exception ex)
            {
                Status = "Warnung beim Schließen der Sitzung: " + ex.Message;
            }
        }
    }

    private async Task ReloadKnowledgeAsync(CancellationToken ct)
    {
        Knowledge.Clear();
        if (SelectedProject is null)
        {
            return;
        }

        foreach (var entry in await _knowledgeFactory.For(SelectedProject.Id).ListAsync(ct))
        {
            Knowledge.Add(entry);
        }
    }

    private MessageViewModel AddLiveMessage()
    {
        var vm = new MessageViewModel(ChatRole.Assistant, string.Empty, _clock.GetUtcNow());
        Messages.Add(vm);
        return vm;
    }

    private async Task<MessageViewModel?> FinishLiveMessageAsync(Project project, ChatThread? thread, MessageViewModel? live)
    {
        if (live is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(live.Text) || thread is null)
        {
            Messages.Remove(live);
        }
        else
        {
            await PersistAsync(project, thread, live);
        }

        return null;
    }

    private Task PersistAsync(Project project, ChatThread thread, MessageViewModel vm) =>
        _chats.AppendMessageAsync(project.Id, thread.Id, new ChatMessage(vm.Role, vm.Text, vm.Timestamp), CancellationToken.None);

    private async Task AddMessageAsync(Project project, ChatThread thread, ChatRole role, string text)
    {
        var message = new ChatMessage(role, text, _clock.GetUtcNow());
        Messages.Add(MessageViewModel.From(message));
        await _chats.AppendMessageAsync(project.Id, thread.Id, message, CancellationToken.None);
    }

    private async Task RunSafeAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Status = "Fehler: " + ex.Message;
        }
    }
}
