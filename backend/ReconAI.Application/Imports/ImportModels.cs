using ReconAI.Domain.Enums;

namespace ReconAI.Application.Imports;

/// <summary>A spreadsheet reduced to text cells. Readers (CSV, XLSX) live in Infrastructure.</summary>
public sealed record RawTable(IReadOnlyList<string> Headers, IReadOnlyList<RawRow> Rows);

/// <summary>
/// RowNumber is the 1-based data-row number with the header excluded (first transaction = 1).
/// The same convention is used by datasets/ground-truth and stored as SourceRowNumber.
/// </summary>
public sealed record RawRow(int RowNumber, IReadOnlyList<string> Cells)
{
    public bool IsBlank => Cells.All(string.IsNullOrWhiteSpace);
}

public interface ITableReader
{
    bool CanRead(string fileName);

    /// <exception cref="InvalidDataException">The file is not a readable table.</exception>
    RawTable Read(Stream content);
}

/// <summary>
/// Which header holds which field. Money is either one signed <see cref="Amount"/> column
/// (+ in, − out) or a <see cref="MoneyIn"/>/<see cref="MoneyOut"/> pair (bank Credit/Debit,
/// cashbook Receipt/Payment). Unset fields are auto-detected from the headers.
/// </summary>
public sealed record ColumnMapping
{
    public string? Date { get; init; }
    public string? Description { get; init; }
    public string? Reference { get; init; }
    public string? Amount { get; init; }
    public string? MoneyIn { get; init; }
    public string? MoneyOut { get; init; }
    public string? Balance { get; init; }
    public string? VoucherNo { get; init; }

    /// <summary>.NET date format, e.g. "dd/MM/yyyy". Required only when the dates are ambiguous.</summary>
    public string? DateFormat { get; init; }
}

public sealed record ImportError(int? Row, string? Column, string Message);

public sealed record ParsedTransaction(
    int RowNumber, DateOnly Date, decimal Amount, string Description, string? Reference, string? VoucherNo);

public sealed record ParseResult(
    IReadOnlyList<ParsedTransaction> Transactions,
    IReadOnlyList<ImportError> Errors,
    ColumnMapping? Mapping)
{
    public bool IsValid => Errors.Count == 0;
}

public sealed record ImportCommand(
    Guid BankAccountId, TransactionSource Source, string FileName, Stream Content, ColumnMapping? Mapping);

public enum ImportOutcomeKind { Imported, Rejected, BankAccountNotFound, AlreadyImported, UnsupportedFile }

public sealed record ImportSummary(
    Guid BatchId,
    Guid BankAccountId,
    TransactionSource Source,
    string FileName,
    int RowCount,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    decimal TotalMoneyIn,
    decimal TotalMoneyOut,
    ColumnMapping Mapping);

public sealed record ImportOutcome(
    ImportOutcomeKind Kind,
    ImportSummary? Summary = null,
    IReadOnlyList<ImportError>? Errors = null,
    int TotalErrorCount = 0,
    Guid? ExistingBatchId = null,
    string? Message = null);
