using MySmartWorkSpace.Core.Domain;

namespace MySmartWorkSpace.Core.Ports;

public interface IProjectRepository
{
    Task<IReadOnlyList<Project>> ListAsync(CancellationToken ct = default);
    Task<Project> CreateAsync(string name, CancellationToken ct = default);
    Task<string> GetInstructionsAsync(string projectId, CancellationToken ct = default);
    Task SaveInstructionsAsync(string projectId, string instructions, CancellationToken ct = default);

    /// <summary>Folder for the persistent browser profile of the project.</summary>
    string GetBrowserProfileDirectory(string projectId);

    /// <summary>Root folder of the project (used as agent working directory).</summary>
    string GetProjectDirectory(string projectId);
}

public interface IChatRepository
{
    Task<IReadOnlyList<ChatThread>> ListThreadsAsync(string projectId, CancellationToken ct = default);
    Task<ChatThread> CreateThreadAsync(string projectId, string title, CancellationToken ct = default);
    Task RenameThreadAsync(string projectId, string threadId, string title, CancellationToken ct = default);
    Task SetPinnedAsync(string projectId, string threadId, bool pinned, CancellationToken ct = default);
    Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(string projectId, string threadId, CancellationToken ct = default);
    Task AppendMessageAsync(string projectId, string threadId, ChatMessage message, CancellationToken ct = default);

    /// <summary>Moves a thread to another project (archive/restore); messages and session id stay the same.</summary>
    Task<ChatThread> MoveThreadAsync(string fromProjectId, string threadId, string toProjectId, CancellationToken ct = default);

    /// <summary>Deletes a thread with all messages. Missing threads are ignored.</summary>
    Task DeleteThreadAsync(string projectId, string threadId, CancellationToken ct = default);

    /// <summary>Copies a file into the chat's attachments folder (the original may be deleted afterwards).</summary>
    Task<ChatAttachment> AddAttachmentAsync(string projectId, string threadId, string sourcePath, CancellationToken ct = default);
    Task<ChatAttachment> AddAttachmentAsync(string projectId, string threadId, string displayName, Stream source, CancellationToken ct = default);

    /// <summary>Full path of a stored attachment.</summary>
    string GetAttachmentPath(string projectId, string threadId, ChatAttachment attachment);
}

public interface IKnowledgeBase
{
    Task<IReadOnlyList<KnowledgeEntry>> ListAsync(CancellationToken ct = default);
    Task<IReadOnlyList<KnowledgeEntry>> SearchAsync(string query, int maxResults = 5, CancellationToken ct = default);
    Task<KnowledgeEntry?> ReadAsync(string slugOrTitle, CancellationToken ct = default);
    Task<KnowledgeEntry> SaveAsync(string title, IEnumerable<string> keywords, string content, CancellationToken ct = default);

    /// <summary>Removes an entry (moved to a trash folder, purged later). Returns false if it does not exist.</summary>
    Task<bool> DeleteAsync(string slug, CancellationToken ct = default);

    /// <summary>Markdown index (MEMORY.md) listing titles and keywords; injected into the system prompt.</summary>
    Task<string> GetIndexMarkdownAsync(CancellationToken ct = default);
}

public interface IKnowledgeBaseFactory
{
    IKnowledgeBase For(string projectId);
}
