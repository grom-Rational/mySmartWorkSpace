using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace MySmartWorkSpace.App.Sparky;

/// <summary>Start splash: Sparky floats in, winks, and the window fades out after <see cref="Duration"/>.</summary>
public sealed class SplashWindow : Window
{
    private readonly SparkyFace _face;

    public SplashWindow(SparkyVariant variant, string version)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = 420;
        Height = 360;

        _face = new SparkyFace { Variant = variant, Width = 150, Height = 150, HorizontalAlignment = HorizontalAlignment.Center };
        var face = _face;
        face.RenderTransformOrigin = new Point(0.5, 0.5);
        face.RenderTransform = new ScaleTransform(0.6, 0.6);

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
        panel.Children.Add(new TextBlock
        {
            Text = Core.Localization.Loc.T("Hallo, ich bin Sparky!", "Hello, I'm Sparky!"),
            FontSize = 14,
            Foreground = (Brush)Application.Current.FindResource("MutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = version,
            FontSize = 11,
            Foreground = (Brush)Application.Current.FindResource("MutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 14, 0, 0),
            Opacity = 0.7,
        });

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
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(350)));
        var pop = new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(650)) { EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } };
        var scale = (ScaleTransform)_face.RenderTransform;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);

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
