using MySmartWorkSpace.Core.Agent;

namespace MySmartWorkSpace.E2E.Tests;

/// <summary>Real WebView2, real JavaScript, real DevTools input events – no mocks.</summary>
public sealed class BrowserE2ETests : IAsyncLifetime
{
    private readonly TempDir _dir = new();
    private BrowserHarness _harness = null!;

    public async Task InitializeAsync() => _harness = await BrowserHarness.StartAsync(Path.Combine(_dir.Path, "profile"));

    public async Task DisposeAsync()
    {
        await _harness.DisposeAsync();
        _dir.Dispose();
    }

    [Fact]
    public async Task UndockAndDock_KeepsPageStateAndStaysUsable()
    {
        var snapshot = await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("form.html"));
        var name = snapshot.Elements.First(e => e.Name == "Name").Ref;
        await _harness.Browser.TypeAsync(name, "Sparky", submit: false);

        await _harness.MoveHostToNewWindowAndBackAsync();

        // Same page, typed value still there (no reload), and Sparky can keep working.
        var after = await _harness.Browser.SnapshotAsync();
        Assert.Contains(after.Elements, e => e is { Name: "Name", Value: "Sparky" });
        var greet = after.Elements.First(e => e.Name == "Begrüßen").Ref;
        Assert.StartsWith("Clicked", await _harness.Browser.ClickAsync(greet));
        Assert.Contains("Hallo, Sparky!", await _harness.Browser.ReadTextAsync());
    }

    [Fact]
    public async Task Navigate_ReturnsSnapshotWithAddressableElements()
    {
        var snapshot = await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("form.html"));

        Assert.Equal("Sparky Testformular", snapshot.Title);
        Assert.Contains(snapshot.Elements, e => e is { Role: "textbox", Name: "Name" });
        Assert.Contains(snapshot.Elements, e => e is { Role: "combobox", Name: "Team", Value: "Alpha" });
        Assert.Contains(snapshot.Elements, e => e is { Role: "checkbox", Value: "unchecked" });
        Assert.Contains(snapshot.Elements, e => e is { Role: "button", Name: "Begrüßen" });
        Assert.Contains(snapshot.Elements, e => e is { Role: "link", Name: "Zur zweiten Seite" });
        Assert.DoesNotContain(snapshot.Elements, e => e.Name == "Versteckt");
        Assert.Contains(snapshot.Elements, e => e is { Name: "Passwort", Value: "********" });
        Assert.DoesNotContain("geheim", SnapshotFormatter.Format(snapshot));
        Assert.Contains("Testformular", snapshot.TextExcerpt);
    }

    [Fact]
    public async Task TypeSelectAndClick_WorkWithTrustedEvents()
    {
        var snapshot = await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("form.html"));
        var name = snapshot.Elements.First(e => e.Name == "Name").Ref;
        var team = snapshot.Elements.First(e => e.Name == "Team").Ref;
        var greet = snapshot.Elements.First(e => e.Name == "Begrüßen").Ref;

        Assert.StartsWith("Typed", await _harness.Browser.TypeAsync(name, "Sparky", submit: false));
        Assert.StartsWith("Typed", await _harness.Browser.TypeAsync(team, "Beta", submit: false));
        Assert.StartsWith("Clicked", await _harness.Browser.ClickAsync(greet));

        var text = await _harness.Browser.ReadTextAsync();
        Assert.Contains("Hallo, Sparky! Team: Beta", text);
        Assert.Contains("trusted=true", text);

        var after = await _harness.Browser.SnapshotAsync();
        Assert.Equal("Sparky Testformular (6)", after.Title); // input events fired ("Sparky".Length)
        Assert.Equal(name, after.Elements.First(e => e.Name == "Name").Ref); // refs are stable
    }

    [Fact]
    public async Task Type_ReplacesExistingValue()
    {
        var snapshot = await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("form.html"));
        var name = snapshot.Elements.First(e => e.Name == "Name").Ref;
        await _harness.Browser.TypeAsync(name, "erste Eingabe", submit: false);
        await _harness.Browser.TypeAsync(name, "zweite", submit: false);

        var after = await _harness.Browser.SnapshotAsync();
        Assert.Equal("zweite", after.Elements.First(e => e.Name == "Name").Value);
    }

    [Fact]
    public async Task Type_WithSubmit_PressesEnter()
    {
        var snapshot = await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("form.html"));
        var name = snapshot.Elements.First(e => e.Name == "Name").Ref;

        await _harness.Browser.TypeAsync(name, "Enter-Test", submit: true);

        Assert.Contains("Abgesendet: Enter-Test", await _harness.Browser.ReadTextAsync());
    }

    [Fact]
    public async Task ClickLink_WaitsForNavigation()
    {
        var snapshot = await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("form.html"));
        var link = snapshot.Elements.First(e => e.Role == "link").Ref;

        var result = await _harness.Browser.ClickAsync(link);

        Assert.Contains("Zweite Seite", result);
        Assert.Equal("Zweite Seite", (await _harness.Browser.SnapshotAsync()).Title);
    }

    [Fact]
    public async Task UnknownRef_ReturnsHelpfulError()
    {
        await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("form.html"));
        Assert.Contains("not found", await _harness.Browser.ClickAsync("e999"));
        Assert.Contains("not found", await _harness.Browser.TypeAsync("e999", "x", false));
    }

    [Fact]
    public async Task ModalIframe_IsVisibleAndUsable_PageBehindIsHidden()
    {
        var snapshot = await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("overlay.html"));
        Assert.Contains(snapshot.Elements, e => e.Name == "Gefordert");
        Assert.DoesNotContain(snapshot.Elements, e => e.Name == "Menge"); // dialog closed

        await _harness.Browser.ClickAsync(snapshot.Elements.First(e => e.Name == "Dialog öffnen").Ref);
        await Task.Delay(300);
        var open = await _harness.Browser.SnapshotAsync();

        var menge = open.Elements.First(e => e.Name == "Menge");
        Assert.Matches(@"^f\d+:e\d+$", menge.Ref);
        Assert.Same(menge, open.Elements[0]); // dialog content comes first
        Assert.DoesNotContain(open.Elements, e => e.Name == "Gefordert"); // covered by the overlay
        Assert.Contains("Zeile 1 Bearbeiten", open.TextExcerpt);

        Assert.StartsWith("Typed", await _harness.Browser.TypeAsync(menge.Ref, "42", submit: false));
        Assert.StartsWith("Clicked", await _harness.Browser.ClickAsync(open.Elements.First(e => e.Name == "Speichern").Ref));
        Assert.Contains("Gespeichert: 42 trusted=true", await _harness.Browser.ReadTextAsync());
    }

    [Fact]
    public async Task StaleRef_AfterRerender_IsRemappedByRoleAndName()
    {
        var snapshot = await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("rerender.html"));
        var count = snapshot.Elements.First(e => e.Name == "Zählen").Ref;
        await _harness.Browser.ClickAsync(snapshot.Elements.First(e => e.Name == "Neu zeichnen").Ref);

        var result = await _harness.Browser.ClickAsync(count); // old ref, element was replaced

        Assert.StartsWith("Clicked", result);
        Assert.Contains("re-rendered", result);
        Assert.Contains("Gezählt: 1 trusted=true", await _harness.Browser.ReadTextAsync());
    }

    [Fact]
    public async Task StaleRef_Ambiguous_ReturnsErrorWithFreshSnapshot()
    {
        var snapshot = await _harness.Browser.NavigateAsync(BrowserHarness.TestPage("rerender.html"));
        var twice = snapshot.Elements.First(e => e.Name == "Doppelt").Ref;
        await _harness.Browser.ClickAsync(snapshot.Elements.First(e => e.Name == "Neu zeichnen").Ref);

        var result = await _harness.Browser.ClickAsync(twice);

        Assert.StartsWith("Error", result);
        Assert.Contains("page changed", result);
        Assert.Matches(@"\[e\d+\] button ""Zählen""", result);
    }

    [Fact]
    public async Task ToolboxOverRealBrowser_ProducesModelReadableOutput()
    {
        var box = new AgentToolbox(new Core.Persistence.FileKnowledgeBase(Path.Combine(_dir.Path, "kb")), _harness.Browser);

        var text = await box.BrowserNavigateAsync(BrowserHarness.TestPage("form.html"));

        Assert.Contains("Title: Sparky Testformular", text);
        Assert.Matches(@"\[e\d+\] button ""Begrüßen""", text);
    }
}

/// <summary>The browser profile (cookies, storage = logins) must survive restarts.</summary>
public sealed class BrowserProfilePersistenceTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task BrowserZoom_SurvivesNavigationAndRestart()
    {
        var profile = Path.Combine(_dir.Path, "profile");
        var settingsFile = Path.Combine(_dir.Path, "settings.json");
        var settings = new MySmartWorkSpace.Core.Persistence.FileUserSettings(settingsFile) { BrowserZoom = 1.4 };
        await using (var first = await BrowserHarness.StartAsync(profile, settings))
        {
            await first.Browser.NavigateAsync(BrowserHarness.TestPage("page2.html"));
            Assert.Equal(1.4, await first.ZoomAsync(), 2);
            await first.ZoomAsync(1.7);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (Math.Abs(settings.BrowserZoom - 1.7) > 0.01 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
            }

            Assert.Equal(1.7, settings.BrowserZoom, 2);
            var changed = settings.BrowserZoom;
            await first.Browser.NavigateAsync(BrowserHarness.TestPage("form.html"));
            Assert.Equal(changed, await first.ZoomAsync(), 2);
        }

        await BrowserHarness.WaitForProfileReleaseAsync(profile);
        await using var second = await BrowserHarness.StartAsync(profile, new MySmartWorkSpace.Core.Persistence.FileUserSettings(settingsFile));
        await second.Browser.NavigateAsync(BrowserHarness.TestPage("page2.html"));
        Assert.Equal(settings.BrowserZoom, await second.ZoomAsync(), 2);
    }

    [Fact]
    public async Task StorageSurvivesBrowserRestart()
    {
        var profile = Path.Combine(_dir.Path, "profile");
        await using (var first = await BrowserHarness.StartAsync(profile))
        {
            // Simulates a site storing a login token.
            await first.Browser.NavigateAsync(BrowserHarness.TestPage("page2.html"));
            await first.Browser.ExecuteForTestAsync("localStorage.setItem('grom', 'persistiert')");

            // Chromium writes localStorage to disk lazily (batched commit); on slow CI runners a fast shutdown
            // could drop the write. Give it time like a real session would have.
            await Task.Delay(TimeSpan.FromSeconds(3));
        }

        await BrowserHarness.WaitForProfileReleaseAsync(profile);

        await using var second = await BrowserHarness.StartAsync(profile);
        await second.Browser.NavigateAsync(BrowserHarness.TestPage("page2.html"));
        Assert.Contains("gespeichert=persistiert", await second.Browser.ReadTextAsync());
    }
}
