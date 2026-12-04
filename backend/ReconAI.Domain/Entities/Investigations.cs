using ReconAI.Domain.Enums;

namespace ReconAI.Domain.Entities;

public class Investigation : Entity, ITenantOwned
{
    public Guid OrganizationId { get; set; }
    public Guid RunId { get; set; }
    public Guid BankTransactionId { get; set; }
    public InvestigationStatus Status { get; set; } = InvestigationStatus.Open;
    public string? AiSummary { get; set; }
    public Guid CreatedByUserId { get; set; }
    public Guid? ResolvedByUserId { get; set; }
    public string? ResolutionNote { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

public class InvestigationEvidence : Entity, ITenantOwned
{
    public Guid OrganizationId { get; set; }
    public Guid InvestigationId { get; set; }
    public Guid DocumentChunkId { get; set; }
    /// <summary>Retrieval relevance — distinct from match score and recommendation reliability (proposal §12).</summary>
    public decimal RelevanceScore { get; set; }
}

public class AiRecommendation : Entity, ITenantOwned
{
    public Guid OrganizationId { get; set; }
    public Guid InvestigationId { get; set; }
    public required string Recommendation { get; set; }
    public decimal? Confidence { get; set; }
    public required string ModelVersion { get; set; }
    /// <summary>Full validated JSON response from the AI service, kept for audit.</summary>
    public string? RawResponse { get; set; }
}

/// <summary>Append-only. Update/delete is blocked by a database trigger.</summary>
public class AuditLog
{
    public long Id { get; set; }
    public Guid? OrganizationId { get; set; }
    public Guid? UserId { get; set; }
    public required string EntityType { get; set; }
    public string? EntityId { get; set; }
    public required string Action { get; set; }
    public string? Details { get; set; }
    public string? IpAddress { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
