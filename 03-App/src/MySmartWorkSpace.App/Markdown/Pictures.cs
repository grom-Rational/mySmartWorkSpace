using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MySmartWorkSpace.App.Markdown;

/// <summary>Decoding, caching and exporting the pictures of rendered blocks and images.</summary>
internal static class Pictures
{
    private const int CacheSize = 80;

    private static readonly Dictionary<byte[], BitmapSource> Decoded = new(ReferenceEqualityComparer.Instance);
    private static readonly Queue<byte[]> Order = new();

    /// <summary>Decodes PNG/JPEG/GIF bytes once per byte array (the chat rebuilds its controls for every streamed token).</summary>
    public static BitmapSource? Decode(byte[] bytes, int maxPixelWidth = 0)
    {
        lock (Decoded)
        {
            if (Decoded.TryGetValue(bytes, out var known))
            {
                return known;
            }
        }

        var bitmap = TryDecode(bytes, maxPixelWidth);
        if (bitmap is null)
        {
            return null;
        }

        lock (Decoded)
        {
            if (Decoded.TryAdd(bytes, bitmap))
            {
                Order.Enqueue(bytes);
                while (Order.Count > CacheSize)
                {
                    Decoded.Remove(Order.Dequeue());
                }
            }
        }

        return bitmap;
    }

    private static BitmapSource? TryDecode(byte[] bytes, int maxPixelWidth)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (maxPixelWidth > 0)
            {
                image.DecodePixelWidth = maxPixelWidth;
            }

            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException or FileFormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The picture on an opaque background (transparent PNGs would be unreadable in many targets, e.g. dark text on a dark page).</summary>
    public static BitmapSource OnBackground(BitmapSource picture, Color background)
    {
        var width = picture.PixelWidth;
        var height = picture.PixelHeight;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(background), null, new Rect(0, 0, width, height));
            context.DrawImage(picture, new Rect(0, 0, width, height));
        }

        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    public static byte[] EncodePng(BitmapSource picture)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>Surface color of the chat (white in the light theme).</summary>
    public static Color Surface(FrameworkElement scope) =>
        scope.TryFindResource("SurfaceBrush") is SolidColorBrush brush ? brush.Color : Colors.White;
}
