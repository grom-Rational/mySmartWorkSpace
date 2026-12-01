namespace MySmartWorkSpace.Core.Ports;

/// <summary>
/// Shows content to the user in the chat that must not reach the language model (e.g. HR data from a plugin tool).
/// The content is shown for the current session only and is not stored in the chat history.
/// </summary>
public interface IUserDisplay
{
    Task ShowAsync(string source, string text, CancellationToken ct = default);
}
