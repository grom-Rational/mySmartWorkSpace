using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MySmartWorkSpace.App.Browser;
using MySmartWorkSpace.Core.Agent;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Skills;

namespace MySmartWorkSpace.App.ViewModels;

public sealed class MainViewModel : ObservableObject, IAsyncDisposable, IActionApproval, IUserDisplay
{
    public const string DefaultProjectName = "Allgemein";
    public const string ArchiveProjectName = "Archiv";
    private const int TitleLength = 60;

    /// <summary>Entries shown in the sidebar before "N weitere" appears.</summary>
    public const int ChatsVisibleLimit = 7;
    public const int KnowledgeVisibleLimit = 5;
    private readonly IProjectRepository _projects;
    private readonly IChatRepository _chats;
    private readonly IKnowledgeBaseFactory _knowledgeFactory;
    private readonly IAgentPort _agent;
    private readonly IBrowserSurface _browser;
    private readonly TimeProvider _clock;
    private readonly SkillReviewPolicy? _skillReview;
    private readonly IDialogService _dialogs;
    private readonly ChatWorkspaceService? _workspaces;
    private ChatWorkspaceService.Turn? _workspaceTurn;

    private Project? _general;
    private Project? _archive;
    private string? _browserProfile;
    private ChatThread? _undoArchived;
    private string? _notice;

    private Project? _selectedProject;
    private ChatThread? _selectedThread;
    private IAgentConversation? _conversation;
    private CancellationTokenSource? _turnCts;
    private string _input = string.Empty;
    private Func<string> _statusText = ReadyText;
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
        SkillReviewPolicy? skillReview = null,
        IDialogService? dialogs = null,
        string? userFirstName = null,
        IUserSettings? settings = null,
        ChatWorkspaceService? workspaces = null,
        ISiteSkillStore? siteSkills = null)
    {
        _settings = settings;
        _siteSkills = siteSkills;
        _firstName = userFirstName;
        _projects = projects;
        _chats = chats;
        _knowledgeFactory = knowledgeFactory;
        _agent = agent;
        _browser = browser;
        _clock = clock ?? TimeProvider.System;
        _skillReview = skillReview;
        _dialogs = dialogs ?? new AlwaysConfirm();
        _workspaces = workspaces;

        var collapsed = settings?.CollapsedSections ?? new HashSet<string>();
        PluginsSection = new SidebarSection(collapsed.Contains(SidebarSections.Plugins), c => SaveCollapsed(SidebarSections.Plugins, c));
        ChatsSection = new SidebarSection<ChatThread>(Threads, ChatsVisibleLimit, () => _selectedThread, collapsed.Contains(SidebarSections.Chats), c => SaveCollapsed(SidebarSections.Chats, c));
        KnowledgeSection = new SidebarSection<KnowledgeEntry>(Knowledge, KnowledgeVisibleLimit, null, collapsed.Contains(SidebarSections.Knowledge), c => SaveCollapsed(SidebarSections.Knowledge, c));

        SendCommand = new AsyncRelayCommand(SendAsync, CanSend);
        RemoveAttachmentCommand = new RelayCommand<AttachmentItem?>(a =>
        {
            if (a is not null && PendingAttachments.Remove(a))
            {
                OnAttachmentsChanged();
            }
        });
        CancelCommand = new RelayCommand(() => _turnCts?.Cancel(), () => IsBusy);
        ChangeWorkspaceCommand = new AsyncRelayCommand(() => RunSafeAsync(ChangeWorkspaceAsync),
            () => _workspaces is not null && SelectedProject is not null && !IsArchive && !IsBusy);
        NewThreadCommand = new AsyncRelayCommand(() => SelectThreadAsync(null), () => SelectedProject is not null && !IsBusy && !IsArchive);
        BeginRenameCommand = new RelayCommand(BeginRename, () => SelectedThread is not null);
        CommitRenameCommand = new AsyncRelayCommand(() => RunSafeAsync(CommitRenameAsync));
        CancelRenameCommand = new RelayCommand(() => IsRenaming = false);
        ArchiveThreadCommand = new AsyncRelayCommand<ChatThread?>(t => RunSafeAsync(() => ArchiveThreadAsync(t ?? SelectedThread)), _ => !IsBusy && !IsArchive);
        RestoreThreadCommand = new AsyncRelayCommand<ChatThread?>(t => RunSafeAsync(() => RestoreThreadAsync(t ?? SelectedThread)), _ => !IsBusy && IsArchive);
        UndoArchiveCommand = new AsyncRelayCommand(() => RunSafeAsync(UndoArchiveAsync), () => _undoArchived is not null && !IsBusy);
        DeleteThreadCommand = new AsyncRelayCommand<ChatThread?>(t => RunSafeAsync(() => DeleteThreadAsync(t ?? SelectedThread)), _ => !IsBusy);
        TogglePinCommand = new AsyncRelayCommand<ChatThread?>(t => RunSafeAsync(() => TogglePinAsync(t ?? SelectedThread)), _ => !IsBusy && !IsArchive);
        DeleteKnowledgeCommand = new AsyncRelayCommand<KnowledgeEntry?>(k => RunSafeAsync(() => DeleteKnowledgeAsync(k ?? SelectedKnowledge)), _ => !IsBusy);
        CheckConnectionCommand = new AsyncRelayCommand(CheckConnectionAsync, () => !IsConnecting);
        SignInCommand = new AsyncRelayCommand(SignInAsync, () => !IsConnecting && Connection == AgentConnection.NotSignedIn);
        Loc.Changed += OnLanguageChanged;
    }

    private readonly string? _firstName;
    private readonly IUserSettings? _settings;
    private readonly ISiteSkillStore? _siteSkills;
    private UserIntent? _intent;
    private AgentModel? _selectedModel;
    private string? _conversationModel;
    private AgentConnection? _connection;
    private Func<string> _connectionText = ConnectingText;
    private string? _conversationLanguage;
    private string? _conversationDirectory;
    private string? _loginCode;
    private bool _isConnecting;

    public string Greeting => StartScreen.Greeting(_clock.GetLocalNow().DateTime, _firstName);

    /// <summary>Null while the first check is running.</summary>
    public AgentConnection? Connection
    {
        get => _connection;
        private set
        {
            if (SetProperty(ref _connection, value))
            {
                OnPropertyChanged(nameof(IsReady));
                OnPropertyChanged(nameof(NeedsSignIn));
                OnPropertyChanged(nameof(CanRetry));
                SignInCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsReady => Connection == AgentConnection.Ready;

    public bool NeedsSignIn => Connection == AgentConnection.NotSignedIn && LoginCode is null;

    public bool CanRetry => Connection is AgentConnection.NoAccess or AgentConnection.Error;

    public string ConnectionText
    {
        get => _connectionText();
        private set
        {
            var text = value;
            SetConnectionText(() => text);
        }
    }

    private void SetConnectionText(Func<string> text)
    {
        _connectionText = text;
        OnPropertyChanged(nameof(ConnectionText));
    }

    private static string ConnectingText() => Loc.T("Sparky verbindet sich …", "Sparky is connecting …");

    /// <summary>Device code shown while the user authorizes on GitHub.</summary>
    public string? LoginCode
    {
        get => _loginCode;
        private set
        {
            if (SetProperty(ref _loginCode, value))
            {
                OnPropertyChanged(nameof(NeedsSignIn));
                OnPropertyChanged(nameof(HasLoginCode));
            }
        }
    }

    public bool HasLoginCode => LoginCode is not null;

    public bool IsConnecting
    {
        get => _isConnecting;
        private set
        {
            if (SetProperty(ref _isConnecting, value))
            {
                CheckConnectionCommand.NotifyCanExecuteChanged();
                SignInCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public AsyncRelayCommand CheckConnectionCommand { get; }

    public AsyncRelayCommand SignInCommand { get; }

    /// <summary>Models to choose from; the first entry is the runtime default.</summary>
    public ObservableCollection<AgentModel> Models { get; } = [];

    public bool HasModels => Models.Count > 0;

    public bool CanChangeModel => HasModels && !IsBusy;

    /// <summary>Chosen language model. A change takes effect with the next message (the session is reopened then).</summary>
    public AgentModel? SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (value is not null && SetProperty(ref _selectedModel, value) && _settings is not null)
            {
                _settings.Model = value.Id;
            }
        }
    }

    private async Task LoadModelsAsync()
    {
        var models = await _agent.ListModelsAsync();
        Models.Clear();
        if (models.Count > 0)
        {
            Models.Add(new AgentModel(null, AutomaticModelName()));
            foreach (var model in models)
            {
                Models.Add(model);
            }
        }

        var saved = _settings?.Model;
        SetProperty(ref _selectedModel, Models.FirstOrDefault(m => m.Id == saved) ?? Models.FirstOrDefault(), nameof(SelectedModel));
        OnPropertyChanged(nameof(HasModels));
        OnPropertyChanged(nameof(CanChangeModel));
    }

    /// <summary>Asks the agent runtime for login and Copilot access and updates the start screen.</summary>
    public async Task CheckConnectionAsync()
    {
        IsConnecting = true;
        SetConnectionText(ConnectingText);
        try
        {
            ApplyStatus(await _agent.GetStatusAsync());
            if (IsReady)
            {
                await LoadModelsAsync();
            }
        }
        catch (Exception ex)
        {
            ApplyStatus(new AgentStatus(AgentConnection.Error, Message: ex.Message));
        }
        finally
        {
            IsConnecting = false;
        }
    }

    // The runtime asks from a background thread; WPF dialogs must open on the UI thread of the caller.
    private Task<bool> ConfirmPlaintextStorageAsync(SynchronizationContext? ui)
    {
        bool Ask() => _dialogs.Confirm(
            Loc.T("Anmeldung speichern", "Save sign-in"),
            Loc.T(
                "Auf diesem PC steht kein sicherer Speicher für die Anmeldung zur Verfügung. Soll die GitHub-Anmeldung unverschlüsselt im Datenordner von mySmartWorkSpace (%LOCALAPPDATA%\\mySmartWorkSpace\\copilot) gespeichert werden? Nur dein Windows-Konto hat darauf Zugriff. Ohne Zustimmung musst du dich bei jedem Start neu anmelden.",
                "This PC has no secure store for the sign-in. Save the GitHub sign-in unencrypted in the mySmartWorkSpace data folder (%LOCALAPPDATA%\\mySmartWorkSpace\\copilot)? Only your Windows account can access it. Without consent you have to sign in again at every start."),
            Loc.T("Speichern", "Save"));

        if (ui is null)
        {
            return Task.FromResult(Ask());
        }

        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Post(_ =>
        {
            try
            {
                answer.SetResult(Ask());
            }
            catch (Exception ex)
            {
                answer.SetException(ex);
            }
        }, null);
        return answer.Task;
    }

    /// <summary>GitHub device-code login: shows the code, opens the GitHub page in the app browser, waits.</summary>
    public async Task SignInAsync()
    {
        IsConnecting = true;
        try
        {
            var ui = SynchronizationContext.Current;
            var login = await _agent.BeginLoginAsync(confirmPlaintextStorage: () => ConfirmPlaintextStorageAsync(ui));
            LoginCode = login.UserCode;
            SetConnectionText(() => Loc.T("Code auf GitHub eingeben – die Seite ist rechts im Browser geöffnet.", "Enter the code on GitHub – the page is open in the browser on the right."));
            try
            {
                await _browser.NavigateAsync(login.VerificationUri);
            }
            catch (Exception)
            {
                // the code and the URL in the text are enough
            }

            ApplyStatus(await login.Completion);
            if (IsReady)
            {
                await LoadModelsAsync();
            }
        }
        catch (Exception ex)
        {
            ApplyStatus(new AgentStatus(AgentConnection.NotSignedIn, Message: ex.Message));
        }
        finally
        {
            LoginCode = null;
            IsConnecting = false;
        }
    }

    private void ApplyStatus(AgentStatus status)
    {
        Connection = status.State;
        SetConnectionText(() => status.State switch
        {
            AgentConnection.Ready => string.IsNullOrEmpty(status.Login)
                ? Loc.T("Bereit", "Ready")
                : Loc.T($"Bereit – angemeldet als {status.Login}", $"Ready – signed in as {status.Login}"),
            AgentConnection.NotSignedIn => Loc.T("Nicht bei GitHub angemeldet.", "Not signed in to GitHub.") + Suffix(status.Message),
            AgentConnection.NoAccess => Loc.T(
                $"Das GitHub-Konto {status.Login} hat keinen Zugriff auf GitHub Copilot. Bitte Lizenz beim Admin anfragen.",
                $"The GitHub account {status.Login} has no access to GitHub Copilot. Please ask your admin for a license."),
            _ => Loc.T("Keine Verbindung zu GitHub Copilot.", "No connection to GitHub Copilot.") + Suffix(status.Message),
        });

        static string Suffix(string? message) => string.IsNullOrWhiteSpace(message) ? string.Empty : $" ({message})";
    }

    public AsyncRelayCommand<KnowledgeEntry?> DeleteKnowledgeCommand { get; }

    /// <summary>Entry selected in the knowledge list (target of its context menu).</summary>
    public KnowledgeEntry? SelectedKnowledge { get; set; }

    /// <summary>Asks for confirmation, then moves the entry to the trash; Sparky no longer sees it from the next message on.</summary>
    public async Task DeleteKnowledgeAsync(KnowledgeEntry? entry)
    {
        if (entry is null || IsBusy || _general is null)
        {
            return;
        }

        if (!_dialogs.ConfirmDelete(Loc.T("Wissen löschen", "Delete knowledge"), Loc.T($"Wissen „{entry.Title}“ wirklich löschen? Sparky kennt es danach nicht mehr.", $"Really delete the knowledge “{entry.Title}”? Sparky will no longer know it.")))
        {
            return;
        }

        await _knowledgeFactory.For(_general.Id).DeleteAsync(entry.Slug);
        await CloseConversationAsync(); // the system prompt contains the knowledge index
        await ReloadKnowledgeAsync(CancellationToken.None);
        Status = Loc.T($"Wissen „{entry.Title}“ gelöscht", $"Knowledge “{entry.Title}” deleted");
    }

    /// <summary>Folder of the open project; local images of Markdown are only loaded from here.</summary>
    public string? ProjectDirectory => SelectedProject is null ? null : _projects.GetProjectDirectory(SelectedProject.Id);

    public ObservableCollection<Project> Projects { get; } = [];

    public ObservableCollection<ChatThread> Threads { get; } = [];

    public ObservableCollection<MessageViewModel> Messages { get; } = [];

    public ObservableCollection<KnowledgeEntry> Knowledge { get; } = [];

    /// <summary>The collapsible sidebar blocks (plugin entries are managed by the window).</summary>
    public SidebarSection PluginsSection { get; }

    public SidebarSection<ChatThread> ChatsSection { get; }

    public SidebarSection<KnowledgeEntry> KnowledgeSection { get; }

    private void SaveCollapsed(string id, bool collapsed)
    {
        if (_settings is null)
        {
            return;
        }

        var sections = new HashSet<string>(_settings.CollapsedSections);
        if (collapsed ? sections.Add(id) : sections.Remove(id))
        {
            _settings.CollapsedSections = sections;
        }
    }

    /// <summary>Makes <paramref name="thread"/> the open chat; the list is updated first so it can show the selection.</summary>
    private void ApplySelectedThread(ChatThread? thread)
    {
        _selectedThread = thread;
        ChatsSection.Refresh();
        OnPropertyChanged(nameof(SelectedThread));
        OnPropertyChanged(nameof(WorkspacePath));
    }
    public AsyncRelayCommand SendCommand { get; }
    public AsyncRelayCommand ChangeWorkspaceCommand { get; }
    public string? WorkspacePath => SelectedThread is { } thread ? _workspaces?.GetPath(thread) : null;

    private async Task ChangeWorkspaceAsync()
    {
        if (_workspaces is not { } service || SelectedProject is not { } project)
        {
            return;
        }

        var thread = SelectedThread;
        var own = thread?.OwnWorkspaceId ?? Guid.NewGuid().ToString();
        var choices = new List<(ChatWorkspace Workspace, WorkspaceOption Option)>
        {
            (new ChatWorkspace(ManagedId: own), new WorkspaceOption(Loc.T("Eigener Arbeitsordner", "Own workspace"), "")),
        };
        foreach (var other in Threads.Where(other => other.Id != thread?.Id))
        {
            var assignment = service.Assignment(other);
            if (choices.Any(choice => choice.Workspace == assignment))
            {
                continue;
            }

            var path = service.GetPath(other);
            choices.Add((assignment, new WorkspaceOption($"{other.Title} — {path}", path)));
        }

        var selection = _dialogs.PickWorkspace(choices.Select(choice => choice.Option).ToArray());
        if (selection is null)
        {
            return;
        }

        var workspace = selection.OptionIndex is int index ? choices[index].Workspace : service.Link(selection.LinkedPath!);
        var preview = service.GetPath(workspace);
        if (!_dialogs.Confirm(Loc.T("Arbeitsordner wechseln", "Change workspace"), preview, Loc.T("Übernehmen", "Apply")))
        {
            return;
        }

        if (thread is null)
        {
            thread = await _chats.CreateThreadAsync(project.Id, Loc.T("Neuer Chat", "New chat"));
            InsertByDate(thread);
            ApplySelectedThread(thread);
        }

        await SaveWorkspaceAsync(thread, workspace, workspace.ManagedId == own ? own : thread.OwnWorkspaceId, CancellationToken.None);
    }

    private async Task SaveWorkspaceAsync(ChatThread thread, ChatWorkspace workspace, string? own, CancellationToken ct)
    {
        var updated = await _workspaces!.ChangeAsync(thread, workspace, own, ct);
        var index = Threads.ToList().FindIndex(candidate => candidate.Id == updated.Id);
        if (index >= 0)
        {
            Threads[index] = updated;
        }

        if (SelectedThread?.Id == updated.Id)
        {
            ApplySelectedThread(updated);
        }
    }

    private async Task<string> ProposeWorkspaceAsync(string path, CancellationToken ct)
    {
        var turn = GetWorkspaceTurn();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, turn.Cancellation);
        ct = cancellation.Token;
        using var lease = await turn.EnterToolAsync(ct);
        var workspace = _workspaces!.Link(path);
        var confirmed = await ApproveAsync(new ActionApprovalRequest(
            Loc.T($"ab dem nächsten Auftrag den Arbeitsordner „{workspace.LinkedPath}“ verwenden", $"use “{workspace.LinkedPath}” as the workspace from the next turn"), null), ct);
        if (!confirmed)
        {
            return Loc.T("Ordnerwechsel abgelehnt.", "Workspace change declined.");
        }

        await OnUiAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();
            if (_turnTarget is not { } target || SelectedThread is not { } current || current.Id != target.Thread.Id)
            {
                throw new InvalidOperationException(Loc.T("Kein aktiver Chat.", "No active chat."));
            }

            await SaveWorkspaceAsync(current, workspace, current.OwnWorkspaceId, ct);
        });
        return Loc.T("Ordnerwechsel für den nächsten Auftrag gespeichert.", "Workspace change saved for the next turn.");
    }

    private ChatWorkspaceService.Turn GetWorkspaceTurn() =>
        _workspaceTurn ?? throw new InvalidOperationException(Loc.T("Kein aktiver Arbeitsauftrag.", "No active workspace turn."));

    private Task ShowWorkspaceFileAsync(string name, System.IO.Stream source, CancellationToken ct) => OnUiAsync(async () =>
    {
        ct.ThrowIfCancellationRequested();
        if (_turnTarget is not { } target || SelectedThread?.Id != target.Thread.Id)
        {
            throw new InvalidOperationException(Loc.T("Kein aktiver Chat.", "No active chat."));
        }

        var attachment = await _chats.AddAttachmentAsync(target.Project.Id, target.Thread.Id, name, source, ct);
        await AddMessageAsync(target.Project, target.Thread, ChatRole.Assistant, string.Empty, [attachment]);
    });

    private Task ShowWorkspacePathsAsync(IReadOnlyList<WorkspacePathLink> paths, CancellationToken ct) => OnUiAsync(async () =>
    {
        ct.ThrowIfCancellationRequested();
        if (_turnTarget is not { } target || SelectedThread?.Id != target.Thread.Id)
        {
            throw new InvalidOperationException(Loc.T("Kein aktiver Chat.", "No active chat."));
        }

        var message = new ChatMessage(ChatRole.Assistant, string.Empty, _clock.GetUtcNow()) { WorkspacePaths = paths };
        await _chats.AppendMessageAsync(target.Project.Id, target.Thread.Id, message, ct);
        Messages.Add(MessageViewModel.From(message));
    });

    public void OpenWorkspacePath(WorkspacePathLink link)
    {
        try
        {
            var directory = ChatWorkspaceService.GetExplorerDirectory(link);
            var explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var start = new System.Diagnostics.ProcessStartInfo(explorer) { UseShellExecute = false };
            start.ArgumentList.Add(directory);
            using var process = System.Diagnostics.Process.Start(start)
                ?? throw new InvalidOperationException(Loc.T("Explorer konnte nicht gestartet werden.", "Explorer could not be started."));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Status = Loc.T($"Ordner konnte nicht geöffnet werden: {ex.Message}", $"Could not open folder: {ex.Message}");
        }
    }

    /// <summary>Files waiting in the composer; they go out with the next message (spec 9.5).</summary>
    public ObservableCollection<AttachmentItem> PendingAttachments { get; } = [];

    public bool HasPendingAttachments => PendingAttachments.Count > 0;

    public RelayCommand<AttachmentItem?> RemoveAttachmentCommand { get; }

    /// <summary>Adds files to the next message; files that do not fit the policy are skipped and reported in the status.</summary>
    public IReadOnlyList<string> AddAttachments(IEnumerable<string> paths)
    {
        var errors = new List<string>();
        foreach (var path in paths ?? [])
        {
            if (PendingAttachments.Any(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var size = System.IO.File.Exists(path) ? new System.IO.FileInfo(path).Length : 0;
            if (AttachmentPolicy.Check(path, size, PendingAttachments.Count) is { } error)
            {
                errors.Add(error);
                continue;
            }

            PendingAttachments.Add(AttachmentItem.FromFile(path));
        }

        if (errors.Count > 0)
        {
            Status = string.Join(" ", errors);
        }

        OnAttachmentsChanged();
        return errors;
    }

    private void OnAttachmentsChanged()
    {
        OnPropertyChanged(nameof(HasPendingAttachments));
        SendCommand.NotifyCanExecuteChanged();
    }

    private static string AttachmentPrompt() => Loc.T("Bitte schau dir die angehängten Dateien an.", "Please have a look at the attached files.");

    public RelayCommand CancelCommand { get; }

    public AsyncRelayCommand NewThreadCommand { get; }

    public AsyncRelayCommand<ChatThread?> ArchiveThreadCommand { get; }

    public AsyncRelayCommand<ChatThread?> RestoreThreadCommand { get; }

    public AsyncRelayCommand UndoArchiveCommand { get; }

    public AsyncRelayCommand<ChatThread?> DeleteThreadCommand { get; }

    /// <summary>True while the archive is shown: chats are read-only there and no agent runs.</summary>
    public bool IsArchive => SelectedProject is not null && SelectedProject.Id == _archive?.Id;

    /// <summary>Short notice below the chat list (e.g. Chat archiviert), optionally with undo.</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    public bool CanUndoArchive => _undoArchived is not null;

    /// <summary>Starts editing the title of the selected chat (double-click/F2/context menu in the list, click on the header).</summary>
    public RelayCommand BeginRenameCommand { get; }

    public AsyncRelayCommand<ChatThread?> TogglePinCommand { get; }

    public async Task TogglePinAsync(ChatThread? thread)
    {
        if (thread is null || SelectedProject is null || IsArchive || IsBusy)
        {
            return;
        }

        var index = Threads.ToList().FindIndex(item => item.Id == thread.Id);
        if (index < 0)
        {
            return;
        }

        thread = Threads[index];
        if (!thread.IsPinned && Threads.Count(item => item.IsPinned) >= ChatThread.MaxPinned)
        {
            Status = Loc.T("Es können höchstens fünf Chats angepinnt werden.", "You can pin up to five chats.");
            return;
        }

        var pinned = thread with { IsPinned = !thread.IsPinned };
        await _chats.SetPinnedAsync(SelectedProject.Id, thread.Id, pinned.IsPinned);
        var selected = _selectedThread?.Id == thread.Id;
        if (selected)
        {
            _selectedThread = pinned;
        }

        Threads[index] = pinned;
        var sorted = Threads.OrderByDescending(item => item.IsPinned).ThenByDescending(item => item.UpdatedAt).ToList();
        var target = sorted.FindIndex(item => item.Id == pinned.Id);
        if (target != index)
        {
            Threads.Move(index, target);
        }

        if (selected)
        {
            OnPropertyChanged(nameof(SelectedThread));
        }

        Status = pinned.IsPinned ? Loc.T("Chat angepinnt", "Chat pinned") : Loc.T("Chat gelöst", "Chat unpinned");
    }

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

        Status = Loc.T($"Chat umbenannt in „{clean}“", $"Chat renamed to “{clean}”");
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

    public bool IsActiveChats
    {
        get => SelectedProject is not null && !IsArchive;
        set
        {
            if (value && !IsActiveChats && _general is not null)
            {
                SelectedProject = _general;
            }
        }
    }

    public bool IsArchivedChats
    {
        get => IsArchive;
        set
        {
            if (value && !IsArchive && _archive is not null)
            {
                SelectedProject = _archive;
            }
        }
    }

    public bool CanChangeChatMode => !IsBusy;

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

    public string Status
    {
        get => _statusText();
        private set
        {
            var text = value;
            SetStatus(() => text);
        }
    }

    /// <summary>Sets a status text that follows the interface language when it is switched.</summary>
    private void SetStatus(Func<string> text)
    {
        _statusText = text;
        OnPropertyChanged(nameof(Status));
    }

    private static string ReadyText() => Loc.T("Bereit", "Ready");

    private static string WorkingText() => Loc.T("Sparky arbeitet …", "Sparky is working …");

    /// <summary>Name shown for the fixed projects (stored under their German names).</summary>
    public static string ProjectDisplayName(string name) => name switch
    {
        DefaultProjectName => Loc.T("Allgemein", "General"),
        ArchiveProjectName => Loc.T("Archiv", "Archive"),
        _ => name,
    };

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanChangeModel));
                OnPropertyChanged(nameof(CanSteer));
                OnPropertyChanged(nameof(CanChangeChatMode));
                SendCommand.NotifyCanExecuteChanged();
                CancelCommand.NotifyCanExecuteChanged();
                NotifyThreadCommands();
            }
        }
    }

    private void NotifyThreadCommands()
    {
        NewThreadCommand.NotifyCanExecuteChanged();
        ArchiveThreadCommand.NotifyCanExecuteChanged();
        RestoreThreadCommand.NotifyCanExecuteChanged();
        UndoArchiveCommand.NotifyCanExecuteChanged();
        DeleteThreadCommand.NotifyCanExecuteChanged();
        ChangeWorkspaceCommand.NotifyCanExecuteChanged();
        TogglePinCommand.NotifyCanExecuteChanged();
        DeleteKnowledgeCommand.NotifyCanExecuteChanged();
        BeginRenameCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Ensures the two fixed projects exist and opens "Allgemein".</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var projects = await _projects.ListAsync(ct);
        _general = projects.FirstOrDefault(p => p.Name == DefaultProjectName) ?? await _projects.CreateAsync(DefaultProjectName, ct);
        _archive = projects.FirstOrDefault(p => p.Name == ArchiveProjectName) ?? await _projects.CreateAsync(ArchiveProjectName, ct);

        Projects.Clear();
        Projects.Add(_general);
        Projects.Add(_archive);
        await SelectProjectAsync(_general, ct);
    }

    public async Task SelectProjectAsync(Project project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        await CloseConversationAsync();
        SetProperty(ref _selectedProject, project, nameof(SelectedProject));
        OnPropertyChanged(nameof(ProjectDirectory));
        OnPropertyChanged(nameof(IsArchive));
        ChangeWorkspaceCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsActiveChats));
        OnPropertyChanged(nameof(IsArchivedChats));
        ClearUndo();
        NotifyThreadCommands();
        SendCommand.NotifyCanExecuteChanged();

        await ReloadKnowledgeAsync(ct);
        Threads.Clear();
        foreach (var t in await _chats.ListThreadsAsync(project.Id, ct))
        {
            Threads.Add(t);
        }

        await SelectThreadAsync(Threads.FirstOrDefault(), ct);

        // Browser logins, knowledge and skills belong to "Allgemein"; the archive only shows old chats.
        var profile = _projects.GetBrowserProfileDirectory(WorkProject.Id);
        if (profile != _browserProfile)
        {
            try
            {
                await _browser.SwitchProfileAsync(profile, ct);
                _browserProfile = profile;
            }
            catch (Exception ex)
            {
                Status = Loc.T($"Browser konnte nicht gestartet werden: {ex.Message}", $"The browser could not be started: {ex.Message}");
                return;
            }
        }

        Status = Loc.T($"{ProjectDisplayName(project.Name)} geöffnet", $"{ProjectDisplayName(project.Name)} opened");
    }

    /// <summary>The project whose knowledge, skills and browser profile are used (always "Allgemein").</summary>
    private Project WorkProject => _general ?? SelectedProject ?? throw new InvalidOperationException("Not initialized.");

    /// <summary>Moves a chat to the archive (no confirmation; can be undone via the notice).</summary>
    public async Task ArchiveThreadAsync(ChatThread? thread)
    {
        if (thread is null || IsBusy || IsArchive || _archive is null || SelectedProject is null)
        {
            return;
        }

        var from = SelectedProject.Id;
        await RemoveFromListAsync(thread, () => _chats.MoveThreadAsync(from, thread.Id, _archive.Id));
        _undoArchived = thread;
        Notice = Loc.T($"Chat „{thread.Title}“ archiviert", $"Chat “{thread.Title}” archived");
        OnPropertyChanged(nameof(CanUndoArchive));
        UndoArchiveCommand.NotifyCanExecuteChanged();
    }

    public async Task UndoArchiveAsync()
    {
        var thread = _undoArchived;
        ClearUndo();
        if (thread is null || _archive is null || _general is null || IsArchive)
        {
            return;
        }

        var restored = await _chats.MoveThreadAsync(_archive.Id, thread.Id, _general.Id);
        InsertByDate(restored);
        await SelectThreadAsync(restored);
        Status = Loc.T("Archivieren rückgängig gemacht", "Archiving undone");
    }

    public async Task RestoreThreadAsync(ChatThread? thread)
    {
        if (thread is null || IsBusy || !IsArchive || _general is null || _archive is null)
        {
            return;
        }

        await RemoveFromListAsync(thread, () => _chats.MoveThreadAsync(_archive.Id, thread.Id, _general.Id));
        Status = Loc.T($"Chat „{thread.Title}“ wiederhergestellt (in {ProjectDisplayName(DefaultProjectName)})", $"Chat “{thread.Title}” restored (in {ProjectDisplayName(DefaultProjectName)})");
    }

    public async Task DeleteThreadAsync(ChatThread? thread)
    {
        if (thread is null || IsBusy || SelectedProject is null)
        {
            return;
        }

        var title = Loc.T("Chat löschen", "Delete chat");
        var message = Loc.T($"Chat „{thread.Title}“ wirklich löschen? Das kann nicht rückgängig gemacht werden.", $"Really delete the chat “{thread.Title}”? This cannot be undone.");
        var projectId = SelectedProject.Id;
        if (_workspaces is null)
        {
            if (!_dialogs.ConfirmDelete(title, message))
            {
                return;
            }

            await RemoveFromListAsync(thread, () => _chats.DeleteThreadAsync(projectId, thread.Id));
        }
        else
        {
            if (!await _workspaces.DeleteChatAsync(thread, async paths =>
            {
                var choice = _dialogs.ConfirmChatDeletion(title, message, paths);
                if (choice != WorkspaceDeleteChoice.Cancel && SelectedThread?.Id == thread.Id)
                {
                    await CloseConversationAsync();
                }

                return choice;
            }))
            {
                return;
            }

            await RemoveFromListAsync(thread, () => Task.CompletedTask);
        }
        try
        {
            await _agent.DeleteThreadAsync(thread.Id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The chat itself is gone; a leftover agent session only costs disk space.
        }

        Status = Loc.T($"Chat „{thread.Title}“ gelöscht", $"Chat “{thread.Title}” deleted");
    }

    /// <summary>
    /// Removes a thread from the list after the storage action succeeded.
    /// If it was open, the next chat is opened (else the previous one, else the start screen).
    /// </summary>
    private async Task RemoveFromListAsync(ChatThread thread, Func<Task> storageAction)
    {
        var wasSelected = _selectedThread?.Id == thread.Id;
        if (wasSelected)
        {
            await CloseConversationAsync();
        }

        await storageAction();
        var index = Threads.ToList().FindIndex(t => t.Id == thread.Id);
        if (index >= 0)
        {
            Threads.RemoveAt(index);
        }

        if (wasSelected)
        {
            var next = index >= 0 && index < Threads.Count ? Threads[index]
                : Threads.Count > 0 ? Threads[^1]
                : null;
            await SelectThreadAsync(next);
        }
    }

    private void InsertByDate(ChatThread thread)
    {
        var index = 0;
        while (index < Threads.Count && (Threads[index].IsPinned && !thread.IsPinned || Threads[index].IsPinned == thread.IsPinned && Threads[index].UpdatedAt > thread.UpdatedAt))
        {
            index++;
        }

        Threads.Insert(index, thread);
    }

    private void ClearUndo()
    {
        _undoArchived = null;
        Notice = null;
        OnPropertyChanged(nameof(CanUndoArchive));
        UndoArchiveCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Selects a thread; <c>null</c> starts a new, not yet persisted chat.</summary>
    public async Task SelectThreadAsync(ChatThread? thread, CancellationToken ct = default)
    {
        await CloseConversationAsync();
        IsRenaming = false;
        ApplySelectedThread(thread);
        BeginRenameCommand.NotifyCanExecuteChanged();
        Messages.Clear();
        if (thread is null || SelectedProject is null)
        {
            return;
        }

        var projectId = SelectedProject.Id;
        foreach (var m in MessageViewModel.FromMessages(
                     await _chats.GetMessagesAsync(projectId, thread.Id, ct),
                     a => _chats.GetAttachmentPath(projectId, thread.Id, a)))
        {
            BindNotice(m);
            Messages.Add(m);
        }
    }

    public async Task SendAsync()
    {
        var project = SelectedProject;
        var prompt = Input.Trim();
        if (project is null || IsArchive || (prompt.Length == 0 && (IsBusy || PendingAttachments.Count == 0)))
        {
            return;
        }

        if (IsBusy)
        {
            // Hints only carry text; pending files stay for the next message.
            await SteerAsync(prompt);
            return;
        }

        var files = PendingAttachments.ToList();
        PendingAttachments.Clear();
        OnAttachmentsChanged();
        var titleSource = prompt.Length > 0 ? prompt : string.Join(", ", files.Select(f => f.Name));
        if (prompt.Length == 0)
        {
            prompt = AttachmentPrompt();
        }

        ClearUndo();
        IsBusy = true;
        SetStatus(WorkingText);
        Input = string.Empty;
        _turnCts = new CancellationTokenSource();
        var ct = _turnCts.Token;
        MessageViewModel? current = null;
        ChatThread? turnThread = null;
        string? followUp = null;
        var activity = new ActivityTracker(_clock, m => Messages.Add(m));
        _queuedPrompt = null;
        _breakLive = false;

        try
        {
            var thread = SelectedThread;
            var resume = thread is not null && Messages.Any(message => message.Role is ChatRole.User or ChatRole.Assistant);
            if (thread is null)
            {
                thread = await _chats.CreateThreadAsync(project.Id, MakeTitle(titleSource), ct);
                InsertByDate(thread);
                ApplySelectedThread(thread);
                BeginRenameCommand.NotifyCanExecuteChanged();
            }

            turnThread = thread;
            if (_workspaces is not null)
            {
                _workspaceTurn = await _workspaces.BeginAsync(thread, ct);
            }

            var stored = new List<ChatAttachment>();
            foreach (var file in files)
            {
                stored.Add(await _chats.AddAttachmentAsync(project.Id, thread.Id, file.Path, ct));
            }

            await AddMessageAsync(project, thread, ChatRole.User, prompt, stored);
            var agentFiles = stored.Select(a => new AgentAttachment(_chats.GetAttachmentPath(project.Id, thread.Id, a), a.DisplayName, a.MimeType)).ToList();
            _ui = SynchronizationContext.Current;
            _turnTarget = (project, thread);
            var conversation = await EnsureConversationAsync(project, thread, resume, ct);
            _urlAccess?.NoteUserText(prompt);
            _intent?.BeginTurn(prompt);
            var toolsUsed = new List<string>();
            var succeeded = true;
            Steerable = true;

            await foreach (var evt in conversation.SendAsync(prompt, agentFiles, ct))
            {
                if (_breakLive)
                {
                    // A hint was added to the chat: later text starts a new bubble below it.
                    _breakLive = false;
                    current = await FinishLiveMessageAsync(project, thread, current);
                    await PersistAsync(project, thread, activity.Close());
                }

                switch (evt)
                {
                    case AgentTextDelta delta:
                        await PersistAsync(project, thread, activity.Close());
                        current ??= AddLiveMessage();
                        current.Text += delta.Text;
                        break;
                    case AgentMessage message:
                        await PersistAsync(project, thread, activity.Close());
                        current ??= AddLiveMessage();
                        current.Text = message.Text;
                        current.IsLive = false;
                        await PersistAsync(project, thread, current);
                        current = null;
                        break;
                    case AgentToolStarted tool:
                        toolsUsed.Add(tool.ToolName);
                        current = await FinishLiveMessageAsync(project, thread, current);
                        await PersistAsync(project, thread, activity.Handle(evt));
                        break;
                    case AgentToolCompleted done:
                        succeeded &= done.Success;
                        await PersistAsync(project, thread, activity.Handle(evt));
                        break;
                    case AgentError error:
                        succeeded = false;
                        current = await FinishLiveMessageAsync(project, thread, current);
                        await PersistAsync(project, thread, activity.Close());
                        await AddMessageAsync(project, thread, ChatRole.Error, error.Message);
                        break;
                    case AgentReasoningDelta or AgentReasoning or AgentIntent or AgentRetry or AgentToolProgress or AgentSubagentStarted or AgentSubagentCompleted:
                        current = await FinishLiveMessageAsync(project, thread, current);
                        await PersistAsync(project, thread, activity.Handle(evt));
                        if (evt is AgentIntent intent && !string.IsNullOrWhiteSpace(intent.Text))
                        {
                            SetStatus(() => intent.Text);
                        }

                        break;
                }
            }

            Steerable = false;
            current = await FinishLiveMessageAsync(project, thread, current);
            await PersistAsync(project, thread, activity.Close());
            activity.Finish();
            if (_skillReview?.OnTurnCompleted(toolsUsed, succeeded) == true)
            {
                await ReviewSkillsAsync(project, thread, conversation, ct);
            }

            SetStatus(ReadyText);
        }
        catch (OperationCanceledException)
        {
            current = await FinishLiveMessageAsync(project, SelectedThread, current);
            await PersistAsync(project, turnThread, activity.Close());
            activity.Finish();
            Status = Loc.T("Abgebrochen", "Cancelled");
        }
        catch (Exception ex)
        {
            current = await FinishLiveMessageAsync(project, SelectedThread, current);
            await PersistAsync(project, turnThread, activity.Close());
            activity.Finish();
            if (SelectedThread is not null)
            {
                await AddMessageAsync(project, SelectedThread, ChatRole.Error, ex.Message);
            }

            Status = Loc.T("Fehler: ", "Error: ") + ex.Message;
            await CloseConversationAsync();
        }
        finally
        {
            Steerable = false;
            if (_workspaceTurn is { } workspaceTurn)
            {
                _workspaceTurn = null;
                try
                {
                    await workspaceTurn.DisposeAsync();
                }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
                {
                    Status = Loc.T($"Arbeitsordner nicht vollständig aufgeräumt: {ex.Message}", $"Workspace cleanup incomplete: {ex.Message}");
                }
            }

            followUp = _queuedPrompt;
            _queuedPrompt = null;
            _turnCts.Dispose();
            _turnCts = null;
            IsBusy = false;
            await ReloadKnowledgeAsync(CancellationToken.None);
        }

        if (followUp is not null)
        {
            // Hints that could not be handed to the running turn go out as a normal message (or back into the box after Stop).
            Input = followUp;
            if (!ct.IsCancellationRequested)
            {
                await SendAsync();
            }
        }
    }

    private string? _queuedPrompt;
    private bool _breakLive;
    private bool _steerable;

    /// <summary>True while a hint typed into the box is handed to the running turn instead of starting a new one.</summary>
    public bool Steerable
    {
        get => _steerable;
        private set
        {
            if (SetProperty(ref _steerable, value))
            {
                OnPropertyChanged(nameof(CanSteer));
                SendCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool CanSteer => IsBusy && Steerable;

    /// <summary>Hands a hint to the running turn (Sparky sees it before its next step). Without a running turn it waits for the turn to end.</summary>
    private async Task SteerAsync(string text)
    {
        if (!Steerable || _conversation is not { } conversation || _turnTarget is not { } target)
        {
            return;
        }

        Input = string.Empty;
        var delivered = false;
        try
        {
            delivered = await conversation.SteerAsync(text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // handled below like "not delivered"
        }

        if (delivered)
        {
            _urlAccess?.NoteUserText(text);
            _intent?.Add(text);
            _breakLive = true;
            await AddMessageAsync(target.Project, target.Thread, ChatRole.User, text);
        }
        else
        {
            _queuedPrompt = _queuedPrompt is null ? text : _queuedPrompt + "\n" + text;
            Status = Loc.T("Hinweis merkt sich Sparky, sobald er fertig ist.", "Sparky will get your hint as soon as it is done.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        Loc.Changed -= OnLanguageChanged;
        await CloseConversationAsync();
    }

    private static string AutomaticModelName() => Loc.T("Automatisch", "Automatic");

    /// <summary>Re-evaluates everything that shows language-dependent text computed in code. Raised on the UI thread.</summary>
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(Greeting));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(ConnectionText));
        foreach (var message in Messages)
        {
            message.RefreshLabel();
        }

        ChatsSection.RefreshLabels();
        KnowledgeSection.RefreshLabels();
        if (Models.Count > 0 && Models[0].Id is null)
        {
            var wasAutomatic = SelectedModel?.Id is null;
            Models[0] = new AgentModel(null, AutomaticModelName());
            if (wasAutomatic)
            {
                SetProperty(ref _selectedModel, Models[0], nameof(SelectedModel));
            }
        }
    }

    private SynchronizationContext? _ui;
    private UrlAccess? _urlAccess;
    private (Project Project, ChatThread Thread)? _turnTarget;

    /// <summary>
    /// Called by the agent's tools (any thread) before a critical action: shows a card with Erlauben/Ablehnen,
    /// highlights the element and waits without time limit. Stop cancels the turn and with it the wait.
    /// </summary>
    public async Task<bool> ApproveAsync(ActionApprovalRequest request, CancellationToken ct = default) =>
        await ChooseAsync(request, ct) != ApprovalChoice.Deny;

    /// <summary>Like <see cref="ApproveAsync"/>; when the request offers it, the card also has an "always allow" button.</summary>
    public async Task<ApprovalChoice> ChooseAsync(ActionApprovalRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var decision = new TaskCompletionSource<ApprovalChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        var site = Uri.TryCreate(request.PageUrl, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host) ? Loc.T($" – auf {uri.Host}", $" – on {uri.Host}") : string.Empty;
        var text = Loc.T($"🔒 Sparky möchte {request.Action}{site}", $"🔒 Sparky wants to {request.Action}{site}");
        MessageViewModel? card = null;
        await OnUiAsync(async () =>
        {
            card = MessageViewModel.ForApproval(text, _clock.GetUtcNow(), decision, request.Details, request.AllowText, request.AlwaysText);
            Messages.Add(card);
            Status = Loc.T("Wartet auf deine Freigabe …", "Waiting for your approval …");
            await HighlightAsync(request.ElementRef);
        });

        // The tool's token may not follow Stop, so the turn's token cancels the wait as well.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _turnCts?.Token ?? CancellationToken.None);
        var ctToken = linked.Token;
        ApprovalChoice choice;
        try
        {
            using (ctToken.Register(() => decision.TrySetCanceled(ctToken)))
            {
                choice = await decision.Task;
            }
        }
        catch (OperationCanceledException)
        {
            await FinishApprovalAsync(card!, "Abgebrochen");
            throw;
        }

        await FinishApprovalAsync(card!, choice switch { ApprovalChoice.Always => "Immer erlaubt", ApprovalChoice.Once => "Erlaubt", _ => "Abgelehnt" });
        return choice;
    }

    /// <summary>
    /// Shows content only the user may see (display-only plugin results). Not saved in the chat history,
    /// so it is gone once the chat is reopened and never becomes part of the model's context.
    /// </summary>
    public Task ShowAsync(string source, string text, CancellationToken ct = default) => OnUiAsync(() =>
    {
        Messages.Add(new MessageViewModel(ChatRole.Assistant, Loc.T($"🔒 **{source}** – nur für dich sichtbar, wurde nicht an die KI übermittelt und wird nicht gespeichert.\n\n{text}", $"🔒 **{source}** – visible to you only, not sent to the AI and not saved.\n\n{text}"), _clock.GetUtcNow()));
        return Task.CompletedTask;
    });

    /// <summary>A knowledge entry or site skill the user can look at (raised when the user clicks "Anzeigen" on the chat line).</summary>
    public event EventHandler<KnowledgeEntry>? KnowledgeViewRequested;

    /// <summary>The chat line "knowledge saved" with Show/Undo. It is kept in the chat history.</summary>
    public async Task ShowKnowledgeAsync(KnowledgeNotice notice, CancellationToken ct = default)
    {
        MessageViewModel? line = null;
        await OnUiAsync(() =>
        {
            line = MessageViewModel.ForKnowledge(notice, _clock.GetUtcNow());
            BindNotice(line);
            Messages.Add(line);
            return Task.CompletedTask;
        });
        if (_turnTarget is { } target)
        {
            await _chats.AppendMessageAsync(target.Project.Id, target.Thread.Id, new ChatMessage(ChatRole.Knowledge, notice.Title, line!.Timestamp) { Notice = notice }, CancellationToken.None);
        }
    }

    private void BindNotice(MessageViewModel line)
    {
        if (line.Notice is not null)
        {
            line.BindNotice(() => RunSafeAsync(() => ShowNoticeAsync(line)), () => RunSafeAsync(() => UndoNoticeAsync(line)));
        }
    }

    private async Task ShowNoticeAsync(MessageViewModel line)
    {
        var notice = line.Notice!;
        KnowledgeEntry? entry = null;
        if (notice.Source == KnowledgeSource.Knowledge)
        {
            entry = await _knowledgeFactory.For(WorkProject.Id).ReadAsync(notice.Slug);
        }
        else if (_siteSkills?.Read(notice.Slug) is { } skill)
        {
            entry = new KnowledgeEntry(notice.Slug, notice.Title, [], skill.Description + "\n\n" + skill.Instructions, _clock.GetUtcNow());
        }

        if (entry is null)
        {
            Status = Loc.T("Der Eintrag existiert nicht mehr.", "The entry no longer exists.");
            return;
        }

        KnowledgeViewRequested?.Invoke(this, entry);
    }

    /// <summary>Puts back the version before the save and remembers that in the chat (a marker line, so it is also "undone" after a restart).</summary>
    private async Task UndoNoticeAsync(MessageViewModel line)
    {
        var notice = line.Notice!;
        if (line.IsUndone)
        {
            return;
        }

        var done = notice.Source == KnowledgeSource.Knowledge
            ? await _knowledgeFactory.For(WorkProject.Id).RevertAsync(notice.Slug, notice.PreviousVersion)
            : _siteSkills?.Revert(notice.Slug, notice.PreviousVersion) == true;
        if (!done)
        {
            Status = Loc.T("Rückgängig machen ist nicht möglich (die frühere Fassung fehlt oder der Eintrag enthält Skripte).", "Undo is not possible (the earlier version is missing or the entry contains scripts).");
            return;
        }

        line.IsUndone = true;
        if (notice.Source == KnowledgeSource.Knowledge)
        {
            await ReloadKnowledgeAsync(CancellationToken.None);
        }

        if (SelectedProject is { } project && SelectedThread is { } thread)
        {
            await _chats.AppendMessageAsync(project.Id, thread.Id, new ChatMessage(ChatRole.Knowledge, notice.Title, _clock.GetUtcNow()) { Notice = notice with { Undone = true } }, CancellationToken.None);
        }

        Status = Loc.T($"Rückgängig gemacht: „{notice.Title}“", $"Undone: “{notice.Title}”");
    }

    private async Task FinishApprovalAsync(MessageViewModel card, string outcome)
    {
        await OnUiAsync(async () =>
        {
            card.Outcome = outcome;
            SetStatus(WorkingText);
            await HighlightAsync(null);
        });
        if (_turnTarget is { } target)
        {
            await _chats.AppendMessageAsync(target.Project.Id, target.Thread.Id, new ChatMessage(ChatRole.Approval, card.Text + "\n" + outcome, card.Timestamp), CancellationToken.None);
        }
    }

    private async Task HighlightAsync(string? elementRef)
    {
        try
        {
            await _browser.HighlightAsync(elementRef);
        }
        catch (Exception)
        {
            // highlighting is a hint only
        }
    }

    private Task OnUiAsync(Func<Task> action)
    {
        var ui = _ui;
        if (ui is null || SynchronizationContext.Current == ui)
        {
            return action();
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Post(async _ =>
        {
            try
            {
                await action();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }, null);
        return done.Task;
    }

    /// <summary>
    /// Asks the agent to fold what it just learned into the site skills. Runs in the same conversation (it knows what happened),
    /// but its text answer is not shown; only actual skill updates appear as a chip. Failures never break the user's turn.
    /// </summary>
    private async Task ReviewSkillsAsync(Project project, ChatThread thread, IAgentConversation conversation, CancellationToken ct)
    {
        Status = Loc.T("Sparky ergänzt den Website-Skill …", "Sparky is extending the website skill …");
        _intent?.BeginTurn(null); // started by the app: no "remember" request of the user counts
        ActivityBlockViewModel? chips = null;
        try
        {
            await foreach (var evt in conversation.SendAsync(SkillReviewPolicy.ReviewPrompt, ct))
            {
                if (evt is AgentToolStarted { ToolName: "site_skill_update" })
                {
                    // All updates of one review share a single block.
                    var message = new ChatMessage(ChatRole.Tool, "Website-Skill aktualisiert", _clock.GetUtcNow()) { Success = true };
                    var step = ActivityStepViewModel.From(message);
                    if (chips is null)
                    {
                        chips = ActivityBlockViewModel.FromMessages([message]);
                        Messages.Add(MessageViewModel.ForActivity(chips, message.Timestamp));
                    }
                    else
                    {
                        chips.Steps.Add(step);
                    }

                    await _chats.AppendMessageAsync(project.Id, thread.Id, message, CancellationToken.None);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Status = Loc.T("Skill-Prüfung fehlgeschlagen: ", "Skill review failed: ") + ex.Message;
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

    private bool CanSend() => SelectedProject is not null && !IsArchive
        && (!string.IsNullOrWhiteSpace(Input) ? !IsBusy || Steerable : PendingAttachments.Count > 0 && !IsBusy);

    private async Task<IAgentConversation> EnsureConversationAsync(Project project, ChatThread thread, bool resume, CancellationToken ct)
    {
        var model = SelectedModel?.Id;
        var projectDirectory = _projects.GetProjectDirectory(project.Id);
        var directory = _workspaceTurn?.Path ?? projectDirectory;
        if (_conversation is not null && _conversation.ThreadId == thread.Id && _conversationModel == model && _conversationLanguage == Loc.Language
            && string.Equals(_conversationDirectory, directory, StringComparison.OrdinalIgnoreCase))
        {
            return _conversation;
        }

        await CloseConversationAsync();
        var knowledge = _knowledgeFactory.For(project.Id);
        var prompt = SystemPromptBuilder.Build(
            project,
            await _projects.GetInstructionsAsync(project.Id, ct),
            await knowledge.GetIndexMarkdownAsync(ct));
        var urls = new UrlAccess(directory, _settings);
        foreach (var earlier in Messages.Where(message => message.Role == ChatRole.User))
        {
            urls.NoteUserText(earlier.Text);
        }

        _urlAccess = urls;
        var intent = new UserIntent();
        _intent = intent;
        _conversation = await _agent.OpenAsync(
            new AgentConversationRequest(thread.Id, resume, prompt, directory, knowledge, _browser, this, model, this,
                _workspaceTurn is null ? null : new WorkspaceToolContext(GetWorkspaceTurn, ProposeWorkspaceAsync, ShowWorkspaceFileAsync, ShowWorkspacePathsAsync),
                projectDirectory, RequireResume: _workspaceTurn is not null && thread.Workspace is not null
                    && Messages.Any(message => message.Role == ChatRole.Assistant), Urls: urls, Intent: intent), ct);
        _conversationModel = model;
        _conversationLanguage = Loc.Language;
        _conversationDirectory = directory;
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
                Status = Loc.T("Warnung beim Schließen der Sitzung: ", "Warning while closing the session: ") + ex.Message;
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

        foreach (var entry in await _knowledgeFactory.For(WorkProject.Id).ListAsync(ct))
        {
            Knowledge.Add(entry);
        }
    }

    private MessageViewModel AddLiveMessage()
    {
        var vm = new MessageViewModel(ChatRole.Assistant, string.Empty, _clock.GetUtcNow()) { IsLive = true };
        Messages.Add(vm);
        return vm;
    }

    private async Task<MessageViewModel?> FinishLiveMessageAsync(Project project, ChatThread? thread, MessageViewModel? live)
    {
        if (live is null)
        {
            return null;
        }

        live.IsLive = false;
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

    private async Task PersistAsync(Project project, ChatThread? thread, IReadOnlyList<ChatMessage> messages)
    {
        if (thread is null)
        {
            return;
        }

        foreach (var message in messages)
        {
            await _chats.AppendMessageAsync(project.Id, thread.Id, message, CancellationToken.None);
        }
    }

    private async Task AddMessageAsync(Project project, ChatThread thread, ChatRole role, string text, IReadOnlyList<ChatAttachment>? attachments = null)
    {
        var message = new ChatMessage(role, text, _clock.GetUtcNow()) { Attachments = attachments is { Count: > 0 } ? attachments : null };
        Messages.Add(MessageViewModel.From(message, a => _chats.GetAttachmentPath(project.Id, thread.Id, a)));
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
            Status = Loc.T("Fehler: ", "Error: ") + ex.Message;
        }
    }
}
