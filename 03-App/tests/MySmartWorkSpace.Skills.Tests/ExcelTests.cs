using ClosedXML.Excel;
using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Skills.Office;

namespace MySmartWorkSpace.Skills.Tests;

internal static class TestWorkbooks
{
    /// <summary>Kunden: title row, header in row 3, data rows; Notizen: no header; Leer: empty.</summary>
    public static byte[] Customers()
    {
        using var wb = new XLWorkbook();
        var k = wb.AddWorksheet("Kunden");
        k.Cell("A1").Value = "Kundenliste 2026";
        k.Range("A1:D1").Merge();
        k.Cell("A3").Value = "Nummer";
        k.Cell("B3").Value = "Name";
        k.Cell("C3").Value = "Umsatz";
        k.Cell("D3").Value = "Seit";
        Row(k, 4, "K_10001", "Muster GmbH", 1234.5, new DateTime(2020, 5, 1));
        Row(k, 5, "K_10002", "Beispiel AG", 99, new DateTime(2021, 1, 15));
        Row(k, 6, "K_10003", "Kunde von K_10001", 0, new DateTime(2022, 3, 3));
        k.Cell("C4").Style.NumberFormat.Format = "#,##0.00 €";
        k.Cell("D4").Style.NumberFormat.Format = "dd.MM.yyyy";
        k.Cell("C7").FormulaA1 = "SUM(C4:C6)";

        var n = wb.AddWorksheet("Notizen");
        n.Cell("A1").Value = "k_10002 hat angerufen";
        n.Cell("B1").Value = 42;
        wb.AddWorksheet("Leer");

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Simulates a real-world workbook that ClosedXML refuses: the workbook lists a sheet whose
    /// relationship does not exist (a leftover Excel and lenient readers ignore).
    /// </summary>
    public static byte[] WithForeignXml(byte[] xlsx)
    {
        using var ms = new MemoryStream();
        ms.Write(xlsx);
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.GetEntry("xl/workbook.xml")!;
            string xml;
            using (var r = new StreamReader(entry.Open()))
            {
                xml = r.ReadToEnd();
            }

            xml = xml.Replace("<x:sheets>", "<x:sheets><x:sheet name=\"Ghost\" sheetId=\"77\" r:id=\"rIdMissing\" />", StringComparison.Ordinal);
            entry.Delete();
            using var w = new StreamWriter(zip.CreateEntry("xl/workbook.xml").Open());
            w.Write(xml);
        }

        return ms.ToArray();
    }

    private static void Row(IXLWorksheet s, int r, string nr, string name, double umsatz, DateTime seit)
    {
        s.Cell(r, 1).Value = nr;
        s.Cell(r, 2).Value = name;
        s.Cell(r, 3).Value = umsatz;
        s.Cell(r, 4).Value = seit;
    }
}

// Same collection: when two classes hit ClosedXML cold at the same time, both take ~7 s instead of ~1 s once.
[Collection("ClosedXML")]
public sealed class ExcelWorkbookTests
{
    [Fact]
    public void Find_ReturnsWholeRowWithDetectedHeaders()
    {
        using var book = new ExcelWorkbook(TestWorkbooks.Customers());

        var hit = Assert.Single(book.Find("K_10002"), h => h.Sheet == "Kunden");

        Assert.Equal(5, hit.Row);
        Assert.Equal("A5", hit.Cell);
        Assert.Equal(["Nummer", "Name", "Umsatz", "Seit"], hit.RowValues.Select(f => f.Header));
        Assert.Equal("Beispiel AG", hit.RowValues[1].Value);
    }

    [Fact]
    public void Find_IsCaseInsensitive_SubstringAndAcrossSheets()
    {
        using var book = new ExcelWorkbook(TestWorkbooks.Customers());

        var hits = book.Find("k_10001");

        Assert.Equal([("Kunden", 4), ("Kunden", 6)], hits.Select(h => (h.Sheet, h.Row)));
        Assert.Contains(book.Find("K_10002"), h => h.Sheet == "Notizen" && h.RowValues.All(f => f.Header is null));
    }

    [Fact]
    public void Find_UsesExcelDisplayFormatsAndCachedFormulaValues()
    {
        using var book = new ExcelWorkbook(TestWorkbooks.Customers());

        var row = book.Find("Muster").Single().RowValues;

        Assert.Equal("01.05.2020", row.Single(f => f.Header == "Seit").Value);
        Assert.Contains("1", row.Single(f => f.Header == "Umsatz").Value);
        Assert.EndsWith("€", row.Single(f => f.Header == "Umsatz").Value);
    }

    [Fact]
    public void Find_NoMatch_ReturnsEmpty_AndLimitIsRespected()
    {
        using var book = new ExcelWorkbook(TestWorkbooks.Customers());

        Assert.Empty(book.Find("K_99999"));
        Assert.Single(book.Find("K_", maxHits: 1));
        Assert.Throws<ArgumentException>(() => book.Find(" "));
    }

    [Fact]
    public void Sheets_DescribeSizeAndHeaders()
    {
        using var book = new ExcelWorkbook(TestWorkbooks.Customers());

        var sheets = book.Sheets();

        Assert.Equal(["Kunden", "Notizen", "Leer"], sheets.Select(s => s.Name));
        Assert.Equal(3, sheets[0].HeaderRow);
        Assert.Equal(["Nummer", "Name", "Umsatz", "Seit"], sheets[0].Headers);
        Assert.Null(sheets[1].HeaderRow);
        Assert.Equal(0, sheets[2].Rows);
    }

    [Fact]
    public void Read_RangeAndTruncation()
    {
        using var book = new ExcelWorkbook(TestWorkbooks.Customers());

        var rows = book.Read("kunden", "A3:B5", 100, 26, out var range);
        Assert.Equal("A3:B5", range);
        Assert.Equal(["Nummer", "Name"], rows[0]);
        Assert.Equal("Beispiel AG", rows[2][1]);

        var limited = book.Read("Kunden", null, 2, 2, out var r2);
        Assert.Equal(2, limited.Count);
        Assert.Equal("A1:B2", r2);
        Assert.Equal("Kundenliste 2026", limited[0][0]);

        Assert.Throws<ArgumentException>(() => book.Read("Gibtsnicht", null, 10, 10, out _));
    }

    [Fact]
    public void NonWorkbookContent_IsRejected() =>
        Assert.Throws<InvalidDataException>(() => new ExcelWorkbook("<html>login</html>"u8.ToArray()));

    [Fact]
    public void LenientReader_GivesSameResults()
    {
        using var strict = new ExcelWorkbook(TestWorkbooks.Customers());
        using var lenient = new ExcelWorkbook(TestWorkbooks.Customers(), forceLenient: true);

        Assert.Equal("ClosedXML", strict.Reader);
        Assert.Equal("ExcelDataReader", lenient.Reader);
        Assert.Equal(strict.Sheets().Select(s => (s.Name, s.HeaderRow)), lenient.Sheets().Select(s => (s.Name, s.HeaderRow)));
        Assert.Equal(strict.Sheets()[0].Headers, lenient.Sheets()[0].Headers);
        Assert.Equal(
            strict.Find("K_1000").Select(h => (h.Sheet, h.Cell)),
            lenient.Find("K_1000").Select(h => (h.Sheet, h.Cell)));

        var row = lenient.Find("Muster").Single().RowValues;
        Assert.Equal("Muster GmbH", row.Single(f => f.Header == "Name").Value);
        Assert.Equal(new DateTime(2020, 5, 1).ToString("d"), row.Single(f => f.Header == "Seit").Value);
        Assert.EndsWith("€", row.Single(f => f.Header == "Umsatz").Value);
    }

    [Fact]
    public void MacroWorkbookWithXmlClosedXmlRejects_IsReadWithFallback()
    {
        var broken = TestWorkbooks.WithForeignXml(TestWorkbooks.Customers());

        using var book = new ExcelWorkbook(broken);

        Assert.Equal("ExcelDataReader", book.Reader);
        var hit = Assert.Single(book.Find("K_10002"), h => h.Sheet == "Kunden");
        Assert.Equal("Beispiel AG", hit.RowValues.Single(f => f.Header == "Name").Value);
    }

    [Theory]
    [InlineData(0.256, "0.0%", "25,6 %")]
    [InlineData(1234.5, "#,##0.00", "1.234,50")]
    [InlineData(1234.5, "#,##0", "1.235")]
    [InlineData(7.0, "General", "7")]
    [InlineData(true, null, "WAHR")]
    public void LenientDisplay_FollowsNumberFormat(object raw, string? format, string expected)
    {
        var old = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            Assert.Equal(expected, ExcelWorkbook.DisplayLenient(raw, format));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = old;
        }
    }
}

[Collection("ClosedXML")]
public sealed class ExcelSkillTests
{
    private const string Page = "https://contoso.sharepoint.com/:x:/r/sites/V/_layouts/15/Doc.aspx?sourcedoc=%7B1B2C3D4E-0000-4000-8000-123456789ABC%7D&file=Kunden.xlsx";
    private const string Download = "https://contoso.sharepoint.com/sites/V/_layouts/15/download.aspx?UniqueId=1b2c3d4e-0000-4000-8000-123456789abc";

    [Fact]
    public async Task Find_WithLink_NavigatesDownloadsAndFormatsRow()
    {
        var browser = new FakeBrowser();
        var skill = new ExcelSkill(browser);

        var result = await skill.FindAsync(Page, "K_10002");

        Assert.Equal([Page], browser.Navigations);
        Assert.Equal([Download], browser.Downloads);
        Assert.Contains("Workbook: Kunden.xlsx", result);
        Assert.Contains("Sheet 'Kunden', row 5", result);
        Assert.Contains("- Name: Beispiel AG", result);
        Assert.Contains("Sheet 'Notizen', row 1", result);
    }

    [Fact]
    public async Task Find_WithoutLink_UsesCurrentPage_AndCachesDownload()
    {
        var browser = new FakeBrowser { Current = Page };
        var skill = new ExcelSkill(browser);

        await skill.FindAsync("", "K_10001");
        await skill.ReadAsync(Page, "", "");

        Assert.Empty(browser.Navigations); // already open
        Assert.Single(browser.Downloads);
    }

    [Fact]
    public async Task Cache_ExpiresAfterTwoMinutes()
    {
        var time = new ManualTime();
        var browser = new FakeBrowser { Current = Page };
        var skill = new ExcelSkill(browser, time);

        await skill.FindAsync("", "x");
        time.Advance(TimeSpan.FromMinutes(3));
        await skill.FindAsync("", "x");

        Assert.Equal(2, browser.Downloads.Count);
    }

    [Fact]
    public async Task NoMatch_And_Errors_AreReportedAsText()
    {
        var skill = new ExcelSkill(new FakeBrowser { Current = Page });
        Assert.Contains("No cell contains 'K_99999'", await skill.FindAsync("", "K_99999"));

        var notExcel = new ExcelSkill(new FakeBrowser { Current = "https://example.com/" });
        Assert.StartsWith("Error: 'https://example.com/' is not a recognized", await notExcel.FindAsync("", "x"));

        var html = new ExcelSkill(new FakeBrowser { Current = Page, Content = "<html/>"u8.ToArray() });
        Assert.StartsWith("Error: The file is not an Excel workbook", await html.FindAsync("", "x"));
    }

    [Fact]
    public async Task Read_OverviewAndTable()
    {
        var skill = new ExcelSkill(new FakeBrowser { Current = Page });

        var overview = await skill.ReadAsync("", "", "");
        Assert.Contains("'Kunden': ", overview);
        Assert.Contains("headers in row 3: Nummer | Name | Umsatz | Seit", overview);

        var table = await skill.ReadAsync("", "Kunden", "A3:B4");
        Assert.Contains("| Nummer | Name |", table);
        Assert.Contains("| K_10001 | Muster GmbH |", table);
    }

    [Fact]
    public void Skill_ExposesTwoDescribedTools()
    {
        var skill = new ExcelSkill(new FakeBrowser());
        Assert.Equal(["excel_find", "excel_read"], skill.Tools.Select(t => t.Name));
        Assert.False(string.IsNullOrWhiteSpace(skill.Instructions));
    }

    [Fact]
    public async Task Guarded_LocalFilesOutsideTheWorkspace_AndNetworkPaths_AreRefused_BeforeAnythingIsRead()
    {
        var work = Path.Combine(Path.GetTempPath(), "msw-excel-" + Guid.NewGuid().ToString("N"));
        var browser = new FakeBrowser();
        var approval = new CountingApproval();
        var skill = new ExcelSkill(new GuardedBrowser(browser, approval, new UrlAccess(work, null)));

        var outside = await skill.FindAsync(new Uri(Path.Combine(Path.GetTempPath(), "Gehaelter.xlsx")).AbsoluteUri, "x");
        var unc = await skill.ReadAsync("file://angreifer/freigabe/zeit.xlsx", "", "");

        Assert.StartsWith("Error: BLOCKED:", outside);
        Assert.StartsWith("Error: BLOCKED:", unc);
        Assert.Empty(browser.Navigations);
        Assert.Empty(browser.Downloads);
        Assert.Equal(0, approval.Asked);
    }

    [Fact]
    public async Task Guarded_NewSharePointHost_AsksFirst_AndDeniedMeansNoNavigationAndNoDownload()
    {
        var browser = new FakeBrowser();
        var approval = new CountingApproval();
        var skill = new ExcelSkill(new GuardedBrowser(browser, approval, new UrlAccess(null, null)));

        var denied = await skill.FindAsync(Page, "K_10002");

        Assert.StartsWith("Error: DENIED", denied);
        Assert.Equal(1, approval.Asked);
        Assert.Empty(browser.Navigations);
        Assert.Empty(browser.Downloads);

        approval.Choice = ApprovalChoice.Once;
        Assert.Contains("Beispiel AG", await skill.FindAsync(Page, "K_10002"));
        Assert.Equal([Page], browser.Navigations);
        Assert.Equal([Download], browser.Downloads); // the page host is trusted for the download after it was opened
    }

    private sealed class CountingApproval : IActionApproval
    {
        public ApprovalChoice Choice { get; set; } = ApprovalChoice.Deny;

        public int Asked { get; private set; }

        public Task<bool> ApproveAsync(ActionApprovalRequest request, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ApprovalChoice> ChooseAsync(ActionApprovalRequest request, CancellationToken ct = default)
        {
            Asked++;
            return Task.FromResult(Choice);
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class FakeBrowser : IBrowserPort
    {
        public string Current { get; set; } = "about:blank";

        public byte[] Content { get; init; } = TestWorkbooks.Customers();

        public List<string> Navigations { get; } = [];

        public List<string> Downloads { get; } = [];

        public Task<PageSnapshot> NavigateAsync(string url, CancellationToken ct = default)
        {
            Navigations.Add(url);
            Current = url;
            return SnapshotAsync(ct);
        }

        public Task<PageSnapshot> SnapshotAsync(CancellationToken ct = default) =>
            Task.FromResult(new PageSnapshot(Current, "Excel", [], string.Empty));

        public Task<DownloadedFile> DownloadAsync(string url, CancellationToken ct = default)
        {
            Downloads.Add(url);
            return Task.FromResult(new DownloadedFile(url, "download.aspx", null, Content));
        }

        public Task<string> ClickAsync(string elementRef, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> TypeAsync(string elementRef, string text, bool submit, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> ReadTextAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
