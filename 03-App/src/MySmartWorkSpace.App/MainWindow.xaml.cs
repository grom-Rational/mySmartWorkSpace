using System.Collections.Specialized;
using System.ComponentModel;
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
        UpdateDockTooltip();
        PropertyChangedEventManager.AddHandler(Localization.LocNotifier.Instance, OnLanguageRevision, nameof(Localization.LocNotifier.Revision));

        // Links in answers open in the shared browser, so Sparky and the user look at the same page.
        Markdown.MarkdownRenderer.LinkHandler = uri =>
        {
            if (uri.Scheme is "http" or "https")
            {
                browser.NavigateFromAddressBar(uri.ToString());
            }
        };
        browser.UrlChanged += (_, url) => AddressBar.Text = url;
        viewModel.KnowledgeViewRequested += (_, entry) => new KnowledgeWindow(entry) { Owner = this }.Show();

        // Local images in the chat may only come from the open project.
        void UpdateImageRoots() => Markdown.MarkdownRenderer.ImageRoots = viewModel.ProjectDirectory is { } directory ? [directory] : [];
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.ProjectDirectory))
            {
                UpdateImageRoots();
            }
        };
        UpdateImageRoots();

        // Follow new text only while the user is at the bottom; scrolling up pauses it, scrolling back down resumes it.
        ChatScroll.ScrollChanged += (_, args) =>
        {
            if (args.ExtentHeightChange == 0 && args.ViewportHeightChange == 0)
            {
                _stickToBottom = ChatScroll.VerticalOffset >= ChatScroll.ScrollableHeight - 4;
            }
            else if (_stickToBottom)
            {
                ChatScroll.ScrollToEnd();
            }
        };
        viewModel.Messages.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset || e.NewItems?[0] is MessageViewModel { Role: Core.Domain.ChatRole.User })
            {
                _stickToBottom = true;
            }

            if (e.Action == NotifyCollectionChangedAction.Add && _stickToBottom)
            {
                ChatScroll.ScrollToEnd();
            }
        };
    }

    private bool _stickToBottom = true;

    private void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && DataContext is MainViewModel pasteVm && TryPasteAttachments(pasteVm))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && DataContext is MainViewModel vm)
        {
            e.Handled = true;
            if (vm.SendCommand.CanExecute(null))
            {
                vm.SendCommand.Execute(null);
            }
        }
    }

    // ---- Attachments (spec 9.5) ----

    private void Attach_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = Core.Domain.AttachmentPolicy.DialogFilter,
            Title = Core.Localization.Loc.T("Dateien anhängen", "Attach files"),
        };
        if (dialog.ShowDialog(this) == true)
        {
            vm.AddAttachments(dialog.FileNames);
            InputBox.Focus();
        }
    }

    private void Chat_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Chat_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is MainViewModel vm && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            vm.AddAttachments(files.Where(System.IO.File.Exists));
            InputBox.Focus();
            e.Handled = true;
        }
    }

    /// <summary>Ctrl+V with an image (screenshot) or copied files attaches them; plain text pastes as usual.</summary>
    private static bool TryPasteAttachments(MainViewModel vm)
    {
        try
        {
            if (Clipboard.ContainsFileDropList())
            {
                vm.AddAttachments(Clipboard.GetFileDropList().Cast<string>().Where(System.IO.File.Exists));
                return true;
            }

            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
            {
                var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mySmartWorkSpace-paste");
                System.IO.Directory.CreateDirectory(dir);
                var path = System.IO.Path.Combine(dir, $"{Core.Localization.Loc.T("Bild", "Image")}-{DateTime.Now:yyyyMMdd-HHmmss}.png");
                using (var stream = System.IO.File.Create(path))
                {
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                    encoder.Save(stream);
                }

                vm.AddAttachments([path]);
                return true;
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or System.IO.IOException)
        {
            // Clipboard busy or unreadable: fall back to the normal paste.
        }

        return false;
    }

    private void Attachment_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement { DataContext: AttachmentItem item } && System.IO.File.Exists(item.Path))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.Path) { UseShellExecute = true })?.Dispose();
            e.Handled = true;
        }
    }

    private void WorkspacePath_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel
            && sender is System.Windows.Documents.Hyperlink { DataContext: Core.Domain.WorkspacePathLink link })
        {
            viewModel.OpenWorkspacePath(link);
            e.Handled = true;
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

    // ---- Browser docking (second monitor) ----
    private Browser.BrowserWindow? _browserWindow;
    private GridLength _browserWidth = new(0.9, GridUnitType.Star);
    private bool _closing;

    /// <summary>File that remembers whether the browser is undocked and where; null = not persisted (tests).</summary>
    public string? BrowserPlacementFile { get; set; }

    public bool IsBrowserUndocked => _browserWindow is not null;

    private void DockToggle_Click(object sender, RoutedEventArgs e)
    {
        if (IsBrowserUndocked)
        {
            DockBrowser();
        }
        else
        {
            UndockBrowser(null);
        }
    }

    /// <summary>Restores the remembered placement; stays docked if that monitor is gone.</summary>
    public void RestoreBrowserPlacement()
    {
        var placement = Browser.BrowserPlacement.Load(BrowserPlacementFile);
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (placement.Undocked && placement.FitsOn(screen))
        {
            UndockBrowser(placement);
        }
    }

    public void UndockBrowser(Browser.BrowserPlacement? placement)
    {
        if (IsBrowserUndocked)
        {
            return;
        }

        SetBrowserCollapsed(false);
        BrowserDock.Child = null;
        _browserWidth = BrowserColumn.Width;
        BrowserColumn.MinWidth = 0;
        BrowserColumn.Width = new GridLength(0);
        SetBrowserSplitterVisible(false);

        var window = new Browser.BrowserWindow(BrowserPane) { Owner = null };
        if (placement is { Width: > 0, Height: > 0 })
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = placement.Left;
            window.Top = placement.Top;
            window.Width = placement.Width;
            window.Height = placement.Height;
        }
        else
        {
            // Next to the main window, i.e. typically on the second monitor's side.
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = Left + 60;
            window.Top = Top + 60;
        }

        window.Closing += (_, _) =>
        {
            // App closing: stays undocked for the next start. User closes the browser window: docked again.
            SavePlacement(window, undocked: _closing);
            if (!_closing)
            {
                ReturnBrowser(window);
            }
        };
        _browserWindow = window;
        DockButton.Content = "\uE944";
        UpdateDockTooltip();
        window.Show();
        if (placement?.Maximized == true)
        {
            window.WindowState = WindowState.Maximized;
        }

        SavePlacement(window, undocked: true);
    }

    public void DockBrowser() => _browserWindow?.Close();

    private void OnLanguageRevision(object? sender, PropertyChangedEventArgs e)
    {
        UpdateDockTooltip();
        UpdateCollapseTooltip();
    }

    /// <summary>Tooltip of the dock button in the current language (it depends on whether the browser is docked).</summary>
    private void UpdateDockTooltip() => DockButton.ToolTip = IsBrowserUndocked
        ? Core.Localization.Loc.T("Browser wieder andocken", "Dock the browser again")
        : Core.Localization.Loc.T("Browser abdocken (eigenes Fenster, z. B. für den zweiten Monitor)", "Undock the browser (own window, e.g. for a second monitor)");

    private void ReturnBrowser(Browser.BrowserWindow window)
    {
        window.Release();
        BrowserDock.Child = BrowserPane;
        BrowserColumn.Width = _browserWidth;
        BrowserColumn.MinWidth = 420;
        SetBrowserSplitterVisible(true);
        DockButton.Content = "\uE8A7";
        _browserWindow = null;
        UpdateDockTooltip();
        Activate();
    }

    private void SetBrowserSplitterVisible(bool visible)
    {
        var v = visible ? Visibility.Visible : Visibility.Collapsed;
        BrowserSplitter.Visibility = v;
        BrowserCollapseButton.Visibility = v;
    }

    private bool _browserCollapsed;

    public bool IsBrowserCollapsed => _browserCollapsed;

    private void BrowserCollapse_Click(object sender, RoutedEventArgs e) => ToggleBrowserCollapsed();

    public void ToggleBrowserCollapsed() => SetBrowserCollapsed(!_browserCollapsed);

    /// <summary>
    /// Folds the docked browser away to the right edge. It keeps its size and is only pushed out of view (clipped by the grid), so the page
    /// keeps rendering and Sparky's screenshots and clicks keep working while it is folded away.
    /// </summary>
    private void SetBrowserCollapsed(bool collapsed)
    {
        if (collapsed == _browserCollapsed || IsBrowserUndocked)
        {
            return;
        }

        _browserCollapsed = collapsed;
        if (collapsed)
        {
            _browserWidth = BrowserColumn.Width;
            BrowserDock.Width = BrowserDock.ActualWidth;
            BrowserDock.HorizontalAlignment = HorizontalAlignment.Left;
            BrowserColumn.MinWidth = 0;
            BrowserColumn.Width = new GridLength(0);
        }
        else
        {
            BrowserDock.ClearValue(WidthProperty);
            BrowserDock.ClearValue(HorizontalAlignmentProperty);
            BrowserColumn.Width = _browserWidth;
            BrowserColumn.MinWidth = 420;
        }

        BrowserSplitter.IsEnabled = !collapsed;
        BrowserCollapseButton.Content = collapsed ? "\uE76B" : "\uE76C";
        UpdateCollapseTooltip();
    }

    private void UpdateCollapseTooltip() => BrowserCollapseButton.ToolTip = _browserCollapsed
        ? Core.Localization.Loc.T("Browser ausklappen (Strg+Umschalt+B)", "Expand browser (Ctrl+Shift+B)")
        : Core.Localization.Loc.T("Browser einklappen (Strg+Umschalt+B)", "Collapse browser (Ctrl+Shift+B)");

    // Double-click on a grip restores the default width.
    private void SidebarSplitter_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        SidebarColumn.Width = new GridLength(280);
        e.Handled = true;
    }

    private void BrowserSplitter_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        ChatColumn.Width = new GridLength(1, GridUnitType.Star);
        BrowserColumn.Width = new GridLength(0.9, GridUnitType.Star);
        e.Handled = true;
    }

    private void SavePlacement(Window window, bool undocked)
    {
        var r = window.WindowState == WindowState.Normal ? new Rect(window.Left, window.Top, window.Width, window.Height) : window.RestoreBounds;
        new Browser.BrowserPlacement(undocked, r.Left, r.Top, r.Width, r.Height, window.WindowState == WindowState.Maximized)
            .Save(BrowserPlacementFile);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel)
        {
            // Keep "undocked" remembered for the next start, then close the browser window with the app.
            _closing = true;
            _browserWindow?.Close();
        }
    }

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
        SidebarToggle.Content = collapse ? "\uE76C" : "\uE76B";
        SidebarToggle.ToolTip = collapse
            ? Core.Localization.Loc.T("Seitenleiste ausklappen (Strg+B)", "Expand sidebar (Ctrl+B)")
            : Core.Localization.Loc.T("Seitenleiste einklappen (Strg+B)", "Collapse sidebar (Ctrl+B)");
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.B && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
        {
            ToggleSidebar();
            e.Handled = true;
            return;
        }

        if (e.Key == System.Windows.Input.Key.B && System.Windows.Input.Keyboard.Modifiers == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift))
        {
            ToggleBrowserCollapsed();
            e.Handled = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }

    private void ChatSurface_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (KnowledgePane.Visibility == Visibility.Visible)
        {
            return;
        }

        var change = ZoomKeyDirection(e.Key, Keyboard.Modifiers);
        if (change is not null)
        {
            ChangeZoom(PluginPane.Visibility == Visibility.Visible, change.Value);
            e.Handled = true;
        }
    }

    private void ChatSurface_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!IsZoomModifier(Keyboard.Modifiers) || KnowledgePane.Visibility == Visibility.Visible || e.Delta == 0)
        {
            return;
        }

        ChangeZoom(PluginPane.Visibility == Visibility.Visible, Math.Sign(e.Delta));
        e.Handled = true;
    }

    internal static bool IsZoomModifier(ModifierKeys modifiers) =>
        (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == ModifierKeys.Control;

    internal static int? ZoomKeyDirection(Key key, ModifierKeys modifiers) => !IsZoomModifier(modifiers) ? null : key switch
    {
        Key.Add or Key.OemPlus => 1,
        Key.Subtract or Key.OemMinus => -1,
        Key.D0 or Key.NumPad0 => 0,
        _ => null,
    };

    private void ChangeZoom(bool plugin, int direction)
    {
        if (_settings is null)
        {
            return;
        }

        var current = plugin ? _settings.PluginZoom : _settings.ChatZoom;
        var zoom = direction == 0 ? 1 : Math.Clamp(Math.Round(current + direction * 0.1, 2), 0.5, 2.0);
        if (plugin)
        {
            _settings.PluginZoom = zoom;
        }
        else
        {
            _settings.ChatZoom = zoom;
        }

        ApplyZoom(_settings.ChatZoom, _settings.PluginZoom);
    }

    private void ApplyZoom(double chat, double plugin)
    {
        ChatMessages.LayoutTransform = new System.Windows.Media.ScaleTransform(chat, chat);
        ChatStartScreen.LayoutTransform = new System.Windows.Media.ScaleTransform(chat, chat);
        ChatComposer.LayoutTransform = new System.Windows.Media.ScaleTransform(chat, chat);
        ArchiveHint.LayoutTransform = new System.Windows.Media.ScaleTransform(chat, chat);
        PluginContentHost.LayoutTransform = new System.Windows.Media.ScaleTransform(plugin, plugin);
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

    private void Knowledge_Click(object sender, RoutedEventArgs e)
    {
        HidePluginView();
        KnowledgePane.Visibility = Visibility.Visible;
        if (KnowledgeList.SelectedItem is null && KnowledgeList.Items.Count > 0)
        {
            KnowledgeList.SelectedIndex = 0;
        }
    }

    private void KnowledgeSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        var search = KnowledgeSearch.Text.Trim();
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(vm.Knowledge);
        view.Filter = item => item is Core.Domain.KnowledgeEntry entry &&
            (entry.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase) || entry.Content.Contains(search, StringComparison.CurrentCultureIgnoreCase)
             || entry.Keywords.Any(keyword => keyword.Contains(search, StringComparison.CurrentCultureIgnoreCase)));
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
