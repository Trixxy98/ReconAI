using ReconAI.Application.Imports;

namespace ReconAI.Tests.Imports;

public class TransactionFileParserTests
{
    private static readonly string[] BankHeaders = ["Date", "Description", "Reference", "Debit", "Credit", "Balance"];
    private static readonly string[] CashbookHeaders = ["Date", "Voucher No", "Description", "Reference", "Receipt", "Payment"];

    private static RawTable Table(string[] headers, params string[][] rows) =>
        new(headers, rows.Select((r, i) => new RawRow(i + 1, r)).ToList());

    [Fact]
    public void Bank_layout_is_auto_mapped_and_signed_correctly()
    {
        var result = TransactionFileParser.Parse(Table(BankHeaders,
            ["15/10/2026", "TRF ABC ENTERPRISE 151026", "INV-1", "", "12450.00", "112450.00"],
            ["16/10/2026", "SERVICE CHG", "", "10.00", "", "112440.00"]), null);

        Assert.True(result.IsValid, string.Join("; ", result.Errors.Select(e => e.Message)));
        Assert.Equal(new ColumnMapping
        {
            Date = "Date", Description = "Description", Reference = "Reference",
            MoneyIn = "Credit", MoneyOut = "Debit", Balance = "Balance", DateFormat = "dd/MM/yyyy",
        }, result.Mapping);
        Assert.Equal([12450.00m, -10.00m], result.Transactions.Select(t => t.Amount));
        Assert.Equal(new DateOnly(2026, 10, 15), result.Transactions[0].Date);
        Assert.Null(result.Transactions[1].Reference);
    }

    [Fact]
    public void Cashbook_layout_maps_receipt_payment_and_voucher()
    {
        var result = TransactionFileParser.Parse(Table(CashbookHeaders,
            ["2026-10-16", "PV-00001", "PAYMENT - ABC ENT", "INV-1", "", "1,250.50"]), null);

        Assert.True(result.IsValid);
        var tx = Assert.Single(result.Transactions);
        Assert.Equal(-1250.50m, tx.Amount);
        Assert.Equal("PV-00001", tx.VoucherNo);
        Assert.Equal("yyyy-MM-dd", result.Mapping!.DateFormat);
    }

    [Fact]
    public void Signed_amount_column_is_supported()
    {
        var result = TransactionFileParser.Parse(Table(["Txn Date", "Narration", "Amount"],
            ["01/10/2026", "x", "-99.90"], ["13/10/2026", "y", "100"]), null);

        Assert.True(result.IsValid);
        Assert.Equal([-99.90m, 100m], result.Transactions.Select(t => t.Amount));
    }

    [Fact]
    public void Ambiguous_dates_are_rejected_not_guessed()
    {
        // Every day <= 12, so dd/MM and MM/dd both parse but disagree.
        var table = Table(["Date", "Description", "Amount"], ["05/07/2026", "x", "1.00"], ["03/02/2026", "y", "2.00"]);

        var result = TransactionFileParser.Parse(table, null);

        var error = Assert.Single(result.Errors);
        Assert.Contains("ambiguous", error.Message);
        Assert.Empty(result.Transactions);
    }

    [Fact]
    public void Explicit_date_format_resolves_ambiguity()
    {
        var table = Table(["Date", "Description", "Amount"], ["05/07/2026", "x", "1.00"]);

        var result = TransactionFileParser.Parse(table, new ColumnMapping { DateFormat = "MM/dd/yyyy" });

        Assert.Equal(new DateOnly(2026, 5, 7), Assert.Single(result.Transactions).Date);
    }

    [Theory]
    [InlineData("1234.56", true, 1234.56)]
    [InlineData("1,234.56", true, 1234.56)]
    [InlineData("-1,234,567.8", true, -1234567.8)]
    [InlineData("100", true, 100)]
    [InlineData("1.234", false, 0)]     // 3 decimals: not MYR precision
    [InlineData("12,34.00", false, 0)]  // misplaced thousands separator
    [InlineData("RM1,000.00", true, 1000)]
    [InlineData("MYR 250", true, 250)]
    [InlineData("100.00 DR", true, -100)]
    [InlineData("100.00CR", true, 100)]
    [InlineData("(1,234.56)", true, -1234.56)]
    [InlineData("(RM50.00)", true, -50)]
    [InlineData("-RM50", true, -50)]
    [InlineData("50.00-", true, -50)]
    [InlineData("-100 CR", false, 0)]   // contradictory signs
    [InlineData("(-100)", false, 0)]
    [InlineData("--100", false, 0)]
    [InlineData("USD100", false, 0)]
    [InlineData("1e3", false, 0)]
    [InlineData("", false, 0)]
    public void Amount_parsing_is_strict(string text, bool ok, double expected)
    {
        Assert.Equal(ok, AmountParser.TryParse(text, out var value));
        if (ok) Assert.Equal((decimal)expected, value);
    }

    [Fact]
    public void All_row_errors_are_reported_and_nothing_is_accepted()
    {
        var result = TransactionFileParser.Parse(Table(CashbookHeaders,
            ["2026-10-01", "OR-1", "ok row", "", "10.00", ""],
            ["2026-13-01", "OR-2", "bad date", "", "10.00", ""],
            ["2026-10-02", "OR-3", "both sides", "", "10.00", "5.00"],
            ["2026-10-03", "OR-4", "neither side", "", "", ""],
            ["2026-10-04", "OR-5", "", "", "10.00", ""],
            ["2026-10-05", "OR-6", "three decimals", "", "10.005", ""]), null);

        Assert.False(result.IsValid);
        Assert.Empty(result.Transactions);
        Assert.Equal([2, 3, 4, 5, 6], result.Errors.Select(e => e.Row!.Value));
    }

    [Fact]
    public void Broken_running_balance_is_detected()
    {
        // Row 2 says the balance went from 1,100 to 1,050 after a 100 debit (should be 1,000): a row is missing.
        var result = TransactionFileParser.Parse(Table(BankHeaders,
            ["01/10/2026", "a", "", "", "100.00", "1100.00"],
            ["02/10/2026", "b", "", "100.00", "", "1050.00"],
            ["13/10/2026", "c", "", "50.00", "", "1000.00"]), null);

        var error = Assert.Single(result.Errors);
        Assert.Equal(2, error.Row);
        Assert.Contains("Running balance", error.Message);
    }

    [Fact]
    public void Blank_rows_are_skipped_but_row_numbers_are_kept()
    {
        var table = new RawTable(["Date", "Description", "Amount"],
        [
            new RawRow(1, ["13/10/2026", "a", "1.00"]),
            new RawRow(2, ["", "", ""]),
            new RawRow(3, ["14/10/2026", "b", "2.00"]),
        ]);

        var result = TransactionFileParser.Parse(table, null);

        Assert.Equal([1, 3], result.Transactions.Select(t => t.RowNumber));
    }

    [Fact]
    public void Missing_or_unknown_columns_are_reported()
    {
        var missing = TransactionFileParser.Parse(Table(["When", "What", "Amount"], ["13/10/2026", "a", "1"]), null);
        Assert.Contains(missing.Errors, e => e.Message.Contains("No date column"));

        var unknown = TransactionFileParser.Parse(Table(BankHeaders, ["13/10/2026", "a", "", "", "1", "1"]),
            new ColumnMapping { Reference = "Cheque" });
        Assert.Contains(unknown.Errors, e => e.Column == "Cheque");
    }

    [Fact]
    public void Dr_cr_markers_must_agree_with_the_split_column()
    {
        string[] headers = ["Date", "Description", "Debit", "Credit"];

        var ok = TransactionFileParser.Parse(Table(headers,
            ["13/10/2026", "a", "100.00 DR", ""], ["14/10/2026", "b", "", "RM 50.00 CR"]), null);
        Assert.True(ok.IsValid, string.Join("; ", ok.Errors.Select(e => e.Message)));
        Assert.Equal([-100m, 50m], ok.Transactions.Select(t => t.Amount));

        var bad = TransactionFileParser.Parse(Table(headers,
            ["13/10/2026", "a", "100.00 CR", ""], ["14/10/2026", "b", "", "50.00 DR"]), null);
        Assert.Equal(["Debit", "Credit"], bad.Errors.Select(e => e.Column));
    }

    [Fact]
    public void Duplicate_headers_are_rejected()
    {
        var result = TransactionFileParser.Parse(Table(["Date", "Description", "Amount", "amount"], ["13/10/2026", "a", "1", "2"]), null);
        Assert.Contains(result.Errors, e => e.Message.Contains("more than once"));
    }
}
