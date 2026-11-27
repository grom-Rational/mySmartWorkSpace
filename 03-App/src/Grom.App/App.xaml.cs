using System.IO;
using System.Windows;
using Grom.App.Browser;
using Grom.App.ViewModels;
using Grom.Copilot;
using Grom.Core.Persistence;

namespace Grom.App;

/// <summary>
/// Composition root. Command line:
/// <c>--smoke-test &lt;resultFile&gt;</c> starts the full UI incl. browser, writes "OK" (or the error) and exits.
/// Set GROM_DATA_DIR to use a different data folder (tests do this).
/// </summary>
public partial class App : Application
{
    private CopilotAgent? _agent;
    private MainViewModel? _viewModel;
    private WebView2Browser? _browser;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var smokeResultFile = GetSmokeResultFile(e.Args);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Grom – unerwarteter Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        try
        {
            var layout = DataLayout.Default();
            var window = new MainWindow();
            _browser = new WebView2Browser(window.BrowserHost);
            Directory.CreateDirectory(layout.SkillsDirectory);
            var skills = Grom.Core.Skills.SkillRegistry.CreateDefault()
                .Add(ctx => new Grom.Skills.Office.ExcelSkill(ctx.Browser))
                .Add(ctx => new Grom.Core.Skills.ScriptSkillHost(ctx.Browser, [
                    layout.SkillsDirectory,
                    ctx.ProjectDirectory is null ? null : Path.Combine(ctx.ProjectDirectory, "skills"),
                ], learnRoot: layout.SkillsDirectory));
            _agent = new CopilotAgent(layout.CopilotDirectory, skills: skills);
            _viewModel = new MainViewModel(
                new FileProjectRepository(layout),
                new FileChatRepository(layout),
                new FileKnowledgeBaseFactory(layout),
                _agent,
                _browser,
                skillReview: new Grom.Core.Skills.SkillReviewPolicy());
            window.Attach(_viewModel, _browser);
            MainWindow = window;
            window.Show();
            await _viewModel.InitializeAsync();

            if (smokeResultFile is not null)
            {
                var ok = _browser.CurrentUrl is not null && _viewModel.SelectedProject is not null;
                await File.WriteAllTextAsync(smokeResultFile, ok ? "OK" : "FAIL: browser or project not initialized");
                Shutdown(ok ? 0 : 1);
            }
        }
        catch (Exception ex)
        {
            if (smokeResultFile is not null)
            {
                await File.WriteAllTextAsync(smokeResultFile, "FAIL: " + ex);
                Shutdown(2);
                return;
            }

            MessageBox.Show(ex.ToString(), "Grom konnte nicht starten", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Ensure the Copilot runtime flushes session state before the process ends.
        Task.Run(async () =>
        {
            if (_viewModel is not null)
            {
                await _viewModel.DisposeAsync();
            }

            if (_agent is not null)
            {
                await _agent.DisposeAsync();
            }
        }).Wait(TimeSpan.FromSeconds(10));
        _browser?.Dispose();
        base.OnExit(e);
    }

    private static string? GetSmokeResultFile(string[] args)
    {
        var index = Array.IndexOf(args, "--smoke-test");
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}
