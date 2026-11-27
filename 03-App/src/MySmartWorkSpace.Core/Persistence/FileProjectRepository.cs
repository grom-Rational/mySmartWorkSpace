using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Persistence;

public sealed class FileProjectRepository(DataLayout layout, TimeProvider? clock = null) : IProjectRepository
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IReadOnlyList<Project>> ListAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(layout.ProjectsDirectory))
        {
            return [];
        }

        var result = new List<Project>();
        foreach (var dir in Directory.EnumerateDirectories(layout.ProjectsDirectory))
        {
            var project = await FileIo.ReadJsonAsync<Project>(Path.Combine(dir, "project.json"), ct).ConfigureAwait(false);
            if (project is not null)
            {
                result.Add(project);
            }
        }

        return result.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<Project> CreateAsync(string name, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var baseId = Slug.From(name, 40);
            var id = baseId;
            for (var i = 2; Directory.Exists(layout.Project(id)); i++)
            {
                id = $"{baseId}-{i}";
            }

            var project = new Project(id, name.Trim(), _clock.GetUtcNow());
            await FileIo.WriteJsonAtomicAsync(layout.ProjectFile(id), project, ct).ConfigureAwait(false);
            await FileIo.WriteAllTextAtomicAsync(layout.Instructions(id), string.Empty, ct).ConfigureAwait(false);
            Directory.CreateDirectory(layout.Memory(id));
            Directory.CreateDirectory(layout.Chats(id));
            Directory.CreateDirectory(layout.BrowserProfile(id));
            return project;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> GetInstructionsAsync(string projectId, CancellationToken ct = default)
    {
        var path = layout.Instructions(projectId);
        return File.Exists(path) ? await File.ReadAllTextAsync(path, ct).ConfigureAwait(false) : string.Empty;
    }

    public Task SaveInstructionsAsync(string projectId, string instructions, CancellationToken ct = default) =>
        FileIo.WriteAllTextAtomicAsync(layout.Instructions(projectId), instructions ?? string.Empty, ct);

    public string GetBrowserProfileDirectory(string projectId)
    {
        var dir = layout.BrowserProfile(projectId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string GetProjectDirectory(string projectId) => layout.Project(projectId);
}
