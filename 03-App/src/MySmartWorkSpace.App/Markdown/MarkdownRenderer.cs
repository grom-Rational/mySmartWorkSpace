using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MySmartWorkSpace.App.Render;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Rendering;
using MdBlock = Markdig.Syntax.Block;
using MdTable = Markdig.Extensions.Tables.Table;
using MdInline = Markdig.Syntax.Inlines.Inline;
using WpfBlock = System.Windows.Documents.Block;
using WpfInline = System.Windows.Documents.Inline;
using WpfTable = System.Windows.Documents.Table;
using WpfTableCell = System.Windows.Documents.TableCell;
using WpfTableRow = System.Windows.Documents.TableRow;

namespace MySmartWorkSpace.App.Markdown;

/// <summary>Colors and fonts used for rendering. Defaults match the app palette, so the renderer works without App resources (tests).</summary>
public sealed record MarkdownTheme(
    Brush Text,
    Brush Muted,
    Brush Accent,
    Brush Border,
    Brush CodeBackground,
    Brush TableHeaderBackground,
    FontFamily Font,
    FontFamily MonoFont,
    double FontSize,
    bool IsDark = false,
    bool IsStreaming = false)
{
    /// <summary>Folders local images may come from (the open project).</summary>
    public IReadOnlyList<string> ImageRoots { get; init; } = [];

    public static MarkdownTheme Default { get; } = new(
        Frozen("#1E2630"),
        Frozen("#6B7684"),
        Frozen("#4F7192"),
        Frozen("#DDE3EA"),
        Frozen("#EEF2F6"),
        Frozen("#E6EDF5"),
        new FontFamily("Segoe UI Variable Text, Segoe UI"),
        new FontFamily("Cascadia Code, Consolas"),
        15);

    public static MarkdownTheme FromResources(FrameworkElement scope)
    {
        var d = Default;
        return d with
        {
            Text = scope.TryFindResource("TextBrush") as Brush ?? d.Text,
            Muted = scope.TryFindResource("MutedBrush") as Brush ?? d.Muted,
            Accent = scope.TryFindResource("AccentHoverBrush") as Brush ?? d.Accent,
            Border = scope.TryFindResource("BorderBrush") as Brush ?? d.Border,
            CodeBackground = scope.TryFindResource("ToolChipBrush") as Brush ?? d.CodeBackground,
            TableHeaderBackground = scope.TryFindResource("UserBubbleBrush") as Brush ?? d.TableHeaderBackground,
            Font = scope.TryFindResource("UiFont") as FontFamily ?? d.Font,
            MonoFont = scope.TryFindResource("MonoFont") as FontFamily ?? d.MonoFont,
            IsDark = ThemeManager.IsDark,
            ImageRoots = MarkdownRenderer.ImageRoots,
        };
    }

    private static SolidColorBrush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

/// <summary>Converts Markdown (CommonMark + GFM tables, task lists, autolinks, strikethrough) into a WPF FlowDocument.</summary>
public static class MarkdownRenderer
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseGridTables()
        .UseTaskLists()
        .UseAutoLinks()
        .UseEmphasisExtras()
        .Build();

    /// <summary>Folders local images (<c>![..](file.png)</c>) may be loaded from; set by the app to the open project.</summary>
    public static IReadOnlyList<string> ImageRoots { get; set; } = [];

    /// <summary>Raised when the user clicks a link. Set by the app; null means links are inert.</summary>
    public static Action<Uri>? LinkHandler { get; set; }

    public static FlowDocument Render(string? markdown, MarkdownTheme? theme = null)
    {
        theme ??= MarkdownTheme.Default;
        var doc = new FlowDocument
        {
            FontFamily = theme.Font,
            FontSize = theme.FontSize,
            Foreground = theme.Text,
            PagePadding = new Thickness(0),
            TextAlignment = TextAlignment.Left,
        };

        var ast = Markdig.Markdown.Parse(markdown ?? string.Empty, Pipeline);
        foreach (var block in ast)
        {
            if (RenderBlock(block, theme) is { } b)
            {
                doc.Blocks.Add(b);
            }
        }

        // Remove the trailing gap of the last block so bubbles stay tight.
        if (doc.Blocks.LastBlock is { } last)
        {
            last.Margin = new Thickness(last.Margin.Left, last.Margin.Top, last.Margin.Right, 0);
        }

        if (doc.Blocks.FirstBlock is { } first)
        {
            first.Margin = new Thickness(first.Margin.Left, 0, first.Margin.Right, first.Margin.Bottom);
        }

        return doc;
    }

    private static WpfBlock? RenderBlock(MdBlock block, MarkdownTheme theme) => block switch
    {
        HeadingBlock h => Heading(h, theme),
        ParagraphBlock p => Para(p.Inline, theme),
        QuoteBlock q => Quote(q, theme),
        FencedCodeBlock fenced when RenderBlockPreparer.KindOf(fenced.Info) is { } kind && RenderServices.Current is { } service => Rendered(fenced, kind, service, theme),
        FencedCodeBlock or CodeBlock => Code((LeafBlock)block, theme),
        ListBlock l => List(l, theme),
        MdTable t => TableBlock(t, theme),
        ThematicBreakBlock => new BlockUIContainer(new System.Windows.Controls.Border
        {
            Height = 1,
            Background = theme.Border,
            Margin = new Thickness(0, 4, 0, 4),
        }) { Margin = new Thickness(0, 6, 0, 12) },
        HtmlBlock html => new Paragraph(new Run(html.Lines.ToString())) { Foreground = theme.Muted },
        _ => null,
    };

    private static Paragraph Heading(HeadingBlock h, MarkdownTheme theme)
    {
        var p = Para(h.Inline, theme);
        p.FontWeight = FontWeights.SemiBold;
        (p.FontSize, p.Margin) = h.Level switch
        {
            1 => (theme.FontSize * 1.6, new Thickness(0, 18, 0, 10)),
            2 => (theme.FontSize * 1.35, new Thickness(0, 16, 0, 8)),
            3 => (theme.FontSize * 1.15, new Thickness(0, 14, 0, 6)),
            _ => (theme.FontSize, new Thickness(0, 12, 0, 4)),
        };
        return p;
    }

    private static Paragraph Para(ContainerInline? inlines, MarkdownTheme theme)
    {
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, 10), LineHeight = theme.FontSize * 1.5 };
        AddInlines(p.Inlines, inlines, theme);
        return p;
    }

    private static Section Quote(QuoteBlock q, MarkdownTheme theme)
    {
        var s = new Section
        {
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(12, 2, 0, 2),
            Margin = new Thickness(0, 0, 0, 10),
            Foreground = theme.Muted,
        };
        foreach (var child in q)
        {
            if (RenderBlock(child, theme) is { } b)
            {
                s.Blocks.Add(b);
            }
        }

        if (s.Blocks.LastBlock is { } last)
        {
            last.Margin = new Thickness(0);
        }

        return s;
    }

    /// <summary>
    /// A chart/diagram/html/svg block becomes a picture. While its text still streams in (fence not closed yet) a placeholder stands in;
    /// an unclosed block in a finished message stays plain code.
    /// </summary>
    private static WpfBlock Rendered(FencedCodeBlock fenced, RenderKind kind, IRenderService service, MarkdownTheme theme)
    {
        if (fenced.ClosingFencedCharCount == 0)
        {
            return theme.IsStreaming ? new BlockUIContainer(RenderedBlockControl.Placeholder(kind, theme)) : Code(fenced, theme);
        }

        return new BlockUIContainer(new RenderedBlockControl(kind, fenced.Lines.ToString(), theme, service));
    }

    private static Paragraph Code(LeafBlock code, MarkdownTheme theme)
    {
        var text = code.Lines.ToString().TrimEnd('\r', '\n');
        return new Paragraph(new Run(text))
        {
            FontFamily = theme.MonoFont,
            FontSize = theme.FontSize - 2,
            Background = theme.CodeBackground,
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 2, 0, 12),
            LineHeight = (theme.FontSize - 2) * 1.45,
        };
    }

    private static List List(ListBlock l, MarkdownTheme theme)
    {
        var list = new List
        {
            MarkerStyle = l.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
            Margin = new Thickness(0, 0, 0, 10),
            Padding = new Thickness(22, 0, 0, 0),
        };
        if (l.IsOrdered && int.TryParse(l.OrderedStart, out var start) && start > 1)
        {
            list.StartIndex = start;
        }

        foreach (var item in l.OfType<ListItemBlock>())
        {
            var li = new ListItem();
            foreach (var child in item)
            {
                if (RenderBlock(child, theme) is { } b)
                {
                    b.Margin = new Thickness(0, 0, 0, 4);
                    li.Blocks.Add(b);
                }
            }

            list.ListItems.Add(li);
        }

        // Task lists render their own checkbox glyph, so the bullet is redundant.
        if (l.Descendants<TaskList>().Any())
        {
            list.MarkerStyle = TextMarkerStyle.None;
            list.Padding = new Thickness(4, 0, 0, 0);
        }

        return list;
    }

    private static WpfTable TableBlock(MdTable t, MarkdownTheme theme)
    {
        var table = new WpfTable
        {
            CellSpacing = 0,
            BorderBrush = theme.Border,
            BorderThickness = new Thickness(1, 1, 0, 0),
            Margin = new Thickness(0, 2, 0, 12),
        };

        var columnCount = t.OfType<Markdig.Extensions.Tables.TableRow>().Select(r => r.Count).DefaultIfEmpty(0).Max();
        for (var i = 0; i < columnCount; i++)
        {
            table.Columns.Add(new TableColumn { Width = GridLength.Auto });
        }

        var group = new TableRowGroup();
        table.RowGroups.Add(group);
        foreach (var mdRow in t.OfType<Markdig.Extensions.Tables.TableRow>())
        {
            var row = new WpfTableRow();
            if (mdRow.IsHeader)
            {
                row.Background = theme.TableHeaderBackground;
                row.FontWeight = FontWeights.SemiBold;
            }

            for (var c = 0; c < mdRow.Count; c++)
            {
                var mdCell = (Markdig.Extensions.Tables.TableCell)mdRow[c];
                var cell = new WpfTableCell
                {
                    BorderBrush = theme.Border,
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Padding = new Thickness(10, 6, 10, 6),
                };
                var align = c < t.ColumnDefinitions.Count ? t.ColumnDefinitions[c].Alignment : null;
                foreach (var child in mdCell)
                {
                    if (RenderBlock(child, theme) is { } b)
                    {
                        b.Margin = new Thickness(0);
                        if (b is Paragraph p)
                        {
                            p.TextAlignment = align switch
                            {
                                TableColumnAlign.Center => TextAlignment.Center,
                                TableColumnAlign.Right => TextAlignment.Right,
                                _ => TextAlignment.Left,
                            };
                        }

                        cell.Blocks.Add(b);
                    }
                }

                row.Cells.Add(cell);
            }

            group.Rows.Add(row);
        }

        return table;
    }

    private static void AddInlines(InlineCollection target, ContainerInline? container, MarkdownTheme theme)
    {
        if (container is null)
        {
            return;
        }

        foreach (var inline in container)
        {
            if (RenderInline(inline, theme) is { } i)
            {
                target.Add(i);
            }
        }
    }

    private static WpfInline Image(LinkInline image, MarkdownTheme theme)
    {
        var alt = string.Concat(image.Descendants<LiteralInline>().Select(l => l.Content.ToString())).Trim();
        var location = ImageLocations.Classify(image.Url, theme.ImageRoots);
        if (location.Kind == ImageSourceKind.Blocked)
        {
            var label = string.IsNullOrEmpty(alt) ? Loc.T("Bild", "Image") : alt;
            return new Run($"[{label} – {Loc.T("nicht angezeigt", "not shown")}: {location.Reason}]") { Foreground = theme.Muted };
        }

        return new InlineUIContainer(new MarkdownImage(location, alt, theme)) { BaselineAlignment = BaselineAlignment.Bottom };
    }

    private static WpfInline? RenderInline(MdInline inline, MarkdownTheme theme)
    {
        switch (inline)
        {
            case LiteralInline lit:
                return new Run(lit.Content.ToString());
            case LineBreakInline br:
                return br.IsHard ? new LineBreak() : new Run(" ");
            case CodeInline code:
                return new Run(code.Content)
                {
                    FontFamily = theme.MonoFont,
                    FontSize = theme.FontSize - 1.5,
                    Background = theme.CodeBackground,
                };
            case TaskList task:
                return new Run(task.Checked ? "\u2611 " : "\u2610 ") { Foreground = theme.Muted };
            case EmphasisInline em:
            {
                var span = new Span();
                AddInlines(span.Inlines, em, theme);
                switch (em.DelimiterChar, em.DelimiterCount)
                {
                    case ('~', _):
                        span.TextDecorations = TextDecorations.Strikethrough;
                        break;
                    case (_, >= 2):
                        span.FontWeight = FontWeights.SemiBold;
                        break;
                    default:
                        span.FontStyle = FontStyles.Italic;
                        break;
                }

                return span;
            }

            case LinkInline { IsImage: true } img:
                return Image(img, theme);
            case LinkInline link:
            {
                var h = new Hyperlink { Foreground = theme.Accent, TextDecorations = null, Cursor = System.Windows.Input.Cursors.Hand };
                AddInlines(h.Inlines, link, theme);
                if (h.Inlines.Count == 0)
                {
                    h.Inlines.Add(new Run(link.Url));
                }

                if (Uri.TryCreate(link.Url, UriKind.Absolute, out var uri))
                {
                    h.NavigateUri = uri;
                    h.ToolTip = uri.ToString();
                    h.Click += (_, _) => LinkHandler?.Invoke(uri);
                }

                return h;
            }

            case AutolinkInline auto:
            {
                var h = new Hyperlink(new Run(auto.Url)) { Foreground = theme.Accent, TextDecorations = null };
                if (Uri.TryCreate(auto.IsEmail ? "mailto:" + auto.Url : auto.Url, UriKind.Absolute, out var uri))
                {
                    h.NavigateUri = uri;
                    h.Click += (_, _) => LinkHandler?.Invoke(uri);
                }

                return h;
            }

            case HtmlEntityInline entity:
                return new Run(entity.Transcoded.ToString());
            case HtmlInline html:
                return new Run(html.Tag) { Foreground = theme.Muted };
            case ContainerInline c:
            {
                var span = new Span();
                AddInlines(span.Inlines, c, theme);
                return span;
            }

            default:
                return new Run(inline.ToString());
        }
    }
}
