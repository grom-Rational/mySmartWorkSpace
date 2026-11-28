using System.IO;
using System.Text.Json;
using System.Windows;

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

/// <summary>Own window for the undocked browser. Closing it docks the browser back.</summary>
public sealed class BrowserWindow : Window
{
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

        if (Application.Current?.TryFindResource("SidebarBrush") is System.Windows.Media.Brush background)
        {
            Background = background;
        }
        MinWidth = 420;
        MinHeight = 300;
        Width = 1200;
        Height = 900;
        Content = content;
    }
}
