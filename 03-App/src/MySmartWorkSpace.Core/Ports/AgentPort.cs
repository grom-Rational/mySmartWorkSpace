namespace MySmartWorkSpace.Core.Ports;

public abstract record AgentEvent;

public sealed record AgentTextDelta(string Text) : AgentEvent;

public sealed record AgentMessage(string Text) : AgentEvent;

public sealed record AgentToolStarted(string ToolName, string? Arguments) : AgentEvent;

public sealed record AgentToolCompleted(string ToolName, bool Success) : AgentEvent;

public sealed record AgentError(string Message) : AgentEvent;

public sealed record AgentTurnCompleted : AgentEvent;

public sealed record AgentConversationRequest(
    string ThreadId,
    bool Resume,
    string SystemPrompt,
    string WorkingDirectory,
    IKnowledgeBase Knowledge,
    IBrowserPort Browser,
    IActionApproval? Approval = null,
    string? Model = null,
    IUserDisplay? Display = null);

/// <summary>A language model the signed-in account can use.</summary>
public sealed record AgentModel(string? Id, string Name);

/// <summary>Persisted user choices that survive restarts.</summary>
public interface IUserSettings
{
    /// <summary>Id of the chosen language model; null means the runtime default.</summary>
    string? Model { get; set; }

    /// <summary>Interface language: "de" (default) or "en".</summary>
    string Language { get => "de"; set { } }

    /// <summary>Appearance: "system" (default, follows Windows), "light" or "dark". Applied at the next start.</summary>
    string Theme { get => "system"; set { } }
}

/// <summary>Port to the LLM agent runtime (implemented with the Copilot SDK).</summary>
public interface IAgentPort
{
    Task<IAgentConversation> OpenAsync(AgentConversationRequest request, CancellationToken ct = default);

    /// <summary>Deletes the stored agent session of a thread (best effort).</summary>
    Task DeleteThreadAsync(string threadId, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>Checks login and Copilot access (never throws; failures become <see cref="AgentConnection.Error"/>).</summary>
    Task<AgentStatus> GetStatusAsync(CancellationToken ct = default) => Task.FromResult(new AgentStatus(AgentConnection.Ready));

    /// <summary>Language models available to the signed-in account (empty when unknown; never throws).</summary>
    Task<IReadOnlyList<AgentModel>> ListModelsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AgentModel>>([]);

    /// <summary>Starts a GitHub device-code login; <see cref="DeviceLogin.Completion"/> finishes once the user authorized.</summary>
    Task<DeviceLogin> BeginLoginAsync(CancellationToken ct = default) => throw new NotSupportedException("Login wird nicht unterstützt.");
}

public enum AgentConnection
{
    Ready,
    NotSignedIn,
    NoAccess,
    Error,
}

public sealed record AgentStatus(AgentConnection State, string? Login = null, string? Message = null);

public sealed record DeviceLogin(string UserCode, string VerificationUri, Task<AgentStatus> Completion);

public interface IAgentConversation : IAsyncDisposable
{
    string ThreadId { get; }

    /// <summary>Sends a user message and streams events until the turn is complete.</summary>
    IAsyncEnumerable<AgentEvent> SendAsync(string prompt, CancellationToken ct = default);
}
