using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MySmartWorkSpace.App.Browser;

namespace MySmartWorkSpace.E2E.Tests;

/// <summary>A dedicated STA thread with a WPF dispatcher, required to host WebView2 outside the app.</summary>
public sealed class UiThread : IDisposable
{
    private readonly Thread _thread;

    public UiThread()
    {
        using var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        _thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            ready.Set();
            Dispatcher.Run();
        })
        { IsBackground = true, Name = "E2E UI" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
        Dispatcher = dispatcher!;
    }

    public Dispatcher Dispatcher { get; }

    public Task<T> InvokeAsync<T>(Func<Task<T>> action) => Dispatcher.InvokeAsync(action).Task.Unwrap();

    public Task<T> InvokeAsync<T>(Func<T> action) => Dispatcher.InvokeAsync(action).Task;

    public void Dispose()
    {
        Dispatcher.InvokeShutdown();
        _thread.Join(TimeSpan.FromSeconds(10));
    }
}

/// <summary>Hosts a real <see cref="WebView2Browser"/> in a window for end-to-end tests.</summary>
public sealed class BrowserHarness : IAsyncDisposable
{
    private readonly UiThread _ui = new();
    private Window? _window;
    private Border? _host;

    /// <summary>Moves the browser host into a new window (like undocking) and back, as the main window does.</summary>
    public Task MoveHostToNewWindowAndBackAsync() => _ui.InvokeAsync(async () =>
    {
        _window!.Content = null;
        var other = new BrowserWindow(_host!) { Left = 100, Top = 100, Width = 900, Height = 700, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
        other.Show();
        await Task.Delay(1500);
        other.Release();
        other.Close();
        _window.Content = _host;
        await Task.Delay(1500);
        return true;
    });

    private BrowserHarness(string profileDirectory) => ProfileDirectory = profileDirectory;

    public Dispatcher Dispatcher => _ui.Dispatcher;

    public Task<T> UiAsync<T>(Func<T> action) => _ui.InvokeAsync(action);

    public WebView2Browser Browser { get; private set; } = null!;

    public string ProfileDirectory { get; }

    public static string TestPage(string name) =>
        new Uri(Path.Combine(AppContext.BaseDirectory, "TestPages", name)).AbsoluteUri;

    /// <summary>
    /// Waits until the browser process has finished writing and released the profile (Chromium holds "lockfile" while it runs),
    /// so a restart really starts from what was persisted. Replaces a fixed delay that was too short on a busy machine.
    /// </summary>
    public static async Task WaitForProfileReleaseAsync(string profileDirectory, TimeSpan? timeout = null)
    {
        var lockfile = Path.Combine(profileDirectory, "EBWebView", "lockfile");
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (File.Exists(lockfile))
        {
            try
            {
                using var _ = File.Open(lockfile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return;
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
            }
            catch (FileNotFoundException)
            {
                return;
            }
        }
    }

    public static async Task<BrowserHarness> StartAsync(string profileDirectory, MySmartWorkSpace.Core.Ports.IUserSettings? settings = null)
    {
        var harness = new BrowserHarness(profileDirectory);
        await harness._ui.InvokeAsync(async () =>
        {
            var host = new Border();
            harness._host = host;
            harness._window = new Window
            {
                Title = "Sparky E2E",
                Width = 1024,
                Height = 768,
                Left = 0,
                Top = 0,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
                ShowInTaskbar = false,
                Content = host,
            };
            harness._window.Show();
            harness.Browser = new WebView2Browser(host, settings);
            await harness.Browser.SwitchProfileAsync(profileDirectory);
            return true;
        });
        return harness;
    }

    public Task<double> ZoomAsync(double? value = null) => _ui.InvokeAsync(() =>
    {
        var view = (Microsoft.Web.WebView2.Wpf.WebView2)_host!.Child;
        if (value is not null)
        {
            view.ZoomFactor = value.Value;
        }

        return view.ZoomFactor;
    });

    public async ValueTask DisposeAsync()
    {
        await _ui.InvokeAsync(() =>
        {
            Browser?.Dispose();
            _window?.Close();
            return true;
        });
        _ui.Dispose();
    }
}

public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "msws-e2e", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        // WebView2 may still hold profile files for a moment after closing: poll briefly instead of waiting long.
        for (var attempt = 0; attempt < 50; attempt++)
        {
            try
            {
                Directory.Delete(Path, recursive: true);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(100);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }
}
