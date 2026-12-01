using System.Windows;
using System.Windows.Controls;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Persistence;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.App;

/// <summary>Language (applies live), appearance (applies after a restart) and the language model of the host.</summary>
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
