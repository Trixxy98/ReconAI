using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Entities;

namespace ReconAI.Infrastructure.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser)
    : DbContext(options), IAppDbContext
{
    public const int EmbeddingDimensions = 1024; // bge-m3 (AI service); must match AI_EMBEDDING_DIMENSIONS

    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<User> Users => Set<User>();
    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<BankTransaction> BankTransactions => Set<BankTransaction>();
    public DbSet<CashbookTransaction> CashbookTransactions => Set<CashbookTransaction>();
    public DbSet<ReconciliationRun> ReconciliationRuns => Set<ReconciliationRun>();
    public DbSet<ReconciliationMatch> ReconciliationMatches => Set<ReconciliationMatch>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentChunk> DocumentChunks => Set<DocumentChunk>();
    public DbSet<Investigation> Investigations => Set<Investigation>();
    public DbSet<InvestigationEvidence> InvestigationEvidence => Set<InvestigationEvidence>();
    public DbSet<AiRecommendation> AiRecommendations => Set<AiRecommendation>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    /// <summary>
    /// Tenant used by global query filters. Unauthenticated contexts get Guid.Empty, so filtered
    /// queries return nothing (fail closed). EF re-evaluates this per query.
    /// </summary>
    private Guid CurrentOrganizationId => currentUser.OrganizationId ?? Guid.Empty;

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<decimal>().HavePrecision(18, 2);
        b.Properties<Enum>().HaveConversion<string>().HaveMaxLength(40);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("vector");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        ConfigureEmbeddings(modelBuilder);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes()
                     .Where(t => typeof(ITenantOwned).IsAssignableFrom(t.ClrType) && t.BaseType is null))
        {
            typeof(AppDbContext)
                .GetMethod(nameof(ApplyTenantFilter), BindingFlags.NonPublic | BindingFlags.Instance)!
                .MakeGenericMethod(entityType.ClrType)
                .Invoke(this, [modelBuilder]);
        }

        modelBuilder.Entity<Organization>().HasQueryFilter(o => o.Id == CurrentOrganizationId);
        modelBuilder.Entity<AuditLog>().HasQueryFilter(a => a.OrganizationId == CurrentOrganizationId);
    }

    /// <summary>pgvector only exists on PostgreSQL; non-relational test providers ignore the column.</summary>
    private void ConfigureEmbeddings(ModelBuilder modelBuilder)
    {
        var chunk = modelBuilder.Entity<DocumentChunk>();
        if (!Database.IsNpgsql())
        {
            chunk.Ignore(x => x.Embedding);
            return;
        }
        chunk.Property(x => x.Embedding).HasColumnType($"vector({EmbeddingDimensions})");
        chunk.HasIndex(x => x.Embedding).HasMethod("hnsw").HasOperators("vector_cosine_ops");

        // Keyword search. Read by the AI service only; the application never sets it (shadow property).
        // reconai_search_text() is created by migration KeywordSearch; the AI service tokenises queries with
        // the same function, so the index and the queries always agree.
        chunk.Property<NpgsqlTypes.NpgsqlTsVector>(SearchVectorColumn)
            .HasComputedColumnSql(
                "to_tsvector('simple'::regconfig, reconai_search_text(coalesce(section_title, '') || ' ' || chunk_text))",
                stored: true);
        chunk.HasIndex(SearchVectorColumn).HasMethod("gin");
    }

    public const string SearchVectorColumn = "SearchVector";

    private void ApplyTenantFilter<T>(ModelBuilder modelBuilder) where T : class, ITenantOwned
    {
        Expression<Func<T, bool>> filter = e => e.OrganizationId == CurrentOrganizationId;
        modelBuilder.Entity<T>().HasQueryFilter(filter);
    }

    public override Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        EnforceTenantOnWrite();
        return base.SaveChangesAsync(ct);
    }

    public override int SaveChanges()
    {
        EnforceTenantOnWrite();
        return base.SaveChanges();
    }

    /// <summary>Stamps new tenant rows with the caller's org and rejects writes to another tenant.</summary>
    private void EnforceTenantOnWrite()
    {
        var orgId = currentUser.OrganizationId;
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;

            if (entry.State == EntityState.Added && entry.Entity.OrganizationId == Guid.Empty)
            {
                entry.Entity.OrganizationId = orgId
                    ?? throw new InvalidOperationException("Cannot create tenant data without an organization context.");
            }
            else if (orgId is not null && entry.Entity.OrganizationId != orgId)
            {
                throw new UnauthorizedAccessException("Cross-tenant write blocked.");
            }
        }
    }
}
