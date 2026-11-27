using System.Net;
using System.Net.Sockets;
using ClosedXML.Excel;
using MySmartWorkSpace.Skills.Office;

namespace MySmartWorkSpace.E2E.Tests;

/// <summary>
/// Real WebView2 against a local fake "SharePoint": the page needs a login cookie set via redirect,
/// and download.aspx only returns the workbook when that cookie is sent. Proves that downloads reuse the browser session.
/// </summary>
public sealed class ExcelSkillE2ETests : IAsyncLifetime
{
    private const string Id = "1b2c3d4e-0000-4000-8000-123456789abc";
    private readonly TempDir _dir = new();
    private readonly HttpListener _server = new();
    private readonly CancellationTokenSource _stop = new();
    private BrowserHarness _harness = null!;
    private string _base = null!;
    private int _downloadsWithoutCookie;

    public async Task InitializeAsync()
    {
        var port = FreePort();
        _base = $"http://localhost:{port}";
        _server.Prefixes.Add(_base + "/");
        _server.Start();
        _ = Task.Run(ServeAsync);
        _harness = await BrowserHarness.StartAsync(Path.Combine(_dir.Path, "profile"));
    }

    public async Task DisposeAsync()
    {
        await _stop.CancelAsync();
        _server.Close();
        await _harness.DisposeAsync();
        _dir.Dispose();
    }

    private string PageUrl => $"{_base}/:x:/r/sites/V/_layouts/15/Doc.aspx?sourcedoc=%7B{Id}%7D&file=Kunden.xlsx&action=default";

    [Fact]
    public async Task ExcelFind_OpensLink_LogsIn_AndDownloadsWithBrowserCookies()
    {
        var skill = new ExcelSkill(_harness.Browser);

        var result = await skill.FindAsync(PageUrl, "K_20002");

        Assert.Contains("Workbook: Kunden.xlsx", result);
        Assert.Contains("Sheet 'Kunden', row 3", result);
        Assert.Contains("- Name: Beispiel AG", result);
        Assert.Equal(0, _downloadsWithoutCookie);
        Assert.Contains("Doc.aspx", (await _harness.Browser.SnapshotAsync()).Url); // user sees the workbook
    }

    [Fact]
    public async Task Download_WithoutLogin_ReportsHtmlInsteadOfFile()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _harness.Browser.DownloadAsync($"{_base}/sites/V/_layouts/15/download.aspx?UniqueId={Id}"));

        Assert.Contains("web page instead of the file", ex.Message);
        Assert.Equal(1, _downloadsWithoutCookie);
    }

    private async Task ServeAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _server.GetContextAsync();
            }
            catch (Exception)
            {
                return;
            }

            try
            {
                Handle(ctx);
            }
            finally
            {
                ctx.Response.Close();
            }
        }
    }

    private void Handle(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url!.AbsolutePath;
        var loggedIn = ctx.Request.Cookies["FedAuth"]?.Value == "ok";
        var res = ctx.Response;

        if (path.EndsWith("/login", StringComparison.Ordinal))
        {
            res.AppendCookie(new Cookie("FedAuth", "ok", "/") { HttpOnly = true });
            res.Redirect(ctx.Request.QueryString["back"]!);
            return;
        }

        if (path.EndsWith("/Doc.aspx", StringComparison.OrdinalIgnoreCase))
        {
            if (!loggedIn)
            {
                res.Redirect($"{_base}/login?back={Uri.EscapeDataString(ctx.Request.Url.AbsoluteUri)}");
                return;
            }

            Write(res, "text/html", "<html><head><title>Kunden.xlsx</title></head><body>Excel für das Web</body></html>"u8.ToArray());
            return;
        }

        if (path.EndsWith("/sites/V/_layouts/15/download.aspx", StringComparison.OrdinalIgnoreCase)
            && string.Equals(ctx.Request.QueryString["UniqueId"], Id, StringComparison.OrdinalIgnoreCase))
        {
            if (!loggedIn)
            {
                Interlocked.Increment(ref _downloadsWithoutCookie);
                Write(res, "text/html", "<html>Bitte anmelden</html>"u8.ToArray());
                return;
            }

            res.AddHeader("Content-Disposition", "attachment; filename=\"Kunden.xlsx\"");
            Write(res, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", Workbook());
            return;
        }

        res.StatusCode = 404;
    }

    private static void Write(HttpListenerResponse res, string type, byte[] body)
    {
        res.ContentType = type;
        res.ContentLength64 = body.Length;
        res.OutputStream.Write(body);
    }

    private static byte[] Workbook()
    {
        using var wb = new XLWorkbook();
        var s = wb.AddWorksheet("Kunden");
        s.Cell("A1").Value = "Nummer";
        s.Cell("B1").Value = "Name";
        s.Cell("A2").Value = "K_20001";
        s.Cell("B2").Value = "Muster GmbH";
        s.Cell("A3").Value = "K_20002";
        s.Cell("B3").Value = "Beispiel AG";
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
