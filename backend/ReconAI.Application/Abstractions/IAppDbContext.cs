using Microsoft.EntityFrameworkCore;
using ReconAI.Domain.Entities;

namespace ReconAI.Application.Abstractions;

public interface IAppDbContext
{
    DbSet<Organization> Organizations { get; }
    DbSet<User> Users { get; }
    DbSet<BankAccount> BankAccounts { get; }
    DbSet<ImportBatch> ImportBatches { get; }
    DbSet<BankTransaction> BankTransactions { get; }
    DbSet<CashbookTransaction> CashbookTransactions { get; }
    DbSet<ReconciliationRun> ReconciliationRuns { get; }
    DbSet<ReconciliationMatch> ReconciliationMatches { get; }
    DbSet<Document> Documents { get; }
    DbSet<DocumentChunk> DocumentChunks { get; }
    DbSet<Investigation> Investigations { get; }
    DbSet<InvestigationEvidence> InvestigationEvidence { get; }
    DbSet<AiRecommendation> AiRecommendations { get; }
    DbSet<AuditLog> AuditLogs { get; }

    Task<int> SaveChangesAsync(CancellationToken ct = default);
}
