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

    private sealed class Approval : IActionApproval
    {
        public bool Answer { get; set; }

        public bool Cancel { get; set; }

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
    }

    private sealed class Browser : IBrowserPort
    {
        public List<string> Clicked { get; } = [];

        public int Scripts { get; private set; }

        public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) => Task.FromResult(new PageSnapshot(
            "https://erp.example.com/rechnung", "Rechnung",
            [new PageElement("e1", "button", "Suchen"), new PageElement("e2", "button", "Freigeben"), new PageElement("e3", "textbox", "Senden")], ""));

        public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default) => SnapshotAsync(ct);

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
