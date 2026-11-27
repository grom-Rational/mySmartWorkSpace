namespace MySmartWorkSpace.App.ViewModels;

/// <summary>Confirmation dialogs; replaced by a fake in tests.</summary>
public interface IDialogService
{
    /// <summary>Shows a confirmation with a destructive primary button. Returns true if confirmed.</summary>
    bool ConfirmDelete(string title, string message);
}

/// <summary>Used when no dialog service is given (tests, headless): always confirms.</summary>
internal sealed class AlwaysConfirm : IDialogService
{
    public bool ConfirmDelete(string title, string message) => true;
}
