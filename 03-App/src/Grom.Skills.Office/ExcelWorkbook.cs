using ClosedXML.Excel;

namespace Grom.Skills.Office;

/// <summary>One cell value as shown by Excel, with its column header (if a header row was detected).</summary>
public sealed record ExcelField(string Column, string? Header, string Value);

public sealed record ExcelHit(string Sheet, string Cell, int Row, IReadOnlyList<ExcelField> RowValues);

public sealed record ExcelSheetInfo(string Name, string? UsedRange, int Rows, int Columns, int? HeaderRow, IReadOnlyList<string> Headers);

/// <summary>Read-only access to an xlsx/xlsm workbook. Values are the cached results Excel shows (formulas are not recalculated).</summary>
public sealed class ExcelWorkbook : IDisposable
{
    private const int HeaderSearchDepth = 10;
    private readonly XLWorkbook _book;

    public ExcelWorkbook(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length < 4 || content[0] != 'P' || content[1] != 'K')
        {
            throw new InvalidDataException("The file is not an xlsx/xlsm workbook (old .xls and HTML pages are not supported).");
        }

        _book = new XLWorkbook(new MemoryStream(content, writable: false));
    }

    public IReadOnlyList<ExcelSheetInfo> Sheets() => _book.Worksheets.Select(Info).ToList();

    /// <summary>Case-insensitive substring search over all visible values of all sheets.</summary>
    public IReadOnlyList<ExcelHit> Find(string text, int maxHits = 25)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Search text is required.", nameof(text));
        }

        var needle = text.Trim();
        var hits = new List<ExcelHit>();
        foreach (var sheet in _book.Worksheets)
        {
            var headerRow = DetectHeaderRow(sheet);
            foreach (var cell in sheet.CellsUsed(XLCellsUsedOptions.Contents))
            {
                if (!Display(cell).Contains(needle, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var row = cell.Address.RowNumber;
                if (hits.Any(h => h.Sheet == sheet.Name && h.Row == row))
                {
                    continue; // one hit per row is enough, the row is returned completely
                }

                hits.Add(new ExcelHit(sheet.Name, cell.Address.ToString()!, row, RowValues(sheet, row, headerRow == row ? null : headerRow)));
                if (hits.Count >= maxHits)
                {
                    return hits;
                }
            }
        }

        return hits;
    }

    /// <summary>Returns the values of a range (A1 notation) or the used range, as rows of display strings.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Read(string sheetName, string? range, int maxRows, int maxColumns, out string effectiveRange)
    {
        var sheet = FindSheet(sheetName);
        var used = sheet.RangeUsed(XLCellsUsedOptions.Contents);
        if (used is null)
        {
            effectiveRange = "(empty)";
            return [];
        }

        var target = string.IsNullOrWhiteSpace(range) ? used : sheet.Range(range.Trim());
        var first = target.FirstCell().Address;
        var lastRow = Math.Min(target.LastCell().Address.RowNumber, first.RowNumber + maxRows - 1);
        var lastCol = Math.Min(target.LastCell().Address.ColumnNumber, first.ColumnNumber + maxColumns - 1);
        effectiveRange = $"{first}:{XLHelper.GetColumnLetterFromNumber(lastCol)}{lastRow}";

        var rows = new List<IReadOnlyList<string>>();
        for (var r = first.RowNumber; r <= lastRow; r++)
        {
            var values = new List<string>();
            for (var c = first.ColumnNumber; c <= lastCol; c++)
            {
                values.Add(Display(Resolve(sheet.Cell(r, c))));
            }

            rows.Add(values);
        }

        return rows;
    }

    public void Dispose() => _book.Dispose();

    private IXLWorksheet FindSheet(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return _book.Worksheet(1);
        }

        return _book.Worksheets.FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Sheet '{name}' not found. Sheets: {string.Join(", ", _book.Worksheets.Select(s => s.Name))}.");
    }

    private static ExcelSheetInfo Info(IXLWorksheet sheet)
    {
        var used = sheet.RangeUsed(XLCellsUsedOptions.Contents);
        var header = DetectHeaderRow(sheet);
        IReadOnlyList<string> headers = header is { } h && used is not null
            ? Enumerable.Range(used.FirstColumn().ColumnNumber(), used.ColumnCount()).Select(c => Display(Resolve(sheet.Cell(h, c)))).ToList()
            : [];
        return new ExcelSheetInfo(
            sheet.Name,
            used?.RangeAddress.ToString(),
            used?.RowCount() ?? 0,
            used?.ColumnCount() ?? 0,
            header,
            headers);
    }

    private static List<ExcelField> RowValues(IXLWorksheet sheet, int row, int? headerRow)
    {
        var used = sheet.RangeUsed(XLCellsUsedOptions.Contents)!;
        var fields = new List<ExcelField>();
        for (var c = used.FirstColumn().ColumnNumber(); c <= used.LastColumn().ColumnNumber(); c++)
        {
            var value = Display(Resolve(sheet.Cell(row, c)));
            if (value.Length == 0)
            {
                continue;
            }

            var header = headerRow is { } h ? Display(Resolve(sheet.Cell(h, c))) : null;
            fields.Add(new ExcelField(XLHelper.GetColumnLetterFromNumber(c), string.IsNullOrEmpty(header) ? null : header, value));
        }

        return fields;
    }

    /// <summary>First row (within the top rows of the used range) that has at least two cells and only text values.</summary>
    internal static int? DetectHeaderRow(IXLWorksheet sheet)
    {
        var used = sheet.RangeUsed(XLCellsUsedOptions.Contents);
        if (used is null || used.RowCount() < 2)
        {
            return null;
        }

        var firstRow = used.FirstRow().RowNumber();
        for (var r = firstRow; r < firstRow + HeaderSearchDepth && r < used.LastRow().RowNumber(); r++)
        {
            var cells = used.Row(r - firstRow + 1).CellsUsed(XLCellsUsedOptions.Contents).Select(Resolve).ToList();
            if (cells.Count >= 2 && cells.All(c => c.DataType == XLDataType.Text))
            {
                return r;
            }
        }

        return null;
    }

    /// <summary>Merged cells carry their value in the top-left cell.</summary>
    private static IXLCell Resolve(IXLCell cell) => cell.IsMerged() ? cell.MergedRange().FirstCell() : cell;

    private static string Display(IXLCell cell)
    {
        try
        {
            return cell.GetFormattedString().Trim();
        }
        catch (Exception)
        {
            // Unsupported formula or number format: fall back to the cached raw value.
            return cell.CachedValue.ToString(System.Globalization.CultureInfo.CurrentCulture).Trim();
        }
    }
}
