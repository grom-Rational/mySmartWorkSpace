using CommunityToolkit.Mvvm.ComponentModel;
using MySmartWorkSpace.Core.Domain;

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
        ChatRole.User => "Du",
        ChatRole.Assistant => "Sparky",
        ChatRole.Tool => "Werkzeug",
        _ => "Fehler",
    };

    public static MessageViewModel From(ChatMessage message) => new(message.Role, message.Text, message.Timestamp);
}
