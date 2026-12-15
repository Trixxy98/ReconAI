using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Enums;

namespace ReconAI.Infrastructure.Ai;

public sealed class AiAnswerClient(HttpClient http, IOptions<AiServiceOptions> options) : IAiAnswerClient
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<AiPolicyAnswer> AnswerPolicyQuestionAsync(
        Guid organizationId, string question, IReadOnlyList<DocumentType>? types, CancellationToken ct)
    {
        var o = options.Value;
        if (!o.IsConfigured) throw new AiServiceUnavailableException("The AI service is not configured.");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{o.BaseUrl!.TrimEnd('/')}/ai/v1/answers/policy");
        request.Headers.Add("X-Internal-Api-Key", o.InternalApiKey);
        request.Headers.Add("X-Organization-Id", organizationId.ToString());
        request.Content = JsonContent.Create(new
        {
            question,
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
            {
                // The AI service's 503 detail says why (no LLM configured, model missing, rate limit); pass it on.
                var detail = await ReadDetail(response, ct);
                throw new AiServiceUnavailableException(detail ?? $"The AI service returned {(int)response.StatusCode}.");
            }
            return await response.Content.ReadFromJsonAsync<AiPolicyAnswer>(Json, ct)
                   ?? throw new AiServiceUnavailableException("The AI service returned an empty response.");
        }
    }

    private static async Task<string?> ReadDetail(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return doc.RootElement.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
