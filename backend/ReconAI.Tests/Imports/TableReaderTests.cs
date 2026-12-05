using System.Text;
using ClosedXML.Excel;
using ReconAI.Infrastructure.Imports;

namespace ReconAI.Tests.Imports;

public class TableReaderTests
{
    [Fact]
    public void Csv_handles_quotes_commas_bom_and_counts_blank_lines()
    {
        var csv = "﻿Date,Description,Amount\r\n13/10/2026,\"Payment to Mawar Travel, Tours\",-10.00\r\n,,\r\n14/10/2026,b,5\r\n";
        var table = new CsvTableReader().Read(new MemoryStream(Encoding.UTF8.GetBytes(csv)));

        Assert.Equal(["Date", "Description", "Amount"], table.Headers);
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal("Payment to Mawar Travel, Tours", table.Rows[0].Cells[1]);
        Assert.True(table.Rows[1].IsBlank);
        Assert.Equal(3, table.Rows[2].RowNumber);
    }

    [Fact]
    public void Xlsx_typed_cells_become_invariant_text()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Statement");
        ws.Cell(1, 1).Value = "Date";
        ws.Cell(1, 2).Value = "Description";
        ws.Cell(1, 3).Value = "Amount";
        ws.Cell(2, 1).Value = new DateTime(2026, 10, 15);
        ws.Cell(2, 2).Value = "TRF ABC ENTERPRISE";
        ws.Cell(2, 3).Value = 0.1 + 0.2; // binary noise must not leak into the amount
        var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var table = new XlsxTableReader().Read(ms);

        Assert.Equal(["Date", "Description", "Amount"], table.Headers);
        Assert.Equal(["2026-10-15", "TRF ABC ENTERPRISE", "0.3"], table.Rows.Single().Cells);
        Assert.Equal(1, table.Rows.Single().RowNumber);
    }

    [Fact]
    public void Corrupt_xlsx_is_reported_as_invalid_data()
    {
        var reader = new XlsxTableReader();
        Assert.Throws<InvalidDataException>(() => reader.Read(new MemoryStream("not a zip"u8.ToArray())));
    }
}
