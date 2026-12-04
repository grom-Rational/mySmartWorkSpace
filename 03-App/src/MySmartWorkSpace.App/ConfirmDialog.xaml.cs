using System.Windows;
using MySmartWorkSpace.Core.Localization;
using System.Windows.Input;
using MySmartWorkSpace.App.ViewModels;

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

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

internal sealed class WpfDialogService(Window owner) : IDialogService
{
    public bool ConfirmDelete(string title, string message) =>
        new ConfirmDialog(title, message, Loc.T("Löschen", "Delete")) { Owner = owner }.ShowDialog() == true;

    public bool Confirm(string title, string message, string confirmText) =>
        new ConfirmDialog(title, message, confirmText, destructive: false) { Owner = owner }.ShowDialog() == true;
}
