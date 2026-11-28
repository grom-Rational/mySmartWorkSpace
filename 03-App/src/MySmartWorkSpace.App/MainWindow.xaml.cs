using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using MySmartWorkSpace.App.Browser;
using MySmartWorkSpace.App.ViewModels;

namespace MySmartWorkSpace.App;

public partial class MainWindow : Window
{
    private WebView2Browser? _browser;

    public MainWindow()
    {
        InitializeComponent();
        // Starts maximized (XAML); StateChanged does not fire for the initial state.
        Window_StateChanged(this, EventArgs.Empty);
        // Restore size must fit small/scaled screens too.
        var work = SystemParameters.WorkArea;
        Width = Math.Min(Width, work.Width * 0.9);
        Height = Math.Min(Height, work.Height * 0.9);
        Loaded += (_, _) => ((Storyboard)FindResource("Pulse")).Begin(this, true);
    }

    public Decorator BrowserHost => BrowserHostBorder;

    public void Attach(MainViewModel viewModel, WebView2Browser browser)
    {
        DataContext = viewModel;
        _browser = browser;
        VersionText.Text = "v" + AppInfo.Version;

        // Links in answers open in the shared browser, so Sparky and the user look at the same page.
        Markdown.MarkdownRenderer.LinkHandler = uri =>
        {
            if (uri.Scheme is "http" or "https")
            {
                browser.NavigateFromAddressBar(uri.ToString());
            }
        };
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

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            SystemCommands.RestoreWindow(this);
        }
        else
        {
            SystemCommands.MaximizeWindow(this);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    // A maximized chrome-less window overhangs the screen by the resize border; pad it so nothing is cut off.
    private GridLength _sidebarWidth = new(280);

    /// <summary>Collapses/expands the chat overview (button in the title bar, Ctrl+B).</summary>
    private void SidebarToggle_Click(object sender, RoutedEventArgs e) => ToggleSidebar();

    private void ToggleSidebar()
    {
        var collapse = Sidebar.Visibility == Visibility.Visible;
        if (collapse)
        {
            _sidebarWidth = SidebarColumn.Width;
            SidebarColumn.MinWidth = 0;
            SidebarColumn.Width = new GridLength(0);
        }
        else
        {
            SidebarColumn.Width = _sidebarWidth;
            SidebarColumn.MinWidth = 220;
        }

        Sidebar.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        SidebarSplitter.Visibility = Sidebar.Visibility;
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.B && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
        {
            ToggleSidebar();
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    private void StartSparky_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => StartSparky.Wink();

    private void CopyLoginCode_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MainViewModel { LoginCode: { } code })
        {
            Clipboard.SetText(code);
        }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        var maximized = WindowState == WindowState.Maximized;
        WindowRoot.Margin = maximized ? new Thickness(7) : new Thickness(0);
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "Wiederherstellen" : "Maximieren";
    }

    private void ThreadList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(ThreadList, d) is ListBoxItem
            && DataContext is MainViewModel vm && vm.BeginRenameCommand.CanExecute(null))
        {
            vm.BeginRenameCommand.Execute(null);
        }
    }

    private void HeaderTitle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.BeginRenameCommand.CanExecute(null))
        {
            vm.BeginRenameCommand.Execute(null);
        }
    }

    private void RenameBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(() =>
            {
                RenameBox.Focus();
                RenameBox.SelectAll();
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    // Clicking elsewhere saves, like in Explorer.
    private void RenameBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (DataContext is MainViewModel { IsRenaming: true } vm)
        {
            vm.CommitRenameCommand.Execute(null);
        }
    }

    private void KnowledgeList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(KnowledgeList, d) is ListBoxItem)
        {
            ShowKnowledge_Click(sender, e);
        }
    }

    private void ShowKnowledge_Click(object sender, RoutedEventArgs e)
    {
        if (KnowledgeList.SelectedItem is Core.Domain.KnowledgeEntry entry)
        {
            new KnowledgeWindow(entry) { Owner = this }.Show();
        }
    }

    // Right-click selects the item under the mouse first, so the context menu acts on it (like Explorer).
    private void List_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox list && e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(list, d) is ListBoxItem item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void AddressBar_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        Dispatcher.BeginInvoke(AddressBar.SelectAll);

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
