using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.App.ViewModels;

public sealed class MessageViewModel(ChatRole role, string text, DateTimeOffset timestamp) : ObservableObject
{
    private string _text = text;

    public ChatRole Role { get; } = role;

    public DateTimeOffset Timestamp { get; } = timestamp;

    public string Text
    {
        get => _text;
        set => SetProperty(ref _text, value);
    }

    private bool _isLive;

    /// <summary>True while the answer is still being written (unfinished diagram blocks show a placeholder then).</summary>
    public bool IsLive
    {
        get => _isLive;
        set => SetProperty(ref _isLive, value);
    }

    public string RoleLabel => Role switch
    {
        ChatRole.User => Loc.T("Du", "You"),
        ChatRole.Assistant => "Sparky",
        ChatRole.Tool => Loc.T("Werkzeug", "Tool"),
        ChatRole.Approval => Loc.T("Freigabe", "Approval"),
        _ => Loc.T("Fehler", "Error"),
    };

    /// <summary>Set for <see cref="ChatRole.Tool"/> entries: the steps Sparky took.</summary>
    public ActivityBlockViewModel? Activity { get; private init; }

    /// <summary>Files attached to this message.</summary>
    public IReadOnlyList<AttachmentItem> Attachments { get; init; } = [];

    public bool HasAttachments => Attachments.Count > 0;
    public IReadOnlyList<WorkspacePathLink> WorkspacePaths { get; private init; } = [];

    public static MessageViewModel ForActivity(ActivityBlockViewModel block, DateTimeOffset timestamp) =>
        new(ChatRole.Tool, string.Empty, timestamp) { Activity = block };

    public void RefreshLabel()
    {
        OnPropertyChanged(nameof(RoleLabel));
        Activity?.RefreshLabels();
    }

    private TaskCompletionSource<ApprovalChoice>? _decision;
    private string? _outcome;
    private string? _allowText;
    private string? _alwaysText;

    /// <summary>Approval card waiting for Erlauben/Ablehnen (and, if offered, "Immer erlauben").</summary>
    public static MessageViewModel ForApproval(string text, DateTimeOffset timestamp, TaskCompletionSource<ApprovalChoice> decision, ApprovalDetails? details = null, string? allowText = null, string? alwaysText = null)
    {
        var vm = new MessageViewModel(ChatRole.Approval, text, timestamp) { _decision = decision, Details = details, _allowText = allowText, _alwaysText = alwaysText };
        vm.AllowCommand = new RelayCommand(() => decision.TrySetResult(ApprovalChoice.Once), () => vm.IsPending);
        vm.DenyCommand = new RelayCommand(() => decision.TrySetResult(ApprovalChoice.Deny), () => vm.IsPending);
        vm.AlwaysCommand = new RelayCommand(() => decision.TrySetResult(ApprovalChoice.Always), () => vm.IsPending);
        return vm;
    }

    /// <summary>Script approvals: summary, automatic checks and code shown in the card; null for plain cards.</summary>
    public ApprovalDetails? Details { get; private init; }

    public bool HasDetails => Details is not null;

    public bool HasSummary => !string.IsNullOrWhiteSpace(Details?.Summary);

    public bool HasCode => Details?.Code.Count > 0;

    /// <summary>Warnings found: the card opens the code and makes "Ablehnen" the default.</summary>
    public bool IsRisky => Details?.IsRisky == true;

    public string AllowLabel => _allowText ?? (IsRisky ? Loc.T("Trotzdem erlauben …", "Allow anyway …") : Loc.T("Erlauben", "Allow"));

    public bool HasAlways => _alwaysText is not null;

    public string? AlwaysLabel => _alwaysText;

    public string CodeHeader => Loc.T("Code ansehen", "View code");

    public string SummaryLabel => Loc.T("Zusammenfassung des Modells", "Model's summary");

    public string ChecksLabel => Loc.T("Automatische Prüfung der App", "App's automatic check");

    public RelayCommand? AllowCommand { get; private set; }

    public RelayCommand? DenyCommand { get; private set; }

    public RelayCommand? AlwaysCommand { get; private set; }

    public bool IsPending => _decision is not null && _outcome is null;

    /// <summary>"Erlaubt", "Immer erlaubt", "Abgelehnt" or "Abgebrochen" once decided; shown in the card.</summary>
    public string? Outcome
    {
        get => _outcome;
        set
        {
            if (SetProperty(ref _outcome, value))
            {
                OnPropertyChanged(nameof(IsPending));
                AllowCommand?.NotifyCanExecuteChanged();
                DenyCommand?.NotifyCanExecuteChanged();
                AlwaysCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Persisted cards store "text\nOutcome"; split them again for display.</summary>
    public static MessageViewModel From(ChatMessage message, Func<ChatAttachment, string>? resolveAttachment = null)
    {
        if (message.Role == ChatRole.Approval)
        {
            var lines = message.Text.Split('\n', 2);
            return new MessageViewModel(ChatRole.Approval, lines[0], message.Timestamp) { _outcome = lines.Length > 1 ? lines[1] : null };
        }

        if (message.Role == ChatRole.Tool)
        {
            return ForActivity(ActivityBlockViewModel.FromMessages([message]), message.Timestamp);
        }

        return new(message.Role, message.Text, message.Timestamp)
        {
            WorkspacePaths = message.WorkspacePaths ?? [],
            Attachments = message.Attachments is { Count: > 0 } stored && resolveAttachment is not null
                ? [.. stored.Select(a => AttachmentItem.FromStored(a, resolveAttachment(a), inline: message.Role == ChatRole.Assistant))]
                : [],
        };
    }

    /// <summary>Messages of a stored chat; consecutive tool steps become one folded activity block.</summary>
    public static IEnumerable<MessageViewModel> FromMessages(IEnumerable<ChatMessage> messages, Func<ChatAttachment, string>? resolveAttachment = null)
    {
        List<ChatMessage>? run = null;
        foreach (var message in messages)
        {
            if (message.Role == ChatRole.Tool)
            {
                (run ??= []).Add(message);
                continue;
            }

            if (run is not null)
            {
                yield return ForActivity(ActivityBlockViewModel.FromMessages(run), run[0].Timestamp);
                run = null;
            }

            yield return From(message, resolveAttachment);
        }

        if (run is not null)
        {
            yield return ForActivity(ActivityBlockViewModel.FromMessages(run), run[0].Timestamp);
        }
    }
}
