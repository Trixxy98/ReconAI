using ReconAI.Domain.Enums;

namespace ReconAI.Application.Abstractions;

public sealed record AiSearchHit(
    Guid ChunkId, Guid DocumentId, string FileName, string DocumentType, int ChunkIndex, int? PageNumber,
    string? SectionTitle, string Text, double? RerankScore, int? DenseRank, int? KeywordRank, IReadOnlyList<string> MatchedTerms);

public sealed record AiSearchResult(string? EmbeddingModel, string? Reranker, IReadOnlyList<AiSearchHit> Hits);

public interface IAiSearchClient
{
    /// <exception cref="AiServiceUnavailableException">Models loading or the service is down.</exception>
    Task<AiSearchResult> SearchAsync(
        Guid organizationId, string query, IReadOnlyList<DocumentType>? types, int topK, bool rerank, CancellationToken ct);
}

public sealed record AiClaim(string Statement, IReadOnlyList<string> SourceIds);

public sealed record AiRejectedClaim(string Statement, IReadOnlyList<string> SourceIds, string Reason);

public sealed record AiSource(
    string Id, Guid ChunkId, Guid DocumentId, string FileName, string DocumentType, int? PageNumber, string? SectionTitle,
    string Text, double? Relevance, bool Truncated, string Citation);

public sealed record AiPolicyAnswer(
    string Status, IReadOnlyList<AiClaim> Claims, IReadOnlyList<AiRejectedClaim> RejectedClaims, string Missing,
    IReadOnlyList<AiSource> Sources, string Provider, string? Model, string PromptVersion, int? InputTokens,
    int? OutputTokens, int? LatencyMs);

public interface IAiAnswerClient
{
    /// <exception cref="AiServiceUnavailableException">No LLM configured, LLM or AI service down.</exception>
    Task<AiPolicyAnswer> AnswerPolicyQuestionAsync(
        Guid organizationId, string question, IReadOnlyList<DocumentType>? types, CancellationToken ct);
}
