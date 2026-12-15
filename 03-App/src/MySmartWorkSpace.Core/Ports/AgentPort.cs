namespace MySmartWorkSpace.Core.Ports;

public abstract record AgentEvent;

public sealed record AgentTextDelta(string Text) : AgentEvent;

public sealed record AgentMessage(string Text) : AgentEvent;

public sealed record AgentToolStarted(string ToolName, string? Arguments, string? CallId = null, int Depth = 0) : AgentEvent;

/// <summary><paramref name="Result"/> holds the result or the error text (shortened to <see cref="Domain.ActivityLimits.LiveMax"/>).</summary>
public sealed record AgentToolCompleted(string ToolName, bool Success, string? CallId = null, string? Result = null) : AgentEvent;

/// <summary>A piece of the model's thinking; pieces with the same <paramref name="Id"/> belong together.</summary>
public sealed record AgentReasoningDelta(string Id, string Text) : AgentEvent;

/// <summary>The complete thought of <paramref name="Id"/> (replaces what the deltas built up).</summary>
public sealed record AgentReasoning(string Id, string Text) : AgentEvent;

/// <summary>What the agent says it is about to do (short status phrase).</summary>
public sealed record AgentIntent(string Text) : AgentEvent;

/// <summary>Progress message of a running tool.</summary>
public sealed record AgentToolProgress(string CallId, string Text) : AgentEvent;

/// <summary>The model call is being repeated (e.g. after a rate limit or a transient error).</summary>
public sealed record AgentRetry(string Reason) : AgentEvent;

public sealed record AgentSubagentStarted(string CallId, string Name) : AgentEvent;

public sealed record AgentSubagentCompleted(string CallId, string Name, bool Success, string? Error = null) : AgentEvent;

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
    IUserDisplay? Display = null,
    Skills.WorkspaceToolContext? Workspace = null,
    string? ProjectDirectory = null,
    bool RequireResume = false,
    UrlAccess? Urls = null,
    UserIntent? Intent = null);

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

    /// <summary>Sections of the sidebar the user collapsed (<see cref="SidebarSections"/> ids).</summary>
    IReadOnlySet<string> CollapsedSections { get => new HashSet<string>(); set { } }

    double ChatZoom { get => 1; set { } }

    double PluginZoom { get => 1; set { } }

    double BrowserZoom { get => 1; set { } }

    /// <summary>Hosts the user allowed for the agent with "Immer erlauben" (the host and all its subdomains), without "www.".</summary>
    IReadOnlyList<string> TrustedHosts => [];

    /// <summary>Adds a host to <see cref="TrustedHosts"/>; false if it cannot be stored.</summary>
    bool TrustHost(string host) => false;

    void UntrustHost(string host) { }
}

/// <summary>Ids of the collapsible sidebar sections.</summary>
public static class SidebarSections
{
    public const string Plugins = "plugins";
    public const string Chats = "chats";
    public const string Knowledge = "knowledge";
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

    /// <summary>
    /// Starts a GitHub device-code login; <see cref="DeviceLogin.Completion"/> finishes once the user authorized.
    /// Without a system credential store the runtime asks <paramref name="confirmPlaintextStorage"/> whether the
    /// credential may be saved unencrypted in the app's data folder; without a callback it is not saved.
    /// </summary>
    Task<DeviceLogin> BeginLoginAsync(CancellationToken ct = default, Func<Task<bool>>? confirmPlaintextStorage = null) => throw new NotSupportedException("Login wird nicht unterstützt.");
}

public enum AgentConnection
{
    Ready,
    NotSignedIn,
    NoAccess,
    Error,
}

public sealed record AgentStatus(AgentConnection State, string? Login = null, string? Message = null);

/// <summary>A file sent along with a message (full path on disk).</summary>
public sealed record AgentAttachment(string Path, string DisplayName, string MimeType);

public sealed record DeviceLogin(string UserCode, string VerificationUri, Task<AgentStatus> Completion);

public interface IAgentConversation : IAsyncDisposable
{
    string ThreadId { get; }

    /// <summary>Sends a user message and streams events until the turn is complete.</summary>
    IAsyncEnumerable<AgentEvent> SendAsync(string prompt, CancellationToken ct = default);

    /// <summary>Sends a user message with attached files (images, PDFs, text) the model reads itself (spec 9.5).</summary>
    IAsyncEnumerable<AgentEvent> SendAsync(string prompt, IReadOnlyList<AgentAttachment> attachments, CancellationToken ct = default) =>
        attachments is null || attachments.Count == 0
            ? SendAsync(prompt, ct)
            : throw new NotSupportedException("This agent does not support attachments.");

    /// <summary>
    /// Hands a hint to the turn that is running right now, without stopping it.
    /// Returns false when no turn is running (or steering is unsupported); the caller then sends it as a normal message.
    /// </summary>
    Task<bool> SteerAsync(string text, CancellationToken ct = default) => Task.FromResult(false);
}
