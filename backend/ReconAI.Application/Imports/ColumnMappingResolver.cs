namespace ReconAI.Application.Imports;

/// <summary>Fills unset mapping fields from well-known header names and validates the result.</summary>
public static class ColumnMappingResolver
{
    // Order matters: the first alias found in the headers wins.
    private static readonly string[] DateAliases = ["date", "transaction date", "txn date", "posting date", "value date"];
    private static readonly string[] DescriptionAliases = ["description", "particulars", "narration", "details", "transaction description"];
    private static readonly string[] ReferenceAliases = ["reference", "ref", "ref no", "reference no", "cheque no", "chq no"];
    private static readonly string[] AmountAliases = ["amount", "transaction amount"];
    private static readonly string[] MoneyInAliases = ["credit", "deposit", "deposits", "receipt", "receipts", "money in", "cr"];
    private static readonly string[] MoneyOutAliases = ["debit", "withdrawal", "withdrawals", "payment", "payments", "money out", "dr"];
    private static readonly string[] BalanceAliases = ["balance", "running balance"];
    private static readonly string[] VoucherAliases = ["voucher no", "voucher", "voucher number", "document no"];

    public static (ColumnMapping? Mapping, IReadOnlyList<ImportError> Errors) Resolve(
        IReadOnlyList<string> headers, ColumnMapping? requested)
    {
        var errors = new List<ImportError>();
        var r = requested ?? new ColumnMapping();

        string? Pick(string? explicitName, string[] aliases, string field)
        {
            if (!string.IsNullOrWhiteSpace(explicitName))
            {
                var found = headers.FirstOrDefault(h => Same(h, explicitName));
                if (found is null) errors.Add(new ImportError(null, explicitName, $"Mapped {field} column '{explicitName}' is not in the file."));
                return found;
            }
            return aliases.Select(a => headers.FirstOrDefault(h => Same(h, a))).FirstOrDefault(h => h is not null);
        }

        var explicitSigned = !string.IsNullOrWhiteSpace(r.Amount);
        var explicitSplit = !string.IsNullOrWhiteSpace(r.MoneyIn) || !string.IsNullOrWhiteSpace(r.MoneyOut);

        var mapping = new ColumnMapping
        {
            Date = Pick(r.Date, DateAliases, "date"),
            Description = Pick(r.Description, DescriptionAliases, "description"),
            Reference = Pick(r.Reference, ReferenceAliases, "reference"),
            // An explicit choice of one money style switches off auto-detection of the other.
            Amount = explicitSplit ? null : Pick(r.Amount, AmountAliases, "amount"),
            MoneyIn = explicitSigned ? null : Pick(r.MoneyIn, MoneyInAliases, "money-in"),
            MoneyOut = explicitSigned ? null : Pick(r.MoneyOut, MoneyOutAliases, "money-out"),
            Balance = Pick(r.Balance, BalanceAliases, "balance"),
            VoucherNo = Pick(r.VoucherNo, VoucherAliases, "voucher"),
            DateFormat = string.IsNullOrWhiteSpace(r.DateFormat) ? null : r.DateFormat.Trim(),
        };

        if (mapping.Date is null) errors.Add(new ImportError(null, null, "No date column found. Map it explicitly."));
        if (mapping.Description is null) errors.Add(new ImportError(null, null, "No description column found. Map it explicitly."));

        var hasSplit = mapping.MoneyIn is not null && mapping.MoneyOut is not null;
        if (mapping.Amount is not null && hasSplit)
            errors.Add(new ImportError(null, null, "Both a signed amount column and money-in/money-out columns were found. Map one style explicitly."));
        else if (mapping.Amount is null && !hasSplit)
            errors.Add(new ImportError(null, null, "Need either one signed amount column, or both money-in and money-out columns."));

        var used = new[] { mapping.Date, mapping.Description, mapping.Reference, mapping.Amount, mapping.MoneyIn, mapping.MoneyOut, mapping.Balance, mapping.VoucherNo }
            .Where(c => c is not null).ToList();
        foreach (var dup in used.GroupBy(c => c!, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add(new ImportError(null, dup.Key, $"Column '{dup.Key}' is mapped to more than one field."));

        return errors.Count == 0 ? (mapping, errors) : (null, errors);
    }

    private static bool Same(string header, string name) =>
        string.Equals(header.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);
}
