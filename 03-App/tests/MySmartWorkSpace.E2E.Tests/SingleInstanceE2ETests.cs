using System.Diagnostics;

namespace MySmartWorkSpace.E2E.Tests;

/// <summary>A second start of the app (e.g. a repeated click in the start menu) must not open a second app.</summary>
[Collection(Collections.AppProcess)]
public sealed class SingleInstanceE2ETests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task SecondStart_EndsAtOnce_FirstKeepsRunning()
    {
        var exe = AppSmokeTests.FindAppExe();
        using var first = Start(exe);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (first.MainWindowHandle == IntPtr.Zero && !first.HasExited && DateTime.UtcNow < deadline)
            {
                await Task.Delay(200);
                first.Refresh();
            }

            Assert.False(first.HasExited, "The first instance ended by itself.");
            Assert.NotEqual(IntPtr.Zero, first.MainWindowHandle);

            using var second = Start(exe);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await second.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                second.Kill(entireProcessTree: true);
                Assert.Fail("The second instance did not end within 30s.");
            }

            Assert.Equal(0, second.ExitCode);
            first.Refresh();
            Assert.False(first.HasExited, "The first instance must keep running.");
        }
        finally
        {
            if (!first.HasExited)
            {
                first.Kill(entireProcessTree: true);
            }
        }
    }

    private Process Start(string exe)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        start.Environment["MYSMARTWORKSPACE_DATA_DIR"] = Path.Combine(_dir.Path, "data");
        start.Environment["MYSMARTWORKSPACE_PLUGIN_SOURCE"] = Path.Combine(_dir.Path, "no-plugin-share");
        return Process.Start(start)!;
    }
}
