using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.PluginHost;

namespace MySmartWorkSpace.App;

/// <summary>Overview of all plugin folders: status, errors, switching on/off, opening the view.</summary>
public partial class PluginsPage : UserControl
{
    private readonly PluginManager _manager;
    private readonly Action<PluginInfo> _openView;

    public PluginsPage(PluginManager manager, Action<PluginInfo> openView)
    {
        InitializeComponent();
        _manager = manager;
        _openView = openView;
        PluginItems.ItemsSource = manager.Plugins;
        EmptyText.Visibility = manager.Plugins.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static PluginInfo? Plugin(object sender) => (sender as FrameworkElement)?.DataContext as PluginInfo;

    private void Enabled_Click(object sender, RoutedEventArgs e)
    {
        if (Plugin(sender) is { } plugin && sender is CheckBox box)
        {
            _manager.SetEnabled(plugin, box.IsChecked == true);
            box.IsChecked = plugin.Enabled;
        }
    }

    private void OpenView_Click(object sender, RoutedEventArgs e)
    {
        if (Plugin(sender) is { View: not null } plugin)
        {
            _openView(plugin);
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Plugin(sender) is { } plugin)
        {
            Open(plugin.Directory);
        }
    }

    private void OpenPluginsFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_manager.PluginsDirectory);
        Open(_manager.PluginsDirectory);
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(_manager.Log.File))
        {
            Open(_manager.Log.File);
        }
        else
        {
            MessageBox.Show(Window.GetWindow(this), Loc.T("Es gibt noch kein Plugin-Protokoll.", "There is no plugin log yet."), "Plugins", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
}
