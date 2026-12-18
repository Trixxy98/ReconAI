using System.Net.Http.Json;
using System.Text.Json;
using ReconAI.Application.Abstractions;

namespace ReconAI.Infrastructure.Ai;

/// <summary>POST to the AI service with the internal key and the caller's organisation; errors become
/// <see cref="AiServiceUnavailableException"/> carrying the AI service's own explanation when it gives one.</summary>
internal static class AiHttp
{
    // Nulls are omitted: the AI service treats a missing field as "use the default" and rejects explicit nulls
    // where a value is constrained (e.g. question length).
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static async Task<T> PostAsync<T>(
        HttpClient http, AiServiceOptions o, string path, Guid organizationId, object body, CancellationToken ct)
    {
        if (!o.IsConfigured) throw new AiServiceUnavailableException("The AI service is not configured.");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{o.BaseUrl!.TrimEnd('/')}{path}");
        request.Headers.Add("X-Internal-Api-Key", o.InternalApiKey);
        request.Headers.Add("X-Organization-Id", organizationId.ToString());
        request.Content = JsonContent.Create(body, options: Json);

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
                throw new AiServiceUnavailableException(await ReadDetail(response, ct) ?? $"The AI service returned {(int)response.StatusCode}.");
            return await response.Content.ReadFromJsonAsync<T>(Json, ct)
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
