using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ReconAI.Application.Abstractions;
using ReconAI.Application.Documents;

namespace ReconAI.Infrastructure.Documents;

public sealed class DocumentProcessingSignal : IDocumentProcessingSignal
{
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public void Notify() => _channel.Writer.TryWrite(true);

    /// <summary>Returns when notified or after <paramref name="timeout"/>, whichever comes first.</summary>
    public async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { await _channel.Reader.ReadAsync(cts.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
    }
}

/// <summary>
/// Processes uploaded documents one at a time (embedding is CPU-bound in the AI service). Each document runs
/// in a fresh DI scope entered for its own organisation, so the usual tenant filters and write checks apply.
/// Designed for one backend instance; a second instance would need row claiming (SELECT ... SKIP LOCKED).
/// </summary>
public sealed class DocumentProcessingWorker(
    IServiceScopeFactory scopes, DocumentProcessingSignal signal, ILogger<DocumentProcessingWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Backoff = TimeSpan.FromSeconds(30);
    private const int BatchSize = 20;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Yield();
        await RequeueInterrupted(ct);

        while (!ct.IsCancellationRequested)
        {
            var wait = Poll;
            try
            {
                var (processed, retryLater) = await RunBatch(ct);
                if (retryLater) wait = Backoff;
                else if (processed == BatchSize) continue; // more may be waiting
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogError(e, "Document processing loop failed; retrying");
                wait = Backoff;
            }
            await signal.WaitAsync(wait, ct);
        }
    }

    private async Task<(int Processed, bool RetryLater)> RunBatch(CancellationToken ct)
    {
        IReadOnlyList<PendingDocument> pending;
        using (var scope = scopes.CreateScope())
            pending = await scope.ServiceProvider.GetRequiredService<DocumentProcessor>().PendingAsync(BatchSize, ct);

        foreach (var p in pending)
        {
            using var scope = scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<BackgroundTenant>().Enter(p.OrganizationId);
            var outcome = await scope.ServiceProvider.GetRequiredService<DocumentProcessor>().ProcessAsync(p.Id, ct);
            logger.LogInformation("Document {Id}: {Outcome}", p.Id, outcome);
            if (outcome == ProcessOutcome.RetryLater) return (pending.Count, true);
        }
        return (pending.Count, false);
    }

    private async Task RequeueInterrupted(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var n = await scope.ServiceProvider.GetRequiredService<DocumentProcessor>().RequeueInterruptedAsync(ct);
            if (n > 0) logger.LogWarning("Re-queued {Count} document(s) interrupted by a restart", n);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Could not re-queue interrupted documents");
        }
    }
}

/// <summary>Used when the AI service is not configured: uploads still work and wait in Uploaded.</summary>
public sealed class NoDocumentProcessing : IDocumentProcessingSignal
{
    public void Notify() { }
}
