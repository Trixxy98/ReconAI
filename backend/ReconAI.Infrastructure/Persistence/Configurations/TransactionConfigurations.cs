using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ReconAI.Domain.Entities;

namespace ReconAI.Infrastructure.Persistence.Configurations;

public class ImportBatchConfiguration : IEntityTypeConfiguration<ImportBatch>
{
    public void Configure(EntityTypeBuilder<ImportBatch> b)
    {
        b.Property(x => x.FileName).HasMaxLength(260);
        b.Property(x => x.FileHash).HasMaxLength(64);
        b.Property(x => x.ErrorMessage).HasMaxLength(2000);
        b.Property(x => x.ColumnMapping).HasColumnType("jsonb");
        // Same file cannot be imported twice into the same account/source (idempotent imports).
        b.HasIndex(x => new { x.BankAccountId, x.Source, x.FileHash }).IsUnique();
        b.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ImportedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal static class TransactionRecordMapping
{
    public static void Configure<T>(EntityTypeBuilder<T> b) where T : TransactionRecord
    {
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.Reference).HasMaxLength(100);
        b.Property(x => x.NormalizedDescription).HasMaxLength(500);
        b.Property(x => x.NormalizedReference).HasMaxLength(100);
        b.HasIndex(x => new { x.BankAccountId, x.TransactionDate });
        b.HasIndex(x => new { x.BankAccountId, x.Amount });
        b.HasIndex(x => new { x.BankAccountId, x.NormalizedReference });
        b.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ImportBatch>().WithMany().HasForeignKey(x => x.ImportBatchId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class BankTransactionConfiguration : IEntityTypeConfiguration<BankTransaction>
{
    public void Configure(EntityTypeBuilder<BankTransaction> b) => TransactionRecordMapping.Configure(b);
}

public class CashbookTransactionConfiguration : IEntityTypeConfiguration<CashbookTransaction>
{
    public void Configure(EntityTypeBuilder<CashbookTransaction> b)
    {
        TransactionRecordMapping.Configure(b);
        b.Property(x => x.VoucherNo).HasMaxLength(50);
    }
}

public class ReconciliationRunConfiguration : IEntityTypeConfiguration<ReconciliationRun>
{
    public void Configure(EntityTypeBuilder<ReconciliationRun> b)
    {
        b.HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.EngineOptions).HasColumnType("jsonb");
        b.HasIndex(x => new { x.BankAccountId, x.PeriodStart });
        b.ToTable(t => t.HasCheckConstraint("ck_reconciliation_runs_period", "period_end >= period_start"));
    }
}

public class ReconciliationMatchConfiguration : IEntityTypeConfiguration<ReconciliationMatch>
{
    public void Configure(EntityTypeBuilder<ReconciliationMatch> b)
    {
        b.Property(x => x.MatchScore).HasPrecision(5, 4);
        b.Property(x => x.ReviewNote).HasMaxLength(2000);
        b.Property(x => x.Evidence).HasColumnType("jsonb");
        b.HasIndex(x => new { x.RunId, x.Status });
        // A transaction may appear in at most one confirmed one-to-one match (proposal §8).
        b.HasIndex(x => x.BankTransactionId).IsUnique().HasFilter("status = 'Matched'")
            .HasDatabaseName("ux_matches_bank_tx_confirmed");
        b.HasIndex(x => x.CashbookTransactionId).IsUnique().HasFilter("status = 'Matched'")
            .HasDatabaseName("ux_matches_cashbook_tx_confirmed");
        b.HasOne<ReconciliationRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<BankTransaction>().WithMany().HasForeignKey(x => x.BankTransactionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CashbookTransaction>().WithMany().HasForeignKey(x => x.CashbookTransactionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.ToTable(t => t.HasCheckConstraint("ck_matches_score", "match_score >= 0 AND match_score <= 1"));
    }
}
