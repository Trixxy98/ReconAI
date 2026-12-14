using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Enums;

namespace ReconAI.Infrastructure.Ai;

public sealed class AiSearchClient(HttpClient http, IOptions<AiServiceOptions> options) : IAiSearchClient
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private sealed record HitDto(
        Guid ChunkId, Guid DocumentId, string FileName, string DocumentType, int ChunkIndex, int? PageNumber,
        string? SectionTitle, string Text, double? RerankScore, int? DenseRank, int? KeywordRank, List<string> MatchedTerms);

    private sealed record ResponseDto(string? EmbeddingModel, string? Reranker, List<HitDto> Results);

    public async Task<AiSearchResult> SearchAsync(
        Guid organizationId, string query, IReadOnlyList<DocumentType>? types, int topK, bool rerank, CancellationToken ct)
    {
        var o = options.Value;
        if (!o.IsConfigured) throw new AiServiceUnavailableException("The AI service is not configured.");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{o.BaseUrl!.TrimEnd('/')}/ai/v1/retrieval/search");
        request.Headers.Add("X-Internal-Api-Key", o.InternalApiKey);
        request.Headers.Add("X-Organization-Id", organizationId.ToString());
        request.Content = JsonContent.Create(new
        {
            query, top_k = topK, mode = "hybrid", rerank,
            document_types = types is { Count: > 0 } ? types.Select(t => t.ToString()).ToList() : null,
        });

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new AiServiceUnavailableException("The AI service could not be reached or timed out.", e);
        }
        using (response)
        {
            if (!response.IsSuccessStatusCode)
                throw new AiServiceUnavailableException($"The AI service returned {(int)response.StatusCode}.");
            var body = await response.Content.ReadFromJsonAsync<ResponseDto>(Json, ct)
                       ?? throw new AiServiceUnavailableException("The AI service returned an empty response.");
            return new AiSearchResult(body.EmbeddingModel, body.Reranker, body.Results.Select(h => new AiSearchHit(
                h.ChunkId, h.DocumentId, h.FileName, h.DocumentType, h.ChunkIndex, h.PageNumber, h.SectionTitle, h.Text,
                h.RerankScore, h.DenseRank, h.KeywordRank, h.MatchedTerms)).ToList());
        }
    }
}
