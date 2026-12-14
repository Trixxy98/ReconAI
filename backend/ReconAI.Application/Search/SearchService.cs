using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;

namespace ReconAI.Application.Search;

public sealed record SearchQuery(string Query, IReadOnlyList<DocumentType>? DocumentTypes = null, int TopK = 8);

public sealed record SearchResultDto(
    Guid DocumentId, Guid ChunkId, string FileName, DocumentType DocumentType, int? PageNumber, string? SectionTitle,
    string Text, string Citation, double? Relevance, IReadOnlyList<string> MatchedTerms, bool FoundByMeaning, bool FoundByKeyword);

public sealed record SearchResponseDto(string Query, IReadOnlyList<SearchResultDto> Results, string? EmbeddingModel, string? Reranker);

public sealed class SearchValidationException(string message) : Exception(message);

/// <summary>
/// Evidence search for users (FR08): passages with citations. The organisation comes from the JWT only.
/// Every document the AI service returns is checked again against this tenant's documents before it is
/// shown, so a fault in the AI service cannot leak another organisation's text.
/// </summary>
public sealed class SearchService(
    IAppDbContext db, IAiSearchClient ai, IAuditLogger audit, ICurrentUser currentUser, ILogger<SearchService> logger)
{
    public const int MaxQueryLength = 500;

    public async Task<SearchResponseDto> SearchAsync(SearchQuery q, CancellationToken ct)
    {
        var orgId = currentUser.OrganizationId ?? throw new InvalidOperationException("Search requires an organisation.");
        var query = q.Query?.Trim() ?? "";
        if (query.Length < 2) throw new SearchValidationException("Type at least 2 characters.");
        if (query.Length > MaxQueryLength) throw new SearchValidationException($"Keep the question under {MaxQueryLength} characters.");
        var topK = Math.Clamp(q.TopK, 1, 20);

        var result = await ai.SearchAsync(orgId, query, q.DocumentTypes, topK, rerank: true, ct);

        var ids = result.Hits.Select(h => h.DocumentId).Distinct().ToList();
        var allowed = await db.Documents
            .Where(d => ids.Contains(d.Id) && d.Status == DocumentStatus.Ready)
            .Select(d => new { d.Id, d.DocumentType })
            .ToDictionaryAsync(d => d.Id, d => d.DocumentType, ct);
        var rejected = result.Hits.Count(h => !allowed.ContainsKey(h.DocumentId));
        if (rejected > 0)
            logger.LogWarning("Dropped {Count} search result(s) for documents outside organisation {Org} or not ready", rejected, orgId);

        var results = result.Hits
            .Where(h => allowed.ContainsKey(h.DocumentId))
            .Select(h => new SearchResultDto(
                h.DocumentId, h.ChunkId, h.FileName, allowed[h.DocumentId], h.PageNumber, h.SectionTitle, h.Text,
                Citation(h.FileName, h.PageNumber, h.SectionTitle), h.RerankScore, h.MatchedTerms,
                h.DenseRank is not null, h.KeywordRank is not null))
            .ToList();

        audit.Record(nameof(Document), null, "DocumentSearch", new
        {
            Query = query, q.DocumentTypes, Results = results.Count, Documents = results.Select(r => r.DocumentId).Distinct(),
            Dropped = rejected,
        });
        await db.SaveChangesAsync(ct);
        return new SearchResponseDto(query, results, result.EmbeddingModel, result.Reranker);
    }

    /// <summary>'POL-01-bank-charges.md, p. 2, section "2. Charges up to RM50"'; the same format as the AI service.</summary>
    public static string Citation(string fileName, int? page, string? section)
    {
        var parts = new List<string> { fileName };
        if (page is not null) parts.Add($"p. {page}");
        if (!string.IsNullOrWhiteSpace(section)) parts.Add($"section \"{section}\"");
        return string.Join(", ", parts);
    }
}
