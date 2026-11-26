using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace BrowserSpike;

public partial class MainWindow : Window
{
    // Usage: BrowserSpike.exe [url] [--auto]   (--auto: log results and close after 30s)
    private readonly string _url;
    private readonly bool _auto;
    private readonly string _log = Path.GetFullPath("spike.log");

    public MainWindow()
    {
        InitializeComponent();
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        _auto = args.Remove("--auto");
        _url = args.FirstOrDefault() ?? "https://myaccount.microsoft.com";
        File.WriteAllText(_log, "");
        Loaded += async (_, _) => await InitAsync();
    }

    private void Log(string s) { File.AppendAllText(_log, s + Environment.NewLine); }

    private async Task InitAsync()
    {
        try
        {
            var profile = Path.GetFullPath("../data/browser-profile");
            var options = new CoreWebView2EnvironmentOptions { AllowSingleSignOnUsingOSPrimaryAccount = true };
            var env = await CoreWebView2Environment.CreateAsync(null, profile, options);
            await Browser.EnsureCoreWebView2Async(env);
            var core = Browser.CoreWebView2;
            Log($"[init] runtime={env.BrowserVersionString} profile={profile}");

            core.NavigationCompleted += async (_, e) =>
            {
                Log($"[nav] ok={e.IsSuccess} url={core.Source}");
                var title = await core.ExecuteScriptAsync("document.title");
                Log($"[js] title={title}");
                var ax = await core.CallDevToolsProtocolMethodAsync("Accessibility.getFullAXTree", "{}");
                using var doc = JsonDocument.Parse(ax);
                var nodes = doc.RootElement.GetProperty("nodes");
                var named = nodes.EnumerateArray()
                    .Where(n => n.TryGetProperty("name", out var nm) && nm.TryGetProperty("value", out var v) && v.GetString() is { Length: > 0 })
                    .Take(8)
                    .Select(n => $"{n.GetProperty("role").GetProperty("value")}: {n.GetProperty("name").GetProperty("value")}");
                Log($"[cdp] axNodes={nodes.GetArrayLength()} sample: {string.Join(" | ", named)}");
            };

            core.Navigate(_url);
            if (_auto) { await Task.Delay(30000); Close(); }
        }
        catch (Exception ex) { Log($"[error] {ex}"); if (_auto) Close(); }
    }
}
