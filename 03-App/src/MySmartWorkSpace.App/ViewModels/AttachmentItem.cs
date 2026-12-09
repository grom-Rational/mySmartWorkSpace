using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MySmartWorkSpace.Core.Domain;

namespace MySmartWorkSpace.App.ViewModels;

/// <summary>A file attached to a message: pending in the composer or stored with a sent message (spec 9.5).</summary>
public sealed class AttachmentItem(string path, string name, string mimeType, long size, bool inline = false)
{
    private ImageSource? _thumbnail;
    private bool _thumbnailLoaded;

    public string Path { get; } = path;

    public string Name { get; } = name;

    public string MimeType { get; } = mimeType;

    public long Size { get; } = size;

    public bool IsImage => AttachmentPolicy.IsImage(MimeType);
    public bool IsInline { get; } = inline;
    public bool HasPreview => Thumbnail is not null;

    public string SizeText => Size switch
    {
        < 1024 => $"{Size} B",
        < 1024 * 1024 => $"{Size / 1024.0:0} KB",
        _ => $"{Size / 1024.0 / 1024.0:0.0} MB",
    };

    /// <summary>Image preview, loaded on first use without holding the file open.</summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (!_thumbnailLoaded && IsImage)
            {
                _thumbnailLoaded = true;
                try
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.DecodePixelHeight = IsInline ? 540 : 120;
                    using var source = File.OpenRead(Path);
                    image.StreamSource = source;
                    image.EndInit();
                    image.Freeze();
                    _thumbnail = image;
                }
                catch (Exception ex) when (ex is IOException or NotSupportedException or FormatException or InvalidOperationException)
                {
                    _thumbnail = null;
                }
            }

            return _thumbnail;
        }
    }

    public static AttachmentItem FromFile(string path) =>
        new(path, System.IO.Path.GetFileName(path), AttachmentPolicy.MimeTypeFor(path) ?? "application/octet-stream", new FileInfo(path).Length);

    public static AttachmentItem FromStored(ChatAttachment attachment, string fullPath, bool inline = false) =>
        new(fullPath, attachment.DisplayName, attachment.MimeType, attachment.Size, inline);
}
