using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MySmartWorkSpace.App.Markdown;
using MySmartWorkSpace.App.Render;

namespace MySmartWorkSpace.App.Tests;

/// <summary>Chart/diagram/html/svg blocks and images in the Markdown renderer (with a fake render service; the real one is covered by the E2E tests).</summary>
[Collection("RenderServices")]
public sealed class RenderedBlocksTests : IDisposable
{
    private const string ValidChart = """{"type":"bar","labels":["a","b"],"series":[{"name":"A","data":[1,2]}]}""";
    private const string TinyPngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgYGD4DwABBAEAwS2OUAAAAABJRU5ErkJggg==";

    private readonly FakeRenderService _service = new();
    private readonly TempDir _dir = new();

    public void Dispose()
    {
        RenderServices.Current = null;
        MarkdownRenderer.ImageRoots = [];
        _dir.Dispose();
    }

    [Fact]
    public void ChartBlock_BecomesAPicture_WhenARenderServiceExists() => Sta(() =>
    {
        RenderServices.Current = _service;

        var doc = MarkdownRenderer.Render($"Vorher\n\n```chart\n{ValidChart}\n```\n\nNachher");

        var container = Assert.IsType<BlockUIContainer>(doc.Blocks.ElementAt(1));
        var control = Assert.IsType<RenderedBlockControl>(container.Child);
        Assert.NotNull(Find<Image>(control));
        var request = Assert.Single(_service.Requests);
        Assert.Equal(RenderKind.Chart, request.Kind);
        Assert.Contains("\"type\":\"bar\"", request.Payload, StringComparison.Ordinal);
        Assert.Equal(RenderKind.Chart, request.Kind);
    });

    [Fact]
    public void WithoutARenderService_TheBlockStaysPlainCode() => Sta(() =>
    {
        RenderServices.Current = null;

        var doc = MarkdownRenderer.Render($"```chart\n{ValidChart}\n```");

        var code = Assert.IsType<Paragraph>(doc.Blocks.FirstBlock);
        Assert.Contains("\"type\"", Text(code), StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("json")]
    [InlineData("csv")]
    [InlineData("")]
    [InlineData("python")]
    public void OtherFences_StayCode(string info) => Sta(() =>
    {
        RenderServices.Current = _service;

        var doc = MarkdownRenderer.Render($"```{info}\nx = 1\n```");

        Assert.IsType<Paragraph>(doc.Blocks.FirstBlock);
        Assert.Empty(_service.Requests);
    });

    [Fact]
    public void UnfinishedBlock_WhileStreaming_ShowsAPlaceholder_AndDrawsNothing() => Sta(() =>
    {
        RenderServices.Current = _service;

        var doc = MarkdownRenderer.Render("```chart\n{\"type\":\"ba", MarkdownTheme.Default with { IsStreaming = true });

        var container = Assert.IsType<BlockUIContainer>(doc.Blocks.FirstBlock);
        Assert.IsNotType<RenderedBlockControl>(container.Child);
        Assert.Contains("Diagramm wird erstellt", FindText(container.Child), StringComparison.Ordinal);
        Assert.Empty(_service.Requests);
    });

    [Fact]
    public void UnfinishedBlock_InAFinishedMessage_IsShownAsCode() => Sta(() =>
    {
        RenderServices.Current = _service;

        var doc = MarkdownRenderer.Render("```mermaid\nflowchart TD\n  A --> B", MarkdownTheme.Default with { IsStreaming = false });

        Assert.IsType<Paragraph>(doc.Blocks.FirstBlock);
        Assert.Empty(_service.Requests);
    });

    [Fact]
    public void InvalidChart_ShowsTheReasonAndTheSource_WithoutCallingTheService() => Sta(() =>
    {
        RenderServices.Current = _service;

        var doc = MarkdownRenderer.Render("```chart\n{\"type\":\"bar\",\"series\":[{\"name\":\"A\",\"data\":[1,\"x\"]}]}\n```");

        var control = Assert.IsType<RenderedBlockControl>(Assert.IsType<BlockUIContainer>(doc.Blocks.FirstBlock).Child);
        var text = FindText(control);
        Assert.Contains("series[0].data[1]", text, StringComparison.Ordinal);
        Assert.NotNull(Find<TextBox>(control));
        Assert.Null(Find<Image>(control));
        Assert.Empty(_service.Requests);
    });

    [Fact]
    public void ServiceFailure_ShowsTheErrorAndTheSource() => Sta(() =>
    {
        RenderServices.Current = _service;
        _service.Result = RenderResult.Failure("Parse error on line 3");

        var doc = MarkdownRenderer.Render("```mermaid\nflowchart TD\n  A --> B\n```");

        var control = Assert.IsType<RenderedBlockControl>(Assert.IsType<BlockUIContainer>(doc.Blocks.FirstBlock).Child);
        Assert.Contains("mermaid: Parse error on line 3", FindText(control), StringComparison.Ordinal);
        Assert.Contains("flowchart TD", Find<TextBox>(control)!.Text, StringComparison.Ordinal);
    });

    [Fact]
    public void AlreadyDrawnBlock_ShowsImmediately_WithoutAskingTheServiceAgain() => Sta(() =>
    {
        RenderServices.Current = _service;
        _service.Cached = true;

        var doc = MarkdownRenderer.Render("```mermaid\nflowchart TD\n  A --> B\n```");

        var control = Assert.IsType<RenderedBlockControl>(Assert.IsType<BlockUIContainer>(doc.Blocks.FirstBlock).Child);
        Assert.NotNull(Find<Image>(control));
        Assert.Equal(0, _service.RenderCalls);
    });

    [Fact]
    public void Html_IsSanitizedBeforeItReachesTheRenderer() => Sta(() =>
    {
        RenderServices.Current = _service;

        _ = MarkdownRenderer.Render("```html\n<h1>Titel</h1><script>alert(1)</script><img src=\"https://evil.example/x.png\"><p onclick=\"x()\">Text</p>\n```");

        var request = Assert.Single(_service.Requests);
        Assert.Equal(RenderKind.Html, request.Kind);
        Assert.Contains("<h1>Titel</h1>", request.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain("script", request.Payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("evil.example", request.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain("onclick", request.Payload, StringComparison.Ordinal);
    });

    [Fact]
    public void Svg_ShowsACodeToggle_AndChartsOfferTheDataTable() => Sta(() =>
    {
        RenderServices.Current = _service;
        _service.Result = new RenderResult(Png(), 2, 2, "<svg/>", null);

        var svg = MarkdownRenderer.Render("```svg\n<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><rect width=\"5\" height=\"5\"/></svg>\n```");
        var chart = MarkdownRenderer.Render($"```chart\n{ValidChart}\n```");

        var svgButtons = Buttons(Assert.IsType<RenderedBlockControl>(Assert.IsType<BlockUIContainer>(svg.Blocks.FirstBlock).Child));
        var chartButtons = Buttons(Assert.IsType<RenderedBlockControl>(Assert.IsType<BlockUIContainer>(chart.Blocks.FirstBlock).Child));
        Assert.Contains("Code anzeigen", svgButtons);
        Assert.Contains("SVG speichern", svgButtons);
        Assert.DoesNotContain("Daten als Tabelle kopieren", svgButtons);
        Assert.Contains("Daten als Tabelle kopieren", chartButtons);
        Assert.DoesNotContain("Code anzeigen", chartButtons);
        Assert.Contains("PNG speichern", chartButtons);
    });

    [Fact]
    public void Image_FromADataUrl_IsShown() => Sta(() =>
    {
        var doc = MarkdownRenderer.Render($"![Logo](data:image/png;base64,{TinyPngBase64})");

        var paragraph = Assert.IsType<Paragraph>(doc.Blocks.FirstBlock);
        var inline = Assert.Single(paragraph.Inlines.OfType<InlineUIContainer>());
        Assert.NotNull(Find<Image>(Assert.IsType<MarkdownImage>(inline.Child)));
    });

    [Fact]
    public void Image_InTheProjectFolder_IsShown_ButOutsideItIsNot() => Sta(() =>
    {
        var project = Path.Combine(_dir.Path, "project");
        Directory.CreateDirectory(project);
        File.WriteAllBytes(Path.Combine(project, "chart.png"), Convert.FromBase64String(TinyPngBase64));
        File.WriteAllBytes(Path.Combine(_dir.Path, "secret.png"), Convert.FromBase64String(TinyPngBase64));
        var theme = MarkdownTheme.Default with { ImageRoots = [project] };

        var inside = MarkdownRenderer.Render("![x](chart.png)", theme);
        var outside = MarkdownRenderer.Render("![x](../secret.png)", theme);

        Assert.Single(Assert.IsType<Paragraph>(inside.Blocks.FirstBlock).Inlines.OfType<InlineUIContainer>());
        var blocked = Assert.IsType<Paragraph>(outside.Blocks.FirstBlock);
        Assert.Empty(blocked.Inlines.OfType<InlineUIContainer>());
        Assert.Contains("nicht angezeigt", Text(blocked), StringComparison.Ordinal);
    });

    [Fact]
    public void Image_FromTheWeb_WaitsForAClick_AndNeverLoadsByItself() => Sta(() =>
    {
        var doc = MarkdownRenderer.Render("![Foto](https://example.com/a.png)");

        var inline = Assert.Single(Assert.IsType<Paragraph>(doc.Blocks.FirstBlock).Inlines.OfType<InlineUIContainer>());
        var image = Assert.IsType<MarkdownImage>(inline.Child);
        var button = Assert.IsType<Button>(image.Child);
        Assert.Equal("Bild von example.com laden", button.Content);
        Assert.Null(Find<Image>(image));
    });

    [Theory]
    [InlineData("http://example.com/a.png")]
    [InlineData("file://server/share/a.png")]
    [InlineData("javascript:alert(1)")]
    public void Image_FromOtherSources_IsNotShown(string url) => Sta(() =>
    {
        var doc = MarkdownRenderer.Render($"![x]({url})");

        var paragraph = Assert.IsType<Paragraph>(doc.Blocks.FirstBlock);
        Assert.Empty(paragraph.Inlines.OfType<InlineUIContainer>());
        Assert.Contains("nicht angezeigt", Text(paragraph), StringComparison.Ordinal);
    });

    private static byte[] Png()
    {
        var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static string Text(TextElement e) => new TextRange(e.ContentStart, e.ContentEnd).Text.Trim();

    private static T? Find<T>(object root)
        where T : class
    {
        if (root is T match)
        {
            return match;
        }

        if (root is DependencyObject element)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(element))
            {
                if (Find<T>(child) is { } found)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private static string FindText(object root)
    {
        var parts = new List<string>();
        Collect(root, parts);
        return string.Join("\n", parts);

        static void Collect(object node, List<string> parts)
        {
            if (node is TextBlock textBlock)
            {
                parts.Add(textBlock.Text);
            }

            if (node is DependencyObject element)
            {
                foreach (var child in LogicalTreeHelper.GetChildren(element))
                {
                    Collect(child, parts);
                }
            }
        }
    }

    private static List<string> Buttons(object root)
    {
        var texts = new List<string>();
        Collect(root, texts);
        return texts;

        static void Collect(object node, List<string> texts)
        {
            if (node is Button { Content: TextBlock label })
            {
                texts.Add(label.Text);
            }

            if (node is DependencyObject element)
            {
                foreach (var child in LogicalTreeHelper.GetChildren(element))
                {
                    Collect(child, texts);
                }
            }
        }
    }

    private static void Sta(Action action)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        }
    }

    private sealed class FakeRenderService : IRenderService
    {
        public List<RenderRequest> Requests { get; } = [];

        public int RenderCalls { get; private set; }

        public RenderResult? Result { get; set; }

        public bool Cached { get; set; }

        public Task<RenderResult> RenderAsync(RenderRequest request, CancellationToken ct = default)
        {
            RenderCalls++;
            Requests.Add(request);
            return Task.FromResult(Result ?? new RenderResult(Png(), 2, 2, null, null));
        }

        public RenderResult? TryGetCached(RenderRequest request) => Cached ? Result ?? new RenderResult(Png(), 2, 2, null, null) : null;
    }
}
