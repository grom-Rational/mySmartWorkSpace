namespace MySmartWorkSpace.Core.Domain;

/// <summary>A workspace with its own chats, knowledge and browser profile (like a Claude Project).</summary>
public sealed record Project(string Id, string Name, DateTimeOffset CreatedAt);

/// <summary>A single conversation inside a project. The id doubles as the agent session id.</summary>
public sealed record ChatThread(string Id, string ProjectId, string Title, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public enum ChatRole
{
    User,
    Assistant,
    Tool,
    Error,

    /// <summary>Approval card for a critical browser action (text holds the outcome once decided).</summary>
    Approval,
}

public sealed record ChatMessage(ChatRole Role, string Text, DateTimeOffset Timestamp);

/// <summary>A persisted piece of knowledge (workflow, fact, preference).</summary>
public sealed record KnowledgeEntry(string Slug, string Title, IReadOnlyList<string> Keywords, string Content, DateTimeOffset UpdatedAt);
