using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Persistence;

namespace MySmartWorkSpace.Core.Tests;

public sealed class FileRepositoryTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly DataLayout _layout;

    public FileRepositoryTests() => _layout = new DataLayout(_dir.Path);

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Threads_CorruptThreadFile_IsSkipped()
    {
        var repo = new FileChatRepository(_layout);
        var good = await repo.CreateThreadAsync("p", "Gut");
        var badDir = Path.Combine(_layout.Chats("p"), "kaputt");
        Directory.CreateDirectory(badDir);
        await File.WriteAllBytesAsync(Path.Combine(badDir, "thread.json"), [.. "{\"title\":\""u8, 0xFC, .. "\"}"u8]);

        var threads = await repo.ListThreadsAsync("p");

        Assert.Equal([good.Id], threads.Select(t => t.Id));
    }

    [Fact]
    public async Task Projects_CreateAndList_PersistAcrossInstances()
    {
        await new FileProjectRepository(_layout).CreateAsync("Zeiterfassung");
        await new FileProjectRepository(_layout).CreateAsync("Buchhaltung");

        var projects = await new FileProjectRepository(_layout).ListAsync();

        Assert.Equal(["Buchhaltung", "Zeiterfassung"], projects.Select(p => p.Name));
        Assert.True(Directory.Exists(_layout.Memory("zeiterfassung")));
        Assert.True(Directory.Exists(_layout.BrowserProfile("zeiterfassung")));
    }

    [Fact]
    public async Task Projects_DuplicateNames_GetUniqueIds()
    {
        var repo = new FileProjectRepository(_layout);
        var a = await repo.CreateAsync("Test");
        var b = await repo.CreateAsync("Test");
        Assert.Equal("test", a.Id);
        Assert.Equal("test-2", b.Id);
    }

    [Fact]
    public async Task Projects_Instructions_RoundTrip()
    {
        var repo = new FileProjectRepository(_layout);
        var p = await repo.CreateAsync("X");
        Assert.Equal(string.Empty, await repo.GetInstructionsAsync(p.Id));
        await repo.SaveInstructionsAsync(p.Id, "Antworte kurz.");
        Assert.Equal("Antworte kurz.", await new FileProjectRepository(_layout).GetInstructionsAsync(p.Id));
    }

    [Fact]
    public async Task Chats_MessagesAreAppendedAndReloaded()
    {
        var chats = new FileChatRepository(_layout);
        var thread = await chats.CreateThreadAsync("p", "Erster Chat");
        await chats.AppendMessageAsync("p", thread.Id, new ChatMessage(ChatRole.User, "Hallo\nWelt", DateTimeOffset.UnixEpoch));
        await chats.AppendMessageAsync("p", thread.Id, new ChatMessage(ChatRole.Assistant, "Hi \"du\"", DateTimeOffset.UnixEpoch));

        var messages = await new FileChatRepository(_layout).GetMessagesAsync("p", thread.Id);

        Assert.Equal(2, messages.Count);
        Assert.Equal(ChatRole.User, messages[0].Role);
        Assert.Equal("Hallo\nWelt", messages[0].Text);
        Assert.Equal("Hi \"du\"", messages[1].Text);
    }

    [Fact]
    public async Task Chats_PinsPersist_AreListedFirst_AndAreLimitedToFive()
    {
        var chats = new FileChatRepository(_layout);
        var threads = new List<ChatThread>();
        for (var index = 0; index < 6; index++)
        {
            threads.Add(await chats.CreateThreadAsync("p", $"Chat {index}"));
        }

        foreach (var thread in threads.Take(5))
        {
            await chats.SetPinnedAsync("p", thread.Id, true);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => chats.SetPinnedAsync("p", threads[5].Id, true));
        var reloaded = new FileChatRepository(_layout);
        var listed = await reloaded.ListThreadsAsync("p");
        Assert.All(listed.Take(5), item => Assert.True(item.IsPinned));
        Assert.False(listed[5].IsPinned);
        await reloaded.SetPinnedAsync("p", threads[0].Id, false);
        await reloaded.SetPinnedAsync("p", threads[5].Id, true);
        var archived = await reloaded.MoveThreadAsync("p", threads[5].Id, "archive");
        Assert.False(archived.IsPinned);
    }

    [Fact]
    public async Task Chats_LegacyMetadataWithoutPin_IsReadableAndCanBePinned()
    {
        var chats = new FileChatRepository(_layout);
        var thread = await chats.CreateThreadAsync("p", "Alt");
        var path = Path.Combine(_layout.Chat("p", thread.Id), "thread.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        Assert.True(json.Remove("isPinned"));
        await File.WriteAllTextAsync(path, json.ToJsonString());

        Assert.False(Assert.Single(await chats.ListThreadsAsync("p")).IsPinned);
        await chats.SetPinnedAsync("p", thread.Id, true);
        Assert.True(Assert.Single(await new FileChatRepository(_layout).ListThreadsAsync("p")).IsPinned);
    }

    [Fact]
    public async Task Chats_ToolSteps_KeepDetails_AndOldLinesStayReadable()
    {
        var chats = new FileChatRepository(_layout);
        var thread = await chats.CreateThreadAsync("p", "Schritte");
        var legacy = "{\"role\":\"tool\",\"text\":\"browser_click {}\",\"timestamp\":\"1970-01-01T00:00:00+00:00\"}\n";
        await File.AppendAllTextAsync(Path.Combine(_layout.Chat("p", thread.Id), "messages.jsonl"), legacy);
        await chats.AppendMessageAsync("p", thread.Id, new ChatMessage(ChatRole.Tool, "jira_search", DateTimeOffset.UnixEpoch)
        {
            Arguments = "{\"jql\":\"x\"}",
            Result = "3 Treffer",
            Success = false,
            DurationMs = 1234,
            Depth = 1,
            Kind = ActivityKinds.Subagent,
        });

        var messages = await new FileChatRepository(_layout).GetMessagesAsync("p", thread.Id);

        Assert.Equal(2, messages.Count);
        Assert.Equal("browser_click {}", messages[0].Text);
        Assert.Null(messages[0].Success);
        Assert.Null(messages[0].Result);
        Assert.Equal(0, messages[0].Depth);
        Assert.Equal(("{\"jql\":\"x\"}", "3 Treffer", false, 1234L, 1, ActivityKinds.Subagent),
            (messages[1].Arguments, messages[1].Result, messages[1].Success, messages[1].DurationMs, messages[1].Depth, messages[1].Kind));
    }

    [Fact]
    public async Task Chats_PlainMessages_DoNotWriteStepFields()
    {
        var chats = new FileChatRepository(_layout);
        var thread = await chats.CreateThreadAsync("p", "Schlank");
        await chats.AppendMessageAsync("p", thread.Id, new ChatMessage(ChatRole.User, "Hallo", DateTimeOffset.UnixEpoch));

        var line = (await File.ReadAllTextAsync(Path.Combine(_layout.Chat("p", thread.Id), "messages.jsonl"))).Trim();

        Assert.DoesNotContain("depth", line);
        Assert.DoesNotContain("result", line);
    }

    [Fact]
    public void ActivityLimits_Shorten_MarksTheCut()
    {
        Assert.Null(ActivityLimits.Shorten(null, 10));
        Assert.Equal("kurz", ActivityLimits.Shorten("kurz", 10));
        Assert.Equal("0123456789" + ActivityLimits.TruncatedSuffix, ActivityLimits.Shorten("0123456789abc", 10));
    }

    [Fact]
    public void UserSettings_CollapsedSections_SurviveRestart_AndDefaultToEmpty()
    {
        var file = Path.Combine(_dir.Path, "settings.json");
        Assert.Empty(new FileUserSettings(file).CollapsedSections);

        new FileUserSettings(file).CollapsedSections = new HashSet<string> { "knowledge", "plugins" };

        Assert.Equal(["knowledge", "plugins"], new FileUserSettings(file).CollapsedSections.Order());
    }

    [Fact]
    public void UserSettings_ZoomLevels_AreIndependentAndSurviveRestart()
    {
        var file = Path.Combine(_dir.Path, "settings.json");
        var settings = new FileUserSettings(file);
        Assert.Equal(1, settings.ChatZoom);
        Assert.Equal(1, settings.PluginZoom);
        Assert.Equal(1, settings.BrowserZoom);
        settings.ChatZoom = 1.3;
        settings.PluginZoom = 0.8;
        settings.BrowserZoom = 1.5;
        var reloaded = new FileUserSettings(file);
        Assert.Equal(1.3, reloaded.ChatZoom);
        Assert.Equal(0.8, reloaded.PluginZoom);
        Assert.Equal(1.5, reloaded.BrowserZoom);
    }

    [Fact]
    public async Task Chats_TornLastLine_IsIgnored()
    {
        var chats = new FileChatRepository(_layout);
        var thread = await chats.CreateThreadAsync("p", "t");
        await chats.AppendMessageAsync("p", thread.Id, new ChatMessage(ChatRole.User, "ok", DateTimeOffset.UnixEpoch));
        await File.AppendAllTextAsync(Path.Combine(_layout.Chat("p", thread.Id), "messages.jsonl"), "{\"role\":\"Us");

        var messages = await chats.GetMessagesAsync("p", thread.Id);

        Assert.Single(messages);
    }

    [Fact]
    public async Task Chats_ListedByMostRecentActivity()
    {
        var clock = new ManualClock();
        var chats = new FileChatRepository(_layout, clock);
        var older = await chats.CreateThreadAsync("p", "older");
        clock.Advance();
        var newer = await chats.CreateThreadAsync("p", "newer");
        clock.Advance();
        await chats.AppendMessageAsync("p", older.Id, new ChatMessage(ChatRole.User, "bump", clock.GetUtcNow()));

        var threads = await chats.ListThreadsAsync("p");

        Assert.Equal(["older", "newer"], threads.Select(t => t.Title));
    }

    [Fact]
    public async Task Chats_Rename_Persists()
    {
        var chats = new FileChatRepository(_layout);
        var t = await chats.CreateThreadAsync("p", "alt");
        await chats.RenameThreadAsync("p", t.Id, "neu");
        Assert.Equal("neu", (await chats.ListThreadsAsync("p")).Single().Title);
    }

    [Fact]
    public async Task Chats_AppendToUnknownThread_Throws()
    {
        var chats = new FileChatRepository(_layout);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            chats.AppendMessageAsync("p", "missing", new ChatMessage(ChatRole.User, "x", DateTimeOffset.UnixEpoch)));
    }

    [Fact]
    public async Task Chats_Move_KeepsIdAndMessages_AndUpdatesProject()
    {
        var chats = new FileChatRepository(_layout);
        var t = await chats.CreateThreadAsync("allgemein", "Chat");
        await chats.AppendMessageAsync("allgemein", t.Id, new ChatMessage(ChatRole.User, "hallo", DateTimeOffset.UnixEpoch));

        var moved = await chats.MoveThreadAsync("allgemein", t.Id, "archiv");

        Assert.Equal(t.Id, moved.Id);
        Assert.Equal("archiv", moved.ProjectId);
        Assert.Empty(await chats.ListThreadsAsync("allgemein"));
        Assert.Equal("archiv", Assert.Single(await chats.ListThreadsAsync("archiv")).ProjectId);
        Assert.Equal("hallo", Assert.Single(await chats.GetMessagesAsync("archiv", t.Id)).Text);
        await Assert.ThrowsAsync<InvalidOperationException>(() => chats.MoveThreadAsync("allgemein", t.Id, "archiv"));
    }

    [Fact]
    public async Task Chats_Delete_RemovesEverything_AndIgnoresMissing()
    {
        var chats = new FileChatRepository(_layout);
        var t = await chats.CreateThreadAsync("p", "weg");
        await chats.AppendMessageAsync("p", t.Id, new ChatMessage(ChatRole.User, "x", DateTimeOffset.UnixEpoch));

        await chats.DeleteThreadAsync("p", t.Id);
        await chats.DeleteThreadAsync("p", t.Id);

        Assert.Empty(await chats.ListThreadsAsync("p"));
        Assert.False(Directory.Exists(_layout.Chat("p", t.Id)));
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public void Advance() => _now = _now.AddMinutes(1);

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
