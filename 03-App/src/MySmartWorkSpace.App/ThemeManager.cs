using System.IO;
using System.Windows;
using Microsoft.Win32;
using MySmartWorkSpace.Core.Persistence;

namespace MySmartWorkSpace.App;

/// <summary>
/// Light or dark appearance. "system" follows the Windows setting "default app mode". The choice is read once at the start
/// (the styles resolve their colors when they are loaded); a change in the settings applies after a restart.
/// </summary>
public static class ThemeManager
{
    private static bool _initialized;

    /// <summary>The appearance this run uses.</summary>
    public static bool IsDark { get; private set; }

    public static bool Resolve(string? theme) => FileUserSettings.NormalizeTheme(theme) switch
    {
        FileUserSettings.ThemeDark => true,
        FileUserSettings.ThemeLight => false,
        _ => SystemPrefersDark(),
    };

    public static void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        var layout = Core.Persistence.DataLayout.Default();
        IsDark = Resolve(new FileUserSettings(layout.SettingsFile).Theme);
    }

    internal static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }
}

/// <summary>The color dictionary of the app: always Colors.xaml, in dark mode Colors.Dark.xaml on top (overrides the same keys).</summary>
public sealed class ThemedColors : ResourceDictionary
{
    public ThemedColors()
    {
        ThemeManager.EnsureInitialized();
        MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Colors.xaml") });
        if (ThemeManager.IsDark)
        {
            MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Colors.Dark.xaml") });
        }
    }
}
