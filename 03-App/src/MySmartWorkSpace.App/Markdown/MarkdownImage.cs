using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Rendering;

namespace MySmartWorkSpace.App.Markdown;

/// <summary>Loads https images after the user asked for it. Nothing is fetched automatically.</summary>
internal static class WebImages
{
    private const int MaxRedirects = 3;
    private const int CacheSize = 30;

    private static readonly HttpClient Client = Create();
    private static readonly Dictionary<string, byte[]> Loaded = new(StringComparer.Ordinal);
    private static readonly Queue<string> Order = new();

    /// <summary>The picture of an address the user already approved in this session.</summary>
    public static byte[]? TryGet(string url)
    {
        lock (Loaded)
        {
            return Loaded.GetValueOrDefault(url);
        }
    }

    public static async Task<byte[]> FetchAsync(string url, CancellationToken ct)
    {
        var current = new Uri(url);
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (current.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidOperationException(Loc.T("nur https-Bilder werden geladen", "only https images are loaded"));
            }

            using var response = await Client.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(true);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                current = next.IsAbsoluteUri ? next : new Uri(current, next);
                continue;
            }

            response.EnsureSuccessStatusCode();
            var type = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (!type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || type.Contains("svg", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(Loc.T("Die Adresse liefert kein Bild.", "The address does not deliver an image."));
            }

            if (response.Content.Headers.ContentLength > RenderLimits.MaxWebImageBytes)
            {
                throw new InvalidOperationException(Loc.T("Das Bild ist zu groß.", "The image is too large."));
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(true);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(true)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > RenderLimits.MaxWebImageBytes)
                {
                    throw new InvalidOperationException(Loc.T("Das Bild ist zu groß.", "The image is too large."));
                }
            }

            var bytes = buffer.ToArray();
            lock (Loaded)
            {
                if (Loaded.TryAdd(url, bytes))
                {
                    Order.Enqueue(url);
                    while (Order.Count > CacheSize)
                    {
                        Loaded.Remove(Order.Dequeue());
                    }
                }
            }

            return bytes;
        }

        throw new InvalidOperationException(Loc.T("zu viele Weiterleitungen", "too many redirects"));
    }

    private static HttpClient Create()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false, DefaultProxyCredentials = CredentialCache.DefaultCredentials };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
    }
}

/// <summary>A Markdown image in the chat: shown directly (data URL, project file), or behind a "Bild laden" button (https).</summary>
internal sealed class MarkdownImage : Border
{
    private const double MaxDisplayWidth = 700;

    private static readonly Dictionary<string, (long Ticks, byte[] Bytes)> Files = new(StringComparer.OrdinalIgnoreCase);

    private readonly ImageLocation _source;
    private readonly string _alt;
    private readonly MarkdownTheme _theme;
    private readonly CancellationTokenSource _cancel = new();

    public MarkdownImage(ImageLocation source, string alt, MarkdownTheme theme)
    {
        _source = source;
        _alt = alt;
        _theme = theme;
        Margin = new Thickness(0, 2, 0, 6);
        Unloaded += (_, _) => _cancel.Cancel();
        AutomationProperties.SetName(this, string.IsNullOrWhiteSpace(alt) ? Loc.T("Bild", "Image") : alt);

        switch (source.Kind)
        {
            case ImageSourceKind.Web:
                if (WebImages.TryGet(source.Url!) is { } known)
                {
                    ShowBytes(known);
                }
                else
                {
                    ShowAskButton();
                }

                break;
            case ImageSourceKind.LocalFile:
                ShowBytes(ReadFile(source.Path!));
                break;
            default:
                ShowBytes(source.Data);
                break;
        }
    }

    private static byte[]? ReadFile(string path)
    {
        try
        {
            var ticks = File.GetLastWriteTimeUtc(path).Ticks;
            lock (Files)
            {
                if (Files.TryGetValue(path, out var cached) && cached.Ticks == ticks)
                {
                    return cached.Bytes;
                }
            }

            var bytes = File.ReadAllBytes(path);
            lock (Files)
            {
                Files[path] = (ticks, bytes);
                if (Files.Count > 20)
                {
                    Files.Remove(Files.Keys.First());
                }
            }

            return bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void ShowAskButton()
    {
        var button = new Button
        {
            Content = Loc.T($"Bild von {_source.Host} laden", $"Load image from {_source.Host}"),
            Style = Application.Current?.TryFindResource("OutlineButton") as Style,
            Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Left,
            ToolTip = Loc.T("Externe Bilder werden erst nach deinem Klick geladen.", "External images are only loaded after you click."),
        };
        AutomationProperties.SetAutomationId(button, "LoadWebImage");
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try
            {
                ShowBytes(await WebImages.FetchAsync(_source.Url!, _cancel.Token));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                button.IsEnabled = true;
                ShowNote(Loc.T($"Bild nicht geladen: {ex.Message}", $"Image not loaded: {ex.Message}"), button);
            }
        };
        Child = button;
    }

    private void ShowNote(string text, UIElement? keep = null)
    {
        var panel = new StackPanel();
        if (keep is not null)
        {
            Child = null;
            panel.Children.Add(keep);
        }

        panel.Children.Add(new TextBlock { Text = text, Foreground = _theme.Muted, TextWrapping = TextWrapping.Wrap, FontSize = _theme.FontSize - 2, Margin = new Thickness(0, 4, 0, 0) });
        Child = panel;
    }

    private void ShowBytes(byte[]? bytes)
    {
        var bitmap = bytes is null ? null : Pictures.Decode(bytes, (int)(MaxDisplayWidth * 2));
        if (bitmap is null)
        {
            Child = null;
            ShowNote(Loc.T("Bild nicht darstellbar", "Image cannot be shown"));
            return;
        }

        var image = new Image
        {
            Source = bitmap,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = MaxDisplayWidth,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = string.IsNullOrWhiteSpace(_alt) ? Loc.T("Klicken zum Vergrößern", "Click to enlarge") : _alt,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        image.MouseLeftButtonUp += (_, _) =>
            new ImageViewerWindow(Pictures.OnBackground(bitmap, Pictures.Surface(this)), string.IsNullOrWhiteSpace(_alt) ? Loc.T("Bild", "Image") : _alt, new SolidColorBrush(Pictures.Surface(this))).Show();
        var menu = new ContextMenu();
        var copy = new MenuItem { Header = Loc.T("Kopieren", "Copy") };
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetImage(Pictures.OnBackground(bitmap, Pictures.Surface(this)));
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // clipboard busy; the user can try again
            }
        };
        var save = new MenuItem { Header = Loc.T("Speichern unter …", "Save as …") };
        save.Click += (_, _) =>
        {
            var dialog = new SaveFileDialog { Filter = "PNG|*.png", FileName = Loc.T("bild.png", "image.png"), DefaultExt = ".png", OverwritePrompt = true };
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    File.WriteAllBytes(dialog.FileName, Pictures.EncodePng(Pictures.OnBackground(bitmap, Pictures.Surface(this))));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    MessageBox.Show(ex.Message, Loc.T("Speichern nicht möglich", "Could not save"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
        };
        menu.Items.Add(copy);
        menu.Items.Add(save);
        image.ContextMenu = menu;
        AutomationProperties.SetAutomationId(this, "MarkdownImage");
        Child = image;
    }
}

/// <summary>Remembers the verdict for an image address: the chat rebuilds its text for every streamed token, and data URLs can be megabytes.</summary>
internal static class ImageLocations
{
    private const int CacheSize = 40;

    private static readonly Dictionary<string, ImageLocation> Cache = [];
    private static readonly Queue<string> Order = new();

    public static ImageLocation Classify(string? url, IReadOnlyList<string> roots)
    {
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join(";", roots) + "|" + url)));
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var known) && (known.Kind != ImageSourceKind.LocalFile || File.Exists(known.Path)))
            {
                return known;
            }
        }

        var location = ImageSourcePolicy.Classify(url, roots);
        lock (Cache)
        {
            if (Cache.TryAdd(key, location))
            {
                Order.Enqueue(key);
                while (Order.Count > CacheSize)
                {
                    Cache.Remove(Order.Dequeue());
                }
            }
            else
            {
                Cache[key] = location;
            }
        }

        return location;
    }
}
