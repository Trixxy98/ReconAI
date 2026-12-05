using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using ReconAI.Application.Imports;

namespace ReconAI.Infrastructure.Imports;

public sealed class CsvTableReader : ITableReader
{
    public bool CanRead(string fileName) => fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);

    public RawTable Read(Stream content)
    {
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            IgnoreBlankLines = false, // blank lines still count, so row numbers match the file
            DetectDelimiter = true,
            BadDataFound = args => throw new InvalidDataException($"Malformed CSV near data row {args.Context.Parser?.Row - 1}."),
        };
        try
        {
            using var reader = new StreamReader(content, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            using var parser = new CsvParser(reader, config);

            if (!parser.Read()) return new RawTable([], []);
            var headers = parser.Record!.Select(h => h.Trim()).ToList();

            var rows = new List<RawRow>();
            var rowNumber = 0;
            while (parser.Read())
                rows.Add(new RawRow(++rowNumber, parser.Record!.ToList()));
            return new RawTable(headers, rows);
        }
        catch (CsvHelperException ex)
        {
            throw new InvalidDataException("The file is not a valid CSV.", ex);
        }
    }
}

public sealed class XlsxTableReader : ITableReader
{
    public bool CanRead(string fileName) => fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase);

    public RawTable Read(Stream content)
    {
        XLWorkbook workbook;
        try
        {
            workbook = new XLWorkbook(content);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException("The file is not a valid .xlsx workbook.", ex);
        }

        using (workbook)
        {
            // Convention: transactions are on the first worksheet, headers on its first used row.
            var sheet = workbook.Worksheets.First();
            var used = sheet.RangeUsed();
            if (used is null) return new RawTable([], []);

            var firstRow = used.FirstRow().RowNumber();
            var lastRow = used.LastRow().RowNumber();
            var firstCol = used.FirstColumn().ColumnNumber();
            var lastCol = used.LastColumn().ColumnNumber();

            List<string> ReadRow(int r) =>
                Enumerable.Range(firstCol, lastCol - firstCol + 1).Select(c => ToText(sheet.Cell(r, c).Value)).ToList();

            var headers = ReadRow(firstRow).Select(h => h.Trim()).ToList();
            var rows = Enumerable.Range(firstRow + 1, lastRow - firstRow)
                .Select(r => new RawRow(r - firstRow, ReadRow(r)))
                .ToList();
            return new RawTable(headers, rows);
        }
    }

    /// <summary>Typed Excel values become invariant text so one parser handles CSV and XLSX alike.</summary>
    private static string ToText(XLCellValue v) => v.Type switch
    {
        XLDataType.Blank => "",
        XLDataType.DateTime => DateOnly.FromDateTime(v.GetDateTime()).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        // decimal(double) keeps 15 significant digits, which removes binary noise such as 0.30000000000000004.
        XLDataType.Number => ((decimal)v.GetNumber()).ToString(CultureInfo.InvariantCulture),
        XLDataType.Text => v.GetText(),
        XLDataType.Boolean => v.GetBoolean() ? "TRUE" : "FALSE",
        _ => v.ToString(CultureInfo.InvariantCulture),
    };
}
