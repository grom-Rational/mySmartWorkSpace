using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Grom.App.Browser;
using Grom.App.ViewModels;

namespace Grom.App;

public partial class MainWindow : Window
{
    private WebView2Browser? _browser;

    public MainWindow()
    {
        InitializeComponent();
    }

    public Decorator BrowserHost => BrowserHostBorder;

    public void Attach(MainViewModel viewModel, WebView2Browser browser)
    {
        DataContext = viewModel;
        _browser = browser;
        browser.UrlChanged += (_, url) => AddressBar.Text = url;
        viewModel.Messages.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add)
            {
                ChatScroll.ScrollToEnd();
                if (e.NewItems?[0] is MessageViewModel m)
                {
                    m.PropertyChanged += (_, _) => ChatScroll.ScrollToEnd();
                }
            }
        };
    }

    private void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && DataContext is MainViewModel vm)
        {
            e.Handled = true;
            if (vm.SendCommand.CanExecute(null))
            {
                vm.SendCommand.Execute(null);
            }
        }
    }

    private void AddressBar_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Go_Click(sender, e);
        }
    }

    private void Go_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _browser?.NavigateFromAddressBar(AddressBar.Text);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Adresse ungültig", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e) => _browser?.GoBack();

    private void Reload_Click(object sender, RoutedEventArgs e) => _browser?.Reload();
}
