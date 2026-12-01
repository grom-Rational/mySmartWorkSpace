using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.PluginHost;

namespace MySmartWorkSpace.App;

/// <summary>Plugin overview: installed plugins (status, update, remove, switch on/off) and the catalog of installable plugins on the share.</summary>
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
        AvailableItems.ItemsSource = manager.Available;
        Loaded += (_, _) =>
        {
            _manager.CatalogChanged += OnCatalogChanged;
            Loc.Changed += OnCatalogChanged;
            UpdateState();
            _ = RefreshAsync();
        };
        Unloaded += (_, _) =>
        {
            _manager.CatalogChanged -= OnCatalogChanged;
            Loc.Changed -= OnCatalogChanged;
        };
        UpdateState();
    }

    private void OnCatalogChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(UpdateState);

    private async Task RefreshAsync()
    {
        try
        {
            await _manager.RefreshCatalogAsync();
        }
        catch (OperationCanceledException)
        {
            // page closed
        }
    }

    private void UpdateState()
    {
        EmptyText.Visibility = _manager.Plugins.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RestartPanel.Visibility = _manager.RestartPending ? Visibility.Visible : Visibility.Collapsed;
        var text = _manager.CatalogStatus switch
        {
            CatalogStatus.NotConfigured => Loc.T("Es ist kein Plugin-Share eingerichtet.", "No plugin share is configured."),
            CatalogStatus.NotChecked or CatalogStatus.Checking => Loc.T("Prüfe den Share …", "Checking the share …"),
            CatalogStatus.Unreachable => Loc.T("Der Plugin-Share ist nicht erreichbar (kein Netzwerk oder VPN?). Installierte Plugins laufen unverändert.", "The plugin share is not reachable (no network or VPN?). Installed plugins keep working."),
            _ => _manager.Available.Count == 0 ? Loc.T("Es sind keine weiteren Plugins verfügbar.", "No further plugins are available.") : string.Empty,
        };
        CatalogText.Text = text;
        CatalogText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static PluginInfo? Plugin(object sender) => (sender as FrameworkElement)?.DataContext as PluginInfo;

    private void RefreshCatalog_Click(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    private void Restart_Click(object sender, RoutedEventArgs e) => AppRestart.Now();

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CatalogEntry entry } button)
        {
            return;
        }

        var message = Loc.T(
            $"„{entry.Name}“ {entry.VersionText} installieren? Das Plugin läuft mit den vollen Rechten der App. Installiere nur Plugins aus vertrauenswürdigen Quellen.",
            $"Install “{entry.Name}” {entry.VersionText}? The plugin runs with the full rights of the app. Only install plugins from trusted sources.");
        if (Confirm(Loc.T("Plugin installieren", "Install plugin"), message, Loc.T("Installieren", "Install")))
        {
            await RunAsync(button, () => _manager.InstallAsync(entry));
        }
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement button || Plugin(sender) is not { AvailableUpdate: { } update } plugin)
        {
            return;
        }

        var message = Loc.T(
            $"„{plugin.Name}“ von Version {plugin.Version} auf {update.VersionText} aktualisieren? Das Plugin läuft mit den vollen Rechten der App.",
            $"Update “{plugin.Name}” from version {plugin.Version} to {update.VersionText}? The plugin runs with the full rights of the app.");
        if (Confirm(Loc.T("Plugin aktualisieren", "Update plugin"), message, Loc.T("Aktualisieren", "Update")))
        {
            await RunAsync(button, () => _manager.UpdateAsync(plugin));
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Plugin(sender) is not { } plugin)
        {
            return;
        }

        var message = Loc.T(
            $"„{plugin.Name}“ entfernen? Das Plugin wird beim nächsten Start der App gelöscht. Seine Daten bleiben erhalten.",
            $"Remove “{plugin.Name}”? The plugin is deleted the next time the app starts. Its data is kept.");
        if (Confirm(Loc.T("Plugin entfernen", "Remove plugin"), message, Loc.T("Entfernen", "Remove"), destructive: true))
        {
            _manager.Remove(plugin);
        }
    }

    private bool Confirm(string title, string message, string confirmText, bool destructive = false) =>
        new ConfirmDialog(title, message, confirmText, destructive, Loc.T("Abbrechen", "Cancel")) { Owner = Window.GetWindow(this) }.ShowDialog() == true;

    private async Task RunAsync(FrameworkElement button, Func<Task> action)
    {
        button.IsEnabled = false;
        try
        {
            await action();
            if (_manager.RestartPending)
            {
                // The restart hint sits at the top of the page.
                Scroll.ScrollToTop();
            }
        }
        catch (PluginLoadException ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "Plugins", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _manager.Log.Write(Plugins.PluginLogLevel.Error, "store", "Unerwarteter Fehler bei der Plugin-Installation.", ex);
            MessageBox.Show(Window.GetWindow(this), Loc.T("Die Aktion ist fehlgeschlagen: ", "The action failed: ") + ex.Message, "Plugins", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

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
