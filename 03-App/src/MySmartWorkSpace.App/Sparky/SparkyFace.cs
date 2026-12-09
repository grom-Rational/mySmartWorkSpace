using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace MySmartWorkSpace.App.Sparky;

/// <summary>The four Sparky designs.</summary>
public enum SparkyVariant
{
    /// <summary>Four-pointed spark with a face (the name giver).</summary>
    Funke,

    /// <summary>Soft round drop, very friendly.</summary>
    Tropfen,

    /// <summary>Small screen-robot with antenna.</summary>
    Bot,

    /// <summary>Speech bubble with a face (assistant / chat).</summary>
    Blase,
}

/// <summary>
/// Sparky as vector figure in the app palette (pastel grey-blue). Drawn on a 100×100 canvas inside a Viewbox,
/// so it scales from chat avatar (28 px) to splash size. When <see cref="IsAnimated"/> it floats gently and blinks;
/// <see cref="Wink"/> closes the right eye and widens the smile.
/// </summary>
public sealed class SparkyFace : UserControl
{
    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(
        nameof(Variant), typeof(SparkyVariant), typeof(SparkyFace), new PropertyMetadata(SparkyVariant.Funke, (d, _) => ((SparkyFace)d).Build()));

    public static readonly DependencyProperty IsAnimatedProperty = DependencyProperty.Register(
        nameof(IsAnimated), typeof(bool), typeof(SparkyFace), new PropertyMetadata(true, (d, _) => ((SparkyFace)d).UpdateAnimation()));

    private static readonly Color Accent = Color.FromRgb(0x6F, 0x8F, 0xAF);
    private static readonly Color AccentDark = Color.FromRgb(0x4E, 0x6C, 0x8B);
    private static readonly Color AccentLight = Color.FromRgb(0xA9, 0xC1, 0xD9);
    private static readonly Color Ink = Color.FromRgb(0x1E, 0x26, 0x30);
    private static readonly Color Cheek = Color.FromRgb(0xF2, 0xA7, 0xA0);
    private static readonly Color Spark = Color.FromRgb(0xF4, 0xC4, 0x5A);

    private readonly Canvas _canvas = new() { Width = 100, Height = 100 };
    private readonly TranslateTransform _float = new();
    private readonly DispatcherTimer _blinkTimer = new() { Interval = TimeSpan.FromSeconds(3.7) };
    private ScaleTransform? _leftEye;
    private ScaleTransform? _rightEye;
    private Path? _smile;
    private Path? _winkSmile;

    public SparkyFace()
    {
        Content = new Viewbox { Child = _canvas, Stretch = Stretch.Uniform };
        _canvas.RenderTransform = _float;
        _blinkTimer.Tick += (_, _) => Blink();
        Loaded += (_, _) => UpdateAnimation();
        Unloaded += (_, _) => _blinkTimer.Stop();
        Build();
    }

    public SparkyVariant Variant
    {
        get => (SparkyVariant)GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    public bool IsAnimated
    {
        get => (bool)GetValue(IsAnimatedProperty);
        set => SetValue(IsAnimatedProperty, value);
    }

    /// <summary>Both eyes close briefly.</summary>
    public void Blink()
    {
        Close(_leftEye, 0);
        Close(_rightEye, 0);
    }

    /// <summary>Right eye closes for a moment, the smile turns into a grin.</summary>
    public void Wink()
    {
        Close(_rightEye, 0, hold: 0.45);
        if (_smile is not null && _winkSmile is not null)
        {
            var hold = TimeSpan.FromSeconds(0.65);
            _smile.BeginAnimation(OpacityProperty, Flip(1, 0, hold));
            _winkSmile.BeginAnimation(OpacityProperty, Flip(0, 1, hold));
        }
    }

    private static DoubleAnimationUsingKeyFrames Flip(double normal, double during, TimeSpan hold)
    {
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new LinearDoubleKeyFrame(during, TimeSpan.FromSeconds(0.08)));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(during, hold));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(normal, hold + TimeSpan.FromSeconds(0.12)));
        return a;
    }

    private static void Close(ScaleTransform? eye, double closed, double hold = 0.06)
    {
        if (eye is null)
        {
            return;
        }

        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new EasingDoubleKeyFrame(closed, TimeSpan.FromSeconds(0.07)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(closed, TimeSpan.FromSeconds(0.07 + hold)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, TimeSpan.FromSeconds(0.16 + hold)));
        eye.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    private void UpdateAnimation()
    {
        if (IsAnimated && IsLoaded)
        {
            // Starts in the middle of the cycle (offset 0), so the face does not jump when it begins to float (e.g. after the static picture of the native splash).
            _float.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-2.5, 2.5, TimeSpan.FromSeconds(1.8))
            {
                BeginTime = TimeSpan.FromSeconds(-0.9),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
            _blinkTimer.Start();
        }
        else
        {
            _float.BeginAnimation(TranslateTransform.YProperty, null);
            _blinkTimer.Stop();
        }
    }

    private void Build()
    {
        _canvas.Children.Clear();
        switch (Variant)
        {
            case SparkyVariant.Funke:
                // Glow + four-pointed spark body
                Add(new Ellipse { Width = 86, Height = 86, Fill = new RadialGradientBrush(Color.FromArgb(90, Spark.R, Spark.G, Spark.B), Color.FromArgb(0, Spark.R, Spark.G, Spark.B)) }, 7, 7);
                Add(Geo("M50,4 C55,32 68,45 96,50 C68,55 55,68 50,96 C45,68 32,55 4,50 C32,45 45,32 50,4 Z", Body(), AccentDark, 2));
                Add(new Ellipse { Width = 46, Height = 46, Fill = Body() }, 27, 27);
                Face(eyeY: 46, eyeDx: 8, smileY: 58, smileW: 9, cheeks: true);
                Add(Geo("M80,14 l2,6 6,2 -6,2 -2,6 -2,-6 -6,-2 6,-2 Z", new SolidColorBrush(Spark), null, 0));
                break;

            case SparkyVariant.Tropfen:
                Add(Geo("M50,6 C64,24 86,40 86,62 C86,82 70,94 50,94 C30,94 14,82 14,62 C14,40 36,24 50,6 Z", Body(), AccentDark, 2));
                Add(Geo("M33,44 C36,36 42,30 46,27", null, Colors.White, 3, opacity: 0.7));
                Face(eyeY: 60, eyeDx: 11, smileY: 73, smileW: 11, cheeks: true);
                break;

            case SparkyVariant.Bot:
                Add(new Line { X1 = 50, Y1 = 20, X2 = 50, Y2 = 9, Stroke = new SolidColorBrush(AccentDark), StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round });
                Add(new Ellipse { Width = 12, Height = 12, Fill = new SolidColorBrush(Spark), Stroke = new SolidColorBrush(AccentDark), StrokeThickness = 1.5 }, 44, 2);
                Add(new Rectangle { Width = 8, Height = 18, RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush(AccentDark) }, 7, 47);
                Add(new Rectangle { Width = 8, Height = 18, RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush(AccentDark) }, 85, 47);
                Add(new Rectangle { Width = 76, Height = 66, RadiusX = 20, RadiusY = 20, Fill = Body(), Stroke = new SolidColorBrush(AccentDark), StrokeThickness = 2 }, 12, 22);
                Add(new Rectangle { Width = 58, Height = 44, RadiusX = 13, RadiusY = 13, Fill = new SolidColorBrush(Color.FromRgb(0xF7, 0xF9, 0xFB)) }, 21, 33);
                Face(eyeY: 51, eyeDx: 11, smileY: 63, smileW: 10, cheeks: false);
                break;

            case SparkyVariant.Blase:
                Add(Geo("M20,12 H80 A14,14 0 0 1 94,26 V64 A14,14 0 0 1 80,78 H44 L26,93 L29,78 H20 A14,14 0 0 1 6,64 V26 A14,14 0 0 1 20,12 Z", Body(), AccentDark, 2));
                Face(eyeY: 40, eyeDx: 13, smileY: 54, smileW: 12, cheeks: true);
                Add(Geo("M84,4 l1.6,4.8 4.8,1.6 -4.8,1.6 -1.6,4.8 -1.6,-4.8 -4.8,-1.6 4.8,-1.6 Z", new SolidColorBrush(Spark), null, 0));
                break;
        }
    }

    private static Brush Body() => new LinearGradientBrush(AccentLight, Accent, 90);

    private void Face(double eyeY, double eyeDx, double smileY, double smileW, bool cheeks)
    {
        _leftEye = Eye(50 - eyeDx, eyeY);
        _rightEye = Eye(50 + eyeDx, eyeY);
        if (cheeks)
        {
            Add(new Ellipse { Width = 7, Height = 4, Fill = new SolidColorBrush(Cheek), Opacity = 0.8 }, 50 - eyeDx - 9, eyeY + 5);
            Add(new Ellipse { Width = 7, Height = 4, Fill = new SolidColorBrush(Cheek), Opacity = 0.8 }, 50 + eyeDx + 2, eyeY + 5);
        }

        var w = smileW;
        var c = System.Globalization.CultureInfo.InvariantCulture;
        _smile = Geo(string.Format(c, "M{0},{1} Q50,{2} {3},{1}", 50 - w / 2, smileY, smileY + 6, 50 + w / 2), null, Ink, 2.6);
        _winkSmile = Geo(string.Format(c, "M{0},{1} Q50,{2} {3},{1} Z", 50 - w / 2 - 2, smileY - 1, smileY + 10, 50 + w / 2 + 2), new SolidColorBrush(Ink), Ink, 1.5, opacity: 0);
        Add(_smile);
        Add(_winkSmile);
    }

    private ScaleTransform Eye(double cx, double cy)
    {
        var scale = new ScaleTransform(1, 1, 3.5, 4.5);
        var eye = new Canvas { Width = 7, Height = 9, RenderTransform = scale };
        eye.Children.Add(new Ellipse { Width = 7, Height = 9, Fill = new SolidColorBrush(Ink) });
        var shine = new Ellipse { Width = 2.6, Height = 2.6, Fill = Brushes.White };
        Canvas.SetLeft(shine, 3.6);
        Canvas.SetTop(shine, 1.4);
        eye.Children.Add(shine);
        Add(eye, cx - 3.5, cy - 4.5);
        return scale;
    }

    private static Path Geo(string data, Brush? fill, Color? stroke, double thickness, double opacity = 1) => new()
    {
        Data = Geometry.Parse(data),
        Fill = fill,
        Stroke = stroke is { } s ? new SolidColorBrush(s) : null,
        StrokeThickness = thickness,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round,
        Opacity = opacity,
    };

    private void Add(UIElement element, double left = 0, double top = 0)
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        _canvas.Children.Add(element);
    }
}
