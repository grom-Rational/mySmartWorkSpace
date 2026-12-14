using System.Windows;
using System.Windows.Controls;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.App;

/// <summary>Language (applies live), appearance (applies after a restart), the language model of the host and the websites Sparky may open.</summary>
public partial class GeneralSettingsPage : UserControl
{
    private readonly IUserSettings _settings;
    private readonly string _themeAtStart;

    public GeneralSettingsPage(IUserSettings settings, object? viewModel)
    {
        InitializeComponent();
        _settings = settings;
        _themeAtStart = FileUserSettings.NormalizeTheme(settings.Theme);
        LanguageBox.SelectedValue = Loc.Language;
        ThemeBox.SelectedValue = _themeAtStart;
        if (viewModel is null)
        {
            ModelPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            DataContext = viewModel;
        }

        RefreshTrusted();
    }

    private void RefreshTrusted()
    {
        var hosts = _settings.TrustedHosts;
        TrustedEmpty.Visibility = hosts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TrustedList.Items.Clear();
        foreach (var host in hosts)
        {
            var remove = new Button
            {
                Content = Loc.T("Entfernen", "Remove"),
                Style = (Style)FindResource("OutlineButton"),
                Padding = new Thickness(10, 3, 10, 3),
                FontSize = 12,
                Tag = host,
            };
            remove.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, Loc.T($"{host} entfernen", $"Remove {host}"));
            remove.Click += (_, _) =>
            {
                _settings.UntrustHost(host);
                RefreshTrusted();
            };
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = "*." + host, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            TrustedList.Items.Add(row);
        }
    }

    private void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageBox.SelectedValue is string language && language != Loc.Language)
        {
            _settings.Language = language;
            Loc.Language = language;
        }
    }

    private void Theme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeBox.SelectedValue is not string theme)
        {
            return;
        }

        _settings.Theme = theme;
        RestartPanel.Visibility = theme == _themeAtStart ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Restart_Click(object sender, RoutedEventArgs e) => AppRestart.Now();
}
