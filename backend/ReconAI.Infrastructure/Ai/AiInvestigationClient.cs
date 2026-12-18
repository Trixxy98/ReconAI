using Microsoft.Extensions.Options;
using ReconAI.Application.Abstractions;

namespace ReconAI.Infrastructure.Ai;

public sealed class AiInvestigationClient(HttpClient http, IOptions<AiServiceOptions> options) : IAiInvestigationClient
{
    public Task<AiAnalysis> AnalyzeAsync(Guid organizationId, AiAnalyzeRequest request, CancellationToken ct) =>
        AiHttp.PostAsync<AiAnalysis>(http, options.Value, "/ai/v1/investigations/analyze", organizationId, request, ct);
}
