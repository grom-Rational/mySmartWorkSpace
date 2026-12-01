using System.IO;
using System.Windows;
using MySmartWorkSpace.Core.Persistence;
using Velopack;

namespace MySmartWorkSpace.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Must run first: Velopack calls the exe with special arguments during install, update and uninstall.
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => AskToDeleteUserData())
            .Run();

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    private static void AskToDeleteUserData()
    {
        var dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataLayout.AppFolderName);
        if (!Directory.Exists(dataDirectory))
        {
            return;
        }

        var answer = MessageBox.Show(
            $"Sollen auch deine Daten (Projekte, Chats, Wissen, Skills, Browser-Login) gelöscht werden?\n\n{dataDirectory}\n\nBei „Nein“ bleiben sie erhalten.",
            "mySmartWorkSpace deinstallieren",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            Directory.Delete(dataDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(
                $"Die Daten konnten nicht vollständig gelöscht werden:\n{ex.Message}\n\nDu kannst den Ordner manuell löschen:\n{dataDirectory}",
                "mySmartWorkSpace deinstallieren",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
