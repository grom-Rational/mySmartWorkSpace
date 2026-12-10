using System.Windows;
using MySmartWorkSpace.Core.Localization;
using System.Windows.Input;
using MySmartWorkSpace.App.ViewModels;
using MySmartWorkSpace.Core.Persistence;
using Microsoft.Win32;
using System.Windows.Controls;

namespace MySmartWorkSpace.App;

/// <summary>Confirmation dialog in app style (destructive primary button).</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string message, string confirmText, bool destructive = true, string? cancelText = null)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        if (cancelText is not null)
        {
            CancelButton.Content = cancelText;
        }

        if (!destructive)
        {
            // Back to the plain primary style (the XAML sets the red error colors for deleting).
            ConfirmButton.ClearValue(BackgroundProperty);
            ConfirmButton.ClearValue(BorderBrushProperty);
        }

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        };
    }

    internal void OfferWorkspaceDeletion(IReadOnlyList<string> paths)
    {
        DeleteWorkspaceCheckBox.Visibility = Visibility.Visible;
        DeleteWorkspaceText.Text = (paths.Count == 1
            ? Loc.T("Auch diesen Arbeitsordner löschen:", "Also delete this workspace:")
            : Loc.T("Auch diese Arbeitsordner löschen:", "Also delete these workspaces:")) + "\n" + string.Join('\n', paths);
    }

    internal bool DeleteWorkspace => DeleteWorkspaceCheckBox.IsChecked == true;

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

internal sealed class WpfDialogService(Window owner) : IDialogService
{
    public bool ConfirmDelete(string title, string message) =>
        new ConfirmDialog(title, message, Loc.T("Löschen", "Delete")) { Owner = owner }.ShowDialog() == true;

    public bool Confirm(string title, string message, string confirmText) =>
        new ConfirmDialog(title, message, confirmText, destructive: false) { Owner = owner }.ShowDialog() == true;

    public WorkspaceDeleteChoice ConfirmChatDeletion(string title, string message, IReadOnlyList<string> paths)
    {
        var dialog = new ConfirmDialog(title, message, Loc.T("Chat löschen", "Delete chat")) { Owner = owner };
        if (paths.Count > 0)
        {
            dialog.OfferWorkspaceDeletion(paths);
        }

        return dialog.ShowDialog() != true ? WorkspaceDeleteChoice.Cancel
            : dialog.DeleteWorkspace ? WorkspaceDeleteChoice.Delete : WorkspaceDeleteChoice.Keep;
    }

    public WorkspaceSelection? PickWorkspace(IReadOnlyList<WorkspaceOption> options)
    {
        WorkspaceSelection? selection = null;
        var list = new ListBox { MaxHeight = 260, DisplayMemberPath = nameof(WorkspaceOption.Label), ItemsSource = options, SelectedIndex = 0 };
        ShowChoice(Loc.T("Arbeitsordner wählen", "Choose workspace"), null,
            [(Loc.T("Auswahl übernehmen", "Use selection"), () =>
            {
                if (list.SelectedIndex < 0) return false;
                selection = new WorkspaceSelection(list.SelectedIndex, null);
                return true;
            }),
            (Loc.T("Vorhandenen Ordner öffnen …", "Open existing folder…"), () =>
            {
                var picker = new OpenFolderDialog();
                if (picker.ShowDialog(Window.GetWindow(list)) != true) return false;
                selection = new WorkspaceSelection(null, picker.FolderName);
                return true;
            })], list);
        return selection;
    }

    private void ShowChoice(string title, string? message, (string Text, Func<bool> Accept)[] actions, UIElement? body = null)
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        var dialog = new Window
        {
            Title = title, Owner = owner, Content = panel, Width = 620, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        if (message is not null)
        {
            panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        }

        if (body is not null) panel.Children.Add(body);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        panel.Children.Add(buttons);
        foreach (var (text, accept) in actions)
        {
            var button = new Button { Content = text, IsDefault = buttons.Children.Count == 0, Margin = new Thickness(4) };
            button.Click += (_, _) => { if (accept()) dialog.DialogResult = true; };
            buttons.Children.Add(button);
        }

        buttons.Children.Add(new Button { Content = Loc.T("Abbrechen", "Cancel"), IsCancel = true, Margin = new Thickness(4) });
        dialog.ShowDialog();
    }
}
