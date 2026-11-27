using MySmartWorkSpace.Core.Skills;

namespace MySmartWorkSpace.E2E.Tests;

/// <summary>Script skills against a real WebView2: a custom &lt;div&gt; dropdown that cannot be set via a value.</summary>
public sealed class ScriptSkillE2ETests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private BrowserHarness _harness = null!;

    private string SkillsRoot => Path.Combine(_dir.Path, "skills");

    public async Task InitializeAsync()
    {
        _harness = await BrowserHarness.StartAsync(Path.Combine(_dir.Path, "profile"));
        WriteTimeTrackingSkill(SkillsRoot);
    }

    public async Task DisposeAsync()
    {
        await _harness.DisposeAsync();
        _dir.Dispose();
    }

    /// <summary>The same kind of skill a user would place in %LOCALAPPDATA%\mySmartWorkSpace\skills.</summary>
    internal static void WriteTimeTrackingSkill(string root)
    {
        var dir = Path.Combine(root, "zeiterfassung");
        Directory.CreateDirectory(Path.Combine(dir, "scripts"));
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), """
            ---
            name: zeiterfassung
            description: Stunden im Zeiterfassungstool buchen und Buchungen lesen
            url: */widgets.html
            ---
            # Zeiterfassung buchen
            1. `book` mit {"project": "<Projektname>", "hours": "<Stunden>"} ausführen.
            2. Mit `read-bookings` prüfen, ob die Buchung in der Tabelle steht.
            """);
        File.WriteAllText(Path.Combine(dir, "scripts", "book.js"), """
            const dd = document.getElementById('project');
            dd.querySelector('.dd-current').click();
            const item = [...dd.querySelectorAll('.dd-item')]
              .find(i => i.textContent.trim().toLowerCase() === String(args.project).toLowerCase());
            if (!item) throw new Error('Projekt nicht gefunden: ' + args.project);
            item.click();
            document.getElementById('hours').textContent = String(args.hours);
            document.getElementById('book').click();
            await new Promise(r => setTimeout(r, 50));
            return { booked: dd.querySelector('.dd-current').textContent, hours: String(args.hours) };
            """);
        File.WriteAllText(Path.Combine(dir, "scripts", "read-bookings.js"), """
            return [...document.querySelectorAll('#bookings tbody tr')]
              .map(r => ({ project: r.cells[0].textContent, hours: r.cells[1].textContent }));
            """);
    }

    [Fact]
    public async Task ScriptSkill_OperatesDivDropdown_AndReadsResult()
    {
        await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("widgets.html"));
        var host = new ScriptSkillHost(_harness.Browser, [SkillsRoot]);

        var booked = await host.RunAsync("zeiterfassung", "book", "{\"project\":\"beta\",\"hours\":\"2,5\"}");
        var read = await host.RunAsync("zeiterfassung", "read-bookings", "");

        Assert.True(JsonEquals("{\"booked\":\"Beta\",\"hours\":\"2,5\"}", booked), booked);
        Assert.True(JsonEquals("[{\"project\":\"Beta\",\"hours\":\"2,5\"}]", read), read);
        Assert.Contains("Beta", await _harness.Browser.ReadTextAsync()); // the user sees it in the page
    }

    private static bool JsonEquals(string expected, string actual) =>
        System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(expected), System.Text.Json.Nodes.JsonNode.Parse(actual));

    [Fact]
    public async Task ScriptErrors_AndWrongPage_AreReportedAsText()
    {
        var host = new ScriptSkillHost(_harness.Browser, [SkillsRoot]);

        await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("form.html"));
        Assert.Contains("Navigate there first", await host.RunAsync("zeiterfassung", "book", "{}"));

        await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("widgets.html"));
        Assert.Equal("Error: Script error: Error: Projekt nicht gefunden: Delta", await host.RunAsync("zeiterfassung", "book", "{\"project\":\"Delta\",\"hours\":1}"));
    }

    [Fact]
    public async Task RunScript_ReturnsJsonForPrimitivesAndUndefined()
    {
        await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("widgets.html"));

        Assert.Equal("42", await _harness.Browser.RunScriptAsync("return args.a * 2;", "{\"a\":21}"));
        Assert.Equal("\"Sparky Widgets\"", await _harness.Browser.RunScriptAsync("return document.title;", "{}"));
        Assert.Equal("null", await _harness.Browser.RunScriptAsync("document.title;", "{}"));
    }
}
