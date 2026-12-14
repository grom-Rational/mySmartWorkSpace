using System.ComponentModel;
using System.Text;
using MySmartWorkSpace.Core.Agent;
using MySmartWorkSpace.Core.Ports;
using MySmartWorkSpace.Core.Skills;

namespace MySmartWorkSpace.Skills.Office;

/// <summary>
/// Reads Excel workbooks opened in Excel for the web (SharePoint / OneDrive for Business).
/// The file is downloaded in the background with the browser's login session and parsed locally;
/// only the requested excerpt is handed to the model.
/// </summary>
public sealed class ExcelSkill : ISkill
{
    private const int MaxHits = 25;
    private const int MaxRows = 100;
    private const int MaxColumns = 26;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(2);

    private readonly IBrowserPort _browser;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (Uri Url, DateTimeOffset LoadedAt, byte[] Content, string FileName)? _cache;

    public ExcelSkill(IBrowserPort browser, TimeProvider? time = null)
    {
        _browser = browser ?? throw new ArgumentNullException(nameof(browser));
        _time = time ?? TimeProvider.System;
        Tools =
        [
            new("excel_find",
                "Search an Excel workbook (all sheets) for a text, e.g. an ID like K_12345, and return every matching row with its column headers.",
                ([Description("Link to the workbook (SharePoint/OneDrive/Excel for the web). Empty = the workbook currently open in the shared browser.")] string url,
                 [Description("Text to search for (case-insensitive, also matches inside longer cell values)")] string text,
                 CancellationToken ct) => FindAsync(url, text, ct), Trust: ResultTrust.Untrusted),
            new("excel_read",
                "Read an Excel workbook: without sheet it lists all sheets with size and headers; with sheet it returns the values (optionally only an A1 range) as a table.",
                ([Description("Link to the workbook. Empty = the workbook currently open in the shared browser.")] string url,
                 [Description("Sheet name; empty = overview of all sheets")] string sheet,
                 [Description("Optional A1 range like A1:F40; empty = used range (truncated)")] string range,
                 CancellationToken ct) => ReadAsync(url, sheet, range, ct), Trust: ResultTrust.Untrusted),
        ];
    }

    public string Name => "excel";

    public string Description =>
        "Read Excel workbooks from SharePoint/OneDrive/Excel for the web (find IDs or values, read sheets and ranges). Read-only.";

    public string? Instructions => """
        - For questions like "is X in this file / what is stored for X", call excel_find with the link and X. Do NOT scroll or read the Excel page via browser tools.
        - Present a matching row as a Markdown table (column | value). Mention sheet and row. If nothing matches, say so clearly; do not guess.
        - Use excel_read without sheet to get an overview, then with sheet/range for details.
        - Values are the saved state of the file; edits made in the last seconds may be missing.
        """;

    public IReadOnlyList<AgentTool> Tools { get; }

    public async Task<string> FindAsync(string? url, string text, CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return "Error: text is required.";
            }

            var (content, fileName) = await LoadAsync(url, ct).ConfigureAwait(false);
            using var book = new ExcelWorkbook(content);
            var hits = book.Find(text, MaxHits);
            var sb = new StringBuilder($"Workbook: {fileName} (sheets: {string.Join(", ", book.Sheets().Select(s => s.Name))})\n");
            if (hits.Count == 0)
            {
                return sb.Append($"No cell contains '{text.Trim()}'.").ToString();
            }

            sb.Append(hits.Count >= MaxHits ? $"First {MaxHits} matching rows" : $"{hits.Count} matching row(s)").Append($" for '{text.Trim()}':\n");
            foreach (var hit in hits)
            {
                sb.Append($"\n### Sheet '{hit.Sheet}', row {hit.Row} (match in {hit.Cell})\n");
                foreach (var f in hit.RowValues)
                {
                    sb.Append("- ").Append(f.Header ?? $"Column {f.Column}").Append(": ").Append(f.Value).Append('\n');
                }
            }

            return sb.ToString();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return "Error: " + ex.Message;
        }
    }

    public async Task<string> ReadAsync(string? url, string? sheet, string? range, CancellationToken ct = default)
    {
        try
        {
            var (content, fileName) = await LoadAsync(url, ct).ConfigureAwait(false);
            using var book = new ExcelWorkbook(content);
            var sb = new StringBuilder($"Workbook: {fileName}\n");
            if (string.IsNullOrWhiteSpace(sheet))
            {
                foreach (var s in book.Sheets())
                {
                    sb.Append($"- '{s.Name}': {s.Rows} rows x {s.Columns} columns ({s.UsedRange ?? "empty"})");
                    if (s.Headers.Count > 0)
                    {
                        sb.Append($", headers in row {s.HeaderRow}: ").Append(string.Join(" | ", s.Headers));
                    }

                    sb.Append('\n');
                }

                return sb.ToString();
            }

            var rows = book.Read(sheet, range, MaxRows, MaxColumns, out var effective);
            sb.Append($"Sheet '{sheet}', range {effective}");
            if (rows.Count == MaxRows)
            {
                sb.Append($" (truncated to {MaxRows} rows; request a smaller range for more)");
            }

            sb.Append("\n\n");
            foreach (var row in rows)
            {
                sb.Append("| ").Append(string.Join(" | ", row.Select(v => v.Replace("|", "\\|").Replace("\n", " ")))).Append(" |\n");
            }

            return sb.ToString();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return "Error: " + ex.Message;
        }
    }

    private async Task<(byte[] Content, string FileName)> LoadAsync(string? url, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var pageUrl = await OpenAsync(url, ct).ConfigureAwait(false);
            var download = OfficeUrlResolver.ResolveDownloadUrl(pageUrl)
                ?? OfficeUrlResolver.ResolveDownloadUrl(url)
                ?? throw new InvalidOperationException(
                    $"'{pageUrl}' is not a recognized Excel/SharePoint document URL. Open the workbook in the browser or pass its link.");

            if (_cache is { } c && c.Url == download && _time.GetUtcNow() - c.LoadedAt < CacheLifetime)
            {
                return (c.Content, c.FileName);
            }

            var file = await _browser.DownloadAsync(download.AbsoluteUri, ct).ConfigureAwait(false);
            var name = OfficeUrlResolver.GuessFileName(pageUrl) ?? file.FileName;
            _cache = (download, _time.GetUtcNow(), file.Content, name);
            return (file.Content, name);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Shows the workbook in the shared browser (so the user sees it) and returns the resolved page URL after redirects.</summary>
    private async Task<string> OpenAsync(string? url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return (await _browser.SnapshotAsync(ct).ConfigureAwait(false)).Url;
        }

        var current = (await _browser.SnapshotAsync(ct).ConfigureAwait(false)).Url;
        if (SameDocument(current, url))
        {
            return current;
        }

        return (await _browser.NavigateAsync(AgentToolbox.NormalizeUrl(url), ct).ConfigureAwait(false)).Url;
    }

    private static bool SameDocument(string current, string requested)
    {
        var a = OfficeUrlResolver.ResolveDownloadUrl(current);
        return a is not null && a == OfficeUrlResolver.ResolveDownloadUrl(requested);
    }
}
