using System.Diagnostics;
using System.Windows.Automation;
using MySmartWorkSpace.Core.Persistence;

namespace MySmartWorkSpace.E2E.Tests;

/// <summary>Starts the real app with seeded chats/knowledge and drives the sidebar through UI Automation.</summary>
[Collection(Collections.AppProcess)]
public sealed class SidebarE2ETests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Sidebar_ShowsSevenChats_MoreExpandsAll_AndCollapsedSectionsSurviveRestart()
    {
        var data = Path.Combine(_dir.Path, "data");
        await SeedAsync(data);

        using (var app = AppUnderTest.Start(data))
        {
            var window = await app.WaitForWindowAsync();
            var chats = await WaitForAsync(() => ItemCount(window, "ThreadList") == 7 ? Find(window, "ThreadList") : null);
            Assert.NotNull(chats);
            Assert.Equal(5, ItemCount(window, "KnowledgeList"));
            Assert.Equal("3 weitere", Find(window, "ChatsMore")!.Current.Name);
            Assert.Equal("1 weitere", Find(window, "KnowledgeMore")!.Current.Name);

            Invoke(Find(window, "ChatsMore")!);
            Assert.NotNull(await WaitForAsync(() => ItemCount(window, "ThreadList") == 10 ? Find(window, "ThreadList") : null));
            Assert.Equal("Weniger", Find(window, "ChatsMore")!.Current.Name);
            Invoke(Find(window, "ChatsMore")!);
            Assert.NotNull(await WaitForAsync(() => ItemCount(window, "ThreadList") == 7 ? Find(window, "ThreadList") : null));

            Invoke(Find(window, "SectionKnowledge")!);
            Assert.NotNull(await WaitForAsync(() => Find(window, "KnowledgeList") is null ? "gone" : null));
            Assert.Null(Find(window, "KnowledgeMore"));
            Assert.NotNull(Find(window, "ThreadList"));
        }

        await BrowserHarness.WaitForProfileReleaseAsync(Path.Combine(data, "projects", "allgemein", "browser-profile"));

        using (var app = AppUnderTest.Start(data))
        {
            var window = await app.WaitForWindowAsync();
            Assert.NotNull(await WaitForAsync(() => ItemCount(window, "ThreadList") == 7 ? Find(window, "ThreadList") : null));
            Assert.Null(Find(window, "KnowledgeList"));
            Assert.NotNull(Find(window, "SectionKnowledge"));

            Invoke(Find(window, "SectionKnowledge")!);
            Assert.NotNull(await WaitForAsync(() => ItemCount(window, "KnowledgeList") == 5 ? Find(window, "KnowledgeList") : null));
        }
    }

    private static async Task SeedAsync(string data)
    {
        var layout = new DataLayout(data);
        var projects = new FileProjectRepository(layout);
        await projects.CreateAsync("Allgemein");
        await projects.CreateAsync("Archiv");
        var chats = new FileChatRepository(layout);
        for (var i = 1; i <= 10; i++)
        {
            await chats.CreateThreadAsync("allgemein", $"Chat {i}");
            await Task.Delay(5);
        }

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
