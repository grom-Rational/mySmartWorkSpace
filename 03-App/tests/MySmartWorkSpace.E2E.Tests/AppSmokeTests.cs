using System.Diagnostics;

namespace MySmartWorkSpace.E2E.Tests;

/// <summary>Collection name of all tests that start the real app process; they run one after the other (not next to each other).</summary>
public static class Collections
{
    public const string AppProcess = "App process";
}

/// <summary>Starts the real mySmartWorkSpace.exe (UI + WebView2 + file persistence) against an isolated data folder.</summary>
[Collection(Collections.AppProcess)]
public sealed class AppSmokeTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task App_StartsWithDefaultProjectAndBrowser()
    {
        var exe = FindAppExe();
        var resultFile = Path.Combine(_dir.Path, "smoke.txt");
        var data = Path.Combine(_dir.Path, "data");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        start.ArgumentList.Add("--smoke-test");
        start.ArgumentList.Add(resultFile);
        start.Environment["MYSMARTWORKSPACE_DATA_DIR"] = data;

        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("mySmartWorkSpace.exe did not finish the smoke test within 90s.");
        }

        Assert.True(File.Exists(resultFile), "Smoke result file missing.");
        Assert.Equal("OK", await File.ReadAllTextAsync(resultFile));
        Assert.Equal(0, process.ExitCode);
        Assert.True(File.Exists(Path.Combine(data, "projects", "allgemein", "project.json")));
        Assert.True(Directory.Exists(Path.Combine(data, "projects", "allgemein", "browser-profile", "EBWebView")));
    }

    internal static string FindAppExe()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "mySmartWorkSpace.exe");
        if (File.Exists(local))
        {
            return local;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MySmartWorkSpace.slnx")))
        {
            dir = dir.Parent;
        }

        var candidate = dir is null ? null : Directory.GetFiles(Path.Combine(dir.FullName, "src", "MySmartWorkSpace.App", "bin"), "mySmartWorkSpace.exe", SearchOption.AllDirectories).FirstOrDefault();
        return candidate ?? throw new FileNotFoundException("mySmartWorkSpace.exe not found. Build the solution first.");
    }
}
