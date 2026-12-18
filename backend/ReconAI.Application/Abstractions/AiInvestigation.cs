namespace ReconAI.Application.Abstractions;

// Wire format of /ai/v1/investigations/analyze (snake_case on the wire).

public sealed record AiTxIn(Guid Id, DateOnly Date, decimal Amount, string Description, string? Reference, string? VoucherNo);

public sealed record AiExceptionIn(string Type, string Reason, decimal? AmountDifference);

public sealed record AiCandidateIn(AiTxIn Record, decimal AmountDifference, int DateDifferenceDays, IReadOnlyList<string> Signals);

public sealed record AiAnalyzeRequest(
    Guid InvestigationId, string? Question, AiTxIn Transaction, AiExceptionIn? Exception, IReadOnlyList<AiCandidateIn> Candidates);

public sealed record AiStatement(string Statement, IReadOnlyList<string> SourceIds);

public sealed record AiCandidateAssessment(
    string RecordId, Guid CashbookTransactionId, string Assessment, string Statement, IReadOnlyList<string> SourceIds);

public sealed record AiRemoved(string Part, string Statement, IReadOnlyList<string> SourceIds, string Reason);

public sealed record AiRecord(string Id, string Kind, string Text, Guid? TransactionId);

public sealed record AiAnalysis(
    Guid InvestigationId, string Status, AiStatement? Summary, IReadOnlyList<AiStatement> Findings,
    IReadOnlyList<AiCandidateAssessment> CandidateAssessments, IReadOnlyList<AiStatement> Conflicts,
    IReadOnlyList<string> Limitations, string SuggestedAction, AiStatement? ActionReason, IReadOnlyList<AiRemoved> Removed,
    IReadOnlyList<string> Notes, IReadOnlyList<AiRecord> Records, IReadOnlyList<AiSource> Sources, string Provider,
    string? Model, string PromptVersion, int? InputTokens, int? OutputTokens, int? LatencyMs);

public interface IAiInvestigationClient
{
    /// <exception cref="AiServiceUnavailableException">No LLM, models loading, or the AI service is down.</exception>
    Task<AiAnalysis> AnalyzeAsync(Guid organizationId, AiAnalyzeRequest request, CancellationToken ct);
}
