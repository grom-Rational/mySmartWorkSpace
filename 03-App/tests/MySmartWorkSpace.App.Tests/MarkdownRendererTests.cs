using System.Windows;
using System.Windows.Documents;
using MySmartWorkSpace.App.Markdown;

namespace MySmartWorkSpace.App.Tests;

public sealed class MarkdownRendererTests
{
    [Fact]
    public void Heading_Bold_Italic_Code_AreFormatted() => Sta(() =>
    {
        var doc = MarkdownRenderer.Render("# Titel\n\nDas ist **fett**, *kursiv* und `code`.");

        var heading = Assert.IsType<Paragraph>(doc.Blocks.FirstBlock);
        Assert.Equal(FontWeights.SemiBold, heading.FontWeight);
        Assert.True(heading.FontSize > MarkdownTheme.Default.FontSize);
        Assert.Equal("Titel", Text(heading));

        var para = Assert.IsType<Paragraph>(doc.Blocks.LastBlock);
        var inlines = Flatten(para.Inlines).ToList();
        Assert.Contains(inlines, i => i is Span { FontWeight: var w } s && w == FontWeights.SemiBold && Text(s) == "fett");
        Assert.Contains(inlines, i => i is Span { FontStyle: var st } s && st == FontStyles.Italic && Text(s) == "kursiv");
        Assert.Contains(inlines, i => i is Run r && r.Text == "code" && r.FontFamily == MarkdownTheme.Default.MonoFont);
    });

    [Fact]
    public void PipeTable_BecomesTableWithHeaderAndAlignment() => Sta(() =>
    {
        var doc = MarkdownRenderer.Render("""
            | Name | Stunden |
            |------|--------:|
            | Anna | 8 |
            | Ben  | 6,5 |
            """);

        var table = Assert.IsType<Table>(doc.Blocks.FirstBlock);
        Assert.Equal(2, table.Columns.Count);
        var rows = table.RowGroups[0].Rows;
        Assert.Equal(3, rows.Count);
        Assert.Equal(FontWeights.SemiBold, rows[0].FontWeight);
        Assert.Equal("Stunden", Text(rows[0].Cells[1]));
        Assert.Equal("6,5", Text(rows[2].Cells[1]));
        Assert.Equal(TextAlignment.Right, ((Paragraph)rows[1].Cells[1].Blocks.FirstBlock).TextAlignment);
    });

    [Fact]
    public void Lists_OrderedUnorderedAndTasks() => Sta(() =>
    {
        var doc = MarkdownRenderer.Render("1. eins\n2. zwei\n\n- a\n- b\n\n* [x] fertig\n* [ ] offen");

        var lists = doc.Blocks.OfType<List>().ToList();
        Assert.Equal(3, lists.Count);
        Assert.Equal(TextMarkerStyle.Decimal, lists[0].MarkerStyle);
        Assert.Equal(2, lists[0].ListItems.Count);
        Assert.Equal(TextMarkerStyle.Disc, lists[1].MarkerStyle);
        Assert.Equal(TextMarkerStyle.None, lists[2].MarkerStyle);
        Assert.StartsWith("\u2611", Text(lists[2].ListItems.FirstListItem));
        Assert.StartsWith("\u2610", Text(lists[2].ListItems.LastListItem));
    });

    [Fact]
    public void FencedCode_KeepsLinesInMonospace() => Sta(() =>
    {
        var doc = MarkdownRenderer.Render("```csharp\nvar x = 1;\nvar y = 2;\n```");

        var code = Assert.IsType<Paragraph>(doc.Blocks.FirstBlock);
        Assert.Equal(MarkdownTheme.Default.MonoFont, code.FontFamily);
        Assert.Equal("var x = 1;\nvar y = 2;", Text(code).Replace("\r", ""));
    });

    [Fact]
    public void Links_InvokeHandler() => Sta(() =>
    {
        Uri? clicked = null;
        MarkdownRenderer.LinkHandler = u => clicked = u;
        try
        {
            var doc = MarkdownRenderer.Render("Siehe [Doku](https://example.com/a) und https://example.org");
            var links = Flatten(((Paragraph)doc.Blocks.FirstBlock).Inlines).OfType<Hyperlink>().ToList();

            Assert.Equal(2, links.Count);
            Assert.Equal("Doku", Text(links[0]));
            links[0].RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
            Assert.Equal(new Uri("https://example.com/a"), clicked);
            Assert.Equal(new Uri("https://example.org"), links[1].NavigateUri);
        }
        finally
        {
            MarkdownRenderer.LinkHandler = null;
        }
    });

    [Fact]
    public void Quote_Rule_AndEmptyInput_DoNotThrow() => Sta(() =>
    {
        var doc = MarkdownRenderer.Render("> Zitat\n\n---\n\n~~weg~~");
        Assert.IsType<Section>(doc.Blocks.FirstBlock);
        Assert.Equal(3, doc.Blocks.Count);

        Assert.Empty(MarkdownRenderer.Render(null).Blocks);
        Assert.Empty(MarkdownRenderer.Render("").Blocks);
    });

    [Fact]
    public void UnfinishedMarkdownWhileStreaming_RendersWithoutError() => Sta(() =>
    {
        foreach (var partial in new[] { "**fett", "| a | b |\n|--", "```\ncode", "[link](http", "- [" })
        {
            Assert.NotNull(MarkdownRenderer.Render(partial));
        }
    });

    private static string Text(TextElement e) => new TextRange(e.ContentStart, e.ContentEnd).Text.Trim();

    private static IEnumerable<Inline> Flatten(InlineCollection inlines)
    {
        foreach (var i in inlines)
        {
            yield return i;
            if (i is Span s)
            {
                foreach (var c in Flatten(s.Inlines))
                {
                    yield return c;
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
}
