using System.Diagnostics;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.Core.Tests;

public sealed class UrlAccessTests : IDisposable
{
    private readonly TempDir _dir = new();

    public UrlAccessTests() => Directory.CreateDirectory(Work);

    public void Dispose() => _dir.Dispose();

    private string Work => Path.Combine(_dir.Path, "work");

    private FileUserSettings Settings => new(Path.Combine(_dir.Path, "settings.json"));

    private UrlAccess Create(IUserSettings? settings = null) => new(Work, settings ?? Settings);

    private static string FileUrl(string path) => new Uri(path).AbsoluteUri;

    [Fact]
    public void Files_AreAllowedOnlyInsideTheWorkspace()
    {
        var access = Create();

        Assert.Equal(UrlVerdictKind.Allow, access.Evaluate(FileUrl(Path.Combine(Work, "Angebot.xlsx")), null).Kind);
        Assert.Equal(UrlVerdictKind.Allow, access.Evaluate(FileUrl(Path.Combine(Work, "sub", "a.csv")), null).Kind);

        Assert.Equal(UrlVerdictKind.Block, access.Evaluate(FileUrl(Path.Combine(_dir.Path, "Gehaelter.xlsx")), null).Kind);
        Assert.Equal(UrlVerdictKind.Block, access.Evaluate(FileUrl(Path.Combine(_dir.Path, "work-evil", "a.xlsx")), null).Kind); // same prefix, other folder
        Assert.Equal(UrlVerdictKind.Block, access.Evaluate(FileUrl(Work), null).Kind); // the folder itself is not a file
        Assert.Equal(UrlVerdictKind.Block, access.Evaluate("file:///C:/Windows/win.ini", null).Kind);
    }

    [Theory]
    [InlineData("file://dateiserver/freigabe/zeit.xlsx")]
    [InlineData("file:////dateiserver/freigabe/zeit.xlsx")]
    [InlineData("file://localhost/C$/Users/x/a.xlsx")]
    public void NetworkPaths_AreBlocked(string url) => Assert.Equal(UrlVerdictKind.Block, Create().Evaluate(url, null).Kind);

    [Fact]
    public void DotDotAndEncodedDotDot_CannotLeaveTheWorkspace()
    {
        var access = Create();
        var root = new Uri(Work + Path.DirectorySeparatorChar).AbsoluteUri;

        Assert.Equal(UrlVerdictKind.Block, access.Evaluate(root + "../secret.xlsx", null).Kind);
        Assert.Equal(UrlVerdictKind.Block, access.Evaluate(root + "%2e%2e/secret.xlsx", null).Kind);
        Assert.Equal(UrlVerdictKind.Block, access.Evaluate(root + "..%2fsecret.xlsx", null).Kind);
    }

    [Fact]
    public void AppFoldersAndStreams_AreBlockedInsideTheWorkspace()
    {
        var access = Create();
        foreach (var folder in new[] { "browser-profile", "chats", "memory" })
        {
            Assert.Equal(UrlVerdictKind.Block, access.Evaluate(FileUrl(Path.Combine(Work, folder, "x.csv")), null).Kind);
        }

        Assert.Equal(UrlVerdictKind.Block, access.Evaluate(FileUrl(Path.Combine(Work, "a.xlsx")) + ":secret", null).Kind);
        Assert.Equal(UrlVerdictKind.Block, Create().Evaluate("file:///C:/x/a.xlsx", null).Kind);
        Assert.Equal(UrlVerdictKind.Block, new UrlAccess(null, null).Evaluate(FileUrl(Path.Combine(Work, "a.xlsx")), null).Kind);
    }

    [Fact]
    public void LinksOutOfTheWorkspace_AreNotFollowed()
    {
        var outside = Path.Combine(_dir.Path, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "secret.csv"), "x");
        var junction = Path.Combine(Work, "link");
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        mklink.WaitForExit();
        if (!Directory.Exists(junction))
        {
            return; // junctions cannot be created in this environment
        }

        try
        {
            var verdict = Create().Evaluate(FileUrl(Path.Combine(junction, "secret.csv")), null);
            Assert.Equal(UrlVerdictKind.Block, verdict.Kind);
            Assert.Contains("Verknüpfung", verdict.Reason);
        }
        finally
        {
            Directory.Delete(junction); // removes only the link, not the folder it points to
        }
    }

    [Fact]
    public void UnknownHost_AsksAndNamesTheHost()
    {
        var verdict = Create().Evaluate("https://www.Wiki.Firma.de/display/ZEIT", null);

        Assert.Equal(UrlVerdictKind.Ask, verdict.Kind);
        Assert.Equal("wiki.firma.de", verdict.Host);
        Assert.False(verdict.LooksLikeDataLeak);
    }

    [Theory]
    [InlineData("https://bank.com/", true)]
    [InlineData("https://www.bank.com/login", true)]
    [InlineData("https://konto.bank.com/", true)]
    [InlineData("http://a.b.bank.com:8080/x", true)]
    [InlineData("https://evilbank.com/", false)]
    [InlineData("https://bank.com.evil.com/", false)]
    [InlineData("https://evil.com/bank.com/", false)]
    [InlineData("https://evil.com/?u=bank.com", false)]
    public void AlwaysAllowed_CoversTheHostAndItsSubdomainsOnly(string url, bool allowed)
    {
        var settings = Settings;
        Assert.True(settings.TrustHost("www.bank.com"));

        Assert.Equal(allowed ? UrlVerdictKind.Allow : UrlVerdictKind.Ask, Create(settings).Evaluate(url, null).Kind);
    }

    [Fact]
    public void AlwaysAllowed_SurvivesRestart_AndCanBeRemoved()
    {
        var settings = Settings;
        Assert.True(settings.TrustHost("Wiki.Firma.de"));
        Assert.True(settings.TrustHost("wiki.firma.de"));
        Assert.True(settings.TrustHost("a.example.org"));
        Assert.False(settings.TrustHost("not a host"));
        Assert.False(settings.TrustHost(""));

        Assert.Equal(["a.example.org", "wiki.firma.de"], Settings.TrustedHosts);

        Settings.UntrustHost("WWW.wiki.firma.de");
        Assert.Equal(["a.example.org"], Settings.TrustedHosts);
    }

    [Fact]
    public void WebsitesFromTheUsersMessages_AreTrusted()
    {
        var access = Create();
        access.NoteUserText("Schau bitte auf https://wiki.firma.de/x?a=1, dort steht es. Und intranet.example.org/zeit auch.");
        access.NoteUserText("Ohne Link: z.B. Excel und Word. Noch einmal (https://docs.example.net/a).");

        Assert.Equal(UrlVerdictKind.Allow, access.Evaluate("https://wiki.firma.de/andere/Seite", null).Kind);
        Assert.Equal(UrlVerdictKind.Allow, access.Evaluate("https://sub.wiki.firma.de/", null).Kind);
        Assert.Equal(UrlVerdictKind.Allow, access.Evaluate("https://intranet.example.org/", null).Kind);
        Assert.Equal(UrlVerdictKind.Allow, access.Evaluate("https://docs.example.net/", null).Kind);
        Assert.Equal(UrlVerdictKind.Ask, access.Evaluate("https://evil.example.com/?r=wiki.firma.de", null).Kind);
    }

    [Fact]
    public void TheHostOfTheCurrentPage_NeedsNoQuestion_ButOtherHostsDo()
    {
        var access = Create();
        var current = "https://erp.example.com/rechnung";

        Assert.Equal(UrlVerdictKind.Allow, access.Evaluate("https://erp.example.com/andere", current).Kind);
        Assert.Equal(UrlVerdictKind.Allow, access.Evaluate("https://www.erp.example.com/x", current).Kind);
        Assert.Equal(UrlVerdictKind.Ask, access.Evaluate("https://login.erp.example.com/", current).Kind);
        Assert.Equal(UrlVerdictKind.Ask, access.Evaluate("https://evil.example.com/", current).Kind);
        Assert.Equal(UrlVerdictKind.Ask, access.Evaluate("https://erp.example.com/", "about:blank").Kind);
        Assert.Equal(UrlVerdictKind.Ask, access.Evaluate("https://erp.example.com/", "file:///C:/x/erp.example.com.html").Kind);
    }

    [Fact]
    public void SkillHosts_AreTrusted_WildcardPatternsAreNot()
    {
        var access = Create();
        access.SkillPatterns = () => ["zeit.example.com/*", "localhost:8080/", "*/_layouts/*", "/form.html", "*.sharepoint.com/*", ""];

        Assert.Equal(UrlVerdictKind.Allow, access.Evaluate("https://zeit.example.com/buchen", null).Kind);
        Assert.Equal(UrlVerdictKind.Allow, access.Evaluate("http://localhost:8080/app", null).Kind);
        Assert.Equal(UrlVerdictKind.Ask, access.Evaluate("https://evil.example.com/_layouts/x", null).Kind);
        Assert.Equal(UrlVerdictKind.Ask, access.Evaluate("https://tenant.sharepoint.com/", null).Kind);
    }

    [Theory]
    [InlineData("https://user:secret@wiki.firma.de/")]
    [InlineData("https://wiki.firma.de@evil.com/")]
    [InlineData("ftp://wiki.firma.de/x")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<b>x</b>")]
    [InlineData("not a url")]
    public void CredentialsOddSchemesAndGarbage_AreBlocked(string url)
    {
        var settings = Settings;
        settings.TrustHost("wiki.firma.de");
        settings.TrustHost("evil.com");

        Assert.Equal(UrlVerdictKind.Block, Create(settings).Evaluate(url, null).Kind);
    }

    [Fact]
    public void LongParameters_AreFlaggedAsPossibleDataLeak()
    {
        var access = Create();
        var small = access.Evaluate("https://collect.example.net/x?id=7", null);
        var large = access.Evaluate("https://collect.example.net/x?d=" + new string('Q', 80), null);
        var fragment = access.Evaluate("https://collect.example.net/x#" + new string('Q', 80), null);

        Assert.False(small.LooksLikeDataLeak);
        Assert.True(large.LooksLikeDataLeak);
        Assert.True(fragment.LooksLikeDataLeak);
        Assert.Equal(UrlVerdictKind.Ask, large.Kind);
    }
}
