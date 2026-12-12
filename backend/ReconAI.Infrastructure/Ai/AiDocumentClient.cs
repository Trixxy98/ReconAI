using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ReconAI.Application.Abstractions;

namespace ReconAI.Infrastructure.Ai;

public sealed class AiServiceOptions
{
    public const string Section = "AiService";
    public string? BaseUrl { get; set; }
    public string? InternalApiKey { get; set; }
    /// <summary>A 500-page document on CPU takes minutes; this bounds one ingest call.</summary>
    public int TimeoutSeconds { get; set; } = 900;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(InternalApiKey);
}

/// <summary>Calls the internal AI service. The organisation id is sent as a header set by the backend only.</summary>
public sealed class AiDocumentClient(HttpClient http, IOptions<AiServiceOptions> options, ILogger<AiDocumentClient> logger)
    : IAiDocumentClient
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private sealed record ChunkDto(
        int Index, string Text, string? SectionTitle, int? PageNumber, int? PageEnd, int CharCount, float[] Embedding,
        bool Truncated);

    private sealed record ResponseDto(
        int? PageCount, List<string> Warnings, int ChunkerVersion, string EmbeddingModel, int Dimensions, List<ChunkDto> Chunks);

    private sealed record ErrorDto(string? Detail);

    public async Task<IngestResult> IngestAsync(Guid organizationId, string fileName, Stream content, CancellationToken ct)
    {
        var o = options.Value;
        if (!o.IsConfigured) throw new AiServiceUnavailableException("The AI service is not configured.");

        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"{o.BaseUrl!.TrimEnd('/')}/ai/v1/documents/ingest?file_name={Uri.EscapeDataString(fileName)}");
        request.Headers.Add("X-Internal-Api-Key", o.InternalApiKey);
        request.Headers.Add("X-Organization-Id", organizationId.ToString());
        request.Content = new StreamContent(content);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new AiServiceUnavailableException("The AI service could not be reached or timed out.", e);
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.RequestEntityTooLarge)
            {
                var error = await SafeReadError(response, ct);
                throw new AiDocumentRejectedException(error ?? "The document could not be processed.");
            }
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                logger.LogError("The AI service rejected the internal API key; check AiService:InternalApiKey.");
            if (!response.IsSuccessStatusCode)
                throw new AiServiceUnavailableException($"The AI service returned {(int)response.StatusCode}.");

            var body = await response.Content.ReadFromJsonAsync<ResponseDto>(Json, ct)
                       ?? throw new AiServiceUnavailableException("The AI service returned an empty response.");
            return new IngestResult(body.PageCount, body.Warnings, body.ChunkerVersion, body.EmbeddingModel, body.Dimensions,
                body.Chunks.Select(c => new IngestedChunk(c.Index, c.Text, c.SectionTitle, c.PageNumber, c.PageEnd,
                    c.CharCount, c.Embedding, c.Truncated)).ToList());
        }
    }

    private static async Task<string?> SafeReadError(HttpResponseMessage response, CancellationToken ct)
    {
        try { return (await response.Content.ReadFromJsonAsync<ErrorDto>(Json, ct))?.Detail; }
        catch (JsonException) { return null; }
    }
}
