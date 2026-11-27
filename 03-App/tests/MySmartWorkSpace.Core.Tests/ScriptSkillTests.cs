using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Skills;

namespace MySmartWorkSpace.Core.Tests;

public sealed class ScriptSkillTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Global => Path.Combine(_dir.Path, "global");

    private string ProjectRoot => Path.Combine(_dir.Path, "project");

    private static void Write(string root, string folder, string skillMd, params (string Name, string Body)[] scripts)
    {
        var dir = Path.Combine(root, folder);
        Directory.CreateDirectory(Path.Combine(dir, "scripts"));
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), skillMd);
        foreach (var (name, body) in scripts)
        {
            File.WriteAllText(Path.Combine(dir, "scripts", name + ".js"), body);
        }
    }

    private const string Zeit = """
        ---
        name: zeiterfassung
        description: Buchungen im Zeiterfassungstool anlegen und lesen
        url: zeit.example.com/*
        ---
        # Zeiterfassung
        1. Projekt mit select-project wählen.
        """;

    [Fact]
    public void Parse_ReadsFrontMatterBodyAndScripts()
    {
        Write(Global, "zeit", Zeit, ("select-project", "return 1;"), ("read-bookings", "return [];"));

        var skill = Assert.Single(ScriptSkillLoader.Load([Global]));

        Assert.Equal("zeiterfassung", skill.Name);
        Assert.Equal("Buchungen im Zeiterfassungstool anlegen und lesen", skill.Description);
        Assert.Equal("zeit.example.com/*", skill.UrlPattern);
        Assert.StartsWith("# Zeiterfassung", skill.Instructions);
        Assert.Equal(["read-bookings", "select-project"], skill.Scripts);
    }

    [Fact]
    public void Load_ProjectOverridesGlobal_AndSkipsInvalidFolders()
    {
        Write(Global, "a", "---\nname: tool\ndescription: global\n---\n");
        Write(ProjectRoot, "b", "---\nname: TOOL\ndescription: projekt\n---\n");
        Write(Global, "kaputt", "---\nname: ohne-beschreibung\n---\n");
        Write(Global, "offen", "---\nname: x\ndescription: y\n");
        Directory.CreateDirectory(Path.Combine(Global, "leer"));

        var skills = ScriptSkillLoader.Load([Global, null, Path.Combine(_dir.Path, "fehlt"), ProjectRoot]);

        var skill = Assert.Single(skills);
        Assert.Equal("projekt", skill.Description);
    }

    [Fact]
    public void Parse_WithoutFrontMatterName_UsesFolderName_AndRejectsBadNames()
    {
        var dir = Path.Combine(_dir.Path, "mein-skill");
        Assert.Equal("mein-skill", ScriptSkillLoader.Parse("---\ndescription: d\n---\nx", dir).Name);
        Assert.Throws<FormatException>(() => ScriptSkillLoader.Parse("---\nname: ../böse\ndescription: d\n---\n", dir));
    }

    [Theory]
    [InlineData(null, "https://any.example.com", true)]
    [InlineData("zeit.example.com/*", "https://zeit.example.com/buchen?x=1", true)]
    [InlineData("zeit.example.com/*", "https://ZEIT.example.com/a", true)]
    [InlineData("zeit.example.com/*", "https://other.example.com/zeit", false)]
    [InlineData("*/_layouts/*", "https://a.sharepoint.com/sites/x/_layouts/15/Doc.aspx", true)]
    [InlineData("zeit.example.com", "", false)]
    public void UrlPattern_Matching(string? pattern, string url, bool expected) =>
        Assert.Equal(expected, new ScriptSkillDefinition("n", "d", pattern, "", "", []).Matches(url));

    [Fact]
    public void Host_PromptListsCatalogOnly_AndReadReturnsInstructions()
    {
        Write(Global, "zeit", Zeit, ("select-project", "return 1;"));
        var host = new ScriptSkillHost(new RecordingBrowser(), [Global]);

        Assert.Contains("- zeiterfassung: Buchungen im Zeiterfassungstool anlegen und lesen (pages: zeit.example.com/*)", host.Instructions);
        Assert.DoesNotContain("select-project", host.Instructions); // details only on demand

        var read = host.Read("Zeiterfassung");
        Assert.Contains("Scripts: select-project", read);
        Assert.Contains("1. Projekt mit select-project wählen.", read);
        Assert.StartsWith("Error: unknown skill 'x'. Installed: zeiterfassung", host.Read("x"));
        Assert.Equal(["skill_read", "skill_run_script"], host.Tools.Select(t => t.Name));
    }

    [Fact]
    public async Task Run_PassesScriptBodyAndArgs_WhenUrlMatches()
    {
        Write(Global, "zeit", Zeit, ("select-project", "return args.project;"));
        var browser = new RecordingBrowser { Url = "https://zeit.example.com/buchen" };
        var host = new ScriptSkillHost(browser, [Global]);

        var result = await host.RunAsync("zeiterfassung", "Select-Project", "{\"project\":\"Alpha\"}");

        Assert.Equal("\"ok\"", result);
        Assert.Equal(("return args.project;", "{\"project\":\"Alpha\"}"), browser.LastRun);
    }

    [Fact]
    public async Task Run_Rejects_UnknownScript_BadJson_WrongPage_AndReportsScriptErrors()
    {
        Write(Global, "zeit", Zeit, ("select-project", "x"));
        var browser = new RecordingBrowser { Url = "https://zeit.example.com/" };
        var host = new ScriptSkillHost(browser, [Global]);

        Assert.StartsWith("Error: skill 'zeiterfassung' has no script 'rm'", await host.RunAsync("zeiterfassung", "rm", ""));
        Assert.StartsWith("Error: skill 'zeiterfassung' has no script '../x'", await host.RunAsync("zeiterfassung", "../x", ""));
        Assert.StartsWith("Error: argsJson is not valid JSON", await host.RunAsync("zeiterfassung", "select-project", "{kaputt"));

        browser.Url = "https://evil.example.com/";
        Assert.Contains("Navigate there first", await host.RunAsync("zeiterfassung", "select-project", ""));
        Assert.Null(browser.LastRun);

        browser.Url = "https://zeit.example.com/";
        browser.Fail = true;
        Assert.Equal("Error: Script error: boom", await host.RunAsync("zeiterfassung", "select-project", ""));
    }

    [Fact]
    public void Host_WithoutSkills_SaysSo()
    {
        var host = new ScriptSkillHost(new RecordingBrowser(), [Path.Combine(_dir.Path, "nix")]);
        Assert.Equal("No script skills are installed yet.", host.Instructions);
    }

    private sealed class RecordingBrowser : IBrowserPort
    {
        public string Url { get; set; } = "about:blank";

        public bool Fail { get; set; }

        public (string Body, string Args)? LastRun { get; private set; }

        public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => Task.FromResult(new PageSnapshot(Url, "t", [], ""));

        public Task<string> RunScriptAsync(string functionBody, string argsJson, CancellationToken ct = default)
        {
            if (Fail)
            {
                throw new InvalidOperationException("Script error: boom");
            }

            LastRun = (functionBody, argsJson);
            return Task.FromResult("\"ok\"");
        }

        public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> ClickAsync(string elementRef, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> ReadTextAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
