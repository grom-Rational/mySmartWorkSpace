using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;

namespace MySmartWorkSpace.App.Browser;

/// <summary>Remembered browser placement: docked in the main window or undocked at a position (e.g. second monitor).</summary>
public sealed record BrowserPlacement(bool Undocked, double Left, double Top, double Width, double Height, bool Maximized)
{
    public static BrowserPlacement Docked { get; } = new(false, 0, 0, 0, 0, false);

    public static BrowserPlacement Load(string? file)
    {
        try
        {
            return file is not null && File.Exists(file)
                ? JsonSerializer.Deserialize<BrowserPlacement>(File.ReadAllText(file)) ?? Docked
                : Docked;
        }
        catch (Exception)
        {
            return Docked;
        }
    }

    public void Save(string? file)
    {
        if (file is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(this));
        }
        catch (IOException)
        {
            // Placement is a convenience; never fail because of it.
        }
    }

    /// <summary>True if the window would be mostly visible on the current monitors (a disconnected monitor yields false).</summary>
    public bool FitsOn(Rect virtualScreen)
    {
        var bounds = new Rect(Left, Top, Math.Max(Width, 1), Math.Max(Height, 1));
        var visible = Rect.Intersect(bounds, virtualScreen);
        return !visible.IsEmpty && visible.Width * visible.Height >= 0.5 * bounds.Width * bounds.Height;
    }
}

/// <summary>Own window for the undocked browser, with the app's title bar. Closing it docks the browser back.</summary>
public sealed class BrowserWindow : Window
{
    private readonly Border _page = new();
    private readonly Grid _root = new();
    private readonly Button _maximize;

    public BrowserWindow(UIElement content)
    {
        Title = "mySmartWorkSpace – Browser";
        try
        {
            Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/mySmartWorkSpace;component/Sparky/Sparky.ico"));
        }
        catch (IOException)
        {
            // Icon is cosmetic.
        }

        Background = Brush("SidebarBrush") ?? Brushes.WhiteSmoke;
        MinWidth = 420;
        MinHeight = 300;
        Width = 1200;
        Height = 900;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 40,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });

        // Title bar: Sparky + title left; dock back, minimize, maximize, close right.
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        buttons.Children.Add(CaptionButton("\uE944", Core.Localization.Loc.T("Wieder andocken", "Dock again"), (_, _) => Close(), "CaptionButton"));
        buttons.Children.Add(CaptionButton("\uE921", Core.Localization.Loc.T("Minimieren", "Minimize"), (_, _) => SystemCommands.MinimizeWindow(this), "CaptionButton"));
        _maximize = CaptionButton("\uE922", Core.Localization.Loc.T("Maximieren", "Maximize"), (_, _) => ToggleMaximize(), "CaptionButton");
        buttons.Children.Add(_maximize);
        buttons.Children.Add(CaptionButton("\uE8BB", Core.Localization.Loc.T("Schließen (dockt den Browser wieder an)", "Close (docks the browser again)"), (_, _) => Close(), "CloseCaptionButton"));

        var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new Sparky.SparkyFace { Width = 24, Height = 24, IsAnimated = false, Variant = Sparky.SparkyStyle.Current });
        title.Children.Add(new TextBlock
        {
            Text = "mySmartWorkSpace · Browser",
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 1),
            Foreground = Brush("TextBrush") ?? Brushes.Black,
        });

        var bar = new DockPanel();
        bar.Children.Add(buttons);
        bar.Children.Add(title);
        var titleBar = new Border
        {
            Background = Brush("SidebarBrush"),
            BorderBrush = Brush("BorderBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = bar,
        };

        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(titleBar);
        Grid.SetRow(_page, 1);
        _root.Children.Add(_page);
        _page.Child = content;
        Content = _root;

        StateChanged += (_, _) => UpdateMaximized();
    }

    /// <summary>Detaches the browser content so it can be docked back into the main window.</summary>
    public void Release() => _page.Child = null;

    private void ToggleMaximize()
    {
        if (WindowState == WindowState.Maximized)
        {
            SystemCommands.RestoreWindow(this);
        }
        else
        {
            SystemCommands.MaximizeWindow(this);
        }
    }

    private void UpdateMaximized()
    {
        var maximized = WindowState == WindowState.Maximized;
        // A maximized chrome-less window overhangs the screen by the resize border.
        _root.Margin = maximized ? new Thickness(7) : new Thickness(0);
        _maximize.Content = maximized ? "\uE923" : "\uE922";
        _maximize.ToolTip = maximized ? Core.Localization.Loc.T("Wiederherstellen", "Restore") : Core.Localization.Loc.T("Maximieren", "Maximize");
    }

    private static Button CaptionButton(string glyph, string tip, RoutedEventHandler click, string style)
    {
        var button = new Button { Content = glyph, ToolTip = tip };
        if (Application.Current?.TryFindResource(style) is Style s)
        {
            button.Style = s;
        }
        else
        {
            button.Width = 46;
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
        }

        button.Click += click;
        return button;
    }

    private static Brush? Brush(string key) => Application.Current?.TryFindResource(key) as Brush;
}
