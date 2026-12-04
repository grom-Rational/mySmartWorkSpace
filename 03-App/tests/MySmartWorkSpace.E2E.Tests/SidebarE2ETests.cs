using System.Diagnostics;
using System.Windows.Automation;
using MySmartWorkSpace.Core.Domain;
using MySmartWorkSpace.Core.Persistence;

namespace MySmartWorkSpace.E2E.Tests;

/// <summary>Starts the real app with seeded chats/knowledge and drives the sidebar through UI Automation.</summary>
[Collection(Collections.AppProcess)]
public sealed class SidebarE2ETests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Sidebar_ChatModes_AndKnowledgeOverview_WorkAcrossRestart()
    {
        var data = Path.Combine(_dir.Path, "data");
        await SeedAsync(data);

        using (var app = AppUnderTest.Start(data))
        {
            var window = await app.WaitForWindowAsync();
            var chats = await WaitForAsync(() => ItemCount(window, "ThreadList") == 7 ? Find(window, "ThreadList") : null);
            Assert.NotNull(chats);
            Assert.Equal("3 weitere", Find(window, "ChatsMore")!.Current.Name);
            Assert.NotNull(Find(window, "AddPluginButton"));
            Assert.Equal("Navigation", Find(window, "SidebarTitle")!.Current.Name);
            Assert.Equal("mySmartWorkSpace", Find(window, "AppBrand")!.Current.Name);
            AssertLeftAligned(window, "AddPluginButton", "AddPluginLabel");
            AssertLeftAligned(window, "NewChatButton", "NewChatLabel");
            AssertLeftAligned(window, "KnowledgeButton", "KnowledgeLabel");
            AssertLeftAligned(window, "PluginsButton", "ConfigurationLabel");

            var pin = window.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.NameProperty, "Pin lösen")));
            Assert.NotNull(pin);
            Invoke(pin);
            Assert.NotNull(await WaitForAsync(() =>
                window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, "Pin lösen")) is null ? "unpinned" : null));

            Invoke(Find(window, "SidebarToggle")!);
            Assert.NotNull(await WaitForAsync(() => Find(window, "KnowledgeButton") is null ? "collapsed" : null));
            Invoke(Find(window, "SidebarToggle")!);
            Assert.NotNull(await WaitForAsync(() => Find(window, "KnowledgeButton")));
            Invoke(Find(window, "BrowserCollapseButton")!);
            Assert.NotNull(Find(window, "BrowserCollapseButton"));
            Invoke(Find(window, "BrowserCollapseButton")!);

            Invoke(Find(window, "ChatsMore")!);
            Assert.NotNull(await WaitForAsync(() => ItemCount(window, "ThreadList") == 10 ? Find(window, "ThreadList") : null));
            Assert.Equal("Weniger", Find(window, "ChatsMore")!.Current.Name);
            Invoke(Find(window, "ChatsMore")!);
            Assert.NotNull(await WaitForAsync(() => ItemCount(window, "ThreadList") == 7 ? Find(window, "ThreadList") : null));

            Invoke(Find(window, "KnowledgeButton")!);
            Assert.NotNull(await WaitForAsync(() => ItemCount(window, "KnowledgeList") == 6 ? Find(window, "KnowledgeList") : null));
            var search = window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, "Wissen durchsuchen"));
            Assert.NotNull(search);
            ((ValuePattern)search.GetCurrentPattern(ValuePattern.Pattern)).SetValue("Wissen 3");
            Assert.NotNull(await WaitForAsync(() => ItemCount(window, "KnowledgeList") == 1 ? Find(window, "KnowledgeList") : null));

            ((SelectionItemPattern)Find(window, "ArchivedChats")!.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            Assert.NotNull(await WaitForAsync(() => ItemCount(window, "ThreadList") == 1 ? Find(window, "ThreadList") : null));
            Assert.False(Find(window, "NewChatButton")!.Current.IsEnabled);
            ((SelectionItemPattern)Find(window, "ActiveChats")!.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            Assert.NotNull(await WaitForAsync(() => ItemCount(window, "ThreadList") == 7 ? Find(window, "ThreadList") : null));
            Assert.True(Find(window, "NewChatButton")!.Current.IsEnabled);

            Invoke(Find(window, "SectionChats")!);
            Assert.NotNull(await WaitForAsync(() => Find(window, "ThreadList") is null ? "gone" : null));
        }

        await BrowserHarness.WaitForProfileReleaseAsync(Path.Combine(data, "projects", "allgemein", "browser-profile"));

        using (var app = AppUnderTest.Start(data))
        {
            var window = await app.WaitForWindowAsync();
            Assert.Null(Find(window, "KnowledgeList"));
            Assert.NotNull(await WaitForAsync(() => Find(window, "SectionChats")));
            Invoke(Find(window, "SectionChats")!);
            Assert.NotNull(await WaitForAsync(() => ItemCount(window, "ThreadList") == 7 ? Find(window, "ThreadList") : null));
            Invoke(Find(window, "KnowledgeButton")!);
            Assert.NotNull(await WaitForAsync(() => ItemCount(window, "KnowledgeList") == 6 ? Find(window, "KnowledgeList") : null));
        }
    }

    [Fact]
    public async Task AddPlugin_OpensPluginSettings_WhenNoPluginsAreInstalled()
    {
        var data = Path.Combine(_dir.Path, "data");
        using var app = AppUnderTest.Start(data);
        var window = await app.WaitForWindowAsync();
        var add = await WaitForAsync(() => Find(window, "AddPluginButton"));
        Assert.NotNull(add);
        var processId = window.Current.ProcessId;
        var invoke = Task.Run(() => Invoke(add));
        var settings = await WaitForAsync(() => AutomationElement.RootElement.FindFirst(TreeScope.Descendants,
            new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, processId),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window),
                new PropertyCondition(AutomationElement.NameProperty, "Einstellungen"))));
        Assert.NotNull(settings);
        try
        {
            var navigation = Find(settings, "SettingsNavigation");
            Assert.NotNull(navigation);
            var selected = ((SelectionPattern)navigation.GetCurrentPattern(SelectionPattern.Pattern)).Current.GetSelection();
            Assert.Single(selected);
            Assert.Contains("Plugins", selected[0].Current.Name);
        }
        finally
        {
            ((WindowPattern)settings.GetCurrentPattern(WindowPattern.Pattern)).Close();
        }

        await invoke.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static async Task SeedAsync(string data)
    {
        var layout = new DataLayout(data);
        var projects = new FileProjectRepository(layout);
        await projects.CreateAsync("Allgemein");
        await projects.CreateAsync("Archiv");
        var chats = new FileChatRepository(layout);
        ChatThread? pinned = null;
        for (var i = 1; i <= 10; i++)
        {
            var thread = await chats.CreateThreadAsync("allgemein", $"Chat {i}");
            pinned ??= thread;
            await Task.Delay(5);
        }
        await chats.SetPinnedAsync("allgemein", pinned!.Id, true);
        await chats.CreateThreadAsync("archiv", "Archivierter Chat");

        var knowledge = new FileKnowledgeBase(layout.Memory("allgemein"));
        for (var i = 1; i <= 6; i++)
        {
            await knowledge.SaveAsync($"Wissen {i}", [], $"Inhalt {i}");
        }
    }

    private static AutomationElement? Find(AutomationElement window, string automationId) =>
        window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));

    private static int ItemCount(AutomationElement window, string listId) =>
        Find(window, listId)?.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Count ?? -1;

    private static void Invoke(AutomationElement element) => ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    private static void AssertLeftAligned(AutomationElement window, string buttonId, string labelId)
    {
        var button = Find(window, buttonId);
        var label = Find(window, labelId);
        Assert.NotNull(button);
        Assert.NotNull(label);
        Assert.True(label.Current.BoundingRectangle.Left < button.Current.BoundingRectangle.Left + button.Current.BoundingRectangle.Width * 0.3,
            $"{labelId} should be aligned near the left edge of {buttonId}.");
    }

    private static async Task<T?> WaitForAsync<T>(Func<T?> probe, int seconds = 60) where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (probe() is { } found)
                {
                    return found;
                }
            }
            catch (ElementNotAvailableException)
            {
                // the UI tree changed while reading; try again
            }

            await Task.Delay(200);
        }

        return null;
    }

    private sealed class AppUnderTest : IDisposable
    {
        private readonly Process _process;

        private AppUnderTest(Process process) => _process = process;

        public static AppUnderTest Start(string data)
        {
            var start = new ProcessStartInfo(AppSmokeTests.FindAppExe()) { UseShellExecute = false };
            start.Environment["MYSMARTWORKSPACE_DATA_DIR"] = data;
            return new AppUnderTest(Process.Start(start)!);
        }

        public async Task<AutomationElement> WaitForWindowAsync() =>
            await WaitForAsync(() => AutomationElement.RootElement.FindFirst(TreeScope.Children,
                new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, _process.Id), new PropertyCondition(AutomationElement.NameProperty, "mySmartWorkSpace"))))
            ?? throw new TimeoutException("The main window did not appear.");

        public void Dispose()
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(10000);
            }

            _process.Dispose();
        }
    }
}
