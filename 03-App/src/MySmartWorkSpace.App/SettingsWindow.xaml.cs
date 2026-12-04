using System.Windows;
using System.Windows.Controls;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.PluginHost;
using MySmartWorkSpace.Plugins;

namespace MySmartWorkSpace.App;

/// <summary>
/// The one place for all settings: the host's own ("General"), the plugin overview, and one page per plugin that has settings
/// (the plugin hides its own settings entry point while it runs inside the host).
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly PluginManager? _plugins;
    private readonly Action<PluginInfo> _openView;
    private readonly IUserSettings _settings;
    private readonly object? _viewModel;
    private readonly Dictionary<string, FrameworkElement> _pages = new(StringComparer.Ordinal);
    private List<NavEntry> _entries = [];
    private bool _refreshingNavigation;

    public SettingsWindow(IUserSettings settings, object? viewModel, PluginManager? plugins, Action<PluginInfo> openView, bool openPlugins = false)
    {
        InitializeComponent();
        _settings = settings;
        _viewModel = viewModel;
        _plugins = plugins;
        _openView = openView;
        BuildNavigation();
        var pluginsIndex = openPlugins ? _entries.FindIndex(entry => entry.Key == "plugins") : -1;
        Navigation.SelectedIndex = pluginsIndex >= 0 ? pluginsIndex : 0;
        Loc.Changed += OnLanguageChanged;
        if (_plugins is not null)
        {
            _plugins.CatalogChanged += OnCatalogChanged;
        }

        Closed += (_, _) =>
        {
            Loc.Changed -= OnLanguageChanged;
            if (_plugins is not null)
            {
                _plugins.CatalogChanged -= OnCatalogChanged;
            }
        };
    }

    private sealed record NavEntry(string Key, string Glyph, Func<string> TitleOf, Func<FrameworkElement> Create, Func<bool>? DotOf = null)
    {
        public string Title => TitleOf();

        /// <summary>A dot after the title: something new to look at on this page.</summary>
        public bool ShowDot => DotOf?.Invoke() == true;
    }

    private void BuildNavigation()
    {
        _entries =
        [
            new("general", "\uE713", () => Loc.T("Allgemein", "General"), () => new GeneralSettingsPage(_settings, _viewModel)),
        ];
        if (_plugins is not null)
        {
            _entries.Add(new("plugins", "\uEA86", () => "Plugins", () => new PluginsPage(_plugins, plugin =>
            {
                Close();
                _openView(plugin);
            }), () => _plugins.HasNews));
            foreach (var plugin in _plugins.Loaded)
            {
                var captured = plugin;
                var content = TryCreateSettings(captured);
                if (content is not null)
                {
                    _pages["plugin:" + captured.Id] = content;
                    _entries.Add(new("plugin:" + captured.Id, "\uE8B7", () => captured.Name, () => content));
                }
            }
        }

        Navigation.ItemsSource = _entries;
    }

    private FrameworkElement? TryCreateSettings(PluginInfo plugin)
    {
        try
        {
            return plugin.CreateSettingsView();
        }
        catch (Exception ex)
        {
            _plugins?.Log.Write(PluginLogLevel.Error, plugin.Id, "The settings could not be created.", ex);
            return new StackPanel
            {
                Margin = new Thickness(24),
                Children =
                {
                    new TextBlock { Text = Loc.T($"Die Einstellungen von „{plugin.Name}“ konnten nicht geladen werden.", $"The settings of “{plugin.Name}” could not be loaded."), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = ex.Message, Margin = new Thickness(0, 8, 0, 0), Foreground = (System.Windows.Media.Brush)FindResource("ErrorBrush"), TextWrapping = TextWrapping.Wrap },
                },
            };
        }
    }

    private void Navigation_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingNavigation || Navigation.SelectedItem is not NavEntry entry)
        {
            return;
        }

        if (!_pages.TryGetValue(entry.Key, out var page))
        {
            page = entry.Create();
            _pages[entry.Key] = page;
        }

        PageHost.Child = null;
        PageHost.Child = page;
    }

    // The entries read their titles and dots when they are bound, so the list is bound again to show a new language or new news.
    private void OnLanguageChanged(object? sender, EventArgs e) => RefreshNavigation();

    private void OnCatalogChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(RefreshNavigation);

    private void RefreshNavigation()
    {
        // Rebinding changes the selection; the page itself must not be swapped (it would reload and check the share again).
        _refreshingNavigation = true;
        try
        {
            var index = Navigation.SelectedIndex;
            Navigation.ItemsSource = null;
            Navigation.ItemsSource = _entries;
            Navigation.SelectedIndex = index;
        }
        finally
        {
            _refreshingNavigation = false;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
