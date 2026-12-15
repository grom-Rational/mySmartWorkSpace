using System.Text.Json.Serialization;

namespace MySmartWorkSpace.Core.Domain;

/// <summary>A workspace with its own chats, knowledge and browser profile (like a Claude Project).</summary>
public sealed record Project(string Id, string Name, DateTimeOffset CreatedAt);

/// <summary>A single conversation inside a project. The id doubles as the agent session id.</summary>
public sealed record ChatThread(string Id, string ProjectId, string Title, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, bool IsPinned = false)
{
    public ChatWorkspace? Workspace { get; init; }
    public string? OwnWorkspaceId { get; init; }
    public const int MaxPinned = 5;
}

public sealed record ChatWorkspace(string? ManagedId = null, string? LinkedPath = null, string? LegacyProjectId = null);

public enum ChatRole
{
    User,
    Assistant,
    Tool,
    Error,

    /// <summary>Approval card for a critical browser action (text holds the outcome once decided).</summary>
    Approval,

    /// <summary>One line "knowledge saved" with Show/Undo (the details are in <see cref="ChatMessage.Notice"/>).</summary>
    Knowledge,
}

/// <summary>
/// A persisted chat entry. The optional fields only exist for tool steps (<see cref="ChatRole.Tool"/>); old chats without them stay readable.
/// </summary>
public sealed record ChatMessage(ChatRole Role, string Text, DateTimeOffset Timestamp)
{
    /// <summary>Null for a normal tool call, <see cref="ActivityKinds.Subagent"/> for a sub-agent run.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Kind { get; init; }

    /// <summary>Full tool arguments (shortened to <see cref="ActivityLimits.StoredMax"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Arguments { get; init; }

    /// <summary>Tool result or error text (shortened to <see cref="ActivityLimits.StoredMax"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Result { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Success { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? DurationMs { get; init; }

    /// <summary>Nesting level; steps of a sub-agent are shown indented.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Depth { get; init; }

    /// <summary>Files attached by the user or displayed by Sparky; stored in the chat's attachments folder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ChatAttachment>? Attachments { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorkspacePathLink>? WorkspacePaths { get; init; }

    /// <summary>Set for <see cref="ChatRole.Knowledge"/> lines; a copy with <see cref="KnowledgeNotice.Undone"/> marks the earlier line (same id) as undone.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public KnowledgeNotice? Notice { get; init; }
}

public enum KnowledgeSource
{
    Knowledge,
    SiteSkill,
}

/// <summary>
/// What the chat line "knowledge saved" needs. <see cref="PreviousVersion"/> is the id of the version that was replaced (null: it was new).
/// <see cref="Origin"/> is "requested" (the user asked), "approved" (the user approved a card) or "learned" (site skill instructions).
/// </summary>
public sealed record KnowledgeNotice(string Id, KnowledgeSource Source, string Slug, string Title, string? PreviousVersion, string Origin, bool Undone = false);

public sealed record WorkspacePathLink(string Label, string Directory);

/// <summary>A stored attachment. <see cref="FileName"/> is the name inside the chat's attachments folder.</summary>
public sealed record ChatAttachment(string FileName, string DisplayName, string MimeType, long Size);

public static class ActivityKinds
{
    public const string Subagent = "subagent";
}

/// <summary>Size limits for what the activity view keeps.</summary>
public static class ActivityLimits
{
    /// <summary>Maximum characters of arguments/results written to the chat file.</summary>
    public const int StoredMax = 2000;

    /// <summary>Maximum characters of arguments/results kept for the live view.</summary>
    public const int LiveMax = 20000;

    public const string TruncatedSuffix = "… gekürzt";

    /// <summary>Cuts <paramref name="text"/> to <paramref name="max"/> characters and marks the cut; null stays null.</summary>
    public static string? Shorten(string? text, int max) =>
        text is null || text.Length <= max ? text : string.Concat(text.AsSpan(0, max), TruncatedSuffix);
}

/// <summary>Where a knowledge entry comes from: asked for by the user, approved on a card, saved before provenance existed, or changed outside the app.</summary>
public enum KnowledgeOrigin
{
    Legacy,
    Requested,
    Approved,
    Modified,
}

/// <summary>A persisted piece of knowledge (workflow, fact, preference). <see cref="Origin"/> is checked against the app's own record when it is read.</summary>
public sealed record KnowledgeEntry(string Slug, string Title, IReadOnlyList<string> Keywords, string Content, DateTimeOffset UpdatedAt)
{
    public KnowledgeOrigin Origin { get; init; } = KnowledgeOrigin.Legacy;

    public DateTimeOffset? SavedAt { get; init; }

    public string? ChatId { get; init; }
}

/// <summary>Result of a save: the stored entry and the id of the version it replaced (null if the entry was new).</summary>
public sealed record KnowledgeSaveResult(KnowledgeEntry Entry, string? PreviousVersion);
