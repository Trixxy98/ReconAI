namespace ReconAI.Application.Abstractions;

/// <summary>Result of extraction, chunking and embedding in the AI service. Nothing is stored there.</summary>
public sealed record IngestResult(
    int? PageCount, IReadOnlyList<string> Warnings, int ChunkerVersion, string EmbeddingModel, int Dimensions,
    IReadOnlyList<IngestedChunk> Chunks);

public sealed record IngestedChunk(
    int Index, string Text, string? SectionTitle, int? PageNumber, int? PageEnd, int CharCount, float[] Embedding,
    bool Truncated);

public interface IAiDocumentClient
{
    /// <exception cref="AiDocumentRejectedException">The file cannot be processed (permanent).</exception>
    /// <exception cref="AiServiceUnavailableException">Try again later (model loading, service down).</exception>
    Task<IngestResult> IngestAsync(Guid organizationId, string fileName, Stream content, CancellationToken ct);
}

/// <summary>The AI service refused the file. The message is safe to show to users.</summary>
public sealed class AiDocumentRejectedException(string message) : Exception(message);

public sealed class AiServiceUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Wakes the processing worker when there is new work, so uploads do not wait for the next poll.</summary>
public interface IDocumentProcessingSignal
{
    void Notify();
}

/// <summary>
/// Tenant for background work, which has no JWT. Only in-process code can set it, and it applies only when
/// there is no HTTP request, so a request can never borrow it. One scope = one organisation.
/// </summary>
public sealed class BackgroundTenant
{
    public Guid? OrganizationId { get; private set; }

    public void Enter(Guid organizationId)
    {
        if (OrganizationId is not null && OrganizationId != organizationId)
            throw new InvalidOperationException("A background scope serves one organisation only.");
        OrganizationId = organizationId;
    }
}
