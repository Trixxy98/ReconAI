using Pgvector;
using ReconAI.Domain.Enums;

namespace ReconAI.Domain.Entities;

public class Document : Entity, ITenantOwned
{
    public Guid OrganizationId { get; set; }
    public required string FileName { get; set; }
    /// <summary>Object key in private object storage (SeaweedFS, S3 API): org/{organizationId}/{documentId}.</summary>
    public required string StoragePath { get; set; }
    public required string ContentType { get; set; }
    public required string FileHash { get; set; }
    public long SizeBytes { get; set; }
    /// <summary>Why processing failed (extraction, chunking or embedding), when Status is Failed.</summary>
    public string? ProcessingError { get; set; }
    public DocumentType DocumentType { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Uploaded;
    public int Version { get; set; } = 1;
    public Guid UploadedByUserId { get; set; }
    public int ChunkCount { get; set; }
    public int? PageCount { get; set; }
    /// <summary>Model that produced the stored vectors; a different model means the document must be re-embedded.</summary>
    public string? EmbeddingModel { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
}

/// <summary>RAG chunk. OrganizationId is denormalised so vector search can filter by tenant before ranking.</summary>
public class DocumentChunk : Entity, ITenantOwned
{
    public Guid OrganizationId { get; set; }
    public Guid DocumentId { get; set; }
    public int ChunkIndex { get; set; }
    public required string ChunkText { get; set; }
    public int? PageNumber { get; set; }
    public string? SectionTitle { get; set; }
    public string? Metadata { get; set; }
    public Vector? Embedding { get; set; }
}
