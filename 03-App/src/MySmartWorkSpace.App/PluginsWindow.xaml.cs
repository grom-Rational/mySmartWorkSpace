using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MySmartWorkSpace.PluginHost;
using MySmartWorkSpace.Plugins;

namespace MySmartWorkSpace.App;

/// <summary>Overview of all plugin folders: status, errors, switching on/off, view, settings.</summary>
public partial class PluginsWindow : Window
{
    private readonly PluginManager _manager;
    private readonly Action<PluginInfo> _openView;

    public PluginsWindow(PluginManager manager, Action<PluginInfo> openView)
    {
        InitializeComponent();
        _manager = manager;
        _openView = openView;
        PluginItems.ItemsSource = manager.Plugins;
        EmptyText.Visibility = manager.Plugins.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static PluginInfo? Plugin(object sender) => (sender as FrameworkElement)?.DataContext as PluginInfo;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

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
            Close();
            _openView(plugin);
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (Plugin(sender) is not { IsLoaded: true } plugin)
        {
            return;
        }

        try
        {
            var content = plugin.CreateSettingsView();
            if (content is null)
            {
                MessageBox.Show(this, $"Das Plugin „{plugin.Name}“ hat keine Einstellungen.", "Plugins", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            new Window
            {
                Title = $"Einstellungen – {plugin.Name}",
                Content = content,
                Owner = this,
                Width = 560,
                Height = 480,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
            }.ShowDialog();
        }
        catch (Exception ex)
        {
            _manager.Log.Write(PluginLogLevel.Error, plugin.Id, "Die Einstellungen konnten nicht geöffnet werden.", ex);
            MessageBox.Show(this, "Die Einstellungen konnten nicht geöffnet werden: " + ex.Message, "Plugins", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            MessageBox.Show(this, "Es gibt noch kein Plugin-Protokoll.", "Plugins", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
}
