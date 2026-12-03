using System.Diagnostics;

namespace MySmartWorkSpace.Tools.SetupLauncher;

/// <summary>
/// Entry point for the setup on the share. Shows a progress window immediately, copies the large Velopack setup
/// to the local temp folder (opening it directly from the share makes Windows load and scan the whole file first,
/// which takes long before anything is visible) and starts the local copy. The window stays until the setup shows
/// its own window. Arguments are passed on to the setup.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        var texts = Texts.For(Native.IsGermanUi());
        var sourceFolder = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var source = Path.Combine(sourceFolder, SetupCopier.SetupFileName);
        if (!File.Exists(source))
        {
            Native.ShowError(texts.Title, texts.NotFound(source));
            return 1;
        }

        var root = Path.Combine(Path.GetTempPath(), "mySmartWorkSpace-Setup");
        SetupCopier.CleanupStale(root, TimeSpan.FromDays(1));
        var workFolder = Path.Combine(root, Guid.NewGuid().ToString("N"));

        try
        {
            using var job = new SetupJob(source, Path.Combine(workFolder, SetupCopier.SetupFileName), args, texts);
            job.Start();
            if (!Native.ShowProgress(texts.Title, texts.Preparing, job))
            {
                job.Cancel();
                return 1;
            }

            job.Wait();
            if (job.Error is { } error)
            {
                Native.ShowError(texts.Title, texts.Failed(error));
                return 1;
            }

            return job.WaitForSetupExit();
        }
        finally
        {
            SetupCopier.TryDeleteDirectory(workFolder);
        }
    }
}

/// <summary>Copies the setup and starts it on a background thread; reports progress for the dialog.</summary>
internal sealed class SetupJob(string source, string target, string[] arguments, Texts texts) : IProgressSource, IDisposable
{
    private static readonly TimeSpan MaxWaitForSetupWindow = TimeSpan.FromSeconds(120);

    private readonly CancellationTokenSource _cancellation = new();
    private Thread? _thread;
    private long _done;
    private long _total;
    private volatile bool _starting;
    private volatile bool _finished;
    private Process? _setup;

    public Exception? Error { get; private set; }

    public bool Finished => _finished;

    public int Percent => _total <= 0 ? 0 : (int)(Interlocked.Read(ref _done) * 100 / _total);

    public string Text => _starting ? texts.Starting : _total <= 0 ? texts.Preparing : texts.Progress(Interlocked.Read(ref _done), _total);

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "SetupJob" };
        _thread.Start();
    }

    public void Cancel()
    {
        _cancellation.Cancel();
        _thread?.Join();
    }

    public void Wait() => _thread?.Join();

    public int WaitForSetupExit()
    {
        if (_setup is null)
        {
            return 1;
        }

        _setup.WaitForExit();
        return _setup.ExitCode;
    }

    public void Dispose()
    {
        _setup?.Dispose();
        _cancellation.Dispose();
    }

    private void Run()
    {
        try
        {
            var expected = SetupCopier.ReadExpectedHash(source);
            SetupCopier.Copy(source, target, expected, (done, total) =>
            {
                Interlocked.Exchange(ref _total, total);
                Interlocked.Exchange(ref _done, done);
            }, _cancellation.Token);

            _starting = true;
            var info = new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target)! };
            foreach (var argument in arguments)
            {
                info.ArgumentList.Add(argument);
            }

            _setup = Process.Start(info) ?? throw new IOException(target);
            WaitForSetupWindow(_setup);
        }
        catch (Exception ex)
        {
            Error = ex;
        }
        finally
        {
            _finished = true;
        }
    }

    // Starting the copy can take a while (virus scan of the new exe); keep our window until the setup shows its own.
    private void WaitForSetupWindow(Process setup)
    {
        var started = Stopwatch.StartNew();
        while (started.Elapsed < MaxWaitForSetupWindow && !_cancellation.IsCancellationRequested)
        {
            setup.Refresh();
            if (setup.HasExited || setup.MainWindowHandle != IntPtr.Zero)
            {
                return;
            }

            Thread.Sleep(100);
        }
    }
}

/// <summary>German / English texts (language of the Windows display).</summary>
internal sealed class Texts(bool german)
{
    public static Texts For(bool german) => new(german);

    public string Title => "mySmartWorkSpace Setup";

    public string Preparing => german ? "Setup wird vom Netzlaufwerk bereitgestellt …" : "Getting the setup from the network share …";

    public string Starting => german ? "Setup wird gestartet – einen Moment bitte …" : "Starting the setup – one moment please …";

    public string Progress(long done, long total) =>
        german
            ? $"Setup wird bereitgestellt: {done / 1048576} von {total / 1048576} MB"
            : $"Getting the setup: {done / 1048576} of {total / 1048576} MB";

    public string NotFound(string path) =>
        german
            ? $"Die Setup-Datei wurde nicht gefunden:\n{path}\n\nBitte prüfe die Verbindung zum Netzlaufwerk."
            : $"The setup file was not found:\n{path}\n\nPlease check the connection to the network share.";

    public string Failed(Exception ex) => ex switch
    {
        SetupHashMismatchException => german
            ? "Die Setup-Datei ist beschädigt oder wird gerade auf dem Netzlaufwerk aktualisiert.\n\nBitte versuche es in einer Minute noch einmal."
            : "The setup file is damaged or is just being updated on the network share.\n\nPlease try again in a minute.",
        _ => german
            ? $"Das Setup konnte nicht bereitgestellt werden:\n{ex.Message}\n\nPrüfe die Verbindung zum Netzlaufwerk und den freien Speicherplatz."
            : $"The setup could not be prepared:\n{ex.Message}\n\nCheck the connection to the network share and the free disk space.",
    };
}
