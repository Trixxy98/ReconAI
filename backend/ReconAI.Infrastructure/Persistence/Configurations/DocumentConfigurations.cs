using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ReconAI.Domain.Entities;

namespace ReconAI.Infrastructure.Persistence.Configurations;

public class DocumentConfiguration : IEntityTypeConfiguration<Document>
{
    public void Configure(EntityTypeBuilder<Document> b)
    {
        b.Property(x => x.FileName).HasMaxLength(260);
        b.Property(x => x.StoragePath).HasMaxLength(500);
        b.Property(x => x.ContentType).HasMaxLength(100);
        b.Property(x => x.FileHash).HasMaxLength(64);
        b.Property(x => x.ProcessingError).HasMaxLength(2000);
        b.Property(x => x.EmbeddingModel).HasMaxLength(100);
        b.HasIndex(x => x.Status); // the processing worker looks for Uploaded documents across organisations
        // The same file is stored once per organisation (idempotent upload).
        b.HasIndex(x => new { x.OrganizationId, x.FileHash }).IsUnique();
        b.HasIndex(x => new { x.OrganizationId, x.DocumentType });
        b.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UploadedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class DocumentChunkConfiguration : IEntityTypeConfiguration<DocumentChunk>
{
    public void Configure(EntityTypeBuilder<DocumentChunk> b)
    {
        b.Property(x => x.SectionTitle).HasMaxLength(500);
        b.Property(x => x.Metadata).HasColumnType("jsonb");
        b.HasIndex(x => new { x.DocumentId, x.ChunkIndex }).IsUnique();
        b.HasIndex(x => x.OrganizationId);
        b.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class InvestigationConfiguration : IEntityTypeConfiguration<Investigation>
{
    public void Configure(EntityTypeBuilder<Investigation> b)
    {
        b.Property(x => x.ResolutionNote).HasMaxLength(4000);
        b.HasIndex(x => new { x.RunId, x.Status });
        // One investigation per bank transaction per run; opening again returns the existing one.
        b.HasIndex(x => new { x.RunId, x.BankTransactionId }).IsUnique();
        b.HasOne<ReconciliationRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<BankTransaction>().WithMany().HasForeignKey(x => x.BankTransactionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ResolvedByUserId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class InvestigationEvidenceConfiguration : IEntityTypeConfiguration<InvestigationEvidence>
{
    public void Configure(EntityTypeBuilder<InvestigationEvidence> b)
    {
        b.Property(x => x.RelevanceScore).HasPrecision(5, 4);
        b.HasIndex(x => new { x.InvestigationId, x.DocumentChunkId }).IsUnique();
        b.HasOne<Investigation>().WithMany().HasForeignKey(x => x.InvestigationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<DocumentChunk>().WithMany().HasForeignKey(x => x.DocumentChunkId).OnDelete(DeleteBehavior.Restrict);
    }
}

public class AiRecommendationConfiguration : IEntityTypeConfiguration<AiRecommendation>
{
    public void Configure(EntityTypeBuilder<AiRecommendation> b)
    {
        b.Property(x => x.Confidence).HasPrecision(5, 4);
        b.Property(x => x.ModelVersion).HasMaxLength(100);
        b.Property(x => x.RawResponse).HasColumnType("jsonb");
        b.HasIndex(x => x.InvestigationId);
        b.HasOne<Investigation>().WithMany().HasForeignKey(x => x.InvestigationId).OnDelete(DeleteBehavior.Restrict);
    }
}
