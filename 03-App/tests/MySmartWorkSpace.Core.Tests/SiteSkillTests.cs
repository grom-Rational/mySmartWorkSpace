using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Skills;

namespace MySmartWorkSpace.Core.Tests;

public sealed class SiteSkillTests : IDisposable
{
    private static readonly DateTimeOffset T1 = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Root => Path.Combine(_dir.Path, "skills");

    [Theory]
    [InlineData("https://www.google.com/search?q=x", "google.com", "site-google-com", "google.com/")]
    [InlineData("https://rationalag.sharepoint.com/sites/A/_layouts/15/Doc.aspx", "rationalag.sharepoint.com", "site-rationalag-sharepoint-com", "rationalag.sharepoint.com/")]
    [InlineData("http://localhost:8080/app", "localhost", "site-localhost", "localhost:8080/")]
    [InlineData("file:///C:/tmp/Form.html", "form.html", "site-form-html", "/form.html")]
    public void Key_Name_And_Pattern(string url, string key, string name, string pattern)
    {
        Assert.Equal(key, SiteSkills.SiteKey(url));
        Assert.Equal(name, SiteSkills.SkillName(key));
        Assert.Equal(pattern, SiteSkills.UrlPattern(url));
        Assert.True(new ScriptSkillDefinition(name, "d", pattern, "", "", []).Matches(url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("about:blank")]
    [InlineData("google")]
    public void NonWebUrls_HaveNoKey(string? url) => Assert.Null(SiteSkills.SiteKey(url));

    [Fact]
    public void Save_CreatesLoadableSkill()
    {
        var result = SiteSkills.Save(Root, "https://www.google.com/", "Google bedienen", "# Google\n1. Suchfeld `textarea[name=q]`", "{\"search\":\"return 1;\"}", T1);

        Assert.StartsWith("Saved site skill 'site-google-com' for google.com (scripts: search)", result);
        var skill = Assert.Single(ScriptSkillLoader.Load([Root]));
        Assert.Equal("site-google-com", skill.Name);
        Assert.Equal("Google bedienen", skill.Description);
        Assert.True(skill.Matches("https://google.com/maps"));
        Assert.Contains("textarea[name=q]", skill.Instructions);
        Assert.Equal(["search"], skill.Scripts);
    }

    [Fact]
    public void Save_Extends_MergesScripts_KeepsDescription_AndHistory()
    {
        SiteSkills.Save(Root, "https://google.com/", "Google bedienen", "v1", "{\"search\":\"return 1;\",\"old\":\"x\"}", T1);
        var result = SiteSkills.Save(Root, "https://www.google.com/maps", "", "v2", "{\"search\":\"return 2;\",\"maps\":\"return 3;\",\"old\":\"\"}", T1.AddMinutes(5));

        var skill = Assert.Single(ScriptSkillLoader.Load([Root]));
        Assert.Equal("Google bedienen", skill.Description);
        Assert.Equal("v2", skill.Instructions);
        Assert.Equal(["maps", "search"], skill.Scripts);
        Assert.Contains("scripts: maps, search", result);
        Assert.Equal("return 2;\n", File.ReadAllText(Path.Combine(skill.Directory, "scripts", "search.js")));

        var history = Path.Combine(skill.Directory, ".history", "20261126-100500");
        Assert.Contains("v1", File.ReadAllText(Path.Combine(history, "SKILL.md")));
        Assert.Equal("return 1;\n", File.ReadAllText(Path.Combine(history, "search.js")));
        Assert.True(File.Exists(Path.Combine(history, "old.js")));
    }

    [Theory]
    [InlineData("about:blank", "x", null, "not a website URL")]
    [InlineData("https://a.com", " ", null, "instructions are required")]
    [InlineData("https://a.com", "x", "[1]", "must be a JSON object")]
    [InlineData("https://a.com", "x", "{kaputt", "not valid JSON")]
    [InlineData("https://a.com", "x", "{\"../evil\":\"x\"}", "Invalid script name")]
    [InlineData("https://a.com", "x", "{\"a\":1}", "must be a string")]
    public void Save_RejectsBadInput(string url, string instructions, string? scripts, string message)
    {
        var ex = Assert.Throws<ArgumentException>(() => SiteSkills.Save(Root, url, "d", instructions, scripts, T1));
        Assert.Contains(message, ex.Message);
        Assert.False(Directory.Exists(Path.Combine(Root, "site-a-com", ".history")));
    }

    [Fact]
    public void Host_UpdateSite_ReloadsCatalog_AndHandWrittenProjectSkillWins()
    {
        var project = Path.Combine(_dir.Path, "project");
        var dir = Path.Combine(project, "site-google-com");
        Directory.CreateDirectory(dir);

        var host = new ScriptSkillHost(new NullBrowser(), [project], learnRoot: Root);
        Assert.Contains("site_skill_update", host.Tools.Select(t => t.Name));
        Assert.Contains("Site skills (site-<host>", host.Instructions);

        Assert.StartsWith("Saved", host.UpdateSite("https://example.org/a", "Example bedienen", "# Example", null));
        Assert.Contains("site-example-org: Example bedienen (pages: example.org/)", host.Instructions);

        File.WriteAllText(Path.Combine(dir, "SKILL.md"), "---\nname: site-google-com\ndescription: handgeschrieben\n---\n");
        host.UpdateSite("https://google.com", "gelernt", "x", null);
        Assert.Equal("handgeschrieben", host.Skills.Single(s => s.Name == "site-google-com").Description);

        Assert.StartsWith("Error: ", host.UpdateSite("about:blank", "", "x", null));
    }

    [Fact]
    public void Host_WithoutLearnRoot_HasNoUpdateTool() =>
        Assert.DoesNotContain("site_skill_update", new ScriptSkillHost(new NullBrowser(), [Root]).Tools.Select(t => t.Name));

    [Fact]
    public void Policy_ReviewsWhenManualWebWorkSucceeded()
    {
        var p = new SkillReviewPolicy();
        Assert.False(p.OnTurnCompleted(["knowledge_search"], true));
        Assert.False(p.OnTurnCompleted(["browser_click"], succeeded: false));
        Assert.True(p.OnTurnCompleted(["browser_snapshot", "browser_type", "browser_click"], true));
        Assert.False(p.OnTurnCompleted(["skill_run_script"], true)); // known script, nothing new
    }

    [Fact]
    public void Policy_ReviewsEveryFifthTurn_OnlyIfAWebsiteWasUsed()
    {
        var p = new SkillReviewPolicy(every: 5);
        Assert.False(p.OnTurnCompleted(["browser_snapshot"], true));
        for (var i = 0; i < 3; i++)
        {
            Assert.False(p.OnTurnCompleted([], true));
        }

        Assert.True(p.OnTurnCompleted([], true)); // 5th turn

        for (var i = 0; i < 5; i++)
        {
            Assert.False(p.OnTurnCompleted([], true)); // no web work → no review
        }

        p.OnTurnCompleted(["browser_navigate"], true);
        p.Reset();
        for (var i = 0; i < 4; i++)
        {
            Assert.False(p.OnTurnCompleted([], true));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => new SkillReviewPolicy(0));
    }

    private sealed class NullBrowser : IBrowserPort
    {
        public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> ClickAsync(string elementRef, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> ReadTextAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
