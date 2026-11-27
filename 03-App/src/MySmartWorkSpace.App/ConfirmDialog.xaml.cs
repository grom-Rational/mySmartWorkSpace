using System.Windows;
using System.Windows.Input;
using MySmartWorkSpace.App.ViewModels;

namespace MySmartWorkSpace.App;

/// <summary>Confirmation dialog in app style (destructive primary button).</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string message, string confirmText)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        };
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

internal sealed class WpfDialogService(Window owner) : IDialogService
{
    public bool ConfirmDelete(string title, string message) =>
        new ConfirmDialog(title, message, "Löschen") { Owner = owner }.ShowDialog() == true;
}
