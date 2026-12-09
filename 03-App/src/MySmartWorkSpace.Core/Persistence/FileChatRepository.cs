using System.Text.Json;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Persistence;

/// <summary>Stores each thread as thread.json (metadata) plus messages.jsonl (append-only transcript).</summary>
public sealed class FileChatRepository(DataLayout layout, TimeProvider? clock = null) : IChatRepository
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IReadOnlyList<ChatThread>> ListThreadsAsync(string projectId, CancellationToken ct = default)
    {
        var chats = layout.Chats(projectId);
        if (!Directory.Exists(chats))
        {
            return [];
        }

        var result = new List<ChatThread>();
        foreach (var dir in Directory.EnumerateDirectories(chats))
        {
            ChatThread? thread;
            try
            {
                thread = await FileIo.ReadJsonAsync<ChatThread>(Path.Combine(dir, "thread.json"), ct).ConfigureAwait(false);
            }
            catch (System.Text.Json.JsonException)
            {
                // A corrupt thread file must not take down the whole project.
                continue;
            }

            if (thread is not null)
            {
                result.Add(thread);
            }
        }

        return result.OrderByDescending(t => t.IsPinned).ThenByDescending(t => t.UpdatedAt).ToList();
    }

    public async Task<ChatThread> CreateThreadAsync(string projectId, string title, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow();
        var id = Guid.NewGuid().ToString();
        var thread = new ChatThread(id, projectId, string.IsNullOrWhiteSpace(title) ? "Neuer Chat" : title.Trim(), now, now)
        {
            Workspace = new ChatWorkspace(ManagedId: id),
            OwnWorkspaceId = id,
        };
        await FileIo.WriteJsonAtomicAsync(ThreadFile(projectId, thread.Id), thread, ct).ConfigureAwait(false);
        return thread;
    }

    public async Task RenameThreadAsync(string projectId, string threadId, string title, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        await UpdateThreadAsync(projectId, threadId, t => t with { Title = title.Trim() }, ct).ConfigureAwait(false);
    }

    public async Task SetPinnedAsync(string projectId, string threadId, bool pinned, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var path = ThreadFile(projectId, threadId);
            var thread = await FileIo.ReadJsonAsync<ChatThread>(path, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Thread '{threadId}' does not exist in project '{projectId}'.");
            if (pinned && !thread.IsPinned && (await ListThreadsAsync(projectId, ct).ConfigureAwait(false)).Count(item => item.IsPinned) >= ChatThread.MaxPinned)
            {
                throw new InvalidOperationException("Es können höchstens fünf Chats angepinnt werden.");
            }

            await FileIo.WriteJsonAtomicAsync(path, thread with { IsPinned = pinned }, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(string projectId, string threadId, CancellationToken ct = default)
    {
        var path = MessagesFile(projectId, threadId);
        if (!File.Exists(path))
        {
            return [];
        }

        var result = new List<ChatMessage>();
        foreach (var line in await File.ReadAllLinesAsync(path, ct).ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var message = JsonSerializer.Deserialize<ChatMessage>(line, FileIo.JsonLine);
                if (message is not null)
                {
                    result.Add(message);
                }
            }
            catch (JsonException)
            {
                // A torn last line (crash during append) must not make the whole chat unreadable.
            }
        }

        return result;
    }

    public async Task AppendMessageAsync(string projectId, string threadId, ChatMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await FileIo.AppendLineAsync(MessagesFile(projectId, threadId), JsonSerializer.Serialize(message, FileIo.JsonLine), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        await UpdateThreadAsync(projectId, threadId, t => t with { UpdatedAt = _clock.GetUtcNow() }, ct).ConfigureAwait(false);
    }

    public async Task<ChatThread> MoveThreadAsync(string fromProjectId, string threadId, string toProjectId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var source = layout.Chat(fromProjectId, threadId);
            var target = layout.Chat(toProjectId, threadId);
            var thread = await FileIo.ReadJsonAsync<ChatThread>(Path.Combine(source, "thread.json"), ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Thread '{threadId}' does not exist in project '{fromProjectId}'.");
            if (Directory.Exists(target))
            {
                throw new InvalidOperationException($"Thread '{threadId}' already exists in project '{toProjectId}'.");
            }

            Directory.CreateDirectory(layout.Chats(toProjectId));
            Directory.Move(source, target);
            var moved = thread with
            {
                ProjectId = toProjectId,
                IsPinned = false,
                Workspace = thread.Workspace ?? new ChatWorkspace(LegacyProjectId: fromProjectId),
            };
            await FileIo.WriteJsonAtomicAsync(Path.Combine(target, "thread.json"), moved, ct).ConfigureAwait(false);
            return moved;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteThreadAsync(string projectId, string threadId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var dir = layout.Chat(projectId, threadId);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ChatThread> SetWorkspaceAsync(ChatThread thread, ChatWorkspace workspace, string? ownWorkspaceId, CancellationToken ct = default)
    {
        ChatThread? updated = null;
        await UpdateThreadAsync(thread.ProjectId, thread.Id, current =>
            updated = current with { Workspace = workspace, OwnWorkspaceId = ownWorkspaceId }, ct).ConfigureAwait(false);
        return updated!;
    }

    public async Task<IReadOnlyList<ChatThread>> ReadWorkspaceReferencesAsync(CancellationToken ct = default)
    {
        var threads = new List<ChatThread>();
        foreach (var project in Directory.EnumerateDirectories(layout.ProjectsDirectory))
        {
            var chats = Path.Combine(project, "chats");
            if (!ChatWorkspaceService.CheckTreePath(chats, allowMissing: true))
            {
                continue;
            }

            foreach (var chat in Directory.EnumerateDirectories(chats))
            {
                ChatWorkspaceService.CheckTreePath(chat);
                var thread = await FileIo.ReadJsonAsync<ChatThread>(Path.Combine(chat, "thread.json"), ct).ConfigureAwait(false);
                if (thread is not null)
                {
                    threads.Add(thread);
                }
            }
        }

        return threads;
    }

    public async Task<ChatAttachment> AddAttachmentAsync(string projectId, string threadId, string sourcePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        await using var source = File.OpenRead(sourcePath);
        return await AddAttachmentAsync(projectId, threadId, Path.GetFileName(sourcePath), source, ct).ConfigureAwait(false);
    }

    public async Task<ChatAttachment> AddAttachmentAsync(string projectId, string threadId, string displayName, Stream source, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(displayName) || displayName != Path.GetFileName(displayName))
        {
            throw new ArgumentException("Expected an attachment file name.", nameof(displayName));
        }

        var mime = AttachmentPolicy.MimeTypeFor(displayName)
            ?? throw new InvalidOperationException($"File type not supported: {displayName}");
        var dir = layout.ChatAttachments(projectId, threadId);
        Directory.CreateDirectory(dir);
        var safe = string.Concat(displayName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var target = Path.Combine(dir, safe);
        for (var i = 2; File.Exists(target); i++)
        {
            target = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(safe)} ({i}){Path.GetExtension(safe)}");
        }

        var copy = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        long size;
        try
        {
            await using (copy.ConfigureAwait(false))
            {
                await source.CopyToAsync(copy, ct).ConfigureAwait(false);
                size = copy.Position;
            }
        }
        catch
        {
            File.Delete(target);
            throw;
        }

        return new ChatAttachment(Path.GetFileName(target), displayName, mime, size);
    }

    public string GetAttachmentPath(string projectId, string threadId, ChatAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        return Path.Combine(layout.ChatAttachments(projectId, threadId), Path.GetFileName(attachment.FileName));
    }

    private async Task UpdateThreadAsync(string projectId, string threadId, Func<ChatThread, ChatThread> update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var path = ThreadFile(projectId, threadId);
            var thread = await FileIo.ReadJsonAsync<ChatThread>(path, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Thread '{threadId}' does not exist in project '{projectId}'.");
            await FileIo.WriteJsonAtomicAsync(path, update(thread), ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private string ThreadFile(string projectId, string threadId) => Path.Combine(layout.Chat(projectId, threadId), "thread.json");

    private string MessagesFile(string projectId, string threadId) => Path.Combine(layout.Chat(projectId, threadId), "messages.jsonl");
}
