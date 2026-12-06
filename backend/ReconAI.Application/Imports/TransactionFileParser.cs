namespace ReconAI.Application.Imports;

/// <summary>
/// Turns a raw table into signed transactions. Pure function: no database, no I/O.
/// Collects every error instead of stopping at the first, so the user can fix the file in one pass.
/// </summary>
public static class TransactionFileParser
{
    public const int MaxRows = 50_000;
    public const int MaxDescriptionLength = 500;
    public const int MaxReferenceLength = 100;
    public const int MaxVoucherLength = 50;

    public static ParseResult Parse(RawTable table, ColumnMapping? requested)
    {
        var duplicates = table.Headers.Where(h => !string.IsNullOrWhiteSpace(h))
            .GroupBy(h => h.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0)
            return new ParseResult([], duplicates.Select(d => new ImportError(null, d, $"Header '{d}' appears more than once.")).ToList(), null);

        var (mapping, mappingErrors) = ColumnMappingResolver.Resolve(table.Headers, requested);
        if (mapping is null) return new ParseResult([], mappingErrors, null);

        var rows = table.Rows.Where(r => !r.IsBlank).ToList();
        if (rows.Count == 0) return new ParseResult([], [new ImportError(null, null, "The file has no transactions.")], mapping);
        if (rows.Count > MaxRows) return new ParseResult([], [new ImportError(null, null, $"The file has {rows.Count} rows; the limit is {MaxRows}.")], mapping);

        var col = table.Headers
            .Select((h, i) => (h: h.Trim(), i))
            .Where(x => x.h.Length > 0)
            .ToDictionary(x => x.h, x => x.i, StringComparer.OrdinalIgnoreCase);
        string Cell(RawRow r, string? header) =>
            header is not null && col[header.Trim()] < r.Cells.Count ? r.Cells[col[header.Trim()]].Trim() : "";

        // Resolve the date format once for the whole column.
        var format = mapping.DateFormat;
        if (format is null)
        {
            var detection = DateFormatDetector.Detect(rows.Select(r => Cell(r, mapping.Date)));
            if (detection.Error is not null) return new ParseResult([], [new ImportError(null, mapping.Date, detection.Error)], mapping);
            format = detection.Format!;
            mapping = mapping with { DateFormat = format };
        }

        var errors = new List<ImportError>();
        var parsed = new List<ParsedTransaction>(rows.Count);
        decimal? previousBalance = null;

        foreach (var row in rows)
        {
            var before = errors.Count;
            void Fail(string? column, string message) => errors.Add(new ImportError(row.RowNumber, column, message));

            var dateText = Cell(row, mapping.Date);
            var date = DateFormatDetector.Parse(dateText, format);
            if (date is null) Fail(mapping.Date, dateText.Length == 0 ? "Date is missing." : $"'{dateText}' is not a date in format {format}.");

            var amount = ReadAmount(row, mapping, Cell, Fail);

            var description = Cell(row, mapping.Description);
            if (description.Length == 0) Fail(mapping.Description, "Description is missing.");
            else if (description.Length > MaxDescriptionLength) Fail(mapping.Description, $"Description is longer than {MaxDescriptionLength} characters.");

            var reference = Cell(row, mapping.Reference);
            if (reference.Length > MaxReferenceLength) Fail(mapping.Reference, $"Reference is longer than {MaxReferenceLength} characters.");

            var voucher = Cell(row, mapping.VoucherNo);
            if (voucher.Length > MaxVoucherLength) Fail(mapping.VoucherNo, $"Voucher number is longer than {MaxVoucherLength} characters.");

            // Running balance: balance[n] must equal balance[n-1] + amount[n]. Catches missing or altered rows.
            if (mapping.Balance is not null)
            {
                var balanceText = Cell(row, mapping.Balance);
                if (!AmountParser.TryParse(balanceText, out var balance))
                    Fail(mapping.Balance, $"'{balanceText}' is not a valid balance.");
                else
                {
                    if (previousBalance is not null && amount is not null && previousBalance + amount != balance)
                        Fail(mapping.Balance,
                            $"Running balance breaks here: {previousBalance:0.00} + {amount:0.00} ≠ {balance:0.00}. A row may be missing or altered.");
                    previousBalance = balance;
                }
            }

            if (errors.Count == before)
                parsed.Add(new ParsedTransaction(row.RowNumber, date!.Value, amount!.Value, description,
                    reference.Length == 0 ? null : reference, voucher.Length == 0 ? null : voucher));
        }

        return errors.Count == 0 ? new ParseResult(parsed, [], mapping) : new ParseResult([], errors, mapping);
    }

    private static decimal? ReadAmount(RawRow row, ColumnMapping m, Func<RawRow, string?, string> cell, Action<string?, string> fail)
    {
        if (m.Amount is not null)
        {
            var text = cell(row, m.Amount);
            if (!AmountParser.TryParse(text, out var signed)) { fail(m.Amount, $"'{text}' is not a valid amount (max 2 decimal places)."); return null; }
            if (signed == 0) { fail(m.Amount, "Amount is zero."); return null; }
            return signed;
        }

        var inText = cell(row, m.MoneyIn);
        var outText = cell(row, m.MoneyOut);
        decimal moneyIn = 0, moneyOut = 0;
        var ok = true;

        // A split column already says the direction. A DR/CR marker may repeat it, but must not contradict it.
        if (inText.Length > 0)
        {
            if (!AmountParser.TryParse(inText, out moneyIn, out var marker)) { fail(m.MoneyIn, $"'{inText}' is not a valid amount (max 2 decimal places)."); ok = false; }
            else if (marker == AmountMarker.Debit) { fail(m.MoneyIn, $"'{inText}' is marked DR but sits in the money-in column."); ok = false; }
        }
        if (outText.Length > 0)
        {
            if (!AmountParser.TryParse(outText, out moneyOut, out var marker)) { fail(m.MoneyOut, $"'{outText}' is not a valid amount (max 2 decimal places)."); ok = false; }
            else if (marker == AmountMarker.Credit) { fail(m.MoneyOut, $"'{outText}' is marked CR but sits in the money-out column."); ok = false; }
            else if (marker == AmountMarker.Debit) moneyOut = -moneyOut; // "100.00 DR" in a Debit column = 100 out
        }
        if (!ok) return null;

        if (moneyIn < 0 || moneyOut < 0) { fail(null, "Money-in and money-out values must not be negative."); return null; }
        if ((moneyIn != 0) == (moneyOut != 0))
        {
            fail(null, moneyIn == 0 ? "Row has neither a money-in nor a money-out amount." : "Row has both a money-in and a money-out amount.");
            return null;
        }
        return moneyIn != 0 ? moneyIn : -moneyOut;
    }
}
