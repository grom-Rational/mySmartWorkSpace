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

    /// <summary>
    /// Saves an entry and records where it comes from (requested or approved, chat, time and a hash of the file, so a change made
    /// outside the app is noticed). Returns the version that was replaced, for "undo".
    /// </summary>
    async Task<KnowledgeSaveResult> SaveAsync(string title, IEnumerable<string> keywords, string content, KnowledgeOrigin origin, string? chatId, CancellationToken ct = default) =>
        new(await SaveAsync(title, keywords, content, ct).ConfigureAwait(false), null);

    /// <summary>Puts back the version with id <paramref name="previousVersion"/> (null: the entry was new, so it is removed). False if that is not possible.</summary>
    Task<bool> RevertAsync(string slug, string? previousVersion, CancellationToken ct = default) => Task.FromResult(false);
}

public interface IKnowledgeBaseFactory
{
    IKnowledgeBase For(string projectId);
}

/// <summary>Access to the learned site skills for the chat lines "site skill extended": show and undo.</summary>
public interface ISiteSkillStore
{
    /// <summary>Description and instructions of a stored skill; null if it does not exist.</summary>
    (string Description, string Instructions)? Read(string skillName);

    /// <summary>Puts back the instructions of <paramref name="version"/> (null: the skill was new and is removed). False if not possible.</summary>
    bool Revert(string skillName, string? version);
}
