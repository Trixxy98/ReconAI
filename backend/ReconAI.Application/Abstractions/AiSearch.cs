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
