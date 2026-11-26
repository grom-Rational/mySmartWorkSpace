using System.ComponentModel;
using Microsoft.Copilot;
using Microsoft.Extensions.AI;

var runtime = RuntimeConnection.ForInProcess();
runtime.BaseDirectory = Path.GetFullPath("../data/copilot");
await using var client = new CopilotClient(new CopilotClientOptions { Mode = CopilotClientMode.Empty, Runtime = runtime });
await client.StartAsync();

var tool = CopilotTool.DefineTool(
    ([Description("Stichwort")] string keyword) => $"Wissenseintrag zu '{keyword}': Der Prototyp-Codename ist GROM-42.",
    toolOptions: new CopilotToolOptions { SkipPermission = true },
    factoryOptions: new AIFunctionFactoryOptions { Name = "search_knowledgebase", Description = "Durchsucht die Projekt-Knowledgebase." });

await using var session = await client.CreateSessionAsync(new CreateSessionOptions
{
    Tools = new SessionToolOptions { Definitions = [tool], AvailableTools = new ToolSet().AddBuiltIn(BuiltInTools.Isolated).AddCustom("search_knowledgebase") },
    Permissions = new SessionPermissionOptions { OnRequest = PermissionHandler.ApproveAll },
});

var done = new TaskCompletionSource();
session.On<SessionEvent>(evt =>
{
    switch (evt)
    {
        case ToolExecutionStartEvent t: Console.WriteLine($"[tool] {t.Data.ToolName}"); break;
        case AssistantMessageEvent m when !string.IsNullOrWhiteSpace(m.Data.Content): Console.WriteLine($"[assistant] {m.Data.Content}"); break;
        case SessionErrorEvent e: Console.WriteLine($"[error] {e.Data.Message}"); done.TrySetResult(); break;
        case SessionIdleEvent: done.TrySetResult(); break;
    }
});

await session.SendAsync(new MessageOptions { Prompt = "Nutze search_knowledgebase mit 'codename' und nenne mir den Codename." });
await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromMinutes(2)));
Console.WriteLine($"[session] {session.SessionId}");
