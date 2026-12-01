using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Localization;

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

    public string RoleLabel => Role switch
    {
        ChatRole.User => Loc.T("Du", "You"),
        ChatRole.Assistant => "Sparky",
        ChatRole.Tool => Loc.T("Werkzeug", "Tool"),
        ChatRole.Approval => Loc.T("Freigabe", "Approval"),
        _ => Loc.T("Fehler", "Error"),
    };

    public void RefreshLabel() => OnPropertyChanged(nameof(RoleLabel));

    private TaskCompletionSource<bool>? _decision;
    private string? _outcome;

    /// <summary>Approval card waiting for Erlauben/Ablehnen.</summary>
    public static MessageViewModel ForApproval(string text, DateTimeOffset timestamp, TaskCompletionSource<bool> decision)
    {
        var vm = new MessageViewModel(ChatRole.Approval, text, timestamp) { _decision = decision };
        vm.AllowCommand = new RelayCommand(() => decision.TrySetResult(true), () => vm.IsPending);
        vm.DenyCommand = new RelayCommand(() => decision.TrySetResult(false), () => vm.IsPending);
        return vm;
    }

    public RelayCommand? AllowCommand { get; private set; }

    public RelayCommand? DenyCommand { get; private set; }

    public bool IsPending => _decision is not null && _outcome is null;

    /// <summary>"Erlaubt", "Abgelehnt" or "Abgebrochen" once decided; shown in the card.</summary>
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
            }
        }
    }

    /// <summary>Persisted cards store "text\nOutcome"; split them again for display.</summary>
    public static MessageViewModel From(ChatMessage message)
    {
        if (message.Role == ChatRole.Approval)
        {
            var lines = message.Text.Split('\n', 2);
            return new MessageViewModel(ChatRole.Approval, lines[0], message.Timestamp) { _outcome = lines.Length > 1 ? lines[1] : null };
        }

        return new(message.Role, message.Text, message.Timestamp);
    }
}
