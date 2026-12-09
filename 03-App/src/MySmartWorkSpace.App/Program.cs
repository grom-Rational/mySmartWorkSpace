using System.IO;
using System.Windows;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Core.Persistence;
using Velopack;

namespace MySmartWorkSpace.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        StartupTrace.Mark("Main entered");
        if (EarlySplash.ShouldShow(args))
        {
            // After "Restart" the old instance is still shutting down: show the splash while waiting for it.
            var restart = Array.IndexOf(args, AppRestart.Argument) >= 0;
            if (restart)
            {
                EarlySplash.Start();
            }

            if (!SingleInstance.TryAcquire(waitForPrevious: restart))
            {
                EarlySplash.Close();
                return 0;
            }

            // First of all, before anything that has to be loaded: the user should see a reaction to the click in the start menu.
            if (!restart)
            {
                EarlySplash.Start();
            }
        }

        return Run();
    }

    // Separate method: the JIT must not have to resolve Velopack and WPF while Main is compiled, before the early splash is started.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int Run()
    {
        // Must run first: Velopack calls the exe with special arguments during install, update and uninstall.
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => AskToDeleteUserData())
            .Run();
        StartupTrace.Mark("Velopack done");

        var app = new App();
        app.InitializeComponent();
        StartupTrace.Mark("App.xaml loaded");
        return app.Run();
    }

    private static void AskToDeleteUserData()
    {
        Loc.Language = new FileUserSettings(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataLayout.AppFolderName, "settings.json")).Language;
        var dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataLayout.AppFolderName);
        if (!Directory.Exists(dataDirectory))
        {
            return;
        }

        var answer = MessageBox.Show(
            Loc.T($"Sollen auch deine Daten (Projekte, Chats, Wissen, Skills, Browser-Login) gelöscht werden?\n\n{dataDirectory}\n\nBei „Nein“ bleiben sie erhalten.",
                $"Should your data (projects, chats, knowledge, skills, browser login) be deleted as well?\n\n{dataDirectory}\n\nIf you choose “No”, it is kept."),
            Loc.T("mySmartWorkSpace deinstallieren", "Uninstall mySmartWorkSpace"),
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
                Loc.T($"Die Daten konnten nicht vollständig gelöscht werden:\n{ex.Message}\n\nDu kannst den Ordner manuell löschen:\n{dataDirectory}",
                    $"The data could not be deleted completely:\n{ex.Message}\n\nYou can delete the folder manually:\n{dataDirectory}"),
                Loc.T("mySmartWorkSpace deinstallieren", "Uninstall mySmartWorkSpace"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
