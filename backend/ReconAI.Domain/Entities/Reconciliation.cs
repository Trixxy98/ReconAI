using ReconAI.Domain.Enums;

namespace ReconAI.Domain.Entities;

public class ReconciliationRun : Entity, ITenantOwned
{
    public Guid OrganizationId { get; set; }
    public Guid BankAccountId { get; set; }
    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }
    public ReconciliationRunStatus Status { get; set; } = ReconciliationRunStatus.Pending;
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    /// <summary>Matching engine version and options (jsonb), so a run can be reproduced exactly.</summary>
    public int EngineVersion { get; set; }
    public string? EngineOptions { get; set; }
}

public class ReconciliationMatch : Entity, ITenantOwned
{
    public Guid OrganizationId { get; set; }
    public Guid RunId { get; set; }
    public Guid BankTransactionId { get; set; }
    public Guid CashbookTransactionId { get; set; }
    public MatchStatus Status { get; set; } = MatchStatus.Suggested;
    public MatchMethod Method { get; set; }
    /// <summary>Deterministic matching score (0–1). Not an AI confidence.</summary>
    public decimal MatchScore { get; set; }
    /// <summary>Another free candidate scored within the ambiguity margin; the reviewer should compare them.</summary>
    public bool IsAmbiguous { get; set; }
    public int CompetingCandidates { get; set; }
    /// <summary>Engine features behind the score (jsonb): date gap, reference agreement, description similarity.</summary>
    public string? Evidence { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? ReviewNote { get; set; }
}
