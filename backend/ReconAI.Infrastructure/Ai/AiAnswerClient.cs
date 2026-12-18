using Microsoft.Extensions.Options;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Enums;

namespace ReconAI.Infrastructure.Ai;

public sealed class AiAnswerClient(HttpClient http, IOptions<AiServiceOptions> options) : IAiAnswerClient
{
    public Task<AiPolicyAnswer> AnswerPolicyQuestionAsync(
        Guid organizationId, string question, IReadOnlyList<DocumentType>? types, CancellationToken ct) =>
        AiHttp.PostAsync<AiPolicyAnswer>(http, options.Value, "/ai/v1/answers/policy", organizationId, new
        {
            question,
            document_types = types is { Count: > 0 } ? types.Select(t => t.ToString()).ToList() : null,
        }, ct);
}
