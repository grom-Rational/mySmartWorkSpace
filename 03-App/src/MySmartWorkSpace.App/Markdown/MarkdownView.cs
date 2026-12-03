using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace MySmartWorkSpace.App.Markdown;

/// <summary>
/// Read-only, selectable Markdown view. Re-renders are coalesced so streaming tokens
/// (many Text changes per second) only cause one layout per dispatcher idle.
/// </summary>
public sealed class MarkdownView : RichTextBox
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(MarkdownView), new PropertyMetadata(null, (d, _) => ((MarkdownView)d).ScheduleRender()));

    /// <summary>True while the text is still being written; unfinished chart/diagram blocks then show a placeholder instead of code.</summary>
    public static readonly DependencyProperty IsStreamingProperty = DependencyProperty.Register(
        nameof(IsStreaming), typeof(bool), typeof(MarkdownView), new PropertyMetadata(false, (d, _) => ((MarkdownView)d).ScheduleRender()));

    private bool _renderPending;

    public MarkdownView()
    {
        IsReadOnly = true;
        IsDocumentEnabled = true; // hyperlinks clickable
        IsReadOnlyCaretVisible = false;
        BorderThickness = new Thickness(0);
        Background = null;
        Padding = new Thickness(0);
        FocusVisualStyle = null;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Document = MarkdownRenderer.Render(string.Empty);
    }

    public string? Markdown
    {
        get => (string?)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public bool IsStreaming
    {
        get => (bool)GetValue(IsStreamingProperty);
        set => SetValue(IsStreamingProperty, value);
    }

    /// <summary>Renders immediately (used by tests and the first layout).</summary>
    public void RenderNow()
    {
        _renderPending = false;
        Document = MarkdownRenderer.Render(Markdown, MarkdownTheme.FromResources(this) with { IsStreaming = IsStreaming });
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        // The inner ScrollViewer would swallow the wheel; hand it to the chat scroller instead.
        e.Handled = true;
        var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = this };
        (Parent as UIElement ?? VisualParentElement())?.RaiseEvent(forwarded);
    }

    private UIElement? VisualParentElement() => System.Windows.Media.VisualTreeHelper.GetParent(this) as UIElement;

    private void ScheduleRender()
    {
        if (!IsLoaded)
        {
            RenderNow();
            return;
        }

        if (_renderPending)
        {
            return;
        }

        _renderPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, RenderNow);
    }
}
