using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace MySmartWorkSpace.App.Sparky;

/// <summary>
/// Start splash: Sparky floats in, winks, and the window fades out as soon as the app is ready (at least <see cref="MinimumDuration"/>).
/// When the native <see cref="EarlySplash"/> is already on screen, this window continues it: same card, no pop-in, the native one closes once this one is opaque.
/// </summary>
public sealed class SplashWindow : Window
{
    private const int CardWidth = 420;
    private const int CardHeight = 360;
    private const double VersionOpacity = 0.7;
    private readonly SparkyFace _face;
    private readonly TextBlock _greeting;
    private readonly TextBlock _version;
    private readonly bool _continuesNativeSplash;

    public SplashWindow(SparkyVariant variant, string version, bool continuesNativeSplash = false, bool staticImage = false)
    {
        _continuesNativeSplash = continuesNativeSplash;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = CardWidth;
        Height = CardHeight;

        _face = new SparkyFace { Variant = variant, Width = 150, Height = 150, HorizontalAlignment = HorizontalAlignment.Center, IsAnimated = !staticImage };
        var face = _face;
        face.RenderTransformOrigin = new Point(0.5, 0.5);
        var startScale = continuesNativeSplash ? 1 : 0.6;
        face.RenderTransform = new ScaleTransform(startScale, startScale);

        // The text that depends on language and version stays invisible (but keeps its space) in the picture of the native splash,
        // and it fades in after this window has taken over from it.
        var textVisibility = staticImage ? Visibility.Hidden : Visibility.Visible;
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(face);
        panel.Children.Add(new TextBlock
        {
            Text = "mySmartWorkSpace",
            FontFamily = new FontFamily("Georgia"),
            FontSize = 26,
            Foreground = (Brush)Application.Current.FindResource("TextBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 18, 0, 4),
        });
        _greeting = new TextBlock
        {
            Text = Core.Localization.Loc.T("Hallo, ich bin Sparky!", "Hello, I'm Sparky!"),
            FontSize = 14,
            Foreground = (Brush)Application.Current.FindResource("MutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = textVisibility,
            Opacity = continuesNativeSplash ? 0 : 1,
        };
        panel.Children.Add(_greeting);
        _version = new TextBlock
        {
            Text = version,
            FontSize = 11,
            Foreground = (Brush)Application.Current.FindResource("MutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 14, 0, 0),
            Opacity = continuesNativeSplash ? 0 : VersionOpacity,
            Visibility = textVisibility,
        };
        panel.Children.Add(_version);

        Content = new Border
        {
            Margin = new Thickness(20),
            CornerRadius = new CornerRadius(22),
            Background = (Brush)Application.Current.FindResource("AppBackgroundBrush"),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 3, Direction = 270, Opacity = 0.15 },
            Child = panel,
        };
        Opacity = 0;
        ContentRendered += (_, _) =>
        {
            StartupTrace.Mark("WPF splash painted");
            _rendered.TrySetResult();
        };
    }

    private readonly TaskCompletionSource _rendered = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The splash is shortest on screen this long (the wink is part of it).</summary>
    public static TimeSpan MinimumDuration { get; } = TimeSpan.FromSeconds(2);

    /// <summary>Completes when the splash has been painted for the first time, so the caller can start heavy work only after the user sees it.</summary>
    public Task Rendered => _rendered.Task;

    /// <summary>Shows the splash, keeps it at least <see cref="MinimumDuration"/> and until <paramref name="ready"/> is done, then fades it out and closes it.</summary>
    public async Task RunAsync(Task ready)
    {
        Show();
        if (_continuesNativeSplash)
        {
            await TakeOverAsync();
        }
        else
        {
            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(350));
            // The native card may have appeared in the meantime: from here on this window is the splash.
            fadeIn.Completed += (_, _) => EarlySplash.Close();
            BeginAnimation(OpacityProperty, fadeIn);
            var pop = new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(650)) { EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } };
            var scale = (ScaleTransform)_face.RenderTransform;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }

        await Task.Delay(900);
        _face.Wink();
        await Task.Delay(800);
        _face.Blink();
        await Task.Delay(MinimumDuration - TimeSpan.FromMilliseconds(900 + 800));
        await ready;

        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300));
        var done = new TaskCompletionSource();
        fade.Completed += (_, _) => done.TrySetResult();
        BeginAnimation(OpacityProperty, fade);
        await done.Task;
        Close();
    }

    /// <summary>
    /// Takes over from the native card without a visible change: this window is shown invisible, becomes opaque at once (no cross-fade, which would
    /// show the two shadows on top of each other), and the native card goes away only after two frames of this window are on screen. Then the texts fade in.
    /// </summary>
    private async Task TakeOverAsync()
    {
        await _rendered.Task;
        Opacity = 1;
        StartupTrace.Mark("WPF splash opaque");
        await NextFramesAsync(2);
        EarlySplash.Close();
        StartupTrace.Mark("Native splash closed");
        _greeting.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(400)));
        _version.BeginAnimation(OpacityProperty, new DoubleAnimation(0, VersionOpacity, TimeSpan.FromMilliseconds(400)) { BeginTime = TimeSpan.FromMilliseconds(120) });
    }

    private static Task NextFramesAsync(int count)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = 0;
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (++seen >= count)
            {
                CompositionTarget.Rendering -= handler;
                done.TrySetResult();
            }
        };
        CompositionTarget.Rendering += handler;
        return done.Task;
    }

    /// <summary>
    /// Writes the picture the native <see cref="EarlySplash"/> shows (this card without the language-dependent texts, in the current theme):
    /// width and height as two Int32, then the premultiplied BGRA pixels, deflate-compressed. Used via <c>--render-splash &lt;file&gt;</c> to produce
    /// the embedded EarlySplash.light.bin and EarlySplash.dark.bin (run it once per theme: MYSMARTWORKSPACE_DATA_DIR with a settings.json that sets the Theme).
    /// </summary>
    public static void WriteNativeCard(string path, SparkyVariant variant)
    {
        var splash = new SplashWindow(variant, string.Empty, continuesNativeSplash: true, staticImage: true);
        var card = (FrameworkElement)splash.Content;
        splash.Content = null;
        card.Measure(new Size(CardWidth, CardHeight));
        card.Arrange(new Rect(0, 0, CardWidth, CardHeight));
        card.UpdateLayout();
        // Twice the resolution: the picture is scaled down (or a bit up) to the screen's DPI and stays almost as sharp as the WPF splash that follows.
        var width = CardWidth * EarlySplash.PictureScale;
        var height = CardHeight * EarlySplash.PictureScale;
        var dpi = 96.0 * EarlySplash.PictureScale;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(card);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);

        using var file = System.IO.File.Create(path);
        file.Write(BitConverter.GetBytes(width));
        file.Write(BitConverter.GetBytes(height));
        using var deflate = new System.IO.Compression.DeflateStream(file, System.IO.Compression.CompressionLevel.SmallestSize);
        deflate.Write(pixels);
    }
}

/// <summary>Shows all four designs side by side (start with <c>--sparky-gallery</c>); click one to see it wink.</summary>
public sealed class SparkyGalleryWindow : Window
{
    public SparkyGalleryWindow()
    {
        Title = "Sparky – Entwürfe";
        Width = 900;
        Height = 380;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = (Brush)Application.Current.FindResource("AppBackgroundBrush");
        var row = new UniformGrid { Columns = 4, Margin = new Thickness(24) };
        foreach (var variant in Enum.GetValues<SparkyVariant>())
        {
            var face = new SparkyFace { Variant = variant, Width = 140, Height = 140, Cursor = System.Windows.Input.Cursors.Hand };
            face.MouseLeftButtonUp += (_, _) => face.Wink();
            var cell = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            cell.Children.Add(face);
            cell.Children.Add(new TextBlock { Text = $"{(int)variant + 1}. {variant}", FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) });
            cell.Children.Add(new SparkyFace { Variant = variant, IsAnimated = false, Width = 28, Height = 28, Margin = new Thickness(0, 10, 0, 0) });
            row.Children.Add(cell);
        }

        var root = new DockPanel();
        var hint = new TextBlock { Text = "Klick auf eine Figur: Sparky zwinkert. Darunter: Größe als Chat-Avatar.", Margin = new Thickness(24, 16, 24, 0), Foreground = (Brush)Application.Current.FindResource("MutedBrush") };
        DockPanel.SetDock(hint, Dock.Top);
        root.Children.Add(hint);
        root.Children.Add(row);
        Content = root;
    }
}
