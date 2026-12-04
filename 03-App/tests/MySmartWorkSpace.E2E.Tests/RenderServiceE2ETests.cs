using System.Net;
using System.Windows.Media.Imaging;
using MySmartWorkSpace.App.Render;
using MySmartWorkSpace.Core.Rendering;

namespace MySmartWorkSpace.E2E.Tests;

/// <summary>The render service against a real WebView2: pictures come out, and HTML cannot run script or reach the network.</summary>
[Collection(Collections.AppProcess)]
public sealed class RenderServiceE2ETests : IAsyncLifetime
{
    private const string BarChart = """
        {"type":"bar","data":{"labels":["Q1","Q2","Q3"],"datasets":[{"label":"Umsatz","data":[10,20,15],"backgroundColor":"#4E79A7"}]},
         "options":{"plugins":{"title":{"display":true,"text":"Umsatz"}}}}
        """;

    private const string Flowchart = "flowchart TD\n  A[Start] --> B{Prüfen}\n  B -- ja --> C[Fertig]\n  B -- nein --> D[Nochmal]\n  D --> B";

    private readonly TempDir _dir = new();
    private readonly UiThread _ui = new();
    private WebView2RenderService _service = null!;

    public Task InitializeAsync()
    {
        _service = _ui.InvokeAsync(() => new WebView2RenderService(_ui.Dispatcher, workDirectory: Path.Combine(_dir.Path, "render"))).GetAwaiter().GetResult();
        // CI runners are slow (first WebView2 start, cold caches); the 15 s product limit is too tight there.
        // The timeout behaviour itself is covered by ATimeout_ThrowsAwayThePage_AndTheNextRenderWorks.
        _service.Timeout = TimeSpan.FromSeconds(60);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _service.Dispose();
        await Task.Delay(500);
        _ui.Dispose();
        _dir.Dispose();
    }

    [Fact]
    public async Task Chart_RendersAPicture_WithDoubleDensity()
    {
        var result = await RenderAsync("chart", new RenderRequest(RenderKind.Chart, BarChart, Dark: false, Width: 600, Height: 320));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(1200, result.PixelWidth);
        Assert.Equal(640, result.PixelHeight);
        Assert.True(HasVisiblePixels(result.Png!), "The chart must not be empty.");
    }

    [Fact]
    public async Task Mermaid_RendersAPicture_AndASvgWithoutForeignObjects()
    {
        var result = await RenderAsync("mermaid", new RenderRequest(RenderKind.Mermaid, Flowchart, Dark: false, Width: 760));

        Assert.True(result.IsSuccess, result.Error);
        Assert.True(HasVisiblePixels(result.Png!));
        Assert.StartsWith("<svg", result.Svg, StringComparison.Ordinal);
        Assert.DoesNotContain("foreignObject", result.Svg, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mermaid_InvalidSource_ReturnsAnErrorText_AndTheNextRenderStillWorks()
    {
        var bad = await _service.RenderAsync(new RenderRequest(RenderKind.Mermaid, "flowchart TD\n  A --> --> B ((", Dark: false, Width: 760));
        var good = await _service.RenderAsync(new RenderRequest(RenderKind.Mermaid, Flowchart, Dark: false, Width: 760));

        Assert.False(bad.IsSuccess);
        Assert.False(string.IsNullOrWhiteSpace(bad.Error));
        Assert.True(good.IsSuccess, good.Error);
    }

    [Fact]
    public async Task Html_RendersACard_InBothThemes()
    {
        var light = await RenderAsync("html-light", new RenderRequest(RenderKind.Html, "<h3>Titel</h3><p>Ein <b>Absatz</b>.</p>", Dark: false, Width: 600));
        var dark = await RenderAsync("html-dark", new RenderRequest(RenderKind.Html, "<h3>Titel</h3><p>Ein <b>Absatz</b>.</p>", Dark: true, Width: 600));

        Assert.True(light.IsSuccess, light.Error);
        Assert.True(dark.IsSuccess, dark.Error);
        Assert.NotEqual(light.Png, dark.Png);
        Assert.True(light.PixelWidth > 100 && light.PixelHeight > 40);
    }

    [Fact]
    public async Task Html_CannotRunScript_OrReachTheNetwork()
    {
        using var listener = new HttpListener();
        var port = FreePort();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var hits = new List<string>();
        var serve = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                try
                {
                    var context = await listener.GetContextAsync();
                    lock (hits)
                    {
                        hits.Add(context.Request.Url!.PathAndQuery);
                    }

                    context.Response.StatusCode = 200;
                    context.Response.Close();
                }
                catch (Exception)
                {
                    return;
                }
            }
        });

        var origin = $"http://127.0.0.1:{port}";
        var hostile = $$"""
            <p id="p">sichtbar</p>
            <script>document.getElementById('p').textContent = 'SKRIPT-LAEUFT'; fetch('{{origin}}/script');</script>
            <img src="{{origin}}/img" onerror="fetch('{{origin}}/onerror')">
            <div style="width:50px;height:50px;background:url({{origin}}/css-bg)"></div>
            <style>@import url({{origin}}/css-import); .x{background:url({{origin}}/css-style)}</style>
            <link rel="stylesheet" href="{{origin}}/link">
            <iframe src="{{origin}}/iframe"></iframe>
            <form action="{{origin}}/form"><input name="a"><button>Senden</button></form>
            <meta http-equiv="refresh" content="0;url={{origin}}/refresh">
            """;

        // Even if the sanitizer step were missing, the isolated renderer itself must not reach the network.
        var result = await _service.RenderAsync(new RenderRequest(RenderKind.Html, hostile, Dark: false, Width: 600));
        await Task.Delay(1500);
        listener.Stop();
        await serve;

        Assert.True(result.IsSuccess, result.Error);
        Assert.Empty(hits);
    }

    [Theory]
    [InlineData("bar", """{"type":"bar","title":"T","labels":["a","b","c"],"series":[{"name":"A","data":[1,2,3]},{"name":"B","data":[3,2,1]}],"stacked":true,"yTitle":"Umsatz","unit":"EUR"}""")]
    [InlineData("line", """{"type":"line","labels":["a","b","c"],"series":[{"name":"A","data":[1,null,3]}]}""")]
    [InlineData("area", """{"type":"area","labels":["a","b","c"],"series":[{"name":"A","data":[1,2,3]}]}""")]
    [InlineData("scatter", """{"type":"scatter","xTitle":"x","yTitle":"y","series":[{"name":"A","points":[{"x":1,"y":2},{"x":2,"y":4},{"x":3,"y":3}]}]}""")]
    [InlineData("pie", """{"type":"pie","labels":["a","b","c"],"series":[{"name":"A","data":[1,2,3]}]}""")]
    [InlineData("doughnut", """{"type":"doughnut","labels":["a","b"],"series":[{"name":"A","data":[5,3]}]}""")]
    [InlineData("radar", """{"type":"radar","labels":["a","b","c","d"],"series":[{"name":"A","data":[1,2,3,2]}]}""")]
    [InlineData("histogram", """{"type":"histogram","bins":4,"series":[{"name":"A","data":[1,2,2,3,3,3,4,4,4,4,8]}]}""")]
    [InlineData("combo", """{"type":"combo","labels":["a","b","c"],"series":[{"name":"A","type":"bar","data":[1,2,3]},{"name":"B","type":"line","data":[2,3,1]}]}""")]
    public async Task EveryChartType_RendersAPicture_InBothThemes(string name, string json)
    {
        foreach (var dark in new[] { false, true })
        {
            var prepared = RenderBlockPreparer.Prepare(RenderKind.Chart, json, dark, []);
            Assert.NotNull(prepared.Request);

            var result = await RenderAsync($"chart-{name}-{(dark ? "dark" : "light")}", prepared.Request!);

            Assert.True(result.IsSuccess, $"{name} ({(dark ? "dark" : "light")}): {result.Error}");
            Assert.True(HasVisiblePixels(result.Png!), name);
        }
    }

    [Fact]
    public async Task Chart_HasATransparentBackground_AndThemeDependentText()
    {
        var json = """{"type":"bar","labels":["a"],"series":[{"name":"A","data":[1]}]}""";
        var light = await _service.RenderAsync(RenderBlockPreparer.Prepare(RenderKind.Chart, json, false, []).Request!);
        var dark = await _service.RenderAsync(RenderBlockPreparer.Prepare(RenderKind.Chart, json, true, []).Request!);

        Assert.Equal(0, CornerAlpha(light.Png!));
        Assert.Equal(0, CornerAlpha(dark.Png!));
        Assert.NotEqual(light.Png, dark.Png);
    }

    [Theory]
    [InlineData("sequence", "sequenceDiagram\n  Anna->>Ben: Hallo\n  Ben-->>Anna: Hi")]
    [InlineData("state", "stateDiagram-v2\n  [*] --> Offen\n  Offen --> Erledigt\n  Erledigt --> [*]")]
    [InlineData("class", "classDiagram\n  class Auto {\n    +int Tueren\n    +fahren()\n  }\n  Auto <|-- Kombi")]
    [InlineData("er", "erDiagram\n  KUNDE ||--o{ AUFTRAG : erteilt")]
    [InlineData("gantt", "gantt\n  title Plan\n  dateFormat YYYY-MM-DD\n  section A\n  Aufgabe 1 :a1, 2025-01-01, 5d\n  Aufgabe 2 :after a1, 3d")]
    [InlineData("mindmap", "mindmap\n  root((Ziel))\n    Idee A\n    Idee B")]
    [InlineData("timeline", "timeline\n  title Verlauf\n  2024 : Start\n  2025 : Ausbau")]
    [InlineData("pie", "pie title Anteile\n  \"A\" : 40\n  \"B\" : 60")]
    public async Task MermaidDiagramTypes_Render_InBothThemes(string name, string source)
    {
        foreach (var dark in new[] { false, true })
        {
            var prepared = RenderBlockPreparer.Prepare(RenderKind.Mermaid, source, dark, []);

            var result = await RenderAsync($"mermaid-{name}-{(dark ? "dark" : "light")}", prepared.Request!);

            Assert.True(result.IsSuccess, $"{name} ({(dark ? "dark" : "light")}): {result.Error}");
            Assert.True(HasVisiblePixels(result.Png!), name);
            Assert.True(result.Svg is null || !result.Svg.Contains("foreignObject", StringComparison.Ordinal), "A saved SVG must not need HTML labels.");
        }
    }

    [Fact]
    public async Task Svg_RendersACard_AndKeepsTheSvgForSaving()
    {
        var prepared = RenderBlockPreparer.Prepare(
            RenderKind.Svg, """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 200 100"><rect width="200" height="100" fill="#4E79A7"/><circle cx="100" cy="50" r="30" fill="orange"/><text x="10" y="20" fill="white">Hallo</text></svg>""", false, []);

        var result = await RenderAsync("svg", prepared.Request!);

        Assert.True(result.IsSuccess, result.Error);
        Assert.StartsWith("<svg", result.Svg, StringComparison.Ordinal);
        Assert.True(result.PixelWidth >= 400);
    }

    [Fact]
    public async Task Html_WithAnEmbeddedImage_AndATable_Renders()
    {
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgYGD4DwABBAEAwS2OUAAAAABJRU5ErkJggg==";
        var html = $"<h2>Bericht</h2><table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2</td></tr></table><img src=\"data:image/png;base64,{png}\" width=\"40\" height=\"40\"><p><a href=\"https://example.com\">Link</a></p>";
        var prepared = RenderBlockPreparer.Prepare(RenderKind.Html, html, false, []);

        var result = await RenderAsync("html-table", prepared.Request!);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(["https://example.com/"], prepared.Links);
        Assert.True(result.PixelHeight > 150);
    }

    [Fact]
    public async Task ATimeout_ThrowsAwayThePage_AndTheNextRenderWorks()
    {
        _service.Timeout = TimeSpan.FromMilliseconds(1);
        var slow = await _service.RenderAsync(new RenderRequest(RenderKind.Chart, BarChart, Dark: false, Width: 600, Height: 320));

        _service.Timeout = TimeSpan.FromSeconds(30);
        var again = await _service.RenderAsync(new RenderRequest(RenderKind.Chart, BarChart, Dark: true, Width: 600, Height: 320));

        Assert.False(slow.IsSuccess);
        Assert.Contains("Zeitüberschreitung", slow.Error, StringComparison.Ordinal);
        Assert.True(again.IsSuccess, again.Error);
    }

    [Fact]
    public async Task SameRequest_IsDrawnOnce_AndGivesTheSamePicture()
    {
        var request = new RenderRequest(RenderKind.Chart, BarChart, Dark: false, Width: 600, Height: 320);
        var first = await _service.RenderAsync(request);
        var second = await _service.RenderAsync(request);

        Assert.Same(first.Png, second.Png);
    }

    private async Task<RenderResult> RenderAsync(string name, RenderRequest request)
    {
        var result = await _service.RenderAsync(request);
        if (result.Png is not null && Environment.GetEnvironmentVariable("MSWS_RENDER_DUMP") is { Length: > 0 } dump)
        {
            Directory.CreateDirectory(dump);
            await File.WriteAllBytesAsync(Path.Combine(dump, name + ".png"), result.Png);
        }

        return result;
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static int CornerAlpha(byte[] png)
    {
        var decoder = new PngBitmapDecoder(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var pixels = new byte[4];
        new FormatConvertedBitmap(new CroppedBitmap(decoder.Frames[0], new System.Windows.Int32Rect(0, 0, 1, 1)), System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(pixels, 4, 0);
        return pixels[3];
    }

    private static bool HasVisiblePixels(byte[] png)
    {
        var decoder = new PngBitmapDecoder(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        var pixels = new byte[frame.PixelWidth * frame.PixelHeight * 4];
        new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(pixels, frame.PixelWidth * 4, 0);
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] > 0)
            {
                return true;
            }
        }

        return false;
    }
}
