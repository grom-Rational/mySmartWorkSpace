using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using ExcelDataReader;

namespace MySmartWorkSpace.Skills.Office;

/// <summary>One cell value as shown by Excel, with its column header (if a header row was detected).</summary>
public sealed record ExcelField(string Column, string? Header, string Value);

public sealed record ExcelHit(string Sheet, string Cell, int Row, IReadOnlyList<ExcelField> RowValues);

public sealed record ExcelSheetInfo(string Name, string? UsedRange, int Rows, int Columns, int? HeaderRow, IReadOnlyList<string> Headers);

/// <summary>
/// Read-only access to a workbook (xlsx, xlsm, xlsb, xls). Values are the cached results Excel shows (formulas are not recalculated).
/// ClosedXML is used first because it renders number formats exactly; files it cannot open (complex macro workbooks,
/// unusual XML, binary formats) are read with the lenient ExcelDataReader instead. Macros are never executed.
/// </summary>
public sealed class ExcelWorkbook : IDisposable
{
    private const int HeaderSearchDepth = 10;
    private readonly List<Sheet> _sheets;

    static ExcelWorkbook() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // needed for .xls

    public ExcelWorkbook(byte[] content)
        : this(content, forceLenient: false)
    {
    }

    internal ExcelWorkbook(byte[] content, bool forceLenient)
    {
        ArgumentNullException.ThrowIfNull(content);
        var isZip = content.Length >= 4 && content[0] == 'P' && content[1] == 'K';
        var isOle = content.Length >= 8 && content[0] == 0xD0 && content[1] == 0xCF && content[2] == 0x11 && content[3] == 0xE0;
        if (!isZip && !isOle)
        {
            throw new InvalidDataException("The file is not an Excel workbook (the server may have returned a web page).");
        }

        Exception? strictError = null;
        if (isZip && !forceLenient)
        {
            try
            {
                _sheets = LoadStrict(content);
                Reader = "ClosedXML";
                return;
            }
            catch (Exception ex)
            {
                strictError = ex;
            }
        }

        try
        {
            _sheets = LoadLenient(content);
            Reader = "ExcelDataReader";
        }
        catch (Exception ex)
        {
            throw new InvalidDataException(
                $"The workbook could not be read ({ex.Message}{(strictError is null ? string.Empty : "; strict reader: " + strictError.Message)}).", ex);
        }
    }

    /// <summary>Which reader parsed the file (diagnostics).</summary>
    public string Reader { get; }

    public IReadOnlyList<ExcelSheetInfo> Sheets() => _sheets.Select(Info).ToList();

    /// <summary>Case-insensitive substring search over all visible values of all sheets.</summary>
    public IReadOnlyList<ExcelHit> Find(string text, int maxHits = 25)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Search text is required.", nameof(text));
        }

        var needle = text.Trim();
        var hits = new List<ExcelHit>();
        foreach (var sheet in _sheets)
        {
            var headerRow = DetectHeaderRow(sheet);
            for (var r = 0; r < sheet.RowCount; r++)
            {
                var c = sheet.Rows[r].FindIndex(v => v.Contains(needle, StringComparison.OrdinalIgnoreCase));
                if (c < 0)
                {
                    continue;
                }

                hits.Add(new ExcelHit(sheet.Name, Address(r, c), r + 1, RowValues(sheet, r, headerRow == r ? null : headerRow)));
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
        var used = UsedBounds(sheet);
        if (used is null)
        {
            effectiveRange = "(empty)";
            return [];
        }

        var (r1, c1, r2, c2) = string.IsNullOrWhiteSpace(range) ? used.Value : ParseRange(range);
        r2 = Math.Min(r2, r1 + maxRows - 1);
        c2 = Math.Min(c2, c1 + maxColumns - 1);
        effectiveRange = $"{Address(r1, c1)}:{Address(r2, c2)}";

        var rows = new List<IReadOnlyList<string>>();
        for (var r = r1; r <= r2; r++)
        {
            var values = new List<string>();
            for (var c = c1; c <= c2; c++)
            {
                values.Add(sheet.Get(r, c));
            }

            rows.Add(values);
        }

        return rows;
    }

    public void Dispose()
    {
        // All data is materialized on load; nothing to release. Kept for API stability.
    }

    // ---------- loading ----------

    private static List<Sheet> LoadStrict(byte[] content)
    {
        using var book = new XLWorkbook(new MemoryStream(content, writable: false));
        var sheets = new List<Sheet>();
        foreach (var ws in book.Worksheets)
        {
            var sheet = new Sheet(ws.Name);
            var used = ws.RangeUsed(XLCellsUsedOptions.Contents);
            if (used is not null)
            {
                var lastRow = used.LastRow().RowNumber();
                var lastCol = used.LastColumn().ColumnNumber();
                for (var r = 1; r <= lastRow; r++)
                {
                    for (var c = 1; c <= lastCol; c++)
                    {
                        var cell = ws.Cell(r, c);
                        if (cell.IsMerged())
                        {
                            cell = cell.MergedRange().FirstCell();
                        }

                        var value = DisplayStrict(cell);
                        if (value.Length > 0)
                        {
                            sheet.Set(r - 1, c - 1, value, cell.DataType == XLDataType.Text);
                        }
                    }
                }
            }

            sheets.Add(sheet);
        }

        return sheets;
    }

    private static string DisplayStrict(IXLCell cell)
    {
        try
        {
            return cell.GetFormattedString().Trim();
        }
        catch (Exception)
        {
            return cell.CachedValue.ToString(CultureInfo.CurrentCulture).Trim();
        }
    }

    private static List<Sheet> LoadLenient(byte[] content)
    {
        using var stream = new MemoryStream(content, writable: false);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        var sheets = new List<Sheet>();
        do
        {
            var sheet = new Sheet(reader.Name);
            var r = 0;
            while (reader.Read())
            {
                for (var c = 0; c < reader.FieldCount; c++)
                {
                    var raw = reader.GetValue(c);
                    if (raw is null)
                    {
                        continue;
                    }

                    var value = DisplayLenient(raw, reader.GetNumberFormatString(c)).Trim();
                    if (value.Length > 0)
                    {
                        sheet.Set(r, c, value, raw is string);
                    }
                }

                r++;
            }

            foreach (var m in reader.MergeCells ?? [])
            {
                var top = sheet.Get(m.FromRow, m.FromColumn);
                for (var mr = m.FromRow; mr <= m.ToRow; mr++)
                {
                    for (var mc = m.FromColumn; mc <= m.ToColumn; mc++)
                    {
                        if (top.Length > 0 && (mr, mc) != (m.FromRow, m.FromColumn))
                        {
                            sheet.Set(mr, mc, top, sheet.IsText(m.FromRow, m.FromColumn));
                        }
                    }
                }
            }

            sheets.Add(sheet);
        }
        while (reader.NextResult());

        return sheets;
    }

    /// <summary>Approximates Excel's display for the common formats (dates, percentages, decimals); otherwise invariant-ish current culture.</summary>
    internal static string DisplayLenient(object raw, string? format)
    {
        var culture = CultureInfo.CurrentCulture;
        var f = (format ?? string.Empty).ToLowerInvariant();
        switch (raw)
        {
            case DateTime dt:
                var hasDate = f.Contains('d') || f.Contains('y') || (f.Contains('m') && !f.Contains("h:mm") && !f.Contains("mm:ss"));
                var hasTime = f.Contains('h') || f.Contains("ss");
                return hasDate && hasTime ? dt.ToString("g", culture)
                    : hasTime ? dt.ToString("t", culture)
                    : dt.TimeOfDay == TimeSpan.Zero || hasDate ? dt.ToString("d", culture) : dt.ToString("g", culture);
            case double d:
                if (f.Contains('%'))
                {
                    var pd = Decimals(f);
                    return Math.Round(d * 100, pd, MidpointRounding.AwayFromZero).ToString(pd > 0 ? "N" + pd : "0", culture) + " %";
                }

                var dec = Decimals(f);
                var grouped = f.Contains("#,##0") || f.Contains("#.##0");
                var text = dec > 0 ? Math.Round(d, dec, MidpointRounding.AwayFromZero).ToString((grouped ? "N" : "F") + dec, culture)
                    : grouped ? Math.Round(d, 0, MidpointRounding.AwayFromZero).ToString("N0", culture)
                    : d.ToString(culture);
                return f.Contains('€') ? text + " €" : text;
            case bool b:
                return b ? "WAHR" : "FALSCH";
            default:
                return Convert.ToString(raw, culture) ?? string.Empty;
        }
    }

    private static int Decimals(string format)
    {
        var dot = format.IndexOf("0.", StringComparison.Ordinal);
        if (dot < 0)
        {
            return 0;
        }

        var n = 0;
        for (var i = dot + 2; i < format.Length && format[i] == '0'; i++)
        {
            n++;
        }

        return n;
    }

    // ---------- shared helpers ----------

    private Sheet FindSheet(string name)
    {
        if (_sheets.Count == 0)
        {
            throw new ArgumentException("The workbook has no sheets.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return _sheets[0];
        }

        return _sheets.FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Sheet '{name}' not found. Sheets: {string.Join(", ", _sheets.Select(s => s.Name))}.");
    }

    private static ExcelSheetInfo Info(Sheet sheet)
    {
        var used = UsedBounds(sheet);
        if (used is null)
        {
            return new ExcelSheetInfo(sheet.Name, null, 0, 0, null, []);
        }

        var (r1, c1, r2, c2) = used.Value;
        var header = DetectHeaderRow(sheet);
        IReadOnlyList<string> headers = header is { } h ? Enumerable.Range(c1, c2 - c1 + 1).Select(c => sheet.Get(h, c)).ToList() : [];
        return new ExcelSheetInfo(sheet.Name, $"{Address(r1, c1)}:{Address(r2, c2)}", r2 - r1 + 1, c2 - c1 + 1, header + 1, headers);
    }

    private static List<ExcelField> RowValues(Sheet sheet, int row, int? headerRow)
    {
        var fields = new List<ExcelField>();
        var (_, c1, _, c2) = UsedBounds(sheet)!.Value;
        for (var c = c1; c <= c2; c++)
        {
            var value = sheet.Get(row, c);
            if (value.Length == 0)
            {
                continue;
            }

            var header = headerRow is { } h ? sheet.Get(h, c) : null;
            fields.Add(new ExcelField(ColumnLetters(c), string.IsNullOrEmpty(header) ? null : header, value));
        }

        return fields;
    }

    /// <summary>First row (0-based, within the top rows of the used range) with at least two cells that are all text.</summary>
    private static int? DetectHeaderRow(Sheet sheet)
    {
        var used = UsedBounds(sheet);
        if (used is null)
        {
            return null;
        }

        var (r1, c1, r2, c2) = used.Value;
        for (var r = r1; r < r1 + HeaderSearchDepth && r < r2; r++)
        {
            var filled = Enumerable.Range(c1, c2 - c1 + 1).Where(c => sheet.Get(r, c).Length > 0).ToList();
            if (filled.Count >= 2 && filled.All(c => sheet.IsText(r, c)) && !IsMergedTitle(sheet, r, filled))
            {
                return r;
            }
        }

        return null;
    }

    /// <summary>A merged title row repeats the same text in every cell; that is not a header.</summary>
    private static bool IsMergedTitle(Sheet sheet, int r, List<int> filled) =>
        filled.Select(c => sheet.Get(r, c)).Distinct(StringComparer.Ordinal).Count() == 1;

    private static (int R1, int C1, int R2, int C2)? UsedBounds(Sheet sheet)
    {
        int r1 = int.MaxValue, c1 = int.MaxValue, r2 = -1, c2 = -1;
        for (var r = 0; r < sheet.RowCount; r++)
        {
            var row = sheet.Rows[r];
            for (var c = 0; c < row.Count; c++)
            {
                if (row[c].Length == 0)
                {
                    continue;
                }

                r1 = Math.Min(r1, r);
                r2 = Math.Max(r2, r);
                c1 = Math.Min(c1, c);
                c2 = Math.Max(c2, c);
            }
        }

        return r2 < 0 ? null : (r1, c1, r2, c2);
    }

    private static (int R1, int C1, int R2, int C2) ParseRange(string range)
    {
        var parts = range.Trim().Split(':');
        var (r1, c1) = ParseCell(parts[0]);
        var (r2, c2) = parts.Length > 1 ? ParseCell(parts[1]) : (r1, c1);
        return (Math.Min(r1, r2), Math.Min(c1, c2), Math.Max(r1, r2), Math.Max(c1, c2));
    }

    private static (int Row, int Col) ParseCell(string a1)
    {
        var s = a1.Trim().Replace("$", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        var i = 0;
        var col = 0;
        while (i < s.Length && s[i] is >= 'A' and <= 'Z')
        {
            col = (col * 26) + (s[i] - 'A' + 1);
            i++;
        }

        if (col == 0 || i == s.Length || !int.TryParse(s[i..], NumberStyles.None, CultureInfo.InvariantCulture, out var row) || row < 1)
        {
            throw new ArgumentException($"'{a1}' is not a valid cell reference (use A1 notation, e.g. A1:F40).");
        }

        return (row - 1, col - 1);
    }

    private static string Address(int row, int col) => ColumnLetters(col) + (row + 1).ToString(CultureInfo.InvariantCulture);

    private static string ColumnLetters(int col)
    {
        var s = string.Empty;
        for (var n = col + 1; n > 0; n = (n - 1) / 26)
        {
            s = (char)('A' + ((n - 1) % 26)) + s;
        }

        return s;
    }

    /// <summary>Materialized sheet: display strings plus a flag whether the cell holds text (for header detection).</summary>
    private sealed class Sheet(string name)
    {
        private readonly HashSet<(int, int)> _numeric = [];

        public string Name { get; } = name;

        public List<List<string>> Rows { get; } = [];

        public int RowCount => Rows.Count;

        public string Get(int r, int c) => r < Rows.Count && c < Rows[r].Count ? Rows[r][c] : string.Empty;

        public bool IsText(int r, int c) => !_numeric.Contains((r, c));

        public void Set(int r, int c, string value, bool isText)
        {
            while (Rows.Count <= r)
            {
                Rows.Add([]);
            }

            var row = Rows[r];
            while (row.Count <= c)
            {
                row.Add(string.Empty);
            }

            row[c] = value;
            if (isText)
            {
                _numeric.Remove((r, c));
            }
            else
            {
                _numeric.Add((r, c));
            }
        }
    }
}
