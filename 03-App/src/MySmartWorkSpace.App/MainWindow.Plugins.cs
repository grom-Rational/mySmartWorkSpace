using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MySmartWorkSpace.PluginHost;
using Plugin = MySmartWorkSpace.PluginHost.PluginInfo;

namespace MySmartWorkSpace.App;

/// <summary>Plugin integration of the main window: sidebar entries with badge, the plugin view in the main area, the overview.</summary>
public partial class MainWindow
{
    private PluginManager? _plugins;
    private MySmartWorkSpace.Core.Ports.IUserSettings? _settings;
    private Plugin? _activePlugin;
    private readonly Dictionary<string, FrameworkElement> _pluginContent = new(StringComparer.Ordinal);

    /// <summary>Call once after the plugins are loaded.</summary>
    public void AttachPlugins(PluginManager plugins, MySmartWorkSpace.Core.Ports.IUserSettings settings)
    {
        _plugins = plugins;
        _settings = settings;
        ApplyZoom(settings.ChatZoom, settings.PluginZoom);
        PluginList.ItemsSource = plugins.Loaded.Where(p => p.View is not null).ToList();
        if (DataContext is ViewModels.MainViewModel vm)
        {
            vm.PluginsSection.SetCount(PluginList.Items.Count);
        }
        plugins.ViewRequested += (plugin, target) => Dispatcher.InvokeAsync(() => ShowPluginView(plugin, target));
        plugins.CatalogChanged += (_, _) => Dispatcher.InvokeAsync(UpdateNewsDot);
        UpdateNewsDot();
        ThreadList.PreviewMouseDown += (_, _) => { HidePluginView(); KnowledgePane.Visibility = Visibility.Collapsed; };
    }

    /// <summary>The dot at the settings button: a new plugin or an update can be installed.</summary>
    private void UpdateNewsDot()
    {
        var news = _plugins?.HasNews == true;
        PluginsNewsDot.Visibility = news ? Visibility.Visible : Visibility.Collapsed;
        PluginsButton.ToolTip = news
            ? Core.Localization.Loc.T("Einstellungen (neue Plugins oder Updates verfügbar)", "Settings (new plugins or updates available)")
            : Core.Localization.Loc.T("Einstellungen", "Settings");
    }

    /// <summary>The plugin whose view is shown; null while the chat is shown.</summary>
    public PluginInfo? ActivePlugin => _activePlugin;

    /// <summary>Shows the view of a plugin in the main area (creating it on first use) and optionally navigates to an item.</summary>
    public void ShowPluginView(PluginInfo plugin, string? target)
    {
        if (plugin.View is null || !plugin.IsLoaded)
        {
            return;
        }

        _activePlugin = plugin;
        KnowledgePane.Visibility = Visibility.Collapsed;
        PluginTitle.Text = plugin.View.Title;
        if (!_pluginContent.TryGetValue(plugin.Id, out var content))
        {
            content = CreatePluginContent(plugin);
            _pluginContent[plugin.Id] = content;
        }

        PluginContentHost.Child = content;
        PluginPane.Visibility = Visibility.Visible;
        SelectPluginEntry(plugin);
        if (target is not null)
        {
            try
            {
                plugin.View.Navigate(target);
            }
            catch (Exception ex)
            {
                _plugins?.Log.Write(Plugins.PluginLogLevel.Error, plugin.Id, $"Navigate('{target}') ist fehlgeschlagen.", ex);
            }
        }
    }

    public void HidePluginView()
    {
        if (_activePlugin is null)
        {
            return;
        }

        _activePlugin = null;
        PluginPane.Visibility = Visibility.Collapsed;
        PluginContentHost.Child = null;
        PluginList.SelectedItem = null;
    }

    /// <summary>The plugin's own view, or a placeholder with the error and "Neu laden" if it cannot be created.</summary>
    private FrameworkElement CreatePluginContent(Plugin plugin)
    {
        try
        {
            return plugin.View!.CreateContent();
        }
        catch (Exception ex)
        {
            _plugins?.Log.Write(Plugins.PluginLogLevel.Error, plugin.Id, "Die Ansicht konnte nicht erstellt werden.", ex);
            return new StackPanel
            {
                Margin = new Thickness(32),
                Children =
                {
                    new TextBlock { Text = Core.Localization.Loc.T($"Die Ansicht von „{plugin.Name}“ konnte nicht geladen werden.", $"The view of “{plugin.Name}” could not be loaded."), FontWeight = FontWeights.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = ex.Message, Margin = new Thickness(0, 8, 0, 0), Foreground = (System.Windows.Media.Brush)FindResource("ErrorBrush"), TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = Core.Localization.Loc.T("Mit „Neu laden“ oben rechts erneut versuchen. Details stehen im Plugin-Protokoll.", "Try again with “Reload” at the top right. Details are in the plugin log."), Margin = new Thickness(0, 8, 0, 0), Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush"), TextWrapping = TextWrapping.Wrap },
                },
            };
        }
    }

    private void SelectPluginEntry(Plugin plugin)
    {
        if (!ReferenceEquals(PluginList.SelectedItem, plugin) && PluginList.Items.Contains(plugin))
        {
            PluginList.SelectionChanged -= PluginList_SelectionChanged;
            PluginList.SelectedItem = plugin;
            PluginList.SelectionChanged += PluginList_SelectionChanged;
        }
    }

    private void PluginList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PluginList.SelectedItem is Plugin plugin)
        {
            ShowPluginView(plugin, null);
        }
    }

    private void ThreadList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThreadList.SelectedItem is not null)
        {
            HidePluginView();
            KnowledgePane.Visibility = Visibility.Collapsed;
        }
    }

    private void PluginBack_Click(object sender, RoutedEventArgs e) => HidePluginView();

    private void NewChat_Click(object sender, RoutedEventArgs e)
    {
        HidePluginView();
        KnowledgePane.Visibility = Visibility.Collapsed;
    }

    private void PluginReload_Click(object sender, RoutedEventArgs e)
    {
        if (_activePlugin is not { } plugin)
        {
            return;
        }

        _pluginContent.Remove(plugin.Id);
        ShowPluginView(plugin, null);
    }

    private void Plugins_Click(object sender, RoutedEventArgs e)
    {
        new SettingsWindow(_settings!, DataContext, _plugins, plugin => Dispatcher.InvokeAsync(() => ShowPluginView(plugin, null))) { Owner = this }.ShowDialog();
    }

    private void AddPlugin_Click(object sender, RoutedEventArgs e)
    {
        new SettingsWindow(_settings!, DataContext, _plugins, plugin => Dispatcher.InvokeAsync(() => ShowPluginView(plugin, null)), openPlugins: true) { Owner = this }.ShowDialog();
    }
}
