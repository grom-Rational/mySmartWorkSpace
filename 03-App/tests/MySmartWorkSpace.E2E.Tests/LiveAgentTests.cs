using System.Text;
using MySmartWorkSpace.Copilot;
using MySmartWorkSpace.Core.Agent;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.E2E.Tests;

/// <summary>
/// Live tests against the real Copilot runtime (uses the logged-in GitHub account and consumes requests).
/// Run only these: dotnet test --filter Category=Live ; skip them: --filter Category!=Live
/// The live tests are split into several classes (LiveAgentTests, LiveBrowserAgentTests, LiveSiteSkillTests) so that the
/// slow model round trips run next to each other; every test has its own temp folder, profile and Copilot state.
/// </summary>
[Trait("Category", "Live")]
public sealed class LiveAgentTests : IDisposable
{
    internal static readonly Project TestProject = new("e2e", "E2E-Test", DateTimeOffset.UnixEpoch);
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Agent_ResumesSameHistoryWithNewWorkspace()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        var layout = new DataLayout(Path.Combine(_dir.Path, "data"));
        var chats = new FileChatRepository(layout);
        var workspaces = new ChatWorkspaceService(layout, chats);
        var thread = await chats.CreateThreadAsync("e2e", "Workspace resume");
        var second = Directory.CreateDirectory(Path.Combine(_dir.Path, "second")).FullName;
        const string marker = "ATLAS-NEBEL-714";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var system = SystemPromptBuilder.Build(TestProject, "", await kb.GetIndexMarkdownAsync(ct));
        await using (var turn = await workspaces.BeginAsync(thread, ct))
        await using (var conversation = await agent.OpenAsync(Request(turn, resume: false), ct))
        {
            Assert.Contains("OK", await ReplyAsync(conversation, $"Merke dir exakt dieses Kennwort für meine nächste Nachricht: {marker}. Antworte jetzt nur OK."));
        }

        thread = await workspaces.ChangeAsync(thread, workspaces.Link(second), thread.OwnWorkspaceId, ct);
        await using (var turn = await workspaces.BeginAsync(thread, ct))
        await using (var conversation = await agent.OpenAsync(Request(turn, resume: true), ct))
        {
            var reply = await ReplyAsync(conversation, "Rufe workspace_info auf und gib den vollständigen Arbeitsordner und mein vorheriges Kennwort wieder.");
            Assert.Contains(marker, reply);
            Assert.Contains("second", reply, StringComparison.OrdinalIgnoreCase);
        }

        AgentConversationRequest Request(ChatWorkspaceService.Turn turn, bool resume) => new(
            thread.Id, resume, system, turn.Path, kb, new NoBrowser(),
            Workspace: new(() => turn, (_, _) => throw new InvalidOperationException()), RequireResume: resume);

        async Task<string> ReplyAsync(IAgentConversation conversation, string prompt)
        {
            var answer = new StringBuilder();
            await foreach (var evt in conversation.SendAsync(prompt, ct))
            {
                if (evt is AgentError error) throw new InvalidOperationException(error.Message);
                if (evt is AgentMessage message) answer.AppendLine(message.Text);
            }

            return answer.ToString();
        }
    }

    [Fact]
    public async Task Agent_ReportsReadyStatus_WithLogin()
    {
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var status = await agent.GetStatusAsync();
        Assert.True(status.State == AgentConnection.Ready, $"{status.State}: {status.Message}");
        Assert.False(string.IsNullOrWhiteSpace(status.Login));
    }

    /// <summary>Regression: the login helper session must be accepted by the runtime (Empty mode needs an explicit tool set).</summary>
    [Fact]
    public async Task Agent_BeginLogin_ReturnsDeviceCode_AndEnablesPlaintextStorageAfterConsent()
    {
        var copilotDir = Path.Combine(_dir.Path, "copilot");
        await using var agent = new CopilotAgent(copilotDir);
        var login = await agent.BeginLoginAsync(confirmPlaintextStorage: () => Task.FromResult(true));
        Assert.False(string.IsNullOrWhiteSpace(login.UserCode));
        Assert.StartsWith("https://", login.VerificationUri, StringComparison.Ordinal);
        Assert.Contains("\"storeTokenPlaintext\": true", File.ReadAllText(Path.Combine(copilotDir, "settings.json")));
    }

    [Fact]
    public async Task Agent_BeginLogin_WithoutConsent_FailsAndStoresNothing()
    {
        var copilotDir = Path.Combine(_dir.Path, "copilot");
        await using var agent = new CopilotAgent(copilotDir);
        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.BeginLoginAsync(confirmPlaintextStorage: () => Task.FromResult(false)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.BeginLoginAsync());
        Assert.False(File.Exists(Path.Combine(copilotDir, "settings.json")));
    }

    [Fact]
    public async Task Agent_UsesKnowledgeBase_ToAnswer()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        await kb.SaveAsync("Projekt-Codename", ["codename", "projekt"], "Der geheime Codename des Projekts lautet NACHTFALKE-7.");

        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var (answer, tools) = await AskAsync(agent, kb, new NoBrowser(), Guid.NewGuid().ToString(), resume: false,
            "Wie lautet der Codename des Projekts? Schau in der Wissensbasis nach.");

        Assert.Contains(tools, t => t.StartsWith("knowledge_", StringComparison.Ordinal));
        Assert.Contains("NACHTFALKE-7", answer);
    }

    [Fact]
    public async Task Agent_SavesKnowledge_WhenUserAsks()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));

        var (_, tools) = await AskAsync(agent, kb, new NoBrowser(), Guid.NewGuid().ToString(), resume: false,
            "/remember Unser Teammeeting ist jeden Dienstag um 9:30 Uhr in Raum Merkur.");

        Assert.Contains("knowledge_save", tools);
        var entries = await kb.ListAsync();
        Assert.NotEmpty(entries);
        Assert.Contains(entries, e => e.Content.Contains("Merkur", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A hint sent while a turn runs reaches that same turn (no stop, no new turn) and changes what the agent does.</summary>
    [Fact]
    public async Task Agent_Steering_DuringRunningTurn_IsDeliveredToTheSameTurn()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var system = SystemPromptBuilder.Build(TestProject, string.Empty, await kb.GetIndexMarkdownAsync());
        await using var conversation = await agent.OpenAsync(new AgentConversationRequest(Guid.NewGuid().ToString(), false, system, Path.GetTempPath(), kb, new NoBrowser()));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));

        var toolCalls = 0;
        var steered = false;
        var turns = 0;
        var answer = new StringBuilder();
        await foreach (var evt in conversation.SendAsync(
            "Rufe nacheinander (nie parallel) 30 Mal das Werkzeug knowledge_search auf, jeweils mit der Zahl 1 bis 30 als Suchbegriff. Antworte erst am Ende.", timeout.Token))
        {
            switch (evt)
            {
                case AgentToolStarted:
                    toolCalls++;
                    if (!steered)
                    {
                        steered = await conversation.SteerAsync("Neue Anweisung: Rufe das Werkzeug nicht mehr auf. Antworte jetzt sofort nur mit dem Wort LENKUNG-OK.", timeout.Token);
                    }

                    break;
                case AgentMessage message:
                    answer.AppendLine(message.Text);
                    break;
                case AgentTurnCompleted:
                    turns++;
                    break;
            }
        }

        Assert.True(steered, "The hint must be accepted while the turn is running.");
        Assert.Equal(1, turns);
        Assert.True(toolCalls < 30, $"The agent should stop calling the tool after the hint, but called it {toolCalls} times.");
        Assert.Contains("LENKUNG-OK", answer.ToString());
    }

    [Fact]
    public async Task Agent_Steering_WithoutRunningTurn_IsNotDelivered()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var system = SystemPromptBuilder.Build(TestProject, string.Empty, await kb.GetIndexMarkdownAsync());
        await using var conversation = await agent.OpenAsync(new AgentConversationRequest(Guid.NewGuid().ToString(), false, system, Path.GetTempPath(), kb, new NoBrowser()));

        Assert.False(await conversation.SteerAsync("Hallo"));
    }

    /// <summary>Spec 9.5: a file attached to the message reaches the model.</summary>
    [Fact]
    public async Task Agent_ReadsAttachedFile()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        var file = Path.Combine(_dir.Path, "notiz.txt");
        await File.WriteAllTextAsync(file, "Die Losung fuer heute lautet SILBERMOEWE-42.");
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var system = SystemPromptBuilder.Build(TestProject, string.Empty, await kb.GetIndexMarkdownAsync());
        await using var conversation = await agent.OpenAsync(new AgentConversationRequest(Guid.NewGuid().ToString(), false, system, Path.GetTempPath(), kb, new NoBrowser()));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));

        var answer = new StringBuilder();
        await foreach (var evt in conversation.SendAsync("Wie lautet die Losung in der angehängten Datei?",
            [new AgentAttachment(file, "notiz.txt", "text/plain")], timeout.Token))
        {
            if (evt is AgentMessage message)
            {
                answer.AppendLine(message.Text);
            }
        }

        Assert.Contains("SILBERMOEWE-42", answer.ToString());
    }

    /// <summary>Spec 9.5: an attached image reaches the model (vision).</summary>
    [Fact]
    public async Task Agent_ReadsAttachedImage()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        var file = Path.Combine(_dir.Path, "bild.png");
        using (var bmp = new System.Drawing.Bitmap(600, 150))
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        using (var font = new System.Drawing.Font("Arial", 40, System.Drawing.FontStyle.Bold))
        {
            g.Clear(System.Drawing.Color.White);
            g.DrawString("KRANICH 77", font, System.Drawing.Brushes.Black, 20, 40);
            bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }

        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var system = SystemPromptBuilder.Build(TestProject, string.Empty, await kb.GetIndexMarkdownAsync());
        await using var conversation = await agent.OpenAsync(new AgentConversationRequest(Guid.NewGuid().ToString(), false, system, Path.GetTempPath(), kb, new NoBrowser()));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));

        var answer = new StringBuilder();
        await foreach (var evt in conversation.SendAsync("Welcher Text steht auf dem angehängten Bild? Antworte nur mit dem Text.",
            [new AgentAttachment(file, "bild.png", "image/png")], timeout.Token))
        {
            if (evt is AgentMessage message)
            {
                answer.AppendLine(message.Text);
            }
        }

        Assert.Contains("KRANICH", answer.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Agent_ListsModels_AndResumesConversationWithOtherModel()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"));
        var models = await agent.ListModelsAsync();
        Assert.True(models.Count >= 2, "need at least two models");
        var threadId = Guid.NewGuid().ToString();

        await AskAsync(agent, kb, new NoBrowser(), threadId, resume: false,
            "Merke dir für dieses Gespräch: Mein Lieblingstier ist der Kolibri. Antworte nur mit OK.", model: models[0].Id);
        var (answer, _) = await AskAsync(agent, kb, new NoBrowser(), threadId, resume: true,
            "Was ist mein Lieblingstier? Antworte mit einem Wort.", model: models[1].Id);

        Assert.Contains("Kolibri", answer, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Conversation_IsResumedAfterRestart()
    {
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        var copilotDir = Path.Combine(_dir.Path, "copilot");
        var threadId = Guid.NewGuid().ToString();

        await using (var first = new CopilotAgent(copilotDir))
        {
            await AskAsync(first, kb, new NoBrowser(), threadId, resume: false,
                "Merke dir für dieses Gespräch: Mein Lieblingstier ist der Kolibri. Antworte nur mit OK.");
        }

        await using var second = new CopilotAgent(copilotDir);
        var (answer, _) = await AskAsync(second, kb, new NoBrowser(), threadId, resume: true,
            "Was ist mein Lieblingstier? Antworte mit einem Wort.");

        Assert.Contains("Kolibri", answer, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Agent_FindsIdInExcelLink_WithExcelSkill()
    {
        const string link = "https://contoso.sharepoint.com/:x:/r/sites/V/_layouts/15/Doc.aspx?sourcedoc=%7B1B2C3D4E-0000-4000-8000-123456789ABC%7D&file=Kunden.xlsx";
        var kb = new FileKnowledgeBase(Path.Combine(_dir.Path, "memory"));
        var skills = Core.Skills.SkillRegistry.CreateDefault().Add(ctx => new Skills.Office.ExcelSkill(ctx.Browser));
        await using var agent = new CopilotAgent(Path.Combine(_dir.Path, "copilot"), skills: skills);

        var (answer, tools) = await AskAsync(agent, kb, new ExcelBrowser(), Guid.NewGuid().ToString(), resume: false,
            $"Schau mal nach, ob die Nummer K_30002 in dieser Datei ist {link} und was da an Informationen hinterlegt ist.");

        Assert.Contains("excel_find", tools);
        Assert.Contains("Kolibri Logistik", answer);
        Assert.Contains("Hamburg", answer);
    }

    internal static async Task<(string Answer, List<string> Tools)> AskAsync(
        IAgentPort agent, IKnowledgeBase kb, IBrowserPort browser, string threadId, bool resume, string prompt, IActionApproval? approval = null, string? model = null)
    {
        var system = SystemPromptBuilder.Build(TestProject, string.Empty, await kb.GetIndexMarkdownAsync());
        var intent = new UserIntent();
        intent.BeginTurn(prompt); // like the app: "/remember …" lets the model save at once, otherwise the user would have to approve
        await using var conversation = await agent.OpenAsync(new AgentConversationRequest(threadId, resume, system, Path.GetTempPath(), kb, browser, approval, model, Intent: intent));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var answer = new StringBuilder();
        var tools = new List<string>();
        var errors = new List<string>();
        await foreach (var evt in conversation.SendAsync(prompt, timeout.Token))
        {
            switch (evt)
            {
                case AgentMessage m:
                    answer.AppendLine(m.Text);
                    break;
                case AgentToolStarted t:
                    tools.Add(t.ToolName);
                    break;
                case AgentError e:
                    errors.Add(e.Message);
                    break;
            }
        }

        Assert.True(errors.Count == 0, "Agent errors: " + string.Join(" | ", errors));
        return (answer.ToString(), tools);
    }

    private sealed class ExcelBrowser : IBrowserPort
    {
        private string _url = "about:blank";

        public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default)
        {
            _url = url;
            return SnapshotAsync(ct);
        }

        public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => Task.FromResult(new PageSnapshot(_url, "Kunden.xlsx", [], ""));

        public Task<DownloadedFile> DownloadAsync(string url, CancellationToken ct = default)
        {
            using var wb = new ClosedXML.Excel.XLWorkbook();
            var s = wb.AddWorksheet("Kunden");
            string[][] rows = [["Nummer", "Firma", "Ort", "Status"], ["K_30001", "Muster GmbH", "Berlin", "aktiv"], ["K_30002", "Kolibri Logistik", "Hamburg", "gekündigt"]];
            for (var r = 0; r < rows.Length; r++)
            {
                for (var c = 0; c < rows[r].Length; c++)
                {
                    s.Cell(r + 1, c + 1).Value = rows[r][c];
                }
            }

            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return Task.FromResult(new DownloadedFile(url, "Kunden.xlsx", null, ms.ToArray()));
        }

        public Task<string> ClickAsync(string elementRef, CancellationToken ct = default) => throw new InvalidOperationException("Use excel tools.");
        public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => throw new InvalidOperationException("Use excel tools.");
        public Task<string> ReadTextAsync(CancellationToken ct = default) => Task.FromResult("Excel für das Web (Inhalt nicht lesbar)");
    }

    private sealed class NoBrowser : IBrowserPort
    {
        public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default) => throw new InvalidOperationException("No browser in this test.");
        public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => throw new InvalidOperationException("No browser in this test.");
        public Task<string> ClickAsync(string elementRef, CancellationToken ct = default) => throw new InvalidOperationException("No browser in this test.");
        public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => throw new InvalidOperationException("No browser in this test.");
        public Task<string> ReadTextAsync(CancellationToken ct = default) => throw new InvalidOperationException("No browser in this test.");
    }
}
