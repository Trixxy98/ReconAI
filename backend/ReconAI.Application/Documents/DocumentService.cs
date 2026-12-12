using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ReconAI.Application.Abstractions;
using ReconAI.Domain.Entities;
using ReconAI.Domain.Enums;

namespace ReconAI.Application.Documents;

public sealed record UploadDocumentCommand(string FileName, Stream Content, DocumentType DocumentType);

public enum UploadOutcomeKind { Uploaded, Duplicate, Invalid }

public enum ReprocessOutcome { Queued, NotFound, Busy }

public sealed record DocumentDto(
    Guid Id, string FileName, string ContentType, long SizeBytes, DocumentType DocumentType, DocumentStatus Status,
    int Version, string? ProcessingError, int ChunkCount, int? PageCount, DateTimeOffset CreatedAt, DateTimeOffset? ProcessedAt);

public sealed record DocumentChunkDto(int Index, string Text, string? SectionTitle, int? PageNumber, string? Metadata);

public sealed record UploadOutcome(UploadOutcomeKind Kind, DocumentDto? Document = null, Guid? ExistingId = null, string? Message = null);

public sealed record DocumentContent(Stream Content, string ContentType, string FileName);

/// <summary>
/// Stores source documents for RAG in private object storage. The file type is decided by the server
/// from the extension <b>and</b> the file's own bytes, never from the client's Content-Type.
/// </summary>
public sealed class DocumentService(
    IAppDbContext db, IObjectStorage storage, IAuditLogger audit, ICurrentUser currentUser, IDocumentProcessingSignal processing)
{
    public const long MaxBytes = 20 * 1024 * 1024;

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".txt"] = "text/plain; charset=utf-8",
        [".md"] = "text/markdown; charset=utf-8",
    };

    public static IReadOnlyCollection<string> AllowedExtensions => ContentTypes.Keys;

    public async Task<UploadOutcome> UploadAsync(UploadDocumentCommand cmd, CancellationToken ct)
    {
        var orgId = currentUser.OrganizationId ?? throw new InvalidOperationException("Upload requires an organisation.");
        var userId = currentUser.UserId ?? throw new InvalidOperationException("Upload requires a signed-in user.");

        var fileName = SafeFileName(cmd.FileName);
        var ext = Path.GetExtension(fileName);
        if (!ContentTypes.TryGetValue(ext, out var contentType))
            return Invalid($"Only {string.Join(", ", AllowedExtensions)} files are accepted.");

        using var buffer = new MemoryStream();
        await cmd.Content.CopyToAsync(buffer, ct);
        if (buffer.Length == 0) return Invalid("The file is empty.");
        if (buffer.Length > MaxBytes) return Invalid($"The file is larger than {MaxBytes / 1024 / 1024} MB.");
        var bytes = buffer.ToArray();
        if (ContentProblem(ext, bytes) is { } problem) return Invalid(problem);

        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var existing = await db.Documents.Where(d => d.FileHash == hash).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct);
        if (existing is { } id)
            return new UploadOutcome(UploadOutcomeKind.Duplicate, ExistingId: id, Message: "This exact file has already been uploaded.");

        var doc = new Document
        {
            FileName = fileName,
            ContentType = contentType,
            FileHash = hash,
            SizeBytes = bytes.Length,
            DocumentType = cmd.DocumentType,
            Status = DocumentStatus.Uploaded,
            UploadedByUserId = userId,
            StoragePath = "",
        };
        // The key holds ids only: no user-supplied text reaches the storage namespace.
        doc.StoragePath = $"org/{orgId}/{doc.Id}";

        buffer.Position = 0;
        await storage.PutAsync(doc.StoragePath, buffer, contentType, ct);

        db.Documents.Add(doc);
        audit.Record(nameof(Document), doc.Id.ToString(), "DocumentUploaded", new
        {
            doc.FileName, DocumentType = doc.DocumentType.ToString(), doc.SizeBytes, doc.FileHash,
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // Keep storage and database consistent: an object without a row would be an orphan.
            try { await storage.DeleteAsync(doc.StoragePath, CancellationToken.None); } catch { /* best effort */ }
            throw;
        }
        processing.Notify();
        return new UploadOutcome(UploadOutcomeKind.Uploaded, ToDto(doc));
    }

    public async Task<IReadOnlyList<DocumentDto>> ListAsync(DocumentType? type, DocumentStatus? status, CancellationToken ct) =>
        (await db.Documents
            .Where(d => (type == null || d.DocumentType == type) && (status == null || d.Status == status))
            .OrderByDescending(d => d.CreatedAt)
            .Take(500)
            .ToListAsync(ct))
        .Select(ToDto).ToList();

    public async Task<DocumentDto?> GetAsync(Guid id, CancellationToken ct) =>
        await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct) is { } d ? ToDto(d) : null;

    /// <summary>Streams the stored file. Access is audited: documents may hold sensitive financial detail.</summary>
    public async Task<DocumentContent?> OpenAsync(Guid id, CancellationToken ct)
    {
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null) return null;
        var stream = await storage.GetAsync(doc.StoragePath, ct);
        audit.Record(nameof(Document), doc.Id.ToString(), "DocumentDownloaded", new { doc.FileName });
        await db.SaveChangesAsync(ct);
        return new DocumentContent(stream, doc.ContentType, doc.FileName);
    }

    /// <summary>Queues a document again, e.g. after a failure or a chunker/model upgrade. Chunks are replaced on success.</summary>
    public async Task<ReprocessOutcome> ReprocessAsync(Guid id, CancellationToken ct)
    {
        var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (doc is null) return ReprocessOutcome.NotFound;
        if (doc.Status is DocumentStatus.Uploaded or DocumentStatus.Processing) return ReprocessOutcome.Busy;

        var previous = doc.Status;
        doc.Status = DocumentStatus.Uploaded;
        doc.ProcessingError = null;
        audit.Record(nameof(Document), doc.Id.ToString(), "DocumentReprocessRequested", new { PreviousStatus = previous.ToString() });
        await db.SaveChangesAsync(ct);
        processing.Notify();
        return ReprocessOutcome.Queued;
    }

    /// <summary>Stored chunks (text and position, never the vectors), to check what extraction produced.</summary>
    public async Task<IReadOnlyList<DocumentChunkDto>?> ChunksAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Documents.AnyAsync(d => d.Id == id, ct)) return null;
        return await db.DocumentChunks
            .Where(c => c.DocumentId == id)
            .OrderBy(c => c.ChunkIndex)
            .Select(c => new DocumentChunkDto(c.ChunkIndex, c.ChunkText, c.SectionTitle, c.PageNumber, c.Metadata))
            .ToListAsync(ct);
    }

    private static UploadOutcome Invalid(string message) => new(UploadOutcomeKind.Invalid, Message: message);

    private static DocumentDto ToDto(Document d) =>
        new(d.Id, d.FileName, d.ContentType, d.SizeBytes, d.DocumentType, d.Status, d.Version, d.ProcessingError,
            d.ChunkCount, d.PageCount, d.CreatedAt, d.ProcessedAt);

    /// <summary>Checks that the bytes really are what the extension claims.</summary>
    public static string? ContentProblem(string ext, byte[] bytes)
    {
        switch (ext.ToLowerInvariant())
        {
            case ".pdf":
                return bytes.AsSpan().StartsWith("%PDF-"u8) ? null : "The file is not a PDF.";
            case ".docx":
                if (!bytes.AsSpan().StartsWith("PK\u0003\u0004"u8)) return "The file is not a Word (.docx) document.";
                try
                {
                    using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                    return zip.GetEntry("word/document.xml") is null ? "The file is not a Word (.docx) document." : null;
                }
                catch (InvalidDataException)
                {
                    return "The file is not a Word (.docx) document.";
                }
            default: // .txt, .md
                try
                {
                    var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
                    return text.Contains('\0') ? "The text file contains binary data." : null;
                }
                catch (DecoderFallbackException)
                {
                    return "The text file is not valid UTF-8.";
                }
        }
    }

    public static string SafeFileName(string name)
    {
        var bare = Path.GetFileName(name.Replace('\\', '/'));
        var clean = new string(bare.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length == 0) clean = "document";
        return clean.Length <= 200 ? clean : clean[..(200 - Path.GetExtension(clean).Length)] + Path.GetExtension(clean);
    }
}
