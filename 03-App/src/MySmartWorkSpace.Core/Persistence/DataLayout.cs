namespace MySmartWorkSpace.Core.Persistence;

/// <summary>
/// Single source of truth for the on-disk layout:
/// <code>
/// {root}/projects/{projectId}/project.json
///                             instructions.md
///                             memory/MEMORY.md, memory/{slug}.md
///                             chats/{threadId}/thread.json, messages.jsonl, attachments/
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

    public string WorkspacesDirectory => Path.Combine(Root, "workspaces");

    public string Workspace(string id) => Path.Combine(WorkspacesDirectory, Validate(id));

    public string CopilotDirectory => Path.Combine(Root, "copilot");

    public string SettingsFile => Path.Combine(Root, "settings.json");

    /// <summary>Plugins: {root}/plugins/{pluginId}/plugin.json + DLLs (copied in by the user, loaded at app start).</summary>
    public string PluginsDirectory => Path.Combine(Root, "plugins");

    /// <summary>Own data of a plugin (the plugin folder itself stays read-only): {root}/plugin-data/{pluginId}.</summary>
    public string PluginData(string pluginId) => Path.Combine(Root, "plugin-data", Validate(pluginId));

    /// <summary>Plugins switched off by the user ({ "disabled": [ids] }).</summary>
    public string PluginSettingsFile => Path.Combine(Root, "plugins.json");

    /// <summary>Host log of plugin loading and plugin messages.</summary>
    public string PluginLogFile => Path.Combine(Root, "plugins.log");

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

    /// <summary>Copies of the files the user attached in a chat: chats/{threadId}/attachments/.</summary>
    public string ChatAttachments(string projectId, string threadId) => Path.Combine(Chat(projectId, threadId), "attachments");

    public string BrowserProfile(string projectId) => Path.Combine(Project(projectId), "browser-profile");

    public const string AppFolderName = "mySmartWorkSpace";
    private const string LegacyFolderName = "Grom";

    /// <summary>Default root: %MYSMARTWORKSPACE_DATA_DIR% or %LOCALAPPDATA%\mySmartWorkSpace (data of the former name is moved over once).</summary>
    public static DataLayout Default()
    {
        var overridden = Environment.GetEnvironmentVariable("MYSMARTWORKSPACE_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            return new DataLayout(overridden);
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new DataLayout(MigrateLegacy(Path.Combine(local, AppFolderName), Path.Combine(local, LegacyFolderName)));
    }

    /// <summary>
    /// Moves the data folder of the former app name to <paramref name="root"/> if only the old one exists.
    /// If the move fails (e.g. files locked), the old folder keeps being used, so no data is ever lost.
    /// </summary>
    public static string MigrateLegacy(string root, string legacyRoot)
    {
        if (Directory.Exists(root) || !Directory.Exists(legacyRoot))
        {
            return root;
        }

        try
        {
            Directory.Move(legacyRoot, root);
            return root;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return legacyRoot;
        }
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
