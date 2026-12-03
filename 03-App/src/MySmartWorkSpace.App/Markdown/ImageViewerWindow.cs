using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MySmartWorkSpace.Core.Localization;

namespace MySmartWorkSpace.App.Markdown;

/// <summary>Large view of a picture: fits the window first, a click switches to the real size (scrollable). Esc closes.</summary>
internal sealed class ImageViewerWindow : Window
{
    private readonly Image _image;
    private readonly ScrollViewer _scroll;
    private bool _fit = true;

    public ImageViewerWindow(BitmapSource picture, string title, Brush background)
    {
        Title = title;
        Owner = Application.Current?.MainWindow;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = Math.Min(1200, SystemParameters.WorkArea.Width * 0.85);
        Height = Math.Min(850, SystemParameters.WorkArea.Height * 0.85);
        Background = background;
        ShowInTaskbar = false;
        _image = new Image
        {
            Source = picture,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            Cursor = Cursors.Hand,
            ToolTip = Loc.T("Klick: Originalgröße / einpassen · Esc: schließen", "Click: actual size / fit · Esc: close"),
            Margin = new Thickness(12),
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _image.MouseLeftButtonUp += (_, _) => ToggleFit(picture);
        _scroll = new ScrollViewer
        {
            Content = _image,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        Content = _scroll;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };
    }

    private void ToggleFit(BitmapSource picture)
    {
        _fit = !_fit;
        if (_fit)
        {
            _image.Stretch = Stretch.Uniform;
            _image.Width = double.NaN;
            _image.Height = double.NaN;
        }
        else
        {
            // 1 pixel of the (double density) picture per device pixel
            _image.Stretch = Stretch.None;
            _image.Width = picture.PixelWidth;
            _image.Height = picture.PixelHeight;
        }
    }
}
