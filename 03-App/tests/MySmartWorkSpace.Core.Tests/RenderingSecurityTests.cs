using MySmartWorkSpace.Core.Rendering;

namespace MySmartWorkSpace.Core.Tests;

public sealed class ImageSourcePolicyTests : IDisposable
{
    private const string TinyPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgYGD4DwABBAEAwS2OUAAAAABJRU5ErkJggg==";

    private readonly TempDir _dir = new();
    private readonly string _root;
    private readonly string _outside;

    public ImageSourcePolicyTests()
    {
        _root = Path.Combine(_dir.Path, "project");
        _outside = Path.Combine(_dir.Path, "secret");
        Directory.CreateDirectory(Path.Combine(_root, "sub"));
        Directory.CreateDirectory(_outside);
        File.WriteAllBytes(Path.Combine(_root, "chart.png"), Convert.FromBase64String(TinyPng));
        File.WriteAllBytes(Path.Combine(_root, "sub", "a.JPG"), Convert.FromBase64String(TinyPng));
        File.WriteAllBytes(Path.Combine(_root, "notes.txt"), [1]);
        File.WriteAllBytes(Path.Combine(_outside, "passwords.png"), Convert.FromBase64String(TinyPng));
    }

    public void Dispose() => _dir.Dispose();

    private ImageLocation Classify(string? source) => ImageSourcePolicy.Classify(source, [_root]);

    [Theory]
    [InlineData("chart.png")]
    [InlineData("sub/a.JPG")]
    [InlineData("./sub/../chart.png")]
    public void RelativePaths_InsideTheProject_AreShown(string relative)
    {
        var source = Classify(relative);

        Assert.Equal(ImageSourceKind.LocalFile, source.Kind);
        Assert.StartsWith(_root, source.Path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AbsolutePath_InsideTheProject_IsShown_AndFileUrlToo()
    {
        Assert.Equal(ImageSourceKind.LocalFile, Classify(Path.Combine(_root, "chart.png")).Kind);
        Assert.Equal(ImageSourceKind.LocalFile, Classify(new Uri(Path.Combine(_root, "chart.png")).AbsoluteUri).Kind);
    }

    [Theory]
    [InlineData(@"..\secret\passwords.png")]
    [InlineData("../secret/passwords.png")]
    [InlineData(@"sub\..\..\secret\passwords.png")]
    public void ParentTraversal_IsBlocked(string relative) => Assert.Equal(ImageSourceKind.Blocked, Classify(relative).Kind);

    [Fact]
    public void FilesOutsideTheProject_AreBlocked()
    {
        Assert.Equal(ImageSourceKind.Blocked, Classify(Path.Combine(_outside, "passwords.png")).Kind);
        Assert.Equal(ImageSourceKind.Blocked, Classify(new Uri(Path.Combine(_outside, "passwords.png")).AbsoluteUri).Kind);
        Assert.Equal(ImageSourceKind.Blocked, Classify(@"C:\Windows\System32\config\SAM").Kind);
    }

    [Theory]
    [InlineData(@"\\server\share\a.png")]
    [InlineData("//server/share/a.png")]
    [InlineData(@"\\?\C:\x\a.png")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData("file://server/share/a.png")]
    public void NetworkAndDevicePaths_AreBlocked(string source) => Assert.Equal(ImageSourceKind.Blocked, Classify(source).Kind);

    [Fact]
    public void AlternateDataStreams_AndWildcards_AreBlocked()
    {
        Assert.Equal(ImageSourceKind.Blocked, Classify("chart.png:evil").Kind);
        Assert.Equal(ImageSourceKind.Blocked, Classify("*.png").Kind);
        Assert.Equal(ImageSourceKind.Blocked, Classify("chart?.png").Kind);
    }

    [Fact]
    public void OnlyImageFiles_AreShown_AndMissingFilesAreReported()
    {
        Assert.Equal(ImageSourceKind.Blocked, Classify("notes.txt").Kind);
        Assert.Equal(ImageSourceKind.Blocked, Classify("missing.png").Kind);
    }

    [Theory]
    [InlineData("browser-profile")]
    [InlineData("chats")]
    [InlineData("MEMORY")]
    public void OwnDataFolders_AreNeverShown(string folder)
    {
        Directory.CreateDirectory(Path.Combine(_root, folder));
        File.WriteAllBytes(Path.Combine(_root, folder, "x.png"), Convert.FromBase64String(TinyPng));

        Assert.Equal(ImageSourceKind.Blocked, Classify(folder + "/x.png").Kind);
    }

    [Fact]
    public void Junction_InsideTheProject_IsNotFollowed()
    {
        var link = Path.Combine(_root, "linked");
        var created = CreateJunction(link, _outside);
        if (!created)
        {
            return; // junctions not available on this machine
        }

        try
        {
            Assert.Equal(ImageSourceKind.Blocked, Classify("linked/passwords.png").Kind);
        }
        finally
        {
            Directory.Delete(link); // removes only the junction, not its target
        }
    }

    [Fact]
    public void WithoutAllowedFolder_NoLocalFileIsShown() =>
        Assert.Equal(ImageSourceKind.Blocked, ImageSourcePolicy.Classify("chart.png", []).Kind);

    [Fact]
    public void DataUrl_WithAnImage_IsShown_WithItsBytes()
    {
        var source = Classify("data:image/png;base64," + TinyPng);

        Assert.Equal(ImageSourceKind.DataUrl, source.Kind);
        Assert.Equal(Convert.FromBase64String(TinyPng), source.Data);
    }

    [Theory]
    [InlineData("data:image/svg+xml;base64,PHN2Zz48L3N2Zz4=")]
    [InlineData("data:text/html;base64,PGgxPng8L2gxPg==")]
    [InlineData("data:image/png;base64,@@@@")]
    [InlineData("data:image/png,rawbytes")]
    public void DataUrl_ThatIsNoPlainImage_IsBlocked(string source) => Assert.Equal(ImageSourceKind.Blocked, Classify(source).Kind);

    [Fact]
    public void DataUrl_ThatIsTooLarge_IsBlocked()
    {
        var huge = "data:image/png;base64," + new string('A', (RenderLimits.MaxDataUrlBytes / 3 * 4) + 100);

        Assert.Equal(ImageSourceKind.Blocked, Classify(huge).Kind);
    }

    [Fact]
    public void Https_WaitsForAClick_ShowingTheHost()
    {
        var source = Classify("https://Example.com/a/b.png?x=1");

        Assert.Equal(ImageSourceKind.Web, source.Kind);
        Assert.Equal("example.com", source.Host);
        Assert.Equal("https://example.com/a/b.png?x=1", source.Url);
    }

    [Theory]
    [InlineData("http://example.com/a.png")]
    [InlineData("ftp://example.com/a.png")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    [InlineData(null)]
    public void OtherSources_AreBlocked(string? source) => Assert.Equal(ImageSourceKind.Blocked, Classify(source).Kind);

    private static bool CreateJunction(string link, string target)
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
            using var process = System.Diagnostics.Process.Start(start)!;
            process.WaitForExit();
            return process.ExitCode == 0 && Directory.Exists(link);
        }
        catch (Exception)
        {
            return false;
        }
    }
}

public sealed class HtmlSanitizingTests
{
    [Fact]
    public void NormalHtml_KeepsItsStructure()
    {
        var result = HtmlSanitizing.SanitizeHtml("<h2>Titel</h2><p>Ein <b>fetter</b> <a href=\"https://example.com/x\">Link</a></p><table><tr><th>A</th><td>1</td></tr></table>");

        Assert.Null(result.Error);
        Assert.Contains("<h2>Titel</h2>", result.Html, StringComparison.Ordinal);
        Assert.Contains("<b>fetter</b>", result.Html, StringComparison.Ordinal);
        Assert.Contains("<table>", result.Html, StringComparison.Ordinal);
        Assert.Equal(["https://example.com/x"], result.Links);
    }

    [Theory]
    [InlineData("<script>alert(1)</script>", "script")]
    [InlineData("<img src=\"x\" onerror=\"alert(1)\">", "onerror")]
    [InlineData("<p onclick=\"alert(1)\">hi</p>", "onclick")]
    [InlineData("<iframe src=\"https://evil.example\"></iframe>", "iframe")]
    [InlineData("<form action=\"https://evil.example\"><input name=a></form>", "form")]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0;url=https://evil.example\">", "refresh")]
    [InlineData("<link rel=\"stylesheet\" href=\"https://evil.example/x.css\">", "evil.example")]
    [InlineData("<object data=\"x\"></object><embed src=\"x\">", "embed")]
    [InlineData("<base href=\"https://evil.example/\">", "evil.example")]
    [InlineData("<svg onload=\"alert(1)\"></svg>", "onload")]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>", "javascript")]
    [InlineData("<a href=\"data:text/html,<script>alert(1)</script>\">x</a>", "data:")]
    [InlineData("<p style=\"background:url(https://evil.example/x)\">x</p>", "evil.example")]
    [InlineData("<p style=\"width:expression(alert(1))\">x</p>", "expression")]
    [InlineData("<style>@import url(https://evil.example/x.css);</style>", "evil.example")]
    [InlineData("<style>p{background:url(https://evil.example/x.png)}</style>", "evil.example")]
    [InlineData("<img src=\"https://evil.example/pixel.png\">", "evil.example")]
    [InlineData("<img src=\"//evil.example/pixel.png\">", "evil.example")]
    [InlineData("<img src=\"file:///C:/Windows/win.ini\">", "win.ini")]
    [InlineData("<div data-x=\"1\" id=\"a\">x</div>", "data-x")]
    public void DangerousParts_AreRemoved(string html, string forbidden)
    {
        var result = HtmlSanitizing.SanitizeHtml(html, _ => null);

        Assert.DoesNotContain(forbidden, result.Html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Images_WithDataUrl_Stay_AndLocalOnesAreResolvedByTheApp()
    {
        const string data = "data:image/png;base64,iVBORw0KGgo=";

        var result = HtmlSanitizing.SanitizeHtml(
            $"<img src=\"{data}\"><img src=\"charts/a.png\"><img src=\"charts/missing.png\">",
            source => source == "charts/a.png" ? "data:image/png;base64,QUJD" : null);

        Assert.Contains(data, result.Html, StringComparison.Ordinal);
        Assert.Contains("QUJD", result.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("missing", result.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void Links_AreCollected_OnlyHttpOnes_AndAtMostTen()
    {
        var anchors = string.Concat(Enumerable.Range(0, 15).Select(i => $"<a href=\"https://example.com/{i}\">l{i}</a>"));
        var result = HtmlSanitizing.SanitizeHtml(anchors + "<a href=\"mailto:a@b.de\">m</a><a href=\"javascript:1\">j</a>");

        Assert.Equal(10, result.Links.Count);
        Assert.All(result.Links, l => Assert.StartsWith("https://example.com/", l, StringComparison.Ordinal));
    }

    [Fact]
    public void EmptyOrHugeHtml_ReturnsAnError()
    {
        Assert.NotNull(HtmlSanitizing.SanitizeHtml("  ").Error);
        Assert.NotNull(HtmlSanitizing.SanitizeHtml(new string('x', RenderLimits.MaxHtmlSource + 1)).Error);
    }

    [Fact]
    public void Svg_KeepsShapes_AndGetsAPixelSize()
    {
        var result = HtmlSanitizing.SanitizeSvg("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 200 100"><rect x="0" y="0" width="50" height="50" fill="red"/><text x="5" y="5">Hi</text></svg>""");

        Assert.Null(result.Error);
        Assert.Contains("<rect", result.Svg, StringComparison.Ordinal);
        Assert.Contains("width=\"200\"", result.Svg, StringComparison.Ordinal);
        Assert.Contains("height=\"100\"", result.Svg, StringComparison.Ordinal);
        Assert.Contains("http://www.w3.org/2000/svg", result.Svg, StringComparison.Ordinal);
    }

    [Fact]
    public void Svg_WithoutNamespace_Works_AndWithoutSizeGetsADefault()
    {
        var result = HtmlSanitizing.SanitizeSvg("<svg><circle cx=\"10\" cy=\"10\" r=\"5\"/></svg>");

        Assert.Null(result.Error);
        Assert.Contains("http://www.w3.org/2000/svg", result.Svg, StringComparison.Ordinal);
        Assert.Contains("width=\"600\"", result.Svg, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><script>alert(1)</script><rect width="1" height="1"/></svg>""", "script")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg" onload="alert(1)"><rect width="1" height="1"/></svg>""", "onload")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><rect width="1" height="1" onclick="alert(1)"/></svg>""", "onclick")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><foreignObject><div>x</div></foreignObject></svg>""", "foreignObject")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><image href="https://evil.example/p.png"/></svg>""", "evil.example")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink"><use xlink:href="https://evil.example/x.svg#a"/></svg>""", "evil.example")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><rect width="1" height="1" fill="url(https://evil.example/x)"/></svg>""", "evil.example")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><style>@import url(https://evil.example/x.css);</style></svg>""", "evil.example")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><a href="javascript:alert(1)"><rect width="1" height="1"/></a></svg>""", "javascript")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><animate attributeName="href" values="javascript:alert(1)"/></svg>""", "animate")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><set attributeName="onmouseover" to="alert(1)"/></svg>""", "<set")]
    public void Svg_DangerousParts_AreRemoved(string svg, string forbidden)
    {
        var result = HtmlSanitizing.SanitizeSvg(svg);

        Assert.Null(result.Error);
        Assert.DoesNotContain(forbidden, result.Svg, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Svg_LocalReferences_AndDataImages_AreKept()
    {
        var result = HtmlSanitizing.SanitizeSvg("""
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 10 10">
              <defs><linearGradient id="g"><stop offset="0" stop-color="red"/></linearGradient><rect id="r" width="2" height="2"/></defs>
              <use xlink:href="#r"/><rect width="5" height="5" fill="url(#g)"/>
              <image href="data:image/png;base64,iVBORw0KGgo=" width="2" height="2"/>
            </svg>
            """);

        Assert.Null(result.Error);
        Assert.Contains("url(#g)", result.Svg, StringComparison.Ordinal);
        Assert.Contains("#r", result.Svg, StringComparison.Ordinal);
        Assert.Contains("data:image/png", result.Svg, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<p>kein svg</p>")]
    [InlineData("<svg><rect></svg>")]
    [InlineData("""<!DOCTYPE svg [<!ENTITY x SYSTEM "file:///C:/Windows/win.ini">]><svg xmlns="http://www.w3.org/2000/svg"><text>&x;</text></svg>""")]
    public void Svg_Invalid_ReturnsAnError(string svg) => Assert.NotNull(HtmlSanitizing.SanitizeSvg(svg).Error);
}
