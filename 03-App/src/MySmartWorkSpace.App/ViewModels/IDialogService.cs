using MySmartWorkSpace.Core.Persistence;

namespace MySmartWorkSpace.App.ViewModels;

public sealed record WorkspaceOption(string Label, string Path);
public sealed record WorkspaceSelection(int? OptionIndex, string? LinkedPath);

/// <summary>Confirmation dialogs; replaced by a fake in tests.</summary>
public interface IDialogService
{
    /// <summary>Shows a confirmation with a destructive primary button. Returns true if confirmed.</summary>
    bool ConfirmDelete(string title, string message);

    /// <summary>Shows a confirmation with a normal primary button. Returns true if confirmed.</summary>
    bool Confirm(string title, string message, string confirmText);

    WorkspaceSelection? PickWorkspace(IReadOnlyList<WorkspaceOption> options) => null;
    WorkspaceDeleteChoice ConfirmChatDeletion(string title, string message, IReadOnlyList<string> paths) =>
        ConfirmDelete(title, message) ? WorkspaceDeleteChoice.Keep : WorkspaceDeleteChoice.Cancel;
}

/// <summary>Used when no dialog service is given (tests, headless): confirms deletions, but never agrees to unencrypted credential storage.</summary>
internal sealed class AlwaysConfirm : IDialogService
{
    public bool ConfirmDelete(string title, string message) => true;

    public bool Confirm(string title, string message, string confirmText) => false;
}
