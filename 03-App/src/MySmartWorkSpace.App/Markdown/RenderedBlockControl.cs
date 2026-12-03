using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using MySmartWorkSpace.App.Render;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Rendering;

namespace MySmartWorkSpace.App.Markdown;

/// <summary>
/// A chart, diagram, HTML or SVG block in the chat: shows the picture once it is drawn (a placeholder before), a short error with the
/// source if it cannot be drawn, and the actions copy, save, enlarge, data table and code view.
/// </summary>
internal sealed class RenderedBlockControl : Border
{
    private readonly RenderKind _kind;
    private readonly string _source;
    private readonly MarkdownTheme _theme;
    private readonly IRenderService _service;
    private readonly PreparedBlock _prepared;
    private readonly StackPanel _root = new();
    private readonly CancellationTokenSource _cancel = new();
    private TextBox? _code;
    private Button? _codeButton;

    public RenderedBlockControl(RenderKind kind, string source, MarkdownTheme theme, IRenderService service)
    {
        _kind = kind;
        _source = source;
        _theme = theme;
        _service = service;
        Margin = new Thickness(0, 2, 0, 12);
        Child = _root;
        Unloaded += (_, _) => _cancel.Cancel();

        _prepared = RenderBlockPreparer.Prepare(kind, source, theme.IsDark, theme.ImageRoots);
        if (_prepared.Request is null)
        {
            ShowFailure(_prepared.Error ?? "?");
        }
        else if (service.TryGetCached(_prepared.Request) is { } cached)
        {
            ShowPicture(cached);
        }
        else
        {
            _root.Children.Add(Placeholder(kind, theme));
            _ = LoadAsync(_prepared.Request);
        }
    }

    /// <summary>The "is being drawn" box (also shown while the block is still streaming in).</summary>
    public static FrameworkElement Placeholder(RenderKind kind, MarkdownTheme theme) => new Border
    {
        Background = theme.CodeBackground,
        CornerRadius = new CornerRadius(8),
        MinHeight = 140,
        Margin = new Thickness(0, 2, 0, 12),
        Child = new TextBlock
        {
            Text = kind is RenderKind.Chart or RenderKind.Mermaid
                ? Loc.T("Diagramm wird erstellt …", "Drawing the diagram …")
                : Loc.T("Darstellung wird erstellt …", "Drawing …"),
            Foreground = theme.Muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private async Task LoadAsync(RenderRequest request)
    {
        RenderResult result;
        try
        {
            result = await _service.RenderAsync(request, _cancel.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            result = RenderResult.Failure(ex.Message);
        }

        if (_cancel.IsCancellationRequested)
        {
            return;
        }

        _root.Children.Clear();
        if (result.IsSuccess)
        {
            ShowPicture(result);
        }
        else
        {
            ShowFailure($"{KindName()}: {result.Error}");
        }
    }

    private string KindName() => _kind switch
    {
        RenderKind.Chart => "chart",
        RenderKind.Mermaid => "mermaid",
        RenderKind.Html => "html",
        _ => "svg",
    };

    private void ShowFailure(string error)
    {
        AutomationProperties.SetAutomationId(this, "RenderedBlockError");
        _root.Children.Clear();
        _root.Children.Add(new TextBlock
        {
            Text = error,
            Foreground = Application.Current?.TryFindResource("ErrorBrush") as Brush ?? Brushes.Firebrick,
            TextWrapping = TextWrapping.Wrap,
            FontSize = _theme.FontSize - 2,
            Margin = new Thickness(0, 0, 0, 4),
        });
        _root.Children.Add(CodeBox(visible: true));
    }

    private void ShowPicture(RenderResult result)
    {
        var bitmap = Pictures.Decode(result.Png!);
        if (bitmap is null)
        {
            ShowFailure($"{KindName()}: {Loc.T("Das Bild konnte nicht gelesen werden.", "The picture could not be read.")}");
            return;
        }

        AutomationProperties.SetAutomationId(this, "RenderedPicture");
        var image = new Image
        {
            Source = bitmap,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = bitmap.PixelWidth / 2.0, // drawn at double density
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = Loc.T("Klicken zum Vergrößern", "Click to enlarge"),
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        image.MouseLeftButtonUp += (_, _) => Enlarge(bitmap);
        _root.Children.Add(image);

        var bar = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        bar.Children.Add(Action(Loc.T("Kopieren", "Copy"), Loc.T("Bild in die Zwischenablage kopieren", "Copy the picture to the clipboard"), b => CopyPicture(bitmap, b)));
        bar.Children.Add(Action(Loc.T("PNG speichern", "Save PNG"), null, _ => SavePng(bitmap)));
        if (result.Svg is not null)
        {
            bar.Children.Add(Action(Loc.T("SVG speichern", "Save SVG"), null, _ => SaveSvg(result.Svg)));
        }

        if (_prepared.Spec is { } spec)
        {
            bar.Children.Add(Action(Loc.T("Daten als Tabelle kopieren", "Copy data as table"), Loc.T("Die Zahlen hinter dem Diagramm, z. B. zum Einfügen in Excel", "The numbers behind the chart, e.g. to paste into Excel"), b => CopyTable(spec, b)));
        }

        bar.Children.Add(Action(Loc.T("Vergrößern", "Enlarge"), null, _ => Enlarge(bitmap)));
        if (_kind is RenderKind.Html or RenderKind.Svg)
        {
            _codeButton = Action(Loc.T("Code anzeigen", "Show code"), null, _ => ToggleCode());
            bar.Children.Add(_codeButton);
        }

        _root.Children.Add(bar);
        if (_prepared.Links.Count > 0)
        {
            _root.Children.Add(LinkList(_prepared.Links));
        }

        _code = null;
    }

    private Button Action(string text, string? tooltip, Action<Button> click)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = text, FontSize = _theme.FontSize - 3, Foreground = _theme.Muted },
            Style = Application.Current?.TryFindResource("GhostButton") as Style,
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 2, 0),
            ToolTip = tooltip,
            Focusable = true,
        };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click(button);
        return button;
    }

    private TextBox CodeBox(bool visible)
    {
        _code = new TextBox
        {
            Text = _source.TrimEnd('\r', '\n'),
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = _theme.MonoFont,
            FontSize = _theme.FontSize - 2,
            Background = _theme.CodeBackground,
            Foreground = _theme.Text,
            BorderBrush = _theme.Border,
            Padding = new Thickness(10, 8, 10, 8),
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Visibility = visible ? Visibility.Visible : Visibility.Collapsed,
            Margin = new Thickness(0, 6, 0, 0),
        };
        AutomationProperties.SetAutomationId(_code, "RenderedBlockCode");
        return _code;
    }

    private void ToggleCode()
    {
        if (_code is null)
        {
            _root.Children.Add(CodeBox(visible: true));
        }
        else
        {
            _code.Visibility = _code.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        }

        if (_codeButton?.Content is TextBlock label)
        {
            label.Text = _code!.Visibility == Visibility.Visible ? Loc.T("Code ausblenden", "Hide code") : Loc.T("Code anzeigen", "Show code");
        }
    }

    private TextBlock LinkList(IReadOnlyList<string> links)
    {
        var text = new TextBlock { FontSize = _theme.FontSize - 3, Foreground = _theme.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        text.Inlines.Add(new Run(Loc.T("Links: ", "Links: ")));
        for (var i = 0; i < links.Count; i++)
        {
            if (!Uri.TryCreate(links[i], UriKind.Absolute, out var uri))
            {
                continue;
            }

            var link = new Hyperlink(new Run(uri.Host + uri.AbsolutePath.TrimEnd('/'))) { Foreground = _theme.Accent, NavigateUri = uri, ToolTip = uri.AbsoluteUri };
            link.Click += (_, _) => MarkdownRenderer.LinkHandler?.Invoke(uri);
            text.Inlines.Add(link);
            if (i < links.Count - 1)
            {
                text.Inlines.Add(new Run(" · "));
            }
        }

        return text;
    }

    private void Enlarge(BitmapSource bitmap) =>
        new ImageViewerWindow(Pictures.OnBackground(bitmap, Pictures.Surface(this)), Loc.T("Darstellung", "Picture"), new SolidColorBrush(Pictures.Surface(this))).Show();

    private void CopyPicture(BitmapSource bitmap, Button button)
    {
        try
        {
            Clipboard.SetImage(Pictures.OnBackground(bitmap, Pictures.Surface(this)));
            Confirm(button, Loc.T("Kopiert ✓", "Copied ✓"));
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Confirm(button, Loc.T("Zwischenablage belegt", "Clipboard busy"));
        }
    }

    private void CopyTable(ChartSpec spec, Button button)
    {
        try
        {
            Clipboard.SetText(ChartTable.ToTsv(spec));
            Confirm(button, Loc.T("Kopiert ✓", "Copied ✓"));
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Confirm(button, Loc.T("Zwischenablage belegt", "Clipboard busy"));
        }
    }

    private void SavePng(BitmapSource bitmap)
    {
        var dialog = new SaveFileDialog { Filter = "PNG|*.png", FileName = Loc.T("diagramm.png", "chart.png"), DefaultExt = ".png", OverwritePrompt = true };
        if (dialog.ShowDialog() == true)
        {
            Write(dialog.FileName, () => File.WriteAllBytes(dialog.FileName, Pictures.EncodePng(Pictures.OnBackground(bitmap, Pictures.Surface(this)))));
        }
    }

    private void SaveSvg(string svg)
    {
        var dialog = new SaveFileDialog { Filter = "SVG|*.svg", FileName = Loc.T("diagramm.svg", "chart.svg"), DefaultExt = ".svg", OverwritePrompt = true };
        if (dialog.ShowDialog() == true)
        {
            Write(dialog.FileName, () => File.WriteAllText(dialog.FileName, svg, new System.Text.UTF8Encoding(false)));
        }
    }

    private static void Write(string file, System.Action write)
    {
        try
        {
            write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(ex.Message, Loc.T("Speichern nicht möglich", "Could not save"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static void Confirm(Button button, string text)
    {
        if (button.Content is not TextBlock label)
        {
            return;
        }

        var original = label.Text;
        label.Text = text;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            label.Text = original;
        };
        timer.Start();
    }
}
