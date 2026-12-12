using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pgvector;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;

namespace ReconAI.Application.Documents;

public enum ProcessOutcome { Ready, Failed, RetryLater, Skipped }

public sealed record PendingDocument(Guid Id, Guid OrganizationId);

/// <summary>
/// Turns an uploaded document into searchable chunks: Uploaded → Processing → Ready or Failed.
/// The AI service extracts, chunks and embeds; this class stores the result, so every database write
/// goes through the tenant checks of the backend. Runs in a scope entered for the document's organisation.
/// </summary>
public sealed class DocumentProcessor(
    IAppDbContext db, IObjectStorage storage, IAiDocumentClient ai, IAuditLogger audit, ILogger<DocumentProcessor> logger)
{
    /// <summary>bge-m3. Must equal the vector column size (AppDbContext.EmbeddingDimensions).</summary>
    public const int EmbeddingDimensions = 1024;

    /// <summary>Oldest waiting documents of all organisations: ids only, each is then processed in its own tenant scope.</summary>
    public async Task<IReadOnlyList<PendingDocument>> PendingAsync(int take, CancellationToken ct) =>
        await db.Documents.IgnoreQueryFilters()
            .Where(d => d.Status == DocumentStatus.Uploaded)
            .OrderBy(d => d.CreatedAt)
            .Take(take)
            .Select(d => new PendingDocument(d.Id, d.OrganizationId))
            .ToListAsync(ct);

    /// <summary>After a restart, documents left in Processing were interrupted; queue them again.</summary>
    public async Task<int> RequeueInterruptedAsync(CancellationToken ct)
    {
        var stuck = await db.Documents.IgnoreQueryFilters().Where(d => d.Status == DocumentStatus.Processing).ToListAsync(ct);
        foreach (var d in stuck) d.Status = DocumentStatus.Uploaded;
        await db.SaveChangesAsync(ct);
        return stuck.Count;
    }

    public async Task<ProcessOutcome> ProcessAsync(Guid documentId, CancellationToken ct)
    {
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (doc is null || doc.Status != DocumentStatus.Uploaded) return ProcessOutcome.Skipped;

        doc.Status = DocumentStatus.Processing;
        doc.ProcessingError = null;
        await db.SaveChangesAsync(ct);

        IngestResult result;
        try
        {
            await using var content = await storage.GetAsync(doc.StoragePath, ct);
            result = await ai.IngestAsync(doc.OrganizationId, doc.FileName, content, ct);
        }
        catch (FileNotFoundException)
        {
            return await FailAsync(doc, "The stored file is missing.");
        }
        catch (AiDocumentRejectedException e)
        {
            return await FailAsync(doc, e.Message);
        }
        catch (Exception e) when (e is AiServiceUnavailableException or StorageUnavailableException)
        {
            logger.LogWarning("Document {Id} will be retried: {Message}", doc.Id, e.Message);
            return await RequeueAsync(doc);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await RequeueAsync(doc);
            throw;
        }
        catch (Exception e)
        {
            logger.LogError(e, "Processing document {Id} failed", doc.Id);
            return await FailAsync(doc, "Processing failed unexpectedly. The error is in the service log.");
        }

        if (result.Chunks.Count == 0) return await FailAsync(doc, "No text chunks were produced.");
        if (result.Dimensions != EmbeddingDimensions || result.Chunks.Any(c => c.Embedding.Length != EmbeddingDimensions))
            return await FailAsync(doc, $"The embedding model returned vectors of the wrong size (expected {EmbeddingDimensions}).");

        // Replace, never append: reprocessing must not leave chunks of an earlier run behind.
        var old = await db.DocumentChunks.Where(c => c.DocumentId == doc.Id).ToListAsync(ct);
        db.DocumentChunks.RemoveRange(old);
        if (old.Count > 0) await db.SaveChangesAsync(ct);

        foreach (var c in result.Chunks)
        {
            db.DocumentChunks.Add(new DocumentChunk
            {
                OrganizationId = doc.OrganizationId,
                DocumentId = doc.Id,
                ChunkIndex = c.Index,
                ChunkText = c.Text,
                PageNumber = c.PageNumber,
                SectionTitle = c.SectionTitle,
                Embedding = new Vector(c.Embedding),
                Metadata = JsonSerializer.Serialize(new
                {
                    pageEnd = c.PageEnd, charCount = c.CharCount, truncated = c.Truncated,
                    chunkerVersion = result.ChunkerVersion, embeddingModel = result.EmbeddingModel,
                }),
            });
        }
        doc.Status = DocumentStatus.Ready;
        doc.ChunkCount = result.Chunks.Count;
        doc.PageCount = result.PageCount;
        doc.EmbeddingModel = result.EmbeddingModel;
        doc.ProcessedAt = DateTimeOffset.UtcNow;
        audit.Record(nameof(Document), doc.Id.ToString(), "DocumentProcessed", new
        {
            Chunks = result.Chunks.Count, result.PageCount, result.EmbeddingModel, result.ChunkerVersion,
            Truncated = result.Chunks.Count(c => c.Truncated), result.Warnings,
        });
        await db.SaveChangesAsync(ct);
        return ProcessOutcome.Ready;
    }

    private async Task<ProcessOutcome> FailAsync(Document doc, string message)
    {
        doc.Status = DocumentStatus.Failed;
        doc.ProcessingError = message.Length <= 2000 ? message : message[..2000];
        audit.Record(nameof(Document), doc.Id.ToString(), "DocumentProcessingFailed", new { Error = doc.ProcessingError });
        await db.SaveChangesAsync(CancellationToken.None);
        return ProcessOutcome.Failed;
    }

    private async Task<ProcessOutcome> RequeueAsync(Document doc)
    {
        doc.Status = DocumentStatus.Uploaded;
        await db.SaveChangesAsync(CancellationToken.None);
        return ProcessOutcome.RetryLater;
    }
}
