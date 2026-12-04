using ReconAI.Domain.Enums;

namespace ReconAI.Domain.Entities;

/// <summary>One uploaded statement/cashbook file. FileHash makes imports idempotent.</summary>
public class ImportBatch : Entity, ITenantOwned
{
    public Guid OrganizationId { get; set; }
    public Guid BankAccountId { get; set; }
    public TransactionSource Source { get; set; }
    public required string FileName { get; set; }
    public required string FileHash { get; set; }
    public int RowCount { get; set; }
    public ImportStatus Status { get; set; } = ImportStatus.Pending;
    public string? ErrorMessage { get; set; }
    public Guid ImportedByUserId { get; set; }
}

public abstract class TransactionRecord : Entity, ITenantOwned
{
    public Guid OrganizationId { get; set; }
    public Guid BankAccountId { get; set; }
    public Guid? ImportBatchId { get; set; }
    public int? SourceRowNumber { get; set; }
    public DateOnly TransactionDate { get; set; }
    /// <summary>Signed amount: positive = money in, negative = money out. Always decimal, never float.</summary>
    public decimal Amount { get; set; }
    public required string Description { get; set; }
    public string? Reference { get; set; }
    public string? NormalizedDescription { get; set; }
    public string? NormalizedReference { get; set; }
}

public class BankTransaction : TransactionRecord;

public class CashbookTransaction : TransactionRecord;
