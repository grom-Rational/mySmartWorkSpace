namespace Grom.Core.Persistence;

/// <summary>
/// Single source of truth for the on-disk layout:
/// <code>
/// {root}/projects/{projectId}/project.json
///                             instructions.md
///                             memory/MEMORY.md, memory/{slug}.md
///                             chats/{threadId}/thread.json, messages.jsonl
///                             browser-profile/
/// {root}/copilot/   (Copilot SDK session state)
/// </code>
/// </summary>
public sealed class DataLayout
{
    public DataLayout(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }

    public string ProjectsDirectory => Path.Combine(Root, "projects");

    public string CopilotDirectory => Path.Combine(Root, "copilot");

    /// <summary>Global script skills: {root}/skills/{name}/SKILL.md.</summary>
    public string SkillsDirectory => Path.Combine(Root, "skills");

    /// <summary>Project script skills (override global ones with the same name).</summary>
    public string ProjectSkills(string projectId) => Path.Combine(Project(projectId), "skills");

    public string Project(string projectId) => Path.Combine(ProjectsDirectory, Validate(projectId));

    public string ProjectFile(string projectId) => Path.Combine(Project(projectId), "project.json");

    public string Instructions(string projectId) => Path.Combine(Project(projectId), "instructions.md");

    public string Memory(string projectId) => Path.Combine(Project(projectId), "memory");

    public string Chats(string projectId) => Path.Combine(Project(projectId), "chats");

    public string Chat(string projectId, string threadId) => Path.Combine(Chats(projectId), Validate(threadId));

    public string BrowserProfile(string projectId) => Path.Combine(Project(projectId), "browser-profile");

    /// <summary>Default root: %GROM_DATA_DIR% or %LOCALAPPDATA%\Grom.</summary>
    public static DataLayout Default()
    {
        var overridden = Environment.GetEnvironmentVariable("GROM_DATA_DIR");
        var root = string.IsNullOrWhiteSpace(overridden)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grom")
            : overridden;
        return new DataLayout(root);
    }

    private static string Validate(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id is "." or ".." || id.Contains(".."))
        {
            throw new ArgumentException($"Invalid identifier '{id}'.", nameof(id));
        }

        return id;
    }
}
