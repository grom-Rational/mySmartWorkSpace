using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Skills;

namespace MySmartWorkSpace.Core.Tests;

public sealed class ActionApprovalTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("Freigeben", true)]
    [InlineData("Rechnung freigeben", true)]
    [InlineData("Löschen", true)]
    [InlineData("Absenden", true)]
    [InlineData("Submit order", true)]
    [InlineData("approve-invoice", true)]
    [InlineData("delete_row", true)]
    [InlineData("Jetzt bezahlen", true)]
    [InlineData("Bestätigen", true)]
    [InlineData("Design", false)]
    [InlineData("Facebook", false)]
    [InlineData("Suchen", false)]
    [InlineData("select-project", false)]
    [InlineData("Ordner öffnen", false)]
    [InlineData("Sign in", false)]
    [InlineData("Sign", true)]
    [InlineData("Buchungen anzeigen", false)]
    [InlineData("Jetzt buchen", true)]
    [InlineData("Payment history", false)]
    [InlineData("Order history", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsCritical(string? text, bool expected) => Assert.Equal(expected, CriticalActions.IsCritical(text));

    [Fact]
    public async Task Guard_AsksForCriticalClick_AndBlocksWhenDenied()
    {
        var inner = new Browser();
        var approval = new Approval { Answer = false };
        var guarded = new GuardedBrowser(inner, approval);
        await guarded.SnapshotAsync();

        Assert.Equal("clicked e1", await guarded.ClickAsync("e1")); // "Suchen"
        Assert.Empty(approval.Asked);

        Assert.StartsWith("DENIED", await guarded.ClickAsync("e2"));
        var asked = Assert.Single(approval.Asked);
        Assert.Equal("auf „Freigeben“ klicken", asked.Action);
        Assert.Equal("https://erp.example.com/rechnung", asked.PageUrl);
        Assert.Equal("e2", asked.ElementRef);
        Assert.Equal(["e1"], inner.Clicked);

        approval.Answer = true;
        Assert.Equal("clicked e2", await guarded.ClickAsync("e2"));
        Assert.Equal(["e1", "e2"], inner.Clicked);
    }

    [Fact]
    public async Task Guard_EnterOnlyAsksWhenSubmitting_AndLooksUpUnknownRefs()
    {
        var approval = new Approval { Answer = false };
        var guarded = new GuardedBrowser(new Browser(), approval);

        Assert.Equal("typed", await guarded.TypeAsync("e3", "x", submit: false));
        Assert.StartsWith("DENIED", await guarded.TypeAsync("e3", "x", submit: true)); // never snapshotted, name "Senden" looked up
        Assert.Equal("in „Senden“ Enter drücken", Assert.Single(approval.Asked).Action);
    }

    [Fact]
    public async Task Guard_Cancellation_Propagates()
    {
        var guarded = new GuardedBrowser(new Browser(), new Approval { Cancel = true });
        await guarded.SnapshotAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => guarded.ClickAsync("e2"));
    }

    [Fact]
    public async Task Script_AsksByNameOrConfirmList()
    {
        var dir = Path.Combine(_dir.Path, "erp");
        Directory.CreateDirectory(Path.Combine(dir, "scripts"));
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), "---\nname: erp\ndescription: ERP\nconfirm: [mark-done, \"archive\"]\n---\n");
        foreach (var s in new[] { "approve-invoice", "mark-done", "read-list" })
        {
            File.WriteAllText(Path.Combine(dir, "scripts", s + ".js"), "return 1;");
        }

        var approval = new Approval { Answer = false };
        var browser = new Browser();
        var host = new ScriptSkillHost(browser, [_dir.Path], approval: approval);

        Assert.Equal("1", await host.RunAsync("erp", "read-list", ""));
        Assert.StartsWith("DENIED", await host.RunAsync("erp", "approve-invoice", ""));
        Assert.StartsWith("DENIED", await host.RunAsync("erp", "mark-done", ""));
        Assert.Equal(1, browser.Scripts);
        Assert.Equal(["das Skript „approve-invoice“ (erp) ausführen", "das Skript „mark-done“ (erp) ausführen"], approval.Asked.Select(a => a.Action));

        approval.Answer = true;
        Assert.Equal("1", await host.RunAsync("erp", "approve-invoice", ""));
    }

    [Fact]
    public async Task Navigate_UnknownHost_AsksOnce_AndDenyStopsBeforeTheBrowser()
    {
        var inner = new Browser();
        var approval = new Approval { Answer = false };
        var access = new UrlAccess(_dir.Path, new FileUserSettings(Path.Combine(_dir.Path, "s.json")));
        var guarded = new GuardedBrowser(inner, approval, access);

        var denied = await Assert.ThrowsAsync<InvalidOperationException>(() => guarded.NavigateAsync("wiki.firma.de/x"));

        Assert.StartsWith("DENIED", denied.Message);
        Assert.Empty(inner.Navigated);
        var asked = Assert.Single(approval.Asked);
        Assert.Contains("„wiki.firma.de“", asked.Action);
        Assert.Contains("https://wiki.firma.de/x", asked.Action);
        Assert.Equal("Einmal erlauben", asked.AllowText);
        Assert.Equal("Immer für wiki.firma.de erlauben", asked.AlwaysText);
        Assert.False(asked.Details!.IsRisky);

        approval.Answer = true;
        await guarded.NavigateAsync("https://wiki.firma.de/x");
        Assert.Equal(["https://wiki.firma.de/x"], inner.Navigated);
        Assert.Equal(2, approval.Asked.Count); // "once" is not remembered

        approval.Asked.Clear();
        await guarded.NavigateAsync("https://erp.example.com/andere"); // host of the page that is open
        Assert.Empty(approval.Asked);
    }

    [Fact]
    public async Task Navigate_Always_StoresTheHost_SoItIsNotAskedAgain()
    {
        var settings = new FileUserSettings(Path.Combine(_dir.Path, "s.json"));
        var approval = new Approval { Choice = ApprovalChoice.Always };
        var guarded = new GuardedBrowser(new Browser(), approval, new UrlAccess(_dir.Path, settings));

        await guarded.NavigateAsync("https://www.wiki.firma.de/x");
        await guarded.NavigateAsync("https://sub.wiki.firma.de/y");

        Assert.Single(approval.Asked);
        Assert.Equal(["wiki.firma.de"], settings.TrustedHosts);
    }

    [Fact]
    public async Task Navigate_WithoutAPlaceToStore_OffersNoAlways_AndALongQueryMakesItRisky()
    {
        var approval = new Approval { Answer = true };
        var guarded = new GuardedBrowser(new Browser(), approval, new UrlAccess(_dir.Path, null));

        await guarded.NavigateAsync("https://collect.example.net/x?d=" + new string('Q', 80));

        var asked = Assert.Single(approval.Asked);
        Assert.Null(asked.AlwaysText);
        Assert.Null(asked.AllowText);
        Assert.True(asked.Details!.IsRisky);
        Assert.Contains(asked.Details.Checks, c => c.Level == CheckLevel.Warning && c.Text.Contains("Datenabfluss"));
        Assert.True(asked.Action.Length < 400);
    }

    [Fact]
    public async Task Navigate_BlockedAddresses_ThrowWithoutAsking()
    {
        var inner = new Browser();
        var approval = new Approval { Answer = true };
        var work = Path.Combine(_dir.Path, "work");
        var guarded = new GuardedBrowser(inner, approval, new UrlAccess(work, null));

        var unc = await Assert.ThrowsAsync<InvalidOperationException>(() => guarded.NavigateAsync("file://angreifer/freigabe/x.xlsx"));
        var outside = await Assert.ThrowsAsync<InvalidOperationException>(() => guarded.DownloadAsync(new Uri(Path.Combine(_dir.Path, "Gehaelter.xlsx")).AbsoluteUri));

        Assert.StartsWith("BLOCKED: ", unc.Message);
        Assert.Contains("Do NOT try to reach it another way", unc.Message);
        Assert.Contains("Arbeitsordner", outside.Message);
        Assert.Empty(approval.Asked);
        Assert.Empty(inner.Navigated);
        Assert.Empty(inner.Downloaded);

        await guarded.DownloadAsync(new Uri(Path.Combine(work, "Angebot.xlsx")).AbsoluteUri);
        Assert.Single(inner.Downloaded);
    }

    [Fact]
    public async Task Download_FromAnUnknownHost_AsksLikeNavigation()
    {
        var inner = new Browser();
        var approval = new Approval { Answer = false };
        var guarded = new GuardedBrowser(inner, approval, new UrlAccess(_dir.Path, null));

        await Assert.ThrowsAsync<InvalidOperationException>(() => guarded.DownloadAsync("https://files.firma.de/a.xlsx?download=1"));
        Assert.Single(approval.Asked);
        Assert.Empty(inner.Downloaded);

        await guarded.DownloadAsync("https://erp.example.com/a.xlsx?download=1"); // host of the open page
        Assert.Single(inner.Downloaded);
    }

    [Fact]
    public async Task WithoutUrlAccess_NavigationIsNotRestricted()
    {
        var inner = new Browser();
        var approval = new Approval { Answer = false };

        await new GuardedBrowser(inner, approval).NavigateAsync("https://wiki.firma.de/");

        Assert.Empty(approval.Asked);
        Assert.Single(inner.Navigated);
    }

    [Fact]
    public async Task Navigation_Cancel_Propagates()
    {
        var guarded = new GuardedBrowser(new Browser(), new Approval { Cancel = true }, new UrlAccess(_dir.Path, null));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => guarded.NavigateAsync("https://wiki.firma.de/"));
    }

    [Fact]
    public void Host_TrustsHandWrittenSkillsAndLearnedSkillsWithApprovedScriptsOnly()
    {
        var learned = Path.Combine(_dir.Path, "learned");
        var handWritten = Path.Combine(_dir.Path, "skills");
        Directory.CreateDirectory(Path.Combine(handWritten, "erp"));
        File.WriteAllText(Path.Combine(handWritten, "erp", "SKILL.md"), "---\nname: erp\ndescription: ERP\nurl: erp.example.com/*\n---\n");
        SiteSkills.Save(learned, "https://only-instructions.example.org/", "d", "# x", null, DateTimeOffset.UnixEpoch);
        SiteSkills.Save(learned, "https://with-script.example.org/", "d", "# x", "{\"read\":\"return 1;\"}", DateTimeOffset.UnixEpoch);
        ApprovedScripts.Record(Path.Combine(learned, "site-with-script-example-org"), "read", "return 1;");

        var host = new ScriptSkillHost(new Browser(), [handWritten], learnRoot: learned);

        Assert.Equal(["erp.example.com/*", "with-script.example.org/"], host.TrustedUrlPatterns().Order());
    }

    private sealed class Approval : IActionApproval
    {
        public bool Answer { get; set; }

        public bool Cancel { get; set; }

        /// <summary>Overrides the answer of <see cref="ChooseAsync"/> (the "always" button).</summary>
        public ApprovalChoice? Choice { get; set; }

        public List<ActionApprovalRequest> Asked { get; } = [];

        public Task<bool> ApproveAsync(ActionApprovalRequest request, CancellationToken ct = default)
        {
            if (Cancel)
            {
                throw new OperationCanceledException();
            }

            Asked.Add(request);
            return Task.FromResult(Answer);
        }

        public Task<ApprovalChoice> ChooseAsync(ActionApprovalRequest request, CancellationToken ct = default)
        {
            if (Cancel)
            {
                throw new OperationCanceledException();
            }

            Asked.Add(request);
            return Task.FromResult(Choice ?? (Answer ? ApprovalChoice.Once : ApprovalChoice.Deny));
        }
    }

    private sealed class Browser : IBrowserPort
    {
        public List<string> Clicked { get; } = [];

        public List<string> Navigated { get; } = [];

        public List<string> Downloaded { get; } = [];

        public int Scripts { get; private set; }

        public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => Task.FromResult(new PageSnapshot(
            "https://erp.example.com/rechnung", "Rechnung",
            [new PageElement("e1", "button", "Suchen"), new PageElement("e2", "button", "Freigeben"), new PageElement("e3", "textbox", "Senden")], ""));

        public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default)
        {
            Navigated.Add(url);
            return SnapshotAsync(ct);
        }

        public Task<DownloadedFile> DownloadAsync(string url, CancellationToken ct = default)
        {
            Downloaded.Add(url);
            return Task.FromResult(new DownloadedFile(url, "a.xlsx", null, [1]));
        }

        public Task<string> ClickAsync(string elementRef, CancellationToken ct = default)
        {
            Clicked.Add(elementRef);
            return Task.FromResult("clicked " + elementRef);
        }

        public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => Task.FromResult("typed");

        public Task<string> ReadTextAsync(CancellationToken ct = default) => Task.FromResult("");

        public Task<string> RunScriptAsync(string functionBody, string argsJson, CancellationToken ct = default)
        {
            Scripts++;
            return Task.FromResult("1");
        }
    }
}
